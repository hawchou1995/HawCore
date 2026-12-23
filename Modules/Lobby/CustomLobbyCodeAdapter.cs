using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx.Configuration;
using BepInEx.Logging;
using CellMenu;
using CustomLobbyCode.Core;
using HarmonyLib;
using HawCore;
using UnityEngine;

namespace CustomLobbyCode
{
    /// <summary>
    /// HawCore adapter for the original CustomLobbyCode entry point. The linked production files
    /// keep their original static surface (Plugin.Instance, Plugin.CopyService and
    /// ReportMenuPumpError); this class replaces the BepInPlugin entry, takes its master switch
    /// from HawModule, and binds every template/option/menu text/state entry in the single-source
    /// global module config under Chinese section and key names. A private runtime mirror in the
    /// linked Core's original English key space is rendered from those entries for the parser.
    /// </summary>
    internal sealed class Plugin
    {
        private readonly HawModule _module;
        private readonly ManualLogSource _log;
        private readonly List<Harmony> _harmony = new List<Harmony>();
        private readonly List<Type> _seamHooks = new List<Type>();
        private readonly List<MenuEntry> _menuEntries = new List<MenuEntry>();
        private readonly object mirrorGate = new object();
        private CopyService _copyService;
        private MenuTextService _menuText;
        private MenuTextPump _menuPump;
        private ConfigEntry<string> _template;
        private ConfigEntry<bool> _resolveRundownToken;
        private ConfigEntry<double> _rundownIndexCacheSeconds;
        private ConfigEntry<bool> _logCopyResult;
        private ConfigEntry<bool> _enableMenuText;
        private string _mirrorPath = string.Empty;
        private bool _copyHookInstalled;
        private bool _reportedMenuPumpError;
        private bool _loaded;
        private bool _configurationBound;

        private static Plugin _bound;

        internal static Plugin Instance { get; private set; }

        /// <summary>The copy pipeline used by the button hook, or null while the module is disabled.</summary>
        internal static CopyService CopyService => Instance?._copyService;

        // Test seams: record/avoid real Harmony patches and Unity component creation.
        internal static Func<Type, bool> HookInstaller;
        internal static Action HookUninstaller;
        internal static Action<Plugin, MenuTextService> MenuPumpStarter;
        internal static Func<string> LegacyConfigPathProvider;

        // Set by the test pump starter so the release path records the component disposal.
        internal Action TestPumpDisposed;

        private sealed class MenuEntry
        {
            public string CoreKey;
            public string ChineseKey;
            public MenuTextSlot Slot;
            public MenuTextChannel Channel;
            public string StateName; // null for the plain Label/Hint entry
            public ConfigEntry<string> Entry;
        }

        private static readonly Dictionary<string, string> SlotChinese = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Rundown.Connect"] = "行动页.连接",
            ["Rundown.Join"] = "行动页.加入",
            ["Rundown.Matchmake"] = "行动页.匹配",
            ["Rundown.JoinServerId"] = "行动页.按编号加入",
            ["Rundown.PasteServerId"] = "行动页.粘贴大厅编号",
            ["Rundown.SelectRundown"] = "行动页.选择行动",
            ["ExpeditionWindow.Host"] = "任务窗口.创建大厅",
            ["ExpeditionWindow.ChangeExpedition"] = "任务窗口.更改任务",
            ["Loadout.Ready"] = "装备页.准备",
            ["Loadout.Drop"] = "装备页.下放",
            ["Loadout.ChangeLoadout"] = "装备页.更改配装",
            ["Loadout.CopyLobbyId"] = "装备页.复制大厅编号",
            ["Loadout.Discord"] = "装备页.官方社区",
            ["Fail.RestartCheckpoint"] = "失败页.从检查点重开",
            ["Fail.GoToLobby"] = "失败页.返回大厅",
            ["Success.LeaveExpedition"] = "成功页.离开任务",
            ["Settings.CopyLobbyId"] = "设置页.复制大厅编号",
        };

        private Plugin(HawModule module)
        {
            _module = module;
            _log = BepInEx.Logging.Logger.CreateLogSource("HawCore.CustomLobbyCode");
        }

        internal HawModule Module => _module;

        // 已与某个 HawModule 绑定的实例（重复注册时直接复用，避免重复绑定同一份配置）。
        internal static bool IsBoundTo(HawModule module)
            => _bound != null && ReferenceEquals(_bound._module, module);

        internal static Plugin Bind(HawModule module)
        {
            if (module == null) throw new ArgumentNullException(nameof(module));
            if (_bound != null && ReferenceEquals(_bound._module, module)) return _bound;
            // 新模块实例（例如测试重置 HawSettings 后重新注册）：解绑旧实例，避免旧实例的
            // SettingChanged / Unload 回调作用于新配置，也避免其保留旧的已加载状态。
            var previous = _bound;
            if (previous != null)
            {
                _bound = null;
                try { previous.Shutdown(); } catch (Exception) { }
            }
            var adapter = new Plugin(module);
            _bound = adapter;
            adapter.BindConfiguration();
            return adapter;
        }

        internal static string ResolveConfigPath(HawModule module)
            => module.Config.ConfigFilePath;

        // Runtime mirror lives beside the module config in the same global directory (never in
        // the system temp directory), so user template text stays inside GTFO_HawCore. The
        // directory is the real config directory, which in tests is the scratch override root.
        internal static string MirrorPathFor(HawModule module)
        {
            var real = ResolveConfigPath(module);
            var directory = Path.GetDirectoryName(real);
            if (string.IsNullOrEmpty(directory)) directory = HawSettings.Root;
            return Path.Combine(directory, "runtime", "CustomLobbyCode.runtime.cfg");
        }

        internal string MirrorPath => _mirrorPath;

        // Binds every user-facing setting in module.Config under Chinese sections/keys. Existing
        // values in the file always win. An old standalone English config only seeds the current
        // value when a Chinese key is first created; the template DefaultValue stays the minimal public default.
        private void BindConfiguration()
        {
            var config = _module.Config;
            LobbyCodeSettings legacySettings = null;
            string legacyTemplate = null;
            var legacyPath = LegacyConfigPath();
            if (!string.IsNullOrEmpty(legacyPath) && File.Exists(legacyPath))
            {
                try
                {
                    var resolution = new LobbyCodeSettingsStore(legacyPath).Resolve();
                    if (resolution.Settings != null)
                    {
                        legacySettings = resolution.Settings;
                        legacyTemplate = resolution.Template;
                    }
                }
                catch
                {
                    legacySettings = null;
                }
            }
            legacySettings ??= new LobbyCodeSettings();
            bool moduleHadTemplateKey = ModuleConfigHasTemplateKey(config.ConfigFilePath);
            _template = config.Bind("模板", "模板", LobbyCodeSettings.DefaultTemplate,
                "复制到剪贴板的内容。可用变量：%LobbyID% %OpenSlots% %MaxPlayerSlots% %PlayerCount% %Rundown% %Level% "
                + "%ExpeditionName% %ExpeditionPrefix% %ExpeditionNumber% %ExpeditionTier% %ExpeditionWithNumber% %RundownBlock%。"
                + "变量、反引号和富文本标签原样保留；留空时复制游戏原版房码。修改后立即生效。");
            if (!moduleHadTemplateKey && legacyTemplate != null)
            {
                // First upgrade from the standalone mod: keep the old template only as the current value.
                // DefaultValue remains LobbyCodeSettings.DefaultTemplate, so reset and reopen never restore it.
                _template.Value = legacyTemplate;
            }
            _resolveRundownToken = config.Bind("选项", "解析地图包", legacySettings.ResolveRundownToken,
                "是否把 %Rundown% 解析为当前地图包与版本（官方地图显示“原版”）；关闭后只输出当前地图块名。修改后立即生效。");
            _rundownIndexCacheSeconds = config.Bind("选项", "地图包索引缓存秒数", legacySettings.RundownIndexCacheSeconds,
                new ConfigDescription(
                    "本地地图包索引的复用秒数，必须大于 0。修改后立即生效。",
                    new AcceptableValueRange<double>(1.0, 3600.0)));
            _logCopyResult = config.Bind("选项", "记录复制结果", legacySettings.LogCopyResult,
                "每次复制结果变化时在日志里写一行（不记录模板正文与房码）。修改后立即生效。");
            _enableMenuText = config.Bind("菜单", "启用菜单文字", legacySettings.MenuText?.Enabled ?? true,
                "是否应用下面的原生菜单按钮文字与提示覆盖。关闭后所有按钮立即恢复游戏原版文字。修改后立即生效。");

            var menu = legacySettings.MenuText ?? new MenuTextSettings();
            foreach (var slot in MenuTextCatalog.All)
            {
                var chineseSlot = SlotChinese.TryGetValue(slot.Key, out var mapped) ? mapped : slot.Key;
                string labelDefault = menu.LabelFor(slot.Key) ?? string.Empty;
                string hintDefault = menu.HintFor(slot.Key) ?? string.Empty;
                string labelKey = chineseSlot + ".文字";
                string hintKey = chineseSlot + ".提示";
                AddMenuEntry(config, slot, MenuTextChannel.Label, null,
                    slot.KeyFor(MenuTextChannel.Label), labelKey, labelDefault,
                    slot.Description + "（按钮文字）。留空保持游戏原版；可用 %Native% 保留游戏原文；富文本标签原样保留。修改后立即生效。");
                AddMenuEntry(config, slot, MenuTextChannel.Hint, null,
                    slot.KeyFor(MenuTextChannel.Hint), hintKey, hintDefault,
                    slot.Description + "（" + (slot.IsTimed ? "长按提示" : "悬停提示") + "）。留空保持游戏原版；可用 %Native% 保留游戏原文"
                    + (slot.SupportsHostToken ? "；支持 %Host% 或 {0} 取粘贴按钮上的房主名。" : "。")
                    + "修改后立即生效。");
                foreach (var state in slot.States)
                {
                    string stateDefault = LegacyStateValue(menu, slot, state, MenuTextChannel.Label);
                    string suffix = channelText(MenuTextChannel.Label) + "." + state.Note;
                    AddMenuEntry(config, slot, MenuTextChannel.Label, state.Name,
                        slot.StateKey(state, MenuTextChannel.Label), chineseSlot + "." + suffix, stateDefault,
                        slot.Description + "（按钮文字·" + state.Note + "状态）。等号左边是游戏原文「" + state.Native
                        + "」，右边换成你的文字；右边留空沿用上面的通用按钮文字。修改后立即生效。");
                    string hintSuffix = channelText(MenuTextChannel.Hint) + "." + state.Note;
                    AddMenuEntry(config, slot, MenuTextChannel.Hint, state.Name,
                        slot.StateKey(state, MenuTextChannel.Hint), chineseSlot + "." + hintSuffix,
                        LegacyStateValue(menu, slot, state, MenuTextChannel.Hint),
                        slot.Description + "（提示·" + state.Note + "状态）。等号左边是游戏原文「" + state.Native
                        + "」，右边换成你的提示文字；右边留空沿用上面的通用提示。修改后立即生效。");
                }
            }

            try { config.Save(); } catch (Exception ex) { _log.LogWarning("配置保存失败：" + ex.GetType().Name + "：" + ex.Message); }
            config.SettingChanged += OnSettingChanged;
            SyncMirror();
            _configurationBound = true;
        }

        private static string channelText(MenuTextChannel channel)
            => channel == MenuTextChannel.Label ? "文字" : "提示";

        private static string LegacyStateValue(MenuTextSettings menu, MenuTextSlot slot, MenuTextState state, MenuTextChannel channel)
        {
            var rules = menu.StateRules;
            if (rules != null)
            {
                for (int i = 0; i < rules.Count; i++)
                {
                    var rule = rules[i];
                    if (rule.Channel == channel && string.Equals(rule.SlotKey, slot.Key, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(rule.StateName, state.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        return (rule.Native.Length > 0 ? rule.Native : state.Native) + " => " + rule.Text;
                    }
                }
            }
            return slot.DefaultStateValue(state);
        }

        private void AddMenuEntry(ConfigFile config, MenuTextSlot slot, MenuTextChannel channel, string stateName,
            string coreKey, string chineseKey, string defaultValue, string description)
        {
            var entry = config.Bind("菜单", chineseKey, defaultValue ?? string.Empty, description);
            _menuEntries.Add(new MenuEntry
            {
                CoreKey = coreKey,
                ChineseKey = chineseKey,
                Slot = slot,
                Channel = channel,
                StateName = stateName,
                Entry = entry,
            });
        }

        private void OnSettingChanged(object sender, SettingChangedEventArgs e)
        {
            try
            {
                if (_configurationBound) SyncMirror();
            }
            catch (Exception ex)
            {
                _log?.LogWarning("配置同步失败：" + ex.GetType().Name + "：" + ex.Message);
            }
        }

        // Renders the private English-key mirror from the bound Chinese entries. Nothing here
        // rewrites module.Config, so the global master switch, user rich text and unknown keys in
        // the user's file are never touched by the bridge.
        internal bool SyncMirror()
        {
            lock (mirrorGate)
            {
                if (!_configurationBound && _template == null) return false;
                try
                {
                    var builder = new StringBuilder();
                    var nl = "\n";
                    builder.Append("[Template]").Append(nl);
                    AppendEntry(builder, "Template", _template?.Value ?? string.Empty, nl);
                    builder.Append(nl).Append("[Options]").Append(nl);
                    AppendEntry(builder, "ResolveRundownToken", (_resolveRundownToken?.Value ?? true) ? "true" : "false", nl);
                    AppendEntry(builder, "RundownIndexCacheSeconds",
                        (_rundownIndexCacheSeconds?.Value ?? 60.0).ToString(CultureInfo.InvariantCulture), nl);
                    AppendEntry(builder, "LogCopyResult", (_logCopyResult?.Value ?? true) ? "true" : "false", nl);
                    builder.Append(nl).Append("[Menu]").Append(nl);
                    AppendEntry(builder, "EnableMenuText", (_enableMenuText?.Value ?? true) ? "true" : "false", nl);
                    for (int i = 0; i < _menuEntries.Count; i++)
                    {
                        var item = _menuEntries[i];
                        AppendEntry(builder, item.CoreKey, item.Entry?.Value ?? string.Empty, nl);
                    }

                    var path = _mirrorPath = MirrorPathFor(_module);
                    var directory = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                    var text = builder.ToString();
                    if (File.Exists(path))
                    {
                        try
                        {
                            if (string.Equals(File.ReadAllText(path), text, StringComparison.Ordinal)) return true;
                        }
                        catch { }
                    }
                    var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    File.WriteAllText(temp, text, new UTF8Encoding(false));
                    File.Move(temp, path, true);
                    return true;
                }
                catch (Exception ex)
                {
                    _log?.LogWarning("配置镜像写入失败：" + ex.GetType().Name + "：" + ex.Message);
                    return false;
                }
            }
        }

        private static void AppendEntry(StringBuilder builder, string key, string value, string nl)
        {
            value ??= string.Empty;
            value = value.Replace("\r\n", "\n").Replace('\r', '\n');
            var lines = value.Split('\n');
            builder.Append(key).Append(" = ").Append(lines[0]).Append(nl);
            for (int i = 1; i < lines.Length; i++)
            {
                builder.Append("    ").Append(lines[i]).Append(nl);
            }
        }

        internal bool Load()
        {
            if (_loaded) return false;
            _loaded = true;
            Instance = this;
            _reportedMenuPumpError = false;
            try
            {
                SyncMirror();
                var corePath = _mirrorPath;
                _copyService = new CopyService(corePath, _log);
                LobbyCodeSettingsStore store = _copyService.Store;
                if (store.EnsureCreated())
                {
                    _log.LogInfo("Created default runtime mirror at " + corePath + ".");
                }
                else if (!string.IsNullOrEmpty(store.LastCreateError))
                {
                    _log.LogWarning("Runtime mirror could not be created at " + corePath + " (" + store.LastCreateError + ").");
                }
                _log.LogInfo("Configuration: " + ResolveConfigPath(_module)
                             + " (single-source Chinese entries; legacy English standalone configs are migrated on first run; "
                             + "runtime mirror: " + corePath + ").");

                // ---- the feature: the native copy button --------------------------------------------
                _copyHookInstalled = InstallHook(typeof(CopyLobbyIdButtonPressPatch));
                // Fallback locator only: the press hook above is the feature, this postfix remembers the page.
                InstallHook(typeof(SettingsPageSetupPatch));
                if (_copyHookInstalled)
                {
                    _log.LogInfo("Hooked the native copy-lobby-id button: CM_Item.OnBtnPress (prefix) on the loadout and settings pages.");
                }
                else
                {
                    _log.LogError("The native copy-lobby-id button could not be hooked; every press keeps the game's own behaviour. "
                                  + "Menu text refresh uses its own component.");
                }

                try
                {
                    _menuText = new MenuTextService(store, _log);
                    if (MenuPumpStarter != null)
                    {
                        MenuPumpStarter(this, _menuText);
                    }
                    else
                    {
                        _menuPump = HawCorePlugin.Current?.AddComponent<MenuTextPump>();
                        if (_menuPump == null) throw new InvalidOperationException("Unity did not create the menu text component.");
                        _menuPump.Bind(_menuText);
                    }
                    _log.LogInfo("Menu text uses an independent main-thread component for native labels and hints.");
                }
                catch (Exception ex)
                {
                    DetachMenuText();
                    _log.LogError("Menu text component could not start (" + ex.GetType().Name + ": " + ex.Message
                                  + "); the copy button hook is independent.");
                }

                try
                {
                    LobbyCodeResolution resolution = store.Resolve();
                    _log.LogInfo("Loaded. Template source status=" + resolution.Status
                                 + ", kind=" + (resolution.IsOwnConfig ? "own cfg" : "built-in default")
                                 + ", detail=" + resolution.Detail);
                    MenuTextSettings menu = resolution.Settings.MenuText ?? new MenuTextSettings();
                    _log.LogInfo("Menu text section: enabled=" + menu.Enabled
                                 + ", label overrides=" + menu.Labels.Count
                                 + ", hint overrides=" + menu.Hints.Count
                                 + (menu.IsEmpty ? " (every button keeps the game's own text)" : string.Empty)
                                 + ", slots=" + MenuTextCatalog.All.Count
                                 + ", copy hook=" + (_copyHookInstalled ? "on" : "off")
                                 + ", menu pump=" + (_menuPump == null && MenuPumpStarter == null ? "off" : "on")
                                 + ", file watch=" + (_menuText == null ? "not installed"
                                     : _menuText.IsWatching ? "on" : "off (" + (_menuText.WatchError ?? "not available") + ")"));
                }
                catch (Exception ex)
                {
                    _log.LogWarning("Configuration status unavailable: " + ex.GetType().Name + " " + ex.Message);
                }
            }
            catch (Exception ex)
            {
                _log.LogError("CustomLobbyCode could not load (" + ex.GetType().Name + ": " + ex.Message + ").");
                Unload();
                return false;
            }
            return true;
        }

        internal void Unload()
        {
            if (!_loaded)
            {
                if (ReferenceEquals(Instance, this)) Instance = null;
                return;
            }
            _loaded = false;
            for (int i = 0; i < _harmony.Count; i++)
            {
                try { _harmony[i].UnpatchSelf(); }
                catch (Exception) { }
            }
            _harmony.Clear();
            if (_seamHooks.Count > 0)
            {
                try { HookUninstaller?.Invoke(); } catch (Exception) { }
                _seamHooks.Clear();
            }
            _copyService = null;
            DetachMenuText();
            CopyButtonLocator.Reset();
            if (ReferenceEquals(Instance, this)) Instance = null;
        }

        internal void Shutdown()
        {
            Unload();
            if (_module != null)
            {
                try { _module.Config.SettingChanged -= OnSettingChanged; } catch (Exception) { }
            }
            _configurationBound = false;
            if (ReferenceEquals(_bound, this)) _bound = null;
        }

        internal void ReportMenuPumpError(Exception error)
        {
            if (_reportedMenuPumpError) return;
            _reportedMenuPumpError = true;
            _log?.LogWarning("Menu text refresh failed (" + error.GetType().Name + ": " + error.Message + ").");
        }

        private void DetachMenuText()
        {
            MenuTextService menu = _menuText;
            _menuText = null;
            if (MenuPumpStarter != null)
            {
                try { TestPumpDisposed?.Invoke(); } catch (Exception) { }
                TestPumpDisposed = null;
            }
            else
            {
                try
                {
                    if (_menuPump != null)
                    {
                        _menuPump.Bind(null);
                        UnityEngine.Object.Destroy(_menuPump);
                    }
                }
                catch (Exception ex) { _log?.LogWarning("Could not destroy menu text component: " + ex.GetType().Name); }
            }
            _menuPump = null;
            try { menu?.Dispose(); }
            catch (Exception) { }
        }

        private bool InstallHook(Type patchClass)
        {
            if (HookInstaller != null)
            {
                bool ok = HookInstaller(patchClass);
                if (ok) _seamHooks.Add(patchClass);
                return ok;
            }
            var harmony = new Harmony(HawCore.HawPluginInfo.Guid + ".CustomLobbyCode." + patchClass.Name);
            try
            {
                // 精确类安装：CreateClassProcessor(patchClass).Patch() 只处理本类型，
                // 不像 PatchAll(Type) 可能按程序集扫描而带上其它模块的补丁。
                var patched = harmony.CreateClassProcessor(patchClass).Patch();
                if (patched == null || patched.Count == 0)
                {
                    try { harmony.UnpatchSelf(); }
                    catch (Exception) { }
                    _log.LogError("Hook " + patchClass.Name + " applied no patches; only this hook class was rolled back.");
                    return false;
                }
                _harmony.Add(harmony);
                return true;
            }
            catch (Exception ex)
            {
                try { harmony.UnpatchSelf(); }
                catch (Exception) { }
                _log.LogError("Hook " + patchClass.Name + " could not be bound (" + ex.GetType().Name + ": " + ex.Message
                              + "); only this hook class was rolled back.");
                return false;
            }
        }

        private static string LegacyConfigPath()
        {
            try
            {
                if (LegacyConfigPathProvider != null) return LegacyConfigPathProvider();
                var dir = BepInEx.Paths.ConfigPath;
                return string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, "HawChow.CustomLobbyCode.cfg");
            }
            catch
            {
                return null;
            }
        }

        // Reads the module cfg from disk before Bind: a key that exists in the file is an orphaned
        // entry in BepInEx until Bind, so enumerating ConfigFile entries cannot see it yet.
        private static bool ModuleConfigHasTemplateKey(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                string section = string.Empty;
                foreach (var raw in File.ReadAllText(path).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
                {
                    string line = raw.Trim().TrimStart('\uFEFF');
                    if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith(";", StringComparison.Ordinal))
                        continue;
                    if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal))
                    {
                        section = line.Substring(1, line.Length - 2).Trim();
                        continue;
                    }
                    if (!string.Equals(section, "模板", StringComparison.OrdinalIgnoreCase)) continue;
                    int equals = line.IndexOf('=');
                    if (equals > 0 && string.Equals(line.Substring(0, equals).Trim(), "模板", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false;
            }
            catch
            {
                // An existing file that cannot be read must not be seeded with the old standalone template.
                return true;
            }
        }
    }
}
