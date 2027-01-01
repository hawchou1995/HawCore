using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace HawReplayFoundation;

// Main-thread only diagnostic. No allocation or clock read when disabled, no logging below
// threshold, and a fixed process-wide output budget. A sink failure cannot change gameplay.
internal sealed class LandingTimingBudget
{
    internal const double ThresholdMs = 40;
    internal const int MaxReports = 64;
    internal int Reports { get; private set; }
    internal bool Available => Reports < MaxReports;
    internal bool TryAdmit(double milliseconds)
    {
        if (!Available || !double.IsFinite(milliseconds) || milliseconds < ThresholdMs)
            return false;
        Reports++;
        return true;
    }
}

internal static class LandingTiming
{
    private static readonly LandingTimingBudget Budget = new();
    internal const int InLevelFrames = 20;
    internal const int InLevelWindowSeconds = 15;
    private static readonly long InLevelWindowTicks = Stopwatch.Frequency * InLevelWindowSeconds;
    private static int _inLevelFrames;
    private static long _inLevelStart;

    // Keeps the whole StopElevatorRide window, plus the first 20 frames and the first
    // 15 seconds (monotonic) after InLevel begins so a slow frame after the elevator
    // handoff is still attributable. Any other state resets the InLevel window.
    internal static bool Track(eGameStateName state)
    {
        if (state != eGameStateName.InLevel)
        {
            _inLevelFrames = 0;
            _inLevelStart = 0;
            return state == eGameStateName.StopElevatorRide;
        }
        if (_inLevelFrames == 0)
        {
            _inLevelStart = Stopwatch.GetTimestamp();
            _inLevelFrames = 1;
            return true;
        }
        if (_inLevelFrames < InLevelFrames)
        {
            _inLevelFrames++;
            return true;
        }
        return Stopwatch.GetTimestamp() - _inLevelStart <= InLevelWindowTicks;
    }

    internal static Scope Begin(bool enabled, string phase, string? owner = null, int remaining = -1, [CallerMemberName] string? method = null)
        => enabled && Budget.Available
            ? new Scope(Stopwatch.GetTimestamp(), phase, owner, remaining, GameEventSources.State, method)
            : default;

    internal readonly struct Scope : IDisposable
    {
        private readonly long _start;
        private readonly string? _phase;
        private readonly string? _owner;
        private readonly string? _method;
        private readonly int _remaining;
        private readonly eGameStateName _state;
        internal Scope(long start, string phase, string? owner, int remaining, eGameStateName state, string? method)
        {
            _start = start;
            _phase = phase;
            _owner = owner;
            _method = method;
            _remaining = remaining;
            _state = state;
        }
        public void Dispose()
        {
            if (_phase == null) return;
            var elapsed = (Stopwatch.GetTimestamp() - _start) * (1000d / Stopwatch.Frequency);
            if (!Budget.TryAdmit(elapsed)) return;
            try
            {
                // Use the host's existing BepInEx source. Never create a new source per event.
                HawCore.HawCorePlugin.Current?.Log.LogWarning(
                    "[HAW_LANDING] frame=" + UnityEngine.Time.frameCount +
                    " state=" + _state + " phase=" + _phase +
                    " owner=" + (_owner ?? "-") + " remaining=" + _remaining +
                    " ms=" + elapsed.ToString("F2", CultureInfo.InvariantCulture) +
                    " method=" + (_method ?? "-"));
            }
            catch { /* Diagnostics cannot suppress or replace gameplay exceptions. */ }
        }
    }
}
