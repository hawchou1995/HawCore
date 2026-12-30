using System;
using BepInEx.Configuration;
using BepInEx.Logging;

namespace HawCore.HUDFix;

public sealed class HudFixRegistrar : IHawModule
{
    public void Register()
    {
        var module = HawSettings.Register("HUDFix", "HUDFix · HUD 状态修复", "修复",
            "修复原版第一人称生命百分比与血条显示异常 及 Tab 地图弹药百分比不同步。只校正本地显示，不改变真实血量、弹药、网络状态或其他玩家；检测到原地图弹药修复时自动避让。",
            defaultEnabled: true, restartRequired: false);
        var log = Logger.CreateLogSource("HawCore.HUDFix");
        var health = module.Config.Bind("HUD 状态修复", "满血显示修复", true,
            "本地角色真实生命比例稳定且原版第一人称 HUD 百分比或血条持续明显不一致时，刷新原生生命显示；保留已正确的文字，不修改真实血量。");
        var ammo = module.Config.Bind("HUD 状态修复", "Tab 地图弹药显示修复", true,
            "仅在弹药存储和第一人称 HUD 一致时校正本地 Tab 地图百分比；保留特殊弹药规则。");

        void Apply()
        {
            try
            {
                if (module.Active && health.Value) HealthDisplayRuntime.Install(message => log.LogInfo(message));
                else HealthDisplayRuntime.Uninstall();
            }
            catch (Exception error) { HawSettings.ReportError($"[HUDFix] health toggle failed: {error.GetType().Name}"); }
            try
            {
                if (module.Active && ammo.Value) MapAmmoRepair.Install(log);
                else MapAmmoRepair.Uninstall();
            }
            catch (Exception error) { HawSettings.ReportError($"[HUDFix] map ammo toggle failed: {error.GetType().Name}"); }
        }
        void EnabledChanged(bool _) => Apply();
        void SettingChanged(object? sender, EventArgs args) => Apply();
        module.EnabledChanged += EnabledChanged;
        health.SettingChanged += SettingChanged;
        ammo.SettingChanged += SettingChanged;
        HawSettings.OnUnload(() =>
        {
            module.EnabledChanged -= EnabledChanged;
            health.SettingChanged -= SettingChanged;
            ammo.SettingChanged -= SettingChanged;
            try { HealthDisplayRuntime.Uninstall(); }
            finally { MapAmmoRepair.Uninstall(); }
        });
        Apply();
    }
}


