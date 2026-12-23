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

    private readonly HawHandshakeSession session;
    private readonly string localSender;
    private readonly Action<string>? log;
    private readonly HandshakeBinding? binding;
    private IHawTransport transport;
    private string round;
    private long seq;
    private double phaseStartedAt = double.NaN;
    private bool attached;
    private bool senderAware;

    public HandshakeTransport(IHawTransport transport, HawVersion local, bool isHost, string localSender, string round, Action<string>? log, HandshakeBinding? binding = null)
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
        session = new HawHandshakeSession(local, isHost);
        IsHost = isHost;
        Attach(transport);
    }

    public bool IsHost { get; }

    public HandshakeTransportState State { get; private set; } = HandshakeTransportState.Idle;

    public HawVersion? NegotiatedVersion => session.NegotiatedVersion;

    public bool StartClient(double now)
    {
        if (IsHost || State != HandshakeTransportState.Idle)
        {
            return false;
        }

        var hello = session.Begin(localSender);
        State = HandshakeTransportState.AwaitingAck;
        phaseStartedAt = now;
        transport.Send(HawHandshakeWire.HelloEnvelope(hello, round, localSender, ++seq));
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
            Notify();
            log?.Invoke($"[HawCore] handshake timed out after {now - phaseStartedAt:0.##}s; falling back to local mode.");
        }
    }

    // Restarts this endpoint with a fresh session and sequence, keeping the current transport.
    // Used after a rejection/timeout or when a new round starts.
    internal void Reset(string? newRound = null)
    {
        Detach();
        ResetSession();
        if (newRound != null)
        {
            round = newRound;
        }
        Attach(transport);
        binding?.Reset();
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
        session.Reset();
        State = HandshakeTransportState.Idle;
        seq = 0;
        phaseStartedAt = double.NaN;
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
            || (messagerID.HasValue && !HawSenderIdentity.Matches(envelope.Sender, messagerID.Value)))
        {
            log?.Invoke("[HawCore] handshake message ignored: outer round/sender mismatch.");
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
                        var ack = session.ReceiveHello(hello, round, localSender);
                        State = ack.Accepted ? HandshakeTransportState.AwaitingReady : HandshakeTransportState.Rejected;
                        transport.Send(HawHandshakeWire.AckEnvelope(ack, round, localSender, ++seq));
                    }
                    break;
                case HawHandshakeWire.AckType when !IsHost:
                    // ACK payload echoes host round + host sender, exactly like the envelope header.
                    if (HawHandshakeWire.TryReadAck(envelope, out var ackValue)
                        && string.Equals(ackValue.Round, envelope.Round, StringComparison.Ordinal)
                        && string.Equals(ackValue.Sender, envelope.Sender, StringComparison.Ordinal))
                    {
                        if (session.ReceiveAck(ackValue, localSender, out var ready))
                        {
                            State = HandshakeTransportState.Ready;
                            transport.Send(HawHandshakeWire.ReadyEnvelope(ready, round, localSender, ++seq));
                        }
                        else
                        {
                            State = HandshakeTransportState.Rejected;
                        }
                    }
                    break;
                case HawHandshakeWire.ReadyType when IsHost:
                    // READY payload echoes client round + client sender, exactly like the envelope header.
                    if (HawHandshakeWire.TryReadReady(envelope, out var readyValue)
                        && string.Equals(readyValue.Round, envelope.Round, StringComparison.Ordinal)
                        && string.Equals(readyValue.Sender, envelope.Sender, StringComparison.Ordinal))
                    {
                        State = session.ReceiveReady(readyValue) ? HandshakeTransportState.Ready : HandshakeTransportState.Rejected;
                    }
                    break;
            }
        }
        catch (Exception error)
        {
            State = HandshakeTransportState.Rejected;
            log?.Invoke("[HawCore] handshake message failed: " + error.GetType().Name);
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
            binding.Apply(State, round, session.RemoteSender ?? string.Empty);
        }
    }
}
