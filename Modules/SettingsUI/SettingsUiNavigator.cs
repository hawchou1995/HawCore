using System;
using System.Collections.Generic;

namespace HawCore.SettingsUI;

internal enum SettingsUiLevel
{
    Root,
    Category,
    Module,
}

/// <summary>分类 → 模组 → 分组配置 的三级导航与滚动状态（纯逻辑）。</summary>
internal sealed class SettingsUiNavigator
{
    private float viewportHeight;
    private float contentHeight;

    internal bool IsOpen { get; private set; }
    internal SettingsUiLevel Level { get; private set; } = SettingsUiLevel.Root;
    internal string CategoryKey { get; private set; } = string.Empty;
    internal string CategoryLabel { get; private set; } = string.Empty;
    internal string ModuleId { get; private set; } = string.Empty;
    internal float Scroll { get; private set; }
    internal float ViewportHeight => viewportHeight;
    internal float ContentHeight => contentHeight;
    internal float MaxScroll => Math.Max(0f, contentHeight - Math.Max(0f, viewportHeight));

    internal void Open()
    {
        IsOpen = true;
        Level = SettingsUiLevel.Root;
        CategoryKey = string.Empty;
        CategoryLabel = string.Empty;
        ModuleId = string.Empty;
        Scroll = 0f;
        contentHeight = 0f;
    }

    internal void Close()
    {
        IsOpen = false;
        Level = SettingsUiLevel.Root;
        CategoryKey = string.Empty;
        CategoryLabel = string.Empty;
        ModuleId = string.Empty;
        Scroll = 0f;
        contentHeight = 0f;
    }

    internal void EnterCategory(string categoryKey, string categoryLabel)
    {
        Level = SettingsUiLevel.Category;
        CategoryKey = categoryKey ?? string.Empty;
        CategoryLabel = categoryLabel ?? string.Empty;
        ModuleId = string.Empty;
        Scroll = 0f;
    }

    internal void EnterModule(string moduleId)
    {
        Level = SettingsUiLevel.Module;
        ModuleId = moduleId ?? string.Empty;
        Scroll = 0f;
    }

    /// <summary>返回上一级；已在根级时返回 false，由调用方关闭面板。</summary>
    internal bool Back()
    {
        if (Level == SettingsUiLevel.Module)
        {
            Level = SettingsUiLevel.Category;
            ModuleId = string.Empty;
            Scroll = 0f;
            return true;
        }
        if (Level == SettingsUiLevel.Category)
        {
            Level = SettingsUiLevel.Root;
            CategoryKey = string.Empty;
            CategoryLabel = string.Empty;
            Scroll = 0f;
            return true;
        }
        return false;
    }

    internal void GoRoot()
    {
        Level = SettingsUiLevel.Root;
        CategoryKey = string.Empty;
        CategoryLabel = string.Empty;
        ModuleId = string.Empty;
        Scroll = 0f;
    }

    internal IReadOnlyList<string> Breadcrumb(string rootTitle, string moduleName = "")
    {
        var items = new List<string> { rootTitle };
        if (Level != SettingsUiLevel.Root)
        {
            items.Add(string.IsNullOrEmpty(CategoryLabel) ? rootTitle : CategoryLabel);
        }
        if (Level == SettingsUiLevel.Module && !string.IsNullOrEmpty(moduleName))
        {
            items.Add(moduleName);
        }
        return items;
    }

    internal void SetViewport(float height)
    {
        viewportHeight = Math.Max(0f, height);
        Clamp();
    }

    internal void SetContentHeight(float height)
    {
        contentHeight = Math.Max(0f, height);
        Clamp();
    }

    internal void ScrollBy(float delta)
    {
        ScrollTo(Scroll + delta);
    }

    internal void ScrollTo(float value)
    {
        Scroll = Math.Max(0f, Math.Min(MaxScroll, value));
    }

    internal void PageBy(int direction)
    {
        var page = Math.Max(SettingsUiTheme.RowHeight, viewportHeight * 0.85f);
        ScrollBy(direction >= 0 ? page : -page);
    }

    internal void Home() => ScrollTo(0f);

    internal void End() => ScrollTo(MaxScroll);

    /// <summary>确保内容区 [top, top+height) 位于视口内。</summary>
    internal void EnsureVisible(float top, float height)
    {
        var bottom = top + Math.Max(0f, height);
        if (top < Scroll) ScrollTo(top);
        else if (bottom > Scroll + viewportHeight) ScrollTo(bottom - viewportHeight);
    }

    internal float ScrollRatio => MaxScroll <= 0f ? 0f : Scroll / MaxScroll;

    internal void ScrollToRatio(float ratio)
    {
        var clamped = Math.Max(0f, Math.Min(1f, ratio));
        ScrollTo(clamped * MaxScroll);
    }

    private void Clamp()
    {
        if (Scroll > MaxScroll) Scroll = MaxScroll;
        if (Scroll < 0f) Scroll = 0f;
    }
}
