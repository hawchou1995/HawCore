using System;
using System.Text;

namespace HawCore.SettingsUI;

/// <summary>全模组设置搜索的纯匹配规则（离线可测，不依赖 GUI/Unity）。</summary>
internal static class SettingsUiSearch
{
    /// <summary>四个范围（模组名/Id、标题、描述、Key）取并集；空白关键词不搜索。</summary>
    internal static bool Matches(
        SettingsUiModuleView module,
        SettingsUiField field,
        string query,
        bool byModule,
        bool byTitle,
        bool byDescription,
        bool byKey)
    {
        if (string.IsNullOrWhiteSpace(query)) return false;
        string needle = query.Trim();
        if (needle.Length == 0) return false;

        if (byModule && module != null)
        {
            if (Contains(module.Name, needle) || Contains(module.Id, needle)) return true;
        }
        if (field == null) return false;

        if (byTitle)
        {
            if (Contains(field.Label, needle)) return true;
            for (int i = 0; i < field.SearchTerms.Count; i++)
            {
                if (Contains(field.SearchTerms[i], needle)) return true;
            }
        }
        if (byDescription)
        {
            if (Contains(field.Help, needle)) return true;
            if (Contains(RawDescription(field), needle)) return true;
        }
        if (byKey && Contains(field.KeyRaw, needle)) return true;
        return false;
    }


    /// <summary>自定义设置入口匹配规则：分类标签→模组范围，标题+关键词→标题范围，描述→描述范围，入口 Id→Key 范围。</summary>
    internal static bool MatchesEntry(
        string? categoryLabel,
        SettingsUiCustomEntry? entry,
        string? query,
        bool byModule,
        bool byTitle,
        bool byDescription,
        bool byKey)
    {
        if (entry == null || string.IsNullOrWhiteSpace(query)) return false;
        string needle = query.Trim();
        if (needle.Length == 0) return false;

        if (byModule && Contains(categoryLabel ?? string.Empty, needle)) return true;
        if (byTitle)
        {
            if (Contains(entry.Label, needle)) return true;
            for (int i = 0; i < entry.SearchTerms.Count; i++)
            {
                if (Contains(entry.SearchTerms[i], needle)) return true;
            }
        }
        if (byDescription && Contains(entry.Description, needle)) return true;
        if (byKey && Contains(entry.Id, needle)) return true;
        return false;
    }

    /// <summary>编辑器/按键捕获激活时禁止把焦点交给搜索框。</summary>
    internal static bool CanFocusSearch(bool editorActive) => !editorActive;

    internal static bool IsBlank(string query) => string.IsNullOrWhiteSpace(query);

    private static bool Contains(string text, string needle)
    {
        return !string.IsNullOrEmpty(text) && text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    // 描述范围同时覆盖界面展示用的 Help 与配置项里保留的原描述；原描述读取失败不影响匹配。
    private static string RawDescription(SettingsUiField field)
    {
        try { return field.Entry.Description.Description ?? string.Empty; }
        catch (Exception) { return string.Empty; }
    }
}

/// <summary>搜索框的输入/焦点/范围状态（纯逻辑）：焦点与结果缓存版本分开维护。</summary>
internal sealed class SettingsUiSearchState
{
    internal const int MaxQueryLength = 256;

    internal string Query { get; private set; } = string.Empty;
    internal int Cursor { get; private set; }
    private int anchor = -1;
    internal bool HasSelection => anchor >= 0 && anchor != Cursor;
    internal int SelectionStart => HasSelection ? Math.Min(anchor, Cursor) : Cursor;
    internal int SelectionEnd => HasSelection ? Math.Max(anchor, Cursor) : Cursor;
    internal int SelectionAnchor => anchor >= 0 ? anchor : Cursor;
    internal string SelectedText => Query.Substring(SelectionStart, SelectionEnd - SelectionStart);
    internal void SelectAll() => SelectRange(0, Query.Length);
    internal void SelectRange(int start, int end) { anchor = SettingsTextSelection.Boundary(Query, start); Cursor = SettingsTextSelection.Boundary(Query, end); }
    private bool DeleteSelection() { if (!HasSelection) return false; int at = SelectionStart; Query = Query.Remove(at, SelectionEnd - at); Cursor = at; anchor = -1; Revision++; return true; }

    internal bool Focused { get; private set; }
    internal bool ByModule { get; private set; } = true;
    internal bool ByTitle { get; private set; } = true;
    internal bool ByDescription { get; private set; } = true;
    internal bool ByKey { get; private set; } = true;
    /// <summary>输入、清空或范围变化时递增；用于让搜索结果缓存失效。</summary>
    internal int Revision { get; private set; }

    internal bool IsActive => !string.IsNullOrWhiteSpace(Query);
    internal bool HasAnyScope => ByModule || ByTitle || ByDescription || ByKey;

    internal void Focus()
    {
        Focused = true;
        Cursor = Clamp(Cursor);
    }

    internal void Blur()
    {
        Focused = false;
        anchor = -1;
    }

    internal void Clear()
    {
        if (Query.Length == 0 && Cursor == 0) return;
        Query = string.Empty;
        Cursor = 0;
        anchor = -1;
        Revision++;
    }

    internal void Reset()
    {
        Query = string.Empty;
        Cursor = 0;
        anchor = -1;
        Focused = false;
        anchor = -1;
        ByModule = true;
        ByTitle = true;
        ByDescription = true;
        ByKey = true;
        Revision++;
    }

    internal void ToggleByModule() { ByModule = !ByModule; Revision++; }
    internal void ToggleByTitle() { ByTitle = !ByTitle; Revision++; }
    internal void ToggleByDescription() { ByDescription = !ByDescription; Revision++; }
    internal void ToggleByKey() { ByKey = !ByKey; Revision++; }

    internal void Insert(char c) { if (!char.IsControl(c)) InsertText(c.ToString()); }

    internal void InsertText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var builder = new StringBuilder(Query);
        int cursor = SelectionStart;
        if (HasSelection) builder.Remove(cursor, SelectionEnd - cursor);
        bool changed = false;
        for (int i=0; i<text!.Length; i++)
        {
            char c = text[i];
            if (char.IsControl(c)) continue;
            int count = char.IsHighSurrogate(c) ? (i+1<text.Length && char.IsLowSurrogate(text[i+1]) ? 2 : 0) : char.IsLowSurrogate(c) ? 0 : 1;
            if (count == 0) continue;
            if (builder.Length + count > MaxQueryLength) break;
            builder.Insert(cursor, text.Substring(i,count)); cursor += count; i += count-1; changed = true;
        }
        if (!changed) return;
        Query = builder.ToString();
        Cursor = cursor;
        anchor = -1;
        Revision++;
    }

    internal void Backspace()
    {
        if (DeleteSelection() || Cursor <= 0) return;
        int at = SettingsTextSelection.Previous(Query, Cursor);
        Query = Query.Remove(at, Cursor - at); Cursor = at; anchor = -1; Revision++;
    }
    internal void Delete()
    {
        if (DeleteSelection() || Cursor >= Query.Length) return;
        Query = Query.Remove(Cursor, SettingsTextSelection.Next(Query, Cursor) - Cursor); anchor = -1; Revision++;
    }
    internal void MoveLeft() { Cursor = HasSelection ? SelectionStart : SettingsTextSelection.Previous(Query, Cursor); anchor = -1; }
    internal void MoveRight() { Cursor = HasSelection ? SelectionEnd : SettingsTextSelection.Next(Query, Cursor); anchor = -1; }
    internal void Home() { Cursor = 0; anchor = -1; }
    internal void End() { Cursor = Query.Length; anchor = -1; }

    private int Clamp(int value) => Math.Max(0, Math.Min(Query.Length, value));
}

internal sealed class SettingsUiSearchHit
{
    internal SettingsUiSearchHit(SettingsUiModuleView module, SettingsUiGroup group, SettingsUiField field)
    {
        Module = module;
        Group = group;
        Field = field;
    }

    internal SettingsUiModuleView Module { get; }
    internal SettingsUiGroup Group { get; }
    internal SettingsUiField Field { get; }
}
