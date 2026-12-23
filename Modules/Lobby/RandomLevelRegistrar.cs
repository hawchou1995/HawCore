using HawChow.RandomLevel;

namespace HawCore.Modules.Lobby;

// Task 18 · RandomLevel (default disabled). Registration binds every Chinese sub-option first,
// then starts the runtime only when the global module switch is active. The switch is live:
// EnabledChanged installs or removes the patches/runtime immediately.
public sealed class RandomLevelRegistrar : IHawModule
{
    public void Register()
    {
        var module = HawSettings.Register(
            "RandomLevel",
            "随机关卡",
            "便捷功能",
            "在行动页与大厅页提供原生“随机关卡”按钮，从当前地图的可用关卡中抽取并切换；关闭时不安装补丁、不创建按钮。",
            false,
            false);

        if (!Plugin.BindConfig(module)) return;

        if (module.Active) Plugin.Start();
        module.EnabledChanged += enabled =>
        {
            if (enabled) Plugin.Start();
            else Plugin.Stop();
        };
        HawSettings.OnUnload(Plugin.Shutdown);
    }
}
