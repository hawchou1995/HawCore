using System;

namespace HawCore.SettingsUI;

/// <summary>
/// 一帧的设置页光标读数（已换算到 IMGUI 坐标：左上原点、像素）。Valid=false 表示这一帧没有可信读数，
/// 调用方必须按“没有命中”处理，不能沿用上一帧坐标。
/// </summary>
internal readonly record struct SettingsCursor(bool Valid, float X, float Y, string Source)
{
    internal static SettingsCursor Invalid(string source) => new(false, 0f, 0f, source);
}

/// <summary>
/// 屏幕点换算：设置页 <c>CM_PageBase.CursorWorldPosition</c> 经菜单相机 <c>WorldToScreenPoint</c> 得到左下原点坐标，
/// IMGUI 用左上原点；全模块只在这里翻一次 Y。相机后方（z&lt;=0）与非法数一律拒绝，不翻成镜像坐标。
/// </summary>
internal static class SettingsPointerMath
{
    internal static bool TryGui(float screenX, float screenYFromBottom, float depth, float screenHeight,
        out float guiX, out float guiY, out string note)
    {
        guiX = guiY = 0f;
        if (!float.IsFinite(screenHeight) || screenHeight <= 0f) { note = "屏幕高度不可用"; return false; }
        if (!float.IsFinite(screenX) || !float.IsFinite(screenYFromBottom)) { note = "光标投影不是有限数"; return false; }
        if (!float.IsFinite(depth) || depth <= 0f) { note = "光标在菜单相机后面（z<=0）"; return false; }
        guiX = screenX;
        guiY = screenHeight - screenYFromBottom;   // 唯一一次 Y 翻转
        note = string.Empty;
        return true;
    }
}

/// <summary>
/// 按压边沿闸门：必须先看到一次松开才认可按下（开面板那一下按住的键不会误触），
/// 同一次按压只触发一次；<see cref="Reset"/> 后重新需要一次松开（开面板 / 关面板 / 换页 / 失焦 / 卸载都复位）。
/// </summary>
internal sealed class SettingsPressEdge
{
    private bool down, armed;

    internal bool Down => down;

    internal void Reset()
    {
        down = false;
        armed = false;
    }

    /// <summary>每帧调用一次；返回 true 表示这一帧是面板认可的按下边沿。</summary>
    internal bool Sample(bool buttonDown)
    {
        bool rising = buttonDown && !down;
        down = buttonDown;
        if (!buttonDown)
        {
            armed = true;   // 见过松开：下一次按下才是有效按压
            return false;
        }
        if (!rising || !armed) return false;
        armed = false;      // 同一次按压不再重复触发，需要先松开
        return true;
    }
}

/// <summary>
/// 面板按压归属：被面板处理（或面板打开期间）的按压在松开前一直归面板，让原生 <c>UpdateButtonPress</c> 跳过，
/// 避免“同一次按压既操作面板、又触发底层设置页控件”。关掉面板后仍吞掉本次按压防穿透；
/// 松开 / 失焦 / 换页 / 超时一律解除。
/// </summary>
internal struct SettingsPressOwnership
{
    internal const double MaxSeconds = 1.0;

    internal bool Armed { get; private set; }
    internal double ArmedAt { get; private set; }

    internal void Arm(double now)
    {
        Armed = true;
        ArmedAt = double.IsFinite(now) ? now : 0;
    }

    // 只有已持有的按压才能被同页、仍在按下的采样续期。
    internal void Observe(bool confirmedDown, double now)
    {
        if (!confirmedDown || !double.IsFinite(now)) Clear();
        else if (Armed) ArmedAt = now;
    }

    internal void Clear()
    {
        Armed = false;
        ArmedAt = 0;
    }

    internal bool ShouldSuppress(bool samePage, bool pageActive, double now)
    {
        if (!Armed) return false;
        if (!samePage || !pageActive) { Clear(); return false; }
        if (!double.IsFinite(now) || now - ArmedAt > MaxSeconds) { Clear(); return false; }
        return true;
    }
}

internal enum SettingsWheelSource { None, Native, Physical }

/// <summary>
/// 滚轮换算与双来源去重：设置页 <c>CM_PageBase.ScrollInput</c> 优先，物理滚轮只在原生没有“新的”读数时兜底；
/// 同一帧只用其中一个来源，绝不把两者相加。原生读数按变化消费（值不变视为已消费）。
/// 方向：Unity 物理滚轮向下为负，换算成“向列表下方为正”的像素量。
/// </summary>
internal sealed class SettingsWheelRouter
{
    internal const float RowsPerNotch = 3f;
    internal const float MaxNotches = 5f;

    private float previous;

    internal SettingsWheelSource Source { get; private set; }

    internal void Reset()
    {
        previous = 0f;
        Source = SettingsWheelSource.None;
    }

    /// <summary>光标离开面板时只清本帧来源，保留已消费的原生读数指纹。</summary>
    internal void Suspend()
    {
        Source = SettingsWheelSource.None;
    }

    /// <summary>返回本帧要加进 scroll 的像素量（向下为正）；0 表示这一帧不滚。</summary>
    internal float Sample(float native, float physical, float rowHeight, float maxPixels)
    {
        if (!float.IsFinite(native)) native = 0f;
        if (!float.IsFinite(physical)) physical = 0f;
        bool fresh = native != 0f && native != previous;
        previous = native;
        Source = SettingsWheelSource.None;
        if (fresh)
        {
            Source = SettingsWheelSource.Native;
            return Pixels(native, rowHeight, maxPixels);
        }
        if (physical != 0f)
        {
            Source = SettingsWheelSource.Physical;
            return Pixels(physical, rowHeight, maxPixels);
        }
        return 0f;
    }

    /// <summary>原始滚轮读数 → 列表滚动像素（正 = 向下翻）。0.1 一档的平台按 10 倍归一。</summary>
    internal static float Pixels(float raw, float rowHeight, float maxPixels)
    {
        if (!float.IsFinite(raw) || raw == 0f) return 0f;
        float notches = MathF.Abs(raw);
        if (notches < 1f) notches *= 10f;
        notches = MathF.Min(notches, MaxNotches);
        float pixels = MathF.Min(notches * rowHeight * RowsPerNotch, MathF.Max(0f, maxPixels));
        return raw < 0f ? pixels : -pixels;
    }
}

/// <summary>
/// 设置页实例指针绑定：未绑定（零）时绝不算同页，首次与换页都必须复位并绑定实际指针。
/// </summary>
internal static class SettingsNativePageBinding
{
    internal static bool SamePage(IntPtr bound, IntPtr current)
        => bound != IntPtr.Zero && current != IntPtr.Zero && bound == current;
}

/// <summary>
/// 自绘指针的绘制条件：仅有效坐标、面板打开、已聚焦、面板矩形内且系统光标不可见时绘制；
/// 与 hover/命中共用同一个 NativePointer 坐标，不改写系统 Cursor。
/// </summary>
internal static class SettingsCursorPaint
{
    internal static bool ShouldDraw(bool valid, bool open, bool focused, bool systemCursorVisible,
        float x, float y, float panelX, float panelY, float panelWidth, float panelHeight)
    {
        if (!valid || !open || !focused) return false;
        if (systemCursorVisible) return false;
        if (!float.IsFinite(x) || !float.IsFinite(y)) return false;
        if (!float.IsFinite(panelWidth) || !float.IsFinite(panelHeight)) return false;
        if (panelWidth <= 0f || panelHeight <= 0f) return false;
        return x >= panelX && y >= panelY && x < panelX + panelWidth && y < panelY + panelHeight;
    }
}
