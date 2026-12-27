using System;
using System.Collections.Concurrent;
using System.Threading;

using System.Globalization;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SNetwork;

namespace HawCore;

// Real GTFO SNet transport: frames are key 0xFFFD + magic "HAWC" + MessageEnvelope JSON over the
// game's byte channel. SendBytes uses SNet.Core (SNetwork.SNet_Core); the Harmony prefix on
// SNet_Replication.RecieveBytes consumes ONLY 0xFFFD/HAWC frames and returns true for everything
// else, so CombatPanel v8 (0xFFFE/CMPL) and game traffic pass untouched.
internal static class HawSenderIdentity
{
    // The protocol sender string must name the real SNet sender (Lookup/messagerID), in decimal
    // or hex form. Arbitrary claimed labels are rejected on the production transport path.
    internal static bool Matches(string? sender, ulong messagerID)
    {
        if (string.IsNullOrWhiteSpace(sender) || messagerID == 0UL)
        {
            return false;
        }
        if (!ulong.TryParse(sender, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            && !ulong.TryParse(sender, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out parsed))
        {
            return false;
        }
        return parsed == messagerID;
    }
}

public sealed class SnetTransport : IHawTransport
{
    private readonly SNet_Player? target;

    // Outbound test double (tests only), observed by SnetTransport.Send before the real SNet path.
    internal Action<MessageEnvelope>? SendTestDouble;

    // Production-only sender-aware stream carrying the real SNet messagerID; HandshakeTransport
    // subscribes here so envelope.Sender is checked against the physical sender.
    internal event Action<MessageEnvelope, ulong>? ReceivedWithSender;
    // Targeted test double (tests only): observes the negotiated peer set before the real SNet path.
    internal Action<MessageEnvelope, IReadOnlyCollection<string>>? SendToTestDouble;
    // Bounded, identity-free receipts. Receive-thread paths only increment counters; the log
    // sink is touched exclusively on the Unity main thread inside Pump().
    internal static Action<string>? DiagnosticLog = null;
    internal static int HawFramesSeen, HelloSent, AckSent, ReadySent, OtherSent;
    internal static int HelloReceived, AckReceived, ReadyReceived, OtherReceived;
    internal static int DecodeRejected, IdentityRejected, QueueDropped, NoTarget, TargetMissing;
    private const int ReceiptSend = 1, ReceiptRecv = 2, ReceiptReject = 4, ReceiptNoTarget = 8;
    private static int receiptMask;
    private static int emittedMask;

    internal static void ResetReceipts()
    {
        HawFramesSeen = HelloSent = AckSent = ReadySent = OtherSent = 0;
        HelloReceived = AckReceived = ReadyReceived = OtherReceived = 0;
        DecodeRejected = IdentityRejected = QueueDropped = NoTarget = TargetMissing = 0;
        Volatile.Write(ref receiptMask, 0);
        emittedMask = 0;
    }

    private static void MarkReceipt(int bit)
    {
        int mask = Volatile.Read(ref receiptMask);
        if ((mask & bit) == 0) Volatile.Write(ref receiptMask, mask | bit);
    }
    private static void Count(ref int counter, int bit)
    {
        Interlocked.Increment(ref counter);
        MarkReceipt(bit);
    }

    private static void RecordSent(string? type)
    {
        if (type == HawHandshakeWire.HelloType) Interlocked.Increment(ref HelloSent);
        else if (type == HawHandshakeWire.AckType) Interlocked.Increment(ref AckSent);
        else if (type == HawHandshakeWire.ReadyType) Interlocked.Increment(ref ReadySent);
        else Interlocked.Increment(ref OtherSent);
        MarkReceipt(ReceiptSend);
    }

    private static void RecordReceived(string? type)
    {
        if (type == HawHandshakeWire.HelloType) Interlocked.Increment(ref HelloReceived);
        else if (type == HawHandshakeWire.AckType) Interlocked.Increment(ref AckReceived);
        else if (type == HawHandshakeWire.ReadyType) Interlocked.Increment(ref ReadyReceived);
        else Interlocked.Increment(ref OtherReceived);
        MarkReceipt(ReceiptRecv);
    }

    // Main-thread only: at most one line per Pump and four lines per session, no SID or round.
    private static void EmitReceipts()
    {
        int pending = Volatile.Read(ref receiptMask) & ~emittedMask;
        if (pending == 0) return;
        int bit = pending & -pending;
        emittedMask |= bit;
        string line = bit switch
        {
            ReceiptSend => $"[HawCore] HAWC receipt send: hello={HelloSent} ack={AckSent} ready={ReadySent} other={OtherSent}",
            ReceiptRecv => $"[HawCore] HAWC receipt recv: hello={HelloReceived} ack={AckReceived} ready={ReadyReceived} other={OtherReceived} frames={HawFramesSeen}",
            ReceiptReject => $"[HawCore] HAWC receipt reject: decode={DecodeRejected} identity={IdentityRejected} queue={QueueDropped}",
            _ => $"[HawCore] HAWC receipt target: no-target={NoTarget} target-missing={TargetMissing}"
        };
        var sink = DiagnosticLog;
        if (sink != null) { try { sink(line); } catch { } }
        else { try { HawCorePlugin.Current?.Log.LogInfo(line); } catch { } }
    }

    private const int MaxPendingFrames = 256;
    private static readonly ConcurrentQueue<PendingFrame> pending = new();
    private static int pendingEpoch;

    private readonly struct PendingFrame
    {
        public readonly byte[] Buffer;
        public readonly int Length;
        public readonly ulong Sender;
        public readonly int Epoch;

        public PendingFrame(byte[] buffer, int length, ulong sender, int epoch)
        {
            Buffer = buffer;
            Length = length;
            Sender = sender;
            Epoch = epoch;
        }
    }

    public SnetTransport(SNet_Player? target = null)
    {
        this.target = target;
    }

    public event Action<MessageEnvelope>? Received;

    public void Send(MessageEnvelope envelope)
    {
        if (envelope.Payload == null)
        {
            return;
        }
        RecordSent(envelope.Type);

        // Test double (tests only): when set, deliver to the callback and return before any real
        // SNet call, so a handshake ACK can be observed in an offline process. Production never
        // assigns it and always goes through SendNative.
        var sink = SendTestDouble;
        if (sink != null)
        {
            sink(envelope);
            return;
        }

        SendNative(envelope);
    }

    public void SendTo(MessageEnvelope envelope, IReadOnlyCollection<string> senders)
    {
        if (envelope.Payload == null) return;
        RecordSent(envelope.Type);
        var targeted = SendToTestDouble;
        if (targeted != null)
        {
            targeted(envelope, senders);
            return;
        }
        var sink = SendTestDouble;
        if (sink != null)
        {
            sink(envelope);
            return;
        }
        SendNativeTo(envelope, senders);
    }

    internal static void EnqueueFrame(byte[] buffer, int length, ulong messagerID)
    {
        if (buffer == null || length <= 0 || length > buffer.Length) return;
        if (pending.Count >= MaxPendingFrames)
        {
            Count(ref QueueDropped, ReceiptReject);
            return;
        }
        pending.Enqueue(new PendingFrame(buffer, length, messagerID, Volatile.Read(ref pendingEpoch)));
    }

    // Main-thread drain: queued frames are parsed and dispatched only on the Unity thread.
    public void Pump()
    {
        int epoch = Volatile.Read(ref pendingEpoch);
        while (pending.TryDequeue(out var frame))
        {
            if (frame.Epoch != epoch) continue;
            try { Dispatch(frame.Buffer, frame.Length, frame.Sender); } catch { }
        }
        EmitReceipts();
    }

    // Session switch: queued frames from the previous session are discarded, never replayed.
    public static void ResetPending()
    {
        Interlocked.Increment(ref pendingEpoch);
        while (pending.TryDequeue(out _)) { }
    }

    // The real SNet send, isolated in its own method so that merely calling Send never touches
    // SNet.Core / IL2CPP types (which throw in an offline process).
    private void SendNative(MessageEnvelope envelope)
    {
        var core = SNet.Core;
        if (core == null || !SNet.IsOnline)
        {
            Count(ref NoTarget, ReceiptNoTarget);
            return;
        }

        byte[] frame = HawNetFrame.Wrap(envelope);
        Il2CppStructArray<byte> bytes = frame;
        var channelType = SNet_ChannelType.GameOrderCritical;
        SNet.GetSendSettings(ref channelType, out SNet_SendGroup _, out SNet_SendQuality quality, out int channel);
        if (target != null)
        {
            core.SendBytes(bytes, quality, channel, target);
            return;
        }
        var players = SNet.LobbyPlayers;
        if (players != null && players.Count > 0)
        {
            core.SendBytes(bytes, quality, channel, players);
        }
        else
        {
            Count(ref NoTarget, ReceiptNoTarget);
        }
    }

    private void SendNativeTo(MessageEnvelope envelope, IReadOnlyCollection<string> senders)
    {
        if (senders == null || senders.Count == 0)
        {
            Count(ref TargetMissing, ReceiptNoTarget);
            return;
        }
        var core = SNet.Core;
        if (core == null || !SNet.IsOnline)
        {
            Count(ref NoTarget, ReceiptNoTarget);
            return;
        }
        var players = SNet.LobbyPlayers;
        if (players == null || players.Count == 0)
        {
            Count(ref NoTarget, ReceiptNoTarget);
            return;
        }
        var targets = new Il2CppSystem.Collections.Generic.List<SNet_Player>();
        for (int i = 0; i < players.Count; i++)
        {
            var player = players[i];
            if (player == null) continue;
            ulong lookup = player.Lookup;
            foreach (var sender in senders)
            {
                if (HawSenderIdentity.Matches(sender, lookup))
                {
                    targets.Add(player);
                    break;
                }
            }
        }
        if (targets.Count == 0)
        {
            Count(ref TargetMissing, ReceiptNoTarget);
            return;
        }
        byte[] frame = HawNetFrame.Wrap(envelope);
        Il2CppStructArray<byte> bytes = frame;
        var channelType = SNet_ChannelType.GameOrderCritical;
        SNet.GetSendSettings(ref channelType, out SNet_SendGroup _, out SNet_SendQuality quality, out int channel);
        if (targets.Count == 1)
        {
            core.SendBytes(bytes, quality, channel, targets[0]);
            return;
        }
        core.SendBytes(bytes, quality, channel, targets);
    }

    internal void Dispatch(byte[] buffer, int length, ulong messagerID)
    {
        if (!HawNetFrame.Unwrap(buffer, length, out var envelope))
        {
            Count(ref DecodeRejected, ReceiptReject);
            return;
        }
        if (!HawSenderIdentity.Matches(envelope.Sender, messagerID))
        {
            Count(ref IdentityRejected, ReceiptReject);
            return;
        }
        RecordReceived(envelope.Type);
        Received?.Invoke(envelope);
        ReceivedWithSender?.Invoke(envelope, messagerID);
    }

    // Harmony entry installed by HawCorePlugin.Load and removed on Unload.
    [HarmonyPatch(typeof(SNet_Replication), "RecieveBytes")]
    internal static class ReceivePatch
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.High)]
        [HarmonyWrapSafe]
        private static bool Prefix(Il2CppStructArray<byte> bytes, uint size, ulong messagerID)
        {
            if (bytes == null)
            {
                return true;
            }
            byte[] buffer;
            try
            {
                buffer = bytes;
            }
            catch
            {
                return true;
            }
            int declared = size > int.MaxValue ? int.MaxValue : (int)size;
            return ReceiveBytes(buffer, declared, messagerID);
        }

        // Pure managed receive path shared with the Harmony prefix so offline tests exercise
        // the exact HAWC framing and receipt counters without initializing the IL2CPP runtime.
        internal static bool ReceiveBytes(byte[]? buffer, int declared, ulong messagerID)
        {
            if (buffer == null)
            {
                return true;
            }
            if (!HawNetFrame.LooksLikeHaw(buffer, declared))
            {
                return true;
            }
            Interlocked.Increment(ref HawFramesSeen);
            try
            {
                // Thread boundary: the SNet receive callback only copies pure managed bytes into a
                // lock-free queue. Parsing, game objects and service state stay on the Unity thread
                // (HawNetworkCoordinator.Tick -> SnetTransport.Pump).
                EnqueueFrame(buffer, declared, messagerID);
            }
            catch
            {
                // A frame announcing itself as HAWC is consumed even when it cannot be read.
            }
            return false;
        }
    }
}
