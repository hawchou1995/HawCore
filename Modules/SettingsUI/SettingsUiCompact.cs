using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;

namespace HawCore.SettingsUI;

/// <summary>
/// 紧凑设置行与标题浮层的纯几何逻辑（不依赖 GUI，可离线断言）。
/// 所有命中都在内容坐标系内完成，屏幕光标只在进入时减去内容原点并叠加一次滚动偏移。
/// </summary>
internal static class SettingsUiCompactLayout
{
    internal const float RowHeight = 44f;
    internal const float RowStride = 46f;
    internal const float MaxCompactRowHeight = RowHeight;
    internal const float GroupGapAbove = 6f;
    internal const float GroupGapBelow = 2f;
    internal const float GroupMinTextHeight = SettingsUiTheme.FontBody + 7f;

    internal const float PadLeft = 14f;
    internal const float PadRight = 10f;
    internal const float ValueGap = 12f;
    internal const float MinTitleWidth = 44f;
    internal const float MinValueWidth = 64f;
    internal const float MaxValueWidth = 278f;
    internal const float ValueRatio = 0.40f;

    internal const float ChevronWidth = 22f;
    internal const float ChevronGap = 4f;
    internal const string ChoiceIndicator = "▼";

    internal const float ScrollbarHitWidth = 12f;

    internal const float TooltipMaxWidth = 460f;
    internal const float TooltipScreenMargin = 8f;
    internal const float TooltipGap = 10f;
    internal const float TooltipPad = 10f;
    internal const float TooltipTitleGap = 6f;

    internal static SettingsUiItem CreateItem(SettingsUiField field, float width, float y)
    {
        bool toggle = field.Kind == SettingsUiKind.Toggle;
        bool on = toggle && field.CurrentValue is bool enabled && enabled;
        return new SettingsUiItem
        {
            Kind = SettingsUiItemKind.Field,
            Rect = new SettingsUiRect(0f, y, Math.Max(0f, width), RowHeight),
            Text = field.Label,
            SubText = string.Empty,
            Field = field,
            Tone = toggle ? (on ? SettingsUiTone.On : SettingsUiTone.Off) : SettingsUiTone.Neutral,
            Disabled = field.Kind == SettingsUiKind.Unsupported,
        };
    }

    internal static float NextY(float y) => y + RowStride;

    /// <summary>两页共用的章节标题几何：完整 Theme.GroupHeight，上方间距多于下方。</summary>
    internal static SettingsUiItem CreateGroup(string label, float width, float y)
    {
        return new SettingsUiItem
        {
            Kind = SettingsUiItemKind.Group,
            Rect = new SettingsUiRect(0f, y, Math.Max(0f, width), SettingsUiTheme.GroupHeight),
            Text = label ?? string.Empty,
            SubText = string.Empty,
        };
    }

    internal static SettingsUiRect GroupTextRect(SettingsUiRect rect) => rect;

    internal static bool UsesDropdownIndicator(SettingsUiField? field)
        => field != null && field.Kind == SettingsUiKind.Choice;

    internal static bool IsCompactRow(SettingsUiItem item)
    {
        return item.Kind == SettingsUiItemKind.Field &&
               item.Rect.height > 0f &&
               item.Rect.height <= MaxCompactRowHeight + 0.01f;
    }

    internal static SettingsUiPoint ToContentPointer(SettingsUiPoint screenMouse, SettingsUiRect contentRect, float scroll)
    {
        return new SettingsUiPoint(screenMouse.x - contentRect.x, screenMouse.y - contentRect.y + scroll);
    }

    internal static bool IsScrollbarZone(SettingsUiPoint mouse, SettingsUiRect contentRect, bool hasScroll)
    {
        if (!hasScroll) return false;
        if (mouse.y < contentRect.y || mouse.y > contentRect.yMax) return false;
        return mouse.x >= contentRect.xMax - ScrollbarHitWidth && mouse.x <= contentRect.xMax;
    }

    internal static SettingsUiRect TitleRect(SettingsUiRect row)
    {
        SplitRow(row, out var title, out _);
        return title;
    }

    internal static SettingsUiRect ValueRect(SettingsUiRect row)
    {
        SplitRow(row, out _, out var value);
        return value;
    }

    internal static SettingsUiRect ValueTextRect(SettingsUiRect row, bool choice)
    {
        var value = ValueRect(row);
        if (!choice) return value;
        float chevron = Math.Min(ChevronWidth, value.width);
        float textWidth = Math.Max(0f, value.width - chevron - (value.width > chevron ? ChevronGap : 0f));
        return new SettingsUiRect(value.x, value.y, textWidth, value.height);
    }

    internal static SettingsUiRect ChevronRect(SettingsUiRect row)
    {
        var value = ValueRect(row);
        float chevron = Math.Min(ChevronWidth, value.width);
        return new SettingsUiRect(value.xMax - chevron, value.y, chevron, value.height);
    }

    private static void SplitRow(SettingsUiRect row, out SettingsUiRect title, out SettingsUiRect value)
    {
        float innerWidth = Math.Max(0f, row.width - PadLeft - PadRight);
        float gap = Math.Min(ValueGap, innerWidth * 0.15f);
        float valueWidth = Math.Max(MinValueWidth, Math.Min(MaxValueWidth, innerWidth * ValueRatio));
        float maxValueWidth = Math.Max(0f, innerWidth - MinTitleWidth - gap);
        valueWidth = Math.Min(valueWidth, maxValueWidth);
        float titleWidth = Math.Max(0f, innerWidth - gap - valueWidth);
        title = new SettingsUiRect(row.x + PadLeft, row.y, titleWidth, row.height);
        value = new SettingsUiRect(row.xMax - PadRight - valueWidth, row.y, valueWidth, row.height);
    }

    /// <summary>在内容坐标系内查找可见紧凑行的左侧标题命中；valueRect 与行外区域不命中。</summary>
    internal static bool TryFindTitleHit(SettingsUiPoint contentPointer, SettingsUiRect visibleContent, IReadOnlyList<SettingsUiItem> items,
        out SettingsUiItem? target)
    {
        target = null;
        if (!visibleContent.Contains(contentPointer)) return false;
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var item = items[i];
            if (item.Rect.yMax <= visibleContent.y || item.Rect.y >= visibleContent.yMax) continue;
            SettingsUiRect title;
            if (IsCompactRow(item)) title = TitleRect(item.Rect);
            else if (!SettingsUiProfileRowLayout.TryTooltipTitle(item, out title)) continue;
            if (title.Contains(contentPointer))
            {
                target = item;
                return true;
            }
        }
        return false;
    }

    internal static float TooltipBoxWidth(float boundsWidth)
    {
        float available = boundsWidth - TooltipScreenMargin * 2f;
        if (available <= 0f) return 0f;
        return Math.Min(TooltipMaxWidth, available);
    }

    internal static float TooltipWrapWidth(float boxWidth) => Math.Max(1f, boxWidth - TooltipPad * 2f);

    internal static float TooltipBoxHeight(float titleHeight, float helpHeight)
    {
        float height = TooltipPad * 2f + Math.Max(0f, titleHeight);
        if (helpHeight > 0f) height += TooltipTitleGap + helpHeight;
        return height;
    }

    internal static SettingsUiTooltipLayout PlaceTooltip(SettingsUiPoint anchor, float titleHeight, float helpHeight, SettingsUiRect bounds,
        float? requestedWidth = null, bool clampHeight = false)
    {
        float boxWidth = requestedWidth.HasValue
            ? Math.Min(requestedWidth.Value, Math.Max(0f, bounds.width - TooltipScreenMargin * 2f))
            : TooltipBoxWidth(bounds.width);
        if (boxWidth <= 0f) return SettingsUiTooltipLayout.Empty;
        if (clampHeight)
        {
            float available = bounds.height - 2f * TooltipScreenMargin - 2f * TooltipPad;
            if (available <= 0f) return SettingsUiTooltipLayout.Empty;
            titleHeight = Math.Min(titleHeight, available);
            helpHeight = Math.Min(helpHeight, Math.Max(0f, available - titleHeight - TooltipTitleGap));
        }
        float boxHeight = TooltipBoxHeight(titleHeight, helpHeight);
        float minX = bounds.x + TooltipScreenMargin;
        float maxX = bounds.xMax - TooltipScreenMargin - boxWidth;
        float minY = bounds.y + TooltipScreenMargin;
        float maxY = bounds.yMax - TooltipScreenMargin - boxHeight;

        float x = anchor.x + TooltipGap;
        if (x > maxX) x = anchor.x - TooltipGap - boxWidth;
        x = ClampAxis(x, minX, maxX);

        float y = anchor.y + TooltipGap;
        if (y > maxY) y = anchor.y - TooltipGap - boxHeight;
        y = ClampAxis(y, minY, maxY);

        return LayoutTooltip(new SettingsUiRect(x, y, boxWidth, boxHeight), titleHeight, helpHeight);
    }

    internal static SettingsUiTooltipLayout LayoutTooltip(SettingsUiRect box, float titleHeight, float helpHeight)
    {
        float innerWidth = TooltipWrapWidth(box.width);
        var title = new SettingsUiRect(box.x + TooltipPad, box.y + TooltipPad, innerWidth, Math.Max(0f, titleHeight));
        float helpY = title.yMax + (helpHeight > 0f ? TooltipTitleGap : 0f);
        var help = new SettingsUiRect(box.x + TooltipPad, helpY, innerWidth, Math.Max(0f, helpHeight));
        return new SettingsUiTooltipLayout(box, title, help);
    }

    private static float ClampAxis(float value, float min, float max)
    {
        if (max < min) return min;
        return Math.Max(min, Math.Min(max, value));
    }

    /// <summary>GUIStyle.CalcHeight 不可用时的兜底测量；按字符估算，不截断行数。</summary>
    internal static float FallbackTextHeight(string text, float width, int fontSize)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        float perChar = Math.Max(6f, fontSize * 0.92f);
        int perLine = Math.Max(1, (int)(Math.Max(1f, width) / perChar));
        int lines = 0;
        string[] paragraphs = text.Split('\n');
        for (int p = 0; p < paragraphs.Length; p++)
        {
            int length = paragraphs[p].TrimEnd('\r').Length;
            lines += Math.Max(1, (length + perLine - 1) / perLine);
        }
        return lines * (fontSize + 7f) + 4f;
    }
}

internal readonly record struct SettingsUiTooltipLayout(SettingsUiRect Box, SettingsUiRect Title, SettingsUiRect Help)
{
    internal static readonly SettingsUiTooltipLayout Empty = new(new SettingsUiRect(0f, 0f, 0f, 0f), new SettingsUiRect(), new SettingsUiRect());
}

public sealed partial class SettingsUiBehaviour
{
    private GUIStyle? compactTipTitleStyle;
    private GUIStyle? compactTipHelpStyle;
    private readonly ProfileTooltipPager profileTooltip = new();

    [HideFromIl2Cpp]
    private void AddGroup(string label, float width, ref float y)
    {
        y += SettingsUiCompactLayout.GroupGapAbove;
        items.Add(SettingsUiCompactLayout.CreateGroup(label, width, y));
        y += SettingsUiTheme.GroupHeight + SettingsUiCompactLayout.GroupGapBelow;
    }

    [HideFromIl2Cpp]
    private void AddCompactSetting(SettingsUiField field, float width, ref float y)
    {
        if (field == null) return;
        var item = SettingsUiCompactLayout.CreateItem(field, width, y);
        item.Key = field.KeyRaw;
        items.Add(item);
        y = SettingsUiCompactLayout.NextY(y);
    }

    [HideFromIl2Cpp]
    private void DrawCompactSetting(SettingsUiItem item, Rect rect, bool hover)
    {
        var ink = ToColor(SettingsUiTheme.Ink);
        var muted = ToColor(SettingsUiTheme.Muted);
        var accent = ToColor(SettingsUiTheme.Accent);
        var border = ToColor(SettingsUiTheme.Border);
        var surface = ToColor(SettingsUiTheme.Surface);
        var surfaceHover = ToColor(SettingsUiTheme.SurfaceHover);

        bool disabled = item.Disabled;
        Fill(rect, hover && !disabled ? surfaceHover : surface);
        Border(rect, hover && !disabled ? accent : border);

        var titleRect = SettingsUiCompactLayout.TitleRect(rect);
        Text(titleRect, item.Text, styleBody, disabled ? muted : ink);

        var field = item.Field;
        string value = field?.DisplayValue ?? string.Empty;
        Color valueColor = disabled
            ? muted
            : item.Tone == SettingsUiTone.On
                ? ToColor(SettingsUiTheme.Success)
                : item.Tone == SettingsUiTone.Off
                    ? muted
                    : ink;

        // 行本身不处理输入，只保留绘制；Choice 的指示符独立于值文本，长文本在各自矩形内裁剪。
        // KeyBinding 仍由既有点击/编辑器流程进入按键捕获，这里不拦截任何事件。
        if (SettingsUiCompactLayout.UsesDropdownIndicator(field))
        {
            Text(SettingsUiCompactLayout.ValueTextRect(rect, true), value, styleRight, valueColor);
            Text(SettingsUiCompactLayout.ChevronRect(rect), SettingsUiCompactLayout.ChoiceIndicator, styleCenter,
                hover && !disabled ? accent : ink);
        }
        else
        {
            Text(SettingsUiCompactLayout.ValueRect(rect), value, styleRight, valueColor);
        }
    }

    [HideFromIl2Cpp]
    private bool TrySettingTitleHit(Vector2 mouse, out SettingsUiItem? item)
    {
        item=null;
        if (editor.Active || ProfileEditing || draggingScroll || DropdownOpen || !contentRect.Contains(mouse)) return false;
        if (SettingsUiCompactLayout.IsScrollbarZone(mouse, contentRect, nav.MaxScroll > 0f)) return false;
        var pointer=SettingsUiCompactLayout.ToContentPointer(mouse,contentRect,nav.Scroll);
        var visible=new Rect(0f,nav.Scroll,contentRect.width,contentRect.height);
        return SettingsUiCompactLayout.TryFindTitleHit(pointer,visible,items,out item)&&item!=null;
    }

    [HideFromIl2Cpp]
    private static bool IsProfileTooltip(SettingsUiItem item)
        => item.Kind==SettingsUiItemKind.ProfileRow||item.Kind==SettingsUiItemKind.ProfileSearchHit;

    [HideFromIl2Cpp]
    private ProfileTooltipKey ProfileHelpKey(SettingsUiItem item,string help)
    {
        var entry=item.ProfileEntry??item.ProfileHit?.Entry;
        return new ProfileTooltipKey((int)item.Kind,entry?.FileName??string.Empty,entry?.Section??string.Empty,
            entry?.Key??string.Empty,item.Text,help,item.Rect.y,item.Rect.width,nav.Scroll,contentRect.x,contentRect.y,
            contentRect.width,contentRect.height,Screen.width,Screen.height);
    }

    [HideFromIl2Cpp]
    private bool TryProfileTooltipWheel(float delta,Vector2 mouse)
    {
        if(nativeDown||pendingClick||!profileTooltip.HasOverflow) return false;
        bool shifted;
        try { shifted=Input.GetKey(KeyCode.LeftShift)||Input.GetKey(KeyCode.RightShift); }
        catch(Exception) { return false; }
        if(!shifted||!TrySettingTitleHit(mouse,out var item)||item==null||!IsProfileTooltip(item)) return false;
        string help=SettingsUiProfileRowLayout.Help(item);
        return profileTooltip.TryTurn(ProfileHelpKey(item,help),true,delta);
    }

    [HideFromIl2Cpp]
    private void DrawSettingTooltip(Vector2 mouse)
    {
        if (!TrySettingTitleHit(mouse,out var item)||item==null)
        { profileTooltip.Clear(); return; }
        if(IsProfileTooltip(item))
        {
            string help=SettingsUiProfileRowLayout.Help(item);
            if(string.IsNullOrWhiteSpace(help)){profileTooltip.Clear();return;}
            DrawProfileDescriptionTooltip(mouse,item,help);
            return;
        }
        profileTooltip.Clear();
        var field=item.Field;
        if(field==null) return;
        // Ordinary configuration tooltip behavior is unchanged.
        var bounds=new Rect(0f,0f,Screen.width,Screen.height);
        float boxWidth=SettingsUiCompactLayout.TooltipBoxWidth(bounds.width);
        if(boxWidth<=0f) return;
        float wrapWidth=SettingsUiCompactLayout.TooltipWrapWidth(boxWidth);
        var titleStyle=CompactTipTitleStyle();
        var helpStyle=CompactTipHelpStyle();
        float titleHeight=MeasureTooltipHeight(item.Text,wrapWidth,titleStyle,SettingsUiTheme.FontBody);
        float helpHeight=MeasureTooltipHeight(field.Help,wrapWidth,helpStyle,SettingsUiTheme.FontSmall);
        if(titleHeight<=0f&&helpHeight<=0f) return;
        var tip=SettingsUiCompactLayout.PlaceTooltip(mouse,titleHeight,helpHeight,bounds);
        if(tip.Box.width<=0f||tip.Box.height<=0f) return;
        Fill(tip.Box,ToColor(SettingsUiTheme.Surface,0.99f));
        Border(tip.Box,ToColor(SettingsUiTheme.Accent));
        if(titleHeight>0f) Text(tip.Title,item.Text,titleStyle,ToColor(SettingsUiTheme.Accent));
        if(tip.Help.height>0f) Text(tip.Help,field.Help,helpStyle,ToColor(SettingsUiTheme.Quiet));
    }

    [HideFromIl2Cpp]
    private void DrawProfileDescriptionTooltip(Vector2 mouse,SettingsUiItem item,string help)
    {
        var bounds=new Rect(0f,0f,Screen.width,Screen.height);
        var key=ProfileHelpKey(item,help);
        var titleStyle=CompactTipTitleStyle();var helpStyle=CompactTipHelpStyle();
        // At most one current hovered description has measurements. Unchanged frames need no CalcHeight.
        if(!profileTooltip.TryGet(key,out var plan))
        {
            double now=Time.realtimeSinceStartup;
            if(!profileTooltip.CanMeasure(key,now)) { DrawUnmeasuredProfileDescription(mouse,bounds);return; }
            float width=SettingsUiCompactLayout.TooltipBoxWidth(bounds.width);
            if(width<=0f)return;
            float wrap=SettingsUiCompactLayout.TooltipWrapWidth(width);
            if(!TryMeasureTooltipHeight(item.Text,wrap,titleStyle,out float title)||!TryMeasureTooltipHeight(help,wrap,helpStyle,out float full))
            {
                profileTooltip.AcceptMeasurement(key,default,false,now);
                DrawUnmeasuredProfileDescription(mouse,bounds);return;
            }
            float available=bounds.height-2f*SettingsUiCompactLayout.TooltipScreenMargin-2f*SettingsUiCompactLayout.TooltipPad;
            if(title+SettingsUiCompactLayout.TooltipTitleGap+full>available)
            {
                float wide=bounds.width-2f*SettingsUiCompactLayout.TooltipScreenMargin;
                if(wide>width)
                {
                    width=wide;wrap=SettingsUiCompactLayout.TooltipWrapWidth(width);
                    if(!TryMeasureTooltipHeight(item.Text,wrap,titleStyle,out title)||!TryMeasureTooltipHeight(help,wrap,helpStyle,out full))
                    {
                        profileTooltip.AcceptMeasurement(key,default,false,now);
                        DrawUnmeasuredProfileDescription(mouse,bounds);return;
                    }
                }
            }
            float line=SettingsUiTheme.FontSmall+7f;
            try{line=Math.Max(line,helpStyle.lineHeight+2f);}catch(Exception){}
            plan=ProfileTooltipPlan.Create(width,title,full,available,SettingsUiCompactLayout.TooltipTitleGap,line,SettingsUiTheme.FontTiny+8f);
            profileTooltip.AcceptMeasurement(key,plan,true,now);
        }
        if(!plan.IsValid) return;
        var tip=SettingsUiCompactLayout.PlaceTooltip(mouse,plan.TitleHeight,plan.ViewHeight+plan.HintHeight,bounds,plan.Width,clampHeight:true);
        if(tip.Box.width<=0f||tip.Box.height<=0f) return;
        Fill(tip.Box,ToColor(SettingsUiTheme.Surface,0.99f));
        Border(tip.Box,ToColor(SettingsUiTheme.Accent));
        if(plan.TitleHeight>0f) Text(tip.Title,item.Text,titleStyle,ToColor(SettingsUiTheme.Accent));
        if(!plan.Overflow)
        { Text(tip.Help,help,helpStyle,ToColor(SettingsUiTheme.Quiet));return; }
        // Offset the original measured label within its own clipping group. Every page can reach the end;
        // the tooltip still creates no interactive controls, and ordinary wheel input remains untouched.
        var helpRect=new Rect(tip.Help.x,tip.Help.y,tip.Help.width,plan.ViewHeight);
        GUI.BeginGroup(helpRect);
        try
        {
            Text(new Rect(0f,-plan.Offset(profileTooltip.Page),helpRect.width,plan.FullHelpHeight),help,helpStyle,ToColor(SettingsUiTheme.Quiet));
        }
        finally { GUI.EndGroup(); }
        Text(new Rect(tip.Help.x,helpRect.yMax,tip.Help.width,plan.HintHeight),profileTooltip.Hint,styleTiny,ToColor(SettingsUiTheme.Accent));
    }

    [HideFromIl2Cpp]
    private void DrawUnmeasuredProfileDescription(Vector2 mouse,Rect bounds)
    {
        var tip=SettingsUiCompactLayout.PlaceTooltip(mouse,0f,SettingsUiTheme.FontSmall+10f,bounds,clampHeight:true);
        if(tip.Box.width<=0f||tip.Box.height<=0f||tip.Help.height<=0f)return;
        Fill(tip.Box,ToColor(SettingsUiTheme.Surface,0.99f));
        Border(tip.Box,ToColor(SettingsUiTheme.Accent));
        Text(tip.Help,"说明测量未确认，自动重试…",styleSmall,ToColor(SettingsUiTheme.Quiet));
    }

    [HideFromIl2Cpp]
    private GUIStyle CompactTipTitleStyle()
    {
        if (compactTipTitleStyle == null)
        {
            compactTipTitleStyle = MakeStyle(styleBold, SettingsUiTheme.FontBody, TextAnchor.UpperLeft, FontStyle.Bold, true);
            compactTipTitleStyle.fixedWidth=compactTipTitleStyle.fixedHeight=0f;
        }
        return compactTipTitleStyle;
    }

    [HideFromIl2Cpp]
    private GUIStyle CompactTipHelpStyle()
    {
        if (compactTipHelpStyle == null)
        {
            compactTipHelpStyle = MakeStyle(styleBold, SettingsUiTheme.FontSmall, TextAnchor.UpperLeft, FontStyle.Normal, true);
            compactTipHelpStyle.fixedWidth=compactTipHelpStyle.fixedHeight=0f;
        }
        return compactTipHelpStyle;
    }

    [HideFromIl2Cpp]
    private static float MeasureTooltipHeight(string text, float width, GUIStyle style, int fontSize)
    {
        // Ordinary hover retains legacy estimated fallback, profile paging does not accept estimates.
        return TryMeasureTooltipHeight(text,width,style,out float measured) ? measured :
            Mathf.Ceil(SettingsUiCompactLayout.FallbackTextHeight(text,width,fontSize));
    }

    [HideFromIl2Cpp]
    private static bool TryMeasureTooltipHeight(string text,float width,GUIStyle style,out float measured)
    {
        measured=0f;
        if(string.IsNullOrEmpty(text))return true;
        if(!float.IsFinite(width)||width<=0f)return false;
        try
        {
            float native=style.CalcHeight(new GUIContent(text),Mathf.Max(1f,width));
            if(!float.IsFinite(native)||native<=0f)return false;
            measured=Mathf.Ceil(native);
            return float.IsFinite(measured)&&measured>0f;
        }
        catch(Exception){return false;}
    }
}
