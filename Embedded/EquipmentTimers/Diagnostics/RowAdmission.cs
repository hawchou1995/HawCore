namespace HawChow.EquipmentTimers.Diagnostics;

// The budget for real TextMeshPro label CREATION, owned by one frame.
//
// Why it is a budget at all: creating a label is the expensive half of a row - a GameObject, a
// TextMeshPro (its TextInfo, its material instance), a font/material copy and then its first glyph
// mesh. The 2026-11-28 session measured what the equipment HUD's frame did as a whole: the first
// in-level frame reported `EquipmentTimerOverlay.Update:40.7ms` (LogOutput.log line 3582, frame
// 91838). That number is a TOTAL for the frame; it is not a per-phase measurement, and nothing in
// this file claims the creation is what the 40.7 ms was spent on. The budget only guarantees that a
// frame can never build more than one label, so the cost can no longer multiply inside one frame.
//
// What is NOT paced, on purpose:
//   * registering a managed row for a slot (ScanSlots) - every slot still binds on the frame it
//     resolves, so item binding and first sampling stay exactly where they were;
//   * an existing label, and a rebind of one: only the first TMP creation consumes budget;
//   * a candidate that is not usable this frame (an inactive native name): nothing is attempted, so
//     nothing is consumed - the row simply waits for a name that can host it.
//
// A FAILED creation still consumes: the caller consumes first, then tries, so a native name that
// makes CreateLabel throw cannot be retried by four rows in the same frame.
//
// The first mesh build is a separate cost and is deliberately NOT paced here: it happens when a row
// first has text to paint, which can land on a different frame than its creation and can already be
// shared with a glyph the atlas has cached. Bounding it would need its own state on a different
// object (the row, not the pump) and is not attempted in this version.
internal struct RowAdmission
{
    public const int RowsPerFrame = 1;

    private int _used;

    public int Used
    {
        get { return _used; }
    }

    public bool CanBuild
    {
        get { return _used < RowsPerFrame; }
    }

    // Call immediately BEFORE a real CreateLabel attempt - including one that then fails.
    public void Consume()
    {
        _used++;
    }

    // The budget belongs to one Unity frame. Comparing the frame index, instead of resetting on every
    // entry, keeps "one per frame" true even if a second pump ever lands inside the same frame.
    public static bool IsNewFrame(int lastFrame, int frame)
    {
        return frame != lastFrame;
    }
}
