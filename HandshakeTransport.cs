using System;

namespace HawCore;

// Drives HawHandshakeSession over an IHawTransport (the production SnetTransport or a test
// double): HELLO -> HELLO_ACK -> READY, major rejection, and an ACK/READY timeout that falls back
// without throwing. Unknown envelope types are ignored.
public enum HandshakeTransportState
{
    Idle,
    AwaitingAck,
    AwaitingReady,
    Ready,
    Rejected,
    TimedOut
}

public sealed class HandshakeTransport
{
    public const double DefaultTimeoutSeconds = 10.0;

    private HawHandshakeSession session;
    private readonly HawVersion localVersion;
    private readonly Dictionary<string, HawHandshakeSession> hostSessions = new(StringComparer.Ordinal);
    private readonly Func<string, bool>? senderValidator;
    private readonly string localSender;
    private readonly Action<string>? log;
    private readonly HandshakeBinding? binding;
    private readonly Func<long>? hostSessionTokenProvider;
    private IHawTransport transport;
    private string round;
    private long seq;
    private double phaseStartedAt = double.NaN;
    private bool attached;
    private bool senderAware;
    private long readyRevision;

    public HandshakeTransport(IHawTransport transport, HawVersion local, bool isHost, string localSender, string round, Action<string>? log, HandshakeBinding? binding = null)
        : this(transport, local, isHost, localSender, round, log, binding, null)
    {
    }
    public HandshakeTransport(IHawTransport transport, HawVersion local, bool isHost, string localSender, string round, Action<string>? log, HandshakeBinding? binding, Func<string, bool>? senderValidator)
        : this(transport, local, isHost, localSender, round, log, binding, senderValidator, null)
    {
    }

    internal HandshakeTransport(IHawTransport transport, HawVersion local, bool isHost, string localSender, string round, Action<string>? log, HandshakeBinding? binding, Func<string, bool>? senderValidator, Func<long>? hostSessionTokenProvider)
    {
        if (transport == null)
        {
            throw new ArgumentNullException(nameof(transport));
        }
        this.transport = transport;
        this.localSender = localSender ?? string.Empty;
        this.round = round ?? string.Empty;
        this.log = log;
        this.binding = binding;
        this.senderValidator = senderValidator;
        this.hostSessionTokenProvider = hostSessionTokenProvider;
        localVersion = local;
        session = new HawHandshakeSession(local, isHost);
        IsHost = isHost;
        Attach(transport);
    }

    public bool IsHost { get; }

    public HandshakeTransportState State { get; private set; } = HandshakeTransportState.Idle;

    public string? SendTarget { get; set; }

    private readonly HashSet<string> readyPeers = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> ReadyPeers => readyPeers;

    // Advances on every Ready peer add/remove, so the host can resend state for a same-count swap or reconnect.
    internal long ReadyRevision => readyRevision;

    public HawVersion? NegotiatedVersion => session.NegotiatedVersion;

    // Only Ready peers that negotiated the optional kill-sync minor receive kill events.
    internal bool SupportsHostKills(string sender) =>
        readyPeers.Contains(sender)
        && hostSessions.TryGetValue(sender, out var peer)
        && peer != null
        && Protocol.SupportsHostKills(peer.NegotiatedVersion?.Minor ?? 0);

    internal IReadOnlyCollection<string> KillReadyPeers
    {
        get
        {
            var list = new List<string>();
            foreach (var sender in readyPeers)
                if (SupportsHostKills(sender)) list.Add(sender);
            return list;
        }
    }

    // Only Ready peers that negotiated the optional cumulative score minor receive score snapshots.
    internal bool SupportsTeamScore(string sender) =>
        readyPeers.Contains(sender)
        && hostSessions.TryGetValue(sender, out var peer)
        && peer != null
        && Protocol.SupportsTeamScore(peer.NegotiatedVersion?.Minor ?? 0);

    internal IReadOnlyCollection<string> ScoreReadyPeers
    {
        get
        {
            var list = new List<string>();
            foreach (var sender in readyPeers)
                if (SupportsTeamScore(sender)) list.Add(sender);
            return list;
        }
    }

    public bool StartClient(double now)
    {
        if (IsHost || State != HandshakeTransportState.Idle)
        {
            return false;
        }

        var hello = session.Begin(localSender);
        if (localVersion.Minor >= Protocol.KillOptionalMinor)
        {
            var minors = new List<int> { Protocol.Minor, Protocol.KillOptionalMinor };
            if (localVersion.Minor >= Protocol.ScoreOptionalMinor) minors.Add(Protocol.ScoreOptionalMinor);
            hello = hello with { Minors = minors };
        }
        State = HandshakeTransportState.AwaitingAck;
        phaseStartedAt = now;
        HawNetDiagnostics.Increment(ref HawNetDiagnostics.HandshakeHelloSent);
        SendTo(HawHandshakeWire.HelloEnvelope(hello, round, localSender, ++seq), SendTarget);
        return true;
    }

    public void Tick(double now)
    {
        if (State != HandshakeTransportState.AwaitingAck && State != HandshakeTransportState.AwaitingReady)
        {
            return;
        }
        if (double.IsNaN(phaseStartedAt))
        {
            return;
        }
        if (now - phaseStartedAt > DefaultTimeoutSeconds)
        {
            State = HandshakeTransportState.TimedOut;
            HawNetDiagnostics.Increment(ref HawNetDiagnostics.HandshakeTimedOut);
            Notify();
            HawNetDiagnostics.Log($"handshake timed out after {now - phaseStartedAt:0.##}s; " +
                $"falling back to local mode (total={HawNetDiagnostics.Count(ref HawNetDiagnostics.HandshakeTimedOut)})", log);
        }
    }

    // Restarts this endpoint with a fresh session and sequence, keeping the current transport.
    // Used after a rejection/timeout or when a new round starts.
    internal void Reset(string? newRound = null, bool retireSessionToken = true)
    {
        Detach();
        ResetSession();
        if (newRound != null)
        {
            bool roundChanged = !string.Equals(round, newRound, StringComparison.Ordinal);
            round = newRound;
            retireSessionToken |= roundChanged;
        }
        Attach(transport);
        binding?.Reset(retireSessionToken);
    }

    // Detaches the old transport subscription before attaching the replacement, so a replaced
    // endpoint can never keep feeding this handshake (or keep it Ready across a reconnect).
    internal void Reconnect(IHawTransport nextTransport, string? newRound = null)
    {
        if (nextTransport == null)
        {
            throw new ArgumentNullException(nameof(nextTransport));
        }
        Detach();
        ResetSession();
        if (newRound != null)
        {
            round = newRound;
        }
        Attach(nextTransport);
        binding?.Reset();
    }

    internal void Dispose()
    {
        Detach();
        ResetSession();
    }

    private void ResetSession()
    {
        session = new HawHandshakeSession(localVersion, IsHost);
        hostSessions.Clear();
        readyPeers.Clear();
        readyRevision = 0;
        State = HandshakeTransportState.Idle;
        seq = 0;
        phaseStartedAt = double.NaN;
    }

    private void SendTo(MessageEnvelope envelope, string? target)
    {
        if (!string.IsNullOrWhiteSpace(target) && transport is SnetTransport snet)
        {
            snet.SendTo(envelope, new[] { target });
            return;
        }
        transport.Send(envelope);
    }

    private void Attach(IHawTransport next)
    {
        transport = next;
        if (transport is SnetTransport snet)
        {
            snet.ReceivedWithSender += OnReceivedWithSender;
            senderAware = true;
        }
        else
        {
            transport.Received += OnReceived;
            senderAware = false;
        }
        attached = true;
    }

    private void Detach()
    {
        if (!attached)
        {
            return;
        }
        if (senderAware && transport is SnetTransport snet)
        {
            snet.ReceivedWithSender -= OnReceivedWithSender;
        }
        else
        {
            transport.Received -= OnReceived;
        }
        attached = false;
    }

    private void OnReceived(MessageEnvelope envelope) => Handle(envelope, null);

    private void OnReceivedWithSender(MessageEnvelope envelope, ulong messagerID) => Handle(envelope, messagerID);

    private void Handle(MessageEnvelope envelope, ulong? messagerID)
    {
        // Outer round and sender must match the current session; on the production transport the
        // envelope sender must also be the physical SNet sender that delivered the frame.
        if (!string.Equals(envelope.Round, round, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(envelope.Sender)
            || (messagerID.HasValue && !HawSenderIdentity.Matches(envelope.Sender, messagerID.Value))
            || (senderValidator != null && !senderValidator(envelope.Sender)))
        {
            HawNetDiagnostics.Increment(ref HawNetDiagnostics.HandshakeIgnored);
            HawNetDiagnostics.Log($"handshake message ignored: outer round/sender mismatch " +
                $"(total={HawNetDiagnostics.Count(ref HawNetDiagnostics.HandshakeIgnored)})", log);
            return;
        }

        var before = State;
        try
        {
            switch (envelope.Type)
            {
                case HawHandshakeWire.HelloType when IsHost:
                    if (HawHandshakeWire.TryReadHello(envelope, out var hello)
                        && string.Equals(hello.Sender, envelope.Sender, StringComparison.Ordinal))
                    {
                        HawNetDiagnostics.Increment(ref HawNetDiagnostics.HandshakeHelloReceived);
                        if (!hostSessions.TryGetValue(envelope.Sender, out var peer) || peer == null)
                        {
                            peer = new HawHandshakeSession(localVersion, true);
                            hostSessions[envelope.Sender] = peer;
                        }
                        if (readyPeers.Remove(envelope.Sender)) readyRevision++;
                        session = peer;
                        var ack = session.ReceiveHello(hello, round, localSender);
                        State = ack.Accepted ? HandshakeTransportState.AwaitingReady : HandshakeTransportState.Rejected;
                        if (!ack.Accepted) HawNetDiagnostics.Increment(ref HawNetDiagnostics.HandshakeRejected);
                        long ackToken = ack.Accepted && Protocol.SupportsHostKills(ack.Minor)
                            ? (hostSessionTokenProvider?.Invoke() ?? 0L)
                            : 0L;
                        SendTo(HawHandshakeWire.AckEnvelope(ack, round, localSender, ++seq, ackToken), envelope.Sender);
                    }
                    break;
                case HawHandshakeWire.AckType when !IsHost:
                    if (session.Phase != HandshakePhase.AwaitingAck) break;
                    // ACK payload echoes host round + host sender, exactly like the envelope header.
                    if (HawHandshakeWire.TryReadAck(envelope, out var ackValue)
                        && string.Equals(ackValue.Round, envelope.Round, StringComparison.Ordinal)
                        && string.Equals(ackValue.Sender, envelope.Sender, StringComparison.Ordinal))
                    {
                        if (session.ReceiveAck(ackValue, localSender, out var ready))
                        {
                            State = HandshakeTransportState.Ready;
                            HawNetDiagnostics.Increment(ref HawNetDiagnostics.HandshakeAckAccepted);
                            if (Protocol.SupportsHostKills(session.NegotiatedVersion?.Minor ?? 0)
                                && envelope.Ack != 0L)
                            {
                                binding?.ApplyHostSessionToken(round, envelope.Sender, envelope.Ack);
                            }
                            SendTo(HawHandshakeWire.ReadyEnvelope(ready, round, localSender, ++seq), SendTarget);
                        }
                        else
                        {
                            State = HandshakeTransportState.Rejected;
                            HawNetDiagnostics.Increment(ref HawNetDiagnostics.HandshakeRejected);
                        }
                    }
                    break;
                case HawHandshakeWire.ReadyType when IsHost:
                    // READY payload echoes client round + client sender, exactly like the envelope header.
                    if (HawHandshakeWire.TryReadReady(envelope, out var readyValue)
                        && string.Equals(readyValue.Round, envelope.Round, StringComparison.Ordinal)
                        && string.Equals(readyValue.Sender, envelope.Sender, StringComparison.Ordinal)
                        && hostSessions.TryGetValue(envelope.Sender, out var readySession) && readySession != null)
                    {
                        session = readySession;
                        if (session.ReceiveReady(readyValue))
                        {
                            State = HandshakeTransportState.Ready;
                            if (readyPeers.Add(envelope.Sender)) readyRevision++;
                            HawNetDiagnostics.Increment(ref HawNetDiagnostics.HandshakeReadyAccepted);
                        }
                        else
                        {
                            State = HandshakeTransportState.Rejected;
                            readyPeers.Remove(envelope.Sender);
                            HawNetDiagnostics.Increment(ref HawNetDiagnostics.HandshakeRejected);
                        }
                    }
                    break;
            }
        }
        catch (Exception error)
        {
            State = HandshakeTransportState.Rejected;
            HawNetDiagnostics.Increment(ref HawNetDiagnostics.HandshakeRejected);
            HawNetDiagnostics.Log("handshake message failed: " + error.GetType().Name, log);
        }
        if (State != before)
        {
            Notify();
        }
    }

    private void Notify()
    {
        if (binding == null) return;
        if (State == HandshakeTransportState.Ready || State == HandshakeTransportState.Rejected || State == HandshakeTransportState.TimedOut)
        {
            binding.Apply(State, round, session.RemoteSender ?? string.Empty, NegotiatedVersion);
        }
    }
}
