using System;
using System.IO;
using BepInEx;
using HarmonyLib;
using HawChow.GTFOCombatPanel;
using SharedPlugin = HawChow.GTFOCombatPanel.Plugin;

namespace HawCore;

// 注册器：HawSettings.Initialize() 自动发现。注册与旧面板相同的 HawModule id/名称/分类/描述/配置路径，
// 使旧版 HawCore 全局配置（CombatPanel.cfg）与旧发现偏好原样沿用；共享采集的启停由 HawCore 生命周期决定，
// 面板 UI 的开关只控制 UI 自身，不停止共享/清账。
public sealed class CombatSharingRegistrar : IHawModule
{
    public void Register()
    {
        try { MigrateLegacyPanelConfig(); }
        catch (Exception ex) { HawSettings.ReportError("[HawCore] CombatPanel legacy config migration skipped: " + ex.Message); }
        HawModule module = HawSettings.Register(
            "CombatPanel",
            "战斗面板",
            "辅助",
            "远征期间的战斗统计 HUD 与结算影响力看板：伤害、命中率、弱点率、弹丸、补给与工具效率等数据。",
            true,
            restartRequired: false);
        CombatSharingRuntime.BindModule(module);
    }

    // 旧版独立面板只装在 BepInEx 配置档时，首次引入 HawCore 也把其旧设置复制到全局 CombatPanel.cfg。
    private static void MigrateLegacyPanelConfig()
    {
        string globalPath = Path.Combine(HawSettings.Root, "CombatPanel.cfg");
        if (File.Exists(globalPath)) return;
        string legacy = null;
        try { legacy = Path.Combine(Paths.ConfigPath, "HawChow.GTFOCombatPanel.cfg"); } catch { }
        if (!string.IsNullOrEmpty(legacy) && File.Exists(legacy))
        {
            Directory.CreateDirectory(HawSettings.Root);
            File.Copy(legacy, globalPath, false);
        }
    }
}

internal static class CombatSharingRuntime
{
    internal static bool Active { get; private set; }
    internal static HawModule Module { get; private set; }
    private static bool patchesInstalled;

    internal static void BindModule(HawModule module)
    {
        Module = module;
        try { SharedPlugin.BindSharedConfig(module != null ? module.Config : null); }
        catch (Exception ex) { HawSettings.ReportError("[HawCore] CombatSharing config bind failed: " + ex.Message); }
    }

    // 由 HawCorePlugin.Load 在唯一 Harmony owner 上调用：显式安装共享命名空间里的既有生产补丁与 SquadNet 接收前缀。
    internal static bool Install(Harmony harmony)
    {
        if (patchesInstalled) return Active;
        if (harmony == null) return false;
        try
        {
            HawPatches.PatchNamespace(harmony, typeof(CombatSharingAnchor));
            // 1.19.41/1.19.73 的两组显式安装（医疗包应用括号与跨机充能观察）同样归核心统计模块所有。
            try { PackApplicationPatches.Install(harmony); } catch (Exception ex) { HawSettings.ReportError("[HawCore] PackApplicationPatches install failed: " + ex.Message); }
            try { PackChargePatches.Install(harmony); } catch (Exception ex) { HawSettings.ReportError("[HawCore] PackChargePatches install failed: " + ex.Message); }
            patchesInstalled = true;
        }
        catch (Exception ex)
        {
            HawSettings.ReportError("[HawCore] CombatSharing patch install failed: " + ex.GetType().Name + ": " + ex.Message);
            return false;
        }
        Active = true;
        try { CombatSync.Register(); }
        catch (Exception ex) { SharedPlugin.Logger?.LogWarning("[HawCore] CombatSharing sync register failed: " + ex.Message); }
        SharedPlugin.Logger?.LogInfo("[HawCore] CombatSharing active: core-owned collection, roster, supply/medical settle and Squad v8 exchange (panel UI is optional).");
        return true;
    }

    // 核心主线程帧驱动：与旧面板 Update 相同的顺序，采集/观察/结算/收发都在核心完成。
    internal static void Tick(float now)
    {
        // 核心主线程每帧一次连击窗口采样；Active 早退之前，异常隔离，不影响网络与面板。
        try { CombatComboTiming.Tick(now); } catch { }
        if (!Active) return;
        try
        {
            eGameStateName state = GameStateManager.CurrentStateName;
            try { SupplyTracker.SettleRemotePacks(); } catch (Exception ex) { SharedPlugin.Logger?.LogWarning("supply settle failed once: " + ex.Message); }
            try { SupplyTracker.RefreshMedicalCoverage(); } catch (Exception ex) { SharedPlugin.Logger?.LogWarning("medical coverage refresh failed once: " + ex.Message); }
            CombatTracker.ObserveState(state);
            if (state == eGameStateName.InLevel) CombatTracker.RefreshRoster();
        }
        catch (Exception ex)
        {
            SharedPlugin.Logger?.LogWarning("combat sharing tick failed once: " + ex.Message);
        }
    }

    internal static void Shutdown()
    {
        Active = false;
        patchesInstalled = false;
        try { HawCore.CombatComboTiming.Reset(); } catch { }
        try { EwcDamageBridge.Reset(); } catch { }
        try { EwcProjectileBridge.ResetExpedition(); } catch { }
        try { SharedPlugin.ResetSharedConfig(); } catch { }
        Module = null;
    }

    // 测试隔离接缝：无 BepInEx 启动时设置活跃状态并重置共享静态账本。
    internal static void SetActiveForTests(bool active) => Active = active;
    internal static bool PatchesInstalled => patchesInstalled;
}

