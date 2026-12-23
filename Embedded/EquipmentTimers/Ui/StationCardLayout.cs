using System;

namespace HawChow.EquipmentTimers.Ui;

internal static class StationCardLayout
{
    internal const int TrackedLimit = 64;
    private const float FrameMargin = 10f;
    internal const float Stroke = 1.5f;

    // Reserve room for the second registry without raising the total poll budget.
    internal static int FirstReadLimit(int peerCount) => TrackedLimit - Math.Min(peerCount, TrackedLimit / 2);

    internal static float Scale(float screenHeight) => Math.Clamp(screenHeight / 1080f, 0.8f, 1.5f);
    internal static int PreferredFontSize(float screenHeight) => (int)MathF.Round(14f * Scale(screenHeight));

    // TMP uses a tenth of the face scale for non-orthographic text.
    internal static float PromptCapHeight(float size, int pointSize, float scale, float cap, bool orthographic)
    {
        if (!(size > 0f && pointSize > 0 && scale > 0f && cap > 0f)) return 0f;
        float result = size / pointSize * scale * (orthographic ? 1f : .1f) * cap;
        return float.IsFinite(result) ? result : 0f;
    }

    internal static float GlyphQuadHeight(float y0, float y1, float y2, float y3)
    {
        float height = Math.Max(Math.Max(y0, y1), Math.Max(y2, y3)) - Math.Min(Math.Min(y0, y1), Math.Min(y2, y3));
        return float.IsFinite(height) ? height : 0f;
    }

    internal static float GlyphUpscale(float measured, float prompt)
    {
        if (!MeetsGlyphFloor(measured, measured) || !MeetsGlyphFloor(prompt, prompt)) return 0f;
        if (measured >= prompt) return 1f;
        float zoom = prompt / measured;
        if (zoom * measured < prompt) zoom = MathF.BitIncrement(zoom);
        return float.IsFinite(zoom) ? zoom : 0f;
    }

    internal static bool MeetsGlyphFloor(float measured, float hud) =>
        float.IsFinite(hud) && hud > 0f && float.IsFinite(measured) && measured >= hud;

    // Lay out the measured final text without changing its size. The icon only reserves clearance.
    internal static bool TryPlace(float bodyX, float bodyTop, float iconBottom, float width, float height,
        float screenWidth, float screenHeight, out float left, out float top)
    {
        float scale = Scale(screenHeight);
        float inset = (Stroke + 0.75f) * scale;
        left = bodyX - width * .5f;
        top = bodyTop - inset - height;
        if (float.IsFinite(iconBottom)) top = Math.Max(top, iconBottom + inset);
        float margin = FrameMargin + Stroke * scale;
        return width > 0f && height > 0f && float.IsFinite(left) && float.IsFinite(top)
            && top <= bodyTop + inset && left >= margin && top >= margin
            && left + width <= screenWidth - margin && top + height <= screenHeight - margin;
    }
}

internal struct StationPromptFloor
{
    private float _pixels;
    private int _height;

    internal static bool Valid(float pixels, int screenHeight) => float.IsFinite(pixels) && pixels > 0f && pixels <= screenHeight;

    internal float Observe(float promptPixels, int screenHeight)
    {
        if (screenHeight <= 0) return 0f;
        if (Valid(promptPixels, screenHeight))
        {
            _pixels = promptPixels;
            _height = screenHeight;
        }
        // An unreadable prompt on an unverified resize must not lower the last known floor.
        return _height > 0 ? Math.Max(_pixels, _pixels * (screenHeight / (float)_height)) : 0f;
    }
}
