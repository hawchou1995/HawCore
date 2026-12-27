using System;
using System.Diagnostics;
using System.Globalization;
using UnityEngine;

namespace TeamModVersions;

// Read the current native property, rather than trusting a cached plan that the page may have changed.
// Exact finite component values only: Unity vector == is approximate. A failed getter must not
// disable the original setter path; setter exceptions still propagate to the existing UI guards.
// The first write on a cloned native component deliberately never skips, even when already equal.
internal static class LobbyNativeWrites
{
    internal static bool Same2(float x, float y, float a, float b) =>
        float.IsFinite(a) && float.IsFinite(b) && x == a && y == b;
    internal static bool Same3(float x, float y, float z, float a, float b, float c) =>
        Same2(x, y, a, b) && float.IsFinite(c) && z == c;

    internal static bool Position(Transform target, Vector3 value, bool initial = false)
    {
        try { if (!initial) { var old = target.localPosition; if (Same3(old.x, old.y, old.z, value.x, value.y, value.z)) return false; } }
        catch { } // Read failure: preserve the prior setter path.
        target.localPosition = value;
        return true;
    }
    internal static bool Scale(Transform target, Vector3 value, bool initial = false)
    {
        try { if (!initial) { var old = target.localScale; if (Same3(old.x, old.y, old.z, value.x, value.y, value.z)) return false; } }
        catch { }
        target.localScale = value;
        return true;
    }
    internal static bool RectSize(RectTransform target, Vector2 value, bool initial = false)
    {
        try { if (!initial) { var old = target.sizeDelta; if (Same2(old.x, old.y, value.x, value.y)) return false; } }
        catch { }
        target.sizeDelta = value;
        return true;
    }
    internal static bool HitSize(BoxCollider2D target, Vector2 value, bool initial = false)
    {
        try { if (!initial) { var old = target.size; if (Same2(old.x, old.y, value.x, value.y)) return false; } }
        catch { }
        target.size = value;
        return true;
    }
}

internal enum LobbyPerfPhase { Refresh, Reconcile, Camera, Present, Collect, Build, Apply, Attach, Measure, Position, Count }
internal enum LobbyPerfCounter { Scan, Build, Attach, Measure, Write, Skip, Count }

// UI-only diagnostics. Sample the normal 2 Hz refresh (including the first page update), not
// every projection frame. Emit a single aggregate line only when a sampled frame exceeds 8ms,
// at most eight lines per page owner lifetime. Child timings are inclusive substeps, not additive.
internal sealed class LobbyPerfTrace
{
    private const int MaxReports = 8;
    private static readonly double MsPerTick = 1000d / Stopwatch.Frequency;
    private readonly Func<long> clock;
    private readonly long[] phases = new long[(int)LobbyPerfPhase.Count];
    private readonly int[] counts = new int[(int)LobbyPerfCounter.Count];
    private long start;
    private int reports;
    private bool active;
    internal LobbyPerfTrace(Func<long>? clock = null) => this.clock = clock ?? Stopwatch.GetTimestamp;
    internal bool Begin(bool due)
    {
        active = due && reports < MaxReports;
        if (!active) return false;
        Array.Clear(phases, 0, phases.Length);
        Array.Clear(counts, 0, counts.Length);
        start = clock();
        return true;
    }
    internal long Stamp() => active ? clock() : 0;
    internal void End(LobbyPerfPhase phase, long stamp)
    {
        if (active && stamp != 0) phases[(int)phase] += clock() - stamp;
    }
    internal void Count(LobbyPerfCounter counter) { if (active) counts[(int)counter]++; }
    internal void CountWrite(bool written) => Count(written ? LobbyPerfCounter.Write : LobbyPerfCounter.Skip);
    internal string? Finish()
    {
        if (!active) return null;
        active = false;
        double total = (clock() - start) * MsPerTick;
        if (total < 8) return null;
        reports++;
        double P(LobbyPerfPhase phase) => phases[(int)phase] * MsPerTick;
        int C(LobbyPerfCounter counter) => counts[(int)counter];
        return string.Create(CultureInfo.InvariantCulture,
            $"[lobby-perf] sample={reports} total={total:F2}ms refresh={P(LobbyPerfPhase.Refresh):F2} reconcile={P(LobbyPerfPhase.Reconcile):F2} camera={P(LobbyPerfPhase.Camera):F2} present={P(LobbyPerfPhase.Present):F2} collect={P(LobbyPerfPhase.Collect):F2} buildMs={P(LobbyPerfPhase.Build):F2} applyMs={P(LobbyPerfPhase.Apply):F2} attachMs={P(LobbyPerfPhase.Attach):F2} measureMs={P(LobbyPerfPhase.Measure):F2} positionMs={P(LobbyPerfPhase.Position):F2} scan={C(LobbyPerfCounter.Scan)} build={C(LobbyPerfCounter.Build)} attach={C(LobbyPerfCounter.Attach)} measure={C(LobbyPerfCounter.Measure)} writes={C(LobbyPerfCounter.Write)} skips={C(LobbyPerfCounter.Skip)}");
    }
    // Only a different native page owner resets the report budget (not panel visibility toggles).
    internal void Reset() { active = false; reports = 0; }
}
