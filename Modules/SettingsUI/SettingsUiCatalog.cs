using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;

namespace HawCore.SettingsUI;

internal enum SettingsUiKind
{
    Toggle,
    Number,
    Choice,
    KeyBinding,
    Text,
    Unsupported,
}

internal enum SettingsUiTone
{
    Neutral,
    On,
    Off,
    Pending,
}

internal readonly record struct SettingsUiOption(string Value, string Label);

/// <summary>一个可直接编辑的配置项。所有展示文本均经 SettingsUiText 走中文。</summary>
internal sealed class SettingsUiField
{
    // 与编辑器缓冲上限统一：一条设置文本值最多 512 个字符，避免编辑器可输入但保存被拒。
    internal const int MaxTextLength = SettingsUiEditor.MaxBufferLength;

    private SettingsUiField(
        ConfigEntryBase entry,
        string moduleId,
        SettingsUiKind kind,
        IReadOnlyList<SettingsUiOption> options,
        string label,
        string help)
    {
        Entry = entry;
        ModuleId = moduleId;
        Kind = kind;
        Options = options;
        Label = label;
        Help = help;
    }

    internal ConfigEntryBase Entry { get; }
    internal string ModuleId { get; }
    internal string Section => Entry.Definition.Section;
    internal string KeyRaw => Entry.Definition.Key;
    internal string Label { get; private set; }
    internal IReadOnlyList<string> SearchTerms { get; private set; } = Array.Empty<string>();

    // 应用依赖模组注册的自定义标题与搜索关键词；空白 label 保留原显示名。
    internal void ApplyCustomMetadata(string? label, IReadOnlyList<string> searchTerms)
    {
        if (!string.IsNullOrWhiteSpace(label)) Label = SettingsUiText.Clean(label!);
        SearchTerms = searchTerms ?? Array.Empty<string>();
    }
    internal string Help { get; }
    internal SettingsUiKind Kind { get; }
    internal IReadOnlyList<SettingsUiOption> Options { get; }

    // 旧语言别名当前值（如 English/zh-CN）不是已登记标准值：编辑时保留存储原文。
    internal bool UsesLegacyAliasValue
    {
        get
        {
            if (Kind != SettingsUiKind.Choice || Entry.SettingType != typeof(string)) return false;
            var raw = Convert.ToString(CurrentValue, CultureInfo.InvariantCulture) ?? string.Empty;
            if (!SettingsUiFixedOptions.IsLegacyLanguageAlias(ModuleId, Section, KeyRaw, raw)) return false;
            for (var i = 0; i < Options.Count; i++)
            {
                if (string.Equals(Options[i].Value, raw, StringComparison.Ordinal)) return false;
            }
            return true;
        }
    }
    internal string RangeText { get; private set; } = string.Empty;
    internal string DefaultDisplay => Format(Entry.DefaultValue);

    internal static SettingsUiField Create(ConfigEntryBase entry, string moduleId)
    {
        var section = entry.Definition.Section;
        var key = entry.Definition.Key;
        var kind = ResolveKind(entry, moduleId, out var acceptableList);
        var options = BuildOptions(entry, moduleId, kind, acceptableList);
        var label = SettingsUiText.Key(moduleId, section, key);
        var help = SettingsUiText.Description(moduleId, section, key, entry.Description.Description ?? string.Empty);
        var field = new SettingsUiField(entry, moduleId, kind, options, label, help);
        field.RangeText = DescribeRange(entry);
        return field;
    }

    private static SettingsUiKind ResolveKind(ConfigEntryBase entry, string moduleId, out IReadOnlyList<object>? acceptableList)
    {
        acceptableList = null;
        var type = entry.SettingType;
        var baseKind = KindOf(type);

        // 只有 AcceptableValueList<T> 才是封闭选项集合；AcceptableValueRange<T> 仍是数值区间。
        if (TryReadAcceptableList(entry, out var listValues) &&
            (baseKind == SettingsUiKind.Choice || baseKind == SettingsUiKind.Text || baseKind == SettingsUiKind.Number))
        {
            acceptableList = listValues;
            return SettingsUiKind.Choice;
        }

        if (baseKind == SettingsUiKind.Text && type == typeof(string) &&
            SettingsUiFixedOptions.TryGetOptions(moduleId, entry.Definition.Section, entry.Definition.Key, out _))
        {
            return SettingsUiKind.Choice;
        }

        return baseKind;
    }

    private static bool TryReadAcceptableList(ConfigEntryBase entry, out IReadOnlyList<object> values)
    {
        values = Array.Empty<object>();
        try
        {
            var acceptable = entry.Description.AcceptableValues;
            if (acceptable == null) return false;
            var acceptableType = acceptable.GetType();
            var property = acceptableType.GetProperty("AcceptableValues");
            if (property == null || property.GetValue(acceptable) is not System.Collections.IEnumerable sequence)
            {
                return false;
            }
            var list = new List<object>();
            foreach (var item in sequence)
            {
                if (item != null) list.Add(item);
            }
            if (list.Count == 0) return false;
            values = list;
            return true;
        }
        catch
        {
            values = Array.Empty<object>();
            return false;
        }
    }

    internal static SettingsUiKind KindOf(Type? type)
    {
        if (type == null) return SettingsUiKind.Unsupported;
        if (type == typeof(bool)) return SettingsUiKind.Toggle;
        if (type == typeof(string)) return SettingsUiKind.Text;
        if (type.IsEnum)
        {
            return string.Equals(type.FullName, "UnityEngine.KeyCode", StringComparison.Ordinal)
                ? SettingsUiKind.KeyBinding
                : SettingsUiKind.Choice;
        }
        if (IsNumeric(type)) return SettingsUiKind.Number;
        return SettingsUiKind.Unsupported;
    }

    private static bool IsNumeric(Type type)
    {
        return type == typeof(byte) || type == typeof(sbyte) ||
               type == typeof(short) || type == typeof(ushort) ||
               type == typeof(int) || type == typeof(uint) ||
               type == typeof(long) || type == typeof(ulong) ||
               type == typeof(float) || type == typeof(double) || type == typeof(decimal);
    }

    private static IReadOnlyList<SettingsUiOption> BuildOptions(ConfigEntryBase entry, string moduleId, SettingsUiKind kind, IReadOnlyList<object>? acceptableList)
    {
        if (kind != SettingsUiKind.Choice && kind != SettingsUiKind.KeyBinding) return Array.Empty<SettingsUiOption>();
        var key = entry.Definition.Key;
        if (acceptableList != null)
        {
            var section = entry.Definition.Section;
            var fromList = new List<SettingsUiOption>(acceptableList.Count);
            for (var i = 0; i < acceptableList.Count; i++)
            {
                var raw = Convert.ToString(acceptableList[i], CultureInfo.InvariantCulture) ?? string.Empty;
                string label;
                if (SettingsUiFixedOptions.TryGetLabel(moduleId, section, key, raw, out var fixedLabel))
                {
                    label = fixedLabel;
                }
                else
                {
                    var localized = SettingsUiText.Option(moduleId, key, raw);
                    label = localized.Length > 0 ? localized : raw;
                }
                fromList.Add(new SettingsUiOption(raw, label));
            }
            return fromList;
        }

        if (kind == SettingsUiKind.Choice && entry.SettingType == typeof(string))
        {
            if (SettingsUiFixedOptions.TryGetOptions(moduleId, entry.Definition.Section, key, out var fixedOptions))
            {
                return fixedOptions;
            }
            return Array.Empty<SettingsUiOption>();
        }

        string[] names;
        try { names = Enum.GetNames(entry.SettingType); }
        catch { return Array.Empty<SettingsUiOption>(); }

        var list = new List<SettingsUiOption>(names.Length);
        for (var i = 0; i < names.Length; i++)
        {
            var raw = names[i];
            string label;
            if (kind == SettingsUiKind.KeyBinding)
            {
                // 按键名属于允许保留的按键文本。
                label = SettingsUiText.KeyName(raw);
            }
            else
            {
                // 所有语义选项由 HawChinese 提供准确中文；缺译文时保留原值，不用通用编号冒充译文。
                var localized = SettingsUiText.Option(moduleId, key, raw);
                label = localized.Length > 0 ? localized : raw;
            }
            list.Add(new SettingsUiOption(raw, label));
        }
        return list;
    }

    private static string DescribeRange(ConfigEntryBase entry)
    {
        try
        {
            var acceptable = entry.Description.AcceptableValues;
            if (acceptable == null) return string.Empty;
            var type = acceptable.GetType();
            var min = type.GetProperty("MinValue")?.GetValue(acceptable);
            var max = type.GetProperty("MaxValue")?.GetValue(acceptable);
            if (min == null || max == null) return string.Empty;
            return Convert.ToString(min, CultureInfo.InvariantCulture) + " ~ " + Convert.ToString(max, CultureInfo.InvariantCulture);
        }
        catch
        {
            return string.Empty;
        }
    }

    internal string DisplayValue => Format(CurrentValue);

    internal object? CurrentValue
    {
        get
        {
            try { return Entry.BoxedValue; }
            catch { return null; }
        }
    }

    private string Format(object? value)
    {
        if (value == null) return SettingsUiStrings.EmptyValue;
        switch (Kind)
        {
            case SettingsUiKind.Toggle:
                return value is bool flag && flag ? SettingsUiStrings.StatusEnabled : SettingsUiStrings.StatusDisabled;
            case SettingsUiKind.Choice:
            {
                var raw = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                foreach (var option in Options)
                {
                    if (string.Equals(option.Value, raw, StringComparison.OrdinalIgnoreCase)) return option.Label;
                }
                if (raw.Length == 0) return SettingsUiStrings.EmptyValue;
                if (Entry.SettingType.IsEnum) return SettingsUiStrings.UnknownOption;
                // 旧别名（如 CombatPanel 的 English/zh-CN）仍按模块专属映射显示中文，但不改写存储值；
                // 其余未登记旧值原样显示，绝不借通用词表猜译。
                if (TryLocalizeKnownTextOption(raw, out var legacyLocalized))
                {
                    return SettingsUiText.SingleLine(legacyLocalized);
                }
                return SettingsUiText.SingleLine(raw);
            }
            case SettingsUiKind.KeyBinding:
                return SettingsUiText.KeyName(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
            case SettingsUiKind.Number:
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            case SettingsUiKind.Text:
            {
                var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                if (text.Length == 0) return SettingsUiStrings.EmptyValue;
                // 仅展示：CombatPanel/KillFeed 已登记的枚举式字符串显示为中文；未知值、玩家名称、
                // 路径、模板与其它模块的通用选项原样展示。编辑与持久化仍使用原始文本。
                if (TryLocalizeKnownTextOption(text, out var localized))
                {
                    return SettingsUiText.SingleLine(localized);
                }
                // 展示只压成单行，不 trim、不合并空格，保留用户原文（含首尾与连续空格）。
                return SettingsUiText.SingleLine(text);
            }
            default:
                return SettingsUiStrings.UnsupportedShort;
        }
    }

    // 只接受 HawChinese.Option 按「模块+键+值」精确命中的映射；与无模块上下文的结果相同则视为
    // 通用值或用户值，原样返回，避免把玩家名称、路径、模板或 GenericOptions 词条误译为中文。
    private bool TryLocalizeKnownTextOption(string text, out string localized)
    {
        localized = text;
        try
        {
            var moduleValue = HawChinese.Option(ModuleId, KeyRaw, text);
            if (string.IsNullOrEmpty(moduleValue) || string.Equals(moduleValue, text, StringComparison.Ordinal))
            {
                return false;
            }
            var withoutModule = HawChinese.Option("__HawCoreTextOptionProbe__", KeyRaw, text);
            if (string.Equals(moduleValue, withoutModule, StringComparison.Ordinal))
            {
                return false;
            }
            localized = moduleValue;
            return true;
        }
        catch
        {
            // 本地化异常时回退原始文本，不影响设置页展示与编辑。
            return false;
        }
    }

    internal bool TryValidate(string text, out object? value, out string error)
    {
        value = null;
        error = string.Empty;
        switch (Kind)
        {
            case SettingsUiKind.Toggle:
                return TryParseToggle(text, out value, out error);
            case SettingsUiKind.Number:
                return TryParseNumber(text, out value, out error);
            case SettingsUiKind.Choice:
                return TryParseChoice(text, out value, out error);
            case SettingsUiKind.KeyBinding:
                return TryParseKey(text, out value, out error);
            case SettingsUiKind.Text:
                return TryParseText(text, out value, out error);
            default:
                error = SettingsUiStrings.UnsupportedSetting;
                return false;
        }
    }

    private static bool TryParseToggle(string? text, out object? value, out string error)
    {
        value = null;
        error = string.Empty;
        var trimmed = (text ?? string.Empty).Trim();
        switch (trimmed.ToLowerInvariant())
        {
            case "true":
            case "1":
            case "开":
            case "开启":
            case "已启用":
            case "是":
                value = true;
                return true;
            case "false":
            case "0":
            case "关":
            case "关闭":
            case "已关闭":
            case "否":
                value = false;
                return true;
            default:
                error = SettingsUiStrings.ErrorToggle;
                return false;
        }
    }

    private bool TryParseNumber(string? text, out object? value, out string error)
    {
        value = null;
        error = string.Empty;
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            error = SettingsUiStrings.ErrorEmptyNumber;
            return false;
        }

        var type = Entry.SettingType;
        try
        {
            if (type == typeof(float) || type == typeof(double) || type == typeof(decimal))
            {
                var isDecimal = type == typeof(decimal);
                if (isDecimal)
                {
                    if (!decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var dec))
                    {
                        error = SettingsUiStrings.ErrorNumber;
                        return false;
                    }
                    value = dec;
                }
                else
                {
                    if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var dbl) || double.IsNaN(dbl) || double.IsInfinity(dbl))
                    {
                        error = SettingsUiStrings.ErrorNumber;
                        return false;
                    }
                    if (type == typeof(float))
                    {
                        if (dbl < float.MinValue || dbl > float.MaxValue)
                        {
                            error = SettingsUiStrings.ErrorRange;
                            return false;
                        }
                        value = (float)dbl;
                    }
                    else
                    {
                        value = dbl;
                    }
                }
            }
            else
            {
                if (!long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
                {
                    error = SettingsUiStrings.ErrorInteger;
                    return false;
                }
                if (!ConvertInteger(integer, type, out value))
                {
                    error = SettingsUiStrings.ErrorRange;
                    return false;
                }
            }
        }
        catch
        {
            error = SettingsUiStrings.ErrorNumber;
            return false;
        }

        return ValidateAcceptable(value!, out value, out error);
    }

    private static bool ConvertInteger(long integer, Type type, out object? value)
    {
        value = null;
        if (type == typeof(sbyte)) { if (integer < sbyte.MinValue || integer > sbyte.MaxValue) return false; value = (sbyte)integer; return true; }
        if (type == typeof(byte)) { if (integer < byte.MinValue || integer > byte.MaxValue) return false; value = (byte)integer; return true; }
        if (type == typeof(short)) { if (integer < short.MinValue || integer > short.MaxValue) return false; value = (short)integer; return true; }
        if (type == typeof(ushort)) { if (integer < ushort.MinValue || integer > ushort.MaxValue) return false; value = (ushort)integer; return true; }
        if (type == typeof(int)) { if (integer < int.MinValue || integer > int.MaxValue) return false; value = (int)integer; return true; }
        if (type == typeof(uint)) { if (integer < uint.MinValue || integer > uint.MaxValue) return false; value = (uint)integer; return true; }
        if (type == typeof(long)) { value = integer; return true; }
        if (type == typeof(ulong)) { if (integer < 0) return false; value = (ulong)integer; return true; }
        return false;
    }

    private bool TryParseChoice(string? text, out object? value, out string error)
    {
        value = null;
        error = string.Empty;
        if (Options.Count == 0)
        {
            error = SettingsUiStrings.ErrorChoiceEmpty;
            return false;
        }

        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            error = SettingsUiStrings.ErrorChoice;
            return false;
        }

        // 未登记的旧值（或与选项显示名重合的旧别名）原样提交时保持当前值，不报错也不改写。
        var current = CurrentValue;
        if (current != null)
        {
            var currentRaw = Convert.ToString(current, CultureInfo.InvariantCulture) ?? string.Empty;
            if (currentRaw.Length > 0 &&
                string.Equals(currentRaw.Trim(), trimmed, StringComparison.OrdinalIgnoreCase) &&
                ValidateAcceptable(current, out value, out error))
            {
                return true;
            }
        }

        foreach (var option in Options)
        {
            if (string.Equals(option.Label, trimmed, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(option.Value, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return TryParseChoiceValue(option.Value, out value, out error);
            }
        }

        // 已确证的旧语言别名（仅 CombatPanel/KillFeed 的 General/Language 字符串项）：
        // 按输入原文保存，不改写成标准值；未知拼写仍落到下面被拒绝。
        if (Entry.SettingType == typeof(string) &&
            SettingsUiFixedOptions.IsLegacyLanguageAlias(ModuleId, Section, KeyRaw, trimmed))
        {
            return TryParseChoiceValue(trimmed, out value, out error);
        }

        // 允许输入列表中显示的 1 起始序号；数值型选项的原始值本身就是数字，不做序号猜测。
        if (!IsNumeric(Entry.SettingType) && !OptionsUseNumericValues() &&
            int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
        {
            if (index >= 1 && index <= Options.Count)
            {
                return TryParseChoiceValue(Options[index - 1].Value, out value, out error);
            }
            error = SettingsUiStrings.ErrorChoice;
            return false;
        }

        error = SettingsUiStrings.ErrorChoice;
        return false;
    }

    private bool OptionsUseNumericValues()
    {
        for (var i = 0; i < Options.Count; i++)
        {
            if (long.TryParse(Options[i].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) return true;
        }
        return false;
    }

    private bool TryParseChoiceValue(string optionValue, out object? value, out string error)
    {
        value = null;
        error = string.Empty;
        try
        {
            var type = Entry.SettingType;
            object? parsed;
            if (type.IsEnum)
            {
                parsed = Enum.Parse(type, optionValue, true);
                if (parsed == null || !Enum.IsDefined(type, parsed))
                {
                    error = SettingsUiStrings.ErrorChoice;
                    return false;
                }
            }
            else if (type == typeof(string))
            {
                parsed = optionValue;
            }
            else if (!TryParseTypedOptionValue(optionValue, type, out parsed))
            {
                error = SettingsUiStrings.ErrorChoice;
                return false;
            }
            value = parsed;
            return ValidateAcceptable(parsed!, out value, out error);
        }
        catch
        {
            error = SettingsUiStrings.ErrorChoice;
            return false;
        }
    }

    private static bool TryParseTypedOptionValue(string raw, Type type, out object? value)
    {
        value = null;
        if (type == typeof(bool))
        {
            if (!bool.TryParse(raw, out var flag)) return false;
            value = flag;
            return true;
        }
        if (type == typeof(sbyte)) { if (!sbyte.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) return false; value = v; return true; }
        if (type == typeof(byte)) { if (!byte.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) return false; value = v; return true; }
        if (type == typeof(short)) { if (!short.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) return false; value = v; return true; }
        if (type == typeof(ushort)) { if (!ushort.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) return false; value = v; return true; }
        if (type == typeof(int)) { if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) return false; value = v; return true; }
        if (type == typeof(uint)) { if (!uint.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) return false; value = v; return true; }
        if (type == typeof(long)) { if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) return false; value = v; return true; }
        if (type == typeof(ulong)) { if (!ulong.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) return false; value = v; return true; }
        if (type == typeof(float))
        {
            if (!float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !float.IsFinite(v)) return false;
            value = v;
            return true;
        }
        if (type == typeof(double))
        {
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v)) return false;
            value = v;
            return true;
        }
        if (type == typeof(decimal))
        {
            if (!decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return false;
            value = v;
            return true;
        }
        return false;
    }

    private bool TryParseKey(string? text, out object? value, out string error)
    {
        value = null;
        error = string.Empty;
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            error = SettingsUiStrings.ErrorKey;
            return false;
        }

        try
        {
            var parsed = Enum.Parse(Entry.SettingType, trimmed, true);
            if (parsed == null || !Enum.IsDefined(Entry.SettingType, parsed) ||
                string.Equals(parsed.ToString(), "None", StringComparison.OrdinalIgnoreCase))
            {
                error = SettingsUiStrings.ErrorKey;
                return false;
            }
            value = parsed;
            return ValidateAcceptable(parsed, out value, out error);
        }
        catch
        {
            error = SettingsUiStrings.ErrorKey;
            return false;
        }
    }

    private bool TryParseText(string? text, out object? value, out string error)
    {
        value = null;
        error = string.Empty;
        // 不 trim：模板、按钮文字等用户文本的首尾空格原样保存。
        var raw = text ?? string.Empty;
        if (raw.Length == 0 && !AllowsEmptyText())
        {
            error = SettingsUiStrings.ErrorTextEmpty;
            return false;
        }
        if (raw.Length > MaxTextLength)
        {
            error = SettingsUiStrings.ErrorTextLength;
            return false;
        }
        foreach (var c in raw)
        {
            if (c == '\r' || c == '\n' || char.IsControl(c))
            {
                error = SettingsUiStrings.ErrorTextControl;
                return false;
            }
        }
        value = raw;
        return true;
    }

    // 允许留空的文本字段：说明明确写了“留空”的项（如 CustomLobbyCode 模板/菜单文字、ItemMarkerProMax 图标组、
    // CyberScouts 着色器名、RandomLevel 层级），以及这些已知模块的对应键（旧版英文说明缺失时兜底）。
    private bool AllowsEmptyText()
    {
        var raw = Entry.Description.Description ?? string.Empty;
        if (raw.Contains("留空", StringComparison.Ordinal) || raw.Contains("为空时", StringComparison.Ordinal) ||
            raw.Contains("空串", StringComparison.Ordinal))
        {
            return true;
        }
        var module = ModuleId ?? string.Empty;
        var section = Section ?? string.Empty;
        var key = KeyRaw ?? string.Empty;
        if (string.Equals(module, "CustomLobbyCode", StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(section, "模板", StringComparison.Ordinal) || string.Equals(section, "Template", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(section, "菜单", StringComparison.Ordinal) || string.Equals(section, "Menu", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
        if (string.Equals(module, "ItemMarkerProMax", StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(key, "图标组", StringComparison.Ordinal) || string.Equals(key, "IconGroup", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
        if (string.Equals(module, "CyberScouts", StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(key, "自发光着色器", StringComparison.Ordinal) || string.Equals(key, "EmissiveShader", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
        if (string.Equals(module, "RandomLevel", StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(key, "层级", StringComparison.Ordinal) || string.Equals(key, "Tiers", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
        return false;
    }

    private bool ValidateAcceptable(object candidate, out object? value, out string error)
    {
        value = candidate;
        error = string.Empty;
        try
        {
            var acceptable = Entry.Description.AcceptableValues;
            if (acceptable != null && !acceptable.IsValid(candidate))
            {
                error = RangeText.Length > 0
                    ? SettingsUiStrings.ErrorRangeWithRange.Replace("{range}", RangeText)
                    : SettingsUiStrings.ErrorRange;
                value = null;
                return false;
            }
        }
        catch
        {
            // 校验器异常时不放行未知值。
            error = SettingsUiStrings.ErrorRange;
            value = null;
            return false;
        }
        return true;
    }

    internal bool TryCommit(string text, out string error)
    {
        return TryCommit(text, out error, out _);
    }

    internal bool TryCommit(string text, out string error, out bool changed)
    {
        changed = false;
        if (!TryValidate(text, out var value, out error)) return false;
        return TryCommitObject(value, out error, out changed);
    }

    internal bool TryCommitKey(string keyName, out string error)
    {
        if (Kind != SettingsUiKind.KeyBinding)
        {
            error = SettingsUiStrings.ErrorKey;
            return false;
        }
        if (!TryParseKey(keyName, out var value, out error)) return false;
        return TryCommitObject(value, out error, out _);
    }

    internal bool TryToggle(out string error)
    {
        if (Kind != SettingsUiKind.Toggle)
        {
            error = SettingsUiStrings.UnsupportedSetting;
            return false;
        }
        var current = CurrentValue is bool flag && flag;
        return TryCommitObject(!current, out error, out _);
    }

    internal bool ResetToDefault(out string error, out bool changed)
    {
        return TryCommitObject(Entry.DefaultValue, out error, out changed);
    }

    internal bool TryCommitObject(object? value, out string error, out bool changed)
    {
        changed = false;
        error = string.Empty;
        if (value == null)
        {
            error = SettingsUiStrings.SaveFailed;
            return false;
        }
        if (!ValidateAcceptable(value, out var accepted, out error)) return false;
        var current = Entry.BoxedValue;
        if (Equals(current, accepted))
        {
            return true;
        }

        try
        {
            Entry.BoxedValue = accepted!;
            // 底层监听器可能同步拒绝并回滚（例如 NativeSpectator 按键模式写回），不能误报保存。
            if (!Equals(Entry.BoxedValue, accepted))
            {
                changed = false;
                error = SettingsUiStrings.SaveFailed;
                return false;
            }
            Entry.ConfigFile.Save();
            if (!Equals(Entry.BoxedValue, accepted))
            {
                changed = false;
                error = SettingsUiStrings.SaveFailed;
                return false;
            }
            changed = !Equals(current, Entry.BoxedValue);
            return true;
        }
        catch
        {
            // 写入失败时回滚内存值，避免界面显示已改动、后续重试又误报“未变化”。
            try { Entry.BoxedValue = current; } catch { }
            error = SettingsUiStrings.SaveFailed;
            return false;
        }
    }

    internal bool RefreshAfterExternalChange()
    {
        return true;
    }
}

internal sealed class SettingsUiGroup
{
    internal SettingsUiGroup(string section, string label)
    {
        Section = section;
        Label = label;
    }

    internal string Section { get; }
    internal string Label { get; }
    internal List<SettingsUiField> Fields { get; } = new();
}

internal sealed class SettingsUiCategory
{
    internal SettingsUiCategory(string key, string label)
    {
        Key = key;
        Label = label;
    }

    internal string Key { get; }
    internal string Label { get; }
    internal int ModuleCount { get; set; }
    internal int EnabledCount { get; set; }
    internal int PendingCount { get; set; }
    internal int EntryCount { get; set; }
    internal string Description { get; set; } = string.Empty;

    internal string Summary
    {
        get
        {
            if (ModuleCount == 0 && EntryCount > 0)
            {
                return EntryCount.ToString(CultureInfo.InvariantCulture) + " 个设置入口";
            }
            var parts = new List<string>
            {
                ModuleCount.ToString(CultureInfo.InvariantCulture) + " 个模组",
                EnabledCount.ToString(CultureInfo.InvariantCulture) + " 个已启用",
            };
            if (PendingCount > 0)
            {
                parts.Add(PendingCount.ToString(CultureInfo.InvariantCulture) + " 个待重启");
            }
            return string.Join(" · ", parts);
        }
    }
}

internal sealed class SettingsUiModuleView
{
    internal SettingsUiModuleView(HawModule module, string categoryKey, string categoryLabel)
    {
        Module = module;
        CategoryKey = categoryKey;
        CategoryLabel = categoryLabel;
    }

    internal HawModule Module { get; }
    internal string Id => Module.Id;
    internal string Name => CleanName(Module.Name, Module.Id);
    internal string CategoryKey { get; }
    internal string CategoryLabel { get; }
    internal string Description => SettingsUiText.Clean(Module.Description ?? string.Empty);
    internal bool Enabled => Module.Enabled;
    internal bool Active => Module.Active;
    internal bool RestartRequired => Module.RestartRequired;
    internal string ConfigPath => Module.Config.ConfigFilePath;

    internal SettingsUiTone Tone
    {
        get
        {
            if (Enabled != Active) return SettingsUiTone.Pending;
            return Enabled ? SettingsUiTone.On : SettingsUiTone.Off;
        }
    }

    internal string StatusText => SettingsUiStrings.Status(Enabled, Active, RestartRequired);
    internal string RuntimeHint => SettingsUiStrings.RuntimeRestart(Enabled, Active, RestartRequired);

    internal string RuntimeLine
    {
        get
        {
            var current = Active ? SettingsUiStrings.StatusEnabled : SettingsUiStrings.StatusDisabled;
            if (!RestartRequired) return SettingsUiStrings.CurrentLabel + "：" + current + "　" + RuntimeHint;
            var target = Enabled ? SettingsUiStrings.StatusEnabled : SettingsUiStrings.StatusDisabled;
            var line = SettingsUiStrings.CurrentLabel + "：" + current + "　" + SettingsUiStrings.TargetLabel + "：" + target;
            return line + "　" + RuntimeHint;
        }
    }

    internal List<SettingsUiGroup> Groups { get; } = new();

    internal bool Toggle(out string error)
    {
        error = string.Empty;
        try
        {
            Module.Enabled = !Module.Enabled;
            if (!RestartRequired && Enabled != Active)
            {
                error = RuntimeHint;
                return false;
            }
            return true;
        }
        catch
        {
            error = SettingsUiStrings.ToggleFailed;
            return false;
        }
    }

    private static string CleanName(string? name, string id)
    {
        var cleaned = SettingsUiText.Clean(name ?? string.Empty);
        if (cleaned.Length == 0) cleaned = SettingsUiText.Clean(id ?? string.Empty);
        if (cleaned.Length == 0) return SettingsUiStrings.FallbackModuleName;
        return cleaned;
    }
}

/// <summary>从 HawSettings.Modules 实时生成分类、模组与设置项快照，动态注册的外部模组会自动出现。</summary>
internal static class SettingsUiCatalog
{
    private static readonly string[] CategoryOrder = { "便捷功能", "辅助", "修复", "视觉", "界面" };

    internal static List<SettingsUiModuleView> BuildModules()
    {
        var result = new List<SettingsUiModuleView>();
        foreach (var module in HawSettings.Modules)
        {
            try
            {
                result.Add(BuildModule(module));
            }
            catch
            {
                // 单个模组配置异常不能拖垮整个设置页。
            }
        }
        result.Sort(CompareModules);
        return result;
    }

    internal static SettingsUiModuleView BuildModule(HawModule module)
    {
        var rawCategory = SettingsUiText.Clean(module.Category ?? string.Empty);
        var key = CanonicalCategory(rawCategory);
        var view = new SettingsUiModuleView(module, key, CategoryLabel(key));

        // ConfigFile 实现 IEnumerable<KeyValuePair<ConfigDefinition, ConfigEntryBase>>。
        foreach (var pair in module.Config)
        {
            try
            {
                var definition = pair.Key;
                if (IsMasterSwitch(definition.Section, definition.Key))
                {
                    continue; // 主开关（含旧版 [HawCore] Enabled）只在模组列表通过快捷开关管理，详情页不再显示。
                }

                var field = SettingsUiField.Create(pair.Value, module.Id);
                if (SettingsUiCustomRegistry.TryGetFieldMetadata(module.Id, definition.Section, definition.Key, out var customLabel, out var customTerms))
                {
                    field.ApplyCustomMetadata(customLabel, customTerms);
                }
                var group = view.Groups.FirstOrDefault(g => string.Equals(g.Section, definition.Section, StringComparison.Ordinal));
                if (group == null)
                {
                    group = new SettingsUiGroup(definition.Section, SettingsUiText.Section(module.Id, definition.Section));
                    view.Groups.Add(group);
                }
                group.Fields.Add(field);
            }
            catch
            {
                // 单个设置项读取失败时跳过该项，其余继续显示。
            }
        }
        return view;
    }

    internal static List<SettingsUiCategory> BuildCategories()
    {
        return BuildCategories(BuildModules());
    }

    internal static List<SettingsUiCategory> BuildCategories(IReadOnlyList<SettingsUiModuleView> modules)
    {
        var map = new Dictionary<string, SettingsUiCategory>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            if (!map.TryGetValue(module.CategoryKey, out var category))
            {
                category = new SettingsUiCategory(module.CategoryKey, module.CategoryLabel);
                map[module.CategoryKey] = category;
            }
            category.ModuleCount++;
            if (module.RestartRequired ? module.Enabled : module.Active) category.EnabledCount++;
            if (module.RestartRequired && module.Enabled != module.Active) category.PendingCount++;
        }

        // 自定义设置入口也归属分类：纯入口分类（无六参模组）同样出现在分类列表中。
        foreach (var entry in SettingsUiCustomRegistry.EntriesSnapshot())
        {
            if (entry == null) continue;
            if (!map.TryGetValue(entry.CategoryKey, out var category))
            {
                category = new SettingsUiCategory(entry.CategoryKey, CategoryLabel(entry.CategoryKey));
                map[entry.CategoryKey] = category;
            }
            category.EntryCount++;
        }
        foreach (var category in map.Values)
        {
            category.Description = CategoryDescription(category.Key);
        }

        var list = map.Values.ToList();
        list.Sort(CompareCategories);
        return list;
    }

    internal static string CanonicalCategory(string rawCategory)
    {
        if (rawCategory.Length == 0) return "未分类";
        // 「便捷功能」与旧值 QOL（以及历史显示名「体验优化」）合并为同一分类，绝不显示两套。
        if (string.Equals(rawCategory, "QOL", StringComparison.OrdinalIgnoreCase) ||
            rawCategory == "体验优化" || rawCategory == "便捷功能")
        {
            return "便捷功能";
        }
        return rawCategory;
    }

    internal static bool IsMasterSwitch(string? section, string? key)
    {
        if (section == null || key == null) return false;
        if (string.Equals(section, HawSettings.Section, StringComparison.Ordinal) &&
            string.Equals(key, HawSettings.EnabledKey, StringComparison.Ordinal))
        {
            return true;
        }
        return string.Equals(section, HawSettings.LegacySection, StringComparison.Ordinal) &&
               string.Equals(key, HawSettings.LegacyEnabledKey, StringComparison.Ordinal);
    }

    internal static string CategoryLabel(string rawCategory)
    {
        string canonical = CanonicalCategory(rawCategory ?? string.Empty);
        if (SettingsUiCustomRegistry.TryGetCategory(canonical, out var custom) && custom != null)
        {
            return custom.Label;
        }
        switch (canonical)
        {
            case "便捷功能": return "便捷功能";
            case "辅助": return "辅助功能";
            case "修复": return "问题修复";
            case "视觉": return "视觉效果";
            case "界面": return "界面与菜单";
            case "未分类": return "未分类";
            case "其他": return "其他";
            default:
                return SettingsUiText.IsChinese(rawCategory) ? rawCategory : "其他";
        }
    }

    internal static int CategoryRank(string key)
    {
        if (SettingsUiCustomRegistry.TryGetCategory(key, out var custom) && custom != null)
        {
            return custom.Order;
        }
        var index = Array.IndexOf(CategoryOrder, key);
        if (index >= 0) return index;
        if (key == "其他") return 90;
        if (key == "未分类") return 100;
        return 50;
    }

    /// <summary>指定分类下的依赖模组自定义设置入口（按注册顺序快照）。</summary>
    internal static List<SettingsUiCustomEntry> BuildCategoryEntries(string categoryKey)
        => SettingsUiCustomRegistry.EntriesForCategory(categoryKey);

    /// <summary>构建入口行 UI 项模型（纯数据，不触碰 Unity API，供分类页与搜索结果页复用）。</summary>
    internal static SettingsUiItem CreateEntryItem(SettingsUiCustomEntry entry, float width, float y)
    {
        return new SettingsUiItem
        {
            Kind = SettingsUiItemKind.CustomEntry,
            Rect = new SettingsUiRect(0f, y, Math.Max(0f, width), 66f),
            Text = entry.Label,
            SubText = entry.Description,
            Key = entry.Id,
            CustomEntry = entry,
            Tone = SettingsUiTone.Neutral,
        };
    }

    private static string CategoryDescription(string categoryKey)
        => SettingsUiCustomRegistry.TryGetCategory(categoryKey, out var custom) && custom != null ? custom.Description : string.Empty;

    private static int CompareCategories(SettingsUiCategory a, SettingsUiCategory b)
    {
        var rank = CategoryRank(a.Key).CompareTo(CategoryRank(b.Key));
        if (rank != 0) return rank;
        return string.CompareOrdinal(a.Label, b.Label);
    }

    private static int CompareModules(SettingsUiModuleView a, SettingsUiModuleView b)
    {
        var rank = SettingsUiCatalog.CategoryRank(a.CategoryKey).CompareTo(SettingsUiCatalog.CategoryRank(b.CategoryKey));
        if (rank != 0) return rank;
        var category = string.CompareOrdinal(a.CategoryLabel, b.CategoryLabel);
        if (category != 0) return category;
        var name = string.CompareOrdinal(a.Name, b.Name);
        if (name != 0) return name;
        return string.CompareOrdinal(a.Id, b.Id);
    }
}
