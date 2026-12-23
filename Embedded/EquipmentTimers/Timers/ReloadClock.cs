namespace HawChow.EquipmentTimers.Timers;

// Native GTFO exposes no reload timestamp: ItemEquippable has IsReloading and ReloadTime only.
// The first cycle of a reload therefore counts down the native ReloadTime from the IsReloading
// rising edge, and each time the clip grows the next cycle is estimated from the *observed*
// interval between two inserts instead of restarting the whole magazine time. Estimated cycles are
// reported as such (Estimated=true) so the HUD/logs never pretend to be frame-accurate.
public sealed class ReloadClock
{
    private const float MaxObservedWindow = 5f;

    private bool _tracking;
    private float _start;
    private float _window;
    private float _lastIncrementAt;
    private int _lastClip;
    private bool _estimated;

    public void Reset()
    {
        _tracking = false;
        _start = 0f;
        _window = 0f;
        _lastIncrementAt = 0f;
        _lastClip = 0;
        _estimated = false;
    }

    public bool Tracking
    {
        get { return _tracking; }
    }

    // True when the current window came from an observed insert interval rather than the native
    // ReloadTime; the number is then an estimate and must be documented as approximate.
    public bool Estimated
    {
        get { return _estimated; }
    }

    public float Window
    {
        get { return _window; }
    }

    public bool Tick(float now, bool reloading, float reloadTime, int clip, out float remaining)
    {
        remaining = 0f;
        if (!reloading)
        {
            _tracking = false;
            _estimated = false;
            return false;
        }

        if (!_tracking)
        {
            _tracking = true;
            _start = now;
            _lastIncrementAt = now;
            _window = TimerPolicy.Window(reloadTime);
            _lastClip = clip;
            _estimated = false;
        }
        else if (clip > _lastClip)
        {
            float observed = now - _lastIncrementAt;
            _lastIncrementAt = now;
            _start = now;
            _lastClip = clip;
            if (observed > TimerPolicy.MinimumWindowSeconds && observed < MaxObservedWindow)
            {
                _window = observed;
                _estimated = true;
            }
            else
            {
                _window = TimerPolicy.Window(reloadTime);
                _estimated = false;
            }
        }

        float left = _window - (now - _start);
        remaining = left > 0f ? left : 0f;
        return true;
    }
}
