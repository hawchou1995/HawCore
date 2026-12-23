using System;
using System.Collections.Generic;

namespace HawCore.SettingsUI;

/// <summary>
/// 没有 BepInEx AcceptableValueList 元数据、但真实配置绑定与解析器已确认是封闭取值集合的项。
/// 只按 module/section/key 精确匹配；模板、路径、颜色、组合键、任意文本和未知旧值都不在这里，
/// 也不从翻译词表反推合法值。所有选项都提交原始字符串值（原类型由字段 SettingType 保持）。
/// </summary>
internal static class SettingsUiFixedOptions
{
    private const string KeySeparator = "\u0001";
    private const string ModeSuffix = "·模式";

    private static readonly Dictionary<string, SettingsUiOption[]> Choices = BuildChoices();
    private static readonly Dictionary<string, string> Labels = BuildLabels();
    private static readonly SettingsUiOption[] ModeOptions =
    {
        new("Press", "按下"),
        new("Release", "抬起"),
        new("Tap", "短按"),
        new("Hold", "长按"),
        new("Double", "双击"),
    };

    // NativeSpectator 1.1.1 的 ForgeUI/ForgeReplay 按键镜像：每个动作注册时声明允许的触发模式。
    // 当前源码（ForgeUI/UIKitMod.AddKeyAction 默认 KeyModes.All）全部动作都是全部五种；
    // 表按动作分别保存允许集合，只输出该动作允许的选项。未知动作或非“·模式”键保持可自由输入。
    private static readonly string[] AllModes = { "Press", "Release", "Tap", "Hold", "Double" };
    private static readonly Dictionary<string, string[]> NativeActionModes = BuildNativeActionModes();

    private static Dictionary<string, SettingsUiOption[]> BuildChoices()
    {
        var map = new Dictionary<string, SettingsUiOption[]>(StringComparer.OrdinalIgnoreCase);

        Add(map, "CombatPanel", "General", "Language",
            ("zh", "中文"),
            ("en", "英文"));
        Add(map, "CombatPanel", "General", "Density",
            ("compact", "紧凑"),
            ("normal", "标准"),
            ("spacious", "宽松"));

        Add(map, "KillFeed", "General", "Language",
            ("zh", "中文"),
            ("en", "英文"));
        Add(map, "KillFeed", "EnemyBar", "Anchor",
            ("Head", "跟随头顶"),
            ("Screen", "固定屏幕高度"));
        Add(map, "KillFeed", "HitSound", "Style",
            ("BF1", "BF1 音效风格"),
            ("BF5", "BF5 音效风格"),
            ("BF6", "BF6 音效风格"));
        Add(map, "KillFeed", "HitMarker", "HitAnimation",
            ("A", "外扩"),
            ("B", "回弹"));
        Add(map, "KillFeed", "HitMarker", "KillAnimation",
            ("A", "外扩"),
            ("B", "回弹"));
        Add(map, "KillFeed", "TeammateMark", "Icon",
            ("Cai", "菜"),
            ("Ruo", "鶸"),
            ("Si", "死"),
            ("Sha", "殺"));
        Add(map, "KillFeed", "KillIcon", "Display",
            ("Head", "仅头顶图标"),
            ("Card", "仅击杀卡片"));

        Add(map, "ClickFix", "点击修复", "菜单确认模式",
            ("原版", "原版"),
            ("单击", "单击"),
            ("短按", "短按"));
        Add(map, "ClickFix", "点击修复", "文字跳过模式",
            ("原版", "原版"),
            ("单击", "单击"),
            ("短按", "短按"));

        Add(map, "GlowStickOnBodyRestored", "彩虹变色", "变色风格",
            ("平滑色相环", "平滑色相环"),
            ("随机艳色过渡", "随机艳色过渡"),
            ("自定义色组", "自定义色组"));

        Add(map, "CyberScouts", "配色", "颜色顺序",
            ("固定", "固定"),
            ("随机", "随机"));
        Add(map, "CyberScouts", "动画", "换色间隔模式",
            ("固定", "固定"),
            ("随机", "随机"));
        Add(map, "CyberScouts", "发光", "发光方式",
            ("自动", "自动"),
            ("属性块", "属性块"),
            ("替换着色器", "替换着色器"),
            ("关闭", "关闭"));
        Add(map, "CyberScouts", "性能", "多侦察者刷新预算",
            ("自适应", "自适应"),
            ("关闭", "关闭"));

        return map;
    }

    private static Dictionary<string, string> BuildLabels()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        AddLabel(map, "EquipmentTimers", "通用", "就绪提示音收听范围", "LocalOnly", "仅本地");
        AddLabel(map, "EquipmentTimers", "通用", "就绪提示音收听范围", "Everyone", "所有人");
        AddLabel(map, "EquipmentTimers", "通用", "警报门呼叫收听范围", "LocalOnly", "仅本地");
        AddLabel(map, "EquipmentTimers", "通用", "警报门呼叫收听范围", "Everyone", "所有人");
        AddLabel(map, "EquipmentTimers", "通用", "就绪提示音事件", "IMPLANTREADY", "就绪提示音（IMPLANTREADY）");
        AddLabel(map, "EquipmentTimers", "通用", "就绪提示音事件", "IMPLANTREADYSMALL", "轻量就绪提示音（IMPLANTREADYSMALL）");
        AddLabel(map, "EquipmentTimers", "通用", "就绪提示音事件", "HUD_SCAN_COMPLETE_INDICATION", "扫描完成提示音（HUD_SCAN_COMPLETE_INDICATION）");
        AddLabel(map, "EquipmentTimers", "通用", "就绪提示音事件", "BUTTONGENERICBLIPACTIVATED", "按钮激活提示音（BUTTONGENERICBLIPACTIVATED）");
        AddLabel(map, "EquipmentTimers", "通用", "就绪提示音事件", "BUTTONGENERICBLIPONE", "按钮单次提示音（BUTTONGENERICBLIPONE）");
        AddLabel(map, "EquipmentTimers", "通用", "就绪提示音事件", "None", "关闭（None）");

        return map;
    }

    private static Dictionary<string, string[]> BuildNativeActionModes()
    {
        var map = new Dictionary<string, string[]>(StringComparer.Ordinal);

        // 核心确认/取消（ForgeUI/ConfirmDialogs.cs）与回放按键（ForgeReplay/ReplayKeys.cs）。
        // 每个动作同时登记中文显示名与 HawKeyPolicy 在非中文界面使用的 fallback 名。
        AddNative(map, ("确认", "Confirm"));
        AddNative(map, ("取消", "Cancel"));
        AddNative(map, ("下一种镜头（鼠标）", "CameraNext"));
        AddNative(map, ("下一种镜头", "CameraNextKey"));
        AddNative(map, ("下一位队员（鼠标）", "PlayerNext"));
        AddNative(map, ("上一位队员（鼠标）", "PlayerPrevious"));
        AddNative(map, ("上一位队员", "PlayerPreviousKey"));
        AddNative(map, ("下一位队员", "PlayerNextKey"));
        AddNative(map, ("看 1 号", "Watch1"));
        AddNative(map, ("看 2 号", "Watch2"));
        AddNative(map, ("看 3 号", "Watch3"));
        AddNative(map, ("看 4 号", "Watch4"));
        AddNative(map, ("自动导播", "Auto"));
        AddNative(map, ("自由镜头", "Free"));
        AddNative(map, ("俯视", "Above"));
        AddNative(map, ("重置镜头", "Reset"));
        AddNative(map, ("播放 / 暂停", "Play"));
        AddNative(map, ("后退 5 秒", "Back"));
        AddNative(map, ("前进 5 秒", "Forward"));
        AddNative(map, ("倒退", "Rewind"));
        AddNative(map, ("快进", "FastForward"));
        AddNative(map, ("关闭 / 退出回放", "Close"));
        AddNative(map, ("上个事件", "PreviousMark"));
        AddNative(map, ("下个事件", "NextMark"));
        AddNative(map, ("上个事件（鼠标）", "MarkBack"));
        AddNative(map, ("下个事件（鼠标）", "MarkForward"));
        AddNative(map, ("加速", "Faster"));
        AddNative(map, ("减速", "Slower"));
        AddNative(map, ("后退一帧", "FrameBack"));
        AddNative(map, ("前进一帧", "FrameForward"));
        AddNative(map, ("跳到开头", "ToStart"));
        AddNative(map, ("跳到结尾", "ToEnd"));
        AddNative(map, ("记分板", "Scores"));
        AddNative(map, ("聊天记录", "Chat"));
        AddNative(map, ("按键说明", "Help"));
        AddNative(map, ("隐藏界面", "HideUi"));
        AddNative(map, ("上升", "Rise"));
        AddNative(map, ("下降", "Sink"));
        AddNative(map, ("加速飞行", "Fast"));
        AddNative(map, ("看敌人", "Enemy"));
        AddNative(map, ("添加镜头点", "PathMark"));
        AddNative(map, ("清空镜头路径", "PathClear"));
        AddNative(map, ("播放镜头路径", "PathPlay"));

        return map;
    }

    private static void Add(Dictionary<string, SettingsUiOption[]> map,
        string module, string section, string key, params (string Value, string Label)[] options)
    {
        var list = new SettingsUiOption[options.Length];
        for (var i = 0; i < options.Length; i++)
        {
            list[i] = new SettingsUiOption(options[i].Value, options[i].Label);
        }
        map[ChoiceKey(module, section, key)] = list;
    }

    private static void AddLabel(Dictionary<string, string> map,
        string module, string section, string key, string value, string label)
    {
        map[OptionKey(module, section, key, value)] = label;
    }

    private static void AddNative(Dictionary<string, string[]> map, (string Label, string Fallback) names)
    {
        map[names.Label] = AllModes;
        map[names.Fallback] = AllModes;
    }

    internal static bool TryGetOptions(string? moduleId, string? section, string? key, out IReadOnlyList<SettingsUiOption> options)
    {
        options = Array.Empty<SettingsUiOption>();
        if (string.IsNullOrEmpty(moduleId) || string.IsNullOrEmpty(section) || string.IsNullOrEmpty(key))
        {
            return false;
        }

        if (Choices.TryGetValue(ChoiceKey(moduleId!, section!, key!), out var fixedOptions))
        {
            options = fixedOptions;
            return true;
        }

        if (string.Equals(moduleId, "NativeSpectator", StringComparison.OrdinalIgnoreCase)
            && string.Equals(section, "按键绑定", StringComparison.Ordinal)
            && key!.EndsWith(ModeSuffix, StringComparison.Ordinal))
        {
            var label = key.Substring(0, key.Length - ModeSuffix.Length);
            if (label.Length > 0 && NativeActionModes.TryGetValue(label, out var allowed))
            {
                var list = new List<SettingsUiOption>(allowed.Length);
                for (var i = 0; i < ModeOptions.Length; i++)
                {
                    var option = ModeOptions[i];
                    if (Array.IndexOf(allowed, option.Value) >= 0)
                    {
                        list.Add(option);
                    }
                }
                if (list.Count > 0)
                {
                    options = list;
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>元数据 AcceptableValueList 的显示名：按 module/section/key/value 精确匹配的中文名。</summary>
    internal static bool TryGetLabel(string? moduleId, string? section, string? key, string value, out string label)
    {
        label = string.Empty;
        if (string.IsNullOrEmpty(moduleId) || string.IsNullOrEmpty(section) || string.IsNullOrEmpty(key)) return false;
        if (Choices.TryGetValue(ChoiceKey(moduleId!, section!, key!), out var fixedOptions))
        {
            for (var i = 0; i < fixedOptions.Length; i++)
            {
                if (string.Equals(fixedOptions[i].Value, value, StringComparison.OrdinalIgnoreCase))
                {
                    label = fixedOptions[i].Label;
                    return true;
                }
            }
        }
        return Labels.TryGetValue(OptionKey(moduleId!, section!, key!, value), out label!);
    }

    // 已确证的旧语言别名：只适用于 CombatPanel/KillFeed 的 General/Language 字符串项，
    // 与消费者接受的历史拼写一致（大小写不敏感）；输入原文保存，不归一化为标准值。
    internal static bool IsLegacyLanguageAlias(string? moduleId, string? section, string? key, string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        if (!string.Equals(moduleId, "CombatPanel", StringComparison.Ordinal) &&
            !string.Equals(moduleId, "KillFeed", StringComparison.Ordinal))
        {
            return false;
        }
        if (!string.Equals(section, "General", StringComparison.Ordinal) ||
            !string.Equals(key, "Language", StringComparison.Ordinal))
        {
            return false;
        }
        var candidate = value!.Trim();
        return string.Equals(candidate, "zh", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(candidate, "zh-CN", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(candidate, "cn", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(candidate, "en", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(candidate, "English", StringComparison.OrdinalIgnoreCase);
    }

    private static string ChoiceKey(string module, string section, string key)
        => module.Trim() + KeySeparator + section.Trim() + KeySeparator + key.Trim();

    private static string OptionKey(string module, string section, string key, string value)
        => module.Trim() + KeySeparator + section.Trim() + KeySeparator + key.Trim() + KeySeparator + value;
}
