using HawChow.EquipmentTimers.Timers;
using UnityEngine;

namespace HawChow.EquipmentTimers.Ui;

// Layout / colour snapshot taken from the config once per change, so the per-frame path never
// touches BepInEx config objects.
// READY is configurable; reload reserve colours and the melee warning use fixed palettes.
internal readonly struct TimerStyle
{
    public TimerStyle(float gapRatio, float minGap, float maxGap, float widthRatio, float minWidth, Color readyColor, float alpha)
    {
        GapRatio = gapRatio;
        MinGap = minGap;
        MaxGap = maxGap;
        WidthRatio = widthRatio;
        MinWidth = minWidth;
        ReadyColor = readyColor;
        Alpha = alpha;
    }

    public float GapRatio { get; }

    public float MinGap { get; }

    public float MaxGap { get; }

    public float WidthRatio { get; }

    public float MinWidth { get; }

    public Color ReadyColor { get; }

    public float Alpha { get; }

    public static Color DangerColor
    {
        get { return new Color(0.95f, 0.32f, 0.30f, 1f); }
    }

    public static TimerStyle Default
    {
        get
        {
            TimerColor ready = TimerColor.DefaultReady;
            return new TimerStyle(
                TimerLayout.DefaultGapRatio,
                TimerLayout.DefaultMinGap,
                TimerLayout.DefaultMaxGap,
                TimerLayout.DefaultWidthRatio,
                TimerLayout.DefaultMinWidth,
                new Color(ready.R, ready.G, ready.B, 1f),
                0.92f);
        }
    }

    public Color Neutral(Color native)
    {
        return new Color(native.r, native.g, native.b, Alpha);
    }

    public Color Ready()
    {
        return new Color(ReadyColor.r, ReadyColor.g, ReadyColor.b, 1f);
    }

    // One place decides what a tone looks like, so the row can paint straight from the view.
    public Color Tone(TimerRowTone tone, Color native, float? reserveRatio, float reloadAlpha)
    {
        switch (tone)
        {
            case TimerRowTone.Completion:
                return Ready();
            case TimerRowTone.ReloadAvailable:
            case TimerRowTone.ReloadEmpty:
                TimerColor reload = TimerColor.Reload(tone == TimerRowTone.ReloadEmpty, reserveRatio);
                return new Color(reload.R, reload.G, reload.B, reloadAlpha);
            case TimerRowTone.Warning:
                return DangerColor;
            default:
                return Neutral(native);
        }
    }
}
