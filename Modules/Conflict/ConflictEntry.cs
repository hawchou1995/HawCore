using System;
using CellMenu;
using HarmonyLib;
using HawCore;
using TeamModVersions;
using UnityEngine;

namespace HawCore.ConflictModList;

/// <summary>
/// HawCore 模块注册器（非抽象、公共无参构造，由核心按完整类型名排序后调用一次）。
/// 内置 conflictmodlist：默认开、辅助、开关即时生效且只控制对照面板。
/// </summary>
public sealed class ConflictModListModule : IHawModule
{
    public void Register()
    {
        var module = HawSettings.Register(
            "ConflictModList",
            "模组对照",
            "辅助",
            "大厅网络状态与团队已加载模组版本对照。开关即时生效，仅控制对照面板（含入口与输入）；关闭面板不影响大厅网络显示、探针回声与版本互报。",
            defaultEnabled: true,
            restartRequired: false);
        var host = new ConflictHost(module);
        HawSettings.OnUnload(() => host.Unload());
        host.Load();
    }
}

/// <summary>
/// 只读链接的 conflictmodlist 生产源码宿主：负责配置、补丁与驱动组件生命周期。
/// 大厅网络 HUD、探针与版本清单互报随 HawCore 始终运行；模块 Enabled 只经
/// <see cref="TeamVersionsDriver.SetPanelEnabled"/> 即时控制对照面板、入口与输入。
/// </summary>
internal sealed class ConflictHost : HawModuleBase
{
    private readonly HawModule module;
    private Harmony? patches;
    private TeamVersionsDriver? driver;

    public ConflictHost(HawModule module) : base(module) => this.module = module;

    public override void Load()
    {
        Plugin.Logger = Log;
        Plugin.ShowMatches = Config.Bind(
            ConflictDisplayOptions.Section,
            ConflictDisplayOptions.ShowMatchingModsKey,
            ConflictDisplayOptions.ShowMatchingModsDefault,
            ConflictDisplayOptions.ShowMatchingModsDescription);
        MigrateLegacyDisplayOption(Plugin.ShowMatches);

        driver = AddComponent<TeamVersionsDriver>();
        Plugin.Driver = driver;
        driver.SetPanelEnabled(module.Enabled);
        module.EnabledChanged += OnEnabledChanged;

        // 使用 HawCore 专用 Harmony ID，避免与独立 conflictmodlist（Plugin.Id 同名）互撤补丁。
        patches = new Harmony("HawCore.ConflictModList");
        PatchPostfix(patches, typeof(CM_PageLoadout), nameof(CM_PageLoadout.SetPageActive), null, nameof(AfterSetPageActive));
        PatchPostfix(patches, typeof(CM_PageLoadout), nameof(CM_PageLoadout.SetPopupVisible), new[] { typeof(bool) }, nameof(AfterSetPopupVisible));
        if (PatchLobbyPress(patches)) driver.EnableMouseActions();

        Log.LogInfo($"{Plugin.ModName} 已加载（HawCore 内置）：大厅网络状态与模组清单互报始终开启；对照面板开关即时生效。");
    }

    private void OnEnabledChanged(bool enabled)
    {
        try { driver?.SetPanelEnabled(enabled); }
        catch (Exception e) { Log.LogWarning($"切换对照面板开关失败：{e.Message}"); }
    }

    // 旧版 [Display] ShowMatchingMods 只读识别：新中文键未出现在配置文件中时沿用旧值，不重写旧键。
    private void MigrateLegacyDisplayOption(BepInEx.Configuration.ConfigEntry<bool> entry)
    {
        try
        {
            var path = Config.ConfigFilePath;
            if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return;
            var text = System.IO.File.ReadAllText(path);
            if (ConflictLegacyConfig.HasKey(text, ConflictDisplayOptions.Section, ConflictDisplayOptions.ShowMatchingModsKey)) return;
            if (ConflictLegacyConfig.TryReadLegacyShowMatching(text, out var legacy))
            {
                entry.Value = legacy;
                Log.LogInfo($"已识别旧版配置 {ConflictDisplayOptions.LegacySection}/{ConflictDisplayOptions.LegacyShowMatchingModsKey}={legacy}，应用于「{ConflictDisplayOptions.Section}/{ConflictDisplayOptions.ShowMatchingModsKey}」。");
            }
        }
        catch (Exception e) { Log.LogDebug($"读取旧版显示配置失败：{e.Message}"); }
    }

    private static void PatchPostfix(Harmony harmony, Type type, string method, Type[]? arguments, string postfix)
    {
        try
        {
            var target = arguments == null ? AccessTools.Method(type, method) : AccessTools.Method(type, method, arguments);
            var patch = AccessTools.Method(typeof(ConflictHost), postfix);
            if (target == null || patch == null || harmony.Patch(target, postfix: new HarmonyMethod(patch)) == null)
                Plugin.Logger.LogWarning($"大厅挂点 {type.Name}.{method} 不可用，相关功能降级。");
        }
        catch (Exception e)
        {
            Plugin.Logger.LogWarning($"大厅挂点 {type.Name}.{method} 失败：{e.Message}");
        }
    }

    // 与原工程一致：保留输入归属可选，游戏版本没有该方法时面板按压无法拦截，仍可用键盘。
    private static bool PatchLobbyPress(Harmony harmony)
    {
        try
        {
            var target = AccessTools.Method(typeof(CM_PageBase), "UpdateButtonPress", Type.EmptyTypes);
            if (target == null)
            {
                Plugin.Logger.LogWarning("大厅没有 CM_PageBase.UpdateButtonPress：面板按压无法拦截，仍可使用键盘。");
                return false;
            }
            var prefix = AccessTools.Method(typeof(ConflictHost), nameof(LobbyPressPrefix));
            return prefix != null && harmony.Patch(target, prefix: new HarmonyMethod(prefix)) != null;
        }
        catch (Exception e)
        {
            Plugin.Logger.LogWarning($"挂大厅按压前缀失败：面板按压无法拦截，仍可使用键盘：{e.Message}");
            return false;
        }
    }

    private static void AfterSetPageActive(CM_PageLoadout __instance, bool __0) => Plugin.Driver?.SetPage(__instance, __0);

    private static void AfterSetPopupVisible(CM_PageLoadout __instance, bool __0) => Plugin.Driver?.SetPopupVisible(__instance, __0);

    // 只在对照面板开启且拥有面板按压时拦截；关面板后直接放行大厅输入。
    private static bool LobbyPressPrefix(CM_PageBase __instance)
    {
        try { return !(Plugin.Driver?.SuppressLobbyPress(__instance) ?? false); }
        catch (Exception e) { Plugin.Logger?.LogDebug(e.Message); return true; }
    }

    public override bool Unload()
    {
        try { module.EnabledChanged -= OnEnabledChanged; }
        catch (Exception e) { Log.LogDebug(e.Message); }
        try { patches?.UnpatchSelf(); }
        catch (Exception e) { Log.LogDebug(e.Message); }
        patches = null;

        var current = driver;
        driver = null;
        Plugin.Driver = null;
        try { current?.Shutdown(); }
        catch (Exception e) { Log.LogDebug(e.Message); }
        if (current != null)
        {
            try { UnityEngine.Object.Destroy(current); }
            catch (Exception e) { Log.LogDebug(e.Message); }
        }
        return true;
    }
}
