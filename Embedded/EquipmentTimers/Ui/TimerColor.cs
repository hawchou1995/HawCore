using System;
using System.Globalization;

namespace HawChow.EquipmentTimers.Ui;

// Parsed colour for the READY state. Kept free of UnityEngine so config parsing stays testable;
// the HUD turns it into a UnityEngine.Color at the call site.
public readonly struct TimerColor
{
    private TimerColor(float r, float g, float b)
    {
        R = r;
        G = g;
        B = b;
    }

    public float R { get; }

    public float G { get; }

    public float B { get; }

    public static TimerColor DefaultReady
    {
        get { return new TimerColor(0.42f, 0.95f, 0.35f); }
    }

    // InventorySlotAmmo.Setup stores floor(AmmoMaxCap / CostOfBullet) + BulletClipSize.
    public static int FrontReserveCapacity(int totalCapacity, int clipCapacity)
    {
        return clipCapacity < 0 || totalCapacity <= clipCapacity ? 0 : totalCapacity - clipCapacity;
    }

    // A missing/invalid pool is unknown, not empty. Extra rounds from a mod are capped at the yellow end.
    public static float? ReserveRatio(int rounds, int capacity)
    {
        return rounds < 0 || capacity <= 0 ? null : Math.Min(rounds, capacity) / (float)capacity;
    }

    public static TimerColor Reload(bool emptyMagazine, float? reserveRatio)
    {
        if (!reserveRatio.HasValue)
            return emptyMagazine ? new TimerColor(0.95f, 0.32f, 0.30f) : new TimerColor(0.95f, 0.79f, 0.30f);

        float t = reserveRatio.Value;
        return new TimerColor(0.82f + 0.13f * t, 0.11f + 0.68f * t, 0.15f + 0.15f * t);
    }

    // Keep the glyph mesh alive: only the alpha changes, twice per second with no time limit.
    public static float ReloadAlpha(float? reserveRatio, float now)
    {
        return reserveRatio == 0f && now % 1f >= 0.5f ? 0.25f : 1f;
    }
    // Accepts "r,g,b" in 0-1 or 0-255 space, or a "#RRGGBB" hex string.
    public static bool TryParse(string text, out TimerColor color)
    {
        color = DefaultReady;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        string value = text.Trim();
        if (value.StartsWith("#", StringComparison.Ordinal))
        {
            value = value.Substring(1);
            if (value.Length != 6)
                return false;
            if (!TryHex(value, 0, out float hr) || !TryHex(value, 2, out float hg) || !TryHex(value, 4, out float hb))
                return false;
            color = new TimerColor(hr, hg, hb);
            return true;
        }

        string[] parts = value.Split(',');
        if (parts.Length != 3)
            return false;
        if (!float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float r) ||
            !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float g) ||
            !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float b))
        {
            return false;
        }

        bool byteScale = r > 1f || g > 1f || b > 1f;
        float scale = byteScale ? 1f / 255f : 1f;
        color = new TimerColor(Clamp01(r * scale), Clamp01(g * scale), Clamp01(b * scale));
        return true;
    }

    private static bool TryHex(string value, int offset, out float channel)
    {
        channel = 0f;
        if (!byte.TryParse(value.Substring(offset, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte raw))
            return false;
        channel = raw / 255f;
        return true;
    }

    private static float Clamp01(float value)
    {
        if (value < 0f)
            return 0f;
        if (value > 1f)
            return 1f;
        return value;
    }
}
