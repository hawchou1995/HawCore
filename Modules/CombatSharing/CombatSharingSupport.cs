using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using HawCore;

namespace HawChow.GTFOCombatPanel;

// 兼容层：链接进 HawCore 的 panel 生产源码原本通过 `Plugin.Logger / Plugin.Instance.Config /
// Plugin.Kill* / Plugin.IsSupportTool / Plugin.Running` 读取日志与配置。核心侧提供同名同语义
// 的静态入口，绑定在共享 HawModule("CombatPanel") 的同一个 ConfigFile 上，旧配置键与默认值不变。
// 本类型只存在于 HawCore.dll；panel 程序集仍保留自己的 Plugin 作为薄 UI 入口。
internal static class Plugin
{
    private static readonly ManualLogSource SharedLog = BepInEx.Logging.Logger.CreateLogSource("HawCore.CombatPanel");

    // 面板诊断的每一条都经过这个代理：写日志前把 17 位玩家标识换成进程内短号，条数与级别不变。
    internal static PanelLog Logger { get; } = new PanelLog(SharedLog);

    internal static CorePluginHost Instance { get; private set; } = new CorePluginHost();

    internal static bool Running => CombatSharingRuntime.Active;

    internal static ConfigEntry<float> KillMinorMaxHealth { get; private set; }
    internal static ConfigEntry<float> KillEliteMaxHealth { get; private set; }
    internal static ConfigEntry<bool> StaggerNeedsAttack { get; private set; }
    internal static ConfigEntry<string> SupportToolNames { get; private set; }
    internal static ConfigEntry<string> SupportExcludedTools { get; private set; }
    internal static ConfigEntry<bool> SupportOtherTools { get; private set; }

    internal static void BindSharedConfig(ConfigFile config)
    {
        if (config == null) return;
        Instance = new CorePluginHost { Config = config };
        if (KillMinorMaxHealth != null) return;
        KillMinorMaxHealth = config.Bind("Scoring", "KillMinorMaxHealth", 120f,
            "生命上限低于此值的敌人按小怪击杀计。按敌人自己的生命上限分级，模改敌人也按其真实属性分级。");
        KillEliteMaxHealth = config.Bind("Scoring", "KillEliteMaxHealth", 1000f,
            "生命上限低于此值的敌人按精英击杀计；达到或超过则按 BOSS 计。");
        StaggerNeedsAttack = config.Bind("Scoring", "StaggerNeedsAttack", true,
            "仅当伤害落下的瞬间敌人的攻击正在进行且尚未结束时才计一次硬直。击杀绝不算作打断——无论游戏为它报告哪种受击反应——夺走敌人最后一滴血的一击也不算。设 false 则计入任何到达该行的受击反应。");
        SupportToolNames = config.Bind("Scoring", "SupportToolNames", SupportTools.DefaultNames,
            "逗号分隔的工具名，不区分大小写、按子串匹配装备的职业工具，命中即把该玩家记为辅助：默认是生物追踪仪、胶枪、C-Foam 与开锁器。");
        SupportExcludedTools = config.Bind("Scoring", "SupportExcludedTools", SupportTools.DefaultExcluded,
            "逗号分隔的工具名，无论如何命名都永不算辅助套件：默认是哨戒炮与绊雷，因为它们是替主人开枪的，而不是主人为套件让出自己那把枪换来的。");
        SupportOtherTools = config.Bind("Scoring", "SupportOtherTools", true,
            "把任何其它非空工具都当作辅助套件，模改的无伤害工具无需点名即可纳入。排除名单仍然优先。");
    }

    // 面板加载自定义评分文件后可注入同一判定的覆盖实现（只影响辅助角色标记，不改变共享账本）。
    internal static Func<string, bool> SupportToolOverride;

    internal static bool IsSupportTool(string tool)
    {
        try
        {
            Func<string, bool> over = SupportToolOverride;
            if (over != null) return over(tool);
        }
        catch { }
        return SupportTools.IsSupport(new[] { tool },
            SupportToolNames != null ? SupportToolNames.Value : SupportTools.DefaultNames,
            SupportExcludedTools != null ? SupportExcludedTools.Value : SupportTools.DefaultExcluded,
            SupportOtherTools == null || SupportOtherTools.Value);
    }

    internal static void ResetSharedConfig()
    {
        KillMinorMaxHealth = null;
        KillEliteMaxHealth = null;
        StaggerNeedsAttack = null;
        SupportToolNames = null;
        SupportExcludedTools = null;
        SupportOtherTools = null;
        SupportToolOverride = null;
        Instance = new CorePluginHost();
    }

    internal static void SetSupportToolOverride(Func<string, bool> resolver) => SupportToolOverride = resolver;
}

internal sealed class CorePluginHost
{
    internal ConfigFile Config { get; set; }
}

// 共享层对核心路由的接线：HostKills 的 Consumer 发现。
internal static class CombatSharingBridge
{
    internal static object DiscoverConsumer()
    {
        try { return HawCorePlugin.Current != null ? HawCorePlugin.Current.Consumer : null; }
        catch { return null; }
    }
}

// 面板日志代理：只改写交给 BepInEx 的文本，面板内部的数据、协议与统计都不经过这里。
internal sealed class PanelLog
{
    private readonly ManualLogSource _sink;

    internal PanelLog(ManualLogSource sink) { _sink = sink; }

    internal void LogInfo(string message) => _sink.LogInfo(LogIds.Shorten(message));

    internal void LogWarning(string message) => _sink.LogWarning(LogIds.Shorten(message));

    internal void LogError(string message) => _sink.LogError(LogIds.Shorten(message));
}
