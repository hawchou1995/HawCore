using System;
using System.Collections.Generic;
using CellMenu;
using GameData;
using UnityEngine;
using RandomLevel.Core;

namespace HawChow.RandomLevel
{
    internal enum ApplyOutcome
    {
        /// <summary>Nothing was invoked (a check refused it) - the game was not touched.</summary>
        Refused,
        /// <summary>
        /// Nothing was invoked and nothing is wrong: the native affordance the route needs is not drawn/ready in this
        /// frame (the expedition window has not finished showing the confirmed target, so its host button does not
        /// exist yet). The caller may try again inside its own deadline; it must not report a failure.
        /// </summary>
        NotYet,
        /// <summary>A native handler was invoked and the game has not confirmed yet.</summary>
        Pending,
        /// <summary>A native handler was invoked and the read-back matches.</summary>
        Applied,
    }

    /// <summary>
    /// Applies the chosen expedition through the game's own handlers and nothing else.
    ///
    /// Two routes, chosen from the live facts - never from the page that happens to be on screen:
    /// <list type="bullet">
    /// <item><b>CHANGE</b> - the local player hosts a lobby: the game's own <c>m_changeExpeditionButton</c> handler is
    /// invoked after the window selection has been written (the same thing its own CHANGE button does).</item>
    /// <item><b>PREVIEW</b> - no lobby (a networked <c>NoLobby</c> or a real <c>Offline</c> session): the game's own
    /// <b>expedition icon</b> handler is invoked, i.e. exactly what clicking that icon does; it selects the level and
    /// never joins anything. Once that selection is confirmed, <see cref="TryHost"/> presses the game's own <b>host
    /// button</b> (<c>m_hostButton</c>, the <c>CreateLobbyAndSelectExpedition</c> path) so the player does not have to
    /// press it again - unless <c>General/AutoCreateLobby</c> is off. If the native icon handler cannot be found, the
    /// press is refused instead of falling back to the host button.</item>
    /// </list>
    ///
    /// Order of operations is deliberate:
    /// <list type="number">
    /// <item>real state: <c>SNet.IsInLobby</c> / <c>IsMaster</c>; a lobby this player does not host is refused;</item>
    /// <item>an already-matching native selection or active expedition is reported as applied <b>without invoking
    /// anything</b>, so a committed native state is never overwritten;</item>
    /// <item>the native data, the handler and the window are read <b>before</b> anything is written; the four window
    /// fields are snapshotted so a throwing handler can be rolled back;</item>
    /// <item>only then the selection is written / the icon handler is invoked;</item>
    /// <item>the result is confirmed asynchronously by reading the game state back. A throwing handler restores the
    /// snapshot and reports that honestly (<c>rolled back</c>), never "untouched".</item>
    /// </list>
    /// There is no fallback to the local active-expedition setter and no local "host" call: the mod never starts a
    /// lobby on its own.
    /// </summary>
    internal static class LevelApplier
    {
        private const float ConfirmTimeoutSeconds = 10f;

        internal const string RouteChange = "CHANGE";
        internal const string RoutePreview = "PREVIEW";
        /// Hosted lobby: call the native master selection method with the verified target block id explicitly.
        /// Hosted lobby, target in another local rundown: the same native selection method the game's own CHANGE
        /// callback calls, aimed at the target's block instead of the room's.
        /// </summary>
        internal const string RouteSwitch = "SWITCH";

        /// <summary>No lobby: the game's own host button was invoked for the level the window already shows.</summary>
        internal const string RouteHost = "HOST";

        private sealed class PendingChange
        {
            public string Id;
            public string RundownKey;
            public int Tier;
            public int Index;
            public uint Layout;
            public string Route;
            /// <summary>
            /// Native pointer of the target <c>ExpeditionInTierData</c>, kept for the log only: the identity is a
            /// diagnostic, never a confirmation criterion (the native selection may build a fresh object).
            /// </summary>
            public IntPtr DataPointer;
            /// <summary>
            /// The room the change was issued in: the Steam lobby id (<c>SNet.Lobby.Identifier.ID</c>), read before the
            /// native call. Never the expedition's sessionGUID - the game gives every expedition a new one, so it cannot
            /// identify the room. 0 means "not readable", and a cross-rundown switch is then refused before it is issued.
            /// </summary>
            public ulong RoomId;
            /// <summary>
            /// True when the change was issued while this player hosted a lobby. A change issued in a room is retired as
            /// soon as that room is gone (a leave, a host change, another room): waiting out the full deadline only
            /// produces a false "not confirmed" 10 s later - exactly what the 1.0.4 log shows (issued in room
            /// 109775242742332320, then LeftSessionHub, and the timeout reported `ActiveExpedition is null`, i.e. the
            /// post-leave state, not a verdict about the level).
            /// </summary>
            public bool IssuedInLobby;
            public float Deadline;
        }

        private static PendingChange _pending;

        internal static bool Busy => _pending != null;

        internal static string PendingId => _pending == null ? null : _pending.Id;

        /// <summary>The route the last accepted press took (<see cref="RouteChange"/> / <see cref="RoutePreview"/>).</summary>
        internal static string LastRoute { get; private set; }

        /// <summary>
        /// True when the last refusal was a verdict about the target itself (not a busy confirmation or a transient
        /// read): the caller must then not put that level straight back in front of the queue, or one unusable level
        /// would be re-drawn on every press for ever.
        /// </summary>
        internal static bool LastRefusalIsFinal { get; private set; }

        /// <summary>
        /// Why the last hosted-lobby change took (or refused) the route it did: the pure policy's reason, so the log can
        /// say "same-rundown-native-change" without a block lookup (or name the check that failed).
        /// </summary>
        internal static string LastSwitchReason { get; private set; }

        public static ApplyOutcome TryApply(PlayableLevel target, out string detail)
        {
            detail = string.Empty;
            LastRoute = null;
            LastRefusalIsFinal = false;
            LastSwitchReason = null;
            if (target == null)
            {
                detail = "no target";
                return ApplyOutcome.Refused;
            }
            if (target.Tier < 1 || target.Tier > 5 || target.Index < 0)
            {
                detail = "invalid target tier/index";
                return ApplyOutcome.Refused;
            }

            if (_pending != null)
            {
                // A previous change is still waiting for the game; re-triggering now would issue a second command.
                detail = "a previous change (" + _pending.Id + " via " + _pending.Route
                         + ") is still being confirmed; not re-triggering";
                return ApplyOutcome.Pending;
            }

            bool inLobby;
            try { inLobby = SNetwork.SNet.IsInLobby; }
            catch (Exception error)
            {
                detail = "SNet.IsInLobby unreadable: " + error.GetType().Name;
                return ApplyOutcome.Refused;
            }

            if (inLobby)
            {
                bool master;
                try { master = SNetwork.SNet.IsMaster; }
                catch (Exception error)
                {
                    detail = "SNet.IsMaster unreadable: " + error.GetType().Name;
                    return ApplyOutcome.Refused;
                }
                if (!master)
                {
                    detail = "lobby is not hosted locally: the room is left untouched";
                    return ApplyOutcome.Refused;
                }
            }

            CM_PageRundown_New page = null;
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                page = layer == null ? null : layer.PageRundownNew;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("apply-page", error);
            }
            if (page == null)
            {
                detail = "rundown page unavailable";
                return ApplyOutcome.Refused;
            }

            CM_ExpeditionWindow window = null;
            try { window = page.m_expeditionWindow; }
            catch (Exception error) { Plugin.WarnOnce("apply-window", error); }
            if (window == null)
            {
                detail = "expedition window unavailable";
                return ApplyOutcome.Refused;
            }

            ExpeditionInTierData data = LevelRefs.Get(target.Id);
            if (data == null)
            {
                detail = "native expedition object for " + target.Id + " is not available";
                return ApplyOutcome.Refused;
            }

            uint nativeLayout;
            try { nativeLayout = data.LevelLayoutData; }
            catch (Exception error)
            {
                detail = "native expedition object unreadable: " + error.GetType().Name;
                return ApplyOutcome.Refused;
            }
            if (nativeLayout == 0 || nativeLayout != target.LevelLayoutData)
            {
                detail = "native object/layout mismatch: object=" + nativeLayout + " wanted=" + target.LevelLayoutData;
                return ApplyOutcome.Refused;
            }

            // Route first: the lobby facts decide, and each route only trusts its own read-back. A hosted lobby is
            // answered only by the authoritative active expedition (a window that already shows the level is just the
            // local preview - skipping the native CHANGE would leave the room unchanged); with no lobby only the
            // window selection counts (the active-expedition read-back can be a leftover from a previous session).
            ApplyRoute route = ApplyRoutePolicy.For(inLobby);
            bool activeMatches = AlreadyActive(target, data, out string activeNow);
            bool windowMatches = WindowShows(window, data, target, out string windowNow);
            if (ApplyRoutePolicy.EarlySuccess(route, new RouteProbe(activeMatches, windowMatches)))
            {
                LastRoute = route == ApplyRoute.Change ? RouteChange : RoutePreview;
                detail = route == ApplyRoute.Change
                    ? "already the authoritative active expedition: nothing invoked (" + activeNow + ")"
                    : "the window already selects this expedition: nothing invoked (" + windowNow + ")";
                return ApplyOutcome.Applied;
            }

            if (route != ApplyRoute.Change)
                return TryPreview(target, data, window, page, out detail);

            LocalRundownFacts facts = ReadLocalRundownFacts(target, data);
            // Preserve ordinary CHANGE when the catalog's block and the game's loaded key both agree. The chooser
            // can clear the loaded block even in a live room. That only rules out this callback, which uses it as
            // its fifth argument, and leaves the explicitly addressed native route available.
            if (facts.NativeChangeArgumentMatches &&
                string.Equals(LevelSource.LoadedRundownKey(out _), target.RundownKey, StringComparison.Ordinal))
            {
                LastSwitchReason = LocalRundownSwitchPolicy.ReasonSameRundown;
                return TryChange(target, data, window, page, out detail);
            }

            SwitchRoute decision = LocalRundownSwitchPolicy.Decide(facts, out string why);
            LastSwitchReason = why;
            if (decision == SwitchRoute.Refuse)
            {
                LastRefusalIsFinal = true;
                detail = "hosted switch refused (" + why + "): target=" + target.Id
                         + " wanted layout=" + facts.WantedLayout + " loaded block=" + facts.LoadedBlockId
                         + " target block=" + facts.TargetBlockId + "; nothing was written and nothing was invoked";
                return ApplyOutcome.Refused;
            }
            if (decision == SwitchRoute.SameRundownChange)
                return TryChange(target, data, window, page, out detail);

            // The explicitly addressed route requires a readable Steam lobby id before native selection, so its
            // confirmation can prove the room remained the same. A transient read failure says nothing about the target.
            ulong roomId = RoomId(out string roomWhy);
            if (roomId == 0)
            {
                detail = "hosted switch refused: the Steam lobby identity is unreadable (" + roomWhy
                         + "): target=" + target.Id + " block=" + facts.TargetBlockId
                         + "; nothing was written and nothing was invoked";
                return ApplyOutcome.Refused;
            }
            return TrySwitchRundown(target, data, window, facts, roomId, why, out detail);
        }

        /// <summary>
        /// The identity of the room a change is issued in: the Steam lobby id, never the expedition's sessionGUID (the game
        /// gives every expedition a new one, so it cannot identify the room). 0 with a reason means "not readable".
        /// Also the identity the room step requires before it may call a room created.
        /// </summary>
        internal static ulong RoomId(out string why)
        {
            bool inLobby;
            try
            {
                inLobby = SNetwork.SNet.IsInLobby;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("switch-room-id", error);
                why = "SNet.Lobby unreadable: " + error.GetType().Name;
                return 0;
            }
            TryReadRoomId(inLobby, out ulong id, out why);
            return id;
        }

        /// <summary>
        /// The same read, told apart from a read that FAILED. <paramref name="inLobby"/> is passed in by the caller so a
        /// caller that already sampled the lobby flag does not read it a second time.
        ///
        /// The result is true when SNet answered: the id may still be 0 ("no lobby", or a lobby whose identifier has not
        /// been published yet) - that is a fact. False means the read itself did not answer (a null object, a throw).
        /// An unanswered read is NOT a room that went away, so the room step waits on false instead of cancelling, and a
        /// room is never called created while its current identity goes unanswered.
        /// </summary>
        internal static bool TryReadRoomId(bool inLobby, out ulong id, out string why)
        {
            id = 0;
            if (!inLobby)
            {
                why = "SNet reports no lobby";
                return true;
            }
            try
            {
                SNetwork.SNet_Lobby lobby = SNetwork.SNet.Lobby;
                if (lobby == null)
                {
                    why = "SNet.Lobby is null";
                    return false;
                }
                SNetwork.SNet_LobbyIdentifier identifier = lobby.Identifier;
                if (identifier == null)
                {
                    why = "SNet.Lobby.Identifier is null";
                    return false;
                }
                id = identifier.ID;
                why = "SNet.Lobby.Identifier.ID=" + id;
                return true;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("switch-room-id", error);
                why = "SNet.Lobby unreadable: " + error.GetType().Name;
                return false;
            }
        }

        /// <summary>True when there is no lobby right now (an unreadable SNet counts as "no lobby").</summary>
        private static bool InLobbyNow()
        {
            try { return SNetwork.SNet.IsInLobby; }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// True when the room a pending change was issued in is gone: this player left the lobby, lost the host role, or
        /// is now in a different room. Such a change is <b>retired immediately</b> instead of waiting out the confirmation
        /// deadline - the 1.0.4 log shows why: the switch was issued in room 109775242742332320, the player then left
        /// (<c>LeftSessionHub</c>, state Menu), and only ten seconds later the poll reported "not confirmed
        /// (ActiveExpedition is null)", which is the post-leave state and not a verdict about the level.
        /// Unreadable SNet is never evidence: an unreadable read keeps waiting.
        /// </summary>
        private static bool RoomVanished(PendingChange pending, out string detail)
        {
            detail = string.Empty;
            if (pending == null || !pending.IssuedInLobby) return false;
            bool inLobby;
            bool master;
            try
            {
                inLobby = SNetwork.SNet.IsInLobby;
                master = SNetwork.SNet.IsMaster;
            }
            catch (Exception error)
            {
                detail = "SNet unreadable: " + error.GetType().Name;
                return false;
            }
            if (!inLobby)
            {
                detail = "this player is no longer in a lobby, so the room the change was issued in is gone";
                return true;
            }
            if (!master)
            {
                detail = "this player is no longer the host of the room the change was issued in";
                return true;
            }
            if (pending.RoomId == 0) return false;
            ulong now = RoomId(out string why);
            if (now != 0 && now != pending.RoomId)
            {
                detail = "the room changed (issued in " + pending.RoomId + ", now " + now + "; " + why + ")";
                return true;
            }
            return false;
        }

        /// <summary>
        /// True when the change is still being observed in the room it was issued in and this player still hosts. Used for
        /// the cross-rundown route only: the ordinary CHANGE route keeps its previous confirmation (authoritative
        /// expedition + rundown key), so nothing about it changes.
        /// </summary>
        private static bool SameRoomAsIssued(PendingChange pending, out string detail)
        {
            detail = string.Empty;
            try
            {
                if (!SNetwork.SNet.IsInLobby)
                {
                    detail = "SNet reports no lobby";
                    return false;
                }
                if (!SNetwork.SNet.IsMaster)
                {
                    detail = "this player is no longer the host";
                    return false;
                }
            }
            catch (Exception error)
            {
                detail = "SNet unreadable: " + error.GetType().Name;
                return false;
            }

            ulong room = RoomId(out string why);
            if (room == 0 || pending.RoomId == 0 || room != pending.RoomId)
            {
                detail = "room mismatch (issued in " + pending.RoomId + ", now " + room + " - " + why + ")";
                return false;
            }
            detail = "same room (" + why + ")";
            return true;
        }

        /// <summary>
        /// The game's own answers for one target, all of them read-only: which local rundown block its key maps to, whether
        /// the key and the block's persistent id round trip, whether that block's own row at (tier, index) really is the
        /// target object with the wanted layout, and the loaded UI block (<c>Globals.Global.RundownIdToLoad</c>),
        /// which the native CHANGE callback passes as its fifth argument.
        /// </summary>
        private static LocalRundownFacts ReadLocalRundownFacts(PlayableLevel target, ExpeditionInTierData data)
        {
            bool localKey = false;
            bool roundTrips = false;
            bool rowMatches = false;
            uint targetBlock = 0;

            // The catalog's own key <-> block pairing first: the game answered that key (page selection button, page icon)
            // while the native string lookup can answer nothing on this profile. Only when the catalog does not hold the
            // key does the native lookup get a chance.
            RundownDataBlock block = null;
            bool haveBlock = LevelSource.TryGetKeyedBlock(target.RundownKey, out block);
            if (!haveBlock)
            {
                try
                {
                    haveBlock = RundownManager.TryGetRundownDataBlock(target.RundownKey, out block) && block != null;
                }
                catch (Exception error)
                {
                    Plugin.WarnOnce("switch-block-" + (target.RundownKey ?? "?"), error);
                }
            }

            if (haveBlock && block != null)
            {
                try
                {
                    targetBlock = block.persistentID;
                }
                catch (Exception error)
                {
                    Plugin.WarnOnce("switch-block-id", error);
                }

                string ownKey = null;
                try { ownKey = RundownManager.GetLocalRundownKey(block); }
                catch (Exception error) { Plugin.WarnOnce("switch-own-key", error); }

                localKey = !string.IsNullOrEmpty(ownKey)
                    ? ownKey.StartsWith("Local", StringComparison.Ordinal)
                    : (!string.IsNullOrEmpty(target.RundownKey) &&
                       target.RundownKey.StartsWith("Local", StringComparison.Ordinal));
                if (localKey && string.Equals(ownKey ?? target.RundownKey, target.RundownKey, StringComparison.Ordinal))
                {
                    uint mapped = 0;
                    try { roundTrips = RundownManager.TryGetIdFromLocalRundownKey(target.RundownKey, out mapped) && mapped == targetBlock; }
                    catch (Exception error) { Plugin.WarnOnce("switch-round-trip", error); }
                }

                // The block must really hold this native object. The raw (tier, index) of a row is not evidence: the
                // catalog calibrates an index bias per block, so the check is identity, not arithmetic.
                try { rowMatches = LevelSource.HoldsExpedition(block, data); }
                catch (Exception error) { Plugin.WarnOnce("switch-row", error); }
            }

            uint loadedBlock = 0;
            try { loadedBlock = Globals.Global.RundownIdToLoad; }
            catch (Exception error) { Plugin.WarnOnce("switch-loaded-block", error); }

            uint wanted = 0;
            try { wanted = data == null ? 0u : data.LevelLayoutData; }
            catch (Exception) { wanted = 0; }

            return new LocalRundownFacts(localKey, roundTrips, rowMatches, wanted, loadedBlock, targetBlock);
        }

        /// <summary>
        /// Explicit target-block route of a hosted room. The native method derives the rundown key from that block's id.
        /// Confirmation still requires the original Steam lobby and local host authority.
        /// </summary>
        private static ApplyOutcome TrySwitchRundown(PlayableLevel target, ExpeditionInTierData data,
            CM_ExpeditionWindow window, LocalRundownFacts facts, ulong roomId, string why, out string detail)
        {
            detail = string.Empty;
            if (target.Tier < 1 || target.Tier > 5 || target.Index < 0)
            {
                LastRefusalIsFinal = true;
                detail = "invalid target tier/index for the native switch: " + target.Id;
                return ApplyOutcome.Refused;
            }
            if (data == null)
            {
                LastRefusalIsFinal = true;
                detail = "native expedition object for " + target.Id + " is not available: nothing invoked";
                return ApplyOutcome.Refused;
            }
            if (window == null)
            {
                LastRefusalIsFinal = true;
                detail = "expedition window unavailable: the target could not be shown before the switch";
                return ApplyOutcome.Refused;
            }

            // Same shape as the game's own CHANGE route: the window shows the target first (the page reads that
            // selection back), and only then the native selection method runs. The snapshot is what keeps a failed
            // switch honest - nothing is left showing a level the room does not run. Writing the window is never
            // evidence of success: confirmation stays the authoritative active expedition in the same room.
            FieldSnapshot before;
            try { before = FieldSnapshot.Take(window); }
            catch (Exception error)
            {
                LastRefusalIsFinal = true;
                detail = "window selection unreadable: " + error.GetType().Name;
                return ApplyOutcome.Refused;
            }

            float now = Now();
            try
            {
                window.m_data = data;
                window.m_tier = (eRundownTier)target.Tier;
                window.m_expIndex = target.Index;
                window.m_rundownKey = target.RundownKey;
            }
            catch (Exception error)
            {
                detail = "could not attach the expedition to the window: " + error.GetType().Name + ": " + error.Message;
                before.Restore(window, detail, out detail);
                return ApplyOutcome.Refused;
            }

            try
            {
                RundownManager.MasterSelectActiveExpedition(eRundownKey.Local, (eRundownTier)target.Tier, target.Index,
                    string.Empty, facts.TargetBlockId);
            }
            catch (Exception error)
            {
                string what = "MasterSelectActiveExpedition threw " + error.GetType().Name + ": " + error.Message;
                // The same semantics as the game's own CHANGE route: a throw after the session already accepted the
                // change is not a failure. If the authoritative active expedition now reports the target (tier, index,
                // layout, that rundown) in this same room, the committed state is kept and nothing is requeued.
                if (ConfirmedSwitch(target, data, roomId, out string committed))
                {
                    LastRoute = RouteSwitch;
                    FinishSwitchPage();
                    detail = what + "; the game already reports the target as the active expedition in the same room ("
                             + committed + "): selection kept, not rolled back, level not requeued";
                    return ApplyOutcome.Applied;
                }
                LastRefusalIsFinal = true;
                before.Restore(window, what, out string rollback);
                detail = what + " (target=" + target.Id + " block=" + facts.TargetBlockId + ", room " + roomId
                         + "): " + rollback;
                return ApplyOutcome.Refused;
            }

            Plugin.LogInfo("hosted switch: " + why + " -> MasterSelectActiveExpedition(Local, tier" + target.Tier
                           + ", index" + target.Index + ", \"\", block " + facts.TargetBlockId + ") for " + target.Id
                           + " (loaded block " + facts.LoadedBlockId + ", Steam lobby " + roomId + ", layout " + facts.WantedLayout + ")");
            return Pending(target, data.Pointer, RouteSwitch, now, "SWITCH", out detail, roomId);
        }

        /// <summary>True when the authoritative active expedition is the target, in the room the switch was issued in.</summary>
        private static bool ConfirmedSwitch(PlayableLevel target, ExpeditionInTierData data, ulong roomId, out string detail)
        {
            var probe = new PendingChange
            {
                Id = target.Id,
                RundownKey = target.RundownKey,
                Tier = target.Tier,
                Index = target.Index,
                Layout = target.LevelLayoutData,
                Route = RouteSwitch,
                DataPointer = data == null ? IntPtr.Zero : data.Pointer,
                RoomId = roomId,
                Deadline = 0f,
            };
            return MatchesActive(probe, out detail);
        }

        /// <summary>
        /// CHANGE route (hosted lobby): write the window selection, then invoke the game's own CHANGE handler. The four
        /// window fields are snapshotted first; a throwing handler restores them and says so.
        /// </summary>
        private static ApplyOutcome TryChange(PlayableLevel target, ExpeditionInTierData data,
            CM_ExpeditionWindow window, CM_PageRundown_New page, out string detail)
        {
            detail = string.Empty;
            CM_Item button;
            try { button = window.m_changeExpeditionButton; }
            catch (Exception error)
            {
                detail = "CHANGE button unreadable: " + error.GetType().Name;
                return ApplyOutcome.Refused;
            }
            if (button == null)
            {
                detail = "CHANGE button unavailable";
                return ApplyOutcome.Refused;
            }

            Il2CppSystem.Action<int> handler;
            try { handler = button.OnBtnPressCallback; }
            catch (Exception error)
            {
                detail = "native handler unreadable: " + error.GetType().Name;
                return ApplyOutcome.Refused;
            }
            if (handler == null)
            {
                detail = "CHANGE button has no native handler";
                return ApplyOutcome.Refused;
            }

            int id = 0;
            try { id = button.ID; } catch (Exception) { }

            FieldSnapshot before;
            try { before = FieldSnapshot.Take(window); }
            catch (Exception error)
            {
                detail = "window selection unreadable: " + error.GetType().Name;
                return ApplyOutcome.Refused;
            }

            float now = Now();
            try
            {
                window.m_data = data;
                window.m_tier = (eRundownTier)target.Tier;
                window.m_expIndex = target.Index;
                window.m_rundownKey = target.RundownKey;
            }
            catch (Exception error)
            {
                detail = "could not attach the expedition to the window: " + error.GetType().Name + ": " + error.Message;
                before.Restore(window, detail, out detail);
                return ApplyOutcome.Refused;
            }

            try
            {
                // The game's own callback, with the chosen expedition already in the window state. No mouse event,
                // no OnBtnPress hold timer, no drop start.
                handler.Invoke(id);
            }
            catch (Exception error)
            {
                string what = "CHANGE handler threw " + error.GetType().Name + ": " + error.Message;
                // The handler can throw after the session already accepted the change. If the game now reports the
                // target as the authoritative active expedition, keep it: roll it back (or requeue the level) only
                // when nothing was committed.
                if (AlreadyActive(target, data, out string committed))
                {
                    LastRoute = RouteChange;
                    detail = what + "; the game already reports the target as active (" + committed
                             + "): selection kept, not rolled back, level not requeued";
                    return ApplyOutcome.Applied;
                }
                // Nothing committed: put the game's own previous selection back and report exactly what happened.
                before.Restore(window, what, out string rollback);
                detail = what + "; " + rollback;
                return ApplyOutcome.Refused;
            }

            return Pending(target, data.Pointer, RouteChange, now, "CHANGE", out detail);
        }

        /// <summary>
        /// PREVIEW route (no lobby): invoke the game's own expedition-icon handler for the target, i.e. what clicking
        /// that icon does. Nothing is hosted, nothing is written into the window by us, and the result is confirmed by
        /// reading the window selection back.
        /// </summary>
        private static ApplyOutcome TryPreview(PlayableLevel target, ExpeditionInTierData data,
            CM_ExpeditionWindow window, CM_PageRundown_New page, out string detail)
        {
            detail = string.Empty;
            CM_ExpeditionIcon_New icon;
            if (!TryFindIcon(page, data, target, out icon, out string why))
            {
                detail = "no native expedition icon for " + target.Id + " (" + why + "): the level is not selected";
                return ApplyOutcome.Refused;
            }

            Il2CppSystem.Action<int> handler;
            try { handler = icon.OnBtnPressCallback; }
            catch (Exception error)
            {
                detail = "icon handler unreadable: " + error.GetType().Name;
                return ApplyOutcome.Refused;
            }
            if (handler == null)
            {
                detail = "the native expedition icon has no handler";
                return ApplyOutcome.Refused;
            }

            int id = 0;
            try { id = icon.ID; } catch (Exception) { }

            float now = Now();
            try
            {
                handler.Invoke(id);
            }
            catch (Exception error)
            {
                detail = "icon handler threw " + error.GetType().Name + ": " + error.Message
                         + "; no window field was written by the mod";
                return ApplyOutcome.Refused;
            }

            return Pending(target, data.Pointer, RoutePreview, now, "PREVIEW", out detail);
        }

        /// <summary>
        /// Starts the lobby for the level the window shows, through the expedition window's own host button - the game's
        /// <c>CM_Utils.CreateLobbyAndSelectExpedition</c> path. It is only ever called after a confirmed preview of
        /// <paramref name="target"/>, with no lobby; it writes no window field and never invokes the change handler.
        ///
        /// The preconditions are the ones the native code really needs, not the page stage: the window must still show
        /// exactly this expedition (the player may have picked another level, or the page may have been navigated away
        /// from), and the window's own host button must be pressable. The page stage is deliberately NOT part of this
        /// test - the confirmation frame logs no stage, and the old "map only" rule read that silence as "do not host"
        /// and left the player in front of the manual create-lobby button. A host button that is not pressable yet is
        /// reported as <see cref="ApplyOutcome.NotYet"/>: the window is still being filled in, and the caller may try
        /// again inside its own deadline instead of declaring the room impossible.
        /// </summary>
        public static ApplyOutcome TryHost(PlayableLevel target, out string detail)
        {
            detail = string.Empty;
            LastRoute = null;
            LastRefusalIsFinal = false;
            LastSwitchReason = null;

            bool inLobby;
            try { inLobby = SNetwork.SNet.IsInLobby; }
            catch (Exception error)
            {
                detail = "SNet.IsInLobby unreadable: " + error.GetType().Name;
                return ApplyOutcome.Refused;
            }
            if (inLobby)
            {
                detail = "already in a lobby: the host button is not needed";
                return ApplyOutcome.Refused;
            }

            CM_PageRundown_New page = null;
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                page = layer == null ? null : layer.PageRundownNew;
            }
            catch (Exception error) { Plugin.WarnOnce("host-page", error); }
            if (page == null)
            {
                detail = "rundown page unavailable";
                return ApplyOutcome.Refused;
            }

            if (target == null)
            {
                detail = "no target: the host button is only pressed for the level the window shows";
                LastRefusalIsFinal = true;
                return ApplyOutcome.Refused;
            }

            CM_ExpeditionWindow window = null;
            try { window = page.m_expeditionWindow; }
            catch (Exception error) { Plugin.WarnOnce("host-window", error); }
            if (window == null)
            {
                detail = "expedition window unavailable";
                return ApplyOutcome.NotYet;
            }

            // The window must still show exactly this expedition: a manual pick, a page change or a stale press would
            // The window must still show exactly this expedition: a manual pick, a page change or a stale press would
            // otherwise start a room for a level the player is no longer looking at. An unreadable window is not a
            // verdict about the level - it is "not yet", so a transient read failure never sends the level to the back
            // of the bag.
            if (!WindowShowsTarget(window, target, out string shown, out bool readable))
            {
                if (!readable)
                {
                    detail = "the window selection is not readable yet (" + shown + ")";
                    return ApplyOutcome.NotYet;
                }
                detail = "the window no longer shows the confirmed target (" + shown + "): no room is started";
                LastRefusalIsFinal = true;
                return ApplyOutcome.Refused;
            }

            CM_TimedButton button = null;
            try { button = window.m_hostButton; }
            catch (Exception error) { Plugin.WarnOnce("host-button", error); }

            // "Can this button really be pressed" is more than `activeInHierarchy`: the native item must be active, its
            // behaviour enabled, its hit box enabled (when it has one) and its press callback bound. The interop evidence
            // for those four is CM_Item.OnBtnPressCallback / CM_Item.m_collider and
            // CM_TimedButton.SetButtonEnabled / SetVisible / DoBtnPress, i.e. the game drives exactly this state.
            // Anything that is merely "not there yet" is NotYet (wait), never a refusal.
            Il2CppSystem.Action<int> handler = null;
            string why = "the window has no host button";
            bool ready = false;
            try
            {
                if (button != null && button.gameObject != null)
                {
                    if (!button.gameObject.activeInHierarchy)
                    {
                        why = "the host button is not active in the hierarchy yet";
                    }
                    else if (!button.enabled)
                    {
                        why = "the host button's behaviour is disabled";
                    }
                    else
                    {
                        BoxCollider2D hit = null;
                        try { hit = button.m_collider; } catch (Exception) { hit = null; }
                        if (hit != null && !hit.enabled)
                        {
                            why = "the host button's collider is disabled";
                        }
                        else
                        {
                            handler = button.OnBtnPressCallback;
                            if (handler == null)
                            {
                                why = "the host button has no press callback bound yet";
                            }
                            else
                            {
                                ready = true;
                                why = "drawn, enabled, hit-testable and bound";
                            }
                        }
                    }
                }
            }
            catch (Exception error)
            {
                why = "the host button is unreadable: " + error.GetType().Name;
            }
            if (!ready)
            {
                detail = "the window's own host button is not pressable yet (" + why + ")";
                return ApplyOutcome.NotYet;
            }

            int id = 0;
            try { id = button.ID; } catch (Exception) { }

            try
            {
                handler.Invoke(id);
            }
            catch (Exception error)
            {
                LastRefusalIsFinal = true;
                detail = "host handler threw " + error.GetType().Name + ": " + error.Message
                         + "; the level stays selected and no room was created";
                return ApplyOutcome.Refused;
            }

            LastRoute = RouteHost;
            detail = "the window's own host button invoked (CreateLobbyAndSelectExpedition); waiting for SNet to report the lobby";
            return ApplyOutcome.Pending;
        }

        private static ApplyOutcome Pending(PlayableLevel target, IntPtr dataPointer, string route, float now, string label,
            out string detail, ulong roomId = 0)
        {
            bool inLobby = InLobbyNow();
            _pending = new PendingChange
            {
                Id = target.Id,
                RundownKey = target.RundownKey,
                Tier = target.Tier,
                Index = target.Index,
                Layout = target.LevelLayoutData,
                Route = route,
                DataPointer = dataPointer,
                // The room the change is issued in, and whether there was one: both routes are retired as soon as that
                // room is gone (see RoomVanished), so the deadline only measures "the game is still answering".
                RoomId = roomId != 0 ? roomId : (inLobby ? RoomId(out _) : 0UL),
                IssuedInLobby = inLobby,
                Deadline = now + ConfirmTimeoutSeconds,
            };
            LastRoute = route;

            if (Matches(_pending, out string immediate))
            {
                _pending = null;
                if (route == RouteSwitch) FinishSwitchPage();
                detail = label + " confirmed on invoke: " + immediate;
                return ApplyOutcome.Applied;
            }

            detail = label + " invoked (id=" + InvocationId(route) + "); waiting up to "
                     + ConfirmTimeoutSeconds.ToString("0") + "s for the game to confirm: " + immediate;
            return ApplyOutcome.Pending;
        }

        /// <summary>Which native entry point a route invoked, as the log should say it.</summary>
        private static string InvocationId(string route)
        {
            if (route == RouteChange) return "change";
            if (route == RouteSwitch) return "master-select";
            return "icon";
        }

        /// <summary>
        /// The page step the game's own CHANGE callback performs after its native selection call (machine code: the
        /// handler ends in <c>MainMenuGuiLayer.ChangePage(CMP_LOADOUT, false)</c>). Our cross-rundown route calls the same
        /// selection method directly, so the navigation is finished here - and only after the game confirmed the change,
        /// so a refused switch never moves the host to another page for nothing.
        /// </summary>
        private static void FinishSwitchPage()
        {
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                if (layer == null)
                {
                    Plugin.WarnOnce("switch-page-finish-missing", new InvalidOperationException(
                        "the main menu layer is gone; the change is confirmed and only the page step is skipped"));
                    return;
                }
                layer.ChangePage(eCM_MenuPage.CMP_LOADOUT, false);
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("switch-page-finish", error);
            }
        }

        /// <summary>
        /// Confirmation poll, called from the main-thread tick. Confirms the pending change as soon as the game reports
        /// it, or retires it on timeout. Never invokes anything again.
        /// </summary>
        public static ApplyOutcome Poll(string pendingId, out string detail)
        {
            detail = string.Empty;
            PendingChange pending = _pending;
            if (pending == null) return ApplyOutcome.Refused;
            if (pendingId != null && pending.Id != pendingId)
            {
                // A room that is gone retires the change at once, even for another press's poll: nothing about a session
                // that no longer exists will ever be confirmed.
                if (RoomVanished(pending, out string goneElsewhere))
                {
                    _pending = null;
                    LastRefusalIsFinal = false;   // not a verdict about the level
                    detail = pending.Route + " was retired without waiting: " + goneElsewhere
                             + "; the change is not counted and the level is not sent to the back of the bag";
                    return ApplyOutcome.Refused;
                }
                // Another press is asking about this pending change: keep waiting while it is still inside its deadline,
                // but never wait for ever - the old early return could pin the button on "正在确认…" indefinitely.
                if (Now() <= pending.Deadline) return ApplyOutcome.Pending;

                _pending = null;
                LastRefusalIsFinal = false;   // transient: the caller may retry the same level
                detail = pending.Route + " was not confirmed within " + ConfirmTimeoutSeconds.ToString("0")
                         + "s (a different press asked about it: " + pendingId + "); the change is not counted";
                return ApplyOutcome.Refused;
            }

            if (Matches(pending, out string proof))
            {
                _pending = null;
                // The page step belongs to a confirmed cross-rundown switch (the game's own CHANGE callback performs it
                // right after its native call); the immediate path does the same, and a refused/failed one never moves
                // the host to another page.
                if (pending.Route == RouteSwitch) FinishSwitchPage();
                detail = pending.Route + " confirmed: " + proof;
                return ApplyOutcome.Applied;
            }

            // A confirmation only means something inside the room it was issued in. Once that room is gone (left, host
            // lost, another room) the change is retired now: the 1.0.4 log's "not confirmed (ActiveExpedition is null)"
            // arrived ten seconds after the player had already left the session, i.e. it described the post-leave state.
            if (RoomVanished(pending, out string gone))
            {
                _pending = null;
                LastRefusalIsFinal = false;   // not a verdict about the level: it may be drawn again
                detail = pending.Route + " was retired without waiting: " + gone
                         + "; the change is not counted and the level is not sent to the back of the bag";
                return ApplyOutcome.Refused;
            }

            if (Now() > pending.Deadline)
            {
                _pending = null;
                // The game was invoked and never reported the change: that is a verdict about this target/route in this
                // room, so the caller must not put it straight back in front of the queue.
                LastRefusalIsFinal = true;
                detail = pending.Route + " was not confirmed within " + ConfirmTimeoutSeconds.ToString("0")
                         + "s (" + proof + "); the change is not counted";
                return ApplyOutcome.Refused;
            }

            detail = proof;
            return ApplyOutcome.Pending;
        }

        internal static void Cancel()
        {
            _pending = null;
        }

        private static float Now()
        {
            try { return Time.realtimeSinceStartup; }
            catch (Exception) { return Environment.TickCount / 1000f; }
        }

        /// <summary>
        /// True when the game reports this change: for CHANGE the active expedition (tier, index, layout, and the
        /// rundown identity when the game publishes one); for PREVIEW the window selection the icon handler sets.
        /// </summary>
        private static bool Matches(PendingChange pending, out string detail)
        {
            // Route first, exactly like the press: a CHANGE pending can only be confirmed by the authoritative active
            // expedition, a PREVIEW pending only by the window selection.
            return pending.Route == RoutePreview
                ? MatchesPreview(pending, out detail)
                : MatchesActive(pending, out detail);
        }

        /// <summary>
        /// CHANGE confirmation: the authoritative active expedition (tier, index, the same native object or the same
        /// layout, and the rundown identity when the game publishes one). The window selection is deliberately not
        /// consulted - it is only the local preview.
        /// </summary>
        private static bool MatchesActive(PendingChange pending, out string detail)
        {
            try
            {
                pActiveExpedition after = RundownManager.GetActiveExpeditionData();
                int tier = (int)after.tier;
                int index = after.expeditionIndex;
                ExpeditionInTierData active = RundownManager.ActiveExpedition;
                if (active == null)
                {
                    detail = "ActiveExpedition is null";
                    return false;
                }
                uint layout = active.LevelLayoutData;
                bool sameObject = pending.DataPointer != IntPtr.Zero && active.Pointer == pending.DataPointer;
                // tier + index + layout decide; the native object identity is only reported. Forcing the identity would
                // break a real cross-rundown confirmation, because MasterSelectActiveExpedition may build a fresh
                // ExpeditionInTierData for the block it applies.
                bool samePlace = tier == pending.Tier && index == pending.Index && layout == pending.Layout;
                if (!samePlace)
                {
                    detail = "reports tier" + tier + "/exp" + index + "/layout" + layout
                             + " wanted tier" + pending.Tier + "/exp" + pending.Index + "/layout" + pending.Layout;
                    return false;
                }

                string activeKey = null;
                try { activeKey = RundownManager.ActiveRundownKey; }
                catch (Exception error) { Plugin.WarnOnce("confirm-key", error); }

                // Which rundown the room really runs is decided by whether the ACTIVE row is a member of the target's
                // own block - never by RundownManager.ActiveRundownKey. That getter is "Local_" +
                // Globals.Global.RundownIdToLoad (disassembled: both read the same static field), i.e. the rundown data
                // block that is LOADED locally, and the native selection method never writes it: the Survival log shows
                // six cross-sector switches that applied perfectly (same native object, same tier/index/layout) and were
                // rejected because the loaded block still read Local_3. The rule itself is pure (Core/Confirmation.cs).
                bool inTargetBlock = ActiveBelongsToBlock(pending.RundownKey, active, out string blockWhy);
                bool keyAgrees = !string.IsNullOrEmpty(activeKey) && !string.IsNullOrEmpty(pending.RundownKey) &&
                                 string.Equals(activeKey, pending.RundownKey, StringComparison.Ordinal);
                string identity = "rundown=" + (string.IsNullOrEmpty(activeKey) ? "<not reported>" : activeKey)
                                  + " expected=" + (string.IsNullOrEmpty(pending.RundownKey) ? "<none>" : pending.RundownKey)
                                  + " activeRowInTargetBlock=" + inTargetBlock + " (" + blockWhy + ")"
                                  + " sameObject=" + sameObject + " " + NativeIdentity(active);

                bool sameRoom = true;
                string room = string.Empty;
                if (pending.Route == RouteSwitch)
                {
                    // A cross-rundown switch is confirmed only inside the room it was issued in and only while this
                    // player still hosts; the target's block membership above is the identity proof.
                    if (string.IsNullOrEmpty(pending.RundownKey))
                    {
                        detail = ConfirmationPolicy.ReasonNoKey + ": " + identity;
                        return false;
                    }
                    sameRoom = SameRoomAsIssued(pending, out room);
                }

                var facts = new ConfirmFacts(samePlace, keyAgrees, inTargetBlock, pending.Route == RouteSwitch, sameRoom);
                bool confirmed = ConfirmationPolicy.Confirms(facts, out string verdict);
                detail = "tier" + tier + "/exp" + index + "/layout" + layout + " " + identity
                         + (string.IsNullOrEmpty(room) ? string.Empty : " " + room)
                         + ": " + verdict;
                return confirmed;
            }
            catch (Exception error)
            {
                detail = "read-back threw " + error.GetType().Name + ": " + error.Message;
                return false;
            }
        }

        /// <summary>
        /// True when <paramref name="active"/> is one of the rows of the local rundown block <paramref name="key"/>
        /// names - the only identity question that answers "which rundown does the room really run".
        ///
        /// Why not <c>RundownManager.ActiveRundownKey</c>: its getter (VA 0x1813e7380) reads the same static field as
        /// <c>Globals.Global.RundownIdToLoad</c> (VA 0x181392390) and builds <c>"Local_" + id</c>, so it reports the
        /// rundown data block that is <b>loaded locally</b>. <c>MasterSelectActiveExpedition</c> looks the block up from
        /// its fifth argument, writes that block's <c>Local_</c> key into the session command and applies the row - it
        /// never writes the loaded-block field (verified by disassembling all four apply/receive methods). Using the
        /// getter as the room's identity therefore rejected six switches that had already landed in the Survival log.
        ///
        /// The block comes from the catalog's own key pairing first (the game answered that key when the page listed
        /// the rundown) and from the native string lookup only when the catalog does not hold it.
        /// </summary>
        internal static bool ActiveBelongsToBlock(string key, ExpeditionInTierData active, out string detail)
        {
            detail = "no row to identify";
            if (active == null)
            {
                detail = "no active expedition";
                return false;
            }
            if (string.IsNullOrEmpty(key))
            {
                detail = "the pending change names no rundown";
                return false;
            }
            // The active-expedition packet's own key is the authority: it is what the native selection wrote and what the
            // receiving side resolves. It is checked before any block lookup, so a key the catalog does not hold can still
            // be confirmed, and an explicit packet key naming another rundown is never overridden by block membership.
            string packet = LevelSource.ActivePacketKey(out string packetWhy);
            if (!string.IsNullOrEmpty(packet))
            {
                bool sameKey = string.Equals(packet, key, StringComparison.Ordinal);
                detail = sameKey
                    ? "the active-expedition packet names '" + key + "' (" + packetWhy + ")"
                    : "the active-expedition packet names '" + packet + "', not '" + key + "'";
                return sameKey;
            }

            RundownDataBlock block = null;
            bool haveBlock = false;
            try { haveBlock = LevelSource.TryGetKeyedBlock(key, out block) && block != null; }
            catch (Exception error) { Plugin.WarnOnce("confirm-block-catalog", error); }
            if (!haveBlock)
            {
                try { haveBlock = RundownManager.TryGetRundownDataBlock(key, out block) && block != null; }
                catch (Exception error) { Plugin.WarnOnce("confirm-block-native", error); }
            }
            if (!haveBlock)
            {
                detail = "no local rundown block named '" + key + "' and no packet key (" + packetWhy + ")";
                return false;
            }
            bool holds;
            try
            {
                // No usable packet key: the row's own membership is the best available answer. Pointer membership
                // first; the block's row at the active (tier, index) second, because MasterSelectActiveExpedition may
                // build a fresh ExpeditionInTierData for the block it applies - a pointer-only test would then reject a
                // switch that really landed (the 1.0.4 symptom).
                holds = LevelSource.HoldsExpedition(block, active) || LevelSource.HoldsActiveExpedition(block);
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("confirm-block-holds", error);
                holds = false;
            }
            detail = (holds ? "the active row is in '" + key + "'" : "the active row is not in '" + key + "'")
                     + " (no packet key: " + packetWhy + ")";
            return holds;
        }

        /// <summary>
        /// True when the room this player hosts runs exactly <paramref name="target"/>: the authoritative active
        /// expedition reports that tier/index/layout and the active rundown (packet key first) is the target's. Used by
        /// the room step before it may report "created" - a lobby that merely exists is not enough, because the player
        /// can create one without the press.
        /// </summary>
        internal static bool ActiveTargetConfirmed(PlayableLevel target, out string detail)
        {
            detail = "no target";
            if (target == null) return false;
            try
            {
                pActiveExpedition after = RundownManager.GetActiveExpeditionData();
                int tier = (int)after.tier;
                int index = after.expeditionIndex;
                ExpeditionInTierData active = RundownManager.ActiveExpedition;
                if (active == null)
                {
                    detail = "ActiveExpedition is null";
                    return false;
                }
                uint layout = active.LevelLayoutData;
                ExpeditionInTierData wanted = LevelRefs.Get(target.Id);
                bool sameObject = wanted != null && active.Pointer == wanted.Pointer;
                bool samePlace = tier == target.Tier && index == target.Index &&
                                 (sameObject || (target.LevelLayoutData != 0 && layout == target.LevelLayoutData));
                bool sameRundown = ActiveBelongsToBlock(target.RundownKey, active, out string rundownWhy);
                detail = "tier" + tier + "/exp" + index + "/layout" + layout + " sameObject=" + sameObject
                         + " rundown: " + rundownWhy;
                return samePlace && sameRundown;
            }
            catch (Exception error)
            {
                detail = "active expedition unreadable: " + error.GetType().Name;
                return false;
            }
        }

        /// <summary>
        /// PREVIEW confirmation: the window selection the icon handler writes (no lobby involved). Checked on the same
        /// four facts the press asked for: the native object (or layout), tier, index and the rundown key.
        /// </summary>
        private static bool MatchesPreview(PendingChange pending, out string detail)
        {
            CM_ExpeditionWindow window = null;
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                CM_PageRundown_New page = layer == null ? null : layer.PageRundownNew;
                window = page == null ? null : page.m_expeditionWindow;
            }
            catch (Exception error) { Plugin.WarnOnce("preview-window", error); }

            if (window == null)
            {
                detail = "the expedition window is gone (preview not readable)";
                return false;
            }
            try
            {
                int tier = (int)window.m_tier;
                int index = window.m_expIndex;
                ExpeditionInTierData shown = window.m_data;
                uint layout = shown == null ? 0u : shown.LevelLayoutData;
                bool sameObject = shown != null && pending.DataPointer != IntPtr.Zero && shown.Pointer == pending.DataPointer;
                bool samePlace = tier == pending.Tier && index == pending.Index;
                bool sameLayout = shown != null && layout != 0u && layout == pending.Layout;
                string windowKey = ReadWindowKey(window);
                // The same identity rule as the window probes: an explicit key conflict is never the preview's level,
                // and a missing key leaves only the row object as evidence (the layout id is reused across rundowns).
                var facts = new WindowFacts(windowKey, pending.RundownKey, samePlace, sameLayout, sameObject);
                WindowIdentity identity = WindowIdentityPolicy.Decide(facts, out string reason);
                detail = "window shows tier" + tier + "/exp" + index + "/layout" + layout
                         + " rundown=" + (string.IsNullOrEmpty(windowKey) ? "<not reported>" : windowKey)
                         + " expected=" + (string.IsNullOrEmpty(pending.RundownKey) ? "<none>" : pending.RundownKey)
                         + " sameObject=" + sameObject
                         + " wanted tier" + pending.Tier + "/exp" + pending.Index + "/layout" + pending.Layout
                         + " -> " + identity + " (" + reason + ")";
                if (identity != WindowIdentity.Match)
                {
                    // Kept as its own sentence because support logs are read for it: the window naming another rundown
                    // is the "rundown identity mismatch" a cross-rundown change run into.
                    detail += identity == WindowIdentity.Mismatch
                        ? (reason == WindowIdentityPolicy.ReasonKeyConflict
                            ? " (rundown identity mismatch)"
                            : " (window identity mismatch)")
                        : " (window identity not decided yet)";
                    return false;
                }
                return ApplyRoutePolicy.Confirms(ApplyRoute.Preview, new RouteProbe(false, true));
            }
            catch (Exception error)
            {
                detail = "window selection unreadable: " + error.GetType().Name + ": " + error.Message;
                return false;
            }
        }

        /// <summary>The four window selection fields, so a throwing handler can be rolled back exactly.</summary>
        private struct FieldSnapshot
        {
            private ExpeditionInTierData _data;
            private eRundownTier _tier;
            private int _index;
            private string _key;

            internal static FieldSnapshot Take(CM_ExpeditionWindow window)
            {
                return new FieldSnapshot
                {
                    _data = window.m_data,
                    _tier = window.m_tier,
                    _index = window.m_expIndex,
                    _key = window.m_rundownKey,
                };
            }

            /// <summary>Puts the previous selection back; returns true when every field could be restored.</summary>
            internal bool Restore(CM_ExpeditionWindow window, string what, out string detail)
            {
                try
                {
                    window.m_data = _data;
                    window.m_tier = _tier;
                    window.m_expIndex = _index;
                    window.m_rundownKey = _key;
                    detail = "the window selection was restored to the previous expedition"
                             + " (rollback done after: " + what + ")";
                    return true;
                }
                catch (Exception error)
                {
                    detail = "the window selection could NOT be restored (" + error.GetType().Name + ": " + error.Message
                             + "); the game window may still hold the attempted expedition";
                    Plugin.WarnOnce("apply-rollback", error);
                    return false;
                }
            }
        }

        /// <summary>True when the game already runs this expedition (so nothing may be overwritten).</summary>
        private static bool AlreadyActive(PlayableLevel target, ExpeditionInTierData data, out string detail)
        {
            detail = string.Empty;
            try
            {
                pActiveExpedition active = RundownManager.GetActiveExpeditionData();
                ExpeditionInTierData live = RundownManager.ActiveExpedition;
                if (live == null) return false;
                bool same = live.Pointer == data.Pointer || live.LevelLayoutData == data.LevelLayoutData;
                // The room's rundown is part of the identity: a level of another sector is never "already active", even
                // when tier, index and layout would coincide, or a cross-sector press would be reported as applied.
                // The identity test is the block the active row belongs to, not ActiveRundownKey - that getter reports
                // the locally loaded rundown block and lags behind every cross-block selection (see
                // ActiveBelongsToBlock). Without this, a repeat press after a landed cross-rundown switch looked like a
                // fresh change and the native selection was issued a second time.
                string activeKey = null;
                try { activeKey = RundownManager.ActiveRundownKey; }
                catch (Exception error) { Plugin.WarnOnce("apply-already-active-key", error); }
                bool sameSector = string.IsNullOrEmpty(target.RundownKey) ||
                                  ActiveBelongsToBlock(target.RundownKey, live, out _);
                detail = "tier" + (int)active.tier + "/exp" + active.expeditionIndex
                         + "/layout" + (live == null ? 0u : live.LevelLayoutData)
                         + " rundown=" + (string.IsNullOrEmpty(activeKey) ? "<not reported>" : activeKey)
                         + " expected=" + (string.IsNullOrEmpty(target.RundownKey) ? "<none>" : target.RundownKey)
                         + " activeRowInExpectedBlock=" + sameSector;
                return same && sameSector && (int)active.tier == target.Tier && active.expeditionIndex == target.Index;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("apply-already-active", error);
                return false;
            }
        }

        /// <summary>The window's own rundown key, or null when it does not report one (the game fills it in).</summary>
        private static string ReadWindowKey(CM_ExpeditionWindow window)
        {
            try { return window == null ? null : window.m_rundownKey; }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// True when the window selection already points at this expedition (the preview's early success). One identity
        /// rule only - <see cref="WindowIdentityPolicy"/> - so a window showing another rundown's row with the same
        /// tier/index/layout cannot be taken as this level.
        /// </summary>
        private static bool WindowShows(CM_ExpeditionWindow window, ExpeditionInTierData data, PlayableLevel target,
            out string detail)
        {
            detail = string.Empty;
            try
            {
                ExpeditionInTierData shown = window.m_data;
                uint layout = shown == null ? 0u : shown.LevelLayoutData;
                bool sameObject = shown != null && data != null && shown.Pointer == data.Pointer;
                bool sameLayout = shown != null && data != null && shown.LevelLayoutData == data.LevelLayoutData;
                bool samePlace = (int)window.m_tier == target.Tier && window.m_expIndex == target.Index;
                string windowKey = ReadWindowKey(window);
                var facts = new WindowFacts(windowKey, target.RundownKey, samePlace, sameLayout, sameObject);
                WindowIdentity identity = WindowIdentityPolicy.Decide(facts, out string reason);
                detail = "tier" + (int)window.m_tier + "/exp" + window.m_expIndex + "/layout" + layout
                         + " rundown=" + (string.IsNullOrEmpty(windowKey) ? "<not reported>" : windowKey)
                         + " expected=" + (string.IsNullOrEmpty(target.RundownKey) ? "<none>" : target.RundownKey)
                         + " sameObject=" + sameObject + " -> " + identity + " (" + reason + ")";
                return identity == WindowIdentity.Match;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("apply-window-state", error);
                detail = "the window selection is unreadable: " + error.GetType().Name;
                return false;
            }
        }

        /// <summary>
        /// True when the expedition window still shows exactly <paramref name="target"/> - the level, not just its
        /// tier/index: the same check the host route and the picker's "may this press create the room" question need.
        /// Identity is the native object when it is readable (the window keeps the row's own object) and the layout id
        /// otherwise; tier and index must agree either way.
        /// </summary>
        internal static bool WindowShowsTarget(CM_ExpeditionWindow window, PlayableLevel target, out string detail)
        {
            return WindowShowsTarget(window, target, out detail, out _);
        }

        /// <summary>
        /// Same question, and <paramref name="readable"/> says whether the answer is an answer at all: a window that is
        /// gone or a selection that throws is "not readable yet" (the caller may wait), while a readable window that
        /// shows another level is a verdict about this target.
        /// </summary>
        internal static bool WindowShowsTarget(CM_ExpeditionWindow window, PlayableLevel target, out string detail,
            out bool readable)
        {
            detail = "no target";
            readable = false;
            if (window == null || target == null)
            {
                detail = window == null ? "the expedition window is unavailable" : "no target";
                return false;
            }
            try
            {
                ExpeditionInTierData shown = window.m_data;
                uint layout = shown == null ? 0u : shown.LevelLayoutData;
                ExpeditionInTierData wanted = LevelRefs.Get(target.Id);
                bool sameObject = shown != null && wanted != null && shown.Pointer == wanted.Pointer;
                bool sameLayout = target.LevelLayoutData != 0 && layout == target.LevelLayoutData;
                bool samePlace = (int)window.m_tier == target.Tier && window.m_expIndex == target.Index;
                string windowKey = ReadWindowKey(window);
                // The same identity rule as the preview's early success and the pending poll: an explicit key conflict
                // is never a match, and when a key is missing only the row object carries the identity - the layout id
                // alone is reused across rundowns (1.0.4 log: rundown=Local_3 expected=Local_1 sameObject=True at the
                // same tier/index/layout).
                var facts = new WindowFacts(windowKey, target.RundownKey, samePlace, sameLayout, sameObject);
                WindowIdentity identity = WindowIdentityPolicy.Decide(facts, out string reason);
                detail = "window shows tier" + (int)window.m_tier + "/exp" + window.m_expIndex + "/layout" + layout
                         + " rundown=" + (string.IsNullOrEmpty(windowKey) ? "<not reported>" : windowKey)
                         + " expected=" + (string.IsNullOrEmpty(target.RundownKey) ? "<none>" : target.RundownKey)
                         + " sameObject=" + sameObject + ", wanted tier" + target.Tier + "/exp" + target.Index
                         + "/layout" + target.LevelLayoutData + " -> " + identity + " (" + reason + ")";
                // Undecided is a wait, not a verdict: the window is still being filled in (its rundown key is not
                // readable yet and the row object is not proven), so the caller must not cancel or claim anything.
                readable = identity != WindowIdentity.Undecided;
                return identity == WindowIdentity.Match;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("apply-window-target", error);
                detail = "the window selection is unreadable: " + error.GetType().Name;
                readable = false;
                return false;
            }
        }

        /// <summary>The live expedition window of the rundown page, or null when the page or the window is gone.</summary>
        internal static CM_ExpeditionWindow Window()
        {
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                CM_PageRundown_New page = layer == null ? null : layer.PageRundownNew;
                return page == null || page.WasCollected ? null : page.m_expeditionWindow;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("apply-window-lookup", error);
                return null;
            }
        }

        /// <summary>
        /// True when the menu layer has really switched to the loadout page.
        ///
        /// The native host path ends there itself: <c>CM_ExpeditionWindow.&lt;Setup&gt;b__31_0</c> (VA 0x1816a85c0) calls
        /// <c>CM_Utils.CreateLobbyAndSelectExpedition</c>, whose coroutine
        /// <c>&lt;DoCreateLobbyAndSelecteExpedition&gt;d__5.MoveNext</c> reads <c>SNet.IsInLobby</c> (0x1817a6640), calls
        /// <c>RundownManager.MasterSelectActiveExpedition</c> (0x1817a68f2) and then
        /// <c>MainMenuGuiLayer.ChangePage(0xd, false)</c> (0x1817a6953/0x1817a695b). Interop names 0xd
        /// <c>eCM_MenuPage.CMP_LOADOUT</c>, and <c>MainMenuGuiLayer.m_currentPageEnum</c> publishes it. So the page is the
        /// machine's own last step and the only honest "the room is ready" signal - the mod never navigates itself.
        /// </summary>
        internal static bool LoadoutShown(out string detail)
        {
            detail = "no menu layer";
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                if (layer == null)
                {
                    detail = "the main menu layer is gone";
                    return false;
                }
                eCM_MenuPage page = layer.m_currentPageEnum;
                detail = "menu page " + page + " (" + (int)page + ")";
                return page == eCM_MenuPage.CMP_LOADOUT;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("loadout-page", error);
                detail = "the menu page is unreadable: " + error.GetType().Name;
                return false;
            }
        }

        /// <summary>
        /// What the menu says about the rundown page right now - the room step's "has the player left this screen?"
        /// question, asked without the old stage gate.
        ///
        /// Only the menu's own page field naming a different page is a real leave. A layer or a page object that cannot
        /// be read is <see cref="PageSighting.Unreadable"/>: the scene destroys and rebuilds these objects, and a
        /// one-frame null (or a page whose flags are still false) must not cancel a room. The map/selection stage is
        /// reported in <paramref name="detail"/> only - requiring "map" here is exactly what kept 1.0.4 from creating
        /// the room (the press opens the selection stage itself, LogOutput.log:2603).
        /// </summary>
        internal static PageSighting RundownPage(out string detail)
        {
            detail = "no menu layer";
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                if (layer == null)
                {
                    detail = "the main menu layer is unreadable this frame";
                    return PageSighting.Unreadable;
                }
                eCM_MenuPage page = layer.m_currentPageEnum;
                CM_PageRundown_New rundown = layer.PageRundownNew;
                bool alive = rundown != null && !rundown.WasCollected;
                detail = "menu page " + page + " (" + (int)page + "), rundown page "
                         + (alive ? "alive" : "not built") + ", stage " + StageOf(rundown);
                switch (page)
                {
                    case eCM_MenuPage.CMP_RUNDOWN:
                    case eCM_MenuPage.CMP_RUNDOWN_NEW:
                    case eCM_MenuPage.CMP_MAP:
                        return PageSighting.Here;
                    case eCM_MenuPage.CMP_NONE:
                    case eCM_MenuPage.CMP_EMPTY:
                        // No page has been committed yet: a transition, not a leave.
                        return PageSighting.Unreadable;
                    case eCM_MenuPage.CMP_START:
                    case eCM_MenuPage.CMP_LOADOUT:
                    case eCM_MenuPage.CMP_GEAR:
                    case eCM_MenuPage.CMP_JOIN:
                    case eCM_MenuPage.CMP_SETTINGS:
                    case eCM_MenuPage.CMP_MATCHMAKING:
                    case eCM_MenuPage.CMP_PLAYERDETAILS:
                    case eCM_MenuPage.CMP_INTEL:
                    case eCM_MenuPage.CMP_OBJECTIVES:
                    case eCM_MenuPage.CMP_EXPEDITION_SUCCESS:
                    case eCM_MenuPage.CMP_EXPEDITION_FAIL:
                    case eCM_MenuPage.CMP_CREDITS:
                        return PageSighting.Elsewhere;
                    default:
                        // A page value this build does not name proves nothing about the rundown screen.
                        return PageSighting.Unreadable;
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("rundown-page", error);
                detail = "the menu page is unreadable: " + error.GetType().Name;
                return PageSighting.Unreadable;
            }
        }

        /// <summary>The rundown page, or null with the reason it could not be read.</summary>
        private static CM_PageRundown_New Page(out string why)
        {
            why = "unreadable";
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                CM_PageRundown_New page = layer == null ? null : layer.PageRundownNew;
                if (page == null) { why = "the menu layer does not expose the rundown page"; return null; }
                if (page.WasCollected) { why = "the rundown page was collected"; return null; }
                why = "ok";
                return page;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("apply-page", error);
                why = "page lookup threw " + error.GetType().Name;
                return null;
            }
        }

        /// <summary>
        /// Presses the game's <b>own rundown-selection button</b> (the ring on the "选择行动" page) for one sector key -
        /// exactly what clicking that ring does, through the same <c>CM_Item.OnBtnPressCallback</c> dispatch the icons
        /// and the CHANGE button use. This is the only cross-sector entry point: no window field is written here, no
        /// lobby is created or joined, no member or network state is touched, and the page keeps its own reveal
        /// animation.
        ///
        /// The call is not treated as its own result: it is only made while the ring is really drawn
        /// (<c>activeInHierarchy</c>), and the caller then <b>observes</b> the page (the block it places / the ring it
        /// marks used) until the target sector is there or the press budget runs out. When the ring is not drawn, the
        /// caller opens the page's own selection stage (<see cref="TryOpenSelectionPage"/>) and retries - a bounded
        /// loop, never a single blind call.
        /// </summary>
        internal static bool TrySelectSector(string key, out string detail)
        {
            detail = string.Empty;
            if (string.IsNullOrEmpty(key))
            {
                detail = "no sector key to select";
                return false;
            }
            CM_PageRundown_New page = Page(out string pageWhy);
            if (page == null)
            {
                detail = "rundown page unavailable (" + pageWhy + ")";
                return false;
            }
            try
            {
                var selections = page.m_rundownSelections;
                if (selections == null)
                {
                    detail = "the page lists no rundown-selection buttons";
                    return false;
                }
                int count = selections.Count;
                CM_RundownSelection wanted = null;
                int at = -1;
                for (int i = 0; i < count; i++)
                {
                    CM_RundownSelection selection = selections[i];
                    if (selection == null || selection.WasCollected) continue;
                    if (!string.Equals(selection.RundownKey, key, StringComparison.Ordinal)) continue;
                    wanted = selection;
                    at = i;
                    break;
                }
                if (wanted == null)
                {
                    detail = "the page has no rundown-selection button for '" + key + "' (it lists " + count + ")";
                    return false;
                }
                if (!Drawn(wanted, out string why))
                {
                    detail = "the rundown-selection button for '" + key + "' is not drawn in this stage (" + why
                             + ", stage=" + StageOf(page) + ")";
                    return false;
                }
                Il2CppSystem.Action<int> handler = wanted.OnBtnPressCallback;
                if (handler == null)
                {
                    detail = "the rundown-selection button for '" + key + "' has no native handler";
                    return false;
                }
                int id = 0;
                try { id = wanted.ID; } catch (Exception) { }
                handler.Invoke(id);
                detail = "own sector switch: invoked the game's rundown-selection button for '" + key + "' (index "
                         + at + ", id=" + id + ", " + why + "; the ring itself, not a synthetic click)";
                return true;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("sector-select", error);
                detail = "sector selection threw " + error.GetType().Name + ": " + error.Message;
                return false;
            }
        }

        /// <summary>
        /// Presses the page's own "选择行动" button (<c>m_selectRundownButton</c>) - the native affordance that opens the
        /// sector selection stage with the three rings. Invoked only while that button is drawn itself; nothing is
        /// written by the mod. Used when the ring for the drawn level's sector is not drawn in the current stage, so
        /// the press can reach it through the game's own navigation instead of refusing.
        /// </summary>
        internal static bool TryOpenSelectionPage(out string detail)
        {
            detail = string.Empty;
            CM_PageRundown_New page = Page(out string pageWhy);
            if (page == null)
            {
                detail = "rundown page unavailable (" + pageWhy + ")";
                return false;
            }
            string stage = StageOf(page);
            if (stage == "selection")
            {
                detail = "the page is already in its selection stage and does not draw the ring";
                return false;
            }
            CM_Item button;
            try { button = page.m_selectRundownButton; }
            catch (Exception error)
            {
                detail = "the 选择行动 button is unreadable: " + error.GetType().Name;
                return false;
            }
            if (button == null)
            {
                detail = "the page has no 选择行动 button";
                return false;
            }
            if (!Drawn(button, out string why))
            {
                detail = "the 选择行动 button is not drawn (" + why + ", stage=" + stage + ")";
                return false;
            }
            Il2CppSystem.Action<int> handler;
            try { handler = button.OnBtnPressCallback; }
            catch (Exception error)
            {
                detail = "the 选择行动 button's handler is unreadable: " + error.GetType().Name;
                return false;
            }
            if (handler == null)
            {
                detail = "the 选择行动 button has no native handler";
                return false;
            }
            int id = 0;
            try { id = button.ID; } catch (Exception) { }
            try
            {
                handler.Invoke(id);
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("sector-open", error);
                detail = "the 选择行动 handler threw " + error.GetType().Name + ": " + error.Message;
                return false;
            }
            detail = "own page switch: invoked the game's 选择行动 button (id=" + id + ", stage=" + stage
                     + ") to open the sector selection stage; the ring is pressed as soon as the page draws it";
            return true;
        }

        /// <summary>True when a native item is really on screen and pressable; the reason is reported either way.</summary>
        private static bool Drawn(CM_Item item, out string why)
        {
            why = "unreadable";
            try
            {
                if (item == null) { why = "missing"; return false; }
                if (item.WasCollected) { why = "collected"; return false; }
                if (item.gameObject == null) { why = "no game object"; return false; }
                if (!item.gameObject.activeInHierarchy) { why = "not active in the hierarchy"; return false; }
                why = "drawn";
                return true;
            }
            catch (Exception error)
            {
                why = "threw " + error.GetType().Name;
                return false;
            }
        }

        /// <summary>The page's own reveal stage, from its own flags (diagnostics only).</summary>
        internal static string StageOf(CM_PageRundown_New page)
        {
            try
            {
                if (page == null || page.WasCollected) return "no-page";
                if (page.m_rundownIsRevealed) return "map";
                if (page.m_selectionIsRevealed) return "selection";
                return "revealing";
            }
            catch (Exception)
            {
                return "unknown";
            }
        }

        /// <summary>True when the page draws the target level's own expedition icon (the preview route needs it).</summary>
        internal static bool TargetIconDrawn(PlayableLevel target, out string detail)
        {
            detail = "no target";
            if (target == null) return false;
            CM_PageRundown_New page = Page(out string pageWhy);
            if (page == null)
            {
                detail = "page unavailable (" + pageWhy + ")";
                return false;
            }
            ExpeditionInTierData data = LevelRefs.Get(target.Id);
            if (data == null)
            {
                detail = "no native expedition object for " + target.Id + " in this frame";
                return false;
            }
            bool found = TryFindIcon(page, data, target, out _, out string why);
            detail = found ? "icon drawn (" + why + ")" : why;
            return found;
        }
        // (1.0.4 removed the up-front preview filter: the pool may now span sectors, so a candidate of another sector
        // has no icon until the page shows that sector. The icon is checked where it is needed instead - the bounded
        // sector step waits for the drawn target's icon, and TargetIconDrawn answers that question per press.)

        /// <summary>
        /// The page's own icon for this expedition: same native object, same tier and index, drawn, with a handler.
        /// The icon is the game's local "select this level" affordance - never the host/change button.
        /// </summary>
        private static bool TryFindIcon(CM_PageRundown_New page, ExpeditionInTierData data, PlayableLevel target,
            out CM_ExpeditionIcon_New icon, out string why)
        {
            icon = null;
            why = "icons unreadable";
            try
            {
                var icons = page.m_expIconsAll;
                if (icons == null)
                {
                    why = "the page lists no expedition icons";
                    return false;
                }
                IntPtr wanted = data.Pointer;
                int count = icons.Count;
                for (int i = 0; i < count; i++)
                {
                    CM_ExpeditionIcon_New candidate = icons[i];
                    if (candidate == null || candidate.WasCollected) continue;
                    ExpeditionInTierData shown = candidate.DataBlock;
                    if (shown == null) continue;
                    bool same = shown.Pointer == wanted || (target.LevelLayoutData != 0 &&
                                                           shown.LevelLayoutData == target.LevelLayoutData);
                    if (!same) continue;
                    if ((int)candidate.Tier != target.Tier || candidate.ExpIndex != target.Index) continue;
                    if (!candidate.gameObject.activeInHierarchy)
                    {
                        why = "the icon for this expedition is not drawn";
                        return false;
                    }
                    icon = candidate;
                    why = "icon index " + i;
                    return true;
                }
                why = "no icon points at this expedition object";
                return false;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("apply-icon", error);
                why = "icon lookup threw " + error.GetType().Name;
                return false;
            }
        }

        /// <summary>
        /// The game's own names for what is now active, logged with every applied change so the log shows the
        /// native identity (unique key, expedition name) and not just two integers.
        /// </summary>
        private static string NativeIdentity(ExpeditionInTierData active)
        {
            string unique = "?";
            try
            {
                object value = (object)RundownManager.ActiveExpeditionUniqueKey;
                if (value != null) unique = value.ToString();
            }
            catch (Exception error) { Plugin.WarnOnce("identity-unique", error); }

            string name = "?";
            try
            {
                DescriptiveData descriptive = active == null ? null : active.Descriptive;
                if (descriptive != null) name = descriptive.PublicName;
            }
            catch (Exception error) { Plugin.WarnOnce("identity-name", error); }

            return "uniqueKey=" + unique + " name='" + name + "'";
        }
    }
}
