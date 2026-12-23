using System;
using System.Collections.Generic;
using System.Globalization;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;

namespace HawCore.SettingsUI;

internal enum SettingsUiDropdownHit
{
    Outside,
    Inside,
    Option,
    Reset,
    Manual,
}

/// <summary>下拉弹层的屏幕几何：Box 为外框，List 为可滚动的选项视口，Footer 为固定的“恢复默认”栏。</summary>
internal readonly record struct SettingsUiDropdownGeometry(SettingsUiRect Box, SettingsUiRect List, SettingsUiRect Footer, float ContentHeight)
{
    internal float ViewportHeight => Math.Max(0f, List.height);
    internal float MaxScroll => Math.Max(0f, ContentHeight - ViewportHeight);

    internal float ScrollRatio(float scroll)
    {
        float max = MaxScroll;
        if (max <= 0f || !float.IsFinite(scroll)) return 0f;
        return Math.Max(0f, Math.Min(1f, scroll / max));
    }

    internal static SettingsUiDropdownGeometry Empty => new(new SettingsUiRect(), new SettingsUiRect(), new SettingsUiRect(), 0f);
}

/// <summary>
/// 锚定下拉弹层的纯几何与写回判定（不依赖 GUI，可离线断言）。
/// 行屏幕坐标 = contentRect + item.Rect - nav.Scroll；弹层右侧对齐该行右缘，底部放不下时自动上翻，
/// 长列表限高后在 List 内滚动；写回只走 SettingsUiField.TryCommit(option.Value, ...)。
/// </summary>
internal static class SettingsUiDropdownLayout
{
    internal const float OptionHeight = 32f;
    internal const float Padding = 4f;
    internal const float FooterHeight = 34f;
    internal const float ManualButtonWidth = 76f;
    internal const float Gap = 2f;
    internal const float ScreenMargin = 8f;
    internal const float MinWidth = 180f;
    internal const float MaxWidth = 360f;
    internal const float MaxBoxHeight = 320f;

    internal static bool CanOpen(SettingsUiField? field)
    {
        return field != null && field.Kind == SettingsUiKind.Choice && field.Options != null && field.Options.Count > 0;
    }

    internal static string OptionLabel(SettingsUiOption option)
    {
        return string.IsNullOrEmpty(option.Label) ? (option.Value ?? string.Empty) : option.Label;
    }

    internal static SettingsUiRect RowScreenRect(SettingsUiRect itemRect, SettingsUiRect contentRect, float scroll)
    {
        return new SettingsUiRect(contentRect.x + itemRect.x, contentRect.y + itemRect.y - scroll, itemRect.width, itemRect.height);
    }

    internal static SettingsUiDropdownGeometry Place(SettingsUiRect rowScreen, int optionCount, SettingsUiRect screen)
    {
        int count = Math.Max(0, optionCount);
        float contentHeight = count * OptionHeight;
        float chrome = Padding * 2f + FooterHeight;
        float desiredHeight = contentHeight + chrome;
        float maxScreenHeight = Math.Max(0f, screen.height - ScreenMargin * 2f);
        float height = Math.Min(desiredHeight, Math.Min(MaxBoxHeight, maxScreenHeight));

        float availableWidth = Math.Max(0f, screen.width - ScreenMargin * 2f);
        float width = ClampAxis(rowScreen.width, MinWidth, MaxWidth);
        width = Math.Min(width, availableWidth);
        float minX = screen.x + ScreenMargin;
        float maxX = screen.xMax - ScreenMargin - width;
        float x = ClampAxis(rowScreen.xMax - width, minX, maxX);

        float minY = screen.y + ScreenMargin;
        float maxY = screen.yMax - ScreenMargin - height;
        float below = rowScreen.yMax + Gap;
        float above = rowScreen.y - Gap - height;
        bool flip = below + height > screen.yMax - ScreenMargin && above >= minY;
        float y = flip ? above : below;
        y = ClampAxis(y, minY, maxY);

        var box = new SettingsUiRect(x, y, width, height);
        float innerWidth = Math.Max(0f, width - Padding * 2f);
        float listHeight = Math.Max(0f, height - Padding * 2f - FooterHeight);
        var list = new SettingsUiRect(box.x + Padding, box.y + Padding, innerWidth, listHeight);
        var footer = new SettingsUiRect(box.x + Padding, box.yMax - Padding - FooterHeight, innerWidth, FooterHeight);
        return new SettingsUiDropdownGeometry(box, list, footer, contentHeight);
    }

    internal static SettingsUiRect OptionRect(SettingsUiDropdownGeometry geometry, int index, float scroll)
    {
        return new SettingsUiRect(geometry.List.x, geometry.List.y + index * OptionHeight - scroll, geometry.List.width, OptionHeight);
    }

    /// <summary>Footer 左侧恢复默认/状态区；与右侧手动输入按钮区严格相邻不重叠，供命中与绘制共用。</summary>
    internal static SettingsUiRect ResetZone(SettingsUiDropdownGeometry geometry)
    {
        var footer = geometry.Footer;
        float width = Math.Max(0f, footer.width);
        float manual = Math.Min(ManualButtonWidth, width);
        return new SettingsUiRect(footer.x, footer.y, width - manual, footer.height);
    }

    /// <summary>Footer 右侧醒目「手动输入」按钮区；与左侧 ResetZone 共用同一切分几何。</summary>
    internal static SettingsUiRect ManualZone(SettingsUiDropdownGeometry geometry)
    {
        var footer = geometry.Footer;
        float width = Math.Max(0f, footer.width);
        float manual = Math.Min(ManualButtonWidth, width);
        return new SettingsUiRect(footer.x + width - manual, footer.y, manual, footer.height);
    }

    internal static SettingsUiDropdownHit HitTest(SettingsUiDropdownGeometry geometry, SettingsUiPoint mouse, float scroll,
        int optionCount, out int optionIndex, out bool onReset)
    {
        optionIndex = -1;
        onReset = false;
        if (!geometry.Box.Contains(mouse)) return SettingsUiDropdownHit.Outside;
        if (geometry.Footer.Contains(mouse))
        {
            if (ManualZone(geometry).Contains(mouse)) return SettingsUiDropdownHit.Manual;
            if (ResetZone(geometry).Contains(mouse))
            {
                onReset = true;
                return SettingsUiDropdownHit.Reset;
            }
            return SettingsUiDropdownHit.Inside;
        }
        if (!geometry.List.Contains(mouse)) return SettingsUiDropdownHit.Inside;
        if (!float.IsFinite(scroll)) scroll = 0f;
        float localY = mouse.y - geometry.List.y + scroll;
        int index = (int)Math.Floor(localY / OptionHeight);
        if (index < 0 || index >= optionCount) return SettingsUiDropdownHit.Inside;
        optionIndex = index;
        return SettingsUiDropdownHit.Option;
    }

    internal static int CurrentIndex(SettingsUiField? field)
    {
        if (field == null) return -1;
        var options = field.Options;
        if (options == null || options.Count == 0) return -1;
        string raw = string.Empty;
        try { raw = Convert.ToString(field.CurrentValue, CultureInfo.InvariantCulture) ?? string.Empty; }
        catch (Exception) { raw = string.Empty; }
        if (raw.Length > 0)
        {
            for (int i = 0; i < options.Count; i++)
            {
                if (string.Equals(options[i].Value, raw, StringComparison.OrdinalIgnoreCase)) return i;
            }
        }
        string display = string.Empty;
        try { display = field.DisplayValue ?? string.Empty; }
        catch (Exception) { display = string.Empty; }
        for (int i = 0; i < options.Count; i++)
        {
            if (string.Equals(options[i].Label, display, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    internal static int MoveIndex(int activeIndex, int delta, int optionCount)
    {
        if (optionCount <= 0) return -1;
        int current = activeIndex < 0 ? 0 : Math.Min(activeIndex, optionCount - 1);
        return Math.Max(0, Math.Min(optionCount - 1, current + delta));
    }

    internal static float ClampScroll(float scroll, int optionCount, float viewportHeight)
    {
        float max = Math.Max(0f, Math.Max(0, optionCount) * OptionHeight - Math.Max(0f, viewportHeight));
        if (!float.IsFinite(scroll)) scroll = 0f;
        return Math.Max(0f, Math.Min(max, scroll));
    }

    internal static float ScrollForActive(int activeIndex, float scroll, float viewportHeight, int optionCount)
    {
        float result = ClampScroll(scroll, optionCount, viewportHeight);
        if (activeIndex < 0 || optionCount <= 0 || viewportHeight <= 0f) return result;
        int index = Math.Min(activeIndex, optionCount - 1);
        float top = index * OptionHeight;
        float bottom = top + OptionHeight;
        if (top < result) result = top;
        else if (bottom > result + viewportHeight) result = bottom - viewportHeight;
        return ClampScroll(result, optionCount, viewportHeight);
    }

    /// <summary>按模块 + 分组 + 键名精确找回当前刷新后的字段，避免同名键串到别的模块/分组。</summary>
    internal static SettingsUiField? FindField(IReadOnlyList<SettingsUiModuleView>? modules, string? moduleId, string? section, string? key)
    {
        if (modules == null || string.IsNullOrEmpty(moduleId) || section == null || string.IsNullOrEmpty(key)) return null;
        for (int i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            if (module == null || !string.Equals(module.Id, moduleId, StringComparison.Ordinal)) continue;
            var groups = module.Groups;
            for (int g = 0; g < groups.Count; g++)
            {
                var group = groups[g];
                if (!string.Equals(group.Section, section, StringComparison.Ordinal)) continue;
                var fields = group.Fields;
                for (int f = 0; f < fields.Count; f++)
                {
                    if (string.Equals(fields[f].KeyRaw, key, StringComparison.Ordinal)) return fields[f];
                }
            }
        }
        return null;
    }

    /// <summary>选择项写回：必须走 field.TryCommit(option.Value, ...)，保留字段类型校验与错误信息。</summary>
    internal static bool TryCommitOption(SettingsUiField? field, SettingsUiOption option, out bool changed, out string error)
    {
        changed = false;
        error = string.Empty;
        if (field == null)
        {
            error = SettingsUiStrings.SaveFailed;
            return false;
        }
        if (field.Kind != SettingsUiKind.Choice)
        {
            error = SettingsUiStrings.UnsupportedSetting;
            return false;
        }
        var options = field.Options;
        bool listed = false;
        if (options != null)
        {
            for (int i = 0; i < options.Count; i++)
            {
                if (string.Equals(options[i].Value, option.Value, StringComparison.OrdinalIgnoreCase))
                {
                    listed = true;
                    break;
                }
            }
        }
        if (!listed)
        {
            error = SettingsUiStrings.ErrorChoice;
            return false;
        }
        return field.TryCommit(option.Value, out error, out changed);
    }

    private static float ClampAxis(float value, float min, float max)
    {
        if (max < min) return min;
        return Math.Max(min, Math.Min(max, value));
    }
}

/// <summary>下拉弹层的打开状态、键盘活动项与滚动偏移（纯状态，便于离线边界断言）。</summary>
internal sealed class SettingsUiDropdownState
{
    internal bool IsOpen { get; private set; }
    internal string ModuleId { get; private set; } = string.Empty;
    internal string Section { get; private set; } = string.Empty;
    internal string Key { get; private set; } = string.Empty;
    internal SettingsUiRect Anchor { get; private set; }
    internal SettingsUiDropdownGeometry Geometry { get; private set; } = SettingsUiDropdownGeometry.Empty;
    internal int ActiveIndex { get; private set; } = -1;
    internal float Scroll { get; private set; }
    internal string Error { get; private set; } = string.Empty;

    internal bool Open(SettingsUiField? field, SettingsUiRect anchorScreen, SettingsUiRect screen, int optionCount)
    {
        if (!SettingsUiDropdownLayout.CanOpen(field) || field == null || optionCount <= 0)
        {
            Close();
            return false;
        }
        ModuleId = field.ModuleId ?? string.Empty;
        Section = SafeSection(field);
        Key = SafeKey(field);
        Anchor = anchorScreen;
        Error = string.Empty;
        Geometry = SettingsUiDropdownLayout.Place(anchorScreen, optionCount, screen);
        ActiveIndex = SettingsUiDropdownLayout.CurrentIndex(field);
        if (ActiveIndex < 0) ActiveIndex = 0;
        if (ActiveIndex >= optionCount) ActiveIndex = optionCount - 1;
        Scroll = SettingsUiDropdownLayout.ScrollForActive(ActiveIndex, 0f, Geometry.ViewportHeight, optionCount);
        IsOpen = true;
        return true;
    }

    internal void Close()
    {
        IsOpen = false;
        ModuleId = string.Empty;
        Section = string.Empty;
        Key = string.Empty;
        Anchor = new SettingsUiRect();
        Geometry = SettingsUiDropdownGeometry.Empty;
        ActiveIndex = -1;
        Scroll = 0f;
        Error = string.Empty;
    }

    internal void SetGeometry(SettingsUiDropdownGeometry geometry, int optionCount)
    {
        Geometry = geometry;
        if (optionCount <= 0)
        {
            ActiveIndex = -1;
            Scroll = 0f;
            return;
        }
        if (ActiveIndex < 0) ActiveIndex = 0;
        if (ActiveIndex >= optionCount) ActiveIndex = optionCount - 1;
        Scroll = SettingsUiDropdownLayout.ClampScroll(Scroll, optionCount, geometry.ViewportHeight);
    }

    internal void ScrollBy(float delta, int optionCount)
    {
        if (!IsOpen || !float.IsFinite(delta) || delta == 0f) return;
        Scroll = SettingsUiDropdownLayout.ClampScroll(Scroll + delta, optionCount, Geometry.ViewportHeight);
    }

    internal void MoveActive(int delta, int optionCount)
    {
        if (!IsOpen || optionCount <= 0) return;
        ActiveIndex = SettingsUiDropdownLayout.MoveIndex(ActiveIndex, delta, optionCount);
        Scroll = SettingsUiDropdownLayout.ScrollForActive(ActiveIndex, Scroll, Geometry.ViewportHeight, optionCount);
    }

    internal void SetActive(int index, int optionCount)
    {
        if (!IsOpen || optionCount <= 0) return;
        ActiveIndex = index < 0 ? 0 : Math.Min(index, optionCount - 1);
        Scroll = SettingsUiDropdownLayout.ScrollForActive(ActiveIndex, Scroll, Geometry.ViewportHeight, optionCount);
    }

    internal void SetError(string? error)
    {
        Error = error ?? string.Empty;
    }

    internal void ClearError() => Error = string.Empty;

    private static string SafeSection(SettingsUiField field)
    {
        try { return field.Section ?? string.Empty; }
        catch (Exception) { return string.Empty; }
    }

    private static string SafeKey(SettingsUiField field)
    {
        try { return field.KeyRaw ?? string.Empty; }
        catch (Exception) { return string.Empty; }
    }
}

public sealed partial class SettingsUiBehaviour
{
    private readonly SettingsUiDropdownState dropdown = new();

    /// <summary>下拉弹层是否打开；仅供主文件接线判断优先处理与阻止背景。</summary>
    private bool DropdownOpen
    {
        [HideFromIl2Cpp]
        get { return dropdown.IsOpen; }
    }

    /// <summary>仅 Choice 且有选项的字段打开锚定下拉；Toggle/KeyBinding 等返回 false 保持原路径。</summary>
    [HideFromIl2Cpp]
    private bool TryOpenDropdown(SettingsUiItem item)
    {
        var field = item?.Field;
        if (field == null || !SettingsUiDropdownLayout.CanOpen(field)) return false;
        var row = SettingsUiDropdownLayout.RowScreenRect(item!.Rect, contentRect, nav.Scroll);
        return dropdown.Open(field, row, DropdownScreenRect(), field.Options!.Count);
    }

    /// <summary>打开时始终消费点击：选项选择、恢复默认、空白/外部关闭且不穿透到背景。</summary>
    [HideFromIl2Cpp]
    private bool HandleDropdownClick(Vector2 mouse)
    {
        if (!dropdown.IsOpen) return false;
        var field = CurrentDropdownField();
        if (field == null || field.Options.Count == 0)
        {
            CloseDropdown();
            return true;
        }
        var geometry = LayoutDropdown(field);
        var hit = SettingsUiDropdownLayout.HitTest(geometry, mouse, dropdown.Scroll, field.Options.Count, out int index, out _);
        if (hit == SettingsUiDropdownHit.Outside)
        {
            CloseDropdown();
            return true;
        }
        if (hit == SettingsUiDropdownHit.Reset)
        {
            ResetDropdown(field);
            return true;
        }
        if (hit == SettingsUiDropdownHit.Manual)
        {
            // 右侧按钮：先关闭弹层并消费这次点击，再进入旧手填编辑器路径（字段来自最新目录快照，不触碰搜索状态）。
            CloseDropdown();
            editor.Begin(field);
            toast = string.Empty;
            return true;
        }
        if (hit == SettingsUiDropdownHit.Option) CommitDropdownOption(field, index);
        return true;

    }

    /// <summary>上/下/Home/End 移动活动项并滚动跟随，回车选择，Esc 关闭；其余按键也吞掉以免穿透背景导航。</summary>
    [HideFromIl2Cpp]
    private bool HandleDropdownKey(Event e)
    {
        if (e == null || !dropdown.IsOpen) return false;
        if (editor.Active)
        {
            // 编辑器（含 KeyBinding 捕获）优先；收起弹层并把事件交回编辑器路径。
            CloseDropdown();
            return false;
        }
        if (e.type != EventType.KeyDown) return false;
        var field = CurrentDropdownField();
        int count = field?.Options.Count ?? 0;
        if (field == null || count == 0)
        {
            CloseDropdown();
            e.Use();
            return true;
        }
        switch (e.keyCode)
        {
            case KeyCode.UpArrow:
                dropdown.MoveActive(-1, count);
                break;
            case KeyCode.DownArrow:
                dropdown.MoveActive(1, count);
                break;
            case KeyCode.Home:
                dropdown.SetActive(0, count);
                break;
            case KeyCode.End:
                dropdown.SetActive(count - 1, count);
                break;
            case KeyCode.Return:
            case KeyCode.KeypadEnter:
                CommitDropdownOption(field, dropdown.ActiveIndex);
                break;
            case KeyCode.Escape:
                CloseDropdown();
                break;
        }
        e.Use();
        return true;
    }

    /// <summary>delta 为 nativeWheel.Sample 的带符号像素（向下为正）。打开时先滚动弹层并阻止背景滚动。</summary>
    [HideFromIl2Cpp]
    private bool HandleDropdownWheel(float delta)
    {
        if (!dropdown.IsOpen) return false;
        if (float.IsFinite(delta) && delta != 0f)
        {
            var field = CurrentDropdownField();
            int count = field?.Options.Count ?? 0;
            if (count > 0) dropdown.ScrollBy(delta, count);
        }
        return true;
    }

    /// <summary>在内容组外、自绘指针之前调用：只绘制，不消费事件。</summary>
    [HideFromIl2Cpp]
    private void DrawDropdown(Vector2 mouse)
    {
        if (!dropdown.IsOpen) return;
        var field = CurrentDropdownField();
        if (field == null || field.Options.Count == 0) return;
        var options = field.Options;
        int count = options.Count;
        var geometry = LayoutDropdown(field);
        if (geometry.Box.width <= 0f || geometry.Box.height <= 0f) return;

        var ink = ToColor(SettingsUiTheme.Ink);
        var muted = ToColor(SettingsUiTheme.Muted);
        var accent = ToColor(SettingsUiTheme.Accent);
        var border = ToColor(SettingsUiTheme.Border);
        var surface = ToColor(SettingsUiTheme.Surface);
        var surfaceHover = ToColor(SettingsUiTheme.SurfaceHover);
        var selected = ToColor(SettingsUiTheme.SurfaceSelected);

        Fill(geometry.Box, ToColor(SettingsUiTheme.Surface, 0.99f));
        Border(geometry.Box, accent);

        int current = SettingsUiDropdownLayout.CurrentIndex(field);
        int hoverIndex = -1;
        bool resetHover = false;
        bool manualHover = false;
        var hit = SettingsUiDropdownLayout.HitTest(geometry, mouse, dropdown.Scroll, count, out int hitIndex, out _);
        if (hit == SettingsUiDropdownHit.Option) hoverIndex = hitIndex;
        else if (hit == SettingsUiDropdownHit.Reset) resetHover = true;
        else if (hit == SettingsUiDropdownHit.Manual) manualHover = true;

        if (geometry.List.height > 0f && geometry.List.width > 0f)
        {
            float scroll = dropdown.Scroll;
            float scrollbarReserve = geometry.MaxScroll > 0f ? 10f : 0f;
            GUI.BeginGroup(geometry.List);
            try
            {
                int first = Math.Max(0, (int)(scroll / SettingsUiDropdownLayout.OptionHeight));
                int last = Math.Min(count - 1, (int)((scroll + geometry.List.height) / SettingsUiDropdownLayout.OptionHeight));
                for (int i = first; i <= last; i++)
                {
                    var row = new Rect(1f, i * SettingsUiDropdownLayout.OptionHeight - scroll,
                        geometry.List.width - 2f - scrollbarReserve, SettingsUiDropdownLayout.OptionHeight - 2f);
                    bool isCurrent = i == current;
                    bool isActive = i == dropdown.ActiveIndex;
                    bool isHover = i == hoverIndex;
                    if (isCurrent)
                    {
                        Fill(row, selected);
                        Border(row, accent);
                        Fill(new Rect(row.x, row.y, 3f, row.height), accent);
                    }
                    else if (isActive || isHover)
                    {
                        Fill(row, surfaceHover);
                        Border(row, isHover ? accent : border);
                    }
                    Text(new Rect(row.x + 12f, row.y, row.width - 38f, row.height), SettingsUiDropdownLayout.OptionLabel(options[i]),
                        isCurrent ? styleBold : styleSmall, isCurrent ? accent : ink);
                    if (isCurrent)
                    {
                        Text(new Rect(row.xMax - 24f, row.y, 20f, row.height), "✓", styleCenter, accent);
                    }
                }
            }
            finally { GUI.EndGroup(); }

            if (geometry.MaxScroll > 0f)
            {
                var track = new Rect(geometry.Box.xMax - SettingsUiDropdownLayout.Padding - 6f, geometry.List.y, 6f, geometry.List.height);
                Fill(track, ToColor(SettingsUiTheme.Base, 1f));
                float thumbHeight = Math.Max(20f, geometry.List.height * (geometry.List.height / Math.Max(1f, geometry.ContentHeight)));
                thumbHeight = Math.Min(thumbHeight, geometry.List.height);
                float ratio = geometry.ScrollRatio(dropdown.Scroll);
                var thumb = new Rect(track.x, geometry.List.y + (geometry.List.height - thumbHeight) * ratio, track.width, thumbHeight);
                Fill(thumb, accent);
            }

            Fill(new Rect(geometry.Box.x + SettingsUiDropdownLayout.Padding, geometry.Footer.y - 2f,
                geometry.Box.width - SettingsUiDropdownLayout.Padding * 2f, 1f), border);

            var resetRect = SettingsUiDropdownLayout.ResetZone(geometry);
            var manualRect = SettingsUiDropdownLayout.ManualZone(geometry);
            Fill(resetRect, resetHover ? surfaceHover : surface);
            Border(resetRect, resetHover ? accent : border);
            string footerText = dropdown.Error.Length > 0
                ? dropdown.Error
                : SettingsUiStrings.ActionReset + "  ·  " + SettingsUiStrings.DefaultLabel + "：" + field.DefaultDisplay;
            if (resetRect.width > 16f)
            {
                Text(new Rect(resetRect.x + 8f, resetRect.y, resetRect.width - 16f, resetRect.height), footerText, styleSmall,
                    dropdown.Error.Length > 0 ? ToColor(SettingsUiTheme.Danger) : resetHover ? accent : muted);
            }
            if (manualRect.width > 4f)
            {
                var manualButton = new Rect(manualRect.x + 2f, manualRect.y + 2f, manualRect.width - 4f, manualRect.height - 4f);
                Fill(manualButton, manualHover ? ToColor(SettingsUiTheme.Accent, 0.82f) : accent);
                Border(manualButton, manualHover ? ink : accent);
                Text(manualButton, "手动输入", styleCenter, ToColor(SettingsUiTheme.Base, 1f));
            }
        }
    }

    [HideFromIl2Cpp]
    private void CloseDropdown()
    {
        dropdown.Close();
    }

    [HideFromIl2Cpp]
    private static SettingsUiRect DropdownScreenRect()
    {
        return new SettingsUiRect(0f, 0f, Screen.width, Screen.height);
    }

    [HideFromIl2Cpp]
    private SettingsUiField? CurrentDropdownField()
    {
        if (!dropdown.IsOpen) return null;
        // 每次按「模块 + 分组 + 键名」从最新目录快照解析，刷新替换字段实例后仍落到原配置项。
        return SettingsUiDropdownLayout.FindField(modules, dropdown.ModuleId, dropdown.Section, dropdown.Key);
    }

    [HideFromIl2Cpp]
    private SettingsUiDropdownGeometry LayoutDropdown(SettingsUiField field)
    {
        var geometry = SettingsUiDropdownLayout.Place(dropdown.Anchor, field.Options.Count, DropdownScreenRect());
        dropdown.SetGeometry(geometry, field.Options.Count);
        return geometry;
    }

    [HideFromIl2Cpp]
    private void CommitDropdownOption(SettingsUiField field, int index)
    {
        if (index < 0 || index >= field.Options.Count) return;
        var option = field.Options[index];
        if (SettingsUiDropdownLayout.TryCommitOption(field, option, out bool changed, out string error))
        {
            CloseDropdown();
            ShowToast(changed ? SettingsUiStrings.Saved : SettingsUiStrings.NoChange, false);
            RefreshCatalog();
        }
        else
        {
            string message = string.IsNullOrEmpty(error) ? SettingsUiStrings.SaveFailed : error;
            dropdown.SetError(message);
            ShowToast(message, true);
        }
    }

    [HideFromIl2Cpp]
    private void ResetDropdown(SettingsUiField field)
    {
        if (field.ResetToDefault(out string error, out bool changed))
        {
            ShowToast(changed ? SettingsUiStrings.ResetDone : SettingsUiStrings.NoChange, false);
            RefreshCatalog();
            var live = CurrentDropdownField() ?? field;
            dropdown.ClearError();
            dropdown.SetActive(SettingsUiDropdownLayout.CurrentIndex(live), live.Options.Count);
        }
        else
        {
            string message = string.IsNullOrEmpty(error) ? SettingsUiStrings.SaveFailed : error;
            dropdown.SetError(message);
            ShowToast(message, true);
        }
    }
}
