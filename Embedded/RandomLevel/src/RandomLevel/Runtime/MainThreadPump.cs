using System;
using Il2CppInterop.Runtime.Injection;
using RandomLevel.Core;
using UnityEngine;

namespace HawChow.RandomLevel
{
    /// <summary>
    /// The independent main-thread tick. It is a plain injected <see cref="MonoBehaviour"/> on a
    /// <c>DontDestroyOnLoad</c> object, so it runs whether or not any CellMenu page is active, visible or even
    /// created. Nothing in this mod needs a page's <c>Update</c> any more: HOST/CHANGE confirmation, the config
    /// queue, a pass requested by a game event, host-migration detection and the relayout check all run here.
    ///
    /// This is the replacement for the 1.0.1 hook on <c>CM_PageLoadout.OnNetMasterChanged</c>, which was removed
    /// completely: that method is itself dispatched through il2cpp/DMD, so a patch on it cannot be proven safe by
    /// reasoning about its body. Host migration is detected here by comparing the same two facts the white list
    /// uses, at a low rate, outside every native notification.
    /// </summary>
    public sealed class MainThreadPump : MonoBehaviour
    {
        public MainThreadPump(IntPtr pointer) : base(pointer) { }

        private void Update()
        {
            Pump.Tick();
        }
    }

    /// <summary>Install/tick/monitor plumbing for <see cref="MainThreadPump"/>.</summary>
    internal static class Pump
    {
        /// <summary>How often the host/lobby facts are compared (rate limit, so a churning lobby is not polled hot).</summary>
        internal const float MonitorIntervalSeconds = 0.5f;

        /// <summary>
        /// How often an open page is asked whether the entry needs placing again (anchor moved, neighbour set
        /// changed, or a blocked entry may retry). Page scoped and throttled: no per-frame UI scan.
        /// </summary>
        internal const float MaintainIntervalSeconds = 0.5f;

        private static GameObject _host;
        private static bool _independent;
        private static float _nextMonitor;
        private static float _nextLayout;
        private static bool _hasLast;
        private static EntryState _last;

        /// <summary>True when an independent tick exists; the page hook then stays out of the way.</summary>
        internal static bool Independent => _independent;

        /// <summary>Creates the pump. Returns false (and leaves the page hook as the only tick) when injection fails.</summary>
        internal static bool Install()
        {
            if (_independent) return true;
            try
            {
                ClassInjector.RegisterTypeInIl2Cpp<MainThreadPump>();
                _host = new GameObject("HawChow.RandomLevel.Pump");
                _host.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DontDestroyOnLoad(_host);
                _host.AddComponent<MainThreadPump>();
                _independent = true;
                _hasLast = false;
                Plugin.LogInfo("main-thread pump installed: one DontDestroyOnLoad MonoBehaviour, independent of any page's Update");
                return true;
            }
            catch (Exception error)
            {
                _independent = false;
                try { if (_host != null) UnityEngine.Object.Destroy(_host); } catch (Exception) { }
                _host = null;
                Plugin.WarnOnce("pump-install", error);
                Plugin.LogWarning("the independent main-thread pump could not be created (" + error.GetType().Name
                                  + "); the CM_PageBase.Update hook stays as the only tick, host migration is then only "
                                  + "noticed on the next page event or game-state event");
                return false;
            }
        }

        /// <summary>Destroys the pump object (plugin unload).</summary>
        internal static void Uninstall()
        {
            try { if (_host != null) UnityEngine.Object.Destroy(_host); }
            catch (Exception error) { Plugin.WarnOnce("pump-uninstall", error); }
            _host = null;
            _independent = false;
            Reset();
        }

        /// <summary>Forgets the last observed state so the next tick re-reads it (plugin unload / detach).</summary>
        internal static void Reset()
        {
            _hasLast = false;
            _nextMonitor = 0f;
            _nextLayout = 0f;
        }

        /// <summary>
        /// One main-thread tick. Runs on Unity's main thread only (injected MonoBehaviour or the fallback page hook).
        /// It drains the config queue, serves at most one deferred pass, retires a pending HOST/CHANGE, compares the
        /// host facts at a rate limit and re-checks the anchor rectangle the entry was placed against.
        /// </summary>
        internal static void Tick()
        {
            MainThreadQueue.Drain();
            try { Entries.RefreshIfDirty(); }
            catch (Exception error) { Plugin.WarnOnce("pump-refresh", error); }
            try { Picker.PollConfirmation(); }
            catch (Exception error) { Plugin.WarnOnce("pump-confirm", error); }
            try { Entries.TickFeedback(); }
            catch (Exception error) { Plugin.WarnOnce("pump-feedback", error); }
            MonitorState();
            CheckLayout();
        }

        /// <summary>
        /// Host migration / lobby change detection. Compares phase + inLobby + isMaster at
        /// <see cref="MonitorIntervalSeconds"/>; identical readings are ignored, so a pass is requested only when
        /// something actually changed. The read happens here - never inside a native notification.
        /// </summary>
        private static void MonitorState()
        {
            float now = Time.unscaledTime;
            if (now < _nextMonitor) return;
            _nextMonitor = now + MonitorIntervalSeconds;

            EntryState state;
            try { state = GameStateProbe.Read(); }
            catch (Exception error) { Plugin.WarnOnce("pump-monitor", error); return; }

            if (_hasLast && _last.Phase == state.Phase && _last.InLobby == state.InLobby && _last.IsMaster == state.IsMaster)
                return;

            _hasLast = true;
            _last = state;
            Entries.RequestRefresh("state monitor: " + state);
        }

        /// <summary>
        /// Throttled maintenance: each entry compares its anchor and a capped signature of the buttons around its
        /// slot, and re-places only when something actually changed (or when it is blocked and may retry). Entries
        /// whose page is not open or whose switch is off return immediately.
        /// </summary>
        private static void CheckLayout()
        {
            float now = Time.unscaledTime;
            if (now < _nextLayout) return;
            _nextLayout = now + MaintainIntervalSeconds;
            try { Entries.Maintain(); }
            catch (Exception error) { Plugin.WarnOnce("pump-maintain", error); }
        }
    }
}
