using System;

namespace RandomLevel.Core
{
    /// <summary>
    /// The four switches that decide whether an entry may exist at all, hot reloaded from the cfg: one master switch
    /// and one per location (the rundown page's "above select rundown" entry, the rundown page's "above the matchmake
    /// row" entry, and the lobby row entry).
    ///
    /// It is a pure value type on purpose. The paint path and the "create / destroy the clone" path ask the same
    /// object, so a switched-off entry can never be half-alive (created but never painted, or painted but never
    /// destroyed), and the whole matrix - including "master off then master on again keeps every per-location
    /// choice" - is regression-tested without Unity.
    ///
    /// The deprecated <c>General/SettingsButtonEnabled</c> key of 1.0.0-1.0.2 is deliberately <b>not</b> part of this
    /// type: the settings-page entry no longer exists, so no value of that key can bring a button back. The key is
    /// still bound in the cfg (BepInEx keeps writing it) purely so an old file stays readable.
    /// </summary>
    public readonly struct EntrySwitches
    {
        /// <summary>The master switch (<c>General/Enabled</c>): off means every location is off.</summary>
        public readonly bool Master;
        /// <summary><c>General/RundownSelectButtonEnabled</c>: one row above "select rundown" (选择行动).</summary>
        public readonly bool RundownSelect;
        /// <summary><c>General/RundownMatchmakeButtonEnabled</c>: one row above the matchmake row (MATCHMAKE DISABLED).</summary>
        public readonly bool RundownMatchmake;
        /// <summary><c>General/LobbyButtonEnabled</c>: right of the lobby deploy/ready button.</summary>
        public readonly bool Lobby;

        public EntrySwitches(bool master, bool rundownSelect, bool rundownMatchmake, bool lobby)
        {
            Master = master;
            RundownSelect = rundownSelect;
            RundownMatchmake = rundownMatchmake;
            Lobby = lobby;
        }

        /// <summary>Every location the plugin can inject into, in log/iteration order.</summary>
        public static readonly EntryPoint[] All =
        {
            EntryPoint.RundownSelect, EntryPoint.RundownMatchmake, EntryPoint.Lobby,
        };

        /// <summary>
        /// True when the entry for <paramref name="point"/> may be created and painted right now. The master switch
        /// is resolved here, so a per-location switch left at <c>true</c> while the master is off keeps its stored
        /// preference: turning the master back on restores exactly the previous selection.
        /// </summary>
        public bool Wants(EntryPoint point)
        {
            if (!Master) return false;
            switch (point)
            {
                case EntryPoint.RundownSelect:
                    return RundownSelect;
                case EntryPoint.RundownMatchmake:
                    return RundownMatchmake;
                case EntryPoint.Lobby:
                    return Lobby;
                default:
                    return false;
            }
        }

        /// <summary>One compact line for the log, so a support report shows the exact switch state.</summary>
        public override string ToString()
        {
            return "enabled=" + Master + " rundownSelect=" + RundownSelect
                   + " rundownMatchmake=" + RundownMatchmake + " lobby=" + Lobby;
        }
    }
}
