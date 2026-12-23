using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using CyberpunkScoutTendrils.Config;
using CyberpunkScoutTendrils.Runtime;
using HarmonyLib;

namespace HawCore.Visual.CyberScouts;

internal static class CyberScoutsModuleInfo
{
    internal const string Id = "CyberScouts";
    internal const string Name = "赛博侦察兵触须";
    internal const string Category = "视觉";
    internal const string Description = "为侦察兵触须提供霓虹配色、渐变呼吸与发光。多名侦察者可错峰刷新；光粒与曳光特效均可选且默认关闭，可同时开启。";
    internal const bool DefaultEnabled = false;
    internal const string HarmonyId = "HawCore.Visual.CyberScouts";
}

// 适配自 CyberpunkScoutTendrils/src/CyberpunkScoutTendrils/Plugin.cs（源码 0.1.10）。
// 生命周期改为 HawModuleBase：配置在注册时绑定，模块禁用时不创建实例、不装补丁；
// 光粒（MoteDispatch / MoteVisuals）与曳光（FxDispatch）源码按 Visual.targets 链接，但两项特效默认关闭，
// 全关时 VfxOptions.Enabled=false 且 Mode=Off，不会创建粒子发射器，也不会占用游戏 FX 池。
internal sealed class CyberScoutsModule : HawModuleBase
{
    private static CyberScoutsModule? s_instance;

    private readonly CyberScoutsConfig _config;
    private readonly ScoutTendrilEffect _effect = new();
    private readonly ScoutBudgetPolicy _budget = new(ScoutBudgetSettings.Default);
    private ScoutBudgetSettings _budgetSettings = ScoutBudgetSettings.Default;
    private Harmony? _harmony;
    private FileSystemWatcher? _configWatcher;

    private CyberpunkSettings _settings = CyberpunkSettings.Defaults;
    private RuntimeOptions _options = RuntimeOptions.Default;

    private int _reloadRequested;
    private long _lastReloadSignal;
    private int _patchInstalled;
    private int _patchWarningLogged;
    private int _patchFailureLogged;
    private long _statsWindowStart;
    // 特效释放只能发生在 Unity 主线程：HawSettings.Initialize() 由 Plugin.Load() 在主线程调用，
    // 因此这里记下的就是主线程 ID，作为事件回调里的判据；_vfxWasOn 保证"由开转关"只写一次日志
    // （ReleaseAll 本身幂等，可重复调用）。
    private int _mainThreadId;
    private bool _vfxWasOn;

    internal CyberScoutsModule(HawModule module, CyberScoutsConfig config)
        : base(module)
    {
        _config = config;
    }

    public override void Load()
    {
        s_instance = this;
        _harmony = new Harmony(CyberScoutsModuleInfo.HarmonyId);

        _settings = _config.ReadSettings(message => Log.LogWarning(message));
        _options = _config.ReadOptions(message => Log.LogWarning(message));
        _budgetSettings = _config.ReadBudget(message => Log.LogWarning(message));
        _budget.Configure(_budgetSettings);
        _mainThreadId = Environment.CurrentManagedThreadId;
        _vfxWasOn = _options.Vfx.Enabled && _options.Vfx.Mode != VfxMode.Off;
        // 游戏内设置界面改开关是在主线程写 ConfigEntry，立即在此释放旧特效，
        // 不必等下一次 Scout update（场上没有侦察者时会推迟清理）。
        Config.SettingChanged += OnVfxSettingChanged;
        Config.ConfigReloaded += OnConfigReloaded;
        StartConfigWatcher();

        AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
        TryInstallScoutPatch();

        Log.LogInfo(BuildLoadLogLine());
    }

    public override bool Unload()
    {
        if (ReferenceEquals(s_instance, this))
        {
            s_instance = null;
        }

        AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoad;

        if (_configWatcher != null)
        {
            _configWatcher.Changed -= OnConfigFileChanged;
            _configWatcher.Created -= OnConfigFileChanged;
            _configWatcher.Renamed -= OnConfigFileRenamed;
            try
            {
                _configWatcher.Dispose();
            }
            catch
            {
                // 释放监视器失败不影响清理。
            }

            _configWatcher = null;
        }

        Config.SettingChanged -= OnVfxSettingChanged;
        Config.ConfigReloaded -= OnConfigReloaded;

        try
        {
            _harmony?.UnpatchSelf();
        }
        catch (Exception ex)
        {
            Log.LogWarning($"[CyberScouts] Harmony cleanup failed: {ex.Message}");
        }

        _budget.Reset();
        _effect.RestoreAll();
        _harmony = null;
        Interlocked.Exchange(ref _patchInstalled, 0);

        _effect.InvalidateCaches();
        ReflectionAccess.ClearCaches();
        RendererDiscovery.ClearCaches();
        EmissiveApplier.ClearCaches();

        Log.LogInfo("[CyberScouts] unloaded; tendril colours/glow restored and caches cleared.");
        return true;
    }

    private void StartConfigWatcher()
    {
        try
        {
            string full = Path.GetFullPath(Config.ConfigFilePath);
            string? directory = Path.GetDirectoryName(full);
            string? fileName = Path.GetFileName(full);
            if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(fileName))
            {
                return;
            }

            _configWatcher = new FileSystemWatcher(directory, fileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                IncludeSubdirectories = false,
                EnableRaisingEvents = false
            };

            _configWatcher.Changed += OnConfigFileChanged;
            _configWatcher.Created += OnConfigFileChanged;
            _configWatcher.Renamed += OnConfigFileRenamed;
            _configWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            Log.LogWarning($"[CyberScouts] Config file watcher unavailable; restart may be required after edits: {ex.Message}");
        }
    }

    private void OnConfigFileChanged(object? sender, FileSystemEventArgs args) => MarkConfigReload();

    private void OnConfigFileRenamed(object? sender, RenamedEventArgs args) => MarkConfigReload();

    private void MarkConfigReload()
    {
        Interlocked.Exchange(ref _lastReloadSignal, Stopwatch.GetTimestamp());
        Interlocked.Exchange(ref _reloadRequested, 1);
    }

    // 设置项变更（游戏内设置界面/其他模组在主线程写 ConfigEntry）：直接从已加载的条目刷新运行时
    // 选项并就地释放被关闭的一路特效；绝不在此重新读盘或排队置脏（避免与 ConfigReloaded 相互触发成环）。
    private void OnVfxSettingChanged(object? sender, EventArgs args)
    {
        ApplyRuntimeRefreshFromEntries("设置项变更");
    }

    // 配置文件重载完成（HawConfigPoller 在主线程 Config.Reload，或 BepInEx 配置管理器刷新）：
    // 条目已是磁盘新值，直接刷新；同样不排队、不递归。
    private void OnConfigReloaded(object? sender, EventArgs args)
    {
        ApplyRuntimeRefreshFromEntries("配置文件重载");
    }

    // 从已加载的 ConfigEntry 刷新 _settings/_options/_budget（纯托管读取，无文件 I/O），
    // 并在特效"由开转关"或"双开收窄为单路"时立即释放对应旧特效（仅主线程）。
    private void ApplyRuntimeRefreshFromEntries(string reason)
    {
        if (Environment.CurrentManagedThreadId != _mainThreadId)
        {
            // 非主线程：不触碰任何 Unity 对象，只置延迟标记，交给下一次 Scout update 处理。
            MarkConfigReload();
            return;
        }

        try
        {
            VfxMode oldMode = _options.Vfx.Mode;
            bool oldEnabled = _options.Vfx.Enabled;
            _settings = _config.ReadSettings(message => Log.LogWarning(message));
            _options = _config.ReadOptions(message => Log.LogWarning(message));
            _budgetSettings = _config.ReadBudget(message => Log.LogWarning(message));
            _budget.Configure(_budgetSettings);

            bool nowEnabled = _options.Vfx.Enabled;
            VfxMode nowMode = _options.Vfx.Mode;
            if (oldEnabled && !nowEnabled)
            {
                // 总关闭：立即释放全部在飞曳光与光粒发射器（FxDispatch 内部同时归还 FX 池与销毁发射器），
                // _options 已同步为 Off，下一次 Apply 也不会再创建。
                _effect.Fx.ReleaseAll();
                if (_vfxWasOn)
                {
                    _vfxWasOn = false;
                    Log.LogInfo("[CyberScouts] 特效已全部关闭（" + reason + "），立即释放场上的光粒发射器与在飞曳光。");
                }
            }
            else if (nowEnabled && oldMode == VfxMode.Both && nowMode != VfxMode.Both)
            {
                // 双开收窄为单路：立即释放不再需要的那一路，避免下一帧旧选项残效。
                if (nowMode == VfxMode.Tracer)
                {
                    _effect.Fx.Motes.ReleaseAll();
                    Log.LogInfo("[CyberScouts] 已切换为仅曳光（" + reason + "），立即释放光粒发射器。");
                }
                else if (nowMode == VfxMode.Motes)
                {
                    // 仅光粒：没有只释放曳光的独立入口，ReleaseAll 会把在飞曳光交回 FX 池、
                    // 光粒发射器则在下一帧按同一模式重建（配额与上限均为已知干净状态）。
                    _effect.Fx.ReleaseAll();
                    Log.LogInfo("[CyberScouts] 已切换为仅光粒（" + reason + "），立即释放在飞曳光与旧发射器。");
                }
            }

            _vfxWasOn = nowEnabled;
            // 参数级热改（数量/间隔等）仍由 FxDispatch 的值签名比较兜底：下一帧先释放旧特效再按新参数继续。
            Log.LogInfo(BuildReloadLogLine());
        }
        catch (Exception ex)
        {
            Log.LogWarning("[CyberScouts] 运行时选项刷新失败; 保留上一次设置: " + ex.Message);
        }
    }

    private void ProcessPendingConfigReload()
    {
        if (Interlocked.Exchange(ref _reloadRequested, 0) == 0)
        {
            return;
        }

        long signal = Interlocked.Read(ref _lastReloadSignal);
        if (Stopwatch.GetTimestamp() - signal < Stopwatch.Frequency / 3)
        {
            // Debounce: editors write several times in a row.
            Interlocked.Exchange(ref _reloadRequested, 1);
            return;
        }

        // 只有 watcher/后台线程会置脏走到这里。磁盘新值由 HawConfigPoller 在主线程 Config.Reload
        // 载入条目（并经 OnConfigReloaded 即时刷新）；这里只按当前条目值刷新一次，绝不再调
        // Config.Reload，否则 ConfigReloaded -> MarkConfigReload 会形成每 1/3 秒的重读循环。
        ApplyRuntimeRefreshFromEntries("配置监视器触发");
    }

    private void OnAssemblyLoad(object? sender, AssemblyLoadEventArgs args)
    {
        ReflectionAccess.InvalidateTypeCache();

        // A newly loaded assembly may provide types (e.g. the game types) that were missing
        // before, so the cached reflection handles and any "unavailable" verdict are dropped.
        _effect.InvalidateCaches();

        TryInstallScoutPatch();
    }

    private void TryInstallScoutPatch()
    {
        if (_harmony == null
            || Interlocked.CompareExchange(ref _patchInstalled, 1, 0) != 0)
        {
            return;
        }

        try
        {
            Type? target = ReflectionAccess.FindLoadedType("Enemies.ScoutAntennaDetection");
            MethodInfo? update = target == null
                ? null
                : ReflectionAccess.FindInstanceMethod(target, "UpdateTendrilState");

            MethodInfo? postfix = typeof(CyberScoutsModule).GetMethod(
                nameof(ScoutUpdatePostfix),
                BindingFlags.Static | BindingFlags.NonPublic);

            if (update == null || postfix == null)
            {
                Interlocked.Exchange(ref _patchInstalled, 0);
                if (target != null
                    && Interlocked.Exchange(ref _patchWarningLogged, 1) == 0)
                {
                    Log.LogWarning("[CyberScouts] ScoutAntennaDetection.UpdateTendrilState was not found; waiting for game assembly load.");
                }

                return;
            }

            _harmony.Patch(update, postfix: new HarmonyMethod(postfix));
            Log.LogInfo("[CyberScouts] Installed Scout-only UpdateTendrilState postfix.");
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _patchInstalled, 0);
            if (Interlocked.Exchange(ref _patchFailureLogged, 1) == 0)
            {
                Log.LogWarning($"[CyberScouts] Scout hook installation failed; module remains inactive: {ex.Message}");
            }
        }
    }

    private static void ScoutUpdatePostfix(object __instance)
    {
        s_instance?.OnScoutUpdated(__instance);
    }

    private void OnScoutUpdated(object scout)
    {
        ProcessPendingConfigReload();

        double now = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
        _effect.Perf.Enabled = _options.LogStatsEnabled;
        if (!_settings.Enabled)
        {
            // 配置里关闭触须配色时立即恢复原色，不受刷新预算影响。
            _budget.Reset();
            _effect.Apply(scout, _settings, now, LogMessage, _options);
        }
        else
        {
            // 多侦察者自适应预算：只在纯视觉 Apply 前决定是否跳过本次刷新；
            // 游戏 UpdateTendrilState 已正常执行完毕，逻辑与碰撞完全不受影响。
            long scoutKey = scout == null ? 0L : ReflectionAccess.Identity(scout);
            if (!_budget.ShouldRun(scoutKey, now, _options.UpdateHz))
            {
                _effect.Perf.CountThrottled();
                if (_options.LogStatsEnabled)
                {
                    LogStatsIfDue();
                }

                return;
            }

            _effect.Apply(scout, _settings, now, LogMessage, _options);
        }

        if (_options.LogStatsEnabled)
        {
            LogStatsIfDue();
        }
    }

    private void LogMessage(string message)
    {
        if (message.StartsWith("diag:", StringComparison.Ordinal))
        {
            Log.LogInfo(message);
        }
        else
        {
            Log.LogWarning(message);
        }
    }

    // 加载期日志：反映本次生效的特效模式与两项独立开关。
    private string BuildLoadLogLine() =>
        "[CyberScouts] loaded; only Scout active tendrils are targeted; vfx mode=" + _options.Vfx.Mode
        + " (tracer=" + (_vfxTracerOnForLog() ? "on" : "off")
        + ", motes=" + (_vfxMotesOnForLog() ? "on" : "off") + ").";

    private string BuildReloadLogLine() =>
        "[CyberScouts] config reloaded; vfx mode=" + _options.Vfx.Mode
        + " (tracer=" + (_vfxTracerOnForLog() ? "on" : "off")
        + ", motes=" + (_vfxMotesOnForLog() ? "on" : "off")
        + "); previous effects released before new settings apply.";

    // 日志用：模式已隐含两项开关，这里只做可读性还原，不引入额外配置读取顺序。
    private bool _vfxTracerOnForLog() =>
        _options.Vfx.Enabled && (_options.Vfx.Mode == VfxMode.Tracer || _options.Vfx.Mode == VfxMode.Both);

    private bool _vfxMotesOnForLog() =>
        _options.Vfx.Enabled && (_options.Vfx.Mode == VfxMode.Motes || _options.Vfx.Mode == VfxMode.Both);

    private void LogStatsIfDue()
    {
        long start = Interlocked.Read(ref _statsWindowStart);
        long nowTicks = Stopwatch.GetTimestamp();
        if (start == 0)
        {
            Interlocked.Exchange(ref _statsWindowStart, nowTicks);
            return;
        }

        double elapsed = (double)(nowTicks - start) / Stopwatch.Frequency;
        if (elapsed < _options.LogStatsIntervalSeconds)
        {
            return;
        }

        Interlocked.Exchange(ref _statsWindowStart, nowTicks);
        PerfSnapshot snapshot = _effect.Perf.TakeSnapshotAndReset();
        Log.LogInfo(snapshot.ToLogLine(
            string.Format(CultureInfo.InvariantCulture, "Scout tendril perf over {0:F1}s", elapsed),
            Stopwatch.Frequency));
        Log.LogInfo(string.Format(
            CultureInfo.InvariantCulture,
            "CyberpunkScoutTendrils glow: swaps={0} activeTendrils={1} activeRenderers={2}",
            _effect.MaterialSwapCount,
            _effect.ActiveTendrilStates,
            _effect.ActiveRendererStates));
    }
}

// 自动发现的模块注册器（非抽象、公共无参构造，按完整类型名排序注册）。
public sealed class CyberScoutsModuleRegistrar : IHawModule
{
    public void Register()
    {
        HawModule module = HawSettings.Register(
            CyberScoutsModuleInfo.Id,
            CyberScoutsModuleInfo.Name,
            CyberScoutsModuleInfo.Category,
            CyberScoutsModuleInfo.Description,
            CyberScoutsModuleInfo.DefaultEnabled, restartRequired: false);

        // 配置先绑定：即使模块默认禁用，配色/动画/发光/性能/诊断设置仍在 <id>.cfg 中可配置。
        CyberScoutsConfig config = CyberScoutsConfig.Bind(module.Config);

        var instance = new CyberScoutsModule(module, config);
        module.BindRuntime(instance.Load, () => instance.Unload());
    }
}
