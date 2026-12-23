using System;
using System.Globalization;
using CyberpunkScoutTendrils.Config;
using CyberpunkScoutTendrils.Runtime;

namespace CyberpunkScoutTendrils.Runtime
{
    /// <summary>
    /// Optional, bounded work-rate limiter. The game calls ScoutAntennaDetection.UpdateTendrilState
    /// once per frame; colour and emission only need a small fixed rate to stay visually smooth.
    /// A value of 0 disables the limiter (every game call runs the update, 0.1.0 behaviour).
    //
    /// IMPORTANT: one instance belongs to exactly one Scout (see ScoutState.Scheduler). A single
    /// shared instance would let the first Scout updated in a frame consume the whole window and
    /// permanently starve every other Scout, because all Scouts are updated inside the same frame.
    /// </summary>
    public sealed class UpdateScheduler
    {
        private double _lastRun = double.NegativeInfinity;

        public double Hz { get; set; } = 20.0;

        public long Ran { get; private set; }

        public long Skipped { get; private set; }

        public bool ShouldRun(double now)
        {
            if (Hz <= 0.0)
            {
                Ran++;
                return true;
            }

            double interval = 1.0 / Hz;
            if (now < _lastRun)
            {
                // Clock went backwards (scene reload / stopwatch re-anchor): run once and re-anchor.
                _lastRun = now;
                Ran++;
                return true;
            }

            if (now - _lastRun < interval)
            {
                Skipped++;
                return false;
            }

            _lastRun = now;
            Ran++;
            return true;
        }

        public void Reset()
        {
            _lastRun = double.NegativeInfinity;
        }
    }

    /// <summary>Immutable snapshot of the counters for one reporting window.</summary>
    public readonly struct PerfSnapshot
    {
        public PerfSnapshot(
            long calls,
            long totalTicks,
            long maxTicks,
            long slowCalls,
            long tendrils,
            long writes,
            long skippedWrites,
            long cacheHits,
            long cacheMisses,
            long swaps,
            long glowFailures,
            long throttledCalls,
            long staleScouts)
        {
            Calls = calls;
            TotalTicks = totalTicks;
            MaxTicks = maxTicks;
            SlowCalls = slowCalls;
            Tendrils = tendrils;
            Writes = writes;
            SkippedWrites = skippedWrites;
            CacheHits = cacheHits;
            CacheMisses = cacheMisses;
            Swaps = swaps;
            GlowFailures = glowFailures;
            ThrottledCalls = throttledCalls;
            StaleScouts = staleScouts;
        }

        public long Calls { get; }
        public long TotalTicks { get; }
        public long MaxTicks { get; }
        public long SlowCalls { get; }
        public long Tendrils { get; }
        public long Writes { get; }
        public long SkippedWrites { get; }
        public long CacheHits { get; }
        public long CacheMisses { get; }
        public long Swaps { get; }
        public long GlowFailures { get; }
        public long ThrottledCalls { get; }
        public long StaleScouts { get; }

        public double AverageMs(double stopwatchFrequency) =>
            Calls == 0 || stopwatchFrequency <= 0 ? 0.0 : TotalTicks * 1000.0 / stopwatchFrequency / Calls;

        public double MaxMs(double stopwatchFrequency) =>
            stopwatchFrequency <= 0 ? 0.0 : MaxTicks * 1000.0 / stopwatchFrequency;

        public string ToLogLine(string prefix, double stopwatchFrequency)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}: calls={1} avg={2:F3}ms max={3:F3}ms slow={4} throttled={5} tendrils={6} writes={7} skipped={8} hits={9} misses={10} swaps={11} glowFailures={12} staleScouts={13}",
                prefix,
                Calls,
                AverageMs(stopwatchFrequency),
                MaxMs(stopwatchFrequency),
                SlowCalls,
                ThrottledCalls,
                Tendrils,
                Writes,
                SkippedWrites,
                CacheHits,
                CacheMisses,
                Swaps,
                GlowFailures,
                StaleScouts);
        }
    }

    /// <summary>
    /// Low-interference instrumentation for the tendril update path. Disabled by default; when
    /// enabled it records tick counts and counters only (no per-frame logging) and produces one
    /// summary line per configured window. This exists so that a real frame-cost comparison is
    /// possible in-game instead of relying on static inference.
    /// </summary>
    public sealed class PerfCounters
    {
        public bool Enabled { get; set; }

        public double SlowCallThresholdMs { get; set; } = 1.0;

        public double StopwatchFrequency { get; set; }

        public long Calls { get; private set; }
        public long TotalTicks { get; private set; }
        public long MaxTicks { get; private set; }
        public long SlowCalls { get; private set; }
        public long Tendrils { get; private set; }
        public long Writes { get; private set; }
        public long SkippedWrites { get; private set; }
        public long CacheHits { get; private set; }
        public long CacheMisses { get; private set; }
        public long Swaps { get; private set; }
        public long GlowFailures { get; private set; }
        public long ThrottledCalls { get; private set; }
        public long StaleScouts { get; private set; }

        public void CountCall(long elapsedTicks)
        {
            Calls++;
            TotalTicks += elapsedTicks;
            if (elapsedTicks > MaxTicks)
            {
                MaxTicks = elapsedTicks;
            }

            if (StopwatchFrequency > 0 && elapsedTicks * 1000.0 / StopwatchFrequency > SlowCallThresholdMs)
            {
                SlowCalls++;
            }
        }

        public void CountThrottled() => ThrottledCalls++;
        public void CountTendril() => Tendrils++;
        public void CountWrite() => Writes++;
        public void CountSkippedWrite() => SkippedWrites++;
        public void CountCacheHit() => CacheHits++;
        public void CountCacheMiss() => CacheMisses++;
        public void CountSwap() => Swaps++;
        public void CountGlowFailure() => GlowFailures++;
        public void CountStaleScout() => StaleScouts++;

        public PerfSnapshot TakeSnapshot()
        {
            return new PerfSnapshot(
                Calls,
                TotalTicks,
                MaxTicks,
                SlowCalls,
                Tendrils,
                Writes,
                SkippedWrites,
                CacheHits,
                CacheMisses,
                Swaps,
                GlowFailures,
                ThrottledCalls,
                StaleScouts);
        }

        public PerfSnapshot TakeSnapshotAndReset()
        {
            PerfSnapshot snapshot = TakeSnapshot();
            Calls = 0;
            TotalTicks = 0;
            MaxTicks = 0;
            SlowCalls = 0;
            Tendrils = 0;
            Writes = 0;
            SkippedWrites = 0;
            CacheHits = 0;
            CacheMisses = 0;
            Swaps = 0;
            GlowFailures = 0;
            ThrottledCalls = 0;
            StaleScouts = 0;
            return snapshot;
        }
    }

    /// <summary>Runtime knobs that are not part of the on-disk 0.1.0 config schema.</summary>
    public sealed class RuntimeOptions
    {
        public double UpdateHz { get; set; } = 20.0;
        public double RendererRefreshSeconds { get; set; } = 1.0;

        /// <summary>
        /// A Scout that has not been updated for this many seconds has its state (colours,
        /// property blocks, swapped shaders) restored and dropped, so a destroyed Scout cannot pin
        /// Unity objects for the rest of the session.
        /// </summary>
        public double StaleScoutSeconds { get; set; } = 30.0;
        public float WriteEpsilon { get; set; } = 0.002f;
        public bool LogStatsEnabled { get; set; }
        public double LogStatsIntervalSeconds { get; set; } = 60.0;
        public bool DumpShaderInfo { get; set; } = true;

        /// <summary>
        /// Opt-in per-tendril anchor diagnostic: one bounded line per tendril (identity, state,
        /// source/current/target, renderer name and shader, skip reason) with a cooldown. Off by
        /// default because it is only useful while diagnosing a root/path report.
        /// </summary>
        public bool LogTendrilAnchors { get; set; }

        /// <summary>Cosmetic tendril tracer settings.</summary>
        public VfxOptions Vfx { get; } = new();
        public EmissiveOptions Emissive { get; } = new();

        public static RuntimeOptions Default => new RuntimeOptions();

        internal string Signature => string.Concat(
            UpdateHz.ToString("R", CultureInfo.InvariantCulture),
            "|",
            WriteEpsilon.ToString("R", CultureInfo.InvariantCulture),
            "|",
            Emissive.Signature);
    }
}
