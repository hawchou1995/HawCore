namespace HawChow.EquipmentTimers.Diagnostics;

// Pure decisions for keeping the label's TextMeshPro surface in sync with the native name it sits
// next to. They exist because the native HUD may swap the SAME TMP object's font or material (skin /
// language / resolution change) without the pointer changing, which the previous "only repair nulls"
// logic could not see and left a stale material on the label.
internal static class SurfaceSync
{
    // nativePointer == 0 means "the native side has nothing to offer" -> keep what we have.
    // Otherwise any pointer difference (including 0 vs non-0) means the label must be re-pointed.
    public static bool NeedsSync(long currentPointer, long nativePointer)
    {
        if (nativePointer == 0L)
            return false;
        return currentPointer != nativePointer;
    }

    // A shader swap is only observable once both sides have a material.
    public static bool NeedsShaderSync(long currentShaderPointer, long nativeShaderPointer)
    {
        if (nativeShaderPointer == 0L || currentShaderPointer == 0L)
            return false;
        return currentShaderPointer != nativeShaderPointer;
    }

    // The rect style can only be written once the label's RectTransform exists; the first build used
    // to call it before the assignment and silently skipped pivot/sizeDelta.
    public static bool CanApplyLayout(bool labelRectPresent)
    {
        return labelRectPresent;
    }

    // True when a surface change must also rebuild the glyph mesh (font/material/shader/rect swap).
    public static bool RequiresMeshRebuild(bool fontChanged, bool materialChanged, bool shaderChanged)
    {
        return fontChanged || materialChanged || shaderChanged;
    }
}
