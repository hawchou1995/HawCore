using System;
using System.Collections.Generic;
using System.IO;
using BepInEx.Configuration;
using BepInEx.Logging;
using CellMenu;
using HarmonyLib;
using HawCore;
using Il2CppInterop.Runtime;
using HawCore.Modules.Lobby;
using RandomLevel.Core;

namespace HawChow.RandomLevel
{
    /// <summary>
    /// HawCore adapter for the original RandomLevel entry point. It keeps the static surface the
    /// linked production sources call, binds the original sub-options under Chinese section/key
    /// names in the global module cfg, and takes the master switch from HawModule ([模组管理]
    /// 启用模组). The old [General] Enabled key is never bound, so it cannot contradict the
    /// global switch; old English keys are still read once as defaults for the Chinese keys.
    /// </summary>
    internal static class Plugin
    {
        private static readonly HashSet<string> Reported = new HashSet<string>();
        private static readonly ManualLogSource Log = Logger.CreateLogSource("HawCore.RandomLevel");
        private static Harmony _harmony;
        private static Il2CppSystem.Action<eGameStateName, eGameStateName> _stateHandler;
        private static FileSystemWatcher _watcher;
        private static long _lastReloadTicks;
        private static HawModule _module;
        private static bool _running;

        // Config: Chinese sections/keys in the global module file; descriptions stay Chinese.
        internal static ConfigEntry<string> ButtonLabel;
        // 旧配置兼容读取：只读取旧 [General] SettingsButtonEnabled / 本文件旧值，不绑定为设置项，
        // 因此在设置页不可编辑，也不会出现在 c2 文件里误导用户。
        internal static bool SettingsButtonEnabled { get; private set; }
        internal static ConfigEntry<bool> RundownSelectButtonEnabled;
        internal static ConfigEntry<bool> RundownMatchmakeButtonEnabled;
        internal static ConfigEntry<bool> LobbyButtonEnabled;
        internal static ConfigEntry<bool> AutoCreateLobby;
        internal static ConfigEntry<string> Tiers;
        internal static ConfigEntry<string> Scope;
        internal static ConfigEntry<bool> IncludeLocked;
        internal static ConfigEntry<bool> IncludeSinglePlayer;
        internal static ConfigEntry<int> AvoidRecent;
        internal static ConfigEntry<bool> PersistHistory;
        internal static ConfigEntry<int> HistoryCapacity;

        // Test seams: record/avoid real Harmony, IL2CPP and Unity calls in the offline host.
        internal static Action<Harmony, Type> PatchInstaller = (harmony, anchor) => HawPatches.PatchNamespace(harmony, anchor);
        internal static Action<Harmony> PatchRemover = harmony => harmony.UnpatchSelf();
        internal static Action PumpInstaller = () => Pump.Install();
        internal static Action PumpUninstaller = () => Pump.Uninstall();
        internal static Action StateSubscriber = SubscribeStateChanged;
        internal static Action StateUnsubscriber = UnsubscribeStateChanged;
        internal static Action WatcherStarter = StartConfigWatcher;
        internal static Action WatcherStopper = StopConfigWatcher;
        internal static Action EntriesDetacher = () => Entries.DetachAll();
        internal static Action PickerCanceller = () => Picker.CancelPending();

        internal static HawModule Module => _module;

        internal static EntrySwitches Switches => new EntrySwitches(
            _module != null && _module.Active,
            RundownSelectButtonEnabled != null && RundownSelectButtonEnabled.Value,
            RundownMatchmakeButtonEnabled != null && RundownMatchmakeButtonEnabled.Value,
            LobbyButtonEnabled != null && LobbyButtonEnabled.Value);

        internal static PoolScope ScopeMode
        {
            get
            {
                string value = Scope == null ? null : Scope.Value;
                if (string.IsNullOrEmpty(value)) return PoolScope.Single;
                string trimmed = value.Trim();
                if (string.Equals(trimmed, "全部分区", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(trimmed, "all", StringComparison.OrdinalIgnoreCase))
                {
                    return PoolScope.All;
                }
                return PoolScope.Single;
            }
        }

        internal static string ConfigPath => _module == null ? string.Empty : _module.Config.ConfigFilePath;

        internal static string HistoryPath
        {
            get
            {
                var directory = _module == null ? null : Path.GetDirectoryName(_module.Config.ConfigFilePath);
                return string.IsNullOrEmpty(directory)
                    ? "RandomLevel.history.txt"
                    : Path.Combine(directory, "RandomLevel.history.txt");
            }
        }

        private static string NormalizeScope(string value)
        {
            string trimmed = value == null ? string.Empty : value.Trim();
            if (string.Equals(trimmed, "全部分区", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "all", StringComparison.OrdinalIgnoreCase))
            {
                return "全部分区";
            }
            return "当前分区";
        }

        // Binds every sub-option even while the module is disabled, so the settings page can edit
        // them before a restart. Returns false when this exact module instance was already bound.
        internal static bool BindConfig(HawModule module)
        {
            if (module == null) throw new ArgumentNullException(nameof(module));
            if (ReferenceEquals(_module, module) && ButtonLabel != null) return false;
            _module = module;

            var config = module.Config;
            var legacy = LegacyIniValues.Load(config.ConfigFilePath);
            var standalone = LoadStandaloneLegacy();

            string LegacyString(string oldSection, string oldKey, string fallback)
            {
                if (legacy.TryGet(oldSection, oldKey, out var value) && !string.IsNullOrEmpty(value)) return value;
                if (standalone.TryGet(oldSection, oldKey, out value) && !string.IsNullOrEmpty(value)) return value;
                return fallback;
            }

            bool LegacyBool(string oldSection, string oldKey, bool fallback)
            {
                if (legacy.TryGet(oldSection, oldKey, out _)) return legacy.GetBool(oldSection, oldKey, fallback);
                if (standalone.TryGet(oldSection, oldKey, out _)) return standalone.GetBool(oldSection, oldKey, fallback);
                return fallback;
            }

            int LegacyInt(string oldSection, string oldKey, int fallback)
            {
                if (legacy.TryGet(oldSection, oldKey, out _)) return legacy.GetInt(oldSection, oldKey, fallback);
                if (standalone.TryGet(oldSection, oldKey, out _)) return standalone.GetInt(oldSection, oldKey, fallback);
                return fallback;
            }

            ButtonLabel = config.Bind("通用", "按钮文字", LegacyString("General", "ButtonLabel", "随机关卡"),
                "所有入口共用的按钮文字。修改后立即生效。");
            // 旧配置兼容读取：只读取旧值供日志与默认值兼容，不绑定为设置项，也不写入 cfg。
            SettingsButtonEnabled = LegacyBool("General", "SettingsButtonEnabled", true);
            RundownSelectButtonEnabled = config.Bind("通用", "行动页选择行动按钮",
                LegacyBool("General", "RundownSelectButtonEnabled", true),
                "是否注入“选择行动”页面（行动页）“选择行动”按钮正上方一行的入口。修改后立即生效。");
            RundownMatchmakeButtonEnabled = config.Bind("通用", "行动页匹配按钮",
                LegacyBool("General", "RundownMatchmakeButtonEnabled", true),
                "是否注入“选择行动”界面里匹配行（MATCHMAKE DISABLED）正上方一行的入口。修改后立即生效。");
            LobbyButtonEnabled = config.Bind("通用", "大厅按钮",
                LegacyBool("General", "LobbyButtonEnabled", true),
                "是否注入大厅页（“准备好笼梯投放”右侧）的入口。修改后立即生效。");
            AutoCreateLobby = config.Bind("通用", "选关后自动创建大厅",
                LegacyBool("General", "AutoCreateLobby", true),
                "地图页按下入口后，选中关卡就调用游戏自己的建房按钮（“创建大厅”），不必再手动点一次。"
                + "关闭后只选中关卡，回执“已选择（未创建大厅）”，建房仍由玩家自己按游戏按钮。修改后立即生效。");

            Tiers = config.Bind("抽取池", "层级", LegacyString("Pool", "Tiers", "ABCDE"),
                "允许抽到的层级，字母 A-E 的任意组合；留空等同 ABCDE。");
            string legacyScope = LegacyString("Pool", "Scope", "当前分区");
            string initialScope = NormalizeScope(legacyScope);
            Scope = config.Bind("抽取池", "范围", initialScope,
                new ConfigDescription(
                    "抽取范围。当前分区=只在当前分区内随机（地图/大厅只认当前分区；选择分区页尚未选定时用上次可信分区，"
                    + "冷启动则先挑一个有合法候选的可用分区，再在其中抽关）。全部分区=合并全部可用分区的池子。"
                    + "旧值 Single/All 仍按当前分区/全部分区识别。修改后立即生效。",
                    new AcceptableValueList<string>("当前分区", "全部分区")));
            string currentScope = NormalizeScope(Scope.Value);
            if (!string.Equals(currentScope, Scope.Value, StringComparison.Ordinal)) Scope.Value = currentScope;
            IncludeLocked = config.Bind("抽取池", "包含未解锁",
                LegacyBool("Pool", "IncludeLocked", false),
                "是否把尚未解锁的关卡也放进抽取池。默认关闭（只抽可玩关卡）。标记为 HideOnLocked 的关卡永远不抽。");
            IncludeSinglePlayer = config.Bind("抽取池", "包含单人关卡",
                LegacyBool("Pool", "IncludeSinglePlayer", false),
                "大厅内是否把单人专用关卡放进抽取池。默认关闭。");

            AvoidRecent = config.Bind("洗牌袋", "避开最近数量",
                LegacyInt("Bag", "AvoidRecent", 8),
                "洗牌袋换新一圈时，避开最近已生效的 N 个关卡，避免刚打完又抽到同一关。0 表示只保证一圈内不重复。");
            PersistHistory = config.Bind("洗牌袋", "保存历史",
                LegacyBool("Bag", "PersistHistory", true),
                "把已生效的关卡历史写到全局配置目录的 RandomLevel.history.txt，重启游戏后仍然不会马上重复。");
            HistoryCapacity = config.Bind("洗牌袋", "历史上限",
                LegacyInt("Bag", "HistoryCapacity", 32),
                "历史记录上限（条）。修改后立即生效。");
            return true;
        }

        internal static void Start()
        {
            if (_running || _module == null) return;
            _running = true;
            // Only the RandomLevel namespace is patched; the page hooks live in the adapter below.
            ApplyPatches();
            PumpInstaller();
            StateSubscriber();
            WatcherStarter();
            Log.LogInfo(PluginInfo.Name + " " + PluginInfo.Version + " loaded; config=" + ConfigPath
                        + " history=" + HistoryPath
                        + " label='" + ButtonLabel.Value + "'"
                        + " switches[" + Switches + "]"
                        + " (legacy SettingsButtonEnabled=" + SettingsButtonEnabled + " ignored: the settings"
                        + " page entry was removed in 1.0.3)"
                        + " tiers=" + Tiers.Value + " scope=" + ScopeMode
                        + " includeLocked=" + IncludeLocked.Value
                        + " includeSinglePlayer=" + IncludeSinglePlayer.Value
                        + " avoidRecent=" + AvoidRecent.Value + " persistHistory=" + PersistHistory.Value
                        + " historyCapacity=" + HistoryCapacity.Value
                        + "; master=" + HawSettings.Section + "/" + HawSettings.EnabledKey
                        + "; hot reload: watching " + ConfigPath);
        }

        internal static void Stop()
        {
            if (!_running) return;
            _running = false;
            try { WatcherStopper(); } catch (Exception) { }
            try { StateUnsubscriber(); } catch (Exception) { }
            try { PumpUninstaller(); } catch (Exception) { }
            if (_harmony != null)
            {
                try { PatchRemover(_harmony); } catch (Exception) { }
                _harmony = null;
            }
            try { EntriesDetacher(); } catch (Exception) { }
            try { PickerCanceller(); } catch (Exception) { }
            Reported.Clear();
        }

        internal static void Shutdown()
        {
            Stop();
            _module = null;
        }

        internal static bool IsRunning => _running;

        private static LegacyIniValues LoadStandaloneLegacy()
        {
            try
            {
                var configDir = BepInEx.Paths.ConfigPath;
                if (string.IsNullOrEmpty(configDir)) return LegacyIniValues.Load(string.Empty);
                return LegacyIniValues.Load(Path.Combine(configDir, PluginInfo.Guid + ".cfg"));
            }
            catch
            {
                return LegacyIniValues.Load(string.Empty);
            }
        }

        private static void ApplyPatches()
        {
            if (_harmony != null) return;
            try
            {
                _harmony = new Harmony(PluginInfo.Guid + ".HawCore");
                PatchInstaller(_harmony, typeof(Plugin));
                Log.LogInfo("patched: CM_PageRundown_New.Setup/SetPageActive/OnResolutionChange,"
                            + " CM_PageLoadout.Setup/SetPageActive/OnResolutionChange; CM_PageBase.Update is a fallback"
                            + " tick only (the pump is primary); no settings-page hook is installed (that entry is gone)");
                Log.LogInfo("no Harmony patch is installed on the loadout page's master-changed callback: host"
                            + " migration is detected by the main-thread pump instead (state monitor, rate limited)");
            }
            catch (Exception error)
            {
                try { if (_harmony != null) PatchRemover(_harmony); } catch (Exception) { }
                _harmony = null;
                Log.LogError("could not install the page hooks (" + error.GetType().Name + ": " + error.Message
                             + "); no entry is injected in this session.");
            }
        }

        private static void SubscribeStateChanged()
        {
            try
            {
                _stateHandler = DelegateSupport.ConvertDelegate<Il2CppSystem.Action<eGameStateName, eGameStateName>>(
                    (Action<eGameStateName, eGameStateName>)((from, to) => Entries.OnGameStateChanged(from, to)));
                GameStateManager.add_OnGameStateChanged(_stateHandler);
                Log.LogInfo("subscribed to GameStateManager.OnGameStateChanged (hide/restore on state transitions)");
            }
            catch (Exception error)
            {
                _stateHandler = null;
                Log.LogWarning("could not subscribe to the game state event (" + error.GetType().Name + ": "
                               + error.Message + "); entries are then only re-evaluated on page events and presses.");
            }
        }

        private static void UnsubscribeStateChanged()
        {
            if (_stateHandler == null) return;
            GameStateManager.remove_OnGameStateChanged(_stateHandler);
            _stateHandler = null;
        }

        // ---- config hot reload -----------------------------------------------------------------------

        private static void StartConfigWatcher()
        {
            try
            {
                if (_module == null) return;
                string filePath = _module.Config.ConfigFilePath;
                string directory = Path.GetDirectoryName(filePath);
                string file = Path.GetFileName(filePath);
                if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                {
                    Log.LogWarning("config directory does not exist yet: " + directory + "; hot reload is off");
                    return;
                }

                _watcher = new FileSystemWatcher(directory, file)
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime
                                   | NotifyFilters.FileName,
                    IncludeSubdirectories = false,
                    EnableRaisingEvents = true,
                };
                _watcher.Changed += OnConfigFileTouched;
                _watcher.Created += OnConfigFileTouched;
                _watcher.Renamed += OnConfigFileTouched;
                _watcher.Deleted += OnConfigFileTouched;
                Log.LogInfo("config watcher started on " + filePath);
            }
            catch (Exception error)
            {
                Log.LogWarning("could not watch the config file (" + error.GetType().Name + ": " + error.Message
                               + "); config changes then apply on the next press or page event.");
            }
        }

        private static void StopConfigWatcher()
        {
            if (_watcher == null) return;
            try
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Changed -= OnConfigFileTouched;
                _watcher.Created -= OnConfigFileTouched;
                _watcher.Renamed -= OnConfigFileTouched;
                _watcher.Deleted -= OnConfigFileTouched;
                _watcher.Dispose();
            }
            catch (Exception error)
            {
                WarnOnce("watcher-stop", error);
            }
            _watcher = null;
        }

        private static void OnConfigFileTouched(object sender, FileSystemEventArgs args)
        {
            RunOnMainThread(() => ApplyConfigFromDisk("file watcher: " + args.ChangeType));
        }

        internal static void RunOnMainThread(Action action)
        {
            MainThreadQueue.Enqueue(action);
        }

        internal static void ApplyConfigFromDisk(string why)
        {
            long now = DateTime.UtcNow.Ticks;
            long previous = System.Threading.Interlocked.Read(ref _lastReloadTicks);
            if (now - previous < TimeSpan.TicksPerMillisecond * 250L) return;
            System.Threading.Interlocked.Exchange(ref _lastReloadTicks, now);

            try
            {
                ReloadConfig();
            }
            catch (Exception error)
            {
                WarnOnce("config-reload", error);
                return;
            }

            try
            {
                Entries.SyncSwitches();
                Entries.Relabel();
                Picker.OnConfigReloaded();
                LogInfo("config applied (" + why + "): switches[" + Switches + "]"
                        + " label='" + ButtonLabel.Value + "'"
                        + " (legacy SettingsButtonEnabled=" + SettingsButtonEnabled + " ignored)"
                        + " tiers=" + Tiers.Value + " scope=" + ScopeMode + " includeLocked=" + IncludeLocked.Value
                        + " includeSinglePlayer=" + IncludeSinglePlayer.Value
                        + " avoidRecent=" + AvoidRecent.Value + " persistHistory=" + PersistHistory.Value
                        + " historyCapacity=" + HistoryCapacity.Value);
            }
            catch (Exception error)
            {
                WarnOnce("config-apply", error);
            }
        }

        internal static void ReloadConfig()
        {
            try
            {
                _module?.Config.Reload();
            }
            catch (Exception error)
            {
                WarnOnce("config-reload-file", error);
            }
        }

        internal static void LogInfo(string message)
        {
            try { Log.LogInfo(message); } catch (Exception) { }
        }

        internal static void LogWarning(string message)
        {
            try { Log.LogWarning(message); } catch (Exception) { }
        }

        internal static void LogInfoOnce(string key, string message)
        {
            if (!Reported.Add("i:" + key)) return;
            LogInfo(message);
        }

        internal static void WarnOnce(string key, Exception error)
        {
            if (error == null) return;
            if (!Reported.Add("w:" + key)) return;
            try { Log.LogWarning("[" + key + "] " + error.GetType().Name + ": " + error.Message); } catch (Exception) { }
        }

        internal static void SaveHistory(LevelHistory history)
        {
            if (history == null) return;
            try
            {
                if (PersistHistory == null || !PersistHistory.Value) return;
                File.WriteAllText(HistoryPath, history.ToText());
            }
            catch (Exception error)
            {
                WarnOnce("history-save", error);
            }
        }

        // ---- page hooks (unchanged targets and behaviour from the standalone entry) ------------------

        [HarmonyPatch(typeof(CM_PageBase), nameof(CM_PageBase.Update))]
        private static class PageUpdateFallbackPatch
        {
            private static void Postfix()
            {
                if (Pump.Independent) return;
                Pump.Tick();
            }
        }

        [HarmonyPatch(typeof(CM_PageRundown_New), nameof(CM_PageRundown_New.Setup))]
        private static class RundownSetupPatch
        {
            private static void Postfix(CM_PageRundown_New __instance)
            {
                try { MainThreadQueue.Drain(); RundownEntry.Attach(__instance); Entries.Refresh(); }
                catch (Exception error) { WarnOnce("rundown-setup", error); }
            }
        }

        [HarmonyPatch(typeof(CM_PageRundown_New), nameof(CM_PageRundown_New.SetPageActive))]
        private static class RundownPageActivePatch
        {
            private static void Postfix(CM_PageRundown_New __instance, bool active)
            {
                try
                {
                    MainThreadQueue.Drain();
                    RundownEntry.OnPageActive(active);
                    if (active) RundownEntry.Attach(__instance);
                    Entries.Refresh();
                }
                catch (Exception error) { WarnOnce("rundown-page-active", error); }
            }
        }

        [HarmonyPatch(typeof(CM_PageRundown_New), nameof(CM_PageRundown_New.OnResolutionChange))]
        private static class RundownResolutionPatch
        {
            private static void Postfix(CM_PageRundown_New __instance)
            {
                try { RundownEntry.Relayout(__instance); Entries.Refresh(); }
                catch (Exception error) { WarnOnce("rundown-resolution", error); }
            }
        }

        [HarmonyPatch(typeof(CM_PageLoadout), nameof(CM_PageLoadout.Setup))]
        private static class LobbySetupPatch
        {
            private static void Postfix(CM_PageLoadout __instance)
            {
                try { MainThreadQueue.Drain(); LobbyEntry.Attach(__instance); Entries.Refresh(); }
                catch (Exception error) { WarnOnce("lobby-setup", error); }
            }
        }

        [HarmonyPatch(typeof(CM_PageLoadout), nameof(CM_PageLoadout.SetPageActive))]
        private static class LobbyPageActivePatch
        {
            private static void Postfix(CM_PageLoadout __instance, bool active)
            {
                try
                {
                    MainThreadQueue.Drain();
                    LobbyEntry.OnPageActive(active);
                    if (active) LobbyEntry.Attach(__instance);
                    Entries.Refresh();
                }
                catch (Exception error) { WarnOnce("lobby-page-active", error); }
            }
        }

        [HarmonyPatch(typeof(CM_PageLoadout), nameof(CM_PageLoadout.OnResolutionChange))]
        private static class LobbyResolutionPatch
        {
            private static void Postfix(CM_PageLoadout __instance)
            {
                try { LobbyEntry.Relayout(__instance); Entries.Refresh(); }
                catch (Exception error) { WarnOnce("lobby-resolution", error); }
            }
        }
    }
}
