using System;

namespace HawChow.EquipmentTimers.Ui;

// Pure anchor arithmetic for "left of the native equipment name". All values are canvas units of
// the parent the native TextMeshPro already lives in, so the label inherits the HUD canvas scale
// and follows UpdateSlotPositions() without any extra projection work.
public static class TimerLayout
{
    public const float DefaultGapRatio = 0.22f;
    public const float DefaultMinGap = 2f;
    public const float DefaultMaxGap = 40f;
    public const float DefaultWidthRatio = 4f;
    public const float DefaultMinWidth = 24f;

    public static float Gap(float fontSize, float gapRatio, float minGap, float maxGap)
    {
        float ratio = Sanitize(gapRatio, DefaultGapRatio, 0.02f, 1.5f);
        float low = Sanitize(minGap, DefaultMinGap, 0f, 40f);
        float high = Sanitize(maxGap, DefaultMaxGap, low, 200f);
        float size = fontSize > 0f ? fontSize : 12f;
        return Clamp(size * ratio, low, high);
    }

    // Right edge of the label sits one gap left of the native name's left edge. Reading the live
    // native rect each frame is what keeps the pair aligned after a HUD scale or slot reshuffle.
    public static float LabelAnchoredX(float nativeAnchoredX, float nativeWidth, float nativePivotX, float gap)
    {
        float width = nativeWidth > 0f ? nativeWidth : 0f;
        return nativeAnchoredX - width * nativePivotX - gap;
    }

    // The label renders right-aligned from that edge, so the width only needs to be wide enough to
    // hold the longest string; it never pushes the visible text away from the native name.
    public static float LabelWidth(float fontSize, float widthRatio, float minWidth)
    {
        float ratio = Sanitize(widthRatio, DefaultWidthRatio, 1.5f, 12f);
        float floor = Sanitize(minWidth, DefaultMinWidth, 8f, 200f);
        float size = fontSize > 0f ? fontSize : 12f;
        return Math.Max(floor, size * ratio);
    }

    // The label pivots on its own vertical centre, so the native pivot has to be folded out before
    // both texts share a baseline.
    public static float LabelAnchoredY(float nativeAnchoredY, float nativeHeight, float nativePivotY)
    {
        float height = nativeHeight > 0f ? nativeHeight : 0f;
        return nativeAnchoredY + height * (0.5f - nativePivotY);
    }

    // Anchor from the native text's *real glyph* left edge instead of its rect. glyphLeftDelta is the
    // distance from the native transform origin to that glyph edge, in parent-local units, so the
    // result is independent of the rect width, the pivot and of stretch anchors.
    public static float LabelAnchoredXFromGlyph(float nativeAnchoredX, float glyphLeftDelta, float gap)
    {
        return nativeAnchoredX + glyphLeftDelta - gap;
    }

    // A stretch pair only describes a rectangle of the parent, not a point. Unity resolves
    // anchoredPosition against Lerp(anchorMin, anchorMax, pivot), and with anchorMin != anchorMax the
    // rect size is the anchor span PLUS sizeDelta. Copying the native stretch range onto our label
    // therefore gave it a parent-wide rect and a pivot on the far edge of that span - the label was
    // placed outside the HUD. The native name's own anchoredPosition is measured from exactly this
    // same lerp point, so collapsing the pair to one point keeps the arithmetic in native space while
    // the label keeps a real, fixed-size rect.
    public static float PointAnchorX(float anchorMinX, float anchorMaxX, float pivotX)
    {
        float min = Clean(anchorMinX);
        float max = Clean(anchorMaxX);
        float pivot = Clean(pivotX);
        return min + (max - min) * pivot;
    }

    public static float PointAnchorY(float anchorMinY, float anchorMaxY, float pivotY)
    {
        float min = Clean(anchorMinY);
        float max = Clean(anchorMaxY);
        float pivot = Clean(pivotY);
        return min + (max - min) * pivot;
    }

    // Used to notice that the native name re-anchored (HUD rebuild / scale change) so the label mirror
    // can follow without writing the rect every frame.
    public static bool SameAnchor(float left, float right)
    {
        if (float.IsNaN(left) || float.IsNaN(right) || float.IsInfinity(left) || float.IsInfinity(right))
            return false;
        return Math.Abs(left - right) <= 0.0005f;
    }

    // ---------------------------------------------------------------- shared left column

    public const int MaxColumnSlots = 4;

    // Leftmost usable native glyph edge of this frame, in the one space all four native names share
    // (world/screen X). Entries that are not finite belong to a row whose mesh has not been generated
    // yet and are skipped rather than treated as zero, which would drag the whole column to the left
    // edge of the canvas.
    public static bool TryLeftmostEdge(float[] edges, int count, out float leftmost)
    {
        leftmost = 0f;
        if (edges == null)
            return false;
        bool found = false;
        int limit = count < edges.Length ? count : edges.Length;
        for (int i = 0; i < limit; i++)
        {
            float edge = edges[i];
            if (float.IsNaN(edge) || float.IsInfinity(edge))
                continue;
            if (!found || edge < leftmost)
            {
                leftmost = edge;
                found = true;
            }
        }
        return found;
    }

    // World/screen X -> the local X of one label's own parent. The four native names do not have to
    // share a parent: each row projects the ONE shared world column back into its own space, so a
    // different parent scale or offset can never shift its anchoredPosition. Unusable conversions
    // (zero/NaN scale, NaN origin) are reported as false and the caller keeps its previous local
    // anchor.
    public static bool TryParentLocalX(float worldX, float parentWorldX, float parentLossyScaleX, out float localX)
    {
        localX = 0f;
        if (float.IsNaN(worldX) || float.IsInfinity(worldX))
            return false;
        if (float.IsNaN(parentWorldX) || float.IsInfinity(parentWorldX))
            return false;
        if (float.IsNaN(parentLossyScaleX) || float.IsInfinity(parentLossyScaleX))
            return false;
        if (Math.Abs(parentLossyScaleX) <= 1e-6f)
            return false;
        float value = (worldX - parentWorldX) / parentLossyScaleX;
        if (float.IsNaN(value) || float.IsInfinity(value))
            return false;
        localX = value;
        return true;
    }

    // One row's limit for the shared column, in world/screen units: the label may start here so that its
    // right end still stops one `gap` before its own native name. A label is left-aligned on the shared
    // column, so the whole point of this value is the inequality
    //   column + labelWidth <= nameLeftEdge - gap
    // which is enforced by construction. A non-finite edge or width means "this row cannot vote".
    public static float ColumnLimit(float nameLeftEdge, float labelWidth, float gap)
    {
        if (!Finite(nameLeftEdge) || !Finite(labelWidth))
            return float.NaN;
        float width = labelWidth > 0f ? labelWidth : 0f;
        float space = Finite(gap) && gap > 0f ? gap : 0f;
        float limit = nameLeftEdge - width - space;
        return Finite(limit) ? limit : float.NaN;
    }

    // The ONE left edge every label shares this frame: the minimum of the per-row limits above. Every
    // row keeps its own gap and its own measured text width, so the shared column is the safe envelope
    // of all of them - the widest label under the leftmost name decides, and no label can reach a name.
    // Rows whose values are unusable are skipped; false when no row can vote (fail-closed).
    public static bool TryColumnLeftEdge(float[] nameLeftEdges, float[] labelWidths, float[] gaps, int count, out float leftEdge)
    {
        leftEdge = 0f;
        if (nameLeftEdges == null || labelWidths == null || gaps == null)
            return false;

        int limit = Math.Min(count, Math.Min(nameLeftEdges.Length, Math.Min(labelWidths.Length, gaps.Length)));
        bool found = false;
        for (int i = 0; i < limit; i++)
        {
            float candidate = ColumnLimit(nameLeftEdges[i], labelWidths[i], gaps[i]);
            if (!Finite(candidate))
                continue;
            if (!found || candidate < leftEdge)
            {
                leftEdge = candidate;
                found = true;
            }
        }
        return found;
    }

    // A RectTransform measures anchoredPosition from this point of its parent rect:
    //   reference = rect.xMin + anchorNormalized * rect.width
    // A centred anchor hides it; a left/right pivot or a stretch anchor in the parent does not, so it has
    // to be folded out before a parent-local coordinate becomes an anchoredPosition.
    public static float AnchorReferenceLocalX(float parentRectXMin, float parentRectWidth, float anchorX)
    {
        return Clean(parentRectXMin) + Clean(parentRectWidth) * Clean(anchorX);
    }

    // anchoredPosition.x that puts the label's LEFT edge (pivot 0) exactly on columnWorldX, living in a
    // parent with this world origin/scale and this rect/anchor.
    public static bool TryPlaceLeftEdge(
        float columnWorldX,
        float parentWorldX,
        float parentLossyScaleX,
        float parentRectXMin,
        float parentRectWidth,
        float anchorX,
        out float anchoredPositionX)
    {
        anchoredPositionX = 0f;
        if (!Finite(parentRectXMin) || !Finite(parentRectWidth) || !Finite(anchorX))
            return false;
        if (!TryParentLocalX(columnWorldX, parentWorldX, parentLossyScaleX, out float localX))
            return false;
        float value = localX - AnchorReferenceLocalX(parentRectXMin, parentRectWidth, anchorX);
        if (!Finite(value))
            return false;
        anchoredPositionX = value;
        return true;
    }

    // Inverse of TryPlaceLeftEdge: the parent-local left edge a label really ends up on. Kept public so
    // the head-less tests can prove the round trip instead of trusting the arithmetic.
    public static float PlacedLeftEdge(float anchoredPositionX, float parentRectXMin, float parentRectWidth, float anchorX)
    {
        return Clean(anchoredPositionX) + AnchorReferenceLocalX(parentRectXMin, parentRectWidth, anchorX);
    }

    // Inverse of TryPlaceLeftEdge: the world X a label's anchoredPosition currently corresponds to, using
    // THAT label's own anchor normalised X. anchoredPosition is measured from the anchor point of the
    // transform that owns it, so reading another transform's anchor (e.g. the native name's 0 or 1) while
    // keeping this label's anchoredPosition produces a different world X - a first frame whose label still
    // carries the default (0.5) anchor is exactly that case.
    public static bool TryProbeWorldX(
        float parentWorldX,
        float parentLossyScaleX,
        float parentRectXMin,
        float parentRectWidth,
        float anchorX,
        float anchoredPositionX,
        out float worldX)
    {
        worldX = 0f;
        if (!Finite(parentWorldX) || !Finite(parentLossyScaleX) || !Finite(parentRectXMin)
            || !Finite(parentRectWidth) || !Finite(anchorX) || !Finite(anchoredPositionX))
            return false;
        if (Math.Abs(parentLossyScaleX) <= 1e-6f)
            return false;

        float localX = PlacedLeftEdge(anchoredPositionX, parentRectXMin, parentRectWidth, anchorX);
        if (!Finite(localX))
            return false;
        float value = parentWorldX + localX * parentLossyScaleX;
        if (!Finite(value))
            return false;
        worldX = value;
        return true;
    }

    private static bool Finite(float value)
    {
        return !float.IsNaN(value) && !float.IsInfinity(value);
    }


    // A timer glyph can have shorter vertical bounds than the native name, even in the same TMP font.
    // If the measured timer glyph is shorter, add a 10% readability margin to the exact height ratio.
    // Equal/taller glyphs are not enlarged, and invalid measurements never affect the font.
    public static float FontScaleToMatchGlyphHeight(float nativeHeight, float labelHeight)
    {
        if (float.IsNaN(nativeHeight) || float.IsInfinity(nativeHeight) || nativeHeight <= 0f)
            return 1f;
        if (float.IsNaN(labelHeight) || float.IsInfinity(labelHeight) || labelHeight <= 0f)
            return 1f;
        float ratio = nativeHeight / labelHeight;
        if (float.IsNaN(ratio) || float.IsInfinity(ratio) || ratio <= 1f)
            return 1f;
        float scale = ratio * 1.10f;
        return float.IsNaN(scale) || float.IsInfinity(scale) ? ratio : scale;
    }

    private static float Clean(float value)
    {
        if (float.IsNaN(value) || float.IsInfinity(value))
            return 0f;
        return value;
    }
    private static float Sanitize(float value, float fallback, float min, float max)
    {
        if (float.IsNaN(value) || float.IsInfinity(value))
            return fallback;
        return Clamp(value, min, max);
    }

    private static float Clamp(float value, float min, float max)
    {
        if (value < min)
            return min;
        if (value > max)
            return max;
        return value;
    }
}
