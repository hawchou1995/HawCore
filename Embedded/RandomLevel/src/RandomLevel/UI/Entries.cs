using System;
using RandomLevel.Core;

namespace HawChow.RandomLevel
{
    /// <summary>
    /// Single place that turns the white list and the switches into pixels: it asks <see cref="EntryPolicy"/> for every
    /// location the plugin injects into (the rundown page's "above select rundown" slot, the rundown page's
    /// expedition-window slot and the lobby row) and applies the answer to the live clones. It is driven by the game's
    /// own state-change event and by every page hook, and it is re-asked once more when a press actually arrives.
    ///
    /// Two rules keep it safe inside the game's own notifications:
    ///   * a notification that is part of the very state we read (the master-changed callback) only <b>requests</b>
    ///     a pass (<see cref="RequestRefresh"/>); the pass runs on the next frame, after the notification has
    ///     returned. Reading <c>SNet.IsMaster</c>/<c>SNet.IsInLobby</c> from inside that callback re-entered the
    ///     callback until the stack overflowed (see the 1.0.1 notes in the README);
    ///   * a pass can never nest (<see cref="_refreshing"/>): a second request while one is running is deferred,
    ///     which turns any remaining re-entrancy into one coalesced pass instead of unbounded recursion.
    /// </summary>
    internal static class Entries
    {
        /// <summary>The three object names this mod owns; a stale copy of any of them is never a foreign button.</summary>
        internal static readonly string[] OwnNames =
        {
            RundownEntry.SelectEntryName, RundownEntry.MatchmakeEntryName, LobbyEntry.EntryName,
        };

        private static EntryState _last;
        private static bool _hasLast;
        private static bool _refreshing;
        private static bool _dirty;
        private static string _dirtyReason;

        /// <summary>How many passes were coalesced because they arrived while one was running (diagnostics only).</summary>
        internal static int Coalesced { get; private set; }

        /// <summary>The live clone of one location, or null when that location has none.</summary>
        internal static NativeEntry Current(EntryPoint point)
        {
            switch (point)
            {
                case EntryPoint.RundownSelect:
                case EntryPoint.RundownMatchmake:
                    return RundownEntry.Current(point);
                case EntryPoint.Lobby:
                    return LobbyEntry.Current;
                default:
                    return null;
            }
        }

        /// <summary>
        /// Asks for a pass without reading any game state now. Used from inside a native notification that is part
        /// of the state being read; the pass itself runs from the per-frame drain.
        /// </summary>
        internal static void RequestRefresh(string reason)
        {
            if (!_dirty) _dirtyReason = reason;
            _dirty = true;
        }

        /// <summary>Runs a deferred pass, if one was requested. Called from the main-thread drain only.</summary>
        internal static void RefreshIfDirty()
        {
            if (!_dirty) return;
            string reason = _dirtyReason ?? "page event";
            _dirty = false;
            _dirtyReason = null;
            Plugin.LogInfo("deferred refresh (" + reason + ")");
            Refresh();
        }

        /// <summary>Re-evaluates every location against the live state.</summary>
        internal static void Refresh()
        {
            if (_refreshing)
            {
                Coalesced++;
                RequestRefresh("re-entered while a pass was running");
                Plugin.LogInfoOnce("refresh-reentry",
                    "a refresh was requested from inside a running refresh (a game notification re-entered us); "
                    + "it is deferred to the next frame instead of being run recursively");
                return;
            }

            _refreshing = true;
            try
            {
                EntryState state;
                try { state = GameStateProbe.Read(); }
                catch (Exception error)
                {
                    Plugin.WarnOnce("entries-state", error);
                    state = new EntryState(GamePhase.Other, false, false);
                }

                for (int i = 0; i < EntrySwitches.All.Length; i++) Apply(state, EntrySwitches.All[i]);

                if (!_hasLast || _last.Phase != state.Phase || _last.InLobby != state.InLobby || _last.IsMaster != state.IsMaster)
                {
                    _hasLast = true;
                    _last = state;
                    Plugin.LogInfo("state " + state + " -> " + Describe(state));
                }
            }
            finally
            {
                _refreshing = false;
            }
        }

        /// <summary>One compact line naming every location's decision (log/support evidence).</summary>
        private static string Describe(EntryState state)
        {
            string text = string.Empty;
            for (int i = 0; i < EntrySwitches.All.Length; i++)
            {
                EntryPoint point = EntrySwitches.All[i];
                EntryDecision decision = EntryPolicy.Decide(point, state);
                if (text.Length > 0) text += " ";
                text += Short(point) + "[" + decision.Visible + (decision.Clickable ? ": " : "/locked: ")
                        + decision.Reason + "]";
            }
            return text;
        }

        private static string Short(EntryPoint point)
        {
            switch (point)
            {
                case EntryPoint.RundownSelect: return "rundownSelect";
                case EntryPoint.RundownMatchmake: return "rundownMatchmake";
                case EntryPoint.Lobby: return "lobby";
                default: return point.ToString();
            }
        }

        /// <summary>Re-evaluates one location only (used right after it is created).</summary>
        internal static void Apply(EntryPoint point)
        {
            EntryState state;
            try { state = GameStateProbe.Read(); }
            catch (Exception error)
            {
                Plugin.WarnOnce("entries-state", error);
                state = new EntryState(GamePhase.Other, false, false);
            }
            Apply(state, point);
        }

        private static void Apply(EntryState state, EntryPoint point)
        {
            NativeEntry entry = Current(point);
            if (entry == null) return;
            if (!entry.Alive())
            {
                Plugin.LogInfo("entry " + point + " was destroyed by the game; it is rebuilt on the next page event");
                return;
            }

            // The switches are part of the same decision: a switched-off location is hidden and unclickable now and
            // its clone is destroyed by Sync()/Maintain(), but the hooks stay installed so flipping the switch back
            // on takes effect without a restart.
            if (!Plugin.Switches.Wants(point))
            {
                Plugin.LogInfoOnce("entries-off-" + point, "entry " + point + " stays hidden: switched off ("
                                    + Plugin.Switches + ") in " + Plugin.ConfigPath);
                entry.ApplyVisibility(false);
                return;
            }

            EntryDecision decision = EntryPolicy.Decide(point, state);
            if (decision.Visible && entry.Blocked)
            {
                // No legal slot existed at the last placement (a full column, or a clamp that would land on
                // another button). Honest behaviour: stay hidden and unclickable, retry on the next event.
                Plugin.LogInfoOnce("blocked-" + point, "entry " + point + " stays hidden and unclickable: no legal"
                                    + " slot next to its anchor (see the placement warning); it is retried on the next"
                                    + " page event or anchor/layout change");
                entry.ApplyVisibility(false);
                return;
            }
            entry.ApplyVisibility(decision.Visible);
        }

        /// <summary>
        /// Press gate. An old callback (a clone from a page that is already gone, a press queued while the
        /// state was legal but executed after it changed) is rejected here before anything is touched. A refused
        /// press always answers on the button itself (<see cref="NativeEntry.Flash"/>), so it can never look like a
        /// dead button - that includes a guest in a lobby, which is shown the button but may not change the room.
        /// </summary>
        internal static void OnPress(EntryPoint point, NativeEntry expected)
        {
            NativeEntry live = Current(point);
            if (live == null || !ReferenceEquals(live, expected))
            {
                Plugin.LogInfo("press ignored (" + point + "): the callback belongs to an entry that is no longer live");
                return;
            }
            if (!live.Alive())
            {
                Plugin.LogInfo("press ignored (" + point + "): the entry was destroyed");
                return;
            }
            if (!live.Visible || !SafeActive(live))
            {
                Plugin.LogInfo("press ignored (" + point + "): the entry is hidden in the current state");
                return;
            }

            EntryState state = GameStateProbe.Read();
            if (!EntryPolicy.MayPress(point, state, out string reason))
            {
                Plugin.LogInfo("press ignored (" + point + "): " + reason + " [" + state + "]");
                live.Flash(HintFor(state, reason));
                // The state moved on between paint and click: hide it now, do not wait for the next event.
                Refresh();
                return;
            }

            Picker.Press(point, out string feedback);
            if (!string.IsNullOrEmpty(feedback)) live.Flash(feedback);
        }

        /// <summary>Short, user-facing reason shown on the button (the log keeps the full English reason).</summary>
        private static string HintFor(EntryState state, string reason)
        {
            if (state.InLobby && !state.IsMaster) return "仅房主可更改行动";
            if (state.Phase == GamePhase.Menu && state.InLobby) return "大厅状态异常，稍后再试";
            if (state.Phase == GamePhase.Other) return "当前状态不可用";
            return string.IsNullOrEmpty(reason) ? "现在无法更改" : "现在无法更改行动";
        }

        private static bool SafeActive(NativeEntry entry)
        {
            try { return entry.Item != null && entry.Item.gameObject.activeSelf; }
            catch (Exception) { return false; }
        }

        /// <summary>Game state change: hide or restore immediately, in the same callback.</summary>
        internal static void OnGameStateChanged(eGameStateName from, eGameStateName to)
        {
            try
            {
                Plugin.LogInfoOnce("state-event", "subscribed to GameStateManager.OnGameStateChanged");
                Plugin.LogInfo("game state " + from + " -> " + to + " (" + GameStateProbe.PhaseOf(to) + ")");
                // This callback is a notification about the game state, so the work is deferred to the frame
                // drain: the same rule as the master-changed callback.
                RequestRefresh("game state " + from + " -> " + to);
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("state-event", error);
            }
        }

        /// <summary>
        /// Config hot reload, part 1: create or destroy the clones so every switch and the button label take effect
        /// immediately, then re-apply the white list. Runs on the main thread (config watcher drain), so an open page
        /// is updated in place - no restart and no page re-entry needed.
        /// </summary>
        internal static void SyncSwitches()
        {
            try { RundownEntry.Sync(); }
            catch (Exception error) { Plugin.WarnOnce("entries-sync-rundown", error); }
            try { LobbyEntry.Sync(); }
            catch (Exception error) { Plugin.WarnOnce("entries-sync-lobby", error); }
            _hasLast = false;
            Refresh();
        }

        /// <summary>Config hot reload, part 2: push a changed ButtonLabel onto every live clone.</summary>
        internal static void Relabel()
        {
            try { RundownEntry.Relabel(); }
            catch (Exception error) { Plugin.WarnOnce("entries-label-rundown", error); }
            try { LobbyEntry.Relabel(); }
            catch (Exception error) { Plugin.WarnOnce("entries-label-lobby", error); }
        }

        /// <summary>Expires the short reason shown on a refused press (main-thread tick).</summary>
        internal static void TickFeedback()
        {
            try { RundownEntry.TickFeedback(); }
            catch (Exception error) { Plugin.WarnOnce("entries-feedback-rundown", error); }
            try { LobbyEntry.TickFeedback(); }
            catch (Exception error) { Plugin.WarnOnce("entries-feedback-lobby", error); }
        }

        /// <summary>
        /// Throttled maintenance for every location, run from the pump (~2/s). Each entry decides on its own whether
        /// anything relevant changed (anchor moved, neighbour set changed, blocked retry) and does nothing at all
        /// when it did not - so a stable layout is neither rebound nor logged. Every pass returns immediately unless
        /// its own page is actually open, and it never creates an entry whose switch is off.
        /// </summary>
        internal static void Maintain()
        {
            try { RundownEntry.Maintain(); }
            catch (Exception error) { Plugin.WarnOnce("rundown-maintain", error); }
            try { LobbyEntry.Maintain(); }
            catch (Exception error) { Plugin.WarnOnce("lobby-maintain", error); }
        }

        internal static void DetachAll()
        {
            RundownEntry.Detach();
            LobbyEntry.Detach();
            _hasLast = false;
            _dirty = false;
            _dirtyReason = null;
            Coalesced = 0;
        }
    }
}
