using System;
using RandomLevel.Core;

namespace HawChow.RandomLevel
{
    /// <summary>
    /// Reads the two facts the white list needs, straight from the game: the current
    /// <c>GameStateManager</c> state and SNet's lobby/master flags. Nothing is cached between calls, so a
    /// queued press always re-reads the live state.
    /// </summary>
    internal static class GameStateProbe
    {
        /// <summary>The live state, or a fully closed state when anything cannot be read.</summary>
        public static EntryState Read()
        {
            GamePhase phase = GamePhase.Other;
            bool inLobby = false;
            bool isMaster = false;
            bool sessionUsable = false;

            try
            {
                eGameStateName name = eGameStateName.Inactive;
                GameStateManager manager = GameStateManager.Current;
                if (manager != null && !manager.WasCollected) name = manager.m_currentStateName;
                phase = PhaseOf(name);
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("state-read", error);
                phase = GamePhase.Other;
            }

            try { inLobby = SNetwork.SNet.IsInLobby; }
            catch (Exception error) { Plugin.WarnOnce("lobby-read", error); }

            try { isMaster = SNetwork.SNet.IsMaster; }
            catch (Exception error) { Plugin.WarnOnce("master-read", error); }

            sessionUsable = SessionUsable();
            if (phase == GamePhase.Offline)
            {
                Plugin.LogInfoOnce("offline-probe", "the game reports Offline; native session probe: " + SessionFacts());
            }

            return new EntryState(phase, inLobby, isMaster, sessionUsable);
        }

        /// <summary>
        /// Is there a real native session layer? <c>SNet.CoreType</c> is <c>Unassigned</c> when the network layer was
        /// never set up, and <c>Steam</c> / <c>DevOffline</c> when it was. This is the only fact that tells a usable
        /// offline session (which can select and host locally) apart from an "Offline" menu with no session at all -
        /// the state name alone cannot. Read straight from SNet, fail closed on anything unreadable.
        /// </summary>
        private static bool SessionUsable()
        {
            try
            {
                SNetwork.SNet_CoreType core = SNetwork.SNet.CoreType;
                return core != SNetwork.SNet_CoreType.Unassigned;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("session-probe", error);
                return false;
            }
        }

        /// <summary>One line of raw session facts for the log (never used as a decision on its own).</summary>
        private static string SessionFacts()
        {
            string core = "?";
            string online = "?";
            string replication = "?";
            try { core = SNetwork.SNet.CoreType.ToString(); } catch (Exception) { }
            try { online = SNetwork.SNet.IsOnline.ToString(); } catch (Exception) { }
            try { replication = SNetwork.SNet.IsReplicationSetup.ToString(); } catch (Exception) { }
            return "coreType=" + core + " isOnline=" + online + " replicationSetup=" + replication;
        }

        /// <summary>
        /// Game state → policy phase. The mapping itself lives in <see cref="EntryPolicy.PhaseOf(string)"/> so the
        /// table is unit-tested without the game; every state that is not listed there (including
        /// <c>FakeLobby</c>, <c>Offline</c> and any future state) fails closed instead of leaking a button.
        /// </summary>
        public static GamePhase PhaseOf(eGameStateName name)
        {
            try
            {
                return EntryPolicy.PhaseOf(name.ToString());
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("phase-read", error);
                return GamePhase.Other;
            }
        }
    }
}
