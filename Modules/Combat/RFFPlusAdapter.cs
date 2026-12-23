using System;
using BepInEx.Logging;
using HawCore;

namespace RFFPlus
{
    /// <summary>
    /// 任务 14 注册器：发现时按完整类型名排序调用 Register 一次。模块默认开、可实时切换（无需重启）：
    /// 注册阶段先绑定子配置，再按当前 Enabled 决定是否安装补丁；之后跟随 EnabledChanged 装载/卸载。
    /// </summary>
    public sealed class RFFPlusRegistrar : IHawModule
    {
        public void Register()
        {
            var module = HawSettings.Register(
                "RFFPlus",
                "RFFPlus 友伤控制",
                "辅助",
                "玩家子弹友伤免疫（枪械/炮台独立开关与受击反馈），以及可选的主机反伤（默认关闭）。",
                defaultEnabled: true,
                restartRequired: false);

            var runtime = new RFFPlusRuntime(module);
            runtime.Initialize();
            HawSettings.OnUnload(runtime.Dispose);
        }
    }

    internal sealed class RFFPlusRuntime
    {
        private readonly HawModule _module;
        private readonly ManualLogSource _log;
        private bool _subscribed;

        internal RFFPlusRuntime(HawModule module)
        {
            _module = module ?? throw new ArgumentNullException(nameof(module));
            _log = Logger.CreateLogSource("HawCore." + module.Id);
        }

        internal void Initialize()
        {
            // 配置先绑定（禁用时也绑定并保持可配置），再按当前开关安装补丁或保持不装。
            Plugin.BindConfig(_module.Config);
            _module.EnabledChanged += Apply;
            _subscribed = true;
            Apply(_module.Enabled);
        }

        private void Apply(bool enabled)
        {
            if (enabled)
            {
                Plugin.Install(_module.Config, _log);
            }
            else
            {
                Plugin.Uninstall();
            }
        }

        internal void Dispose()
        {
            if (_subscribed)
            {
                _module.EnabledChanged -= Apply;
                _subscribed = false;
            }

            Plugin.Uninstall();
        }
    }
}
