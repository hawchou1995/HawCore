using System;

namespace HawCore.SettingsUI;

internal readonly record struct SettingsUiModuleHeaderRows(SettingsUiItem Status, SettingsUiItem Toggle, SettingsUiItem? Editor, float NextY);

/// <summary>
/// A module detail header only describes the existing module and uses the same ModuleToggle
/// action kind/key as the module list. It owns no runtime/config state or input handler.
/// </summary>
internal static class SettingsUiModuleHeader
{
    private const string MasterLabel = "总开关 · ";
    private const float ButtonWidth=80f;
    private const float EntryButtonWidth=120f;
    private const float ButtonHeight=32f;
    private const float Gap=12f;
    private const float EntryGap=8f;
    private const float StackWidth=220f;
    private const float MinStatusWidth=128f;

    internal static SettingsUiModuleHeaderRows Create(SettingsUiModuleView view,float width,float y,
        SettingsUiCustomEntry? editor=null)
    {
        width=Math.Max(1f,width);
        bool hasEditor=editor!=null;
        float buttonWidth=Math.Min(width,ButtonWidth);
        bool stacked=hasEditor
            ? width<MinStatusWidth+Gap+EntryGap+EntryButtonWidth+ButtonWidth
            : width<StackWidth;
        float statusWidth=stacked
            ? width
            : Math.Max(1f,width-buttonWidth-(hasEditor?EntryGap+EntryButtonWidth:0f)-Gap);

        // Reserve the maximum text height across every enabled/active combination, including
        // failure and pending-restart hints. A successful switch cannot resize the header,
        // clamp the scroll offset unexpectedly, or move the fields below it.
        int stateLength=Math.Max(SettingsUiStrings.StatusEnabled.Length,SettingsUiStrings.StatusDisabled.Length);
        bool restart=view.RestartRequired;
        int hints=Math.Max(
            Math.Max(SettingsUiStrings.RuntimeRestart(false,false,restart).Length,SettingsUiStrings.RuntimeRestart(false,true,restart).Length),
            Math.Max(SettingsUiStrings.RuntimeRestart(true,false,restart).Length,SettingsUiStrings.RuntimeRestart(true,true,restart).Length));
        int maxLength=MasterLabel.Length+SettingsUiStrings.CurrentLabel.Length+1+stateLength+1+hints;
        if(view.RestartRequired)
            maxLength+=SettingsUiStrings.TargetLabel.Length+1+stateLength+1;
        string text=MasterLabel+view.RuntimeLine;
        maxLength=Math.Max(maxLength,text.Length);
        int charsPerLine=Math.Max(1,(int)(statusWidth/Math.Max(8f,SettingsUiTheme.FontSmall+1f)));
        int lines=Math.Max(1,(maxLength+charsPerLine-1)/charsPerLine);
        float statusHeight=Math.Max(ButtonHeight,lines*(SettingsUiTheme.FontSmall+7f)+4f);

        float toggleX=width-buttonWidth;
        float toggleY;
        float nextY;
        float entryWidth=hasEditor?Math.Min(width,EntryButtonWidth):0f;
        float entryX=0f;
        float entryY=0f;

        if(!stacked)
        {
            toggleY=y+(statusHeight-ButtonHeight)*.5f;
            nextY=y+statusHeight+4f;
            if(hasEditor)
            {
                entryX=toggleX-EntryGap-EntryButtonWidth;
                entryY=toggleY;
            }
        }
        else
        {
            toggleY=y+statusHeight+4f;
            if(!hasEditor)
            {
                nextY=toggleY+ButtonHeight+4f;
            }
            else if(width>=EntryButtonWidth+EntryGap+ButtonWidth)
            {
                entryX=toggleX-EntryGap-EntryButtonWidth;
                entryY=toggleY;
                nextY=toggleY+ButtonHeight+4f;
            }
            else
            {
                entryX=Math.Max(0f,width-entryWidth);
                entryY=toggleY+ButtonHeight+4f;
                nextY=entryY+ButtonHeight+4f;
            }
        }

        SettingsUiItem? editorItem=null;
        if(hasEditor)
        {
            editorItem=new SettingsUiItem
            {
                Kind=SettingsUiItemKind.CustomEntry,
                Rect=new SettingsUiRect(entryX,entryY,entryWidth,ButtonHeight),
                Text=editor!.ActionLabel,
                Key=editor.Id,
                CustomEntry=editor,
                Button=true,
                Tone=SettingsUiTone.Neutral,
            };
        }

        return new(
            new SettingsUiItem
            {
                Kind=SettingsUiItemKind.Hint,
                Rect=new SettingsUiRect(0,y,statusWidth,statusHeight),
                Text=text,
                Tone=view.Tone,
                Highlight=false,
            },
            new SettingsUiItem
            {
                Kind=SettingsUiItemKind.ModuleToggle,
                Rect=new SettingsUiRect(toggleX,toggleY,buttonWidth,ButtonHeight),
                Text=view.Enabled?SettingsUiStrings.ActionToggleOff:SettingsUiStrings.ActionToggleOn,
                Key=view.Id,
                Tone=view.Tone,
                Highlight=view.Enabled,
            },
            editorItem,
            nextY);
    }
}

internal readonly record struct SettingsUiModuleRowItems(SettingsUiItem Module, SettingsUiItem Toggle, SettingsUiItem? Editor, float NextY);

/// <summary>分类页模块行与匹配编辑入口的纯布局：宽行并排，窄行紧贴模块行正下方。</summary>
internal static class SettingsUiModuleRowLayout
{
    internal const float RowHeight=66f;
    internal const float RowStride=74f;
    internal const float ToggleWidth=80f;
    internal const float ToggleHeight=32f;
    internal const float ToggleRight=12f;
    internal const float ToggleTop=17f;
    internal const float EntryWidth=120f;
    internal const float EntryHeight=32f;
    internal const float Gap=8f;
    internal const float StackedGap=4f;
    internal const float StackedBottomGap=6f;
    internal const float MinTitleWidth=128f;
    internal const float DefaultTextReserve=120f;

    internal static SettingsUiModuleRowItems Create(SettingsUiModuleView view,SettingsUiCustomEntry? editor,float width,float y)
    {
        width=Math.Max(1f,width);
        float toggleWidth=Math.Min(ToggleWidth,Math.Max(0f,width-ToggleRight));
        float toggleX=width-ToggleRight-toggleWidth;
        var toggle=new SettingsUiItem
        {
            Kind=SettingsUiItemKind.ModuleToggle,
            Rect=new SettingsUiRect(toggleX,y+ToggleTop,toggleWidth,ToggleHeight),
            Text=view.Enabled?SettingsUiStrings.ActionToggleOff:SettingsUiStrings.ActionToggleOn,
            Key=view.Id,
            Tone=view.Tone,
            Highlight=view.Enabled,
        };

        SettingsUiItem? entryItem=null;
        float nextY=y+RowStride;
        float textReserve=DefaultTextReserve;
        if(editor!=null)
        {
            bool sameRow=width>=ToggleRight+ToggleWidth+Gap+EntryWidth+Gap+MinTitleWidth;
            float entryWidth;
            float entryX;
            float entryY;
            if(sameRow)
            {
                entryWidth=EntryWidth;
                entryX=toggleX-Gap-entryWidth;
                entryY=y+ToggleTop;
                textReserve=width-entryX+Gap+14f; // 14f 对齐 DrawItem 的 Module 文字左内边距
                nextY=y+RowStride;
            }
            else
            {
                entryWidth=Math.Min(EntryWidth,Math.Max(0f,width-ToggleRight));
                entryX=width-ToggleRight-entryWidth;
                entryY=y+RowHeight+StackedGap;
                nextY=entryY+EntryHeight+StackedBottomGap;
            }
            entryItem=new SettingsUiItem
            {
                Kind=SettingsUiItemKind.CustomEntry,
                Rect=new SettingsUiRect(entryX,entryY,entryWidth,EntryHeight),
                Text=editor.ActionLabel,
                Key=editor.Id,
                CustomEntry=editor,
                Button=true,
                Tone=SettingsUiTone.Neutral,
            };
        }

        var module=new SettingsUiItem
        {
            Kind=SettingsUiItemKind.Module,
            Rect=new SettingsUiRect(0f,y,width,RowHeight),
            Text=view.Name,
            SubText=view.StatusText+"  ·  "+view.RuntimeHint,
            Key=view.Id,
            Tone=view.Tone,
            RightReserve=textReserve,
        };
        return new(module,toggle,entryItem,nextY);
    }
}
