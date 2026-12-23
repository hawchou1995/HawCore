using System;
using System.Collections.Generic;

namespace HawCore.SettingsUI;

/// <summary>
/// 设置页标题的独立显示白名单（只影响界面展示，不改动磁盘上的配置键、章节、值或默认值）。
/// 单位统一写作「标题 / 单位」，逐项列出已核对的实际绑定；未登记的键保持原样，不做泛化拆分。
/// </summary>
internal static class SettingsUiLabels
{
    private static readonly Dictionary<string, string> Table = Build();

    internal static string Display(string moduleId, string section, string key, string fallback)
    {
        if (string.IsNullOrEmpty(moduleId) || string.IsNullOrEmpty(section) || string.IsNullOrEmpty(key)) return fallback;
        return Table.TryGetValue(Id(moduleId, section, key), out var label) ? label : fallback;
    }

    private static string Id(string moduleId, string section, string key)
        => moduleId.Trim() + "\u0001" + section.Trim() + "\u0001" + key.Trim();

    private static Dictionary<string, string> Build()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string module, string section, string key, string label) => map[Id(module, section, key)] = label;

        // DropItemEverywhere：12 项实际绑定（键名保持原样，仅展示新标题）。
        Add("DropItemEverywhere", "按键", "容器键", "存入容器的按键");
        Add("DropItemEverywhere", "按键", "放置键", "放置物品的按键");
        Add("DropItemEverywhere", "交互", "容器按住秒数", "存入容器的长按时间 / 秒");
        Add("DropItemEverywhere", "交互", "放置按住秒数", "放置物品的长按时间 / 秒");
        Add("DropItemEverywhere", "交互", "容器可及距离米", "存入容器的最远距离 / 米");
        Add("DropItemEverywhere", "放置", "表面可及距离米", "放置物品的最远距离 / 米");
        Add("DropItemEverywhere", "放置", "表面抬升距离米", "物品与表面的间距 / 米");
        Add("DropItemEverywhere", "放置", "净空搜索距离米", "避开障碍物的搜索距离 / 米");
        Add("DropItemEverywhere", "放置", "启用表面放置", "允许在表面放置物品");
        Add("DropItemEverywhere", "反馈", "显示虚影", "显示放置预览");
        Add("DropItemEverywhere", "反馈", "显示进度条", "显示长按进度条");
        Add("DropItemEverywhere", "诊断", "详细日志", "详细日志");

        // CyberScouts：中文括号单位与粘连秒数统一为「标题 / 单位」。
        Add("CyberScouts", "动画", "固定间隔（秒）", "固定间隔 / 秒");
        Add("CyberScouts", "动画", "随机最小间隔（秒）", "随机最小间隔 / 秒");
        Add("CyberScouts", "动画", "随机最大间隔（秒）", "随机最大间隔 / 秒");
        Add("CyberScouts", "动画", "渐变时长（秒）", "渐变时长 / 秒");
        Add("CyberScouts", "动画", "呼吸周期（秒）", "呼吸周期 / 秒");
        Add("CyberScouts", "性能", "更新频率（Hz）", "更新频率 / Hz");
        Add("CyberScouts", "性能", "渲染器刷新间隔（秒）", "渲染器刷新间隔 / 秒");
        Add("CyberScouts", "性能", "侦察兵过期秒数", "侦察兵过期时间 / 秒");
        Add("CyberScouts", "性能", "统计日志间隔（秒）", "统计日志间隔 / 秒");
        Add("CyberScouts", "性能", "多侦察者保底频率（Hz）", "多侦察者保底频率 / Hz");
        Add("CyberScouts", "性能", "活跃统计窗口（秒）", "活跃统计窗口 / 秒");
        Add("CyberScouts", "特效", "曳光发射间隔（秒）", "曳光发射间隔 / 秒");
        Add("CyberScouts", "特效", "曳光存活时间（秒）", "曳光存活时间 / 秒");
        Add("CyberScouts", "特效", "曳光速度（米每秒）", "曳光速度 / 米每秒");
        Add("CyberScouts", "特效", "光粒存活时间（秒）", "光粒存活时间 / 秒");
        Add("CyberScouts", "特效", "光粒火花存活（秒）", "光粒火花存活 / 秒");
        Add("CyberScouts", "特效", "光粒火花间隔（秒）", "光粒火花间隔 / 秒");
        Add("CyberScouts", "特效", "光粒生成间隔（秒）", "光粒生成间隔 / 秒");
        Add("CyberScouts", "特效", "光粒环绕半径（米）", "光粒环绕半径 / 米");
        Add("CyberScouts", "特效", "光粒环绕速度（度每秒）", "光粒环绕速度 / 度每秒");
        Add("CyberScouts", "特效", "光粒大小（米）", "光粒大小 / 米");

        // GlowStickOnBodyRestored。
        Add("GlowStickOnBodyRestored", "彩虹变色", "色相循环周期（秒）", "色相循环周期 / 秒");
        Add("GlowStickOnBodyRestored", "彩虹变色", "随机换色间隔（秒）", "随机换色间隔 / 秒");
        Add("GlowStickOnBodyRestored", "彩虹变色", "自定义固定间隔（秒）", "自定义固定间隔 / 秒");
        Add("GlowStickOnBodyRestored", "彩虹变色", "自定义随机最小间隔（秒）", "自定义随机最小间隔 / 秒");
        Add("GlowStickOnBodyRestored", "彩虹变色", "自定义随机最大间隔（秒）", "自定义随机最大间隔 / 秒");

        // CustomLobbyCode 与 EquipmentTimers 的粘连秒数。
        Add("CustomLobbyCode", "选项", "地图包索引缓存秒数", "地图包索引缓存时间 / 秒");
        Add("EquipmentTimers", "通用", "就绪显示停留秒数", "就绪显示停留时间 / 秒");
        Add("EquipmentTimers", "通用", "超时宽限秒数", "超时宽限时间 / 秒");

        // 外部模组已登记的标题（CombatPanel / KillFeed）中的中文括号单位。
        Add("CombatPanel", "Results", "FixedFontPixels", "固定布局字号 / 像素");
        Add("KillFeed", "DamageNumbers", "Lifetime", "伤害数字存活时间 / 秒");
        Add("KillFeed", "Corpse", "ExplosionDelay", "爆裂延迟 / 秒");
        Add("KillFeed", "Corpse", "MinLaunchDistance", "最短击飞距离 / 米");
        Add("KillFeed", "Corpse", "MaxLaunchDistance", "最远击飞距离 / 米");
        Add("KillFeed", "Layout", "CardLifetime", "卡片显示时长 / 秒");
        Add("KillFeed", "Layout", "FadeSeconds", "卡片淡出时长 / 秒");
        Add("KillFeed", "Layout", "MaxDistance", "距离显示上限 / 米");
        Add("KillFeed", "EnemyBar", "MaxDistance", "血条最大距离 / 米");
        Add("KillFeed", "EnemyBar", "HeadOffsetMetres", "头顶额外抬高 / 米");
        Add("KillFeed", "HitSound", "MinIntervalSeconds", "音效最小间隔 / 秒");
        Add("KillFeed", "TeammateMark", "RefDistanceMetres", "基准距离 / 米");
        Add("KillFeed", "TeammateMark", "MinPixels", "最小边长 / 像素");
        Add("KillFeed", "TeammateMark", "MaxPixels", "最大边长 / 像素");
        Add("KillFeed", "TeammateMark", "MaxDistanceMetres", "最远显示距离 / 米");
        Add("KillFeed", "TeammateMark", "HeadClearanceMetres", "头顶额外间距 / 米");
        Add("KillFeed", "KillIcon", "HeadLifetime", "头顶图标显示时长 / 秒");
        Add("KillFeed", "KillIcon", "HeadGapMetres", "头顶图标额外间距 / 米");

        return map;
    }
}
