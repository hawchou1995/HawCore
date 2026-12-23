using System;
using BepInEx.Configuration;
using BepInEx.Logging;

namespace GlowStickOnBodyRestored;

// 适配自原入口 GlowStickOnBodyRestored/EntryPoint.cs：原入口同时是 BepInPlugin，不能链接进
// HawCore（单插件约束），所以这里只保留其中的 ModConfig 配置定义与日志持有者，键名、分区、
// 默认值和说明与原版逐字一致，旧用户的配色、彩虹、寿命设置语义不变。
internal static class EntryPoint
{
    internal static ManualLogSource? Logger;
}

internal static class ModConfig
{
    public const string Section = "彩虹变色";
    public const string LifeSection = "荧光棒寿命";

    public static ConfigEntry<bool> Enabled = null!;
    public static ConfigEntry<string> Style = null!;
    public static ConfigEntry<float> PeriodSeconds = null!;
    public static ConfigEntry<float> RandomIntervalSeconds = null!;
    public static ConfigEntry<bool> SyncBodyMaterial = null!;
    public static ConfigEntry<bool> OnlyMounted = null!;
    public static ConfigEntry<bool> Diag = null!;

    public static ConfigEntry<string> PaletteColors = null!;
    public static ConfigEntry<bool> PaletteRandomOrder = null!;
    public static ConfigEntry<bool> PaletteRandomInterval = null!;
    public static ConfigEntry<float> PaletteFixedSeconds = null!;
    public static ConfigEntry<float> PaletteMinSeconds = null!;
    public static ConfigEntry<float> PaletteMaxSeconds = null!;
    private const string DefaultPalette = "#FF0000FF|#00FF00FF|#0000FFFF";
    private static string? _parsedPaletteText;
    private static PaletteColor[]? _palette;

    // 走统一风格解析：兼容带引号/注释/全角空格与旧英文别名（Custom/CustomPalette），避免仅精确匹配导致自定义色组不生效。
    public static bool UseCustomPalette => RainbowSettings.ParseStyle(Style.Value) == RainbowStyle.CustomPalette;

    public static PaletteColor[] GetPalette()
    {
        string text = PaletteColors.Value ?? "";
        if (_palette != null && _parsedPaletteText == text) return _palette;
        _parsedPaletteText = text;
        if (!PaletteParser.TryParse(text, out PaletteColor[] colors))
        {
            EntryPoint.Logger?.LogWarning("[GSOB-Rainbow] 自定义色组无效，使用默认红绿蓝；格式：#RRGGBBAA|#RRGGBB。");
            PaletteParser.TryParse(DefaultPalette, out colors);
        }
        _palette = colors;
        return _palette;
    }

    public static ConfigEntry<bool> Permanent = null!;
    public static ConfigEntry<bool> PermanentMountedOnly = null!;
    public static ConfigEntry<float> LifeMultiplier = null!;

    public static void Init(ConfigFile cfg)
    {
        Enabled = cfg.Bind(Section, "启用彩虹变色", true,
            "总开关。开启后荧光棒的颜色会循环变化（默认开启）；设为 false 即完全恢复原版颜色。");

        Style = cfg.Bind(Section, "变色风格", "平滑色相环",
            "平滑色相环 = 连续彩虹；随机艳色过渡 = 随机鲜艳目标色；自定义色组 = 按用户设置的 RGBA 颜色循环。");

        PeriodSeconds = cfg.Bind(Section, "色相循环周期（秒）", 3.0f,
            "平滑色相环走完整圈彩虹所需秒数（默认 3.0）。数值越小变色越快。");

        RandomIntervalSeconds = cfg.Bind(Section, "随机换色间隔（秒）", 1.0f,
            "随机艳色过渡风格的换色间隔秒数（默认 1.0，与 Rainbow_Scouts 一致）。");

        SyncBodyMaterial = cfg.Bind(Section, "棒体材质同步变色", true,
            "true = 荧光棒本体材质（含自发光）一起变彩；false = 只变光源颜色，模型保持原色。");

        OnlyMounted = cfg.Bind(Section, "仅对挂身的荧光棒生效", false,
            "false（默认）= 所有荧光棒都变彩，含投掷落地与手持；true = 只给挂在身上的荧光棒变彩。");

        Diag = cfg.Bind(Section, "输出诊断日志", false,
            "true = 每秒打印一次当前颜色与命中数量（[GSOB-Rainbow] 行），用于排查与会话取证。");

        PaletteColors = cfg.Bind(Section, "自定义颜色列表", DefaultPalette,
            "将变色风格设为自定义色组后生效。使用 #RRGGBBAA 或 #RRGGBB，颜色之间用 | 分隔；AA 为透明度，00=透明，FF=不透明。可增减颜色。");
        PaletteRandomOrder = cfg.Bind(Section, "自定义随机颜色顺序", false,
            "false 按列表顺序循环；true 随机选择下一种颜色（相邻不重复）。");
        PaletteRandomInterval = cfg.Bind(Section, "自定义随机换色间隔", false,
            "false 使用固定间隔；true 每次从随机最小和最大间隔之间选取秒数。");
        PaletteFixedSeconds = cfg.Bind(Section, "自定义固定间隔（秒）", 1f, "固定换色间隔，范围 0.05 到 3600 秒。");
        PaletteMinSeconds = cfg.Bind(Section, "自定义随机最小间隔（秒）", 0.5f, "随机换色的最小间隔，范围 0.05 到 3600 秒。");
        PaletteMaxSeconds = cfg.Bind(Section, "自定义随机最大间隔（秒）", 2f, "随机换色的最大间隔，范围 0.05 到 3600 秒；若小于最小值则自动交换。");

        Permanent = cfg.Bind(LifeSection, "荧光棒永久发光", true,
            "开启后荧光棒不会随时间长灭、也不会消失（默认开启）；关闭则回到原版寿命。换新棒时旧棒仍会正常让位淡出。");

        LifeMultiplier = cfg.Bind(LifeSection, "寿命倍率", 1.0f,
            "只在「荧光棒永久发光=false」时决定寿命长短：1.0 = 原版，2.0 = 双倍，0.1 = 最短；低于 0.1 会被夹到 0.1。");

        PermanentMountedOnly = cfg.Bind(LifeSection, "永久发光仅限挂身的荧光棒", false,
            "false（默认）= 所有荧光棒都永久；true = 只有挂在身上那支永久，投掷到地上的照常熄灭。");
    }

    public static RainbowSettings Snapshot()
    {
        return new RainbowSettings
        {
            Enabled = Enabled.Value,
            Style = RainbowSettings.ParseStyle(Style.Value),
            PeriodSeconds = PeriodSeconds.Value,
            IntervalSeconds = RandomIntervalSeconds.Value,
            OnlyMounted = OnlyMounted.Value
        };
    }
}
