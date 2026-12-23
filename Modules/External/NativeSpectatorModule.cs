using System;
using BepInEx;
using UnityEngine;

namespace HawCore.External;

internal static class NativeSpectatorModuleInfo
{
    internal const string Id = "NativeSpectator";
    internal const string Name = "NativeSpectator 观战设置同步";
    internal const string Category = "辅助";
    internal const string Description =
        "观战设置同步开关（不是 NativeSpectator 模组本身的总开关）：仅在已安装并加载 NativeSpectator（HawChow.NativeSpectator.Core）时出现，" +
        "把该模组已绑定的英文配置映射到本页中文项并双向同步；关闭后立即停止同步，原模组设置与按键文件保持原样。";
    internal const bool DefaultEnabled = true;
    internal const bool RestartRequired = false;
    internal const string HarmonyId = "HawCore.External.NativeSpectator";
}

/// <summary>
/// NativeSpectator 外部模组设置桥接的运行时。只在 NativeSpectator 核心实际已加载时由注册器创建；
/// 连接其唯一已绑定的 ConfigFile（BepInEx/config/HawChow.NativeSpectator.Core.cfg），
/// 使用中文镜像配置（&lt;Root&gt;/NativeSpectator.cfg）进行双向同步。
/// </summary>
internal sealed class NativeSpectatorModule
{
    private readonly HawModule module;
    private readonly NativeSpectatorSync sync;
    private IDisposable? finishedHook;
    private IDisposable? pollerLease;
    private bool loaded;
    private bool pollerAttached;
    private bool unloaded;

    // 测试钩子：离线测试替代 Unity AddComponent/Destroy，验证轮询组件的幂等与清理。
    internal static Func<IDisposable?>? PollerAttachProbe;

    internal NativeSpectatorModule(HawModule module)
    {
        this.module = module ?? throw new ArgumentNullException(nameof(module));
        sync = new NativeSpectatorSync(module);
    }

    internal NativeSpectatorSync Sync => sync;

    internal void Load()
    {
        if (loaded || unloaded)
        {
            return;
        }

        loaded = true;

        // 插件加载结束事件可用时立刻再连一次（NativeSpectator 可能晚于 HawCore 加载）。
        try
        {
            finishedHook = NativeSpectatorDiscovery.HookFinished(OnChainloaderFinished);
        }
        catch
        {
            finishedHook = null;
        }

        if (module.Active)
        {
            TryConnect();
        }
    }

    private void OnChainloaderFinished()
    {
        if (unloaded || !module.Active)
        {
            return;
        }

        var bound = NativeSpectatorDiscovery.FindBoundConfig();
        if (bound != null)
        {
            sync.Connect(bound);
            sync.SetActive(true);
        }
    }

    internal bool TryConnect()
    {
        if (unloaded || !module.Active)
        {
            return false;
        }

        if (sync.Foreign != null && sync.Active)
        {
            return true;
        }

        var bound = NativeSpectatorDiscovery.FindBoundConfig();
        if (bound == null)
        {
            return false;
        }

        sync.Connect(bound);
        sync.SetActive(true);
        return true;
    }

    internal void Tick()
    {
        if (unloaded || !module.Active)
        {
            return; // 禁用时轮询不得连接或恢复同步。
        }

        Load();
        if (sync.Foreign == null)
        {
            if (!TryConnect())
            {
                return;
            }
        }

        sync.Tick();
    }

    internal void SetEnabled(bool value)
    {
        if (unloaded)
        {
            return;
        }

        if (value)
        {
            if (!module.Active)
            {
                return;
            }

            Load();
            EnsurePoller();
            TryConnect();
            sync.SetActive(true);
        }
        else
        {
            sync.SetActive(false);
        }
    }

    /// <summary>幂等：只在需要时添加一次轮询组件；离线测试可用探针替代。</summary>
    internal void EnsurePoller()
    {
        if (unloaded || pollerAttached)
        {
            return;
        }

        var probe = PollerAttachProbe;
        if (probe != null)
        {
            var lease = probe();
            if (lease != null)
            {
                pollerLease = lease;
                pollerAttached = true;
            }

            return;
        }

        var plugin = HawCorePlugin.Current;
        if (plugin == null)
        {
            return; // 离线测试或未进入 Unity 主循环：由 Finished 事件与直接 Tick 驱动。
        }

        try
        {
            var component = plugin.AddComponent<NativeSpectatorPoller>();
            if (component == null)
            {
                return;
            }

            pollerLease = new PollerComponentLease(component);
            pollerAttached = true;
        }
        catch (Exception ex)
        {
            HawSettings.ReportError($"[External] 同步轮询组件添加失败: {ex.GetType().Name}: {ex.Message}");
        }
    }

    internal void Unload()
    {
        unloaded = true;
        try
        {
            finishedHook?.Dispose();
        }
        catch
        {
            // 清理失败不能影响其他模块。
        }

        finishedHook = null;

        try
        {
            pollerLease?.Dispose();
        }
        catch
        {
            // 清理失败不能影响其他模块。
        }

        pollerLease = null;
        pollerAttached = false;
        sync.Dispose();
    }

    private sealed class PollerComponentLease : IDisposable
    {
        private NativeSpectatorPoller? component;

        internal PollerComponentLease(NativeSpectatorPoller component)
        {
            this.component = component;
        }

        public void Dispose()
        {
            var current = component;
            component = null;
            if (current == null)
            {
                return;
            }

            try
            {
                UnityEngine.Object.Destroy(current);
            }
            catch
            {
                // 卸载时销毁组件失败不影响其他清理。
            }
        }
    }
}

/// <summary>低频轮询：NativeSpectator 延迟绑定的配置项（如 Hud.PointerScale、Wheel.*）稍后出现时补齐连接。</summary>
internal sealed class NativeSpectatorPoller : MonoBehaviour
{
    private const float PollIntervalSeconds = 1f;
    private float nextPollAt;

    public NativeSpectatorPoller(IntPtr pointer) : base(pointer)
    {
    }

    private void Update()
    {
        float now = Time.unscaledTime;
        if (now < nextPollAt)
        {
            return;
        }

        nextPollAt = now + PollIntervalSeconds;
        try
        {
            NativeSpectatorModuleRegistrar.Current?.Tick();
        }
        catch (Exception ex)
        {
            HawSettings.ReportError($"[External] 同步轮询失败: {ex.GetType().Name}: {ex.Message}");
        }
    }
}

// 自动发现的模块注册器（非抽象、公共无参构造）。NativeSpectator 未安装/未加载时不注册模块，不出现空页。
public sealed class NativeSpectatorModuleRegistrar : IHawModule
{
    internal static NativeSpectatorModule? Current { get; private set; }

    public void Register()
    {
        if (!NativeSpectatorDiscovery.IsPluginPresent())
        {
            // 未安装或未被 BepInEx 发现：保持静默，不注册任何占位模块或空页。
            return;
        }

        HawModule module = HawSettings.Register(
            NativeSpectatorModuleInfo.Id,
            NativeSpectatorModuleInfo.Name,
            NativeSpectatorModuleInfo.Category,
            NativeSpectatorModuleInfo.Description,
            NativeSpectatorModuleInfo.DefaultEnabled,
            NativeSpectatorModuleInfo.RestartRequired);

        var instance = new NativeSpectatorModule(module);
        Current = instance;
        module.EnabledChanged += instance.SetEnabled;

        // 清理注册必须在初始禁用早退之前完成：禁用启动时也要能在退出时退订并销毁运行时。
        HawSettings.OnUnload(() =>
        {
            try
            {
                module.EnabledChanged -= instance.SetEnabled;
            }
            catch
            {
                // 忽略退订异常。
            }

            if (ReferenceEquals(Current, instance))
            {
                Current = null;
            }

            instance.Unload();
        });

        if (!module.Active)
        {
            // 初始关闭：不连接、不同步、不添加组件；首次启用时 SetEnabled(true) 补做加载与轮询。
            return;
        }

        try
        {
            instance.Load();
        }
        catch (Exception ex)
        {
            HawSettings.ReportError($"[External] NativeSpectator 同步加载失败: {ex.GetType().Name}: {ex.Message}");
        }

        instance.EnsurePoller();
    }
}
