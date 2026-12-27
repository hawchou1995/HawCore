using System;
using System.Collections.Generic;

namespace HawCore;

/// <summary>
/// 中文展示唯一入口。UI 在真正显示章节、键名、说明与枚举选项时调用以下四个方法：
/// Section(moduleId, section)、Key(moduleId, section, key)、Description(moduleId, section, key, text)、
/// Option(moduleId, key, value)。规则：
///   * 已经包含中文的文本原样保留（旧版已有的中文配置不被改写，嵌入的格式变量/技术词不动）。
///   * 旧英文配置章节与键名映射为简体中文展示名，旧英文键仍可作为升级别名识别。
///   * 旧英文枚举值（Fixed/Random/Single/All/Auto/PropertyBlock/ShaderSwap/Off 等）显示为中文。
///   * 未识别的值、用户自定义文本、热键名、品牌/着色器名与 %变量%/{0} 格式一律原样返回。
///   * 仅做展示转换，不读写配置、不修改任何模块的存储值。
/// </summary>
public static class HawChinese
{
    private const string ModuleRandomLevel = "RandomLevel";
    private const string ModuleCyberScouts = "CyberScouts";
    private const string ModuleConflict = "ConflictModList";
    private const string ModuleLobbyCode = "CustomLobbyCode";
    private const string ModuleGlowStick = "GlowStickOnBodyRestored";
    private const string ModuleCombatPanel = "CombatPanel";
    private const string ModuleKillFeed = "KillFeed";

    // ---------- 章节 ----------

    private static readonly Dictionary<string, string> GenericSections = BuildDictionary(new()
    {
        // 旧版 HawCore 全局主开关章节。
        ["HawCore"] = "模组管理",
        ["General"] = "通用",
        ["Pool"] = "抽取池",
        ["Bag"] = "洗牌袋",
        ["Colors"] = "配色",
        ["Animation"] = "动画",
        ["Glow"] = "发光",
        ["Performance"] = "性能",
        ["Diagnostics"] = "诊断",
        ["Display"] = "显示选项",
        ["Template"] = "模板",
        ["Options"] = "选项",
        ["Menu"] = "菜单",
        ["VFX"] = "特效",
    });

    private static readonly Dictionary<string, string> RandomLevelSections = BuildDictionary(new()
    {
        ["General"] = "通用",
        ["Pool"] = "抽取池",
        ["Bag"] = "洗牌袋",
    });

    private static readonly Dictionary<string, string> CyberScoutsSections = BuildDictionary(new()
    {
        ["General"] = "常规",
        ["Animation"] = "动画",
        ["Glow"] = "发光",
        ["Colors"] = "配色",
        ["Performance"] = "性能",
        ["Diagnostics"] = "诊断",
        ["VFX"] = "特效",
    });

    private static readonly Dictionary<string, string> ConflictSections = BuildDictionary(new()
    {
        ["Display"] = "显示选项",
    });

    private static readonly Dictionary<string, string> LobbyCodeSections = BuildDictionary(new()
    {
        ["Template"] = "模板",
        ["Options"] = "选项",
        ["Menu"] = "菜单",
    });

    private static readonly Dictionary<string, string> CombatPanelSections = BuildDictionary(new()
    {
        ["General"] = "通用",
        ["Panel"] = "战斗面板",
        ["Columns"] = "显示列",
        ["Layout"] = "布局",
        ["Results"] = "结算页",
        ["Scoring"] = "评分",
        ["Squad Sync"] = "队友同步",
    });

    private static readonly Dictionary<string, string> KillFeedSections = BuildDictionary(new()
    {
        ["General"] = "通用",
        ["KillCounter"] = "击杀计数",
        ["Card"] = "击杀卡片",
        ["DamageNumbers"] = "伤害数字",
        ["Corpse"] = "尸体特效",
        ["Layout"] = "布局",
        ["Input"] = "按键",
        ["EnemyBar"] = "敌人血条",
        ["HitSound"] = "命中与击杀音效",
        ["TeammateMark"] = "倒地队友标记",
        ["DamageFx"] = "伤害特效",
        ["KillIcon"] = "头顶击杀图标",
        ["HitMarker"] = "命中与击杀标记",
    });

    // ---------- 键名 ----------

    private static readonly Dictionary<string, string> GenericKeys = BuildDictionary(new()
    {
        ["Enabled"] = "启用模组",
        ["ButtonLabel"] = "按钮文字",
        ["SettingsButtonEnabled"] = "设置页按钮已废弃",
        ["RundownSelectButtonEnabled"] = "行动页选择行动按钮",
        ["RundownMatchmakeButtonEnabled"] = "行动页匹配按钮",
        ["LobbyButtonEnabled"] = "大厅按钮",
        ["AutoCreateLobby"] = "选关后自动创建大厅",
        ["Tiers"] = "层级",
        ["Scope"] = "范围",
        ["IncludeLocked"] = "包含未解锁",
        ["IncludeSinglePlayer"] = "包含单人关卡",
        ["AvoidRecent"] = "避开最近数量",
        ["PersistHistory"] = "保存历史",
        ["HistoryCapacity"] = "历史上限",
        ["ShowMatchingMods"] = "显示版本一致的模组",
        ["Template"] = "模板",
        ["ResolveRundownToken"] = "解析地图包",
        ["RundownIndexCacheSeconds"] = "地图包索引缓存秒数",
        ["LogCopyResult"] = "记录复制结果",
        ["EnableMenuText"] = "启用菜单文字",
        ["Palette"] = "调色板",
        ["Order"] = "颜色顺序",
        ["IntervalMode"] = "换色间隔模式",
        ["FixedIntervalSeconds"] = "固定间隔（秒）",
        ["RandomIntervalMinSeconds"] = "随机最小间隔（秒）",
        ["RandomIntervalMaxSeconds"] = "随机最大间隔（秒）",
        ["GradientEnabled"] = "渐变过渡",
        ["BreathEnabled"] = "呼吸亮度",
        ["GradientDurationSeconds"] = "渐变时长（秒）",
        ["BreathPeriodSeconds"] = "呼吸周期（秒）",
        ["BreathMinIntensity"] = "呼吸最暗亮度",
        ["BreathMaxIntensity"] = "呼吸最亮亮度",
        ["Intensity"] = "发光强度",
        ["UpdateHz"] = "更新频率（Hz）",
        ["RendererRefreshSeconds"] = "渲染器刷新间隔（秒）",
        ["StaleScoutSeconds"] = "侦察兵过期秒数",
        ["WriteEpsilon"] = "写入阈值",
        ["LogStats"] = "统计日志",
        ["LogStatsIntervalSeconds"] = "统计日志间隔（秒）",
        ["EmissivePath"] = "发光方式",
        ["EmissiveShader"] = "自发光着色器",
        ["MaxMaterialSwaps"] = "最大着色器替换次数",
        ["DumpShaderInfo"] = "输出着色器信息",
        ["LogTendrilAnchors"] = "输出触须锚点日志",
    });

    // 同名键在不同模块/章节语义不同，先查表。
    private static readonly Dictionary<string, string> ModuleSectionKeys = BuildDictionary(new()
    {
        // MagicRinObserverCompat 的全部英文绑定键，保持原始配置值与模板占位不变。
        [KeyOf("MagicRinObserverCompat", "通用设置", "Language")] = "播报语言",
        [KeyOf("MagicRinObserverCompat", "敌人惊醒设置", "EnemyWakeup")] = "启用敌人惊醒播报",
        [KeyOf("MagicRinObserverCompat", "敌人惊醒设置", "EnemyWakeupText")] = "敌人惊醒播报模板",
        [KeyOf("MagicRinObserverCompat", "队友伤害设置", "FriendlyFire")] = "启用队友伤害播报",
        [KeyOf("MagicRinObserverCompat", "队友伤害设置", "FriendlyFireBulletText")] = "友军枪击伤害播报模板",
        [KeyOf("MagicRinObserverCompat", "队友伤害设置", "FriendlyFireExplosionText")] = "爆炸友伤播报模板",
        [KeyOf("MagicRinObserverCompat", "资源使用设置", "GiveResource")] = "启用资源使用播报",
        [KeyOf("MagicRinObserverCompat", "资源使用设置", "GiveResourceHealthText")] = "医疗包使用播报模板",
        [KeyOf("MagicRinObserverCompat", "资源使用设置", "GiveResourceAmmoText")] = "弹药包使用播报模板",
        [KeyOf("MagicRinObserverCompat", "资源使用设置", "GiveResourceDisinfectionText")] = "消毒包使用播报模板",
        [KeyOf("MagicRinObserverCompat", "玩家摔倒设置", "PlayerSlip")] = "启用摔落伤害播报",
        [KeyOf("MagicRinObserverCompat", "玩家摔倒设置", "PlayerSlipText")] = "摔落伤害播报模板",
        [KeyOf("MagicRinObserverCompat", "玩家受到攻击设置", "PouncerConsume")] = "启用大狗吞食玩家播报",
        [KeyOf("MagicRinObserverCompat", "玩家受到攻击设置", "PouncerConsumeText")] = "大狗吞食玩家播报模板",
        [KeyOf("MagicRinObserverCompat", "敌人受到伤害设置", "EnemyUnderAttackKillTimer")] = "启用敌人击杀计时播报",
        [KeyOf("MagicRinObserverCompat", "敌人受到伤害设置", "EnemyUnderAttackKillTimerText")] = "敌人击杀计时播报模板",
        [KeyOf("MagicRinObserverCompat", "安全门设置", "DoorState")] = "启用安全门状态播报",
        [KeyOf("MagicRinObserverCompat", "安全门设置", "DoorStateSecurityDoorOpenedText")] = "安全门开启播报模板",
        [KeyOf("MagicRinObserverCompat", "安全门设置", "DoorStateSecurityDoorClosedText")] = "安全门关闭播报模板",
        [KeyOf("MagicRinObserverCompat", "安全门设置", "DoorStateSecurityDoorActivatedText")] = "安全门激活播报模板",
        [KeyOf("MagicRinObserverCompat", "安全门设置", "DoorStateSecurityDoorOpenedByPlayerText")] = "玩家开启安全门播报模板",
        [KeyOf("MagicRinObserverCompat", "安全门设置", "DoorStateSecurityDoorClosedByPlayerText")] = "玩家关闭安全门播报模板",
        [KeyOf("MagicRinObserverCompat", "安全门设置", "DoorStateSecurityDoorActivatedByPlayerText")] = "玩家激活安全门播报模板",

        // CyberScouts：General/Enabled 是触须配色开关，Glow/Enabled 才是渲染发光。
        [KeyOf(ModuleCyberScouts, "General", "Enabled")] = "启用触须配色",
        [KeyOf(ModuleCyberScouts, "Glow", "Enabled")] = "渲染发光",

        // RandomLevel 旧键（逐项列出，便于和 New RandomLevelAdapter 一一核对）。
        [KeyOf(ModuleRandomLevel, "General", "Enabled")] = "启用模组",
        [KeyOf(ModuleRandomLevel, "General", "ButtonLabel")] = "按钮文字",
        [KeyOf(ModuleRandomLevel, "General", "SettingsButtonEnabled")] = "设置页按钮已废弃",
        [KeyOf(ModuleRandomLevel, "General", "RundownSelectButtonEnabled")] = "行动页选择行动按钮",
        [KeyOf(ModuleRandomLevel, "General", "RundownMatchmakeButtonEnabled")] = "行动页匹配按钮",
        [KeyOf(ModuleRandomLevel, "General", "LobbyButtonEnabled")] = "大厅按钮",
        [KeyOf(ModuleRandomLevel, "General", "AutoCreateLobby")] = "选关后自动创建大厅",
        [KeyOf(ModuleRandomLevel, "Pool", "Tiers")] = "层级",
        [KeyOf(ModuleRandomLevel, "Pool", "Scope")] = "范围",
        [KeyOf(ModuleRandomLevel, "Pool", "IncludeLocked")] = "包含未解锁",
        [KeyOf(ModuleRandomLevel, "Pool", "IncludeSinglePlayer")] = "包含单人关卡",
        [KeyOf(ModuleRandomLevel, "Bag", "AvoidRecent")] = "避开最近数量",
        [KeyOf(ModuleRandomLevel, "Bag", "PersistHistory")] = "保存历史",
        [KeyOf(ModuleRandomLevel, "Bag", "HistoryCapacity")] = "历史上限",

        // ConflictModList 旧键。
        [KeyOf(ModuleConflict, "Display", "ShowMatchingMods")] = "显示版本一致的模组",

        // CustomLobbyCode 旧配置文件键。
        [KeyOf(ModuleLobbyCode, "Template", "Template")] = "模板",
        [KeyOf(ModuleLobbyCode, "Template", "ResolveRundownToken")] = "解析地图包",
        [KeyOf(ModuleLobbyCode, "Template", "RundownIndexCacheSeconds")] = "地图包索引缓存秒数",
        [KeyOf(ModuleLobbyCode, "Template", "LogCopyResult")] = "记录复制结果",
        [KeyOf(ModuleLobbyCode, "Menu", "EnableMenuText")] = "启用菜单文字",
    });

    // GlowStickOnBodyRestored 旧英文键（如旧配置存在 [General] Enabled / Style 等）。
    private static readonly Dictionary<string, string> GlowStickKeys = BuildDictionary(new()
    {
        ["Enabled"] = "启用彩虹变色",
        ["Style"] = "变色风格",
        ["PeriodSeconds"] = "色相循环周期（秒）",
        ["RandomIntervalSeconds"] = "随机换色间隔（秒）",
        ["SyncBodyMaterial"] = "棒体材质同步变色",
        ["OnlyMounted"] = "仅对挂身的荧光棒生效",
        ["Diag"] = "输出诊断日志",
        ["PaletteColors"] = "自定义颜色列表",
        ["PaletteRandomOrder"] = "自定义随机颜色顺序",
        ["PaletteRandomInterval"] = "自定义随机换色间隔",
        ["PaletteFixedSeconds"] = "自定义固定间隔（秒）",
        ["PaletteMinSeconds"] = "自定义随机最小间隔（秒）",
        ["PaletteMaxSeconds"] = "自定义随机最大间隔（秒）",
        ["Permanent"] = "荧光棒永久发光",
        ["LifeMultiplier"] = "寿命倍率",
        ["PermanentMountedOnly"] = "永久发光仅限挂身的荧光棒",
    });

    // CustomLobbyCode [Menu] 旧配置的菜单槽位、状态与通道（与 LobbyConfigTranslator 对齐）。
    private static readonly Dictionary<string, string> LobbyCodeSlots = BuildDictionary(new()
    {
        ["Rundown.Connect"] = "行动页.连接",
        ["Rundown.Join"] = "行动页.加入",
        ["Rundown.Matchmake"] = "行动页.匹配",
        ["Rundown.JoinServerId"] = "行动页.按编号加入",
        ["Rundown.PasteServerId"] = "行动页.粘贴大厅编号",
        ["Rundown.SelectRundown"] = "行动页.选择行动",
        ["ExpeditionWindow.Host"] = "任务窗口.创建大厅",
        ["ExpeditionWindow.ChangeExpedition"] = "任务窗口.更改任务",
        ["Loadout.Ready"] = "装备页.准备",
        ["Loadout.Drop"] = "装备页.下放",
        ["Loadout.ChangeLoadout"] = "装备页.更改配装",
        ["Loadout.CopyLobbyId"] = "装备页.复制大厅编号",
        ["Loadout.Discord"] = "装备页.官方社区",
        ["Fail.RestartCheckpoint"] = "失败页.从检查点重开",
        ["Fail.GoToLobby"] = "失败页.返回大厅",
        ["Success.LeaveExpedition"] = "成功页.离开任务",
        ["Settings.CopyLobbyId"] = "设置页.复制大厅编号",
    });

    private static readonly Dictionary<string, string> LobbyCodeStates = BuildDictionary(new()
    {
        ["Normal"] = "常态",
        ["Singleplayer"] = "单人初始化",
        ["Abort"] = "匹配中断",
        ["Aborting"] = "中断中",
        ["WaitingPrisoners"] = "等待囚犯",
        ["WaitingHost"] = "等待厅主",
        ["Restarting"] = "重开中",
    });

    // CombatPanel 旧配置（[General]/[Panel]/[Columns]/[Layout]/[Results]/[Scoring]/[Squad Sync]）。
    // 持久化保留英文节名与键名；这里只给设置页的中文标题，逐项对应 GTFOCombatPanel/Plugin.cs 与 CombatSync.cs 的 Bind。
    private static readonly Dictionary<string, string> CombatPanelKeys = BuildDictionary(new()
    {
        [KeyOf(ModuleCombatPanel, "General", "Language")] = "面板语言",
        [KeyOf(ModuleCombatPanel, "General", "Density")] = "表格紧凑度",
        [KeyOf(ModuleCombatPanel, "Panel", "ShowPanel")] = "显示战斗表格",
        [KeyOf(ModuleCombatPanel, "Panel", "ToggleKey")] = "切换面板按键",
        [KeyOf(ModuleCombatPanel, "Columns", "ShowDamage")] = "显示伤害列",
        [KeyOf(ModuleCombatPanel, "Columns", "ShowFriendlyFire")] = "显示友伤列",
        [KeyOf(ModuleCombatPanel, "Columns", "ShowAccuracy")] = "显示命中率列",
        [KeyOf(ModuleCombatPanel, "Columns", "ShowWeakspot")] = "显示弱点率列",
        [KeyOf(ModuleCombatPanel, "Columns", "ShowProjectiles")] = "显示弹丸列",
        [KeyOf(ModuleCombatPanel, "Layout", "AnchorToFlashlight")] = "锚定到装备栏手电筒图标",
        [KeyOf(ModuleCombatPanel, "Layout", "PositionX")] = "横向位置",
        [KeyOf(ModuleCombatPanel, "Layout", "PositionY")] = "纵向位置",
        [KeyOf(ModuleCombatPanel, "Layout", "OffsetX")] = "横向像素偏移",
        [KeyOf(ModuleCombatPanel, "Layout", "OffsetY")] = "纵向像素偏移",
        [KeyOf(ModuleCombatPanel, "Layout", "FontSize")] = "基准字号",
        [KeyOf(ModuleCombatPanel, "Layout", "PanelOpacity")] = "面板底板不透明度",
        [KeyOf(ModuleCombatPanel, "Results", "ShowResults")] = "显示结算板",
        [KeyOf(ModuleCombatPanel, "Results", "ShowResultOverlay")] = "在结算页上绘制结算板",
        [KeyOf(ModuleCombatPanel, "Results", "OffsetX")] = "结算表横向像素偏移",
        [KeyOf(ModuleCombatPanel, "Results", "OffsetY")] = "结算表旧版纵向偏移",
        [KeyOf(ModuleCombatPanel, "Results", "FixedLayout")] = "固定布局模式",
        [KeyOf(ModuleCombatPanel, "Results", "FixedFontPixels")] = "固定布局字号（像素）",
        [KeyOf(ModuleCombatPanel, "Results", "FixedAnchorX")] = "固定布局横向锚点",
        [KeyOf(ModuleCombatPanel, "Results", "FixedAnchorY")] = "固定布局纵向锚点",
        [KeyOf(ModuleCombatPanel, "Results", "SuccessFontScale")] = "成功页旧版字号倍率",
        [KeyOf(ModuleCombatPanel, "Results", "FailureFontScale")] = "失败页旧版字号倍率",
        [KeyOf(ModuleCombatPanel, "Results", "ShowImpactBoard")] = "显示影响力看板",
        [KeyOf(ModuleCombatPanel, "Results", "ShowSuccessArtifacts")] = "显示成功页原版神器块",
        [KeyOf(ModuleCombatPanel, "Results", "ShowSuccessPlayerReports")] = "显示成功页原版囚犯报告卡",
        [KeyOf(ModuleCombatPanel, "Results", "HideVanillaFailBlocks")] = "隐藏失败页原版块",
        [KeyOf(ModuleCombatPanel, "Scoring", "SplitKillTiers")] = "分档显示击杀（旧版保留）",
        [KeyOf(ModuleCombatPanel, "Scoring", "KillMinorMaxHealth")] = "小怪击杀生命上限",
        [KeyOf(ModuleCombatPanel, "Scoring", "KillEliteMaxHealth")] = "精英击杀生命上限",
        [KeyOf(ModuleCombatPanel, "Scoring", "MinorKillWeight")] = "小怪击杀权重",
        [KeyOf(ModuleCombatPanel, "Scoring", "EliteKillWeight")] = "精英击杀权重",
        [KeyOf(ModuleCombatPanel, "Scoring", "BossKillWeight")] = "BOSS 击杀权重",
        [KeyOf(ModuleCombatPanel, "Scoring", "Weights")] = "备用指标权重",
        [KeyOf(ModuleCombatPanel, "Scoring", "SupportRoleFirepowerBonus")] = "辅助火力加成",
        [KeyOf(ModuleCombatPanel, "Scoring", "SupportRoleUtilityBonus")] = "辅助效用加成",
        [KeyOf(ModuleCombatPanel, "Scoring", "SupportToolNames")] = "辅助工具名称",
        [KeyOf(ModuleCombatPanel, "Scoring", "SupportExcludedTools")] = "始终不算辅助的工具",
        [KeyOf(ModuleCombatPanel, "Scoring", "SupportOtherTools")] = "其它工具视为辅助",
        [KeyOf(ModuleCombatPanel, "Scoring", "ScoringFile")] = "读取外部评分文件",
        [KeyOf(ModuleCombatPanel, "Scoring", "StaggerNeedsAttack")] = "仅计攻击中的硬直",
        [KeyOf(ModuleCombatPanel, "Squad Sync", "ShareWithEveryPlayer")] = "与全队玩家共享数据",
        [KeyOf(ModuleCombatPanel, "Squad Sync", "AllowlistedPeers")] = "允许名单（SteamID64）",
    });

    // KillFeed 旧配置（13 个英文节）。持久化保留英文节名与键名；逐项对应 GTFOKillFeed/Plugin.cs 与 SoundConfigBinding.cs 的 Bind。
    private static readonly Dictionary<string, string> KillFeedKeys = BuildDictionary(new()
    {
        [KeyOf(ModuleKillFeed, "General", "Language")] = "卡片文案语言",
        [KeyOf(ModuleKillFeed, "General", "Enabled")] = "启用模组",
        [KeyOf(ModuleKillFeed, "KillCounter", "Enabled")] = "显示击杀计数",
        [KeyOf(ModuleKillFeed, "Card", "Enabled")] = "启用击杀卡片",
        [KeyOf(ModuleKillFeed, "Card", "ShowEnemyMaxHealth")] = "显示敌人最大生命值",
        [KeyOf(ModuleKillFeed, "Card", "ShowDistance")] = "显示击杀距离",
        [KeyOf(ModuleKillFeed, "DamageNumbers", "Enabled")] = "启用伤害数字",
        [KeyOf(ModuleKillFeed, "DamageNumbers", "ShowShotgunDamageNumbers")] = "显示霰弹枪伤害数字",
        [KeyOf(ModuleKillFeed, "DamageNumbers", "MergeShotgunPellets")] = "合并霰弹枪弹丸",
        [KeyOf(ModuleKillFeed, "DamageNumbers", "FontSize")] = "伤害数字字号",
        [KeyOf(ModuleKillFeed, "DamageNumbers", "Lifetime")] = "伤害数字存活时间（秒）",
        [KeyOf(ModuleKillFeed, "DamageNumbers", "ApproachEffect")] = "伤害数字飞行轨迹",
        [KeyOf(ModuleKillFeed, "DamageNumbers", "Opacity")] = "伤害数字不透明度",
        [KeyOf(ModuleKillFeed, "DamageNumbers", "FontWeight")] = "伤害数字笔画粗细",
        [KeyOf(ModuleKillFeed, "DamageNumbers", "WeakspotColor")] = "弱点伤害数字颜色",
        [KeyOf(ModuleKillFeed, "Corpse", "Enabled")] = "启用尸体特效",
        [KeyOf(ModuleKillFeed, "Corpse", "ExplosionDelay")] = "爆裂延迟（秒）",
        [KeyOf(ModuleKillFeed, "Corpse", "TravelScale")] = "击飞距离倍数",
        [KeyOf(ModuleKillFeed, "Corpse", "MinLaunchDistance")] = "最短击飞距离（米）",
        [KeyOf(ModuleKillFeed, "Corpse", "MaxLaunchDistance")] = "最远击飞距离（米）",
        [KeyOf(ModuleKillFeed, "Corpse", "ExplosionFx")] = "启用爆裂特效",
        [KeyOf(ModuleKillFeed, "Corpse", "FadeEffect")] = "尸体溶解淡出",
        [KeyOf(ModuleKillFeed, "Corpse", "Launch")] = "尸体击飞",
        [KeyOf(ModuleKillFeed, "Corpse", "Dismember")] = "尸体断肢",
        [KeyOf(ModuleKillFeed, "Corpse", "Chunks")] = "断肢碎块",
        [KeyOf(ModuleKillFeed, "Corpse", "BurstVisual")] = "爆裂视觉",
        [KeyOf(ModuleKillFeed, "Corpse", "BurstSound")] = "爆裂音效",
        [KeyOf(ModuleKillFeed, "Layout", "IconSize")] = "击杀卡片图标尺寸",
        [KeyOf(ModuleKillFeed, "Layout", "CardLifetime")] = "卡片显示时长（秒）",
        [KeyOf(ModuleKillFeed, "Layout", "FadeSeconds")] = "卡片淡出时长（秒）",
        [KeyOf(ModuleKillFeed, "Layout", "HorizontalOffset")] = "水平像素偏移",
        [KeyOf(ModuleKillFeed, "Layout", "VerticalOffset")] = "垂直像素偏移",
        [KeyOf(ModuleKillFeed, "Layout", "MaxDistance")] = "距离显示上限（米）",
        [KeyOf(ModuleKillFeed, "Layout", "MaxCards")] = "最大卡片数",
        [KeyOf(ModuleKillFeed, "Layout", "BackgroundOpacity")] = "卡片底板不透明度",
        [KeyOf(ModuleKillFeed, "Input", "ToggleKey")] = "切换反馈显示按键",
        [KeyOf(ModuleKillFeed, "Input", "PreviewKey")] = "生成预览按键",
        [KeyOf(ModuleKillFeed, "EnemyBar", "Enabled")] = "启用敌人血条",
        [KeyOf(ModuleKillFeed, "EnemyBar", "MaxDistance")] = "血条最大距离（米）",
        [KeyOf(ModuleKillFeed, "EnemyBar", "Anchor")] = "血条锚点",
        [KeyOf(ModuleKillFeed, "EnemyBar", "HeadOffsetMetres")] = "头顶额外抬高（米）",
        [KeyOf(ModuleKillFeed, "EnemyBar", "ScreenAnchorFraction")] = "屏幕锚点高度比例",
        [KeyOf(ModuleKillFeed, "EnemyBar", "VerticalOffset")] = "血条垂直像素偏移",
        [KeyOf(ModuleKillFeed, "EnemyBar", "MinScreenFraction")] = "允许区域顶边比例",
        [KeyOf(ModuleKillFeed, "EnemyBar", "MaxScreenFraction")] = "允许区域底边比例",
        [KeyOf(ModuleKillFeed, "EnemyBar", "BarWidth")] = "血条长度",
        [KeyOf(ModuleKillFeed, "EnemyBar", "BarHeight")] = "血条厚度",
        [KeyOf(ModuleKillFeed, "EnemyBar", "Opacity")] = "血条不透明度",
        [KeyOf(ModuleKillFeed, "EnemyBar", "ShowName")] = "显示敌人名称",
        [KeyOf(ModuleKillFeed, "EnemyBar", "ShowNumbers")] = "显示血量数值",
        [KeyOf(ModuleKillFeed, "EnemyBar", "NumberSize")] = "标签字号",
        [KeyOf(ModuleKillFeed, "EnemyBar", "YellowThresholdPercent")] = "黄色阈值（百分比）",
        [KeyOf(ModuleKillFeed, "EnemyBar", "RedThresholdPercent")] = "红色阈值（百分比）",
        [KeyOf(ModuleKillFeed, "EnemyBar", "ShowWeakspotPart")] = "显示弱点部位标签",
        [KeyOf(ModuleKillFeed, "EnemyBar", "ShowStaggerLine")] = "显示硬直阈值行",
        [KeyOf(ModuleKillFeed, "EnemyBar", "NameColor")] = "名称颜色",
        [KeyOf(ModuleKillFeed, "EnemyBar", "WeakspotColor")] = "弱点部位颜色",
        [KeyOf(ModuleKillFeed, "EnemyBar", "HealthTextColor")] = "血量数值颜色",
        [KeyOf(ModuleKillFeed, "EnemyBar", "FillColor")] = "生命填充颜色",
        [KeyOf(ModuleKillFeed, "EnemyBar", "FillYellowColor")] = "黄色生命填充颜色",
        [KeyOf(ModuleKillFeed, "EnemyBar", "FillRedColor")] = "红色生命填充颜色",
        [KeyOf(ModuleKillFeed, "EnemyBar", "GhostColor")] = "掉血残影颜色",
        [KeyOf(ModuleKillFeed, "EnemyBar", "TrackColor")] = "空血槽颜色",
        [KeyOf(ModuleKillFeed, "EnemyBar", "BorderColor")] = "血条边框颜色",
        [KeyOf(ModuleKillFeed, "EnemyBar", "LogFocus")] = "输出焦点诊断日志",
        [KeyOf(ModuleKillFeed, "EnemyBar", "FocusOutlineEnabled")] = "焦点血条描边",
        [KeyOf(ModuleKillFeed, "HitSound", "Enabled")] = "启用命中与击杀音效",
        [KeyOf(ModuleKillFeed, "HitSound", "Volume")] = "音效主音量（旧键）",
        [KeyOf(ModuleKillFeed, "HitSound", "Style")] = "音效风格",
        [KeyOf(ModuleKillFeed, "HitSound", "MinIntervalSeconds")] = "音效最小间隔（秒）",
        [KeyOf(ModuleKillFeed, "HitSound", "MuteVanillaIndicator")] = "静音原版命中提示",
        [KeyOf(ModuleKillFeed, "HitSound", "HitEnabled")] = "命中音开关",
        [KeyOf(ModuleKillFeed, "HitSound", "KillEnabled")] = "击杀音开关",
        [KeyOf(ModuleKillFeed, "HitSound", "HitVolume")] = "命中音音量",
        [KeyOf(ModuleKillFeed, "HitSound", "KillVolume")] = "击杀音音量",
        [KeyOf(ModuleKillFeed, "TeammateMark", "Enabled")] = "启用倒地队友标记",
        [KeyOf(ModuleKillFeed, "TeammateMark", "Icon")] = "随包标记图标",
        [KeyOf(ModuleKillFeed, "TeammateMark", "CustomIconPath")] = "自定义标记图标路径",
        [KeyOf(ModuleKillFeed, "TeammateMark", "RefDistanceMetres")] = "基准距离（米）",
        [KeyOf(ModuleKillFeed, "TeammateMark", "MinPixels")] = "最小边长（像素）",
        [KeyOf(ModuleKillFeed, "TeammateMark", "MaxPixels")] = "最大边长（像素）",
        [KeyOf(ModuleKillFeed, "TeammateMark", "MaxDistanceMetres")] = "最远显示距离（米）",
        [KeyOf(ModuleKillFeed, "TeammateMark", "HeadClearanceMetres")] = "头顶额外间距（米）",
        [KeyOf(ModuleKillFeed, "TeammateMark", "HideDuringEMP")] = "EMP 期间隐藏",
        [KeyOf(ModuleKillFeed, "TeammateMark", "LogMarks")] = "输出标记诊断日志",
        [KeyOf(ModuleKillFeed, "DamageFx", "PrismaticEnabled")] = "启用棱彩外观",
        [KeyOf(ModuleKillFeed, "DamageFx", "PrismaticThreshold")] = "棱彩触发阈值",
        [KeyOf(ModuleKillFeed, "DamageFx", "TiersEnabled")] = "启用品阶色",
        [KeyOf(ModuleKillFeed, "DamageFx", "WhiteThreshold")] = "白档阈值",
        [KeyOf(ModuleKillFeed, "DamageFx", "SilverThreshold")] = "银档阈值",
        [KeyOf(ModuleKillFeed, "DamageFx", "GoldThreshold")] = "金档阈值",
        [KeyOf(ModuleKillFeed, "DamageFx", "DiamondThreshold")] = "钻档阈值",
        [KeyOf(ModuleKillFeed, "KillIcon", "HeavyHealthThreshold")] = "重型击杀图标血量线",
        [KeyOf(ModuleKillFeed, "KillIcon", "MinorHealthThreshold")] = "小怪击杀血量线",
        [KeyOf(ModuleKillFeed, "KillIcon", "Display")] = "旧版显示方式",
        [KeyOf(ModuleKillFeed, "KillIcon", "HeadEnabled")] = "启用头顶击杀图标",
        [KeyOf(ModuleKillFeed, "KillIcon", "Opacity")] = "头顶图标不透明度",
        [KeyOf(ModuleKillFeed, "KillIcon", "ViewMode")] = "视图迁移状态（内部）",
        [KeyOf(ModuleKillFeed, "KillIcon", "HeadLifetime")] = "头顶图标显示时长（秒）",
        [KeyOf(ModuleKillFeed, "KillIcon", "HeadMaxIcons")] = "头顶图标上限",
        [KeyOf(ModuleKillFeed, "KillIcon", "HeadGapMetres")] = "头顶图标额外间距（米）",
        [KeyOf(ModuleKillFeed, "KillIcon", "FlyerColor")] = "飞行翼形标记颜色",
        [KeyOf(ModuleKillFeed, "KillIcon", "ArmorFlyerColor")] = "装甲飞行徽记颜色",
        [KeyOf(ModuleKillFeed, "HitMarker", "Enabled")] = "启用命中与击杀标记",
        [KeyOf(ModuleKillFeed, "HitMarker", "HitEnabled")] = "命中标记开关",
        [KeyOf(ModuleKillFeed, "HitMarker", "KillEnabled")] = "击杀标记开关",
        [KeyOf(ModuleKillFeed, "HitMarker", "HitAnimation")] = "命中动效",
        [KeyOf(ModuleKillFeed, "HitMarker", "KillAnimation")] = "击杀动效",
        [KeyOf(ModuleKillFeed, "HitMarker", "Size")] = "标记线条尺寸",
        [KeyOf(ModuleKillFeed, "HitMarker", "ColorNormal")] = "普通命中颜色",
        [KeyOf(ModuleKillFeed, "HitMarker", "ColorWeakspot")] = "弱点命中颜色",
        [KeyOf(ModuleKillFeed, "HitMarker", "ColorArmor")] = "护甲命中颜色",
        [KeyOf(ModuleKillFeed, "HitMarker", "ColorKill")] = "击杀命中颜色",
    });

    // CombatPanel / KillFeed 字符串配置的已知可选值（仅展示，不改配置文件里的原始值）。
    private static readonly Dictionary<string, string> ModuleKeyOptions = BuildDictionary(new()
    {
        [KeyOf(ModuleCombatPanel, "Language", "zh")] = "中文",
        [KeyOf(ModuleCombatPanel, "Language", "en")] = "英文",
        [KeyOf(ModuleCombatPanel, "Language", "zh-CN")] = "中文",
        [KeyOf(ModuleCombatPanel, "Language", "cn")] = "中文",
        [KeyOf(ModuleCombatPanel, "Language", "English")] = "英文",
        [KeyOf(ModuleCombatPanel, "Density", "compact")] = "紧凑",
        [KeyOf(ModuleCombatPanel, "Density", "normal")] = "标准",
        [KeyOf(ModuleCombatPanel, "Density", "spacious")] = "宽松",

        [KeyOf(ModuleKillFeed, "Language", "zh")] = "中文",
        [KeyOf(ModuleKillFeed, "Language", "en")] = "英文",
        [KeyOf(ModuleKillFeed, "Anchor", "Head")] = "跟随头顶",
        [KeyOf(ModuleKillFeed, "Anchor", "Screen")] = "固定屏幕高度",
        [KeyOf(ModuleKillFeed, "Style", "BF1")] = "BF1 音效风格",
        [KeyOf(ModuleKillFeed, "Style", "BF5")] = "BF5 音效风格",
        [KeyOf(ModuleKillFeed, "Style", "BF6")] = "BF6 音效风格",
        [KeyOf(ModuleKillFeed, "Icon", "Cai")] = "菜",
        [KeyOf(ModuleKillFeed, "Icon", "Ruo")] = "鶸",
        [KeyOf(ModuleKillFeed, "Icon", "Si")] = "死",
        [KeyOf(ModuleKillFeed, "Icon", "Sha")] = "殺",
        [KeyOf(ModuleKillFeed, "HitAnimation", "A")] = "外扩",
        [KeyOf(ModuleKillFeed, "HitAnimation", "B")] = "回弹",
        [KeyOf(ModuleKillFeed, "KillAnimation", "A")] = "外扩",
        [KeyOf(ModuleKillFeed, "KillAnimation", "B")] = "回弹",
        [KeyOf(ModuleKillFeed, "Display", "Head")] = "仅头顶图标",
        [KeyOf(ModuleKillFeed, "Display", "Card")] = "仅击杀卡片",
        [KeyOf(ModuleKillFeed, "Display", "Cards")] = "仅击杀卡片",
        [KeyOf(ModuleKillFeed, "ViewMode", "Legacy:Head")] = "旧版：头顶图标",
        [KeyOf(ModuleKillFeed, "ViewMode", "Legacy:Card")] = "旧版：击杀卡片",
        [KeyOf(ModuleKillFeed, "ViewMode", "Explicit")] = "显式开关",
    });

    // ---------- 说明 ----------

    // 旧英文说明（或旧键）对应的中文说明。仅在传入文本不含中文时使用。
    private static readonly Dictionary<string, string> ModuleSectionDescriptions = BuildDictionary(new()
    {
        // CyberScouts 0.1.10 旧英文说明 -> 内置版中文说明。
        [KeyOf(ModuleCyberScouts, "General", "Enabled")] = "触须配色与发光开关（不是模组总开关）；关闭后恢复游戏原色并清除状态。",
        [KeyOf(ModuleCyberScouts, "Glow", "Enabled")] = "通过渲染器属性块写入自发光颜色。",
        [KeyOf(ModuleCyberScouts, "Animation", "GradientEnabled")] = "在调色板颜色之间平滑过渡。",
        [KeyOf(ModuleCyberScouts, "Animation", "BreathEnabled")] = "让颜色亮度随时间脉动。",
        [KeyOf(ModuleCyberScouts, "Colors", "Palette")] = "用逗号或换行分隔的 #RRGGBB 或 #RRGGBBAA 颜色列表；可自由增删改。",
        [KeyOf(ModuleCyberScouts, "Colors", "Order")] = "调色板顺序：固定=按列表顺序循环；随机=随机选择（旧版英文 Fixed/Random 仍兼容）。",
        [KeyOf(ModuleCyberScouts, "Animation", "IntervalMode")] = "换色间隔模式：固定=固定间隔；随机=随机间隔（旧版英文 Fixed/Random 仍兼容）。",
        [KeyOf(ModuleCyberScouts, "Animation", "FixedIntervalSeconds")] = "换色间隔模式为 固定 时两次换色的秒数（0.05 到 3600）。",
        [KeyOf(ModuleCyberScouts, "Animation", "RandomIntervalMinSeconds")] = "随机换色间隔的最小秒数（0.05 到 3600）。",
        [KeyOf(ModuleCyberScouts, "Animation", "RandomIntervalMaxSeconds")] = "随机换色间隔的最大秒数（0.05 到 3600）；小于最小值时自动交换。",
        [KeyOf(ModuleCyberScouts, "Animation", "GradientDurationSeconds")] = "颜色渐变持续时间秒数（0 到 3600）；不超过所选换色间隔。",
        [KeyOf(ModuleCyberScouts, "Animation", "BreathPeriodSeconds")] = "亮度呼吸一个周期的秒数（0.1 到 3600）。",
        [KeyOf(ModuleCyberScouts, "Animation", "BreathMinIntensity")] = "呼吸周期最暗处的亮度倍率（0 到 16）。",
        [KeyOf(ModuleCyberScouts, "Animation", "BreathMaxIntensity")] = "呼吸周期最亮处的亮度倍率（0 到 16）；小于最暗值时自动交换。",
        [KeyOf(ModuleCyberScouts, "Glow", "Intensity")] = "自发光 RGB 倍率（0 到 32）；需要支持发光的触须着色器与游戏泛光后处理。",
        [KeyOf(ModuleCyberScouts, "Performance", "UpdateHz")] = "触须更新限频（0 到 240；0 表示每次游戏调用都更新）。",
        [KeyOf(ModuleCyberScouts, "Performance", "RendererRefreshSeconds")] = "重复搜索触须渲染器的间隔秒数（0 到 60；0 表示每次更新都搜索）。",
        [KeyOf(ModuleCyberScouts, "Performance", "StaleScoutSeconds")] = "超过多少秒未更新的侦察兵会被恢复颜色、发光与替换的着色器并清除状态（0.5 到 600）。",
        [KeyOf(ModuleCyberScouts, "Performance", "WriteEpsilon")] = "写入渲染器自发光前所需的最小颜色变化量（0 到 1）。",
        [KeyOf(ModuleCyberScouts, "Performance", "LogStats")] = "记录有上限的触须更新耗时统计（调用次数、平均/最大毫秒、写入数、缓存命中）。",
        [KeyOf(ModuleCyberScouts, "Performance", "LogStatsIntervalSeconds")] = "两次统计日志摘要之间的秒数（5 到 3600）。",
        [KeyOf(ModuleCyberScouts, "Glow", "EmissivePath")] = "发光路径：自动=材质有发光属性用属性块，否则替换着色器；属性块=仅属性块；替换着色器=替换着色器；关闭=关闭（旧版英文 Auto/PropertyBlock/ShaderSwap/Off 仍兼容）。",
        [KeyOf(ModuleCyberScouts, "Glow", "EmissiveShader")] = "替换着色器路径使用的自发光着色器名；留空依次尝试 HDRP/Lit、HDRP/Unlit、Standard。",
        [KeyOf(ModuleCyberScouts, "Glow", "MaxMaterialSwaps")] = "每局游戏中替换自发光着色器的硬上限（1 到 1024）。",
        [KeyOf(ModuleCyberScouts, "Diagnostics", "DumpShaderInfo")] = "发光无法应用时，记录一次触须材质的着色器名与属性列表。",
        [KeyOf(ModuleCyberScouts, "Diagnostics", "LogTendrilAnchors")] = "每根触须最多记录一行有界日志：标识、状态、源/当前/目标位置、绑定渲染器、着色器、路径与跳过原因。",

        // RandomLevel 旧版说明 -> 内置版中文说明。
        [KeyOf(ModuleRandomLevel, "General", "ButtonLabel")] = "所有入口共用的按钮文字。修改后立即生效。",
        [KeyOf(ModuleRandomLevel, "General", "SettingsButtonEnabled")] = "已废弃：1.0.3 起删除设置页入口，此键仅为了兼容旧配置文件而保留，任何取值都不会再生成按钮，也不会与「模组设置」入口重叠。",
        [KeyOf(ModuleRandomLevel, "General", "RundownSelectButtonEnabled")] = "是否注入“选择行动”页面（行动页）“选择行动”按钮正上方一行的入口。修改后立即生效。",
        [KeyOf(ModuleRandomLevel, "General", "RundownMatchmakeButtonEnabled")] = "是否注入“选择行动”界面里匹配行（MATCHMAKE DISABLED）正上方一行的入口。修改后立即生效。",
        [KeyOf(ModuleRandomLevel, "General", "LobbyButtonEnabled")] = "是否注入大厅页（“准备好笼梯投放”右侧）的入口。修改后立即生效。",
        [KeyOf(ModuleRandomLevel, "General", "AutoCreateLobby")] = "地图页按下入口后，选中关卡就调用游戏自己的建房按钮（“创建大厅”），不必再手动点一次。关闭后只选中关卡，回执“已选择（未创建大厅）”，建房仍由玩家自己按游戏按钮。修改后立即生效。",
        [KeyOf(ModuleRandomLevel, "Pool", "Tiers")] = "允许抽到的层级，字母 A-E 的任意组合；留空等同 ABCDE。",
        [KeyOf(ModuleRandomLevel, "Pool", "Scope")] = "抽取范围。当前分区=只在当前分区内随机（地图/大厅只认当前分区；选择分区页尚未选定时用上次可信分区，冷启动则先挑一个有合法候选的可用分区，再在其中抽关）。全部分区=合并全部可用分区的池子。旧值 Single/All 仍按当前分区/全部分区识别。修改后立即生效。",
        [KeyOf(ModuleRandomLevel, "Pool", "IncludeLocked")] = "是否把尚未解锁的关卡也放进抽取池。默认关闭（只抽可玩关卡）。标记为 HideOnLocked 的关卡永远不抽。",
        [KeyOf(ModuleRandomLevel, "Pool", "IncludeSinglePlayer")] = "大厅内是否把单人专用关卡放进抽取池。默认关闭。",
        [KeyOf(ModuleRandomLevel, "Bag", "AvoidRecent")] = "洗牌袋换新一圈时，避开最近已生效的 N 个关卡，避免刚打完又抽到同一关。0 表示只保证一圈内不重复。",
        [KeyOf(ModuleRandomLevel, "Bag", "PersistHistory")] = "把已生效的关卡历史写到全局配置目录的 RandomLevel.history.txt，重启游戏后仍然不会马上重复。",
        [KeyOf(ModuleRandomLevel, "Bag", "HistoryCapacity")] = "历史记录上限（条）。修改后立即生效。",

        // ConflictModList 1.1.15 旧说明。
        [KeyOf(ModuleConflict, "Display", "ShowMatchingMods")] = "默认隐藏全队已加载且版本一致的模组。开启后，在版本差异表末尾单独显示这些模组。此项只影响本机显示，不影响互报与网络状态。",
    });

    // ---------- 选项 ----------

    private static readonly Dictionary<string, string> GenericOptions = BuildDictionary(new()
    {
        ["zh_CN"] = "简体中文",
        ["en_US"] = "英语",
        // CyberScouts / 旧版枚举。
        ["Fixed"] = "固定",
        ["Random"] = "随机",
        ["Auto"] = "自动",
        ["PropertyBlock"] = "属性块",
        ["ShaderSwap"] = "替换着色器",
        ["Off"] = "关闭",
        ["Motes"] = "光粒",
        ["Tracer"] = "曳光",

        // RandomLevel PoolScope：Single = 当前行动区域，All = 所有可用行动区域。
        ["Single"] = "当前行动区域",
        ["All"] = "所有可用行动区域",

        // CustomLobbyCode 菜单状态。
        ["Normal"] = "常态",
        ["Singleplayer"] = "单人初始化",
        ["Abort"] = "匹配中断",
        ["Aborting"] = "中断中",
        ["WaitingPrisoners"] = "等待囚犯",
        ["WaitingHost"] = "等待厅主",
        ["Restarting"] = "重开中",

        // ConflictModList 单元格状态。
        ["Highest"] = "最高版本",
        ["Lower"] = "较低版本",
        ["UnknownVersion"] = "版本未知",
        ["NotReported"] = "未报告",
        ["NotSynced"] = "未同步",
    });

    /// <summary>显示章节名。已有中文原样保留；旧英文章节映射为中文；未知值原样保留。</summary>
    public static string Section(string moduleId, string section)
    {
        if (string.IsNullOrWhiteSpace(section)) return string.Empty;
        if (ContainsCjk(section)) return section;
        var trimmed = section.Trim();

        var moduleTable = SectionsFor(moduleId);
        if (moduleTable != null && moduleTable.TryGetValue(trimmed, out var moduleValue)) return moduleValue;
        if (GenericSections.TryGetValue(trimmed, out var genericValue)) return genericValue;
        return section;
    }

    /// <summary>显示设置键名。已有中文原样保留；旧英文键映射为中文；未知值原样保留。</summary>
    public static string Key(string moduleId, string section, string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return string.Empty;
        if (ContainsCjk(key)) return key;
        var trimmedKey = key.Trim();
        var trimmedSection = section == null ? string.Empty : section.Trim();

        // 1. 模块 + 章节 + 键（处理同名键的语义差异）。
        if (ModuleSectionKeys.TryGetValue(KeyOf(moduleId, trimmedSection, trimmedKey), out var exact)) return exact;

        // 2. CustomLobbyCode 旧 [Menu] 槽位键：<槽位>[.<状态>].Label/.Hint。
        if (IsModule(moduleId, ModuleLobbyCode) && TryTranslateLobbyMenuKey(trimmedKey, out var menuKey)) return menuKey;

        // 3. GlowStickOnBodyRestored 旧英文键。
        if (IsModule(moduleId, ModuleGlowStick) && GlowStickKeys.TryGetValue(trimmedKey, out var glowKey)) return glowKey;

        // 4. 模块专属键表（CombatPanel / KillFeed 的章节+键）。
        if (IsModule(moduleId, ModuleCombatPanel) && CombatPanelKeys.TryGetValue(KeyOf(ModuleCombatPanel, trimmedSection, trimmedKey), out var combatPanelKey)) return combatPanelKey;
        if (IsModule(moduleId, ModuleKillFeed) && KillFeedKeys.TryGetValue(KeyOf(ModuleKillFeed, trimmedSection, trimmedKey), out var killFeedKey)) return killFeedKey;

        // 5. 通用旧键。
        if (GenericKeys.TryGetValue(trimmedKey, out var generic)) return generic;
        return key;
    }

    /// <summary>
    /// 显示配置说明。已有中文说明原样保留（含其中嵌入的格式变量与技术词）；
    /// 已知旧英文说明按键映射为中文；未知文本原样返回，不擅自改写。
    /// </summary>
    public static string Description(string moduleId, string section, string key, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        if (ContainsCjk(text)) return text;

        var trimmedSection = section == null ? string.Empty : section.Trim();
        var trimmedKey = key == null ? string.Empty : key.Trim();
        if (ModuleSectionDescriptions.TryGetValue(KeyOf(moduleId, trimmedSection, trimmedKey), out var chinese)) return chinese;

        // 旧键可能是中文新键的别名；允许只按章节+键查（不区分大小写）。
        if (ModuleSectionDescriptions.TryGetValue(KeyOf(moduleId, string.Empty, trimmedKey), out chinese)) return chinese;

        return text;
    }

    /// <summary>
    /// 显示枚举/选项值。已有中文原样保留；旧英文值映射为中文；用户自定义值、热键、品牌、
    /// 颜色值、模板与格式变量原样返回。
    /// </summary>
    public static string Option(string moduleId, string key, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        if (ContainsCjk(value)) return value;

        var trimmed = value.Trim();

        // RandomLevel 抽取范围：Single=当前行动区域，All=所有可用行动区域（键含“范围”或旧键 Scope）。
        var keyName = key == null ? string.Empty : key.Trim();
        if (IsScopeKey(keyName) || (IsModule(moduleId, ModuleRandomLevel) && IsScopeSection(moduleId, keyName)))
        {
            if (string.Equals(trimmed, "Single", StringComparison.OrdinalIgnoreCase)) return "当前行动区域";
            if (string.Equals(trimmed, "All", StringComparison.OrdinalIgnoreCase)) return "所有可用行动区域";
        }

        // CombatPanel / KillFeed 已知字符串可选值（按 模块+键+值 精确匹配，仅改展示）。
        if (IsModule(moduleId, ModuleCombatPanel) && ModuleKeyOptions.TryGetValue(KeyOf(ModuleCombatPanel, keyName, trimmed), out var panelOption)) return panelOption;
        if (IsModule(moduleId, ModuleKillFeed) && ModuleKeyOptions.TryGetValue(KeyOf(ModuleKillFeed, keyName, trimmed), out var killFeedOption)) return killFeedOption;

        if (GenericOptions.TryGetValue(trimmed, out var chinese)) return chinese;
        return value;
    }

    // ---------- 内部工具 ----------

    private static bool IsModule(string? moduleId, string expected)
        => !string.IsNullOrEmpty(moduleId) && string.Equals(moduleId!.Trim(), expected, StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, string>? SectionsFor(string? moduleId)
    {
        if (IsModule(moduleId, ModuleRandomLevel)) return RandomLevelSections;
        if (IsModule(moduleId, ModuleCyberScouts)) return CyberScoutsSections;
        if (IsModule(moduleId, ModuleConflict)) return ConflictSections;
        if (IsModule(moduleId, ModuleLobbyCode)) return LobbyCodeSections;
        if (IsModule(moduleId, ModuleCombatPanel)) return CombatPanelSections;
        if (IsModule(moduleId, ModuleKillFeed)) return KillFeedSections;
        return null;
    }

    private static bool IsScopeKey(string key)
        => string.Equals(key, "范围", StringComparison.OrdinalIgnoreCase)
           || string.Equals(key, "Scope", StringComparison.OrdinalIgnoreCase);

    private static bool IsScopeSection(string moduleId, string key)
        => IsModule(moduleId, ModuleRandomLevel)
           && (string.Equals(key, "范围", StringComparison.OrdinalIgnoreCase)
               || string.Equals(key, "Scope", StringComparison.OrdinalIgnoreCase));

    private static bool TryTranslateLobbyMenuKey(string key, out string translated)
    {
        translated = string.Empty;
        var lastDot = key.LastIndexOf('.');
        if (lastDot <= 0) return false;
        var channel = key.Substring(lastDot);
        string chineseChannel;
        if (string.Equals(channel, ".Label", StringComparison.OrdinalIgnoreCase)) chineseChannel = ".文字";
        else if (string.Equals(channel, ".Hint", StringComparison.OrdinalIgnoreCase)) chineseChannel = ".提示";
        else return false;

        var head = key.Substring(0, lastDot);
        if (LobbyCodeSlots.TryGetValue(head, out var slot))
        {
            translated = slot + chineseChannel;
            return true;
        }

        var stateDot = head.LastIndexOf('.');
        if (stateDot > 0)
        {
            var slotPart = head.Substring(0, stateDot);
            var statePart = head.Substring(stateDot + 1);
            if (LobbyCodeSlots.TryGetValue(slotPart, out slot) && LobbyCodeStates.TryGetValue(statePart, out var state))
            {
                translated = slot + "." + state + chineseChannel;
                return true;
            }
        }

        return false;
    }

    private static bool ContainsCjk(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var c in text!)
        {
            if (c >= '\u4E00' && c <= '\u9FFF') return true;
            if (c >= '\u3400' && c <= '\u4DBF') return true;
        }
        return false;
    }

    private static string KeyOf(string? moduleId, string? section, string? key)
        => (moduleId ?? string.Empty).Trim() + "\u0001" + (section ?? string.Empty).Trim() + "\u0001" + (key ?? string.Empty).Trim();

    private static Dictionary<string, string> BuildDictionary(Dictionary<string, string> source)
    {
        var result = new Dictionary<string, string>(source.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in source) result[pair.Key] = pair.Value;
        return result;
    }
}
