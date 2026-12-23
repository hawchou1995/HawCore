using System;
using System.Collections.Generic;

namespace RandomLevel.Core
{
    /// <summary>Where a random-level entry lives.</summary>
    public enum EntryPoint
    {
        /// <summary>Rundown page (行动页), one native row above the page's own "select rundown" button (选择行动).</summary>
        RundownSelect,
        /// <summary>Rundown page's select-expedition block, one native row above the matchmake row (MATCHMAKE DISABLED).</summary>
        RundownMatchmake,
        /// <summary>The button to the right of the deploy/ready button in the lobby.</summary>
        Lobby,
    }

    /// <summary>
    /// The coarse phase the policy reasons about. The plugin maps the game's own state name onto these so the
    /// decision table stays pure and testable; unknown states map to <see cref="Other"/>, which is closed.
    /// </summary>
    public enum GamePhase
    {
        /// <summary>Startup / inactive / unknown: nothing may be offered.</summary>
        Other = 0,
        /// <summary>Main menu where hosting is possible (no lobby yet).</summary>
        Menu = 1,
        /// <summary>Sitting in a lobby (the only place a live room can be changed).</summary>
        Lobby = 2,
        /// <summary>Elevator drop / level generation transition.</summary>
        DropTransition = 3,
        /// <summary>Inside the level.</summary>
        InLevel = 4,
        /// <summary>Results / return to lobby transition.</summary>
        PostLevel = 5,
        /// <summary>The game says <c>Offline</c>. Open only when the native session really exists (see EntryState.SessionUsable).</summary>
        Offline = 6,
    }

    /// <summary>Everything the decision depends on. Read fresh at show time and again at press time.</summary>
    public readonly struct EntryState
    {
        public readonly GamePhase Phase;
        public readonly bool InLobby;
        public readonly bool IsMaster;
        /// <summary>
        /// True when the native session layer is actually usable: <c>SNet</c> has a core type assigned and its
        /// replication is set up. This is what tells a real "Offline / DevOffline" session that can still select and
        /// host locally apart from a menu with no session at all - the game state name alone cannot.
        /// </summary>
        public readonly bool SessionUsable;

        public EntryState(GamePhase phase, bool inLobby, bool isMaster, bool sessionUsable = true)
        {
            Phase = phase;
            InLobby = inLobby;
            IsMaster = isMaster;
            SessionUsable = sessionUsable;
        }

        public override string ToString()
        {
            return "phase=" + Phase + " inLobby=" + InLobby + " isMaster=" + IsMaster
                   + " session=" + SessionUsable;
        }
    }

    public readonly struct EntryDecision
    {
        public readonly bool Visible;
        public readonly bool Clickable;
        public readonly string Reason;

        public EntryDecision(bool visible, bool clickable, string reason)
        {
            Visible = visible;
            Clickable = clickable;
            Reason = reason;
        }

        /// <summary>A hidden entry is never clickable: there is no half state to reason about.</summary>
        public static EntryDecision Hidden(string reason) => new EntryDecision(false, false, reason);
        public static EntryDecision Shown(string reason) => new EntryDecision(true, true, reason);

        /// <summary>
        /// Drawn, but a press must change nothing. Used for a guest in a lobby: the button is visible (the guest can
        /// see that the feature exists) and every press answers with <see cref="Reason"/> instead of a silent
        /// no-op. It is never a state the host can be in.
        /// </summary>
        public static EntryDecision VisibleButLocked(string reason) => new EntryDecision(true, false, reason);
    }

    /// <summary>
    /// White list, not a black list. The random-level entries live on three places - one row above "select rundown"
    /// (选择行动) on the rundown page, one row above the matchmake row (MATCHMAKE DISABLED) on the same page, and to
    /// the right of the deploy/ready button in the lobby - and only these situations may offer them:
    /// <list type="bullet">
    /// <item>the main menu with no lobby (<c>NoLobby</c>): the level can be selected locally (preview), the player
    /// then starts it with the game's own host button - both rundown entries;</item>
    /// <item>a live lobby the local player hosts: the room can be changed in place - all three;</item>
    /// <item>a live lobby the local player does <b>not</b> host: the two rundown entries stay visible but every press
    /// only answers with the reason (no lobby state is touched by a guest); the lobby entry is hidden;</item>
    /// <item><c>Offline</c> <b>only</b> when the native session layer is really usable (a DevOffline session that can
    /// select and host locally): same as the menu. An <c>Offline</c> name with no session at all stays closed.</item>
    /// </list>
    /// Everything else - startup, <c>FakeLobby</c> (menu backdrop, not a real hostable state), the elevator drop, the
    /// level itself, results, and any disagreement between the game state and SNet - is closed. The same function
    /// answers both "may this be painted/clickable right now" and "may this queued press run", so the two can never
    /// diverge.
    /// </summary>
    public static class EntryPolicy
    {
        /// <summary>
        /// Game state name → phase. String based so the mapping itself is unit-tested; a state that is not
        /// listed here (including a future game state and <c>FakeLobby</c>) is closed.
        /// </summary>
        public static GamePhase PhaseOf(string stateName)
        {
            switch (stateName)
            {
                case "NoLobby":
                    return GamePhase.Menu;
                case "Offline":
                    return GamePhase.Offline;
                case "Lobby":
                    return GamePhase.Lobby;
                case "Generating":
                case "ReadyToStopElevatorRide":
                case "StopElevatorRide":
                case "ReadyToStartLevel":
                    return GamePhase.DropTransition;
                case "InLevel":
                case "Slim":
                case "CaptureRecall":
                    return GamePhase.InLevel;
                case "AfterLevel":
                case "ExpeditionSuccess":
                case "ExpeditionFail":
                case "ExpeditionAbort":
                    return GamePhase.PostLevel;
                default:
                    return GamePhase.Other;
            }
        }

        public static EntryDecision Decide(EntryPoint point, EntryState state)
        {
            bool rundown = point == EntryPoint.RundownSelect || point == EntryPoint.RundownMatchmake;

            if (state.Phase == GamePhase.Menu && !state.InLobby)
            {
                // The lobby page does not exist in the menu; the two rundown-page entries do (that page is where a
                // level is selected and then started with the game's own host button).
                return rundown
                    ? EntryDecision.Shown("menu, no lobby: select locally, then start it with the game's host button")
                    : EntryDecision.Hidden("menu without a lobby: no room to change");
            }

            if (state.Phase == GamePhase.Offline)
            {
                if (!state.SessionUsable)
                {
                    // The state name says Offline and no native session exists: nothing may be offered.
                    return EntryDecision.Hidden("offline without a usable native session");
                }
                return rundown
                    ? EntryDecision.Shown("offline session: select locally, then start it with the game's own button")
                    : EntryDecision.Hidden("offline: no room to change");
            }

            if (state.Phase == GamePhase.Lobby)
            {
                if (!state.InLobby) return EntryDecision.Hidden("lobby phase but SNet reports no lobby");
                if (!state.IsMaster)
                {
                    // A guest may look at the rundown page: the entries stay drawn so a press can answer with the
                    // reason, but nothing is ever written (LevelApplier refuses the same way).
                    return rundown
                        ? EntryDecision.VisibleButLocked("lobby is not hosted by the local player: only the host may change the expedition")
                        : EntryDecision.Hidden("lobby is not hosted by the local player");
                }
                return EntryDecision.Shown("hosted lobby: the room can be changed in place");
            }

            switch (state.Phase)
            {
                case GamePhase.DropTransition:
                    return EntryDecision.Hidden("elevator drop in progress");
                case GamePhase.InLevel:
                    return EntryDecision.Hidden("inside the level");
                case GamePhase.PostLevel:
                    return EntryDecision.Hidden("results / leaving the level");
                default:
                    return EntryDecision.Hidden("no hostable menu and no hosted lobby");
            }
        }

        /// <summary>The press-time question: may this press change anything at all?</summary>
        public static bool MayPress(EntryPoint point, EntryState state, out string reason)
        {
            EntryDecision decision = Decide(point, state);
            reason = decision.Reason;
            return decision.Visible && decision.Clickable;
        }
    }
}
