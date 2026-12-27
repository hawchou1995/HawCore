using System;
using System.IO;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using HawChow.EquipmentTimers.Audio;
using HawChow.EquipmentTimers.Patches;
using HawChow.EquipmentTimers.Timers;
using HawChow.EquipmentTimers.Ui;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace HawChow.EquipmentTimers;

/// <summary>
/// 日志宿主：替代原 BasePlugin.Instance 的 Log 访问面（链接源码只使用 Plugin.Instance?.Log）。
/// </summary>
public sealed class PluginHost
{
    internal PluginHost(ManualLogSource log)
    {
        Log = log;
    }

    public ManualLogSource Log { get; }
}

/// <summary>
/// 整合适配入口（替代原独立 BepInPlugin 入口 EquipmentTimers/Plugin.cs；原工程只读不改）。
/// 保留原入口的全部静态访问面（配置、策略/样式快照、提示音、门禁呼叫、补丁与叠加层生命周期），
/// 但改为 HawCore 模块契约：
///   * 配置绑定到 HawModule.Config（全局 GTFO_HawCore/EquipmentTimers.cfg），章节/键名/说明为简体中文；
///   * 不再自带 BepInPlugin / AssemblyInfo / ClassInjector 注入以外的独立插件身份；
///   * 绝不 PatchAll：定时器补丁只经 HawPatches.PatchNamespace 安装到 EquipmTimerPatches 所在命名空间，
///     门禁呼叫与补给站回溯钩子各自显式附加，单个失败只损失该子功能；
///   * 禁用或卸载时撤掉自己独立的 Harmony 实例并销毁叠加层，不影响其他模块。
/// </summary>
internal static class Plugin
{
    internal const string HarmonyId = "HawCore.EquipmentTimers";
    internal const string Version = PluginInfo.Version;

    internal static PluginHost? Instance;
    internal static bool Ready;

    internal static ConfigEntry<bool> Enabled = null!;
    internal static ConfigEntry<bool> ShowMeleeCharge = null!;
    internal static ConfigEntry<bool> ShowReload = null!;
    internal static ConfigEntry<bool> ShowScanner = null!;
    internal static ConfigEntry<bool> ShowResourceStations = null!;
    internal static ConfigEntry<bool> PlayReadySound = null!;
    internal static ConfigEntry<string> ReadyCueAudienceSetting = null!;
    internal static ConfigEntry<bool> AlarmDoorCall = null!;
    internal static ConfigEntry<string> AlarmDoorCallAudienceSetting = null!;
    internal static ConfigEntry<bool> ShowGlueGun = null!;
    internal static ConfigEntry<bool> CustomReadySounds = null!;
    internal static ConfigEntry<string> ReadySoundEvent = null!;
    internal static ConfigEntry<float> ReadyHoldSeconds = null!;
    internal static ConfigEntry<float> OverrunGraceSeconds = null!;
    internal static ConfigEntry<float> GapRatio = null!;
    internal static ConfigEntry<float> MinGap = null!;
    internal static ConfigEntry<float> MaxGap = null!;
    internal static ConfigEntry<float> LabelWidthRatio = null!;
    internal static ConfigEntry<float> MinLabelWidth = null!;
    internal static ConfigEntry<string> ReadyColor = null!;
    internal static ConfigEntry<float> NeutralAlpha = null!;
    internal static ConfigEntry<bool> VerboseLog = null!;
    internal static ConfigEntry<bool> PerformanceTiming = null!;

    private static TimerPolicy _policy = TimerPolicy.Default();
    // 布局快照以纯数值缓存；UnityEngine.Color 只在 HUD 真正取用时才构造（离线测试宿主不加载 IL2CPP）。
    private static float _gapRatio = TimerLayout.DefaultGapRatio;
    private static float _minGap = TimerLayout.DefaultMinGap;
    private static float _maxGap = TimerLayout.DefaultMaxGap;
    private static float _labelWidthRatio = TimerLayout.DefaultWidthRatio;
    private static float _minLabelWidth = TimerLayout.DefaultMinWidth;
    private static TimerColor _readyColor = TimerColor.DefaultReady;
    private static float _neutralAlpha = 0.92f;
    private static ReadySoundConfig _readySounds = ReadySoundConfig.Default();
    private static string? _pluginDirectory;

    internal static TimerPolicy Policy => _policy;
    internal static TimerStyle Style => new TimerStyle(
        _gapRatio, _minGap, _maxGap, _labelWidthRatio, _minLabelWidth,
        new Color(_readyColor.R, _readyColor.G, _readyColor.B, 1f), _neutralAlpha);
    internal static ReadySoundConfig ReadySounds => _readySounds;
    internal static string? PluginDirectory => _pluginDirectory;
    internal static string? ReadySoundConfigPath => ReadySoundPaths.ConfigPath(_pluginDirectory!);

    internal static int LogLineBudget => VerboseLog != null && VerboseLog.Value ? 400 : 40;

    internal static uint ReadySoundId => ResolveEvent(ReadySoundEvent == null ? "IMPLANTREADY" : ReadySoundEvent.Value);

    internal static ReadyCueAudience Audience => ResolveAudience(ReadyCueAudienceSetting, ReadyCueAudiencePolicy.ConfigKey);
    internal static ReadyCueAudience AlarmDoorAudience => ResolveAudience(AlarmDoorCallAudienceSetting, AlarmDoorCallPolicy.ConfigKey);

    internal static bool AlarmDoorCallEnabled
    {
        get
        {
            try
            {
                string? path = Instance == null ? null : ConfigPath;
                if (!string.IsNullOrEmpty(path) && File.Exists(path)
                    && AlarmDoorCallPolicy.TryReadFlagFromIni(File.ReadAllText(path!), AlarmDoorCallPolicy.FlagKey, out bool fromFile))
                    return fromFile;
            }
            catch
            {
                // 配置文件不可读时回退到已绑定的配置项。
            }
            return AlarmDoorCall == null || AlarmDoorCall.Value;
        }
    }

    internal static uint AlarmDoorCallEventId => AK.EVENTS.PLAY_CL_ONME;

    private static string? ConfigPath => _configFile?.ConfigFilePath;

    private static ConfigFile? _configFile;

    private static ReadyCueAudience ResolveAudience(ConfigEntry<string> entry, string key)
    {
        try
        {
            string? path = ConfigPath;
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                if (ReadyCueAudiencePolicy.TryReadFromIni(File.ReadAllText(path!), key, out ReadyCueAudience fromFile))
                    return fromFile;
            }
        }
        catch
        {
        }
        if (entry != null && ReadyCueAudiencePolicy.TryParse(entry.Value, out ReadyCueAudience parsed))
            return parsed;
        return ReadyCueAudience.LocalOnly;
    }

    internal static void ReloadReadySounds()
    {
        string? path = ReadySoundConfigPath;
        if (string.IsNullOrEmpty(_pluginDirectory) || string.IsNullOrEmpty(path))
        {
            _readySounds = ReadySoundConfig.Default();
            Instance?.Log.LogWarning("[sound] 无法定位插件目录；本次会话禁用自定义提示音与 WAV 文件。");
            return;
        }

        try
        {
            if (!File.Exists(path))
            {
                _readySounds = ReadySoundConfig.Default();
                return;
            }

            string json = File.ReadAllText(path!);
            if (!ReadySoundConfig.TryParse(json, out ReadySoundConfig parsed, out string error))
            {
                Instance?.Log.LogWarning("[sound] " + path + " 不可用（" + error + "），沿用上一份提示音映射。");
                return;
            }
            _readySounds = parsed;
        }
        catch (Exception error)
        {
            Instance?.Log.LogWarning("[sound] 无法读取 " + path + ": " + error.GetType().Name + ": " + error.Message);
        }
    }

    /// <summary>
    /// 先绑定配置（章节、键名、说明全部中文），禁用时也调用，保证设置始终可编辑。
    /// 不创建 Harmony、不注入叠加层、不安装任何补丁。
    /// </summary>
    internal static void Bind(ConfigFile config, ManualLogSource log)
    {
        if (config == null) throw new ArgumentNullException(nameof(config));
        _configFile = config;

        const string General = "通用";
        const string Layout = "布局";
        const string Debug = "调试";

        Enabled = config.Bind(General, "显示计时器", true,
            "在右上角原生装备列表左侧绘制装备计时器。关闭后立即隐藏全部标签，其他设置不变；总开关见「模组管理 / 启用模组」。");
        ShowMeleeCharge = config.Bind(General, "显示近战蓄力", true,
            "显示近战武器蓄力到满伤害的剩余时间。");
        ShowReload = config.Bind(General, "显示换弹计时", true,
            "显示主武器与副武器的剩余换弹时间。");
        ShowScanner = config.Bind(General, "显示扫描仪充能", true,
            "显示生物扫描仪的充能倒计时。");
        ShowResourceStations = config.Bind(General, "显示补给站状态", true,
            "准星对准同维度的 LEGACY（生存）或 TOA 补给站时，在站体上方显示一行状态（类型、余次与状态、补给上限）。");
        ShowGlueGun = config.Bind(General, "显示胶枪蓄力", true,
            "蓄力时在装备行显示胶枪状态：原生连发颗数与已蓄力时间，例如「3x 1.2s」。");
        CustomReadySounds = config.Bind(General, "使用自定义提示音映射", true,
            "使用 Assets/Audio/ready-sounds.json 为每种计时选择完成提示音（原生 Wwise 事件、角色语音或本地 WAV）。关闭则忽略映射表，统一使用「就绪提示音事件」。");
        PlayReadySound = config.Bind(General, "播放就绪提示音", true,
            "计时真正完成时播放一次原生提示音。取消、首次观测与切换武器不会播放。");
        ReadyCueAudienceSetting = config.Bind(General, "就绪提示音收听范围", ReadyCueAudiencePolicy.LocalOnlyText,
            new ConfigDescription("谁听得到就绪提示音。「仅本地」(LocalOnly) 默认只在本机播放，大厅不会听到你的扫描就绪语音；「所有人」(Everyone) 交给游戏语音系统同步给所有玩家。下次完成即生效，无需重启。",
                new AcceptableValueList<string>(ReadyCueAudiencePolicy.LocalOnlyText, ReadyCueAudiencePolicy.EveryoneText)));

        AlarmDoorCall = config.Bind(General, "警报门呼叫", true,
            "任何人（包括自己）打开警报门时，本地角色喊出原生「On me!」语音（PLAY_CL_ONME）。关闭只静音此功能，计时器照常工作。");
        AlarmDoorCallAudienceSetting = config.Bind(General, "警报门呼叫收听范围", ReadyCueAudiencePolicy.EveryoneText,
            new ConfigDescription("谁听得到警报门呼叫。「所有人」(Everyone) 默认交给游戏语音系统让全队听见；「仅本地」(LocalOnly) 只在本机播放。下次呼叫即生效，无需重启。",
                new AcceptableValueList<string>(ReadyCueAudiencePolicy.LocalOnlyText, ReadyCueAudiencePolicy.EveryoneText)));
        ReadySoundEvent = config.Bind(General, "就绪提示音事件", "IMPLANTREADY",
            new ConfigDescription("未使用自定义映射时的一次性就绪提示音所用原生 Wwise 事件。「None」关闭声音但不影响绿色就绪标签。",
                new AcceptableValueList<string>("IMPLANTREADY", "IMPLANTREADYSMALL", "HUD_SCAN_COMPLETE_INDICATION", "BUTTONGENERICBLIPACTIVATED", "BUTTONGENERICBLIPONE", "None")));
        ReadyHoldSeconds = config.Bind(General, "就绪显示停留秒数", TimerPolicy.DefaultReadyHoldSeconds,
            new ConfigDescription("真正完成后绿色就绪标签停留的秒数，范围 0.2 到 3 秒。", new AcceptableValueRange<float>(0.2f, 3f)));
        OverrunGraceSeconds = config.Bind(General, "超时宽限秒数", TimerPolicy.DefaultOverrunGraceSeconds,
            new ConfigDescription("倒计时归零后原生动作仍持续超过该秒数则静默隐藏标签，不虚报完成；范围 0.5 到 10 秒。", new AcceptableValueRange<float>(0.5f, 10f)));

        GapRatio = config.Bind(Layout, "间距比例", TimerLayout.DefaultGapRatio,
            new ConfigDescription("计时器与原生装备名之间的间距，按原生字号比例计算；范围 0.02 到 1.5。", new AcceptableValueRange<float>(0.02f, 1.5f)));
        MinGap = config.Bind(Layout, "最小间距", TimerLayout.DefaultMinGap,
            new ConfigDescription("间距的下限，单位为画布单位。", new AcceptableValueRange<float>(0f, 40f)));
        MaxGap = config.Bind(Layout, "最大间距", TimerLayout.DefaultMaxGap,
            new ConfigDescription("间距的上限，单位为画布单位。", new AcceptableValueRange<float>(2f, 200f)));
        LabelWidthRatio = config.Bind(Layout, "标签宽度比例", TimerLayout.DefaultWidthRatio,
            new ConfigDescription("计时器文本框宽度，按原生字号的倍数计算；文本在共用左列左对齐，整列始终位于原生名称左侧。范围 1.5 到 12。", new AcceptableValueRange<float>(1.5f, 12f)));
        MinLabelWidth = config.Bind(Layout, "最小标签宽度", TimerLayout.DefaultMinWidth,
            new ConfigDescription("标签宽度的下限，单位为画布单位。", new AcceptableValueRange<float>(8f, 200f)));
        ReadyColor = config.Bind(Layout, "就绪文字颜色", "#6BF25A",
            "就绪标签的颜色。支持 #RRGGBB 或 “r,g,b”（0-1 或 0-255）。");
        NeutralAlpha = config.Bind(Layout, "倒计时不透明度", 0.92f,
            new ConfigDescription("中性倒计时的不透明度；颜色始终继承原生名称颜色。", new AcceptableValueRange<float>(0.2f, 1f)));

        VerboseLog = config.Bind(Debug, "详细日志", false,
            "把有界日志预算从 40 行提高到 400 行；仍不会逐帧记录。");
        PerformanceTiming = config.Bind(Debug, "计时器分阶段耗时", false,
            "默认关闭；只记录≥10ms 的计时器 Update，每次模块启用最多31条，仅用于分析耗时。");


        config.SettingChanged += (_, __) =>
        {
            Refresh();
            ReloadReadySounds();
        };
        Refresh();
    }

    internal static void Refresh()
    {
        _policy = TimerPolicy.Sanitized(
            ReadyHoldSeconds == null ? TimerPolicy.DefaultReadyHoldSeconds : ReadyHoldSeconds.Value,
            OverrunGraceSeconds == null ? TimerPolicy.DefaultOverrunGraceSeconds : OverrunGraceSeconds.Value,
            true,
            "READY",
            1);

        TimerColor color;
        if (ReadyColor == null || !TimerColor.TryParse(ReadyColor.Value, out color))
            color = TimerColor.DefaultReady;

        _gapRatio = GapRatio == null ? TimerLayout.DefaultGapRatio : GapRatio.Value;
        _minGap = MinGap == null ? TimerLayout.DefaultMinGap : MinGap.Value;
        _maxGap = MaxGap == null ? TimerLayout.DefaultMaxGap : MaxGap.Value;
        _labelWidthRatio = LabelWidthRatio == null ? TimerLayout.DefaultWidthRatio : LabelWidthRatio.Value;
        _minLabelWidth = MinLabelWidth == null ? TimerLayout.DefaultMinWidth : MinLabelWidth.Value;
        _readyColor = color;
        _neutralAlpha = NeutralAlpha == null ? 0.92f : NeutralAlpha.Value;
    }

    internal static bool KindEnabled(TimerKind kind)
    {
        switch (kind)
        {
            case TimerKind.MeleeCharge:
                return ShowMeleeCharge == null || ShowMeleeCharge.Value;
            case TimerKind.Reload:
                return ShowReload == null || ShowReload.Value;
            case TimerKind.ScannerRecharge:
                return ShowScanner == null || ShowScanner.Value;
            case TimerKind.GlueGunCharge:
                return ShowGlueGun == null || ShowGlueGun.Value;
            default:
                return false;
        }
    }

    internal static uint ResolveEvent(string name)
    {
        switch (name)
        {
            case "IMPLANTREADYSMALL":
                return AK.EVENTS.IMPLANTREADYSMALL;
            case "HUD_SCAN_COMPLETE_INDICATION":
                return AK.EVENTS.HUD_SCAN_COMPLETE_INDICATION;
            case "BUTTONGENERICBLIPACTIVATED":
                return AK.EVENTS.BUTTONGENERICBLIPACTIVATED;
            case "BUTTONGENERICBLIPONE":
                return AK.EVENTS.BUTTONGENERICBLIPONE;
            case "None":
                return 0u;
            default:
                return AK.EVENTS.IMPLANTREADY;
        }
    }

    internal static uint ResolveNamedEvent(string name)
    {
        if (!ReadySoundSymbols.IsSafeSymbol(name))
            return 0u;
        switch (name.Trim().ToUpperInvariant())
        {
            case "PLAY_CL_SCAN":
                return AK.EVENTS.PLAY_CL_SCAN;
            default:
                return ResolveEvent(name.Trim().ToUpperInvariant());
        }
    }

    // ------------------------------------------------------------------ 测试接缝（生产值为真实实现）

    internal static Action<Harmony, Type> PatchInstaller = HawCore.HawPatches.PatchNamespace;
    internal static Func<Harmony, string?> AlarmDoorInstaller = AlarmDoorCallPatches.Apply;
    internal static Action<Harmony> StationInstaller = StationRecallPatches.Apply;
    internal static Func<bool, bool> OverlayMounter = MountOverlayProduction;
    internal static Action OverlayDestroyer = DestroyOverlayProduction;

    internal static bool Installed => _harmony != null;
    internal static bool OverlayMounted { get; private set; }

    private static Harmony? _harmony;
    private static EquipmentTimerOverlay? _overlay;

    /// <summary>启用本模块：绑定日志句柄、解析插件目录、注入并挂载叠加层、只安装本模块补丁。幂等。
    /// 叠加层挂载失败或打补丁失败时不进入就绪状态并回滚，返回 false，便于再次启用整体重试。</summary>
    internal static bool Install(ManualLogSource log)
    {
        if (_harmony != null) return true;
        if (log == null) throw new ArgumentNullException(nameof(log));

        Instance = new PluginHost(log);
        _pluginDirectory = ResolvePluginDirectory();
        try
        {
            ReadySoundPlayer.Initialize(_pluginDirectory!);
        }
        catch (Exception error)
        {
            log.LogWarning("[sound] 提示音初始化失败: " + error.GetType().Name);
        }
        ReloadReadySounds();
        Refresh();

        bool overlayMounted;
        try
        {
            overlayMounted = OverlayMounter(true);
        }
        catch (Exception error)
        {
            overlayMounted = false;
            log.LogWarning("[hud] 叠加层挂载失败: " + error.GetType().Name + ": " + error.Message);
        }
        if (!overlayMounted)
        {
            SafeError(log, "[EquipmentTimers] 叠加层未挂载；本次启用未完成，模块保持未就绪，关闭后再启用可重试。");
            ShutdownRuntime();
            return false;
        }

        Harmony harmony;
        try
        {
            harmony = new Harmony(HarmonyId);
        }
        catch (Exception error)
        {
            SafeError(log, "[EquipmentTimers] Harmony 实例创建失败: " + error.GetType().Name + ": " + error.Message);
            ShutdownRuntime();
            return false;
        }

        try
        {
            PatchInstaller(harmony, typeof(EquipmentTimersPatchAnchor));
        }
        catch (Exception error)
        {
            SafeError(log, "[EquipmentTimers] 计时器补丁安装失败: " + error.GetType().Name + ": " + error.Message);
            try { harmony.UnpatchSelf(); } catch { }
            ShutdownRuntime();
            return false;
        }

        // 警报门呼叫与补给站回溯钩子各自独立附加：任一失败只损失对应子功能。
        try
        {
            string? callError = AlarmDoorInstaller(harmony);
            if (callError != null)
                log.LogWarning("[call] 警报门钩子未能附加（" + callError + "）；其余功能照常工作。");
        }
        catch (Exception error)
        {
            log.LogWarning("[call] 警报门钩子未能附加: " + error.GetType().Name);
        }

        try { StationInstaller(harmony); }
        catch (Exception error) { log.LogWarning("[stations] 检查点观察不可用: " + error.GetType().Name); }

        _harmony = harmony;
        Ready = true;
        log.LogInfo("[EquipmentTimers] " + Version + " 已由 HawCore 加载：只读装备计时 HUD 与补给站状态；"
            + "enabled=" + Enabled.Value + "; melee=" + ShowMeleeCharge.Value + "; reload=" + ShowReload.Value
            + "; scanner=" + ShowScanner.Value + "; stations=" + ShowResourceStations.Value + ".");
        return true;
    }

    /// <summary>停用/卸载：撤销本模块独立 Harmony 实例、销毁叠加层与提示音资源；配置绑定保留。</summary>
    internal static void Uninstall()
    {
        var harmony = _harmony;
        _harmony = null;
        if (harmony != null)
        {
            try { harmony.UnpatchSelf(); } catch { }
        }
        ShutdownRuntime();
    }

    private static void ShutdownRuntime()
    {
        Ready = false;
        try { OverlayDestroyer(); } catch { }
        OverlayMounted = false;
        try { ReadySoundPlayer.Shutdown(); } catch { }
        Instance = null;
    }

    // IL2CPP 类型注入在整个进程内只能成功一次：Uninstall 不清除该标记，避免重新启用时重复注入。
    private static bool _overlayTypeInjected;

    private static bool MountOverlayProduction(bool mount)
    {
        if (!mount) return true;
        if (OverlayMounted) return true;
        if (!_overlayTypeInjected)
        {
            ClassInjector.RegisterTypeInIl2Cpp<EquipmentTimerOverlay>();
            _overlayTypeInjected = true;
        }
        var plugin = HawCore.HawCorePlugin.Current;
        if (plugin == null) throw new InvalidOperationException("HawCore 插件尚未加载，无法挂载叠加层。");
        _overlay = plugin.AddComponent<EquipmentTimerOverlay>();
        OverlayMounted = _overlay != null;
        return OverlayMounted;
    }

    private static void DestroyOverlayProduction()
    {
        EquipmentTimerOverlay? overlay = _overlay;
        _overlay = null;
        OverlayMounted = false;
        if (overlay == null) return;
        try
        {
            if (overlay != null) UnityEngine.Object.Destroy(overlay);
        }
        catch
        {
        }
    }

    private static string? ResolvePluginDirectory()
    {
        string? directory = null;
        try
        {
            string? location = typeof(Plugin).Assembly.Location;
            if (!string.IsNullOrEmpty(location))
                directory = Path.GetDirectoryName(location);
        }
        catch
        {
            directory = null;
        }
        if (!ReadySoundPaths.IsUsableRoot(directory!))
        {
            Instance?.Log.LogWarning("[sound] 插件目录未知或不是绝对路径；禁用自定义提示音。");
            return null;
        }
        return directory;
    }

    private static void SafeError(ManualLogSource? log, string line)
    {
        try { log?.LogError(line); } catch { }
    }
}

/// <summary>补丁隔离锚点：HawPatches.PatchNamespace 只安装本命名空间（含子命名空间）下的 [HarmonyPatch] 类，
/// 即链接的 Patches/EquipmentTimerPatches.cs；绝不 PatchAll，也不触碰其他模块命名空间。</summary>
internal static class EquipmentTimersPatchAnchor
{
}

/// <summary>
/// 模块注册器：非抽象、公共无参构造、实现 IHawModule，按完整类型名自动发现。
/// 默认开启，支持实时切换（无需重启）；先绑定中文配置，禁用时不安装补丁、不注入叠加层、不实例化运行时。
/// </summary>
public sealed class EquipmentTimersRegistrar : HawCore.IHawModule
{
    public void Register()
    {
        HawCore.HawModule module = HawCore.HawSettings.Register(
            "EquipmentTimers",
            "装备计时器",
            "辅助",
            "在右上角原生装备列表左侧显示装备状态与倒计时：近战蓄力、换弹、生物扫描仪充能、胶枪蓄力，"
            + "真正完成时绿色就绪标签与一次原生提示音；同时为 LEGACY（生存）与 TOA 补给站显示站体状态行。版本 1.1.25。",
            defaultEnabled: true,
            restartRequired: false);

        ManualLogSource log = BepInEx.Logging.Logger.CreateLogSource("HawCore.EquipmentTimers");
        Plugin.Bind(module.Config, log);

        // 模块主开关与插件内「显示计时器」共同决定运行状态：模块禁用时卸载补丁与叠加层。
        module.EnabledChanged += enabled =>
        {
            if (enabled)
            {
                if (Plugin.Installed) return;
                try
                {
                    if (!Plugin.Install(log))
                        log.LogWarning("[EquipmentTimers] 启用未完成，模块保持未就绪；关闭后再启用可重试。");
                }
                catch (Exception error) { log.LogError("[EquipmentTimers] 启用失败: " + error.GetType().Name + ": " + error.Message); }
            }
            else
            {
                Plugin.Uninstall();
            }
        };

        if (module.Enabled)
        {
            try
            {
                if (!Plugin.Install(log))
                    log.LogWarning("[EquipmentTimers] 启动加载未完成，模块保持未就绪；可在关闭后再启用重试。");
            }
            catch (Exception error)
            {
                log.LogError("[EquipmentTimers] 启动加载失败: " + error.GetType().Name + ": " + error.Message);
                try { Plugin.Uninstall(); } catch { }
            }
        }

        HawCore.HawSettings.OnUnload(() => Plugin.Uninstall());
    }
}
