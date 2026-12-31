using System;
using System.Collections.Generic;

namespace HawCore.SettingsUI;

/// <summary>依赖模组注册的分类元数据（Key 为 CanonicalCategory 归一后的分类键）。</summary>
internal sealed class SettingsUiCustomCategory
{
    internal SettingsUiCustomCategory(string key, string label, int order, string description)
    {
        Key = key;
        Label = label;
        Order = order;
        Description = description;
    }

    internal string Key { get; }
    internal string Label { get; set; }
    internal int Order { get; set; }
    internal string Description { get; set; }
}

/// <summary>依赖模组注册的设置入口：出现在所属分类页与全局搜索结果中，点击后关闭模态面板并执行回调。</summary>
internal sealed class SettingsUiCustomEntry
{
    internal SettingsUiCustomEntry(string id, string categoryKey, string label, string description, string actionLabel, Action onActivate, IReadOnlyList<string> searchTerms)
    {
        Id = id;
        CategoryKey = categoryKey;
        Label = label;
        Description = description;
        ActionLabel = actionLabel;
        OnActivate = onActivate;
        SearchTerms = searchTerms;
    }

    internal string Id { get; }
    internal string CategoryKey { get; set; }
    internal string Label { get; set; }
    internal string Description { get; set; }
    internal string ActionLabel { get; set; }
    internal Action OnActivate { get; set; }
    internal IReadOnlyList<string> SearchTerms { get; set; }
    // 可选前台子窗口契约（由 HawSettingsUi.SetEntryChildWindow 附加）；为 null 时沿用原有“先关面板再回调”。
    internal Func<bool>? IsChildOpen { get; set; }
    internal Action? CloseChild { get; set; }
}

internal sealed class SettingsUiFieldSearchMetadata
{
    internal string? Label;
    internal List<string> SearchTerms = new();
}

/// <summary>
/// 开放设置扩展注册表（线程安全）：自定义分类、设置入口、字段搜索元数据。
/// 纯内存索引，不写任何配置文件；模块或入口关闭/重注册时通过 Unregister 或 HawSettings.Shutdown 清理。
/// 锁内不执行任何外部回调；对外读取均返回快照或数组副本。
/// </summary>
internal static class SettingsUiCustomRegistry
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, SettingsUiCustomCategory> categories = new(StringComparer.Ordinal);
    private static readonly List<SettingsUiCustomEntry> entryList = new();
    private static readonly Dictionary<string, SettingsUiCustomEntry> entriesById = new(StringComparer.Ordinal);
    private static readonly Dictionary<(string ModuleId, string Section, string Key), SettingsUiFieldSearchMetadata> fieldMetadata
        = new();

    internal static bool RegisterCategory(string key, string label, int order, string description)
    {
        var cleanKey = ValidateKey(key, nameof(key));
        string canonical = SettingsUiCatalog.CanonicalCategory(cleanKey);
        string cleanLabel = SettingsUiText.Clean(label ?? string.Empty);
        if (cleanLabel.Length == 0) cleanLabel = canonical;
        string cleanDescription = SettingsUiText.Clean(description ?? string.Empty);

        lock (Gate)
        {
            if (categories.TryGetValue(canonical, out var existing))
            {
                existing.Label = cleanLabel;
                existing.Order = order;
                existing.Description = cleanDescription;
                return false;
            }
            categories[canonical] = new SettingsUiCustomCategory(canonical, cleanLabel, order, cleanDescription);
            return true;
        }
    }

    internal static bool UnregisterCategory(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        string canonical = SettingsUiCatalog.CanonicalCategory(SettingsUiText.Clean(key));
        lock (Gate)
        {
            return categories.Remove(canonical);
        }
    }

    internal static bool TryGetCategory(string canonicalKey, out SettingsUiCustomCategory? category)
    {
        lock (Gate)
        {
            return categories.TryGetValue(canonicalKey, out category);
        }
    }

    internal static bool RegisterEntry(string id, string categoryKey, string label, string description, string actionLabel, Action onActivate, string[]? searchTerms)
    {
        string cleanId = ValidateKey(id, nameof(id));
        if (onActivate == null) throw new ArgumentNullException(nameof(onActivate));

        string canonicalCategory = string.IsNullOrWhiteSpace(categoryKey)
            ? "未分类"
            : SettingsUiCatalog.CanonicalCategory(SettingsUiText.Clean(categoryKey));
        string cleanLabel = SettingsUiText.Clean(label ?? string.Empty);
        if (cleanLabel.Length == 0) cleanLabel = cleanId;
        string cleanDescription = SettingsUiText.Clean(description ?? string.Empty);
        string cleanActionLabel = SettingsUiText.Clean(actionLabel ?? string.Empty);
        if (cleanActionLabel.Length == 0) cleanActionLabel = "打开";
        var cleanTerms = CleanTerms(searchTerms);

        lock (Gate)
        {
            // 未显式注册分类的英文 categoryKey 自动补一条分类元数据，避免落入旧逻辑显示为“其他”。
            if (!categories.ContainsKey(canonicalCategory) && !IsBuiltInCategory(canonicalCategory))
            {
                categories[canonicalCategory] = new SettingsUiCustomCategory(canonicalCategory, canonicalCategory, 50, string.Empty);
            }

            if (entriesById.TryGetValue(cleanId, out var existing))
            {
                existing.CategoryKey = canonicalCategory;
                existing.Label = cleanLabel;
                existing.Description = cleanDescription;
                existing.ActionLabel = cleanActionLabel;
                existing.OnActivate = onActivate;
                existing.SearchTerms = cleanTerms;
                return false;
            }

            var created = new SettingsUiCustomEntry(cleanId, canonicalCategory, cleanLabel, cleanDescription, cleanActionLabel, onActivate, cleanTerms);
            entriesById[cleanId] = created;
            entryList.Add(created);
            return true;
        }
    }

    /// <summary>为已注册入口附加或解除可选前台子窗口契约；isOpen 为 null 时解除绑定。</summary>
    internal static bool SetEntryChildWindow(string id, Func<bool>? isOpen, Action? close)
    {
        if (string.IsNullOrEmpty(id)) return false;
        lock (Gate)
        {
            if (!entriesById.TryGetValue(id, out var entry)) return false;
            entry.IsChildOpen = isOpen;
            entry.CloseChild = isOpen == null ? null : close;
            return true;
        }
    }

    internal static bool UnregisterEntry(string id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        lock (Gate)
        {
            if (!entriesById.TryGetValue(id, out var entry)) return false;
            entriesById.Remove(id);
            entryList.Remove(entry);
            return true;
        }
    }

    internal static List<SettingsUiCustomEntry> EntriesSnapshot()
    {
        lock (Gate)
        {
            return new List<SettingsUiCustomEntry>(entryList);
        }
    }

    internal static List<SettingsUiCustomEntry> EntriesForCategory(string categoryKey)
    {
        string canonical = string.IsNullOrWhiteSpace(categoryKey)
            ? "未分类"
            : SettingsUiCatalog.CanonicalCategory(SettingsUiText.Clean(categoryKey));
        var result = new List<SettingsUiCustomEntry>();
        lock (Gate)
        {
            foreach (var entry in entryList)
            {
                if (string.Equals(entry.CategoryKey, canonical, StringComparison.Ordinal)) result.Add(entry);
            }
        }
        return result;
    }

    internal static bool RegisterSearchField(string moduleId, string section, string key, string label, string[]? searchTerms)
    {
        string cleanModuleId = ValidateKey(moduleId, nameof(moduleId));
        if (section == null) throw new ArgumentNullException(nameof(section));
        string cleanKey = ValidateKey(key, nameof(key));
        string cleanLabel = SettingsUiText.Clean(label ?? string.Empty);
        var cleanTerms = CleanTerms(searchTerms);

        lock (Gate)
        {
            var tupleKey = (cleanModuleId, section, cleanKey);
            if (fieldMetadata.TryGetValue(tupleKey, out var meta))
            {
                if (cleanLabel.Length > 0) meta.Label = cleanLabel;
                foreach (var term in cleanTerms)
                {
                    if (!meta.SearchTerms.Exists(t => string.Equals(t, term, StringComparison.OrdinalIgnoreCase)))
                        meta.SearchTerms.Add(term);
                }
                return false;
            }

            var created = new SettingsUiFieldSearchMetadata { Label = cleanLabel.Length > 0 ? cleanLabel : null };
            created.SearchTerms.AddRange(cleanTerms);
            fieldMetadata[tupleKey] = created;
            return true;
        }
    }

    internal static bool UnregisterSearchField(string moduleId, string section, string key)
    {
        if (string.IsNullOrWhiteSpace(moduleId) || section == null || string.IsNullOrWhiteSpace(key)) return false;
        lock (Gate)
        {
            return fieldMetadata.Remove((moduleId, section, key));
        }
    }

    internal static bool TryGetFieldMetadata(string moduleId, string section, string key, out string? label, out IReadOnlyList<string> searchTerms)
    {
        lock (Gate)
        {
            if (fieldMetadata.TryGetValue((moduleId, section, key), out var meta))
            {
                label = meta.Label;
                searchTerms = meta.SearchTerms.ToArray();
                return true;
            }
            label = null;
            searchTerms = Array.Empty<string>();
            return false;
        }
    }

    internal static void Clear()
    {
        lock (Gate)
        {
            categories.Clear();
            entryList.Clear();
            entriesById.Clear();
            fieldMetadata.Clear();
        }
    }

    private static bool IsBuiltInCategory(string canonicalKey)
    {
        return canonicalKey == "便捷功能" || canonicalKey == "辅助" || canonicalKey == "修复" ||
               canonicalKey == "视觉" || canonicalKey == "界面" || canonicalKey == "未分类" || canonicalKey == "其他";
    }

    private static string ValidateKey(string key, string paramName)
    {
        if (string.IsNullOrWhiteSpace(key) || !string.Equals(key, key.Trim(), StringComparison.Ordinal))
            throw new ArgumentException("Key must be non-empty without leading or trailing whitespace.", paramName);
        foreach (char c in key)
        {
            if (char.IsControl(c)) throw new ArgumentException("Key must not contain control characters.", paramName);
        }
        return key;
    }

    private static string[] CleanTerms(string[]? terms)
    {
        if (terms == null || terms.Length == 0) return Array.Empty<string>();
        var list = new List<string>();
        foreach (var raw in terms)
        {
            var cleaned = SettingsUiText.Clean(raw ?? string.Empty);
            if (cleaned.Length == 0) continue;
            bool exists = false;
            foreach (var existing in list)
            {
                if (string.Equals(existing, cleaned, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
            }
            if (!exists) list.Add(cleaned);
        }
        return list.ToArray();
    }
}
