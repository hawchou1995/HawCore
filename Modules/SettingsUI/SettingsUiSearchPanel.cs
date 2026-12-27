using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;

namespace HawCore.SettingsUI;

/// <summary>
/// 全模组设置搜索（部分类）：搜索框始终位于普通页面顶部、内容滚动区之外；
/// 命中结果按模块/章节标示后直接复用紧凑 Field 行；编辑后返回原搜索结果与滚动位置。
/// 焦点与编辑器/按键捕获互斥，输入编辑状态在纯逻辑 <see cref="SettingsUiSearchState"/> 中维护。
/// </summary>
public sealed partial class SettingsUiBehaviour
{
    private const string SearchPlaceholder = "搜索全部模组设置…";
    private const string SearchNoScope = "已关闭全部搜索范围，请至少勾选一个范围。";
    private const string SearchNoResult = "没有匹配的设置项，试试其他关键词或范围。";
    private const string SearchFooterHint = "输入筛选 · Ctrl+F 聚焦搜索 · Esc 清除并退出搜索";
    private const string SearchClearLabel = "清空";
    private static readonly string[] SearchScopeLabels = { "模组", "标题", "描述", "Key" };
    private static readonly float[] SearchScopeBaseWidths = { 76f, 76f, 76f, 66f };
    private const float SearchBarHeight = 38f;
    private const float SearchClearWidth = 66f;
    private const float SearchBarGap = 6f;
    private const float SearchScopeTotalBase = 294f;

    private readonly SettingsUiSearchState search = new();
    private readonly List<SettingsUiSearchHit> searchHits = new();
    private readonly List<SettingsUiCustomEntry> entrySearchHits = new();
    private readonly List<SettingsUiProfileSearchHit> profileSearchHits = new();
    private int searchCacheRevision = -1;
    private int searchCacheCatalog = -1;
    private int catalogRevision;
    private float searchReturnScroll = -1f;
    private float pendingSearchScroll = -1f;
    private bool wasEditing;
    private bool lastSearchActive;
    private bool showSearchBar;
    private Rect searchBarRect;
    private Rect searchInputRect;
    private Rect searchClearRect;
    private readonly Rect[] searchScopeRects =
    {
        new Rect(0f, 0f, 0f, 0f), new Rect(0f, 0f, 0f, 0f), new Rect(0f, 0f, 0f, 0f), new Rect(0f, 0f, 0f, 0f),
    };

    // ------------------------------------------------------------------ 布局

    [HideFromIl2Cpp]
    private void LayoutSearchBar(float x, float y, float width)
    {
        float total = Math.Max(0f, width);
        searchBarRect = new Rect(x, y, total, SearchBarHeight);
        float scopeBand = Math.Min(SearchScopeTotalBase,
            Math.Max(0f, total - SearchClearWidth - SearchBarGap * 2f - 90f));
        float inputWidth = Math.Max(60f, total - SearchClearWidth - SearchBarGap - (scopeBand > 0f ? scopeBand + SearchBarGap : 0f));
        if (inputWidth + SearchClearWidth + SearchBarGap + scopeBand > total)
        {
            scopeBand = Math.Max(0f, total - inputWidth - SearchClearWidth - SearchBarGap);
        }
        searchInputRect = new Rect(x, y, inputWidth, SearchBarHeight);
        searchClearRect = new Rect(x + total - SearchClearWidth, y, SearchClearWidth, SearchBarHeight);

        float scale = SearchScopeTotalBase > 0f ? scopeBand / SearchScopeTotalBase : 0f;
        float cursorX = searchInputRect.xMax + SearchBarGap;
        for (int i = 0; i < searchScopeRects.Length; i++)
        {
            float w = scopeBand > 0f ? SearchScopeBaseWidths[i] * scale : 0f;
            searchScopeRects[i] = new Rect(cursorX, y, w, SearchBarHeight);
            cursorX += w;
        }
    }

    [HideFromIl2Cpp]
    private void ClearSearchBarRects()
    {
        searchBarRect = new Rect(0f, 0f, 0f, 0f);
        searchInputRect = new Rect(0f, 0f, 0f, 0f);
        searchClearRect = new Rect(0f, 0f, 0f, 0f);
        for (int i = 0; i < searchScopeRects.Length; i++) searchScopeRects[i] = new Rect(0f, 0f, 0f, 0f);
    }

    // ------------------------------------------------------------------ 结果缓存与构建

    /// <summary>按当前输入/范围/目录版本重建命中缓存；三者任一变化（或退出编辑器）都会失效。</summary>
    [HideFromIl2Cpp]
    private void EnsureSearchResults()
    {
        if (searchCacheRevision == search.Revision && searchCacheCatalog == catalogRevision) return;
        searchHits.Clear();
        entrySearchHits.Clear();
        if (search.IsActive && search.HasAnyScope)
        {
            for (int m = 0; m < modules.Count; m++)
            {
                var module = modules[m];
                if (module == null) continue;
                for (int g = 0; g < module.Groups.Count; g++)
                {
                    var group = module.Groups[g];
                    if (group == null) continue;
                    for (int f = 0; f < group.Fields.Count; f++)
                    {
                        var field = group.Fields[f];
                        if (field == null) continue;
                        if (SettingsUiSearch.Matches(module, field, search.Query,
                                search.ByModule, search.ByTitle, search.ByDescription, search.ByKey))
                        {
                            searchHits.Add(new SettingsUiSearchHit(module, group, field));
                        }
                    }
                }
            }

            var customEntries = SettingsUiCustomRegistry.EntriesSnapshot();
            for (int i = 0; i < customEntries.Count; i++)
            {
                var entry = customEntries[i];
                if (entry == null) continue;
                if (SettingsUiSearch.MatchesEntry(SettingsUiCatalog.CategoryLabel(entry.CategoryKey), entry, search.Query,
                        search.ByModule, search.ByTitle, search.ByDescription, search.ByKey))
                {
                    entrySearchHits.Add(entry);
                }
            }

            CollectProfileSearchHits();
        }
        searchCacheRevision = search.Revision;
        searchCacheCatalog = catalogRevision;
    }

    /// <summary>当前档位配置也纳入统一搜索：会话已缓存全部配置模型，这里只做内存匹配（不逐键读盘）。</summary>
    [HideFromIl2Cpp]
    private void CollectProfileSearchHits()
    {
        profileSearchHits.Clear();
        if (!search.IsActive || !search.HasAnyScope) return;
        try
        {
            profileSearchHits.AddRange(ProfileSession.Search(search.Query, search.ByModule, search.ByTitle, search.ByDescription, search.ByKey));
        }
        catch (Exception) { }
    }

    [HideFromIl2Cpp]
    private void BuildSearchItems(float width, ref float y)
    {
        if (!search.HasAnyScope)
        {
            AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, 56f, SearchNoScope);
            return;
        }
        EnsureSearchResults();
        if (searchHits.Count == 0 && entrySearchHits.Count == 0 && profileSearchHits.Count == 0)
        {
            AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, 56f, SearchNoResult);
            return;
        }

        int moduleCount = 0;
        SettingsUiModuleView? previousModule = null;
        for (int i = 0; i < searchHits.Count; i++)
        {
            var module = searchHits[i].Module;
            if (!ReferenceEquals(module, previousModule))
            {
                moduleCount++;
                previousModule = module;
            }
        }
        string summary;
        if (entrySearchHits.Count == 0)
        {
            summary = "命中 " + searchHits.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                      " 项设置 · " + moduleCount.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 个模组";
        }
        else if (searchHits.Count == 0)
        {
            summary = "命中 " + entrySearchHits.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 个功能入口";
        }
        else
        {
            summary = "命中 " + searchHits.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                      " 项设置 · " + moduleCount.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 个模组 · " +
                      entrySearchHits.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 个功能入口";
        }
        if (profileSearchHits.Count > 0)
        {
            summary += " · " + profileSearchHits.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 项当前档位配置";
        }
        AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, 26f, summary);
        y += 6f;

        SettingsUiModuleView? lastModule = null;
        SettingsUiGroup? lastGroup = null;
        for (int i = 0; i < searchHits.Count; i++)
        {
            var hit = searchHits[i];
            if (!ReferenceEquals(hit.Module, lastModule))
            {
                lastModule = hit.Module;
                lastGroup = null;
                if (y > 0f) y += 8f;
                AddItem(SettingsUiItemKind.Heading, 0f, ref y, width, 36f, hit.Module.Name + "  ·  " + hit.Module.CategoryLabel);
                y += 2f;
            }
            if (!ReferenceEquals(hit.Group, lastGroup))
            {
                lastGroup = hit.Group;
                AddGroup(hit.Group.Label, width, ref y);
            }
            AddCompactSetting(hit.Field, width, ref y);
        }

        if (entrySearchHits.Count > 0)
        {
            if (y > 0f) y += 8f;
            AddGroup("功能入口", width, ref y);
            for (int i = 0; i < entrySearchHits.Count; i++)
            {
                AddCustomEntryRow(entrySearchHits[i], width, ref y);
            }
        }

        if (profileSearchHits.Count > 0)
        {
            if (y > 0f) y += 8f;
            AddGroup("当前档位配置（当前存档）", width, ref y);
            for (int i = 0; i < profileSearchHits.Count; i++)
            {
                var hit = profileSearchHits[i];
                AddProfileRow(new SettingsUiItem
                {
                    Kind = SettingsUiItemKind.ProfileSearchHit,
                    Text = hit.Key,
                    SubText = hit.FileName + " · " + (hit.Section.Length > 0 ? "[" + hit.Section + "]" : string.Empty),
                    ProfileValue = ProfileShortValue(hit.DisplayValue),
                    Badge = "定位",
                    ProfileHit = hit,
                }, width, ref y);
            }
        }
    }

    // ------------------------------------------------------------------ 编辑返回与滚动的衔接

    /// <summary>进入/离开编辑器时记录并恢复搜索结果滚动位置；进入编辑器时同时让搜索框失焦（互斥）。</summary>
    [HideFromIl2Cpp]
    private void SyncSearchEditing()
    {
        bool editing = editor.Active;
        if (editing == wasEditing) return;
        if (editing)
        {
            search.Blur();
            searchReturnScroll = search.IsActive ? nav.Scroll : -1f;
        }
        else
        {
            if (search.IsActive && searchReturnScroll >= 0f) pendingSearchScroll = searchReturnScroll;
            searchReturnScroll = -1f;
        }
        wasEditing = editing;
    }

    /// <summary>仅当搜索生效状态切换时回到内容顶部；进入编辑器不算切换，由 SyncSearchEditing 负责恢复滚动。</summary>
    [HideFromIl2Cpp]
    private void SyncSearchMode()
    {
        bool active = search.IsActive;
        if (active == lastSearchActive) return;
        lastSearchActive = active;
        if (!editor.Active) nav.ScrollTo(0f);
    }

    [HideFromIl2Cpp]
    private void ApplyPendingSearchScroll()
    {
        if (pendingSearchScroll < 0f) return;
        float target = pendingSearchScroll;
        pendingSearchScroll = -1f;
        if (search.IsActive && !editor.Active) nav.ScrollTo(target);
    }

    [HideFromIl2Cpp]
    private void ResetSearch()
    {
        search.Reset();
        searchHits.Clear();
        profileSearchHits.Clear();
        searchCacheRevision = -1;
        searchReturnScroll = -1f;
        pendingSearchScroll = -1f;
        wasEditing = false;
        lastSearchActive = false;
    }

    // ------------------------------------------------------------------ 点击与键盘

    [HideFromIl2Cpp]
    private bool HandleSearchBarMouse(Vector2 mouse)
    {
        if (ProfileEditing) return false;
        if (!showSearchBar) return false;
        if (searchBarRect.width <= 0f || !searchBarRect.Contains(mouse)) return false;
        if (searchInputRect.Contains(mouse))
        {
            FocusSearch();
            if (search.Focused) BeginTextDrag(TextTarget.Search,new Rect(searchInputRect.x+8f,searchInputRect.y,Math.Max(1,searchInputRect.width-16f),searchInputRect.height),mouse);
            return true;
        }
        if (searchClearRect.Contains(mouse))
        {
            ClearSearch();
            search.Blur();
            return true;
        }
        for (int i = 0; i < searchScopeRects.Length; i++)
        {
            if (searchScopeRects[i].width > 0f && searchScopeRects[i].Contains(mouse))
            {
                ToggleSearchScope(i);
                return true;
            }
        }
        return true;
    }

    [HideFromIl2Cpp]
    private void FocusSearch()
    {
        if (!SettingsUiSearch.CanFocusSearch(editor.Active || editor.CapturingKey || ProfileEditing)) return;
        if (!showSearchBar) return;
        if (DropdownOpen) CloseDropdown();
        search.Focus();
        ResetCaretBlink();
        SyncImeSession();
    }

    [HideFromIl2Cpp]
    private void ClearSearch()
    {
        bool wasSearching = search.IsActive;
        search.Clear();
        pendingSearchScroll = -1f;
        searchReturnScroll = -1f;
        if (wasSearching) nav.ScrollTo(0f);
    }

    [HideFromIl2Cpp]
    private void ToggleSearchScope(int index)
    {
        switch (index)
        {
            case 0: search.ToggleByModule(); break;
            case 1: search.ToggleByTitle(); break;
            case 2: search.ToggleByDescription(); break;
            case 3: search.ToggleByKey(); break;
        }
    }

    [HideFromIl2Cpp]
    private bool IsSearchScopeOn(int index)
    {
        switch (index)
        {
            case 0: return search.ByModule;
            case 1: return search.ByTitle;
            case 2: return search.ByDescription;
            default: return search.ByKey;
        }
    }

    /// <summary>搜索结果页的键盘处理：先 Ctrl+F 聚焦，再处理焦点内编辑；返回 true 表示事件已消费。</summary>
    [HideFromIl2Cpp]
    private bool HandleSearchKey(Event e)
    {
        var key = e.keyCode;
        var ch = e.character;
        bool mod = e.control || e.command;
        if (mod && key == KeyCode.F)
        {
            FocusSearch();
            e.Use();
            return true;
        }
        if (key == KeyCode.Escape && (search.Focused || search.IsActive))
        {
            ClearSearch();
            search.Blur();
            e.Use();
            return true;
        }
        if (!search.Focused) return false;
        if (TextShortcut(e,search.SelectAll,() => search.SelectedText,search.Backspace)) return true;
        if (mod && key == KeyCode.V)
        {
            try { search.InsertText(GUIUtility.systemCopyBuffer); } catch (Exception) { }
            e.Use();
            return true;
        }
        if (key == KeyCode.Backspace) { search.Backspace(); e.Use(); return true; }
        if (key == KeyCode.Delete) { search.Delete(); e.Use(); return true; }
        if (key == KeyCode.LeftArrow) { search.MoveLeft(); e.Use(); return true; }
        if (key == KeyCode.RightArrow) { search.MoveRight(); e.Use(); return true; }
        if (key == KeyCode.Home) { search.Home(); e.Use(); return true; }
        if (key == KeyCode.End) { search.End(); e.Use(); return true; }
        if (key == KeyCode.PageUp) { nav.PageBy(-1); e.Use(); return true; }
        if (key == KeyCode.PageDown) { nav.PageBy(1); e.Use(); return true; }
        if (key == KeyCode.UpArrow) { nav.ScrollBy(-SettingsUiTheme.RowHeight); e.Use(); return true; }
        if (key == KeyCode.DownArrow) { nav.ScrollBy(SettingsUiTheme.RowHeight); e.Use(); return true; }
        if (key == KeyCode.Tab || key == KeyCode.Return || key == KeyCode.KeypadEnter) { e.Use(); return true; }
        if (!mod && !e.alt && ch != '\0' && !char.IsControl(ch))
        {
            search.Insert(ch);
            e.Use();
            return true;
        }
        if (key != KeyCode.None)
        {
            e.Use();
            return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ 绘制

    [HideFromIl2Cpp]
    private void DrawSearchBar(Vector2 mouse)
    {
        if (!showSearchBar || searchBarRect.width <= 0f || searchBarRect.height <= 0f) return;
        var ink = ToColor(SettingsUiTheme.Ink);
        var muted = ToColor(SettingsUiTheme.Muted);
        var accent = ToColor(SettingsUiTheme.Accent);
        var border = ToColor(SettingsUiTheme.Border);
        var surface = ToColor(SettingsUiTheme.Surface);
        var surfaceHover = ToColor(SettingsUiTheme.SurfaceHover);

        var input = searchInputRect;
        bool inputHover = input.Contains(mouse);
        Fill(input, ToColor(SettingsUiTheme.Base, 1f));
        Border(input, search.Focused || inputHover ? accent : border);
        var textRect = new Rect(input.x + 8f, input.y, Math.Max(0f, input.width - 16f), input.height);
        string comp = search.Focused ? ime.Composition : string.Empty;
        if (!search.Focused && search.Query.Length == 0 && comp.Length == 0)
        {
            Text(textRect, SearchPlaceholder, styleSmall, muted);
        }
        else
        {
            int cursor = Mathf.Clamp(search.Cursor, 0, search.Query.Length);
            string before = search.Query.Substring(0, cursor);
            string withComp = before + comp;
            string display = withComp + search.Query.Substring(cursor);
            try
            {
                float prefixWidth = styleSmall.CalcSize(new GUIContent(withComp)).x;
                float offset = Mathf.Max(0f, prefixWidth - Math.Max(1f, textRect.width - 4f));
                searchTextOffset = offset;
                float caretLocalX = Mathf.Clamp(prefixWidth - offset, 0f, Math.Max(0f, textRect.width - 2f));
                GUI.BeginGroup(textRect);
                try
                {
                    float totalWidth = Math.Max(textRect.width, styleSmall.CalcSize(new GUIContent(display)).x + 4f);
                    if (search.Focused && search.HasSelection && comp.Length == 0) DrawSelection(search.Query,search.SelectionStart,search.SelectionEnd,offset,textRect.width,textRect.height,MeasureSmall,accent);
                    Text(new Rect(-offset, 0f, totalWidth, textRect.height), display, styleSmall, ink);
                    if (search.Focused && CaretVisible()) Fill(new Rect(caretLocalX, 6f, 2f, input.height - 12f), accent);
                }
                finally { GUI.EndGroup(); }
                if (comp.Length > 0) imeCandidateGuiPos = new Vector2(input.x + 8f + caretLocalX, input.yMax - 2f);
            }
            catch (Exception) { }
        }

        bool canClear = search.Query.Length > 0;
        bool clearHover = canClear && searchClearRect.Contains(mouse);
        Fill(searchClearRect, clearHover ? surfaceHover : surface);
        Border(searchClearRect, clearHover ? accent : border);
        Text(searchClearRect, SearchClearLabel, styleCenter, canClear ? (clearHover ? accent : ink) : muted);

        for (int i = 0; i < searchScopeRects.Length; i++)
        {
            var rect = searchScopeRects[i];
            if (rect.width <= 0f) continue;
            bool on = IsSearchScopeOn(i);
            bool hover = rect.Contains(mouse);
            float boxSize = Math.Min(SettingsUiTheme.FontTiny + 6f, Math.Max(0f, rect.width));
            var box = new Rect(rect.x, rect.y + (rect.height - boxSize) * 0.5f, boxSize, boxSize);
            Fill(box, on ? accent : ToColor(SettingsUiTheme.Base, 1f));
            Border(box, on || hover ? accent : border);
            if (on) Text(box, "✓", styleTiny, ToColor(SettingsUiTheme.Base, 1f));
            if (rect.width > boxSize + 4f)
            {
                Text(new Rect(box.xMax + 4f, rect.y, rect.width - boxSize - 4f, rect.height), SearchScopeLabels[i], styleSmall,
                    on || hover ? ink : muted);
            }
        }
    }
}
