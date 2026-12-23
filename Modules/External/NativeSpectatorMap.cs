using System;
using System.Collections.Generic;

namespace HawCore.External;

internal enum NativeValueKind
{
    Bool,
    Float,
    Text,
}

/// <summary>
/// NativeSpectator 1.1.1（GUID HawChow.NativeSpectator.Core，内置 ForgeCore 1.2.0）全部已绑定英文配置
/// 章节、键与说明到简体中文的固定映射与默认值。只用于用户 LocalLow 全局配置里的中文镜像项，
/// 以及向模组已绑定的原配置回写对应英文键；不修改原模组文件。来源见 HawCore/reports/External.md。
/// </summary>
internal static class NativeSpectatorMap
{
    internal readonly struct Spec
    {
        internal Spec(string section, string key, string zhSection, string zhKey, NativeValueKind kind, object defaultValue, string zhDescription)
        {
            Section = section;
            Key = key;
            ZhSection = zhSection;
            ZhKey = zhKey;
            Kind = kind;
            DefaultValue = defaultValue;
            ZhDescription = zhDescription;
        }

        internal string Section { get; }
        internal string Key { get; }
        internal string ZhSection { get; }
        internal string ZhKey { get; }
        internal NativeValueKind Kind { get; }
        internal object DefaultValue { get; }
        internal string ZhDescription { get; }
        internal string Id => Section + "\u0001" + Key;
    }

    private const string ZhLogging = "日志";
    private const string ZhDiagnostics = "诊断";
    private const string ZhGameLogs = "游戏日志";
    private const string ZhEffects = "特效";
    private const string ZhCamera = "镜头";
    private const string ZhOutlines = "轮廓";
    private const string ZhCulling = "距离剔除";
    private const string ZhLanguage = "语言";
    private const string ZhKeys = "按键";
    private const string ZhWheel = "轮盘";
    private const string ZhHud = "界面布局";
    private const string ZhHitFeedback = "命中反馈";
    private const string ZhEnemyBars = "敌人血条";
    private const string ZhVolume = "音量";
    private const string ZhScreen = "屏幕效果";
    private const string ZhLobby = "大厅界面";

    private static readonly Spec[] All =
    {
        // ForgeCore/Plugin.cs
        new Spec("Logging", "DeveloperLogs", ZhLogging, "开发者日志", NativeValueKind.Bool, false,
            "把 NativeSpectator 核心信息与调试日志写入 BepInEx 日志；关闭时只记录警告和错误。"),
        // ForgeCore/ReplicationMisses.cs
        new Spec("Diagnostics", "ReplicationMisses", ZhDiagnostics, "记录复制缺失", NativeValueKind.Bool, false,
            "记录游戏 Bad packet 行对应的复制器键，用于多人联机排查；平时保持关闭。"),
        // ForgeCore/BorkenCells.cs
        new Spec("Logs", "BorkenCellOnce", ZhGameLogs, "损坏格子只记录一次", NativeValueKind.Bool, true,
            "玩家位于房间外时，每个网格与关卡只记录一次游戏的“Borken cell”错误，而不是每帧刷屏。"),
        // ForgeVisual/Plugin.cs
        new Spec("Effects", "FlashLights", ZhEffects, "爆炸与枪口闪光", NativeValueKind.Bool, true,
            "在爆炸、命中与枪口处短暂点亮光源（由 ForgeVisual 绘制，对所有模组统一生效）；燃烧或发光物体上的光源保留。"),
        new Spec("Camera", "ShakeStrength", ZhCamera, "镜头震动强度", NativeValueKind.Float, 1f,
            "爆炸、落地与命中时的镜头震动强度：0 为关闭，1 为完整强度，对所有模组统一生效。"),
        new Spec("Outlines", "Enabled", ZhOutlines, "显示敌人与物体轮廓", NativeValueKind.Bool, true,
            "绘制模组为敌人和物体添加的轮廓（如 Forge Frames 驾驶舱等），包括隔墙可见的轮廓；关闭后全部隐藏。"),
        new Spec("Culling", "Enabled", ZhCulling, "启用特效距离剔除", NativeValueKind.Bool, true,
            "暂停并隐藏距离过远或视野外的特效，回头时再恢复。爆炸、空袭等大型特效不受距离限制；关闭后始终绘制所有特效。"),
        new Spec("Culling", "Distance", ZhCulling, "剔除距离（米）", NativeValueKind.Float, 70f,
            "特效被暂停并隐藏的距离（按特效边缘计算），10 到 1000 米；单独指定距离的槽位保留自己的设置。"),
        // ForgeUI/Language.cs
        new Spec("Language", "Language", ZhLanguage, "界面语言", NativeValueKind.Text, "Auto",
            "模组界面文字语言：Auto 跟随游戏语言；也可填 zh、en 等语言代码；模组缺少对应语言文件时显示英文。"),
        // ForgeUI/KeyBinds.cs
        new Spec("Keys", "LongPressSeconds", ZhKeys, "长按判定（秒）", NativeValueKind.Float, 0.25f,
            "按键需要按住多久才算长按（Hold），0.1 到 1 秒，对未单独设置时间的动作生效；更短的按压算作轻点（Tap），当模组动作不接受轻点时交给游戏原按键动作。"),
        new Spec("Keys", "DoublePressSeconds", ZhKeys, "双击间隔（秒）", NativeValueKind.Float, 0.3f,
            "双击（Double）两次按压之间允许的最长时间，0.1 到 0.6 秒，对未单独设置时间的动作生效。"),
        // ForgeUI/HudPointer.cs
        new Spec("Hud", "PointerScale", ZhHud, "指针移动倍率", NativeValueKind.Float, 1f,
            "HUD 指针和轮盘指针相对鼠标的移动速度：1 表示与鼠标移动屏幕比例相同（等同系统光标）；2 为两倍。"),
        // ForgeUI/HudWheel.cs
        new Spec("Wheel", "DeadZone", ZhWheel, "轮盘中心死区", NativeValueKind.Float, 0.35f,
            "轮盘中心区域半径占轮盘的比例（0.15 到 0.6）；在此区域松开按键或点击不会选中任何项。"),
        new Spec("Wheel", "HoverSeconds", ZhWheel, "悬停抬起延迟（秒）", NativeValueKind.Float, 0.08f,
            "指针悬停在轮盘槽位上后，槽位抬起的动画延迟秒数（0 到 0.3）。"),
        new Spec("Wheel", "TextScale", ZhWheel, "轮盘文字缩放", NativeValueKind.Float, 1f,
            "轮盘上文字的大小倍率，0.75 到 2。"),
        new Spec("Wheel", "HighContrast", ZhWheel, "高对比度轮盘", NativeValueKind.Bool, false,
            "轮盘改用纯深色槽位、白色文字，悬停槽位用白色描边，而不是主题强调色。"),
        // ForgeUI/HitFeedbacks.cs
        new Spec("HitFeedback", "Enabled", ZhHitFeedback, "显示命中反馈", NativeValueKind.Bool, true,
            "显示模组（如 Forge Frames）开启的伤害数字、命中标记与击杀标记；关闭后所有模组统一隐藏。"),
        // ForgeUI/EnemyHealthBars.cs
        new Spec("EnemyHealthBars", "Enabled", ZhEnemyBars, "显示敌人血条", NativeValueKind.Bool, true,
            "绘制模组（如 Forge Frames）开启的敌人血条，仅对被击中且可见的敌人生效；关闭后所有模组统一隐藏。"),
        // ForgeUI/Plugin.cs
        new Spec("Lobby", "ButtonOffsetX", ZhLobby, "按钮横向偏移", NativeValueKind.Float, 0f,
            "模组添加的大厅按钮向右（正值）或向左（负值）移动的菜单单位（约等于 1080p 下的像素），被其他模组遮挡时使用。"),
        new Spec("Lobby", "ButtonOffsetY", ZhLobby, "按钮纵向偏移", NativeValueKind.Float, 0f,
            "模组添加的大厅按钮向上（正值）或向下（负值）移动的菜单单位（约等于 1080p 下的像素）。"),
        new Spec("Hud", "OffsetX", ZhHud, "横向偏移", NativeValueKind.Float, 0f,
            "模组添加的关卡内 HUD 元素向右（正值）或向左（负值）移动的 HUD 单位（约等于 1080p 下的像素）。"),
        new Spec("Hud", "OffsetY", ZhHud, "纵向偏移", NativeValueKind.Float, 0f,
            "模组添加的关卡内 HUD 元素向上（正值）或向下（负值）移动的 HUD 单位（约等于 1080p 下的像素）。"),
        new Spec("Hud", "SafeMargin", ZhHud, "屏幕边缘安全边距", NativeValueKind.Float, 48f,
            "位于屏幕边角的 HUD 元素与屏幕边缘保持的距离（HUD 单位，约等于 1080p 下的像素）；电视画面被裁切时可调大。"),
        new Spec("Screen", "Visor", ZhScreen, "显示头盔面罩", NativeValueKind.Bool, true,
            "绘制模组显示的头盔面罩叠层（边框、暗角、裂纹与热光晕）；关闭后画面清爽。"),
        new Spec("Screen", "VisorFrame", ZhScreen, "面罩边框不透明度", NativeValueKind.Float, 0.13f,
            "面罩边框线条的不透明度，0 到 1。"),
        new Spec("Screen", "CracksMax", ZhScreen, "面罩裂纹最高不透明度", NativeValueKind.Float, 0.3f,
            "面罩裂纹的最高不透明度，0 到 1（裂纹会避开屏幕中央）。"),
        new Spec("Screen", "HitFlashPeak", ZhScreen, "受击方向闪光峰值", NativeValueKind.Float, 0.35f,
            "屏幕边缘受击方向闪光的不透明度峰值，0 到 1。"),
        new Spec("Screen", "Glow", ZhScreen, "光晕强度", NativeValueKind.Float, 1f,
            "模组绘制的 HUD 元素柔和光晕倍率，0 到 2；0 为关闭。"),
        new Spec("Screen", "Fringe", ZhScreen, "色散边缘", NativeValueKind.Bool, true,
            "在模组绘制的 HUD 元素上绘制 1 像素红蓝色散边缘，如同透过面罩看屏幕；关闭后边缘干净。"),
        new Spec("Screen", "HitFlashSeconds", ZhScreen, "受击闪光持续时间（秒）", NativeValueKind.Float, 0.3f,
            "一次完整受击方向闪光持续的时间，0.1 到 2 秒。"),
        // ForgeAudio/Plugin.cs（Volume/Master 与 9 个分类）
        new Spec("Volume", "Master", ZhVolume, "主音量", NativeValueKind.Float, 1f,
            "所有模组通过 ForgeAudio 播放的声音总音量（0 到 1），叠加在游戏自带音量滑块之上。"),
        new Spec("Volume", "ui", ZhVolume, "界面音量", NativeValueKind.Float, 1f, "模组菜单、提示、确认与警告音效的音量（0 到 1）。"),
        new Spec("Volume", "weapon", ZhVolume, "武器音量", NativeValueKind.Float, 1f, "枪声、换弹与武器操作音效的音量（0 到 1）。"),
        new Spec("Volume", "explosion", ZhVolume, "爆炸音量", NativeValueKind.Float, 1f, "爆炸与冲击音效的音量（0 到 1）。"),
        new Spec("Volume", "debris", ZhVolume, "碎片音量", NativeValueKind.Float, 1f, "坠落碎片、弹片与落石音效的音量（0 到 1）。"),
        new Spec("Volume", "ambience", ZhVolume, "环境音量", NativeValueKind.Float, 1f, "环境底噪、嗡鸣与房间氛围音效的音量（0 到 1）。"),
        new Spec("Volume", "voice", ZhVolume, "语音音量", NativeValueKind.Float, 1f, "语音与无线电通话音效的音量（0 到 1）。"),
        new Spec("Volume", "vehicle", ZhVolume, "载具音量", NativeValueKind.Float, 1f, "动力甲、空投舱等载具的脚步声、伺服与引擎音效的音量（0 到 1）。"),
        new Spec("Volume", "device", ZhVolume, "装置音量", NativeValueKind.Float, 1f, "场景机器（信标、炮塔、补给舱与终端）音效的音量（0 到 1）。"),
        new Spec("Volume", "music", ZhVolume, "音乐音量", NativeValueKind.Float, 1f, "音乐的音量（0 到 1）。"),
    };

    private static readonly Dictionary<string, Spec> ByForeignKey = BuildIndex(false);
    private static readonly Dictionary<string, Spec> ByZhKey = BuildIndex(true);

    private static Dictionary<string, Spec> BuildIndex(bool chinese)
    {
        var map = new Dictionary<string, Spec>(All.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var spec in All)
        {
            map[chinese ? spec.ZhSection + "\u0001" + spec.ZhKey : spec.Id] = spec;
        }

        return map;
    }

    internal static IReadOnlyList<Spec> Entries => All;

    internal static bool TryGetForeign(string? section, string? key, out Spec spec)
    {
        spec = default;
        if (string.IsNullOrEmpty(section) || string.IsNullOrEmpty(key)) return false;
        return ByForeignKey.TryGetValue(section!.Trim() + "\u0001" + key!.Trim(), out spec);
    }

    internal static bool TryGetChinese(string? section, string? key, out Spec spec)
    {
        spec = default;
        if (string.IsNullOrEmpty(section) || string.IsNullOrEmpty(key)) return false;
        return ByZhKey.TryGetValue(section!.Trim() + "\u0001" + key!.Trim(), out spec);
    }
}
