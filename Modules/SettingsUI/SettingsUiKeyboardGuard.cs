
namespace HawCore.SettingsUI;

/// <summary>
/// 设置页文本输入期间的原生键盘光标门控（纯逻辑，离线可测）。
/// 只有模态面板打开、设置页仍活跃、窗口聚焦，且真正的可编辑文本（编辑框显示 EditorInput 时，不含按键录制）
/// 或搜索框持有焦点，并且实体左/右方向键按下或长按时才隔离；
/// 浏览态、纯按键绑定页、无方向键时的原生手柄与其他轴、关页、返回、失焦与场景切换一律放行。
/// </summary>
internal static class SettingsUiKeyboardGuard
{
    /// <summary>
    /// 与 BuildEditorItems 的 EditorInput 展示条件一致：按键绑定项显示 KeyPrompt 而非文本输入框，
    /// 且按键录制期间不显示输入框，因此都不属于可编辑文本。
    /// </summary>
    internal static bool IsTextEditing(bool editorActive, bool capturingKey, SettingsUiKind kind)
        => editorActive && !capturingKey && kind != SettingsUiKind.KeyBinding;

    internal static bool ShouldIsolate(bool modalOpen, bool pageActive, bool focused,
        bool textEditing, bool searchFocused, bool arrowHeld)
        => modalOpen && pageActive && focused && arrowHeld && (textEditing || searchFocused);

    /// <summary>
    /// 原生 CM_PageBase.UpdateCursorPosition 把 (MenuMoveHorizontal+GamepadLookHorizontal,
    /// MenuMoveVertical+GamepadLookVertical) 乘以 m_gamepadSens；隔离时只把这一系数归零，真实鼠标用的
    /// m_mouseSens 不变。非隔离态原样返回，保证无方向键时手柄与其他轴正常。
    /// </summary>
    internal static float GamepadSensitivityFor(bool isolated, float original)
        => isolated ? 0f : original;
}

/// <summary>
/// 单次 CM_PageBase.UpdateCursorPosition 调用期间被临时隔离的原生字段原值。
/// 只保存用于恢复的值，不保存页面或可控对象引用；由 Harmony Finalizer 无条件恢复。
/// </summary>
internal struct SettingsUiNativeCursorGuardState
{
    internal bool Isolated;
    internal float GamepadSens;
}
