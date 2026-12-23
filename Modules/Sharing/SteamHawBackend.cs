using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SNetwork;
using Steamworks;

namespace HawCore;

/// <summary>
/// Production <see cref="IHawLobbyBackend"/>: SNet session/lobby reads and Steam lobby-member-data writes, plus the
/// P2P session acceptance hook. The Harmony prefix/patch on <c>SNet_Core_STEAM.OnP2PSessionRequest</c> stays a
/// Postfix so the game's own acceptance path is untouched; it only forwards the request to the sharing session.
/// </summary>
public sealed class SteamHawLobbyBackend : IHawLobbyBackend
{
    private static readonly List<HawLobbyMember> Members = new();

    /// <summary>Raised on the game thread when Steam reports an incoming P2P session request.</summary>
    public static event Action<ulong>? AnySessionRequested;

    public event Action<ulong>? SessionRequested
    {
        add => AnySessionRequested += value;
        remove => AnySessionRequested -= value;
    }

    internal static void RaiseAnySessionRequested(ulong sender)
    {
        Delegate? callbacks = AnySessionRequested;
        if (callbacks == null)
            return;

        foreach (Delegate callback in callbacks.GetInvocationList())
        {
            try
            {
                ((Action<ulong>)callback)(sender);
            }
            catch
            {
                // One faulty listener must not block the game's own P2P acceptance path.
            }
        }
    }

    /// <summary>
    /// The lobby this machine is in and its own Steam id, but only when the game's transport really is Steam and the
    /// local player is the same account - otherwise there is no peer to talk to and the session stays silent.
    /// </summary>
    public bool TryGetScope(out ulong lobbyId, out ulong selfId)
    {
        lobbyId = 0UL;
        selfId = 0UL;
        try
        {
            if (!SNet.IsInLobby || SNet.CoreType != SNet_CoreType.Steam)
                return false;

            SNet_Lobby lobby = SNet.Lobby;
            if (lobby == null || lobby.Identifier == null)
                return false;

            ulong steamId = SteamUser.GetSteamID().m_SteamID;
            SNet_Player local = SNet.LocalPlayer;
            if (steamId == 0UL || local == null || local.Lookup != steamId)
                return false;

            lobbyId = lobby.Identifier.ID;
            selfId = steamId;
            return lobbyId != 0UL;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool IsInLobby(ulong lobbyId)
    {
        try
        {
            return SNet.IsInLobby && SNet.Lobby?.Identifier?.ID == lobbyId;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public IReadOnlyList<HawLobbyMember>? GetSessionMembers()
    {
        Members.Clear();
        SNet_SessionHub hub = SNet.SessionHub;
        var players = hub != null ? hub.PlayersInSession : null;
        if (players == null)
            return null;

        for (int index = 0; index < players.Count; index++)
        {
            SNet_Player player = players[index];
            if (player == null)
                continue;

            try
            {
                Members.Add(new HawLobbyMember(player.Lookup, player.IsBot));
            }
            catch (Exception)
            {
                // A dead player handle is simply not a member we can talk to.
            }
        }

        return Members;
    }

    public string? GetMemberData(ulong lobbyId, ulong memberId, string key)
        => SteamMatchmaking.GetLobbyMemberData(new CSteamID(lobbyId), new CSteamID(memberId), key);

    public void SetMemberData(ulong lobbyId, string key, string value)
        => SteamMatchmaking.SetLobbyMemberData(new CSteamID(lobbyId), key, value ?? string.Empty);

    public void AcceptPeer(ulong peerId)
        => SteamNetworking.AcceptP2PSessionWithUser(new CSteamID(peerId));
}

/// <summary>
/// Production <see cref="IHawPeerLink"/>: a dedicated Steam P2P channel the game never reads. The consumer keeps its
/// own wire format and supplies the magic predicate and the full-packet validator, so this channel only enforces the
/// size bounds and hands back a private copy of datagrams that pass the consumer's own decoder.
/// </summary>
public sealed class SteamHawP2PChannel : IHawPeerLink
{
    private readonly int channel;
    private readonly int maxPacketLength;
    private readonly int magicLength;
    private readonly Func<byte[], int, bool> looksLikeOurs;
    private readonly Func<byte[], int, bool> isReadable;
    private readonly Action<Exception>? onFailure;
    private readonly byte[] magicScratch;
    private Il2CppStructArray<byte>? receive;

    public SteamHawP2PChannel(
        int channel,
        int maxPacketLength,
        int magicLength,
        Func<byte[], int, bool> looksLikeOurs,
        Func<byte[], int, bool> isReadable,
        Action<Exception>? onFailure = null)
    {
        if (maxPacketLength <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxPacketLength));
        if (magicLength <= 0 || magicLength > maxPacketLength)
            throw new ArgumentOutOfRangeException(nameof(magicLength));

        this.channel = channel;
        this.maxPacketLength = maxPacketLength;
        this.magicLength = magicLength;
        this.looksLikeOurs = looksLikeOurs ?? throw new ArgumentNullException(nameof(looksLikeOurs));
        this.isReadable = isReadable ?? throw new ArgumentNullException(nameof(isReadable));
        this.onFailure = onFailure;
        magicScratch = new byte[magicLength];
    }

    /// <summary>Datagrams this channel accepted for sending.</summary>
    public int SentDatagrams { get; private set; }

    /// <summary>Datagrams this channel accepted from the transport (magic and decoder both matched).</summary>
    public int ReceivedDatagrams { get; private set; }

    public bool Send(ulong peerId, byte[] payload)
    {
        if (peerId == 0UL || payload == null || payload.Length == 0)
            return false;

        try
        {
            Il2CppStructArray<byte> data = payload;
            if (!SteamNetworking.SendP2PPacket(new CSteamID(peerId), data, (uint)payload.Length, EP2PSend.k_EP2PSendReliable, channel))
                return false;

            SentDatagrams++;
            return true;
        }
        catch (Exception exception)
        {
            ReportFailure(exception);
            return false;
        }
    }

    public bool TryReceive(out ulong senderId, out byte[] payload)
    {
        senderId = 0UL;
        payload = null!;

        try
        {
            if (!SteamNetworking.IsP2PPacketAvailable(out uint available, channel) || available == 0U)
                return false;

            // A datagram that does not fit the format's own maximum cannot be one of ours. It is still read (so it does
            // not stay queued forever) and dropped, without copying anything the consumer would interpret.
            if (available > (uint)maxPacketLength)
            {
                ReadAndDrop(available);
                return false;
            }

            receive ??= new Il2CppStructArray<byte>(maxPacketLength);
            if (!SteamNetworking.ReadP2PPacket(receive, (uint)receive.Length, out uint size, out CSteamID remote, channel))
                return false;

            if (size == 0U || size > (uint)receive.Length)
                return false;

            senderId = remote.m_SteamID;
            if (senderId == 0UL)
                return false;

            if (size < (uint)magicLength)
                return false;

            // Not this consumer's datagram: nothing is copied and nothing is interpreted.
            for (int index = 0; index < magicScratch.Length; index++)
                magicScratch[index] = receive[index];

            if (!looksLikeOurs(magicScratch, magicScratch.Length))
                return false;

            return TryCopyAndAccept(senderId, (int)size, out payload);
        }
        catch (Exception exception)
        {
            ReportFailure(exception);
            return false;
        }
    }

    private bool TryCopyAndAccept(ulong senderId, int size, out byte[] payload)
    {
        payload = null!;
        if (size <= 0 || size > maxPacketLength)
            return false;

        var copy = new byte[size];
        for (int index = 0; index < size; index++)
            copy[index] = receive![index];

        if (!isReadable(copy, copy.Length))
        {
            // Ours but unreadable: consumed and dropped, never handed on and never logged with its content.
            return false;
        }

        payload = copy;
        ReceivedDatagrams++;
        return true;
    }

    private void ReadAndDrop(uint available)
    {
        try
        {
            int size = (int)Math.Min(available, 512 * 1024U);
            var scratch = new Il2CppStructArray<byte>(size);
            SteamNetworking.ReadP2PPacket(scratch, (uint)size, out _, out _, channel);
        }
        catch (Exception exception)
        {
            ReportFailure(exception);
        }
    }

    private void ReportFailure(Exception exception)
    {
        try
        {
            onFailure?.Invoke(exception);
        }
        catch
        {
            // Failure reporting must never throw into the transport code.
        }
    }
}

// The game already pumps this callback; only forward the request so the game's own acceptance path stays intact.
[HarmonyPatch(typeof(SNet_Core_STEAM), nameof(SNet_Core_STEAM.OnP2PSessionRequest))]
internal static class HawSteamSessionRequestPatch
{
    private static void Postfix(P2PSessionRequest_t __0)
        => SteamHawLobbyBackend.RaiseAnySessionRequested(__0.m_steamIDRemote.m_SteamID);
}
