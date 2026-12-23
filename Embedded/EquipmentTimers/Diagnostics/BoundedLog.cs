using System;

namespace HawChow.EquipmentTimers.Diagnostics;

// Bounded logging: the HUD logs transitions, never frames. Once the budget is spent the plugin
// stays silent except for a single "budget reached" line, so a long session cannot flood the
// BepInEx console or the LogOutput.log file.
//
// Callers that would have to build a message out of native values must check HasInfoBudget (or use
// the Func overload) so nothing is formatted once the budget is gone.
public sealed class BoundedLog
{
    public const int MinimumBudget = 4;
    public const int WarnCap = 8;

    private readonly Action<string> _info;
    private readonly Action<string> _warn;
    private int _budget;
    private int _infoUsed;
    private int _warnUsed;
    private int _suppressed;
    private bool _suppressionReported;

    public BoundedLog(Action<string> info, Action<string> warn, int budget)
    {
        _info = info;
        _warn = warn;
        _budget = budget < MinimumBudget ? MinimumBudget : budget;
    }

    public int Budget
    {
        get { return _budget; }
    }

    public int InfoCount
    {
        get { return _infoUsed; }
    }

    public int WarnCount
    {
        get { return _warnUsed; }
    }

    public int DroppedCount
    {
        get { return _suppressed; }
    }

    public bool HasInfoBudget
    {
        get { return _info != null && _infoUsed < _budget; }
    }

    public bool HasWarnBudget
    {
        get { return _warn != null && _warnUsed < WarnCap; }
    }

    // Lets the owner follow a live config value without recreating the log (and losing the count).
    public void SetBudget(int budget)
    {
        _budget = budget < MinimumBudget ? MinimumBudget : budget;
    }

    public void Info(string message)
    {
        if (_info == null || message == null)
            return;
        if (_infoUsed < _budget)
        {
            _infoUsed++;
            _info(message);
            return;
        }

        _suppressed++;
        if (!_suppressionReported)
        {
            _suppressionReported = true;
            _info("[log] budget of " + _budget + " lines reached; further detail is suppressed.");
        }
    }

    // The factory is not invoked once the budget is spent, so no string is allocated for a line that
    // will never be written.
    public void Info(Func<string> factory)
    {
        if (factory == null || !HasInfoBudget)
        {
            if (factory != null && _info != null)
                _suppressed++;
            return;
        }

        Info(factory());
    }

    public void Warn(string message)
    {
        if (_warn == null || message == null)
            return;
        if (_warnUsed >= WarnCap)
        {
            _suppressed++;
            return;
        }

        _warnUsed++;
        _warn(message);
    }
}
