using System;

namespace HawChow.EquipmentTimers.Diagnostics;

// "Log once per distinct state" gate. The HUD calls its reset path from a native method that runs at
// frame rate in the menu, so a log line has to be emitted only when the reported state actually
// changes; otherwise the bounded budget is spent on a single repeating sentence.
internal sealed class RepeatGate
{
    private int _rows = int.MinValue;
    private string _reason;

    public bool ShouldLog(int rows, string reason)
    {
        if (_rows == rows && string.Equals(_reason, reason, StringComparison.Ordinal))
            return false;
        _rows = rows;
        _reason = reason;
        return true;
    }

    public void Reset()
    {
        _rows = int.MinValue;
        _reason = null;
    }
}
