using System;
using BepInEx.Logging;
using HarmonyLib;
using HawCore;

namespace GlowStickOnBodyRestored;

// 补丁隔离锚点：HawPatches.PatchNamespace 只安装 GlowStickOnBodyRestored 命名空间下的
// [HarmonyPatch] 类（即链接的 Patches.cs），不会触碰其他模块的命名空间。
internal static class GlowStickPatchAnchor
{
}

internal static class GlowStickModuleInfo
{
    internal const string Id = "GlowStickOnBodyRestored";
    internal const string Name = "荧光棒随身挂载";
    internal const string Category = "视觉";
    internal const string Description = "把荧光棒挂在身上并保留彩虹变色、自定义色组与永久发光设置。";
    internal const bool DefaultEnabled = true;
    internal const string HarmonyId = "HawCore.Visual.GlowStick";
}

internal sealed class GlowStickModule : HawModuleBase
{
    private Harmony? _harmony;

    internal GlowStickModule(HawModule module)
        : base(module)
    {
    }

    public override void Load()
    {
        EntryPoint.Logger = Log;
        _harmony = new Harmony(GlowStickModuleInfo.HarmonyId);
        HawPatches.PatchNamespace(_harmony, typeof(GlowStickPatchAnchor));

        Log.LogInfo("[GSOB-Restored] 加载成功，荧光棒随身挂载已就绪");
        Log.LogInfo("[GSOB-Rainbow] 彩虹变色默认开启（config 可关）："
            + $"启用={ModConfig.Enabled.Value} 风格={ModConfig.Style.Value}"
            + $" 周期={ModConfig.PeriodSeconds.Value}s 间隔={ModConfig.RandomIntervalSeconds.Value}s"
            + $" 材质同步={ModConfig.SyncBodyMaterial.Value} 仅挂身={ModConfig.OnlyMounted.Value}");
        Log.LogInfo("[GSOB-Life] 寿命策略：永久发光=" + ModConfig.Permanent.Value
            + $" 倍率={ModConfig.LifeMultiplier.Value} 仅挂身={ModConfig.PermanentMountedOnly.Value}");
        Log.LogInfo("[GSOB-Palette] 自定义色组：生效=" + ModConfig.UseCustomPalette
            + $" 颜色=\"{ModConfig.PaletteColors.Value}\" 随机顺序={ModConfig.PaletteRandomOrder.Value}"
            + $" 随机间隔={ModConfig.PaletteRandomInterval.Value}"
            + $" 固定间隔={ModConfig.PaletteFixedSeconds.Value}s"
            + $" 随机间隔范围={ModConfig.PaletteMinSeconds.Value}-{ModConfig.PaletteMaxSeconds.Value}s"
            + " 解析=" + (ModConfig.GetPalette() is { Length: > 0 } pal ? $"{pal.Length} 色 OK" : "失败（已回落默认红绿蓝）"));
    }

    public override bool Unload()
    {
        try
        {
            _harmony?.UnpatchSelf();
        }
        catch (Exception ex)
        {
            Log.LogWarning($"[GSOB-Restored] 卸载补丁失败: {ex.GetType().Name}: {ex.Message}");
        }

        _harmony = null;
        StickManager.IsLocalStick.Clear();
        StickManager.IsValidStick.Clear();
        RainbowRegistry.Clear();
        GlowLifeRegistry.Clear();
        StickTint.Clear();
        EntryPoint.Logger = null;
        Log.LogInfo("[GSOB-Restored] 已卸载，补丁与运行时缓存已清理");
        return true;
    }
}

// 自动发现的模块注册器（非抽象、公共无参构造，按完整类型名排序注册）。
public sealed class GlowStickModuleRegistrar : IHawModule
{
    public void Register()
    {
        HawModule module = HawSettings.Register(
            GlowStickModuleInfo.Id,
            GlowStickModuleInfo.Name,
            GlowStickModuleInfo.Category,
            GlowStickModuleInfo.Description,
            GlowStickModuleInfo.DefaultEnabled, restartRequired: false);

        // 配置先绑定：即使模块禁用，子设置也保留在 <id>.cfg 中可配置。
        ModConfig.Init(module.Config);

        var instance = new GlowStickModule(module);
        module.BindRuntime(instance.Load, () => instance.Unload());
    }
}
