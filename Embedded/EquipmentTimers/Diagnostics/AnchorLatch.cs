using System;

namespace HawChow.EquipmentTimers.Diagnostics;

// Keeps the timer label attached to ONE native TMP name even though the game alternates that slot's
// name object between siblings ("Archetype Name" / "Archetype Name (1)") on many frames.
//
// The 1.0.2 session destroyed and rebuilt the label on every such flip (25 rebuilds for 4 rows), which
// is exactly what stops TextMeshPro from ever producing a glyph mesh. The rule here is deliberately
// sticky: while the anchor we already hold is still usable, a different candidate is ignored. A
// candidate is only offered after the held anchor stayed unusable for holdSeconds.
//
// Adoption is TRANSACTIONAL: ShouldAdopt() only decides, it never commits. The caller moves the label
// first (parent, font, rect) and calls Commit() only when that really worked. A candidate without a
// usable parent, or a SetParent that throws, therefore leaves the latch on the old anchor and the next
// frame retries instead of being locked onto a label that still sits under the old parent.
internal sealed class AnchorLatch
{
    public const float DefaultHoldSeconds = 0.35f;

    private long _held;
    private float _pendingSince = float.NaN;

    public long Held
    {
        get { return _held; }
    }

    public bool IsHolding
    {
        get { return _held != 0L; }
    }

    // True when the caller should TRY to move the label onto `candidate`. Nothing is committed here:
    // call Commit(candidate) after the move succeeded, otherwise the next frame asks again.
    //
    // heldInactive is the "the anchor we hold is not rendering any more" fact (destroyed, or its
    // GameObject is inactive because the HUD swapped to the sibling name). In that state the switch is
    // allowed IMMEDIATELY: since 1.0.9 a rebind no longer destroys the label, so there is no rebuild
    // cost to debounce, and waiting the hold window is exactly what left a blank or stale label on
    // screen during a weapon swap. The debounced path still covers a held anchor that is alive and
    // active but merely disabled.
    public bool ShouldAdopt(long candidate, bool heldUsable, float now, float holdSeconds, bool heldInactive)
    {
        if (candidate == 0L)
            return false;
        if (_held == candidate)
        {
            _pendingSince = float.NaN;
            return false;
        }
        if (_held != 0L && heldUsable)
        {
            // Hysteresis: the anchor we already use still renders, so hold it.
            _pendingSince = float.NaN;
            return false;
        }
        if (_held == 0L)
            return true;
        if (heldInactive)
        {
            // Nothing is on screen through the old anchor: switch now instead of waiting.
            _pendingSince = float.NaN;
            return true;
        }

        if (float.IsNaN(_pendingSince))
            _pendingSince = now;

        float hold = holdSeconds > 0f ? holdSeconds : 0f;
        if (!float.IsNaN(now) && now - _pendingSince < hold)
            return false;

        return true;
    }

    public bool ShouldAdopt(long candidate, bool heldUsable, float now, float holdSeconds)
    {
        return ShouldAdopt(candidate, heldUsable, now, holdSeconds, false);
    }

    public bool ShouldAdopt(long candidate, bool heldUsable, float now)
    {
        return ShouldAdopt(candidate, heldUsable, now, DefaultHoldSeconds, false);
    }
    // Commits an adoption that actually happened on the label. A failed rebind must never call this.
    public bool Commit(long pointer)
    {
        if (pointer == 0L)
            return false;
        _held = pointer;
        _pendingSince = float.NaN;
        return true;
    }

    // Explicit assignment (used when the label is created for this anchor).
    public void Hold(long pointer)
    {
        Commit(pointer);
    }

    // Drops the armed window without changing the held anchor (used when the native side stops
    // offering a candidate), so a stale timer cannot adopt something that is already gone.
    public void CancelPending()
    {
        _pendingSince = float.NaN;
    }

    public void Reset()
    {
        _held = 0L;
        _pendingSince = float.NaN;
    }
}
