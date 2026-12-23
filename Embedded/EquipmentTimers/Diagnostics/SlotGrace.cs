using System;

namespace HawChow.EquipmentTimers.Diagnostics;

// Bounded grace for the two things that used to blank a label for a frame: the per-slot backpack item
// momentarily failing to resolve, and the native name anchor momentarily reporting inactive during a
// HUD rebuild. Both are transient - the label is kept for a short window, then the row hides as
// before, so stale text or an old item can never survive.
public static class SlotGrace
{
    // A HUD rebuild hides the native name for a frame or two; well under a visible second.
    public const float DefaultAnchorSeconds = 0.18f;

    // The backpack entry can be missing for a frame while the equipped item is being swapped.
    public const float DefaultItemSeconds = 0.25f;

    public static bool KeepPrevious(bool havePrevious, float lostForSeconds, float limit)
    {
        if (!havePrevious)
            return false;
        if (float.IsNaN(lostForSeconds) || float.IsInfinity(lostForSeconds))
            return false;
        if (float.IsNaN(limit) || float.IsInfinity(limit) || limit <= 0f)
            return false;
        if (lostForSeconds < 0f)
            return false;
        return lostForSeconds <= limit;
    }

    // Seconds lost since the first failed read. The first failure starts the clock; a reset stores NaN.
    public static float Elapsed(float now, ref float lostSince)
    {
        if (float.IsNaN(lostSince))
            lostSince = now;
        return Math.Max(0f, now - lostSince);
    }

    public static void Clear(ref float lostSince)
    {
        lostSince = float.NaN;
    }
}
