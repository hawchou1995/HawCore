using System;
using System.Collections.Generic;

namespace HawCore;

/// <summary>One member the game lists in the current session.</summary>
public readonly struct HawLobbyMember
{
    public HawLobbyMember(ulong id, bool isBot)
    {
        Id = id;
        IsBot = isBot;
    }

    public ulong Id { get; }

    public bool IsBot { get; }
}

/// <summary>
/// One peer of the current session, as the dispatching side sees it: its stable id, whether the game lists it in
/// this session, and the capability text that peer published about itself (null when it published nothing).
/// </summary>
public readonly struct HawLobbyPeer
{
    public HawLobbyPeer(ulong id, bool inSession, string? capability)
    {
        Id = id;
        InSession = inSession;
        Capability = capability;
    }

    public ulong Id { get; }

    public bool InSession { get; }

    public string? Capability { get; }
}

/// <summary>
/// The lobby operations one sharing session needs. The production implementation talks to SNet and Steam
/// (<see cref="SteamHawLobbyBackend"/>); the regression suite supplies a recording double.
/// </summary>
public interface IHawLobbyBackend
{
    /// <summary>Reads the current lobby and this machine's own Steam id; false when there is no Steam session.</summary>
    bool TryGetScope(out ulong lobbyId, out ulong selfId);

    /// <summary>True while the game still holds the given lobby.</summary>
    bool IsInLobby(ulong lobbyId);

    /// <summary>Players the game lists in the current session (bots included).</summary>
    IReadOnlyList<HawLobbyMember>? GetSessionMembers();

    /// <summary>Reads one lobby-member-data value under the given key; null/empty when nothing was published.</summary>
    string? GetMemberData(ulong lobbyId, ulong memberId, string key);

    /// <summary>Writes this machine's lobby-member-data value under the given key.</summary>
    void SetMemberData(ulong lobbyId, string key, string value);

    /// <summary>Accepts a Steam P2P session with one peer.</summary>
    void AcceptPeer(ulong peerId);

    /// <summary>Raised when Steam reports an incoming P2P session request from a teammate.</summary>
    event Action<ulong>? SessionRequested;
}

/// <summary>
/// Generic Steam lobby capability discovery, per-teammate handshake state, session scope and delivery management for
/// an installed-peer sharing feature. It owns:
/// <list type="bullet">
/// <item><b>who</b>: a capability each machine publishes about itself under the feature's own lobby-data key; a peer
/// counts as handshake-ready only when the game lists it in this session and its published value names this feature's
/// namespace with its own Steam id;</item>
/// <item><b>scope</b>: one cached answer for "are we in a Steam lobby, which lobby, which account", with the published
/// value taken back and the peer snapshot dropped on a session exit or lobby/account change;</item>
/// <item><b>handshake</b>: the per-teammate exchange is the capability text (sender id + the random value the peer
/// wants echoed); <see cref="IsHandshakeReady"/> exposes the verified peer value, <see cref="AcceptCompatibleRequest"/>
/// opens the P2P route only for a member that is still listed and publishes a valid capability;</item>
/// <item><b>publish ledger</b>: the capability text is only rebuilt when (lobby, account, nonce) changed.</item>
/// </list>
/// It keeps no clock and decides no rhythm: <see cref="HawShareGate"/> owns the per-frame budget, and the domain
/// wire format (magic, packet layout, nonce echo place) stays with the consumer.
/// </summary>
public sealed class HawLobbySharingSession : IDisposable
{
    private readonly IHawLobbyBackend backend;
    private readonly string capabilityNamespace;
    private readonly Action<Exception>? onFailure;
    private readonly Func<bool>? acceptRequests;
    private readonly HawPublishLedger published;
    private readonly List<HawLobbyPeer> roster = new();
    private readonly List<ulong> installedIds = new();
    private readonly List<ulong> previousInstalledIds = new();
    private ulong lobbyId;
    private ulong selfId;
    private bool inSession;
    private bool disposed;

    public HawLobbySharingSession(IHawLobbyBackend backend, string capabilityNamespace, Action<Exception>? onFailure = null, Func<bool>? acceptRequests = null)
    {
        this.backend = backend ?? throw new ArgumentNullException(nameof(backend));
        if (string.IsNullOrWhiteSpace(capabilityNamespace))
            throw new ArgumentException("Capability namespace is required.", nameof(capabilityNamespace));
        this.capabilityNamespace = capabilityNamespace;
        this.onFailure = onFailure;
        this.acceptRequests = acceptRequests;
        published = new HawPublishLedger(capabilityNamespace);
        if (acceptRequests != null)
            backend.SessionRequested += OnSessionRequested;
    }

    /// <summary>The lobby-data key that carries this feature's capability; the game and other mods use their own keys.</summary>
    public string MemberKey => capabilityNamespace;

    /// <summary>Peers of the current session, with what each published. Empty when this machine is not in a session.</summary>
    public IReadOnlyList<HawLobbyPeer> Peers => roster;

    /// <summary>Whether the last probe found a live Steam session. Managed state only, no native call.</summary>
    public bool InSession => inSession;

    public ulong LobbyId => lobbyId;

    public ulong SelfId => selfId;

    /// <summary>Peers of the current roster that published this feature's capability; zero means no peer worth reading from.</summary>
    public int InstalledPeers { get; private set; }

    /// <summary>Increments whenever the set of installed peers changes, so a gate can tell "same peers" from a peer came or went.</summary>
    public int RosterEpoch { get; private set; }

    /// <summary>Whether the value this machine stands behind is not the one it wrote into the lobby it is in now.</summary>
    public bool NeedsPublish(ulong nonce) => !published.IsCurrent(lobbyId, selfId, nonce);

    /// <summary>
    /// Reads the published capabilities of the session this machine is already known to be in. A peer counts only when
    /// the game lists it in this session <em>and</em> its published value names this feature's namespace with its own id.
    /// Uses the cached scope (<see cref="ProbeScope"/>); one member-data read per listed player and nothing else.
    /// </summary>
    public int RefreshRoster()
    {
        roster.Clear();
        if (lobbyId == 0UL || selfId == 0UL)
        {
            ForgetRoster();
            return 0;
        }

        try
        {
            IReadOnlyList<HawLobbyMember>? players = backend.GetSessionMembers();
            if (players == null)
            {
                ForgetRoster();
                return 0;
            }

            installedIds.Clear();
            for (int index = 0; index < players.Count; index++)
            {
                HawLobbyMember member = players[index];
                ulong lookup = member.Id;
                if (lookup == 0UL || member.IsBot)
                    continue;

                string? capability = null;
                try
                {
                    capability = backend.GetMemberData(lobbyId, lookup, capabilityNamespace);
                }
                catch (Exception exception)
                {
                    ReportFailure(exception);
                }

                roster.Add(new HawLobbyPeer(lookup, true, capability));

                // Only another installed machine counts: this machine is in the roster too.
                if (lookup != selfId && HawCapability.TryParse(capabilityNamespace, capability!, lookup, out _, out _))
                    installedIds.Add(lookup);
            }
        }
        catch (Exception exception)
        {
            ReportFailure(exception);
            roster.Clear();
            installedIds.Clear();
        }

        UpdateInstalledPeers();
        return roster.Count;
    }

    private void UpdateInstalledPeers()
    {
        bool changed = installedIds.Count != previousInstalledIds.Count;
        if (!changed)
        {
            for (int index = 0; index < installedIds.Count; index++)
            {
                if (installedIds[index] != previousInstalledIds[index])
                {
                    changed = true;
                    break;
                }
            }
        }

        previousInstalledIds.Clear();
        previousInstalledIds.AddRange(installedIds);
        InstalledPeers = installedIds.Count;

        if (changed)
            RosterEpoch++;
    }

    /// <summary>
    /// Whether <paramref name="peerId"/> is listed in this session and published a valid capability for itself
    /// (the per-teammate handshake is complete for that peer).
    /// </summary>
    public bool IsHandshakeReady(ulong peerId, out ulong peerNonce)
    {
        peerNonce = 0UL;
        if (peerId == 0UL || peerId == selfId)
            return false;

        for (int index = 0; index < roster.Count; index++)
        {
            HawLobbyPeer peer = roster[index];
            if (peer.Id == peerId && peer.InSession
                && HawCapability.TryParse(capabilityNamespace, peer.Capability!, peerId, out _, out peerNonce))
                return true;
        }

        return false;
    }

    /// <summary>Publishes this machine's capability and the random value it expects echoed, when the triple changed.</summary>
    public bool Publish(ulong nonce)
    {
        if (nonce == 0UL || lobbyId == 0UL || selfId == 0UL)
            return false;

        if (published.IsCurrent(lobbyId, selfId, nonce))
            return true;

        string? value = published.Describe(lobbyId, selfId, nonce);
        if (value == null)
            return false;

        try
        {
            backend.SetMemberData(lobbyId, capabilityNamespace, value);
            published.Commit(lobbyId, selfId, nonce);
            return true;
        }
        catch (Exception exception)
        {
            ReportFailure(exception);
            return false;
        }
    }

    /// <summary>Takes this machine's capability back when the session ends. Invalidates the record before addressing the lobby.</summary>
    public void Withdraw()
    {
        if (!published.HasValue)
            return;

        ulong lobby = published.Invalidate();
        if (lobby == 0UL)
            return;

        try
        {
            backend.SetMemberData(lobby, capabilityNamespace, string.Empty);
        }
        catch (Exception exception)
        {
            ReportFailure(exception);
        }
    }

    /// <summary>Forgets everything about the previous session (roster, published value, cached lobby).</summary>
    public void Reset()
    {
        roster.Clear();
        installedIds.Clear();
        previousInstalledIds.Clear();
        InstalledPeers = 0;
        RosterEpoch++;
        Withdraw();
        lobbyId = 0UL;
        selfId = 0UL;
        inSession = false;
    }

    /// <summary>Drops the peer snapshot without reading anything.</summary>
    public void ForgetRoster()
    {
        if (roster.Count == 0 && installedIds.Count == 0 && InstalledPeers == 0)
            return;

        roster.Clear();
        installedIds.Clear();
        previousInstalledIds.Clear();
        InstalledPeers = 0;
        RosterEpoch++;
    }

    /// <summary>
    /// The session's only native scope read. It reads the session, the lobby and this machine's account, leaves the
    /// answer in <see cref="InSession"/> / <see cref="LobbyId"/> / <see cref="SelfId"/>, and - when there is no session
    /// any more - takes the published capability back through <see cref="SyncSessionScope"/>.
    /// </summary>
    public bool ProbeScope()
    {
        bool found;
        ulong lobby = 0UL;
        ulong self = 0UL;
        try
        {
            found = backend.TryGetScope(out lobby, out self);
        }
        catch (Exception exception)
        {
            ReportFailure(exception);
            found = false;
        }

        ApplyScope(found, lobby, self);
        return found;
    }

    private void ApplyScope(bool found, ulong lobby, ulong self)
    {
        if (found && (lobbyId != lobby || selfId != self))
        {
            Withdraw();
            ForgetRoster();
        }

        inSession = found;
        lobbyId = found ? lobby : 0UL;
        selfId = found ? self : 0UL;

        if (!found)
            SyncSessionScope();
    }

    /// <summary>Called when a probe found no session: withdraw the capability and drop the roster and cache.</summary>
    public void SyncSessionScope()
    {
        if (published.HasValue || roster.Count > 0 || InstalledPeers > 0)
            Reset();
    }

    /// <summary>
    /// Accepts the P2P route or the Steam session request of <paramref name="sender"/> only when the session is live,
    /// the game still lists it and re-reads a valid capability for that exact member.
    /// </summary>
    public void AcceptCompatibleRequest(ulong sender)
    {
        try
        {
            if (sender == 0UL || sender == selfId || !inSession || lobbyId == 0UL || !backend.IsInLobby(lobbyId))
                return;

            IReadOnlyList<HawLobbyMember>? players = backend.GetSessionMembers();
            if (players == null)
                return;

            for (int index = 0; index < players.Count; index++)
            {
                HawLobbyMember member = players[index];
                if (member.Id != sender || member.IsBot)
                    continue;

                string? capability = backend.GetMemberData(lobbyId, sender, capabilityNamespace);
                if (HawCapability.TryParse(capabilityNamespace, capability!, sender, out _, out _))
                    backend.AcceptPeer(sender);
                return;
            }
        }
        catch (Exception exception)
        {
            ReportFailure(exception);
        }
    }

    private void OnSessionRequested(ulong sender)
    {
        if (acceptRequests == null || !acceptRequests())
            return;

        AcceptCompatibleRequest(sender);
    }

    private void ReportFailure(Exception exception)
    {
        try
        {
            onFailure?.Invoke(exception);
        }
        catch
        {
            // Failure reporting must never throw into the session code.
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        if (acceptRequests != null)
            backend.SessionRequested -= OnSessionRequested;
    }
}
