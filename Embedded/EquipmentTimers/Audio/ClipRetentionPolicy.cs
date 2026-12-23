using System;

namespace HawChow.EquipmentTimers.Audio;

// Lifetime rule for decoded AudioClips that leave the cache. A one-shot keeps playing after the call that
// started it, so an evicted clip must never be destroyed immediately: it is retired with a deadline of
// "its own length plus a margin" and only destroyed once that deadline passed AND the source is not
// playing anything. Pure, so the head-less suite can assert it.
public static class ClipRetentionPolicy
{
    public const int MaxCachedClips = 6;
    public const float RetireMarginSeconds = 1f;
    public const float MaxClipLengthSeconds = 30f;

    // now + clip length + margin, clamped so a corrupt length can never postpone the release for ever.
    public static float RetireAt(float now, float clipLengthSeconds)
    {
        if (float.IsNaN(now) || float.IsInfinity(now))
            now = 0f;
        float length = clipLengthSeconds;
        if (float.IsNaN(length) || float.IsInfinity(length) || length < 0f)
            length = 0f;
        if (length > MaxClipLengthSeconds)
            length = MaxClipLengthSeconds;
        float deadline = now + length + RetireMarginSeconds;
        if (float.IsNaN(deadline) || float.IsInfinity(deadline))
            deadline = now + RetireMarginSeconds;
        return deadline;
    }

    // A retired clip may only be destroyed after its deadline and while nothing is playing.
    public static bool ShouldDestroy(float now, float retireAt, bool sourcePlaying)
    {
        if (sourcePlaying)
            return false;
        if (float.IsNaN(now) || float.IsNaN(retireAt))
            return false;
        return now >= retireAt;
    }

    public static bool IsOverCapacity(int cachedCount, int max)
    {
        int limit = max > 0 ? max : MaxCachedClips;
        return cachedCount > limit;
    }
}
