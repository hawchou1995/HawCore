using System;
using System.Text;

namespace HawCore.SettingsUI;

/// <summary>
/// 全部界面文本的唯一出口。动态文本（章节、配置键、说明、选项）统一经 HawCore.HawChinese 取得中文；
/// 若返回空或仍是未翻译的英文标识，则落为中文通用文案，绝不把英文原始键或枚举直接展示给玩家。
/// 固定文案集中在 SettingsUiStrings，便于复核。
/// </summary>
internal static class SettingsUiText
{
    internal static string Section(string moduleId, string section)
        => Translate(HawChinese.Section(moduleId, section), section, SettingsUiStrings.FallbackSection);

    internal static string Key(string moduleId, string section, string key)
        => SettingsUiLabels.Display(moduleId, section, key,
            Translate(HawChinese.Key(moduleId, section, key), key, SettingsUiStrings.FallbackKey));

    internal static string Description(string moduleId, string section, string key, string text)
    {
        var localized = HawChinese.Description(moduleId, section, key, text);
        if (IsChinese(localized)) return Clean(localized!);
        if (IsChinese(text)) return Clean(text!);
        return string.Empty;
    }

    internal static string Option(string moduleId, string key, string value)
    {
        // 选项可能本身就是应按原样保留的值：F1、C、数字、#颜色、目录、用户文本、%Native% 等。
        // HawChinese 返回什么就展示什么，绝不因“不含汉字”而吞成空白。
        var localized = HawChinese.Option(moduleId, key, value);
        if (!string.IsNullOrWhiteSpace(localized)) return Clean(localized);
        return Clean(value);
    }

    private static string Translate(string? localized, string? raw, string fallback)
    {
        if (IsChinese(localized)) return Clean(localized!);
        if (IsChinese(raw)) return Clean(raw!);
        return fallback;
    }

    internal static bool IsChinese(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var c in text!)
        {
            if (c >= '\u4E00' && c <= '\u9FFF') return true;
            if (c >= '\u3400' && c <= '\u4DBF') return true;
        }
        return false;
    }

    internal static string Clean(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var builder = new StringBuilder(text.Length);
        var lastWasSpace = false;
        foreach (var c in text)
        {
            char value;
            if (c == '\r' || c == '\n' || c == '\t') value = ' ';
            else if (char.IsControl(c)) continue;
            else value = c;
            if (value == ' ' && lastWasSpace) continue;
            lastWasSpace = value == ' ';
            builder.Append(value);
        }
        return builder.ToString().Trim();
    }

    /// <summary>压成单行但不 trim、不合并空格：展示用户文本时保留原文。</summary>
    internal static string SingleLine(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c == '\r' || c == '\n' || c == '\t') builder.Append(' ');
            else if (char.IsControl(c)) continue;
            else builder.Append(c);
        }
        return builder.ToString();
    }

    /// <summary>把按键枚举名转成玩家能认出的按键文字（保留按键名，例如 F1、LeftShift）。</summary>
    internal static string KeyName(string rawKeyName)
    {
        if (string.IsNullOrWhiteSpace(rawKeyName)) return SettingsUiStrings.NotBound;
        var cleaned = Clean(rawKeyName);
        return cleaned.Length == 0 ? SettingsUiStrings.NotBound : cleaned;
    }
}

/// <summary>固定界面文案（全部中文）。复核入口：HawCore/Modules/SettingsUI/SettingsUiText.cs。</summary>
internal static class SettingsUiStrings
{
    internal const string Title = "模组设置";
    internal const string RootHeading = "按用途选择分类";
    internal const string RootHint = "选择一个分类查看模组与开关；滚轮或 PgUp/PgDn 滚动，Esc 返回或关闭。";
    internal const string Close = "关闭";
    internal const string Back = "返回";
    internal const string ModuleListHeading = "模组状态与快捷开关";
    internal const string ModuleDetailHeading = "模组详情与配置";
    internal const string QuickToggleHint = "总开关可在局内切换。其他设置保存后自动应用，部分会在下次触发时生效。";
    internal const string InstantHint = "总开关即时生效：切换后当前运行状态立即跟随目标状态。";
    internal const string RestartHint = "切换总开关需重启：目标状态会在下次启动游戏后成为当前运行状态。";
    internal const string TechnicalId = "技术 ID";
    internal const string ConfigPath = "配置文件";
    internal const string EmptyRoot = "还没有模组注册设置。安装或启用 HawCore 模组后会显示在这里。";
    internal const string EmptyCategory = "该分类下暂无模组。";
    internal const string EmptySettings = "该模组暂无可编辑的设置项。";
    internal const string UnsupportedSetting = "此设置项类型暂不支持在界面中修改，请编辑配置文件。";
    internal const string FallbackSection = "常规设置";
    internal const string FallbackKey = "未命名设置项";
    internal const string NotBound = "未绑定";
    internal const string ToggleKind = "开关";
    internal const string NumberKind = "数值";
    internal const string ChoiceKind = "选项";
    internal const string KeyKind = "按键";
    internal const string TextKind = "文本";
    internal const string OtherKind = "其他";
    internal const string ActionToggleOn = "启用";
    internal const string ActionToggleOff = "关闭";
    internal const string ActionEdit = "修改";
    internal const string ActionSave = "保存";
    internal const string ActionCancel = "取消";
    internal const string ActionReset = "恢复默认";
    internal const string BackToModule = "返回模组";
    internal const string EnterModule = "查看";
    internal const string EnterCategory = "进入分类";
    internal const string StatusEnabled = "已启用";
    internal const string StatusDisabled = "已关闭";
    internal const string StatusPendingOn = "待重启 · 将启用";
    internal const string StatusPendingOff = "待重启 · 将关闭";
    internal const string CurrentLabel = "当前运行";
    internal const string TargetLabel = "目标状态";
    internal const string RestartRequired = "切换总开关需重启";
    internal const string RestartPending = "总开关重启后生效";
    internal const string InstantApply = "总开关即时生效";
    internal const string Saved = "已保存";
    internal const string ResetDone = "已恢复默认值";
    internal const string NoChange = "数值未变化";
    internal const string SaveFailed = "保存失败，请检查该值后重试。";
    internal const string ToggleFailed = "切换失败，配置未能写入。";

    // 编辑器与校验
    internal const string EditHint = "输入后按回车确认，Esc 取消；支持 Ctrl+V 粘贴。";
    internal const string ChoiceHint = "点击下方选项即可保存，或输入序号/名称后按回车确认。";
    internal const string KeyHint = "点击“按下按键”后按下要绑定的键；Esc 取消。";
    internal const string KeyCapturePrompt = "请按下要绑定的按键…（Esc 取消）";
    internal const string KeyCaptureButton = "按下按键";
    internal const string KeyCaptureWaiting = "正在等待按键，请按下任意键…";
    internal const string ErrorEmptyNumber = "请输入数值，不能留空。";
    internal const string ErrorNumber = "请输入有效的数值。";
    internal const string ErrorInteger = "请输入有效的整数。";
    internal const string ErrorRange = "数值超出允许范围，请重新输入。";
    internal const string ErrorChoiceEmpty = "该设置没有可选项。";
    internal const string ErrorChoice = "请输入列表中的序号或名称，未找到对应选项。";
    internal const string ErrorTextEmpty = "文本不能为空，请至少输入一个字符。";
    internal const string ErrorTextLength = "文本过长，最多允许 512 个字符。";
    internal const string ErrorTextControl = "文本不能包含换行或控制字符。";
    internal const string ErrorBufferFull = "内容超过上限（512 个字符），已保留原有内容，请缩短后再粘贴或输入。";
    internal const string ErrorKey = "未能识别该按键，请重新按下。";
    internal const string RangeLabel = "允许范围";
    internal const string DefaultLabel = "默认值";
    internal const string CursorHint = "←/→ 移动光标，Backspace/Delete 删除，Home/End 跳转";

    internal static string KindLabel(SettingsUiKind kind) => kind switch
    {
        SettingsUiKind.Toggle => ToggleKind,
        SettingsUiKind.Number => NumberKind,
        SettingsUiKind.Choice => ChoiceKind,
        SettingsUiKind.KeyBinding => KeyKind,
        SettingsUiKind.Text => TextKind,
        _ => OtherKind,
    };

    internal static string Status(bool enabled, bool active, bool restartRequired)
    {
        if (enabled == active) return enabled ? StatusEnabled : StatusDisabled;
        if (!restartRequired) return "启用失败";
        return enabled ? StatusPendingOn : StatusPendingOff;
    }

    internal static string RuntimeRestart(bool enabled, bool active, bool restartRequired)
    {
        if (!restartRequired) return enabled == active ? InstantApply : "启用失败，请关闭后重试";
        return enabled == active ? RestartRequired : RestartPending;
    }

    internal const string ErrorToggle = "请输入有效的开关值（开启或关闭）。";
    internal const string ErrorRangeWithRange = "数值超出允许范围（{range}），请重新输入。";
    internal const string UnknownOption = "未知选项";
    internal const string UnsupportedShort = "不支持";
    internal const string EmptyValue = "（空）";
    internal const string FallbackModuleName = "外部模组";
    internal const string EditCrumb = "修改设置";
    internal const string CurrentKeyLabel = "当前按键";
    internal const string KeyFooterHint = "按下要绑定的按键 · Esc 取消";
    internal const string EditFooterHint = "回车确认 · Esc 取消 · 支持 Ctrl+V 粘贴";
    internal const string BrowseFooterHint = "Esc 返回或关闭 · 滚轮 / PgUp PgDn 滚动";
}
