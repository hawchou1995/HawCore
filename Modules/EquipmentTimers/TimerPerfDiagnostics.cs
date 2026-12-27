using System;
using System.Diagnostics;
using HawChow.EquipmentTimers.Timers;

namespace HawChow.EquipmentTimers.Diagnostics;

// Existing labels keep legacy rebind/grace/hide semantics. Only avoid creating one
// for a row whose current kind/config cannot paint, and retry immediately when valid.
internal static class TimerRowWorkPolicy
{
    internal static bool ShouldPrepare(bool hasLabel, TimerKind kind, bool enabled)
        => hasLabel || (kind != TimerKind.None && enabled);
}

// Pure bound: optional, inclusive elapsed time only, no per-frame allocations.
internal sealed class TimerPerfBudget
{
    internal const int Limit = 31;
    internal const double ThresholdMs = 10d;
    private int _emitted;
    internal bool Exhausted => _emitted >= Limit;
    internal bool TryTake(bool enabled, long ticks, long frequency)
    {
        if (!enabled || Exhausted || ticks < 0 || frequency <= 0 ||
            ticks * 1000d / frequency < ThresholdMs)
            return false;
        _emitted++;
        return true;
    }
    internal void Reset() => _emitted = 0;
}

internal enum TimerPerfPhase { Hud, Inventory, Scan, Items, Rows, Prepare, Layout, Paint, Measure, Place, Count }
internal enum TimerPerfCounter { Create, Rebind, Mesh, Skip, Count }

// All calls run inside the existing main-thread TimerController.Tick or its row helpers.
// Off/exhausted path never reads Stopwatch, allocates, reads Unity frameCount, or logs.
internal static class TimerPerfDiagnostics
{
    private static readonly TimerPerfBudget Budget = new();
    private static readonly long[] Phases = new long[(int)TimerPerfPhase.Count];
    private static readonly int[] Counters = new int[(int)TimerPerfCounter.Count];
    private static bool _active;
    private static long _start;

    internal static void Reset()
    {
        _active = false;
        Budget.Reset();
    }

    internal static bool Begin(bool enabled)
    {
        if (!enabled || Budget.Exhausted || _active)
            return false;
        Array.Clear(Phases, 0, Phases.Length);
        Array.Clear(Counters, 0, Counters.Length);
        _start = Stopwatch.GetTimestamp();
        _active = true;
        return true;
    }

    internal static long Stamp() => _active ? Stopwatch.GetTimestamp() : 0L;
    internal static void Mark(TimerPerfPhase phase, long start)
    {
        if (!_active || start == 0L)
            return;
        Phases[(int)phase] += Stopwatch.GetTimestamp() - start;
    }
    internal static void Note(TimerPerfCounter counter)
    {
        if (_active)
            Counters[(int)counter]++;
    }

    private static double Ms(long ticks) => ticks * 1000d / Stopwatch.Frequency;
    private static double P(TimerPerfPhase phase) => Ms(Phases[(int)phase]);
    private static int C(TimerPerfCounter counter) => Counters[(int)counter];

    internal static void End()
    {
        if (!_active)
            return;
        long elapsed = Stopwatch.GetTimestamp() - _start;
        _active = false;
        if (!Budget.TryTake(true, elapsed, Stopwatch.Frequency))
            return;
        try
        {
            // Rows is inclusive of its subphases. Work on exception/early return may not be
            // assigned to any subphase; never present the sum as exclusive causal timing.
            string message = FormattableString.Invariant(
                $"[timer-perf] frame={UnityEngine.Time.frameCount} inclusive={Ms(elapsed):F2}ms hud={P(TimerPerfPhase.Hud):F2} inventory={P(TimerPerfPhase.Inventory):F2} scan={P(TimerPerfPhase.Scan):F2} items={P(TimerPerfPhase.Items):F2} rows={P(TimerPerfPhase.Rows):F2} prepare={P(TimerPerfPhase.Prepare):F2} layout={P(TimerPerfPhase.Layout):F2} paint={P(TimerPerfPhase.Paint):F2} measure={P(TimerPerfPhase.Measure):F2} place={P(TimerPerfPhase.Place):F2} create-attempts={C(TimerPerfCounter.Create)} rebind-attempts={C(TimerPerfCounter.Rebind)} mesh-attempts={C(TimerPerfCounter.Mesh)} preprepare-skips={C(TimerPerfCounter.Skip)}");
            Plugin.Instance?.Log.LogInfo(message);
        }
        catch { /* Diagnostics are never allowed to change the frame pump. */ }
    }
}
