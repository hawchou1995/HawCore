using System;
using BepInEx.Logging;

namespace HawCore.Modules.Inventory;

/// <summary>
/// Single registrar for the Inventory module. It registers both built-in features (DropItemEverywhere and
/// StackProMax, in that startup order), binds each to its own HawCore module config file, and installs
/// patches/runtime only for a feature that is enabled. Disabling one feature leaves the other working:
/// 1.3.10 / 1.0.14 have no cross-plugin dependency, so no patch or probe of a disabled feature is created.
/// </summary>
public sealed class InventoryModule : IHawModule
{
    private const string DropId = "DropItemEverywhere";
    private const string StackId = "StackProMax";
    private const string Category = "便捷功能";

    private static bool _registered;

    public void Register()
    {
        if (_registered) return;

        HawModule drop = HawSettings.Register(
            DropId,
            "丢弃与放置（DropItemEverywhere）",
            Category,
            "把手上的资源包、消耗品、钥匙卡或神器核心存进附近容器的空槽（按住容器键），"
            + "或放到准星所指的表面（按住放置键，表面放置默认关闭，可在设置中开启）。"
            + "保留 1.0.14 的跨局旧包清理、虚影与槽位修正。",
            defaultEnabled: true, restartRequired: false);
        HawModule stack = HawSettings.Register(
            StackId,
            "堆叠上限（StackProMax）",
            Category,
            "主机拾取时把同类资源包、消耗品并入已有的堆；资源包与消耗品可分别开关并设置上限。"
            + "超出原生上限的堆每次使用只消耗一次，不会一次掉回原生容量。",
            defaultEnabled: true, restartRequired: false);

        ManualLogSource dropLog = Logger.CreateLogSource("HawCore.Inventory.DropItemEverywhere");
        ManualLogSource stackLog = Logger.CreateLogSource("HawCore.Inventory.StackProMax");

        // Bind first: the settings stay editable (and the cfg file exists) even while a feature is disabled.
        HawChow.DropItemEverywhere.Plugin.BindConfig(drop.Config, dropLog);
        HawChow.StackProMax.Plugin.BindConfig(stack.Config, stackLog);

        drop.BindRuntime(HawChow.DropItemEverywhere.Plugin.Install, HawChow.DropItemEverywhere.Plugin.Uninstall);
        stack.BindRuntime(HawChow.StackProMax.Plugin.Install, HawChow.StackProMax.Plugin.Uninstall);
        _registered = true;
        HawSettings.OnUnload(() => _registered = false);
    }
}
