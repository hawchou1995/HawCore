using TMPro;
using UnityEngine;

namespace HawChow.EquipmentTimers.Ui;

// One shared measurement: the world/screen X of a native TMP's real glyph left edge (the rect's left
// edge while the mesh does not exist yet). The timer label uses it for its own row.
// uses it to find the primary/secondary ammo column. False whenever it cannot be measured, so the
// caller can fail closed instead of guessing a coordinate.
internal static class TmpColumnProbe
{
    private const float MinGlyphWidth = 0.0001f;

    internal static bool TryMeasureLeftEdge(TextMeshPro text, RectTransform rect, out float worldX)
    {
        worldX = 0f;
        if (rect == null || !TimerSlotRow.IsAlive(text))
            return false;

        try
        {
            Vector3 local;
            Bounds bounds = text.textBounds;
            if (bounds.size.x > MinGlyphWidth)
            {
                local = new Vector3(bounds.min.x, bounds.center.y, 0f);
            }
            else
            {
                Rect own = rect.rect;
                if (!(own.width > 0f))
                    return false;
                local = new Vector3(own.xMin, own.center.y, 0f);
            }

            Vector3 world = text.transform.TransformPoint(local);
            if (float.IsNaN(world.x) || float.IsInfinity(world.x))
                return false;
            worldX = world.x;
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsUsable(TextMeshPro text)
    {
        return TimerSlotRow.IsUsable(text);
    }

    // World-X interval a native TMP really occupies: the glyph bounds when they exist, the rect otherwise.
    // Measurement helper shared by the label placement path.
    internal static bool TryMeasureEdges(TextMeshPro text, out float worldLeft, out float worldRight)
    {
        worldLeft = 0f;
        worldRight = 0f;
        if (!TimerSlotRow.IsAlive(text))
            return false;

        RectTransform rect = RectOf(text);
        if (rect == null)
            return false;

        try
        {
            float min;
            float max;
            Bounds bounds = text.textBounds;
            if (bounds.size.x > MinGlyphWidth)
            {
                min = bounds.min.x;
                max = bounds.max.x;
            }
            else
            {
                Rect own = rect.rect;
                if (!(own.width > 0f))
                    return false;
                min = own.xMin;
                max = own.xMax;
            }

            Vector3 left = text.transform.TransformPoint(new Vector3(min, bounds.center.y, 0f));
            Vector3 right = text.transform.TransformPoint(new Vector3(max, bounds.center.y, 0f));
            if (float.IsNaN(left.x) || float.IsInfinity(left.x) || float.IsNaN(right.x) || float.IsInfinity(right.x))
                return false;
            if (right.x < left.x)
            {
                float swap = left.x;
                left.x = right.x;
                right.x = swap;
            }
            if (!(right.x > left.x))
                return false;

            worldLeft = left.x;
            worldRight = right.x;
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static RectTransform RectOf(TextMeshPro text)
    {
        if (!TimerSlotRow.IsAlive(text))
            return null;
        try
        {
            return text.transform.TryCast<RectTransform>();
        }
        catch
        {
            return null;
        }
    }
}
