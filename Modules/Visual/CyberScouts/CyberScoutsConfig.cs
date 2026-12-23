using System;
using BepInEx.Configuration;
using CyberpunkScoutTendrils.Config;
using CyberpunkScoutTendrils.Runtime;

namespace HawCore.Visual.CyberScouts;

// 适配自 CyberpunkScoutTendrils/src/CyberpunkScoutTendrils/Plugin.cs 的绑定与校验逻辑（源码 0.1.10）。
// 内置版所有设置章节、键名与说明均为简体中文；保留配色/动画/发光/性能/诊断的原默认值与语义，
// 枚举值沿用原版英文（Fixed/Random、Auto/PropertyBlock/ShaderSwap/Off）以保持兼容，同时接受中文写法。
// 光粒（Motes）与曳光（Tracer）是两项独立可选能力，均在 [特效] 章节暴露、默认关闭；两者都开时为 VfxMode.Both。
// 特效关闭时不会创建任何粒子或占用游戏 FX 池，光粒发射器由本插件自建自管。
internal sealed class CyberScoutsConfig
{
    public const string SectionGeneral = "常规";
    public const string SectionAnimation = "动画";
    public const string SectionGlow = "发光";
    public const string SectionColors = "配色";
    public const string SectionPerformance = "性能";
    public const string SectionDiagnostics = "诊断";
    public const string SectionVfx = "特效";
    private ConfigEntry<bool>? _enabled;
    private ConfigEntry<bool>? _gradientEnabled;
    private ConfigEntry<bool>? _breathEnabled;
    private ConfigEntry<bool>? _glowEnabled;
    private ConfigEntry<string>? _colors;
    private ConfigEntry<string>? _colorOrder;
    private ConfigEntry<string>? _intervalMode;
    private ConfigEntry<double>? _fixedInterval;
    private ConfigEntry<double>? _randomMin;
    private ConfigEntry<double>? _randomMax;
    private ConfigEntry<double>? _gradientDuration;
    private ConfigEntry<double>? _breathPeriod;
    private ConfigEntry<double>? _breathMin;
    private ConfigEntry<double>? _breathMax;
    private ConfigEntry<double>? _glowIntensity;

    private ConfigEntry<double>? _updateHz;
    private ConfigEntry<double>? _rendererRefreshSeconds;
    private ConfigEntry<double>? _staleScoutSeconds;
    private ConfigEntry<double>? _writeEpsilon;
    private ConfigEntry<bool>? _logStats;
    private ConfigEntry<double>? _logStatsInterval;
    private ConfigEntry<string>? _emissivePath;
    private ConfigEntry<string>? _emissiveShader;
    private ConfigEntry<int>? _maxMaterialSwaps;
    private ConfigEntry<bool>? _dumpShaderInfo;
    private ConfigEntry<bool>? _logTendrilAnchors;
    private ConfigEntry<bool>? _vfxEnabled;
    private ConfigEntry<bool>? _vfxMotesEnabled;
    private ConfigEntry<int>? _vfxMotesPerTendril;
    private ConfigEntry<int>? _vfxMaxMotesPerScout;
    private ConfigEntry<int>? _vfxMaxMotesGlobal;
    private ConfigEntry<double>? _vfxMoteLifetime;
    private ConfigEntry<double>? _vfxMoteSparkLifetime;
    private ConfigEntry<double>? _vfxMoteSparkInterval;
    private ConfigEntry<double>? _vfxMoteSpawnInterval;
    private ConfigEntry<double>? _vfxMoteOrbitRadius;
    private ConfigEntry<double>? _vfxMoteOrbitSpeed;
    private ConfigEntry<double>? _vfxMoteSize;
    private ConfigEntry<bool>? _vfxMoteActiveStateOnly;
    private ConfigEntry<string>? _vfxPrefab;
    private ConfigEntry<int>? _vfxMaxEmitters;
    private ConfigEntry<double>? _vfxFireInterval;
    private ConfigEntry<int>? _vfxMaxLive;
    private ConfigEntry<double>? _vfxLifetime;
    private ConfigEntry<double>? _vfxSpeed;
    private ConfigEntry<bool>? _vfxRequireReachedEnd;
    private ConfigEntry<string>? _budgetMode;
    private ConfigEntry<double>? _budgetMinHz;
    private ConfigEntry<double>? _budgetWindow;
    private ConfigEntry<bool>? _budgetStagger;

    internal static CyberScoutsConfig Bind(ConfigFile cfg)
    {
        var c = new CyberScoutsConfig();

        // --- 原 0.1.0 设置的默认值保持不变，章节/键/说明中文化。
        c._enabled = cfg.Bind(SectionGeneral, "启用触须配色", true, "触须配色与发光开关（不是模组总开关）；关闭后恢复游戏原色并清除状态。");
        c._gradientEnabled = cfg.Bind(SectionAnimation, "渐变过渡", true, "在调色板颜色之间平滑过渡。");
        c._breathEnabled = cfg.Bind(SectionAnimation, "呼吸亮度", true, "让颜色亮度随时间脉动。");
        c._glowEnabled = cfg.Bind(SectionGlow, "渲染发光", true, "通过渲染器属性块写入自发光颜色。");
        c._colors = cfg.Bind(
            SectionColors,
            "调色板",
            "#00F5FF,#FF2BD6,#B8FF00,#8A5CFF",
            "用逗号或换行分隔的 #RRGGBB 或 #RRGGBBAA 颜色列表；可自由增删改。");
        c._colorOrder = cfg.Bind(SectionColors, "颜色顺序", "固定", "调色板顺序：固定=按列表顺序循环；随机=随机选择（旧版英文 Fixed/Random 仍兼容）。");
        c._intervalMode = cfg.Bind(SectionAnimation, "换色间隔模式", "固定", "换色间隔模式：固定=固定间隔；随机=随机间隔（旧版英文 Fixed/Random 仍兼容）。");
        c._fixedInterval = cfg.Bind(
            SectionAnimation,
            "固定间隔（秒）",
            2.5,
            "换色间隔模式为 固定 时两次换色的秒数（0.05 到 3600）。");
        c._randomMin = cfg.Bind(
            SectionAnimation,
            "随机最小间隔（秒）",
            1.0,
            "随机换色间隔的最小秒数（0.05 到 3600）。");
        c._randomMax = cfg.Bind(
            SectionAnimation,
            "随机最大间隔（秒）",
            4.0,
            "随机换色间隔的最大秒数（0.05 到 3600）；小于最小值时自动交换。");
        c._gradientDuration = cfg.Bind(
            SectionAnimation,
            "渐变时长（秒）",
            1.25,
            "颜色渐变持续时间秒数（0 到 3600）；不超过所选换色间隔。");
        c._breathPeriod = cfg.Bind(
            SectionAnimation,
            "呼吸周期（秒）",
            2.4,
            "亮度呼吸一个周期的秒数（0.1 到 3600）。");
        c._breathMin = cfg.Bind(
            SectionAnimation,
            "呼吸最暗亮度",
            0.45,
            "呼吸周期最暗处的亮度倍率（0 到 16）。");
        c._breathMax = cfg.Bind(
            SectionAnimation,
            "呼吸最亮亮度",
            1.1,
            "呼吸周期最亮处的亮度倍率（0 到 16）；小于最暗值时自动交换。");
        c._glowIntensity = cfg.Bind(
            SectionGlow,
            "发光强度",
            3.0,
            "自发光 RGB 倍率（0 到 32）；需要支持发光的触须着色器与游戏泛光后处理。");

        // --- 原 0.1.1 新增设置，默认值保持不变。
        c._updateHz = cfg.Bind(
            SectionPerformance,
            "更新频率（Hz）",
            20.0,
            "触须更新限频（0 到 240；0 表示每次游戏调用都更新）。");
        c._rendererRefreshSeconds = cfg.Bind(
            SectionPerformance,
            "渲染器刷新间隔（秒）",
            1.0,
            "重复搜索触须渲染器的间隔秒数（0 到 60；0 表示每次更新都搜索）。");
        c._staleScoutSeconds = cfg.Bind(
            SectionPerformance,
            "侦察兵过期秒数",
            30.0,
            "超过多少秒未更新的侦察兵会被恢复颜色、发光与替换的着色器并清除状态（0.5 到 600）。");
        c._writeEpsilon = cfg.Bind(
            SectionPerformance,
            "写入阈值",
            0.002,
            "写入渲染器自发光前所需的最小颜色变化量（0 到 1）。");
        c._logStats = cfg.Bind(
            SectionPerformance,
            "统计日志",
            false,
            "记录有上限的触须更新耗时统计（调用次数、平均/最大毫秒、写入数、缓存命中）。");
        c._logStatsInterval = cfg.Bind(
            SectionPerformance,
            "统计日志间隔（秒）",
            60.0,
            "两次统计日志摘要之间的秒数（5 到 3600）。");
        c._emissivePath = cfg.Bind(
            SectionGlow,
            "发光方式",
            "自动",
            "发光路径：自动=材质有发光属性用属性块，否则替换着色器；属性块=仅属性块；替换着色器=替换着色器；"
            + "关闭=关闭（旧版英文 Auto/PropertyBlock/ShaderSwap/Off 仍兼容）。");
        c._emissiveShader = cfg.Bind(
            SectionGlow,
            "自发光着色器",
            string.Empty,
            "替换着色器路径使用的自发光着色器名；留空依次尝试 HDRP/Lit、HDRP/Unlit、Standard。");
        c._maxMaterialSwaps = cfg.Bind(
            SectionGlow,
            "最大着色器替换次数",
            64,
            "每局游戏中替换自发光着色器的硬上限（1 到 1024）。");
        c._dumpShaderInfo = cfg.Bind(
            SectionDiagnostics,
            "输出着色器信息",
            true,
            "发光无法应用时，记录一次触须材质的着色器名与属性列表。");
        c._logTendrilAnchors = cfg.Bind(
            SectionDiagnostics,
            "输出触须锚点日志",
            false,
            "每根触须最多记录一行有界日志：标识、状态、源/当前/目标位置、绑定渲染器、着色器、路径与跳过原因。");
        // --- 原 [VFX] 曳光选项保留为可选能力（默认关闭），并新增光粒开关与光粒可调参数（默认值与旧工程一致）。
        c._vfxEnabled = cfg.Bind(SectionVfx, "启用曳光特效", false,
            "默认关闭。开启后从伸展完成的侦察兵触须发射纯视觉曳光（使用游戏自身 FX 池）；与光粒特效互相独立，可同时开启。");
        c._vfxMotesEnabled = cfg.Bind(SectionVfx, "启用光粒特效", false,
            "默认关闭。开启后在正在伸展的触须周围生成环绕光粒（本插件自建的粒子发射器，不占用游戏 FX 池）；与曳光特效互相独立。");
        c._vfxPrefab = cfg.Bind(SectionVfx, "曳光预制体", "FXC_MovingTracer",
            "通过 Resources 在运行时加载的现有游戏预制体名，仅接受纯视觉的 FXC_ 名称；无效值回落默认。");
        c._vfxMaxEmitters = cfg.Bind(SectionVfx, "每个侦察兵最大发射触须数", 3,
            "每个侦察兵可发射曳光的触须上限（1 到 8）。");
        c._vfxFireInterval = cfg.Bind(SectionVfx, "曳光发射间隔（秒）", 0.8,
            "同一根触须再次发射曳光的等待秒数（0.25 到 10）。");
        c._vfxMaxLive = cfg.Bind(SectionVfx, "每个侦察兵最大存活曳光数", 6,
            "每个侦察兵同时在飞行中的曳光上限（1 到 16）。");
        c._vfxLifetime = cfg.Bind(SectionVfx, "曳光存活时间（秒）", 0.9,
            "单条曳光的记账存活秒数（0.35 到 0.95），保持低于预制体自身寿命。");
        c._vfxSpeed = cfg.Bind(SectionVfx, "曳光速度（米每秒）", 6.0,
            "估算的曳光飞行速度（0.5 到 40），仅用于近距离目标缩短存活时间。");
        c._vfxRequireReachedEnd = cfg.Bind(SectionVfx, "仅伸展完成后发射", true,
            "开启时=只有伸展完成的触须发射曳光；关闭时=仍在伸长的触须也按固定步距发射。");
        c._vfxMotesPerTendril = cfg.Bind(SectionVfx, "每根触须光粒数", 3,
            "每根正在伸展的触须携带的光粒数量（1 到 6），沿该触须自身轴向分布。");
        c._vfxMaxMotesPerScout = cfg.Bind(SectionVfx, "每个侦察兵最大光粒数", 6,
            "单个侦察兵同时存活的光粒硬上限（1 到 12）。");
        c._vfxMaxMotesGlobal = cfg.Bind(SectionVfx, "全局最大光粒数", 24,
            "整局游戏所有侦察兵合计的光粒硬上限（1 到 48）。");
        c._vfxMoteLifetime = cfg.Bind(SectionVfx, "光粒存活时间（秒）", 1.6,
            "单个光粒存在的秒数（0.3 到 4.0）；到期后停止产生新火花并释放配额，已绘制的火花按自身火花寿命消失，不做淡出。");
        c._vfxMoteSparkLifetime = cfg.Bind(SectionVfx, "光粒火花存活（秒）", 0.18,
            "单个绘制火花的存活秒数（0.05 到 1.0）；重叠的火花构成可见拖尾。");
        c._vfxMoteSparkInterval = cfg.Bind(SectionVfx, "光粒火花间隔（秒）", 0.06,
            "同一光粒两次绘制火花之间的秒数（0.02 到 0.5），即拖尾节奏。");
        c._vfxMoteSpawnInterval = cfg.Bind(SectionVfx, "光粒生成间隔（秒）", 0.15,
            "同一根触须两个新光粒之间的最小间隔秒数（0.05 到 2.0），即出生速率上限。");
        c._vfxMoteOrbitRadius = cfg.Bind(SectionVfx, "光粒环绕半径（米）", 0.08,
            "光粒绕触须轴线的环绕半径（0.01 到 0.5）；同时不超过触须长度的 25%，避免短触须把光粒放进头部。");
        c._vfxMoteOrbitSpeed = cfg.Bind(SectionVfx, "光粒环绕速度（度每秒）", 220.0,
            "光粒环绕角速度（0 到 1440）；0 表示所有光粒保持在出生角度。");
        c._vfxMoteSize = cfg.Bind(SectionVfx, "光粒大小（米）", 0.05,
            "单个光粒的世界尺寸（0.005 到 0.5）。");
        c._vfxMoteActiveStateOnly = cfg.Bind(SectionVfx, "仅伸展中的触须产生光粒", true,
            "开启时=只有正在伸展的触须携带光粒；关闭时=其他状态的触须也会生成光粒（仅供排查使用）。");

        // --- HawCore 内置新增：多侦察者刷新预算（中文配置，用户可选；默认自适应、单体不降频）。
        c._budgetMode = cfg.Bind(
            SectionPerformance,
            "多侦察者刷新预算",
            "自适应",
            "同场多个侦察者时的视觉刷新策略：自适应=按短期活跃侦察者数自动降低每人刷新上限并错峰；"
            + "关闭=保持原版每人独立按更新频率刷新。");
        c._budgetMinHz = cfg.Bind(
            SectionPerformance,
            "多侦察者保底频率（Hz）",
            4.0,
            "自适应模式下每个侦察者的最低刷新频率（0.5 到 20），防止人数多时某个侦察者完全停更；"
            + "基准更新频率为 0 或只有一个侦察者时不受影响。");
        c._budgetWindow = cfg.Bind(
            SectionPerformance,
            "活跃统计窗口（秒）",
            1.5,
            "超过多少秒未再被游戏更新的侦察者不再计入活跃数（0.25 到 30）；停用后剩余侦察者会在窗口过后恢复频率。");
        c._budgetStagger = cfg.Bind(
            SectionPerformance,
            "错峰刷新",
            true,
            "开启时=把多个侦察者的刷新分散到不同帧，避免同一帧集中处理；关闭时=只在频率上分摊。");

        return c;
    }

    internal CyberpunkSettings ReadSettings(Action<string> warning)
    {
        var input = new SettingsInput
        {
            Enabled = _enabled?.Value ?? true,
            GradientEnabled = _gradientEnabled?.Value ?? true,
            BreathEnabled = _breathEnabled?.Value ?? true,
            GlowEnabled = _glowEnabled?.Value ?? true,
            ColorList = _colors?.Value ?? "#00F5FF,#FF2BD6,#B8FF00,#8A5CFF",
            ColorOrder = AllowChineseOrder(_colorOrder?.Value ?? "固定") ?? "Fixed",
            IntervalMode = AllowChineseOrder(_intervalMode?.Value ?? "固定") ?? "Fixed",
            FixedIntervalSeconds = _fixedInterval?.Value ?? 2.5,
            RandomIntervalMinSeconds = _randomMin?.Value ?? 1.0,
            RandomIntervalMaxSeconds = _randomMax?.Value ?? 4.0,
            GradientDurationSeconds = _gradientDuration?.Value ?? 1.25,
            BreathPeriodSeconds = _breathPeriod?.Value ?? 2.4,
            BreathMinIntensity = _breathMin?.Value ?? 0.45,
            BreathMaxIntensity = _breathMax?.Value ?? 1.1,
            GlowIntensity = _glowIntensity?.Value ?? 3.0
        };

        return CyberpunkSettings.Normalize(input, warning);
    }

    internal RuntimeOptions ReadOptions(Action<string> warning)
    {
        var options = new RuntimeOptions
        {
            UpdateHz = Clamp(_updateHz?.Value ?? 20.0, 0.0, 240.0),
            RendererRefreshSeconds = Clamp(_rendererRefreshSeconds?.Value ?? 1.0, 0.0, 60.0),
            StaleScoutSeconds = Clamp(_staleScoutSeconds?.Value ?? 30.0, 0.5, 600.0),
            WriteEpsilon = (float)Clamp(_writeEpsilon?.Value ?? 0.002, 0.0, 1.0),
            LogStatsEnabled = _logStats?.Value ?? false,
            LogStatsIntervalSeconds = Clamp(_logStatsInterval?.Value ?? 60.0, 5.0, 3600.0),
            DumpShaderInfo = _dumpShaderInfo?.Value ?? true,
            LogTendrilAnchors = _logTendrilAnchors?.Value ?? false
        };

        string rawPath = AllowChineseEmissivePath(_emissivePath?.Value ?? "自动") ?? "Auto";
        if (Enum.TryParse(rawPath.Trim(), true, out EmissivePathMode mode)
            && Enum.IsDefined(typeof(EmissivePathMode), mode))
        {
            options.Emissive.Path = mode;
        }
        else
        {
            warning($"发光方式 '{_emissivePath?.Value}' 无效；改用 自动。");
            options.Emissive.Path = EmissivePathMode.Auto;
        }

        options.Emissive.ShaderName = (_emissiveShader?.Value ?? string.Empty).Trim();
        options.Emissive.MaxMaterialSwaps = (int)Clamp(_maxMaterialSwaps?.Value ?? 64, 1.0, 1024.0);
        options.Emissive.WriteEpsilon = options.WriteEpsilon;

        // 光粒与曳光是两项独立能力：任一开启即启用特效，两者都开为 Both，全关为 Off。
        bool tracerOn = _vfxEnabled?.Value ?? false;
        bool motesOn = _vfxMotesEnabled?.Value ?? false;
        options.Vfx.Enabled = tracerOn || motesOn;
        options.Vfx.Mode = motesOn
            ? (tracerOn ? VfxMode.Both : VfxMode.Motes)
            : (tracerOn ? VfxMode.Tracer : VfxMode.Off);
        options.Vfx.PrefabName = ClampPrefabName(_vfxPrefab?.Value);
        options.Vfx.MaxEmittersPerScout = (int)Clamp(_vfxMaxEmitters?.Value ?? 3, 1.0, VfxOptions.EmitterHardMax);
        options.Vfx.FireIntervalSeconds = Clamp(
            _vfxFireInterval?.Value ?? 0.8, VfxOptions.FireIntervalMin, VfxOptions.FireIntervalMax);
        options.Vfx.MaxLivePerScout = (int)Clamp(
            _vfxMaxLive?.Value ?? 6, 1.0, VfxOptions.LiveHardMax);
        options.Vfx.LifetimeSeconds = Clamp(
            _vfxLifetime?.Value ?? 0.9, VfxOptions.LifetimeMin, VfxOptions.LifetimeMax);
        options.Vfx.Speed = Clamp(_vfxSpeed?.Value ?? 6.0, VfxOptions.SpeedMin, VfxOptions.SpeedMax);
        options.Vfx.RequireReachedEnd = _vfxRequireReachedEnd?.Value ?? true;
        options.Vfx.MotesPerTendril = (int)Clamp(
            _vfxMotesPerTendril?.Value ?? 3, 1.0, VfxOptions.MotesPerTendrilHardMax);
        options.Vfx.MaxMotesPerScout = (int)Clamp(
            _vfxMaxMotesPerScout?.Value ?? 6, 1.0, VfxOptions.MotesPerScoutHardMax);
        options.Vfx.MaxMotesGlobal = (int)Clamp(
            _vfxMaxMotesGlobal?.Value ?? 24, 1.0, VfxOptions.MotesGlobalHardMax);
        options.Vfx.MoteLifetimeSeconds = Clamp(
            _vfxMoteLifetime?.Value ?? 1.6, VfxOptions.MoteLifetimeMin, VfxOptions.MoteLifetimeMax);
        options.Vfx.MoteSparkLifetimeSeconds = Clamp(
            _vfxMoteSparkLifetime?.Value ?? 0.18, VfxOptions.MoteSparkLifetimeMin, VfxOptions.MoteSparkLifetimeMax);
        options.Vfx.MoteSparkIntervalSeconds = Clamp(
            _vfxMoteSparkInterval?.Value ?? 0.06, VfxOptions.MoteSparkIntervalMin, VfxOptions.MoteSparkIntervalMax);
        options.Vfx.MoteSpawnIntervalSeconds = Clamp(
            _vfxMoteSpawnInterval?.Value ?? 0.15, VfxOptions.MoteSpawnIntervalMin, VfxOptions.MoteSpawnIntervalMax);
        options.Vfx.MoteOrbitRadius = Clamp(
            _vfxMoteOrbitRadius?.Value ?? 0.08, VfxOptions.MoteOrbitRadiusMin, VfxOptions.MoteOrbitRadiusMax);
        options.Vfx.MoteOrbitDegreesPerSecond = Clamp(
            _vfxMoteOrbitSpeed?.Value ?? 220.0, 0.0, VfxOptions.MoteOrbitSpeedMax);
        options.Vfx.MoteSize = Clamp(
            _vfxMoteSize?.Value ?? 0.05, VfxOptions.MoteSizeMin, VfxOptions.MoteSizeMax);
        options.Vfx.MoteActiveStateOnly = _vfxMoteActiveStateOnly?.Value ?? true;

        return options;
    }

    internal ScoutBudgetSettings ReadBudget(Action<string> warning)
    {
        ScoutBudgetMode mode = ParseBudgetMode(_budgetMode?.Value ?? "自适应");
        double minHz = Clamp(_budgetMinHz?.Value ?? 4.0, 0.5, 20.0);
        double window = Clamp(_budgetWindow?.Value ?? 1.5, 0.25, 30.0);
        bool stagger = _budgetStagger?.Value ?? true;
        return new ScoutBudgetSettings(mode, minHz, window, stagger);
    }

    // 兼容英文 Adaptive/Fixed 与中文 自适应/关闭；空值或非法值回落默认的自适应。
    internal static ScoutBudgetMode ParseBudgetMode(string? value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        if (trimmed == "关闭" || string.Equals(trimmed, "Fixed", StringComparison.OrdinalIgnoreCase))
        {
            return ScoutBudgetMode.Fixed;
        }

        return ScoutBudgetMode.Adaptive;
    }
    // 兼容原版英文值 Fixed/Random，同时接受中文 固定/随机。
    private static string? AllowChineseOrder(string? value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        if (trimmed == "固定") return "Fixed";
        if (trimmed == "随机") return "Random";
        return trimmed;
    }

    // 兼容原版英文值 Auto/PropertyBlock/ShaderSwap/Off，同时接受中文写法。
    private static string? AllowChineseEmissivePath(string? value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        switch (trimmed)
        {
            case "自动": return "Auto";
            case "属性块": return "PropertyBlock";
            case "替换着色器": return "ShaderSwap";
            case "关闭": return "Off";
            default: return trimmed;
        }
    }

    // 与 CyberpunkScoutTendrils 0.1.10 Plugin.ClampPrefabName 一致：只允许字母、数字、
    // 下划线、连字符和斜杠；留空、超过 128 字符或含其他字符时回落默认 FXC_MovingTracer。
    internal static string ClampPrefabName(string? value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0 || trimmed.Length > 128)
        {
            return VfxOptions.DefaultPrefabName;
        }

        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (!char.IsLetterOrDigit(c) && c != '_' && c != '-' && c != '/')
            {
                return VfxOptions.DefaultPrefabName;
            }
        }

        return trimmed;
    }

    private static double Clamp(double value, double min, double max)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return min;
        }

        return value < min ? min : (value > max ? max : value);
    }
}
