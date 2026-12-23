using System;
using HarmonyLib;

namespace HawCore.SettingsUI;

/// <summary>
/// HawCore 模块注册器（非抽象、公共无参构造，由核心按完整类型名排序后调用一次）。
/// 「模组设置」是设置页常驻基础设施，不注册成可禁用的 HawModule：不出现在模组开关列表里，
/// 也不读取任何孤立旧开关文件；入口与模态面板始终随核心加载并在卸载时清理。
/// </summary>
public sealed class SettingsUiModule : IHawModule
{
    public void Register()
    {
        var host = new SettingsUiHost();
        HawSettings.OnUnload(() => host.Unload());
        host.Load();
    }
}

internal sealed class SettingsUiHost
{
    private Harmony? harmony;
    private SettingsUiBehaviour? behaviour;

    public void Load()
    {
        Install();
    }

    private void Install()
    {
        if (behaviour != null || harmony != null) return;
        try
        {
            var createdHarmony = new Harmony("HawCore.SettingsUI");
            harmony = createdHarmony;
            // 只补丁 HawCore.SettingsUI 命名空间内的设置页挂点，避免全程序集 PatchAll。
            HawPatches.PatchNamespace(createdHarmony, typeof(HawSettingsUiPatchAnchor));
            var plugin = HawCorePlugin.Current;
            if (plugin == null) throw new InvalidOperationException("HawCore plugin is not loaded");
            var created = plugin.AddComponent<SettingsUiBehaviour>();
            behaviour = created;
            created.Initialize();
        }
        catch (Exception)
        {
            Teardown();
        }
    }

    private void Teardown()
    {
        var current = behaviour;
        behaviour = null;
        if (current != null)
        {
            try { current.Shutdown(); } catch (Exception) { }
            try { UnityEngine.Object.Destroy(current); } catch (Exception) { }
        }
        else
        {
            try { SettingsUiEntry.Shutdown(); } catch (Exception) { }
        }

        var patches = harmony;
        harmony = null;
        if (patches != null)
        {
            try { patches.UnpatchSelf(); } catch (Exception) { }
        }
    }

    public bool Unload()
    {
        Teardown();
        return true;
    }
}
