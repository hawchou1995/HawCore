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

        if (byTitle && Contains(field.Label, needle)) return true;
        if (byDescription)
        {
            if (Contains(field.Help, needle)) return true;
            if (Contains(RawDescription(field), needle)) return true;
        }
        if (byKey && Contains(field.KeyRaw, needle)) return true;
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
    }

    internal void Clear()
    {
        if (Query.Length == 0 && Cursor == 0) return;
        Query = string.Empty;
        Cursor = 0;
        Revision++;
    }

    internal void Reset()
    {
        Query = string.Empty;
        Cursor = 0;
        Focused = false;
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

    internal void Insert(char c)
    {
        if (char.IsControl(c) || Query.Length >= MaxQueryLength) return;
        Cursor = Clamp(Cursor);
        Query = Query.Insert(Cursor, c.ToString());
        Cursor++;
        Revision++;
    }

    internal void InsertText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var builder = new StringBuilder(Query);
        int cursor = Clamp(Cursor);
        bool changed = false;
        foreach (char c in text!)
        {
            if (c == '\r' || c == '\n' || char.IsControl(c)) continue;
            if (builder.Length >= MaxQueryLength) break;
            builder.Insert(cursor, c);
            cursor++;
            changed = true;
        }
        if (!changed) return;
        Query = builder.ToString();
        Cursor = cursor;
        Revision++;
    }

    internal void Backspace()
    {
        if (Cursor <= 0 || Query.Length == 0) return;
        Cursor = Clamp(Cursor);
        if (Cursor <= 0) return;
        int remove = 1;
        if (Cursor >= 2 && char.IsLowSurrogate(Query[Cursor - 1]) && char.IsHighSurrogate(Query[Cursor - 2]))
        {
            remove = 2;
        }
        Query = Query.Remove(Cursor - remove, remove);
        Cursor -= remove;
        Revision++;
    }

    internal void Delete()
    {
        if (Cursor >= Query.Length) return;
        Cursor = Clamp(Cursor);
        int remove = 1;
        if (Cursor + 1 < Query.Length && char.IsHighSurrogate(Query[Cursor]) && char.IsLowSurrogate(Query[Cursor + 1]))
        {
            remove = 2;
        }
        Query = Query.Remove(Cursor, remove);
        Revision++;
    }

    internal void MoveLeft()
    {
        if (Cursor <= 0) return;
        Cursor = Clamp(Cursor) - 1;
        if (Cursor > 0 && char.IsLowSurrogate(Query[Cursor]) && char.IsHighSurrogate(Query[Cursor - 1]))
        {
            Cursor--;
        }
    }

    internal void MoveRight()
    {
        if (Cursor >= Query.Length) return;
        Cursor = Clamp(Cursor) + 1;
        if (Cursor < Query.Length && char.IsLowSurrogate(Query[Cursor]) && char.IsHighSurrogate(Query[Cursor - 1]))
        {
            Cursor++;
        }
    }

    internal void Home() => Cursor = 0;
    internal void End() => Cursor = Query.Length;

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
