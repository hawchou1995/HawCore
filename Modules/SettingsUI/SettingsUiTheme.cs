namespace HawCore.SettingsUI;

/// <summary>
/// 终末地/FieldTerminal 设置面板常量，数值取自 conflictmodlist/shared/FieldTerminalTheme.cs。
/// 仅存整数色值与排版量，不依赖 UnityEngine，便于离线测试。
/// </summary>
internal static class SettingsUiTheme
{
    // FieldTerminalTheme: Base=0x212522, Accent=0xF5DE36, Ink=0xFFFFFF, Quiet=0xE1E5E1.
    internal const int Base = 0x212522;
    internal const int Surface = 0x2B302C;
    internal const int SurfaceHover = 0x353B36;
    internal const int SurfaceSelected = 0x3E463F;
    internal const int Border = 0x4A524C;
    internal const int Accent = 0xF5DE36;
    internal const int Ink = 0xFFFFFF;
    internal const int Quiet = 0xE1E5E1;
    internal const int Muted = 0xBCC6BE;
    internal const int Success = 0x7BD88F;
    internal const int Warning = 0xF5B841;
    internal const int Danger = 0xFF7A6B;
    internal const int Scrim = 0x0B0D0C;

    internal const float PanelAlpha = 0.97f;
    internal const float ScrimAlpha = 0.72f;
    internal const float RuleHeight = 2f;

    // 4/8/12/16/24 间距刻度，固定字号，不做流式缩放。
    internal const float PadXs = 4f;
    internal const float PadSm = 8f;
    internal const float Pad = 12f;
    internal const float PadLg = 16f;
    internal const float PadXl = 24f;

    internal const int FontTitle = 28;
    internal const int FontHeading = 23;
    internal const int FontBody = 20;
    internal const int FontSmall = 17;
    internal const int FontTiny = 16;

    internal const float RowHeight = 46f;
    internal const float GroupHeight = 34f;
    internal const float HeaderHeight = 56f;
    internal const float CrumbHeight = 40f;
    internal const float FooterHeight = 40f;
    internal const float ScrollStep = 48f;
    internal const float MinPanelWidth = 320f;
    internal const float MaxPanelWidth = 1320f;
    internal const float MinPanelHeight = 300f;
    internal const float MaxPanelHeight = 920f;
}
