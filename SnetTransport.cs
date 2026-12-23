using System;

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

    // The real SNet send, isolated in its own method so that merely calling Send never touches
    // SNet.Core / IL2CPP types (which throw in an offline process).
    private void SendNative(MessageEnvelope envelope)
    {
        var core = SNet.Core;
        if (core == null || !SNet.IsOnline)
        {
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
    }

    internal void Dispatch(byte[] buffer, int length, ulong messagerID)
    {
        if (!HawNetFrame.Unwrap(buffer, length, out var envelope))
        {
            return;
        }
        if (!HawSenderIdentity.Matches(envelope.Sender, messagerID))
        {
            return;
        }
        Received?.Invoke(envelope);
        ReceivedWithSender?.Invoke(envelope, messagerID);
    }

    // Harmony entry installed by HawCorePlugin.Load and removed on Unload.
    [HarmonyPatch(typeof(SNet_Replication), "RecieveBytes")]
    internal static class ReceivePatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Il2CppStructArray<byte> bytes, uint size, ulong messagerID)
        {
            if (bytes == null)
            {
                return true;
            }
            byte[] buffer = bytes;
            int declared = size > int.MaxValue ? int.MaxValue : (int)size;
            if (!HawNetFrame.LooksLikeHaw(buffer, declared))
            {
                return true;
            }
            try
            {
                HawCorePlugin.Current?.Transport?.Dispatch(buffer, declared, messagerID);
            }
            catch
            {
                // A frame announcing itself as HAWC is consumed even when it cannot be read.
            }
            return false;
        }
    }
}
