using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;

namespace HawCore;

public readonly record struct HostKillEvent(
    ushort GlobalId, ulong KillerLookup, float MaxHealth, byte Cause, bool IsScout, sbyte Sleeping);

// Independent HAWC event type over the existing 0xFFFD/HAWC envelope. Layout is fixed 18 bytes:
// [version:1][globalId:u16][killerLookup:u64][maxHealth:f32][cause:u8][isScout:u8][sleeping:i8]
public static class HostKillWire
{
    public const string EventType = "kill.event";
    public const byte FormatVersion = 1;
    public const int PayloadBytes = 18;
    public const byte CauseUnknown = 0;
    public const byte CauseBullet = 1;
    public const byte CauseMelee = 2;
    public const byte CauseExplosion = 3;
    public const byte CauseFire = 4;
    public const byte CausePush = 5;
    public const byte CauseSentry = 6;
    public const sbyte SleepingUnknown = -1;
    public const sbyte SleepingAwake = 0;
    public const sbyte SleepingAsleep = 1;

    public static byte[] Encode(HostKillEvent e)
    {
        var payload = new byte[PayloadBytes];
        payload[0] = FormatVersion;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(1, 2), e.GlobalId);
        BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(3, 8), e.KillerLookup);
        BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(11, 4), e.MaxHealth);
        payload[15] = e.Cause;
        payload[16] = e.IsScout ? (byte)1 : (byte)0;
        payload[17] = unchecked((byte)e.Sleeping);
        return payload;
    }

    public static bool TryDecode(byte[]? payload, out HostKillEvent e)
    {
        e = default;
        if (payload == null || payload.Length != PayloadBytes || payload[0] != FormatVersion) return false;
        ushort globalId = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(1, 2));
        ulong killer = BinaryPrimitives.ReadUInt64LittleEndian(payload.AsSpan(3, 8));
        float maxHealth = BinaryPrimitives.ReadSingleLittleEndian(payload.AsSpan(11, 4));
        byte cause = payload[15];
        byte scout = payload[16];
        sbyte sleeping = unchecked((sbyte)payload[17]);
        if (globalId == 0 || !float.IsFinite(maxHealth) || maxHealth <= 0f) return false;
        if (cause > CauseSentry || scout > 1) return false;
        if (sleeping != SleepingUnknown && sleeping != SleepingAwake && sleeping != SleepingAsleep) return false;
        e = new HostKillEvent(globalId, killer, maxHealth, cause, scout == 1, sleeping);
        return true;
    }
}

// Owns host-side synchronous kill dispatch (local + capable Ready peers) and client-side
// validated delivery to subscribers. Subscriber exceptions are always isolated.
internal sealed class HostKillDispatcher
{
    public delegate void Callback(long sessionToken, long seq, ushort globalId, ulong killerLookup,
        float maxHealth, byte cause, bool isScout, sbyte sleeping, bool remote);

    private readonly object gate = new();
    private readonly List<Callback> subscribers = new();
    private long sessionToken;
    private long killSeq;
    private bool active;
    private bool isHost;
    private string round = string.Empty;
    private string sender = string.Empty;
    private Func<MessageEnvelope, bool>? sendToPeers;
    private Action<string>? log;

    private readonly Action<ushort, ulong, float, byte, bool, sbyte> captureSink;
    // Bound to HostKillCapture.Sink by the active host session; checked by ConsumerApi.HostKillCaptureActive.
    internal Action<ushort, ulong, float, byte, bool, sbyte> CaptureSink => captureSink;

    public HostKillDispatcher()
    {
        captureSink = OnCapture;
    }

    public IDisposable Subscribe(Action<long, long, ushort, ulong, float, byte, bool, sbyte, bool> callback)
    {
        if (callback == null) throw new ArgumentNullException(nameof(callback));
        Callback wrapped = (token, seq, globalId, killer, maxHealth, cause, scout, sleeping, remote) =>
            callback(token, seq, globalId, killer, maxHealth, cause, scout, sleeping, remote);
        lock (gate) subscribers.Add(wrapped);
        return new Subscription(this, wrapped);
    }

    internal void BeginSession(long token, string sessionRound, string localSender,
        Func<MessageEnvelope, bool>? send, Action<string>? diagnosticLog)
    {
        lock (gate)
        {
            sessionToken = token;
            round = sessionRound ?? string.Empty;
            sender = localSender ?? string.Empty;
            isHost = true;
            active = token != 0L;
            killSeq = 0;
            sendToPeers = send;
            log = diagnosticLog;
        }
    }

    internal void BeginClientSession(string sessionRound, string hostSender, Action<string>? diagnosticLog)
    {
        lock (gate)
        {
            sessionToken = 0;
            round = sessionRound ?? string.Empty;
            sender = hostSender ?? string.Empty;
            isHost = false;
            active = true;
            killSeq = 0;
            sendToPeers = null;
            log = diagnosticLog;
        }
    }

    internal void EndSession()
    {
        lock (gate)
        {
            active = false;
            isHost = false;
            sessionToken = 0;
            killSeq = 0;
            round = string.Empty;
            sender = string.Empty;
            sendToPeers = null;
            log = null;
        }
    }

    private void OnCapture(ushort globalId, ulong killerLookup, float maxHealth, byte cause, bool isScout, sbyte sleeping)
    {
        DispatchLocal(new HostKillEvent(globalId, killerLookup, maxHealth, cause, isScout, sleeping));
    }

    // Called synchronously inside the capture/death hook; never waits for Ready peers or subscribers.
    internal void DispatchLocal(HostKillEvent e)
    {
        long token;
        long seq;
        string eventRound;
        string eventSender;
        Func<MessageEnvelope, bool>? send;
        lock (gate)
        {
            if (!active || !isHost || sessionToken == 0L) return;
            token = sessionToken;
            seq = ++killSeq;
            eventRound = round;
            eventSender = sender;
            send = sendToPeers;
        }
        Deliver(token, seq, e, false);
        // globalId==0 is a local host confirmation only: never leaves this machine.
        if (e.GlobalId == 0) return;
        var envelope = new MessageEnvelope(Protocol.Version, Protocol.HawCoreNamespace, HostKillWire.EventType,
            eventRound, eventSender, seq, token, HostKillWire.Encode(e));
        if (send == null) return;
        try { send(envelope); }
        catch (Exception error)
        {
            HawNetDiagnostics.Increment(ref HawNetDiagnostics.KillRejected);
            HawNetDiagnostics.Log($"kill send failed ({error.GetType().Name})", log);
        }
    }

    // Called on the receiving host after physical sender, round, token and format checks.
    internal bool TryDispatchRemote(MessageEnvelope envelope, HawCoreService service)
    {
        if (envelope.Type != HostKillWire.EventType || envelope.Seq <= 0
            || envelope.Haw != Protocol.Version
            || !string.Equals(envelope.Ns, Protocol.HawCoreNamespace, StringComparison.Ordinal)) return false;
        long token;
        bool hostRole;
        string eventRound;
        string eventSender;
        lock (gate)
        {
            if (!active) return false;
            token = sessionToken;
            hostRole = isHost;
            eventRound = round;
            eventSender = sender;
        }
        if (hostRole || !string.Equals(envelope.Round, eventRound, StringComparison.Ordinal)
            || !HawNetworkCoordinator.SameSender(envelope.Sender, eventSender)) return false;
        HawNetDiagnostics.Increment(ref HawNetDiagnostics.KillReceived);
        // Validate Ready, negotiated kill capability, wire format and fields before any token
        // adoption so malformed or pre-handshake kills cannot pollute a legitimate session.
        if (service.State != ConnectionState.Ready || !service.KillCapable
            || !HostKillWire.TryDecode(envelope.Payload, out var e)
            || e.GlobalId == 0
            || !service.ValidateKillToken(envelope.Ack)
            || !service.AcceptMessage(envelope, true, out _))
        {
            HawNetDiagnostics.Increment(ref HawNetDiagnostics.KillRejected);
            return false;
        }
        HawNetDiagnostics.Increment(ref HawNetDiagnostics.KillAccepted);
        Deliver(envelope.Ack, envelope.Seq, e, true);
        return true;
    }

    private void Deliver(long token, long seq, HostKillEvent e, bool remote)
    {
        Callback[] snapshot;
        lock (gate) snapshot = subscribers.ToArray();
        for (int i = 0; i < snapshot.Length; i++)
        {
            try
            {
                snapshot[i](token, seq, e.GlobalId, e.KillerLookup, e.MaxHealth, e.Cause, e.IsScout, e.Sleeping, remote);
            }
            catch
            {
                // A faulty subscriber must not block other subscribers or the network send.
            }
        }
    }

    private sealed class Subscription : IDisposable
    {
        private readonly HostKillDispatcher owner;
        private Callback? handler;
        public Subscription(HostKillDispatcher owner, Callback handler)
        {
            this.owner = owner;
            this.handler = handler;
        }
        public void Dispose()
        {
            var current = Interlocked.Exchange(ref handler, null);
            if (current == null) return;
            lock (owner.gate) owner.subscribers.Remove(current);
        }
    }
}
