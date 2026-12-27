using System;

namespace HawChow.EquipmentTimers.Diagnostics;

// Pure gate for "may this label be on screen at all". 1.0.4 showed the label as soon as it had text,
// which let TMP's empty / stale quad reach the canvas as a short white line. The rules here are
// deliberately conservative and independent of Unity so they can be asserted head-lessly:
//
//   * empty or whitespace-free text can never be shown, whatever the mesh still holds;
//   * a label needs BOTH characters and vertices (a vertex buffer may have capacity without glyphs);
//   * a text that produced no glyphs is retried a bounded number of times, then left hidden;
//   * the "visible sample" log line may only fire one frame AFTER the row became valid and active.
internal static class VisibilityPolicy
{
    public const int MaxMeshRetries = 3;
    public const int InvalidMeshReportLimit = 3;

    // One frame at 60 fps is ~0.0167 s; a small positive margin means "strictly after the frame it was
    // shown in", without depending on Time.deltaTime.
    public const float VisibleSampleDelay = 0.0005f;

    public static bool HasText(string text)
    {
        return !string.IsNullOrEmpty(text);
    }

    // Readable glyphs exist only when TMP reported characters AND the mesh carries vertices.
    public static bool CanShow(int characterCount, int vertexCount)
    {
        return characterCount > 0 && vertexCount > 0;
    }

    public static bool ShouldShow(bool hasText, int characterCount, int vertexCount)
    {
        return hasText && CanShow(characterCount, vertexCount);
    }

    public static bool CanRetryMesh(int attempts)
    {
        return attempts < MaxMeshRetries;
    }

    // Cheap time/state gate, intentionally evaluated before any IL2CPP visibility/mesh reads.
    public static bool VisibleSampleEligible(bool alreadyReported, bool armed, float shownAt, float now)
    {
        if (alreadyReported || !armed)
            return false;
        if (float.IsNaN(now) || float.IsNaN(shownAt))
            return false;
        return !(now - shownAt < VisibleSampleDelay);
    }

    public static bool CanReportVisibleSample(
        bool alreadyReported,
        bool armed,
        float shownAt,
        float now,
        bool activeInHierarchy,
        int characterCount,
        int vertexCount)
    {
        if (!VisibleSampleEligible(alreadyReported, armed, shownAt, now))
            return false;
        if (!activeInHierarchy)
            return false;
        return CanShow(characterCount, vertexCount);
    }
}
