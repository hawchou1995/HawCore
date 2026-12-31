using System;
using CellMenu;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;

namespace HawCore.SettingsUI;

/// <summary>
/// 设置面板的真实鼠标接线（部分类）：每帧只驱动一次当前设置页的输入。
/// <c>CM_PageSettings.CursorWorldPosition</c> 经设置页菜单相机 <c>WorldToScreenPoint</c> 投影，
/// Y 只在 <see cref="SettingsPointerMath.TryGui"/> 里翻一次；主按键优先 <c>MainButtonStatus</c>、物理左键兜底；
/// 滚轮优先 <c>ScrollInput</c>、物理滚轮兜底。Update 与 <c>CM_PageBase.UpdateButtonPress</c> 的 Harmony 前缀
/// 共同调用 <see cref="DriveNativeInput"/>，同一帧同一页只采样一次。命中、hover 与绘制共用同一份光标。
/// </summary>
public sealed partial class SettingsUiBehaviour
{
    private readonly SettingsPressEdge nativePress = new();
    private readonly SettingsWheelRouter nativeWheel = new();
    private SettingsPressOwnership nativeOwner;
    private SettingsCursor nativeCursor = SettingsCursor.Invalid("未采样");
    private int nativeFrame = -1;
    private IntPtr nativePagePtr;
    private bool nativeDown;
    private bool pendingClick;
    private double nativeLogAt;
    private int nativeLogs;

    /// <summary>绘制与 hover 共用的面板光标（左上原点、像素）；无效时返回屏外点，不沿用旧坐标。</summary>
    [HideFromIl2Cpp]
    private Vector2 NativePointer()
    {
        if (!nativeCursor.Valid) return new Vector2(-1e5f, -1e5f);
        if (!float.IsFinite(nativeCursor.X) || !float.IsFinite(nativeCursor.Y)) return new Vector2(-1e5f, -1e5f);
        return new Vector2(nativeCursor.X, nativeCursor.Y);
    }

    [HideFromIl2Cpp]
    private void ResetNativeInput(bool clearOwnership)
    {
        profileTooltip.Clear();
        nativePress.Reset();
        nativeWheel.Reset();
        nativeFrame = -1;
        nativeCursor = SettingsCursor.Invalid("已复位");
        draggingScroll = false;
        nativeDown = false;
        pendingClick = false;
        ResetTextDrag();
        if (clearOwnership) nativeOwner.Clear();
    }

    /// <summary>
    /// 当前页输入：采样光标 / 主按键 / 滚轮，维护按压边沿与归属，并把滚动、点击和拖拽落到面板状态。
    /// 只使用不依赖 GUI 的逻辑和已构建的布局矩形；GUI 与 BuildFrame 仍只在 OnGUI 内调用。
    /// </summary>
    [HideFromIl2Cpp]
    internal void DriveNativeInput(CM_PageSettings? page)
    {
        if (!initialized) return;
        var current = page;
        if (current == null || current.WasCollected) return;

        // 首次（尚未绑定指针）或换页都必须复位并重新绑定到当前页；未绑定时不能再当成“同页”。
        bool sameInstance = SettingsNativePageBinding.SamePage(nativePagePtr, current.Pointer);
        if (!sameInstance)
        {
            ResetNativeInput(true);
            nativePagePtr = current.Pointer;
        }

        int frame = Time.frameCount;
        if (frame == nativeFrame && sameInstance) return;

        if (!PageActive(current))
        {
            // 失活：清归属与采样，并解除页绑定，下一次激活按新页重新复位绑定。
            ResetNativeInput(true);
            search.Blur();
            EndImeSession();
            CloseDropdown();
            nativePagePtr = IntPtr.Zero;
            nativeFrame = frame;
            return;
        }

        double now = Time.realtimeSinceStartup;
        bool havePress = TryNativeButton(current, out bool down);

        if (!open)
        {
            nativeFrame = frame;
            if (nativeOwner.Armed)
            {
                if (havePress) nativeOwner.Observe(down, now);
                else if (now - nativeOwner.ArmedAt > SettingsPressOwnership.MaxSeconds) nativeOwner.Clear();
                if (!havePress || !down)
                {
                    nativePress.Reset();
                    nativeDown = false;
                    draggingScroll = false;
                }
            }
            return;
        }

        if (!Focused())
        {
            // 失焦：清归属、按压边沿与采样，解除页绑定；重新聚焦后重新采样。搜索焦点与弹出层一并退出。
            ResetNativeInput(true);
            search.Blur();
            EndImeSession();
            CloseDropdown();
            nativePagePtr = IntPtr.Zero;
            return;
        }

        nativeFrame = frame;
        // 前台子窗口拥有输入（含刚关闭的这一帧）：父页不采样、不结算点击，等子窗口释放后重新采样。
        if (ChildWindow.BlocksParentInput(frame)) return;
        nativeCursor = SampleNativeCursor(current);

        if (havePress)
        {
            nativeDown = down;
            if (down)
            {
                if (nativeOwner.Armed) nativeOwner.Observe(true, now);
                else nativeOwner.Arm(now);
            }
            else
            {
                nativeOwner.Observe(false, now);
                draggingScroll = false;
            }
            if (nativePress.Sample(down) && nativeCursor.Valid) pendingClick = true;
        }
        else
        {
            nativeDown = false;
            if (nativeOwner.Armed && now - nativeOwner.ArmedAt > SettingsPressOwnership.MaxSeconds) nativeOwner.Clear();
        }
        if (pendingClick && nativeCursor.Valid && panelRect.width > 0f) ApplyPendingClick();
        if (nativeDown && nativeCursor.Valid) DriveTextDrag(NativePointer());
        else ResetTextDrag();

        // 拖拽滚动条：按住期间用同一份光标坐标持续更新。
        if (draggingScroll)
        {
            if (nativeDown && nativeCursor.Valid) UpdateScrollDrag(NativePointer());
            else draggingScroll = false;
        }

        if (panelRect.width <= 0f) return;

        // 滚轮：仅光标在面板内；ScrollInput 优先，物理滚轮兜底，一帧只取一个来源。
        if (nativeCursor.Valid && !draggingScroll && panelRect.Contains(NativePointer()))
        {
            float native = ReadNativeScroll(current);
            float physical = ReadPhysicalWheel();
            float delta = nativeWheel.Sample(native, physical, SettingsUiTheme.RowHeight,
                Mathf.Max(SettingsUiTheme.RowHeight, nav.MaxScroll));
            if (delta != 0f && !HandleDropdownWheel(delta))
            {
                if(TryProfileTooltipWheel(delta,NativePointer())) return;
                profileTooltip.Clear();
                float before = nav.Scroll;
                nav.ScrollBy(delta);
                if (nav.Scroll != before)
                    LogNativeInput($"滚轮：原生 {native:0.###} / 物理 {physical:0.###} → {delta:0.#} 像素（{nativeWheel.Source}）");
            }
        }
        else
        {
            nativeWheel.Suspend();
        }
    }

    /// <summary>OnGUI 已 BuildFrame 后结算 DriveNativeInput 记录的按下边沿（布局与绘制使用同一份坐标）。</summary>
    [HideFromIl2Cpp]
    private void ApplyPendingClick()
    {
        if (!pendingClick) return;
        pendingClick = false;
        if (!open || !nativeCursor.Valid) return;
        HandleMouseDown(NativePointer());
    }

    /// <summary>原生 UpdateButtonPress 前缀：驱动当前页输入并按按压归属决定是否跳过一次原生分发。</summary>
    [HideFromIl2Cpp]
    internal bool FilterNativePress(CM_PageBase? candidate)
    {
        if (!initialized) return true;
        var page = SettingsUiEntry.Page ?? pendingPage;
        if (page == null || page.WasCollected || candidate == null || candidate.WasCollected) return true;
        if (!SameNativePage(candidate, page)) return true;

        DriveNativeInput(page);

        if (!PageActive(page)) return true;
        if (open) return false;
        return !nativeOwner.ShouldSuppress(true, true, Time.realtimeSinceStartup);
    }

    [HideFromIl2Cpp]
    private static bool SameNativePage(CM_PageBase candidate, CM_PageSettings page)
    {
        try { return candidate.Pointer == page.Pointer; }
        catch (Exception) { return ReferenceEquals(candidate, page); }
    }

    [HideFromIl2Cpp]
    private static bool PageActive(CM_PageSettings page)
    {
        try { return page.m_isActive && page.gameObject.activeInHierarchy; }
        catch (Exception) { return false; }
    }

    [HideFromIl2Cpp]
    private static bool Focused()
    {
        try { return Application.isFocused; }
        catch (Exception) { return true; }
    }

    /// <summary>设置页光标：m_guiLayer 菜单相机优先，其次页面相机，最后 Camera.main；失败按无命中处理。</summary>
    [HideFromIl2Cpp]
    private static SettingsCursor SampleNativeCursor(CM_PageSettings page)
    {
        var camera = PointerCamera(page);
        if (camera == null) return SettingsCursor.Invalid("没有设置页相机");
        Vector3 world;
        try { world = page.CursorWorldPosition; }
        catch (Exception) { return SettingsCursor.Invalid("光标不可用"); }
        Vector3 screen;
        try { screen = camera.WorldToScreenPoint(world); }
        catch (Exception) { return SettingsCursor.Invalid("投影失败"); }
        return SettingsPointerMath.TryGui(screen.x, screen.y, screen.z, Screen.height,
            out float x, out float y, out string note)
            ? new SettingsCursor(true, x, y, "设置页相机投影")
            : SettingsCursor.Invalid(note);
    }

    [HideFromIl2Cpp]
    private static Camera? PointerCamera(CM_PageSettings page)
    {
        try { var direct = page.m_guiLayer?.m_menuCamera?.m_camera; if (UsableCamera(direct)) return direct; }
        catch (Exception) { }
        try { var own = CM_PageBase.Camera; if (UsableCamera(own)) return own; }
        catch (Exception) { }
        try { var main = Camera.main; if (UsableCamera(main)) return main; }
        catch (Exception) { }
        return null;
    }

    [HideFromIl2Cpp]
    private static bool UsableCamera(Camera? camera)
    {
        try { return camera != null && camera.isActiveAndEnabled; }
        catch (Exception) { return false; }
    }

    /// <summary>主按键：先读页面自己的 MainButtonStatus，失败再独立读物理左键。</summary>
    [HideFromIl2Cpp]
    private static bool TryNativeButton(CM_PageSettings page, out bool down)
    {
        down = false;
        try { down = page.MainButtonStatus; return true; }
        catch (Exception) { }
        try { down = Input.GetMouseButton(0); return true; }
        catch (Exception) { down = false; return false; }
    }

    [HideFromIl2Cpp]
    private static float ReadNativeScroll(CM_PageSettings page)
    {
        try { float value = page.ScrollInput; return float.IsFinite(value) ? value : 0f; }
        catch (Exception) { return 0f; }
    }

    [HideFromIl2Cpp]
    private static float ReadPhysicalWheel()
    {
        try { var delta = Input.mouseScrollDelta; return float.IsFinite(delta.y) ? delta.y : 0f; }
        catch (Exception) { return 0f; }
    }

    [HideFromIl2Cpp]
    private void LogNativeInput(string message)
    {
        double now = Time.realtimeSinceStartup;
        if (nativeLogs >= 20 || now - nativeLogAt < 1.0) return;
        nativeLogAt = now;
        nativeLogs++;
        try { HawCorePlugin.Current?.Log.LogDebug("[SettingsUI] " + message); } catch (Exception) { }
    }

    // ------------------------------------------------------------------ 文本输入期间的键盘光标门控

    /// <summary>
    /// 当前是否应隔离原生键盘光标驱动：只有模态打开、设置页活跃、窗口聚焦，实际显示 EditorInput 的文本编辑
    /// （非按键录制、非 KeyBinding 页）或搜索框持有焦点，并且实体左/右方向键按下/长按时为真。
    /// 无方向键时不隔离，原生手柄与其他轴、其他菜单和玩法保持原样。
    /// </summary>
    [HideFromIl2Cpp]
    internal bool ShouldIsolateNativeKeyboard()
    {
        if (!initialized || !open || ChildWindow.BlocksParentInput(Time.frameCount)) return false;
        var settings = SettingsUiEntry.Page ?? pendingPage;
        if (settings == null || settings.WasCollected) return false;
        bool pageActive = PageActive(settings);
        bool focused = Focused();
        if (!pageActive || !focused) return false;
        var field = editor.Field;
        bool textEditing = field != null &&
            SettingsUiKeyboardGuard.IsTextEditing(editor.Active, editor.CapturingKey, field.Kind);
        bool searchFocused = showSearchBar && search.Focused;
        if (!textEditing && !searchFocused) return false;
        bool arrowHeld = ArrowNavigationHeld();
        return SettingsUiKeyboardGuard.ShouldIsolate(open, pageActive, focused, textEditing, searchFocused, arrowHeld);
    }

    /// <summary>只观察实体左右方向键的按下/长按状态；不消费、不改写、不锁定任何输入。</summary>
    [HideFromIl2Cpp]
    private static bool ArrowNavigationHeld()
    {
        try { return Input.GetKey(KeyCode.LeftArrow) || Input.GetKey(KeyCode.RightArrow); }
        catch (Exception) { return false; }
    }

    /// <summary>只对当前设置页实例的 UpdateCursorPosition 生效，其他页面（其他菜单 / 场景）一律不拦。</summary>
    [HideFromIl2Cpp]
    internal bool ShouldGuardNativeCursor(CM_PageBase page)
    {
        if (!ShouldIsolateNativeKeyboard()) return false;
        var settings = SettingsUiEntry.Page ?? pendingPage;
        if (settings == null || settings.WasCollected || page == null || page.WasCollected) return false;
        try { return page.Pointer == settings.Pointer; }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// 原生 CM_PageBase.UpdateCursorPosition 在函数内先调用 InputMapper.GetAxis 取方向轴并重写 m_gamepadInput，
    /// 再乘以 m_gamepadSens (+0xe4) 叠加键盘/手柄位移；真实鼠标走 m_mouseSens (+0xe0) 与 Look 轴，完全不动。
    /// 因此只在本次调用期间隔离 m_gamepadSens，状态由异常安全的 Finalizer 还原；不碰 m_gamepadInput / m_keySpeed。
    /// </summary>
    [HideFromIl2Cpp]
    internal void BeginNativeCursorGuard(CM_PageBase page, out SettingsUiNativeCursorGuardState state)
    {
        state = default;
        try
        {
            if (!ShouldGuardNativeCursor(page)) return;
            float original = page.m_gamepadSens;
            state.GamepadSens = original;
            state.Isolated = true;
            page.m_gamepadSens = SettingsUiKeyboardGuard.GamepadSensitivityFor(true, original);
        }
        catch (Exception)
        {
            try
            {
                if (state.Isolated && page != null && !page.WasCollected) page.m_gamepadSens = state.GamepadSens;
            }
            catch (Exception) { }
            state = default;
        }
    }

    [HideFromIl2Cpp]
    internal void EndNativeCursorGuard(CM_PageBase page, SettingsUiNativeCursorGuardState state)
    {
        if (!state.Isolated) return;
        try
        {
            if (page == null || page.WasCollected) return;
            page.m_gamepadSens = state.GamepadSens;
        }
        catch (Exception) { }
    }
}
