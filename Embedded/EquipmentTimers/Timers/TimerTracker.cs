using System;

namespace HawChow.EquipmentTimers.Timers;

// Pure per-row decision machine: one instance per (slot, timer kind).
//
// Rules that matter for the acceptance criteria:
//   * Green + READY + one sound need a native completion edge, or the scanner's validated effective-clock deadline, for a session this tracker saw start.
//     Countdown-to-zero alone never completes weapon/reload timers.
//   * The first sample after attach / level load / HUD rebuild never satisfies "saw the start",
//     so a mid-action attach finishes silently.
//   * Cancel, weapon switch and teardown drop the row without a sound.
//   * Repeated identical frames are idempotent: no double completion, no text churn.
//   * A countdown that overshoots is hidden but the session stays under observation, so a real
//     completion that lands later still fires exactly once.
//   * A new action during the READY window retracts the old green on that same frame and starts
//     timing immediately.
public sealed class TimerTracker
{
    private readonly TimerKind _kind;
    private TimerPolicy _policy;

    private bool _hasSample;
    private bool _inSession;
    private bool _watchedStart;
    private bool _lastActive;
    private bool _scannerClockSawPositiveRemaining;
    private bool _scannerClockExpired;
    private float _scannerRechargeStartTime;
    private bool _scannerRechargeStartTimeKnown;
    private bool _meleeDoneFired;
    private int _lastClip;
    private bool _clipProgressed;
    private bool _reserveKnownAtStart;
    private int _reserveAtStart;
    private float _lastNow;
    private float _overrunSeconds;
    private bool _overrunHidden;
    private bool _ready;
    private float _readyUntil;

    public TimerTracker(TimerKind kind, TimerPolicy policy)
    {
        _kind = kind;
        _policy = policy ?? TimerPolicy.Default();
    }

    public TimerKind Kind
    {
        get { return _kind; }
    }

    public TimerPolicy Policy
    {
        get { return _policy; }
        set
        {
            if (value != null)
                _policy = value;
        }
    }

    public int Completions { get; private set; }

    public int SuppressedCompletions { get; private set; }

    public bool ReadyActive
    {
        get { return _ready; }
    }
    public bool ScannerComplete { get; private set; }

    // True while the countdown itself is no longer trustworthy but the native action is still
    // running: the label is hidden, the session keeps being observed.
    public bool OverrunHidden
    {
        get { return _overrunHidden; }
    }

    public void Reset()
    {
        _hasSample = false;
        _inSession = false;
        _watchedStart = false;
        _lastActive = false;
        _scannerClockSawPositiveRemaining = false;
        _scannerClockExpired = false;
        _scannerRechargeStartTime = 0f;
        _scannerRechargeStartTimeKnown = false;
        ScannerComplete = false;
        _meleeDoneFired = false;
        _lastClip = 0;
        _clipProgressed = false;
        _reserveKnownAtStart = false;
        _reserveAtStart = 0;
        _lastNow = 0f;
        _overrunSeconds = 0f;
        _overrunHidden = false;
        _ready = false;
        _readyUntil = 0f;
    }

    public TimerRowView Observe(in TimerSample sample)
    {
        if (_kind == TimerKind.ScannerRecharge && !sample.ScannerStateKnown && !sample.Cancelled)
        {
            // Failure to read m_recharging is not evidence of idle/teardown. Preserve the observed
            // cooldown identity and completion latch, including a READY window already in progress.
            bool nowKnown = !float.IsNaN(sample.Now) && !float.IsInfinity(sample.Now);
            if (_ready && (!nowKnown || sample.Now < _readyUntil))
                return TimerRowView.Completed(_policy.ReadyText);
            _ready = false;
            return TimerRowView.Hidden;
        }
        bool first = !_hasSample;
        _hasSample = true;

        float now = sample.Now;
        float delta = _lastNow > 0f ? TimerPolicy.Clamp(now - _lastNow, 0f, 0.5f) : 0f;
        if (first)
            delta = 0f;
        _lastNow = now;

        bool wasActive = _lastActive;
        bool nativeStart = sample.Active && !wasActive;
        bool scannerClockRearmed = _kind == TimerKind.ScannerRecharge && sample.Active
            && sample.RemainingKnown && sample.Remaining > 0f
            && !float.IsNaN(sample.Remaining) && !float.IsInfinity(sample.Remaining)
            && sample.ScannerStartTimeKnown && _scannerRechargeStartTimeKnown
            && sample.ScannerStartTime > _scannerRechargeStartTime;
        bool scannerComplete = false;
        if (_kind == TimerKind.ScannerRecharge)
        {
            if (!sample.Active)
            {
                _scannerClockSawPositiveRemaining = false;
                _scannerClockExpired = false;
                _scannerRechargeStartTime = 0f;
                _scannerRechargeStartTimeKnown = false;
            }
            else
            {
                if (scannerClockRearmed && _inSession)
                {
                    _inSession = false;
                    SuppressedCompletions++;
                    _overrunSeconds = 0f;
                    _overrunHidden = false;
                }
                if (nativeStart || scannerClockRearmed)
                {
                    _scannerClockSawPositiveRemaining = false;
                    _scannerClockExpired = false;
                    _scannerRechargeStartTime = 0f;
                    _scannerRechargeStartTimeKnown = false;
                }
                if (sample.ScannerStartTimeKnown && !_scannerRechargeStartTimeKnown)
                {
                    _scannerRechargeStartTime = sample.ScannerStartTime;
                    _scannerRechargeStartTimeKnown = true;
                }
                if (sample.RemainingKnown && sample.Remaining > 0f
                    && !float.IsNaN(sample.Remaining) && !float.IsInfinity(sample.Remaining))
                {
                    _scannerClockSawPositiveRemaining = true;
                    _overrunSeconds = 0f;
                    _overrunHidden = false;
                }
                if (_scannerClockSawPositiveRemaining
                    && NativeRules.IsScannerComplete(sample.Active, sample.RemainingKnown, sample.Remaining))
                    _scannerClockExpired = true;
            }
            scannerComplete = !sample.Active || _scannerClockExpired;
            ScannerComplete = scannerComplete;
        }
        bool activeNow = sample.Active && !scannerComplete;
        _lastActive = sample.Active;

        if (sample.Cancelled)
        {
            if (_inSession)
            {
                _inSession = false;
                SuppressedCompletions++;
            }
            _ready = false;
            _overrunHidden = false;
            _scannerClockSawPositiveRemaining = false;
            _scannerClockExpired = false;
            _scannerRechargeStartTime = 0f;
            _scannerRechargeStartTimeKnown = false;
            ScannerComplete = false;
            return TimerRowView.Hidden;
        }

        // A real rising edge of the native action, observed while nothing was running.
        bool newSession = activeNow && !_inSession && (!wasActive || scannerClockRearmed);

        if (_ready)
        {
            if (newSession)
            {
                // New work started: the old green is stale this very frame.
                _ready = false;
            }
            else if (now < _readyUntil)
            {
                return TimerRowView.Completed(_policy.ReadyText);
            }
            else
            {
                _ready = false;
                return TimerRowView.Hidden;
            }
        }

        // A melee completion is terminal even when the sampler marks Active=false on the Done edge.
        if (_kind == TimerKind.MeleeCharge && sample.Done && _inSession && !_meleeDoneFired)
        {
            _meleeDoneFired = true;
            _inSession = false;
            _overrunHidden = false;
            return Complete(now, _watchedStart);
        }

        if (activeNow)
        {
            if (!_inSession)
            {
                _inSession = true;
                // A session whose start happened before this tracker's first sample may render, but
                // it can never claim completion.
                _watchedStart = !first && (!wasActive || scannerClockRearmed);
                _lastClip = sample.Clip;
                _clipProgressed = false;
                _reserveKnownAtStart = sample.ReserveKnown;
                _reserveAtStart = sample.Reserve;
                _meleeDoneFired = false;
                _overrunSeconds = 0f;
                _overrunHidden = false;
            }
            else if (sample.Clip > _lastClip)
            {
                // Shell-by-shell / staged reload: the clip grew, so the estimate restarts and any
                // overshoot is forgotten.
                _lastClip = sample.Clip;
                _clipProgressed = true;
                _overrunSeconds = 0f;
                _overrunHidden = false;
            }


            if (_kind == TimerKind.ScannerRecharge && !sample.RemainingKnown)
            {
                // Keep observing the native m_recharging edge, but never display the base duration or
                // accrue an overrun from a duration whose modifier/clock could not be verified.
                _overrunSeconds = 0f;
                _overrunHidden = false;
                return TimerRowView.Hidden;
            }

            if (_overrunHidden)
            {
                // No trustworthy countdown, but the native action is still running: stay silent and
                // keep observing instead of dropping the session.
                return TimerRowView.Hidden;
            }

            if (sample.Remaining > 0f)
            {
                _overrunSeconds = 0f;
            }
            else
            {
                _overrunSeconds += delta;
                if (_overrunSeconds > _policy.OverrunGraceSeconds)
                {
                    _overrunHidden = true;
                    return TimerRowView.Hidden;
                }
            }

            return TimerRowView.Countdown(_policy.FormatCountdown(sample.Remaining, sample.Approximate));
        }

        if (_inSession)
        {
            bool confirmed = _kind switch
            {
                TimerKind.Reload => NativeRules.IsReloadComplete(
                    sample.ClipFull, _clipProgressed, _reserveKnownAtStart, _reserveAtStart, sample.ReserveKnown, sample.Reserve),
                TimerKind.ScannerRecharge => scannerComplete,
                _ => false
            };
            bool watched = _watchedStart;
            _inSession = false;
            _overrunHidden = false;
            if (confirmed)
                return Complete(now, watched);
            SuppressedCompletions++;
            return TimerRowView.Hidden;
        }

        return TimerRowView.Hidden;
    }

    private TimerRowView Complete(float now, bool watched)
    {
        _ready = false;
        if (!watched)
        {
            SuppressedCompletions++;
            return TimerRowView.Hidden;
        }

        Completions++;
        _ready = true;
        _readyUntil = now + Math.Max(TimerPolicy.MinimumWindowSeconds, _policy.ReadyHoldSeconds);
        return TimerRowView.Completed(_policy.ReadyText);
    }
}
