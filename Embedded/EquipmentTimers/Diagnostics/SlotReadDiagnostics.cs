using System;

namespace HawChow.EquipmentTimers.Diagnostics;

// Bounded diagnostics for the native HUD slot read.
//
// Why this exists: in the 2026-10-25 11:48 session every one of the four slots logged
// "[hud] slot GearStandard unavailable: MissingMethodException" and nothing else, because the read
// site packed three native members into one guarded expression and only printed the exception type.
// The message of an il2cpp exception names the member that refused the call, so it has to be logged -
// but exactly once per slot, from a per-frame pump, or the bounded budget is spent on four sentences.
internal sealed class SlotReadDiagnostics
{
    private readonly bool[] _reported;

    public SlotReadDiagnostics(int slotCount)
    {
        _reported = new bool[slotCount < 0 ? 0 : slotCount];
    }

    public int SlotCount
    {
        get { return _reported.Length; }
    }

    // The full line: which slot, which interop member, which exception - and its message.
    public static string Describe(string slot, string member, Exception error)
    {
        string type = error == null ? "unknown" : error.GetType().Name;
        string message = error == null ? string.Empty : error.Message;
        return "[hud] slot " + slot + " native read failed in " + member + ": " + type +
               (string.IsNullOrEmpty(message) ? "." : ": " + message);
    }

    // True only for the first report of a given slot; every later frame is silent.
    public bool ShouldReport(int slotIndex)
    {
        if (slotIndex < 0 || slotIndex >= _reported.Length)
            return false;
        if (_reported[slotIndex])
            return false;
        _reported[slotIndex] = true;
        return true;
    }

    public bool WasReported(int slotIndex)
    {
        return slotIndex >= 0 && slotIndex < _reported.Length && _reported[slotIndex];
    }

    public void Reset()
    {
        Array.Clear(_reported, 0, _reported.Length);
    }
}
