using System;

namespace HawCore.SettingsUI;

internal readonly record struct SettingsUiModuleHeaderRows(SettingsUiItem Status, SettingsUiItem Toggle, float NextY);

/// <summary>
/// A module detail header only describes the existing module and uses the same ModuleToggle
/// action kind/key as the module list. It owns no runtime/config state or input handler.
/// </summary>
internal static class SettingsUiModuleHeader
{
    private const string MasterLabel = "总开关 · ";
    private const float ButtonWidth=80f;
    private const float ButtonHeight=32f;
    private const float Gap=12f;
    private const float StackWidth=220f;

    internal static SettingsUiModuleHeaderRows Create(SettingsUiModuleView view,float width,float y)
    {
        width=Math.Max(1f,width);
        bool stacked=width<StackWidth;
        float buttonWidth=Math.Min(width,ButtonWidth);
        float statusWidth=stacked?width:Math.Max(1f,width-buttonWidth-Gap);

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
        float buttonY=stacked?y+statusHeight+4f:y+(statusHeight-ButtonHeight)*.5f;
        float nextY=(stacked?buttonY+ButtonHeight:y+statusHeight)+4f;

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
                Rect=new SettingsUiRect(width-buttonWidth,buttonY,buttonWidth,ButtonHeight),
                Text=view.Enabled?SettingsUiStrings.ActionToggleOff:SettingsUiStrings.ActionToggleOn,
                Key=view.Id,
                Tone=view.Tone,
                Highlight=view.Enabled,
            },
            nextY);
    }
}
