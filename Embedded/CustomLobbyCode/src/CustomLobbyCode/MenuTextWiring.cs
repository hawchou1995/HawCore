using System;
using System.Collections.Generic;
using BepInEx.Logging;
using CellMenu;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;
using CustomLobbyCode.Core;

namespace CustomLobbyCode
{
    /// <summary>One live native button that a catalog entry points at right now.</summary>
    internal sealed class LiveButton
    {
        public LiveButton(MenuTextSlot slot, CM_Item item, long pointer, MenuTextBinding binding)
        {
            Slot = slot;
            Item = item;
            Pointer = pointer;
            Binding = binding;
        }

        public MenuTextSlot Slot { get; }
        public CM_Item Item { get; }
        public long Pointer { get; }
        public MenuTextBinding Binding { get; }
        public bool IsLocated { get; set; } = true;
        public bool IsSuperseded { get; set; }
    }

    /// <summary>
    /// Resolves the catalog against the pages the game itself owns.
    ///
    /// Nothing is cloned, created, reparented or searched for by name: a slot is live only when the page object the
    /// player is looking at right now still holds the native <c>CM_Item</c> reference in the field the catalog names.
    /// A destroyed page, a page that is not instantiated yet, or a field the build does not have all resolve to
    /// "not live", which means "leave the game alone". The same localized caption may be used by several pages, so
    /// identity is always the native object, never the text.
    /// </summary>
    internal static class MenuTextLocator
    {
        /// <summary>Configured catalog slots that are backed by a live native button.</summary>
        public static List<LiveButton> Refresh(MainMenuGuiLayer layer, MenuTextBindingSet bindings, MenuTextSettings settings)
        {
            var live = new List<LiveButton>(MenuTextCatalog.All.Count);
            if (layer == null) return live;
            IReadOnlyList<MenuTextSlot> slots = MenuTextCatalog.All;
            for (int i = 0; i < slots.Count; i++)
            {
                MenuTextSlot slot = slots[i];
                // Anything that can apply makes the button live: a plain value or a state rule. A player who fills in
                // only a state line has no plain value at all, and gating on the two plain lookups alone left that
                // button undiscovered, so its state rule could never fire.
                if (!settings.HasRules(slot.Key, MenuTextChannel.Label)
                    && !settings.HasRules(slot.Key, MenuTextChannel.Hint)) continue;
                try
                {
                    object page = PageFor(layer, slot.Page);
                    if (page == null) continue;
                    // Read-only reflection over the page object: the getter is the game's own property.
                    if (!(Reflect.Member(page, slot.Member) is CM_Item item)) continue;
                    long pointer = Pointer(item);
                    if (pointer == 0) continue;
                    // Preserve the baseline when this slot returns to the same native button.
                    live.Add(new LiveButton(slot, item, pointer, bindings.Acquire(slot.Key, pointer)));
                }
                catch (Exception) { }
            }
            return live;
        }

        public static MainMenuGuiLayer CurrentPage(out (long Layer, int Page) identity)
        {
            identity = default;
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                if (layer != null) identity = (layer.Pointer.ToInt64(), (int)layer.m_currentPageEnum);
                return layer;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Native page instance for a catalog page type, or null when that page is not available.</summary>
        private static object PageFor(MainMenuGuiLayer layer, string page)
        {
            switch (page)
            {
                case "CM_PageRundown_New": return layer.PageRundownNew;
                case "CM_PageLoadout": return layer.PageLoadout;
                case "CM_PageExpeditionFail": return layer.PageExpeditionFail;
                case "CM_PageExpeditionSuccess": return layer.PageExpeditionSuccess;
                case "CM_PageSettings": return layer.PageSettings;
                case "CM_ExpeditionWindow":
                    // The expedition window (HOST / CHANGE) lives inside the rundown page and is spawned with it.
                    CM_PageRundown_New rundown = layer.PageRundownNew;
                    return rundown == null ? null : rundown.m_expeditionWindow;
                default: return null;
            }
        }

        /// <summary>Native identity of an interop object; 0 for null, collected or unresolved objects.</summary>
        public static long Pointer(CM_Item item)
        {
            try
            {
                if (item == null || item.WasCollected) return 0;
                return item.Pointer.ToInt64();
            }
            catch (Exception) { return 0; }
        }

        /// <summary>The caption the button is showing right now, or null when it cannot be read.</summary>
        public static string ReadLabel(CM_Item item)
        {
            try
            {
                Il2CppReferenceArray<TextMeshPro> texts = item.m_texts;
                if (texts == null || texts.Length == 0) return null;
                TextMeshPro first = texts[0];
                return first == null ? null : first.text;
            }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// The native-correct view of a hold button, or null when this object is not one.
        /// <para>An il2cpp wrapper can be typed <c>CM_Item</c> while the native object is a <c>CM_TimedButton</c>, so
        /// <c>is</c> would answer for the managed wrapper, not for the game object. <c>TryCast</c> asks the runtime
        /// class and is the only safe way to reach the derived members.</para>
        /// </summary>
        public static CM_TimedButton AsTimed(MenuTextSlot slot, CM_Item item)
        {
            if (item == null || slot == null || !slot.IsTimed) return null;
            try { return item.TryCast<CM_TimedButton>(); }
            catch (Exception) { return null; }
        }
    }

    /// <summary>
    /// Applies the <c>[Menu]</c> section to the native buttons of the cell menu.
    ///
    /// Two channels per button, both decided by <see cref="MenuTextChannelState"/>: the caption (<c>SetText</c>) and
    /// the prompt the same button already has — the hold hint of a hold-to-confirm button, or the body of its native
    /// tooltip. Nothing else is written: no callback, no collider, no enable state, no visibility, no sound, and no
    /// text outside the catalog.
    ///
    /// The file watcher only signals. A plugin-owned MonoBehaviour takes the signal and reconciles live controls
    /// on Unity's main thread. Page creation and native caption calls do not enter this service.
    /// </summary>
    internal sealed class MenuTextService
    {
        private static readonly List<LiveButton> Empty = new List<LiveButton>();
        private const long FallbackReadIntervalTicks = TimeSpan.TicksPerSecond;
        private const long RecheckIntervalTicks = 5 * TimeSpan.TicksPerSecond;

        private readonly LobbyCodeSettingsStore _store;
        private readonly ManualLogSource _log;
        private readonly ConfigFileWatcher _watcher;
        private readonly MenuTextBindingSet _bindings = new MenuTextBindingSet();

        // The name the game itself put on its clipboard join button; only that one slot ever asks for it.
        private readonly PasteHostReader _pasteHost = new PasteHostReader();

        private List<LiveButton> _live = Empty;
        private MenuTextSettings _settings;
        private string _lastState;
        private int _retriesLeft = MenuTextRetryPolicy.MaxAttempts;
        private long _lastReadTicks;
        private long _lastScanTicks;
        private (long Layer, int Page) _lastPage;
        private bool _disposed;

        public MenuTextService(LobbyCodeSettingsStore store, ManualLogSource log)
        {
            _store = store;
            _log = log;
            try { _watcher = new ConfigFileWatcher(store?.ConfigPath); }
            catch (Exception ex)
            {
                _log?.LogWarning("Configuration watch unavailable (" + ex.GetType().Name
                                 + "); the menu checks the file once per second.");
                _watcher = null;
            }
        }

        /// <summary>True when the operating system watch is live (hot reload without a press).</summary>
        public bool IsWatching => _watcher != null && _watcher.IsWatching;

        /// <summary>Diagnostic: why the watch is not live, or null.</summary>
        public string WatchError => _watcher?.LastError;

        /// <summary>
        /// Detaches the pipeline: every channel this plugin currently overrides is given back to the game first, so
        /// unloading the plugin never leaves a customised caption frozen on a live button. Then the file watch goes.
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { RestoreAll(); }
            catch (Exception) { }
            try { _watcher?.Dispose(); }
            catch (Exception) { }
            _bindings.Clear();
            _live = Empty;
            _settings = null;
        }

        private void RestoreAll()
        {
            if (_live.Count == 0) return;
            // Switching the section off makes Plan hand the native value back on every overridden channel.
            Apply(_live, new MenuTextSettings { Enabled = false });
        }

        /// <summary>Runs after Unity's regular updates. Throttle discovery and config I/O, but correct cached text every frame.</summary>
        public void Pump()
        {
            if (_disposed) return;

            long now = ConfigFileWatcher.NowTicks();
            bool changed = _watcher?.Signal.TryTake(now) == true;
            long readInterval = IsWatching ? RecheckIntervalTicks : FallbackReadIntervalTicks;
            bool recheckDue = (now < _lastReadTicks || now - _lastReadTicks >= readInterval)
                && _watcher?.Signal.IsPending != true;
            bool reload = _settings == null || changed || recheckDue;
            if (reload)
            {
                _lastReadTicks = now;
                ReloadSettings();
            }

            MenuTextSettings settings = _settings;
            bool hasOverrides = settings.Enabled && !settings.IsEmpty;
            (long Layer, int Page) page = default;
            MainMenuGuiLayer layer = hasOverrides ? MenuTextLocator.CurrentPage(out page) : null;
            bool rescan = hasOverrides && (reload || page != _lastPage || MenuTextScanPolicy.ShouldRescan(now, _lastScanTicks));
            if (rescan)
            {
                _lastScanTicks = now;
                Refresh(layer, settings);
            }
            _lastPage = page;

            if (_live.Count == 0 && !rescan && !reload) return;
            Apply(_live, settings, rescan || reload);
            // Retain unlocated overrides for a later restore or rediscovery. Prune at the discovery rate.
            if (!rescan && !reload) return;
            for (int i = _live.Count - 1; i >= 0; i--)
            {
                LiveButton button = _live[i];
                if (!button.Binding.IsClean || (hasOverrides && button.IsLocated)) continue;
                _bindings.Release(button.Slot.Key, button.Pointer);
                _live.RemoveAt(i);
            }
        }

        private void Apply(IReadOnlyList<LiveButton> live, MenuTextSettings settings, bool report = false)
        {
            int failed = 0;
            for (int i = 0; i < live.Count; i++)
            {
                LiveButton button = live[i];
                if (MenuTextLocator.Pointer(button.Item) != button.Pointer)
                {
                    button.Binding.Reset();
                    if (button.IsLocated)
                    {
                        button.IsLocated = false;
                        _lastScanTicks = 0;
                    }
                    continue;
                }

                try
                {
                    string slotKey = button.Slot.Key;
                    bool labelRules = !button.IsSuperseded && settings.HasRules(slotKey, MenuTextChannel.Label);
                    bool hintRules = !button.IsSuperseded && settings.HasRules(slotKey, MenuTextChannel.Hint);
                    if ((button.Binding.Label.IsOverridden || (settings.Enabled && labelRules))
                        && (button.IsLocated || !settings.Enabled || !labelRules))
                        SyncLabel(button, settings);
                    if ((button.Binding.Hint.IsOverridden || (settings.Enabled && hintRules))
                        && (button.IsLocated || !settings.Enabled || !hintRules))
                        SyncHint(button, settings);
                }
                catch (Exception) { failed++; }
            }

            if (report) LogState(settings, live.Count, failed);
        }

        private void SyncLabel(LiveButton live, MenuTextSettings settings)
        {
            string current = MenuTextLocator.ReadLabel(live.Item);
            if (current == null) return;
            live.Binding.Label.Observe(current);
            // The replacement is chosen by the game's own caption: a state line only answers its own state, and
            // anything else falls back to the slot's plain .Label. %Native% therefore expands from that state.
            string configured = live.Binding.Label.Native == null
                ? null
                : settings.OverrideFor(live.Slot.Key, MenuTextChannel.Label, live.Binding.Label.Native);
            // Read the page only when this is the one button that understands the token and the value actually asks
            // for it: no other button, and no plain value, ever crosses into the game just for a name.
            PasteHost host = settings.Enabled && live.Slot.SupportsHostToken && PasteHostToken.Uses(configured)
                ? _pasteHost.Read(live.Pointer, live.Binding.Label.Native)
                : PasteHost.NotApplicable;
            MenuTextWrite write = live.Binding.Label.Plan(settings.Enabled, configured, host);
            if (!write.Write) return;
            SetCaption(live, write.Text);
            live.Binding.Label.Commit(write.Text);
        }

        private void SyncHint(LiveButton live, MenuTextSettings settings)
        {
            CM_TimedButton timed = MenuTextLocator.AsTimed(live.Slot, live.Item);
            if (timed != null)
            {
                TextMeshPro prompt = timed.m_holdPressInfoText;
                if (prompt == null) return;
                string current = prompt.text;
                if (current == null) return;
                live.Binding.Hint.Observe(current);
                string configured = live.Binding.Hint.Native == null
                    ? null
                    : settings.OverrideFor(live.Slot.Key, MenuTextChannel.Hint, live.Binding.Hint.Native);
                MenuTextWrite write = live.Binding.Hint.Plan(settings.Enabled, configured);
                if (!write.Write) return;
                prompt.text = write.Text;
                live.Binding.Hint.Commit(write.Text);
                return;
            }

            // A plain button's own prompt is the body of its native tooltip. The tooltip is never switched on or
            // off here: a button that shows no tooltip in vanilla still shows none.
            TooltipInfo info = live.Item.TooltipInfo;
            if (info == null) return;

            string body = info.TooltipText;
            if (body == null) return;
            live.Binding.Hint.Observe(body);
            string plainText = live.Binding.Hint.Native == null
                ? null
                : settings.OverrideFor(live.Slot.Key, MenuTextChannel.Hint, live.Binding.Hint.Native);
            MenuTextWrite plain = live.Binding.Hint.Plan(settings.Enabled, plainText);
            if (!plain.Write) return;
            info.TooltipText = plain.Text;
            live.Item.TooltipInfo = info;
            live.Binding.Hint.Commit(plain.Text);
        }

        private static void SetCaption(LiveButton live, string text)
        {
            // The hold button declares its own SetText, so it must be called through the native-correct view.
            CM_TimedButton timed = MenuTextLocator.AsTimed(live.Slot, live.Item);
            if (timed != null)
            {
                timed.SetText(text);
                return;
            }
            live.Item.SetText(text);
        }

        private void Refresh(MainMenuGuiLayer layer, MenuTextSettings settings)
        {
            List<LiveButton> current = MenuTextLocator.Refresh(layer, _bindings, settings);
            var located = new HashSet<MenuTextBinding>();
            var foundSlots = new HashSet<string>(StringComparer.Ordinal);
            foreach (LiveButton button in current)
            {
                located.Add(button.Binding);
                foundSlots.Add(button.Slot.Key);
            }

            foreach (LiveButton old in _live)
            {
                if (located.Contains(old.Binding)) continue;
                if (old.Binding.IsClean || MenuTextLocator.Pointer(old.Item) != old.Pointer)
                {
                    _bindings.Release(old.Slot.Key, old.Pointer);
                    continue;
                }
                old.IsLocated = false;
                old.IsSuperseded |= foundSlots.Contains(old.Slot.Key);
                current.Add(old);
            }
            _live = current;
        }

        /// <summary>Uses the shared reader on first tick, a settled save or a fallback check.</summary>
        private void ReloadSettings()
        {
            TemplateStatus status = TemplateStatus.Missing;
            MenuTextSettings next = null;
            try
            {
                LobbyCodeResolution resolution = _store?.Resolve();
                if (resolution != null)
                {
                    status = resolution.Status;
                    next = resolution.Settings?.MenuText;
                }
            }
            catch (Exception) { next = null; }

            _settings = next ?? _settings ?? new MenuTextSettings();

            // A file that could not be opened for a moment is worth a bounded number of extra reads; a malformed file
            // is not (the store already kept the last good values, and the next real edit notifies again).
            if (MenuTextRetryPolicy.IsTransient(status))
            {
                if (_retriesLeft > 0)
                {
                    _retriesLeft--;
                    try
                    {
                        _watcher?.Signal.Arm(ConfigFileWatcher.NowTicks() + MenuTextRetryPolicy.RetryDelayTicks);
                    }
                    catch (Exception) { }
                }
            }
            else
            {
                _retriesLeft = MenuTextRetryPolicy.MaxAttempts;
            }
        }

        /// <summary>Content free: no caption, no prompt, no lobby data — only counts and switch states.</summary>
        private void LogState(MenuTextSettings settings, int liveCount, int failed)
        {
            if (_log == null) return;
            string state = settings.Enabled + "|" + settings.Labels.Count + "|" + settings.Hints.Count + "|"
                           + liveCount + "|" + failed + "|" + IsWatching + "|" + _retriesLeft;
            if (string.Equals(state, _lastState, StringComparison.Ordinal)) return;
            _lastState = state;
            _log.LogInfo("Menu text: enabled=" + settings.Enabled
                         + ", labels=" + settings.Labels.Count
                         + ", hints=" + settings.Hints.Count
                         + ", tracked buttons=" + liveCount
                         + (failed == 0 ? string.Empty : ", unreadable=" + failed)
                         + ", file watch=" + (IsWatching ? "on" : "off")
                         + (WatchError == null ? string.Empty : " (" + WatchError + ")")
                         + (_retriesLeft == MenuTextRetryPolicy.MaxAttempts ? string.Empty : ", retries left=" + _retriesLeft));
        }
    }

    /// <summary>Unity dispatches this component independently of the native page methods.</summary>
    public sealed class MenuTextPump : MonoBehaviour
    {
        private MenuTextService _service;

        public MenuTextPump(IntPtr pointer) : base(pointer) { }

        [HideFromIl2Cpp]
        internal void Bind(MenuTextService service) => _service = service;

        private void LateUpdate()
        {
            try { _service?.Pump(); }
            catch (Exception error) { Plugin.Instance?.ReportMenuPumpError(error); }
        }
    }
}
