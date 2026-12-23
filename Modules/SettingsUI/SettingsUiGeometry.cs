using System;
using UnityEngine;

namespace HawCore.SettingsUI;

/// <summary>
/// 纯托管二维点：几何/状态逻辑不触碰 IL2CPP 的 UnityEngine.Vector2 静态初始化，
/// 离线测试可直接构造；仅在 UI 层通过隐式转换与 UnityEngine.Vector2 互转。
/// </summary>
internal readonly struct SettingsUiPoint
{
    internal readonly float x;
    internal readonly float y;

    internal SettingsUiPoint(float x, float y)
    {
        this.x = x;
        this.y = y;
    }

    public static implicit operator SettingsUiPoint(Vector2 value)
        => new SettingsUiPoint(value.x, value.y);

    public static implicit operator Vector2(SettingsUiPoint value)
        => new Vector2(value.x, value.y);
}

/// <summary>
/// 纯托管矩形：供紧凑行、标题浮层与下拉弹层的纯几何运算和离线断言使用。
/// 与 UnityEngine.Rect 的互转只发生在 UI 绘制/输入层调用时。
/// </summary>
internal readonly struct SettingsUiRect
{
    internal readonly float x;
    internal readonly float y;
    internal readonly float width;
    internal readonly float height;

    internal SettingsUiRect(float x, float y, float width, float height)
    {
        this.x = x;
        this.y = y;
        this.width = width;
        this.height = height;
    }

    internal float xMin => x;
    internal float yMin => y;
    internal float xMax => x + width;
    internal float yMax => y + height;

    internal bool Contains(SettingsUiPoint point)
        => point.x >= x && point.x < xMax && point.y >= y && point.y < yMax;

    internal bool Contains(float px, float py)
        => px >= x && px < xMax && py >= y && py < yMax;

    public static implicit operator SettingsUiRect(Rect value)
        => new SettingsUiRect(value.x, value.y, value.width, value.height);

    public static implicit operator Rect(SettingsUiRect value)
        => new Rect(value.x, value.y, value.width, value.height);
}
