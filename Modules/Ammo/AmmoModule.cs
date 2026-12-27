using System;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace HawCore.Ammo;

/// <summary>
/// 任务 20 单模块注册器：ReceiveAmmoGiveFix（修复，默认开，可实时切换）。
///   * 主行为：仿照 Hikaria.Core 1.0.x 的 ReceiveAmmoGiveFix，在 ReceiveAmmoGive 接收端临时抬高
///     本机槽 1/2 的 AmmoMaxCap 并平衡两槽相对份额，Postfix/Finalizer 还原；
///   * 额外覆盖：Fusion 地图的资源站（AmmoStation.Replenish 先按地图上限预裁剪）通过可选反射补丁，
///     把被裁掉的补给量补到另一槽且不超过另一槽地图上限；
///   * 兼容：若同时存在 Hikaria.Core / 独立 ReceiveAmmoGiveFix 补丁，接收端不再重复应用，避免双补。
/// 禁用时不安装任何补丁；重新启用时再安装。卸载撤销本模块全部补丁并清空缓存。
/// </summary>
public sealed class ReceiveAmmoGiveFixRegistrar : IHawModule
{
    public void Register()
    {
        HawModule module = HawSettings.Register(
            "ReceiveAmmoGiveFix",
            "弹药补给修复（ReceiveAmmoGiveFix）",
            "修复",
            "修复本地收到的弹药补给溢出：将某一武器槽多出的补给份额转给另一槽。LEGACY/Fusion 地图弹药站的预裁剪修复仅限主机本人；客机不能恢复主机已裁掉的份额。"
            + "不修改远端玩家，不增加额外站配额；检测到 Hikaria.Core 同类接收修复时自动退让，避免重复补给。",
            defaultEnabled: true,
            restartRequired: false);

        AmmoRuntime runtime = new AmmoRuntime(module);
        runtime.Initialize();
        HawSettings.OnUnload(runtime.Dispose);
    }
}

internal sealed class AmmoRuntime
{
    private readonly HawModule module;
    private readonly ManualLogSource log;
    private bool subscribed;
    private AmmoStationPatchDriver? driver;

    internal AmmoRuntime(HawModule module)
    {
        this.module = module ?? throw new ArgumentNullException(nameof(module));
        log = BepInEx.Logging.Logger.CreateLogSource("HawCore." + module.Id);
    }

    internal void Initialize()
    {
        // 配置先绑定：禁用时仍可读写本模块子配置，保证设置页可配置。
        AmmoConfig.Bind(module.Config);
        module.EnabledChanged += Apply;
        subscribed = true;
        Apply(module.Enabled);
    }

    private void Apply(bool enabled)
    {
        if (enabled)
        {
            AmmoPatches.Install(module.Config, log);
            EnsureDriver();
        }
        else
        {
            RemoveDriver();
            AmmoPatches.Uninstall();
        }
    }

    private void EnsureDriver()
    {
        // 用 ReferenceEquals 而不是 != null：UnityEngine.Object 的重载比较会在启动早期触发 IL2CPP 初始化。
        if (!ReferenceEquals(driver, null))
        {
            return;
        }

        try
        {
            // 通过反射拿宿主插件，避免隔离编译测试工程直接依赖 Plugin.cs（核心宿主可能用不同类型名）。
            var pluginType = FindPluginType();
            var current = pluginType?.GetProperty("Current", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)?.GetValue(null);
            if (current == null)
            {
                return;
            }

            var add = current.GetType().GetMethod("AddComponent", Type.EmptyTypes);
            if (add == null)
            {
                return;
            }

            var generic = add.IsGenericMethodDefinition ? add.MakeGenericMethod(typeof(AmmoStationPatchDriver)) : null;
            if (generic == null)
            {
                return;
            }

            driver = generic.Invoke(current, null) as AmmoStationPatchDriver;
        }
        catch (Exception ex)
        {
            AmmoLog.WarnOnce("无法创建主线程重试组件，将只在补给调用时重试: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static Type? FindPluginType()
    {
        var assembly = typeof(AmmoRuntime).Assembly;
        return assembly.GetType("HawCore.HawCorePlugin", throwOnError: false, ignoreCase: false);
    }

    private void RemoveDriver()
    {
        var current = driver;
        driver = null;
        if (ReferenceEquals(current, null))
        {
            return;
        }

        try
        {
            UnityEngine.Object.Destroy(current);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    internal void Dispose()
    {
        if (subscribed)
        {
            module.EnabledChanged -= Apply;
            subscribed = false;
        }

        RemoveDriver();
        AmmoPatches.Uninstall();
    }
}
