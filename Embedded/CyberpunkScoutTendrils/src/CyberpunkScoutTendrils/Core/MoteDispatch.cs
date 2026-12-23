using System;
using System.Collections.Generic;
using CyberpunkScoutTendrils.Config;

namespace CyberpunkScoutTendrils.Runtime
{
    /// <summary>
    /// Owns the cosmetic motes: a small, strictly bounded pool of "motes" per Scout that live on the
    /// tendrils of that Scout while they extend, plus the sparks they are drawn with.
    ///
    /// Contract (all asserted offline):
    ///   * a mote is only born on a tendril that is <b>extending right now</b> (<c>m_state == MovingOut</c>)
    ///     and whose <c>source -> current</c> axis is long enough to place a point on,
    ///   * its spark sits on that axis, offset by a radius capped relative to the tendril length, and the
    ///     phase advances with time, which is what makes it circle the tendril,
    ///   * birth rate, motes per tendril, motes per Scout and motes in the whole session all have hard caps,
    ///     and every release returns the quota (nothing is a one-way ticket),
    ///   * a mote expires exactly at <c>born + MoteLifetimeSeconds</c>; once the tendril stops extending no
    ///     new spark is emitted and the remaining particles fade inside their own lifetime,
    ///   * disable, Scout destruction, Scout staleness, level teardown and plugin unload drop the emitter
    ///     (once), clear the particles and restore the quotas.
    ///
    /// No tendril state is written, no projectile/prefab/pool from the game is touched and no scene search
    /// happens: the only inputs are the tendril list the plugin already holds and the clock.
    /// </summary>
    internal sealed class TendrilMoteDispatcher
    {
        /// <summary>Bounds the Scout dictionary; a pathological session cannot grow it without limit.</summary>
        internal const int MaxTrackedScouts = 32;

        /// <summary>Bounds how many tendrils of one Scout are inspected per tick (the game exposes far fewer).</summary>
        internal const int MaxTrackedTendrils = 64;

        /// <summary>One new mote per Scout per tick keeps the global budget fair between Scouts.</summary>
        internal const int MaxSpawnsPerTick = 1;

        private const int MaxWarnKeys = 16;

        /// <summary>
        /// Unity's default <c>ParticleSystem.maxParticles</c>, which is also the only cap that exists for this visual:
        /// the property cannot be written in this build (its interop forwarder is dead), so the engine keeps 1000 and
        /// nothing on our side can change it. A requirement above this value could not be honoured.
        /// </summary>
        internal const int EngineParticleCap = 1000;

        /// <summary>
        /// Spare slots on top of the cadence-derived requirement, so the newest spark is not the one right at the cap.
        /// </summary>
        internal const int ParticleHeadroom = 4;

        private sealed class Mote
        {
            internal int Slot;
            internal double BornAt;
            internal double ExpireAt;
            internal double Phase;
            internal double NextSparkAt;
        }

        private sealed class TendrilMotes
        {
            internal TendrilPose Pose;

            /// <summary>True only for the tick that actually observed this tendril in the extending state.</summary>
            internal bool Extending;

            /// <summary>
            /// The configured slot count for this tendril (<see cref="VfxOptions.MotesPerTendril"/>). It is the
            /// divisor of every mote's axial position, so it must not be derived from the rotating
            /// <see cref="NextSlot"/> cursor: that would collapse every mote onto the middle of the axis.
            /// </summary>
            internal int Slots = 1;

            internal int NextSlot;
            internal double NextSpawnAt;
            internal double LastSeenAt = double.NegativeInfinity;
            internal readonly List<Mote> Motes = new();
        }

        private sealed class ScoutMotes
        {
            internal readonly Dictionary<long, TendrilMotes> Tendrils = new();
            internal object? Emitter;

            /// <summary>When the next state sample is due; NaN means the probe was never scheduled.</summary>
            internal double ProbeAt = double.NaN;

            /// <summary>How many state samples were already written for the current emitter (the probe is bounded).</summary>
            internal int ProbeSamples;
            internal int Live;
            internal double LastSeenAt;
        }

        private readonly IMoteEmitterBus _bus;
        private readonly TendrilPoseReader _poses;
        private readonly Dictionary<long, ScoutMotes> _scouts = new();
        private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
        private readonly List<long> _scratch = new();
        private readonly List<long> _emptyScratch = new();
        private int _liveTotal;
        private bool _visualReported;
        private bool _firstSparkReported;
        private bool _visualUnavailable;
        private bool _inTick;
        private long _stateUnreadableSkips;
#if HAWCORE_EMBEDDED
        private const double ExpiryScanWindowSeconds = 0.005;
        private bool _hasExpiryScan;
        private double _lastExpiryScanAt;
#endif

        internal TendrilMoteDispatcher(IMoteEmitterBus? bus, TendrilPoseReader? poses)
        {
            _bus = bus ?? new UnityMoteEmitterBus();
            _poses = poses ?? new TendrilPoseReader();
        }

        internal IMoteEmitterBus Bus => _bus;

        internal long MotesSpawned { get; private set; }

        internal long MotesExpired { get; private set; }

        internal long SparksEmitted { get; private set; }

        internal long EmittersCreated { get; private set; }

        internal long EmittersDestroyed { get; private set; }

        internal long MotesDropped { get; private set; }

        internal int LiveMoteCount => _liveTotal;

        internal int TrackedScoutCount => _scouts.Count;

        internal int LiveMoteCountFor(long scoutKey) =>
            _scouts.TryGetValue(scoutKey, out ScoutMotes? state) ? state.Live : 0;

        internal bool HasEmitter(long scoutKey) =>
            _scouts.TryGetValue(scoutKey, out ScoutMotes? state) && state.Emitter != null;

        internal int TrackedTendrilCount(long scoutKey) =>
            _scouts.TryGetValue(scoutKey, out ScoutMotes? state) ? state.Tendrils.Count : 0;

        /// <summary>How often a tendril was skipped because its <c>m_state</c> could not be read at all.</summary>
        internal long StateUnreadableSkips => _stateUnreadableSkips;
#if HAWCORE_EMBEDDED
        /// <summary>Number of full expiry sweeps actually performed (embedded throttling diagnostic).</summary>
        internal long ExpiryScans { get; private set; }
#endif

        /// <summary>Drops cached reflection handles and the "unavailable" latch (assembly load / unload).</summary>
        internal void ClearCaches()
        {
            _poses.ClearCaches();
            _warned.Clear();
            _visualUnavailable = false;
            _visualReported = false;
            if (_bus is UnityMoteEmitterBus unityBus)
            {
                unityBus.ResetResolution();
            }
        }

        /// <summary>Advances the motes of one Scout. Safe for a disabled option: everything is released.</summary>
        internal void Tick(
            long scoutKey,
            double now,
            IReadOnlyList<object>? tendrils,
            VfxOptions? options,
            ColorSample color,
            Action<string>? logWarning)
        {
            if (options == null || _inTick)
            {
                // Re-entrancy guard: the warning sink can log through BepInEx, which may run assembly-load
                // callbacks, so a nested Tick must never interleave with the bookkeeping below.
                return;
            }

            _inTick = true;
            try
            {
                TickCore(scoutKey, now, tendrils, options, color, logWarning);
            }
            catch (Exception ex)
            {
                WarnOnce("mote-tick-" + ex.GetType().Name, "Tendril motes update failed: " + ex.GetType().Name, logWarning);
            }
            finally
            {
                _inTick = false;
            }
        }

        private void TickCore(
            long scoutKey,
            double now,
            IReadOnlyList<object>? tendrils,
            VfxOptions options,
            ColorSample color,
            Action<string>? logWarning)
        {
            double lifetime = ClampDouble(options.MoteLifetimeSeconds, VfxOptions.MoteLifetimeMin, VfxOptions.MoteLifetimeMax);
            double sparkInterval = ClampDouble(
                options.MoteSparkIntervalSeconds, VfxOptions.MoteSparkIntervalMin, VfxOptions.MoteSparkIntervalMax);
            double sparkLifetime = ClampDouble(
                options.MoteSparkLifetimeSeconds, VfxOptions.MoteSparkLifetimeMin, VfxOptions.MoteSparkLifetimeMax);
            double spawnInterval = ClampDouble(
                options.MoteSpawnIntervalSeconds, VfxOptions.MoteSpawnIntervalMin, VfxOptions.MoteSpawnIntervalMax);
            double orbitRadius = ClampDouble(
                options.MoteOrbitRadius, VfxOptions.MoteOrbitRadiusMin, VfxOptions.MoteOrbitRadiusMax);
            double degreesPerSecond = ClampDouble(
                options.MoteOrbitDegreesPerSecond, 0.0, VfxOptions.MoteOrbitSpeedMax);
            float size = (float)ClampDouble(options.MoteSize, VfxOptions.MoteSizeMin, VfxOptions.MoteSizeMax);
            int perTendril = ClampInt(options.MotesPerTendril, 1, VfxOptions.MotesPerTendrilHardMax);
            int perScout = ClampInt(options.MaxMotesPerScout, 1, VfxOptions.MotesPerScoutHardMax);
            int globalCap = ClampInt(options.MaxMotesGlobal, 1, VfxOptions.MotesGlobalHardMax);
            bool extendingOnly = options.MoteActiveStateOnly;

#if HAWCORE_EMBEDDED
            ExpireMotesForTick(scoutKey, now);
#else
            ExpireMotes(now);
#endif

            if (tendrils == null || tendrils.Count == 0)
            {
                // The Scout exposes no active tendrils (destroyed, or retracted): drop its motes/emitter.
                Recycle(scoutKey);
                return;
            }

            if (!_scouts.TryGetValue(scoutKey, out ScoutMotes? scout))
            {
                if (_scouts.Count >= MaxTrackedScouts)
                {
                    return;
                }

                scout = new ScoutMotes();
                _scouts[scoutKey] = scout;
            }

            scout.LastSeenAt = now;

            if (scout.Emitter != null && !_bus.IsAlive(scout.Emitter))
            {
                // The scene was torn down (level change / unload): the particles died with it, so the
                // bookkeeping goes too and the quota is returned. No Destroy call on a dead object.
                scout.Emitter = null;
                DropAllMotes(scout);
            }

            int scanned = 0;
            int spawned = 0;
            _scratch.Clear();

            for (int i = 0; i < tendrils.Count && scanned < MaxTrackedTendrils; i++)
            {
                object? tendril = tendrils[i];
                if (tendril == null)
                {
                    continue;
                }

                scanned++;
                long key = ReflectionAccess.Identity(tendril);
                scout.Tendrils.TryGetValue(key, out TendrilMotes? record);

                bool readable = _poses.TryRead(tendril, out TendrilPose pose) && pose.Valid;

                if (readable && extendingOnly && !pose.StateReadable)
                {
                    // The tendril exists but its state does not: that is a build/shape problem, not "the tendril is
                    // idle", so it is reported once per cache generation instead of silently producing nothing.
                    _stateUnreadableSkips++;
                    WarnOnce(
                        "mote-state",
                        "Tendril motes skipped: the tendril state 'm_state' could not be read on this build; only "
                        + "tendrils whose state reads as MovingOut carry motes, and nothing else changes.",
                        logWarning);
                }

                bool extending = readable
                    && (!extendingOnly || (pose.StateReadable && pose.State == MoteGeometry.MovingOutState))
                    && MoteGeometry.TryAxis(pose, out _, out _, out float axisLength)
                    && axisLength > 0f;

                if (!extending)
                {
                    if (record != null)
                    {
                        record.Extending = false;
                        if (record.Motes.Count == 0)
                        {
                            _scratch.Add(key);
                        }
                    }

                    continue;
                }

                if (record == null)
                {
                    if (scout.Tendrils.Count >= MaxTrackedTendrils)
                    {
                        continue;
                    }

                    record = new TendrilMotes { NextSpawnAt = now };
                    scout.Tendrils[key] = record;
                }

                record.Pose = pose;
                record.Extending = true;
                record.Slots = perTendril;
                record.LastSeenAt = now;

                if (spawned < MaxSpawnsPerTick
                    && record.Motes.Count < perTendril
                    && scout.Live < perScout
                    && _liveTotal < globalCap
                    && now >= record.NextSpawnAt)
                {
                    if (!EnsureVisual())
                    {
                        break;
                    }

                    if (scout.Emitter == null
                        && !EnsureEmitter(scout, perScout, sparkInterval, sparkLifetime, logWarning))
                    {
                        break;
                    }

                    SpawnMote(scout, record, key, now, lifetime, spawnInterval, perTendril);
                    spawned++;
                }

                EmitSparks(scout, record, now, sparkInterval, sparkLifetime, orbitRadius, degreesPerSecond, size, color, logWarning);
            }

            for (int i = 0; i < _scratch.Count; i++)
            {
                scout.Tendrils.Remove(_scratch[i]);
            }

            // Records whose tendril is no longer in the active list must stop being "extending": otherwise their
            // (already empty) bookkeeping piles up until MaxTrackedTendrils and new tendrils can never be tracked.
            if (scout.Tendrils.Count > 0)
            {
                _scratch.Clear();
                foreach (KeyValuePair<long, TendrilMotes> pair in scout.Tendrils)
                {
                    if (pair.Value.LastSeenAt != now)
                    {
                        pair.Value.Extending = false;
                    }

                    if (pair.Value.Motes.Count == 0 && !pair.Value.Extending)
                    {
                        _scratch.Add(pair.Key);
                    }
                }

                for (int i = 0; i < _scratch.Count; i++)
                {
                    scout.Tendrils.Remove(_scratch[i]);
                }
            }

            MaybeLogEmitterState(scout, now, logWarning);
        }

        /// <summary>
        /// Writes at most two engine-state samples per emitter: half a second after the first spark, then 1.5 s later. This
        /// is the only place that asks the engine whether the visual is real. The renderer bounds are computed from the
        /// live particles, so "boundsSize=(0,0,0)" means nothing is being simulated, a bounds centre far away from the
        /// emitted spark means the particles landed somewhere else, and visible=false means a camera culls them. Read-only.
        /// </summary>
        private void MaybeLogEmitterState(ScoutMotes scout, double now, Action<string>? logWarning)
        {
            if (scout.Emitter == null
                || scout.ProbeSamples >= 2
                || double.IsNaN(scout.ProbeAt)
                || now < scout.ProbeAt)
            {
                return;
            }

            scout.ProbeSamples++;
            scout.ProbeAt = now + 1.5;
            logWarning?.Invoke(
                "diag: mote emitter state " + scout.ProbeSamples.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "/2: " + _bus.DescribeRuntimeState(scout.Emitter));
        }

        private void SpawnMote(
            ScoutMotes scout,
            TendrilMotes record,
            long tendrilKey,
            double now,
            double lifetime,
            double spawnInterval,
            int perTendril)
        {
            int slot = record.NextSlot;
            record.NextSlot = (record.NextSlot + 1) % perTendril;

            var mote = new Mote
            {
                Slot = slot,
                BornAt = now,
                ExpireAt = now + lifetime,
                Phase = MoteGeometry.PhaseFor(tendrilKey, slot),
                NextSparkAt = now
            };

            record.Motes.Add(mote);
            record.NextSpawnAt = now + spawnInterval;
            scout.Live++;
            _liveTotal++;
            MotesSpawned++;
        }

        private void EmitSparks(
            ScoutMotes scout,
            TendrilMotes record,
            double now,
            double sparkInterval,
            double sparkLifetime,
            double orbitRadius,
            double degreesPerSecond,
            float size,
            ColorSample color,
            Action<string>? logWarning)
        {
            if (record.Motes.Count == 0)
            {
                return;
            }

            if (!MoteGeometry.TryAxis(record.Pose, out _, out _, out float length))
            {
                return;
            }

            double radius = MoteGeometry.RadiusFor(orbitRadius, length);
            double omega = degreesPerSecond * Math.PI / 180.0;
            // The divisor is the configured slot count of this tendril, never the rotating NextSlot cursor.
            int slots = record.Slots > 0 ? record.Slots : 1;

            for (int i = 0; i < record.Motes.Count; i++)
            {
                Mote mote = record.Motes[i];
                if (now < mote.NextSparkAt)
                {
                    continue;
                }

                double slot = MoteGeometry.SlotFraction(mote.Slot, slots);
                double angle = mote.Phase + (omega * (now - mote.BornAt));
                if (!MoteGeometry.TrySampleAxis(record.Pose, slot, radius, angle, out Vec3Sample position, out Vec3Sample tangent))
                {
                    continue;
                }

                float tangentialSpeed = (float)(omega * radius);
                var spark = new MoteSpark(
                    position.X,
                    position.Y,
                    position.Z,
                    tangent.X * tangentialSpeed,
                    tangent.Y * tangentialSpeed,
                    tangent.Z * tangentialSpeed,
                    size,
                    (float)sparkLifetime,
                    color.R,
                    color.G,
                    color.B,
                    1f);

                if (!spark.IsFinite)
                {
                    continue;
                }

                mote.NextSparkAt = now + sparkInterval;

                if (scout.Emitter == null)
                {
                    continue;
                }

                if (_bus.Emit(scout.Emitter, spark))
                {
                    SparksEmitted++;
                    if (!_firstSparkReported)
                    {
                        _firstSparkReported = true;
                        // The state probe is scheduled half a second after the first accepted spark: by then the engine has
                        // simulated and culled the emitter at least once, so its bounds say something real.
                        scout.ProbeAt = now + 0.5;
                        logWarning?.Invoke(
                            "diag: tendril mote first spark emitted (ParticleSystem.Emit accepted one spark; "
                            + "visibility is not verified here - emitter state samples follow).");
                    }
                }
                else
                {
                    WarnOnce(
                        "mote-emit",
                        "Tendril motes could not be drawn; the cosmetic effect stays off and nothing else changes.",
                        logWarning);
                }
            }
        }

        private bool EnsureEmitter(
            ScoutMotes scout,
            int perScout,
            double sparkInterval,
            double sparkLifetime,
            Action<string>? logWarning)
        {
            int plannedParticles = ParticleBudget(perScout, sparkInterval, sparkLifetime);
            object? emitter = _bus.CreateEmitter();
            if (emitter == null)
            {
                // Latch the capability and say why, exactly once: the next spawn attempts stay silent.
                _visualUnavailable = true;
                WarnOnce(
                    "mote-" + (int)_bus.Status,
                    FailReason(_bus.Status, _bus.StatusDetail),
                    logWarning);
                return false;
            }

            scout.Emitter = emitter;
            scout.ProbeSamples = 0;
            scout.ProbeAt = double.NaN;
            EmittersCreated++;

            if (!_visualReported)
            {
                _visualReported = true;
                string detail = _bus.VisualDetail;
                logWarning?.Invoke(
                    "diag: tendril motes ready: emitter='" + UnityMoteEmitterBus.EmitterName
                    + "' planned_particles<=" + plannedParticles.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + " " + (detail.Length > 0 ? detail : "material=unknown")
                    + (_bus.Degraded
                        ? " degraded=true (transparency and per-particle colour are unverified for this material)"
                        : string.Empty));
            }

            return true;
        }

        /// <summary>
        /// <summary>
        /// Particle slots one Scout needs for its configured cadence. A live mote emits one particle every
        /// <paramref name="sparkInterval"/> seconds and every particle lives <c>sparkLifetime</c> seconds, so one mote
        /// needs <c>ceil(lifetime / interval)</c> slots - the divisor must be the configured interval (0.02 s at the
        /// hard minimum), never a fixed 0.05 s guess, or the number would under-count the requirement.
        ///
        /// This is a requirement, not a write: the engine's own <c>maxParticles</c> cannot be set in this build (its
        /// interop forwarder is dead), so the system keeps Unity's default of <see cref="EngineParticleCap"/>. Nothing
        /// enforces the number on the engine any more - it is the live-particle count the dispatcher's own caps
        /// (motes per Scout, spark interval, spark lifetime) can produce, reported in the diagnostic line so it can be
        /// compared with the engine default. At the hard extremes (12 motes, 0.02 s interval, 1.0 s lifetime) it is
        /// 604, i.e. inside the default cap, so no spark is ever evicted by the engine.
        /// </summary>
        internal static int ParticleBudget(int perScout, double sparkInterval, double sparkLifetime)
        {
            double interval = sparkInterval > 0.0 && double.IsFinite(sparkInterval) ? sparkInterval : 0.05;
            double lifetime = sparkLifetime > 0.0 && double.IsFinite(sparkLifetime) ? sparkLifetime : interval;

            double perMote = Math.Ceiling(lifetime / interval);
            if (double.IsNaN(perMote) || double.IsInfinity(perMote) || perMote < 1.0)
            {
                perMote = 1.0;
            }

            double requested = ((perScout > 0 ? perScout : 1) * perMote) + ParticleHeadroom;
            if (double.IsNaN(requested) || requested <= 0.0)
            {
                return ParticleHeadroom;
            }

            return requested >= EngineParticleCap ? EngineParticleCap : (int)requested;
        }

        /// <summary>One line per verdict; every one of them says that nothing else in the game changes.</summary>
        private static string FailReason(MoteStatus status, string detail)
        {
            string suffix = string.IsNullOrEmpty(detail) ? string.Empty : " (" + detail + ")";
            switch (status)
            {
                case MoteStatus.MaterialUnavailable:
                    return "Tendril motes unavailable: no usable particle material on this build" + suffix
                        + "; no cosmetic motes are created and nothing else changes.";
                case MoteStatus.EmitterCreateFailed:
                    return "Tendril motes unavailable: the engine particle emitter could not be built" + suffix
                        + "; no cosmetic motes are created and nothing else changes.";
                default:
                    return "Tendril motes unavailable: the engine particle types are not loaded in this build" + suffix
                        + "; no cosmetic motes are created and nothing else changes.";
            }
        }

        /// <summary>
        /// Latched capability check: once the visual cannot be built, the plugin stops trying
        /// (an assembly load or an explicit cache reset re-tests it).
        /// </summary>
        private bool EnsureVisual()
        {
            // Already reported with its real reason by EnsureEmitter: stay quiet and keep the latch.
            return !_visualUnavailable;
        }

        /// <summary>Expires every mote whose configured lifetime elapsed, across all tracked Scouts.</summary>
        private void ExpireMotes(double now)
        {
            if (_scouts.Count == 0)
            {
                return;
            }

#if HAWCORE_EMBEDDED
            ExpiryScans++;
#endif

            _scratch.Clear();
            foreach (KeyValuePair<long, ScoutMotes> pair in _scouts)
            {
                ScoutMotes scout = pair.Value;
                if (scout.Tendrils.Count == 0)
                {
                    continue;
                }

                List<long> empty = _emptyScratch;
                empty.Clear();
                foreach (KeyValuePair<long, TendrilMotes> tendrilPair in scout.Tendrils)
                {
                    TendrilMotes record = tendrilPair.Value;
                    for (int i = record.Motes.Count - 1; i >= 0; i--)
                    {
                        if (now >= record.Motes[i].ExpireAt)
                        {
                            record.Motes.RemoveAt(i);
                            scout.Live--;
                            _liveTotal--;
                            MotesExpired++;
                        }
                    }

                    if (record.Motes.Count == 0 && !record.Extending)
                    {
                        empty.Add(tendrilPair.Key);
                    }
                }

                for (int i = 0; i < empty.Count; i++)
                {
                    scout.Tendrils.Remove(empty[i]);
                }
            }
        }

#if HAWCORE_EMBEDDED
        /// <summary>
        /// Embedded host ticks several Scouts in the same frame: sweep the whole table once per short window
        /// (anchored to the first tick) and still expire each later Scout's own motes in between.
        /// </summary>
        private void ExpireMotesForTick(long scoutKey, double now)
        {
            if (_scouts.Count == 0)
            {
                return;
            }

            if (!_hasExpiryScan
                || now < _lastExpiryScanAt
                || double.IsNaN(now)
                || now - _lastExpiryScanAt >= ExpiryScanWindowSeconds)
            {
                _hasExpiryScan = true;
                _lastExpiryScanAt = now;
                ExpireMotes(now);
                return;
            }

            if (_scouts.TryGetValue(scoutKey, out ScoutMotes? scout))
            {
                ExpireScoutMotes(scout, now);
            }
        }

        /// <summary>Expires the motes of one Scout without touching any other Scout.</summary>
        private void ExpireScoutMotes(ScoutMotes scout, double now)
        {
            if (scout.Tendrils.Count == 0)
            {
                return;
            }

            List<long> empty = _emptyScratch;
            empty.Clear();
            foreach (KeyValuePair<long, TendrilMotes> tendrilPair in scout.Tendrils)
            {
                TendrilMotes record = tendrilPair.Value;
                for (int i = record.Motes.Count - 1; i >= 0; i--)
                {
                    if (now >= record.Motes[i].ExpireAt)
                    {
                        record.Motes.RemoveAt(i);
                        scout.Live--;
                        _liveTotal--;
                        MotesExpired++;
                    }
                }

                if (record.Motes.Count == 0 && !record.Extending)
                {
                    empty.Add(tendrilPair.Key);
                }
            }

            for (int i = 0; i < empty.Count; i++)
            {
                scout.Tendrils.Remove(empty[i]);
            }
        }
#endif

        /// <summary>Drops the motes of one Scout without touching its emitter (used when the scene is gone).</summary>
        private void DropAllMotes(ScoutMotes scout)
        {
            int dropped = scout.Live;
            if (dropped <= 0 && scout.Tendrils.Count == 0)
            {
                return;
            }

            foreach (TendrilMotes record in scout.Tendrils.Values)
            {
                record.Motes.Clear();
            }

            scout.Tendrils.Clear();
            scout.Live = 0;
            _liveTotal -= dropped;
            if (_liveTotal < 0)
            {
                _liveTotal = 0;
            }

            MotesDropped += dropped;
        }

        /// <summary>Scout destroyed or stale: destroy its emitter exactly once and return its quota.</summary>
        internal void Recycle(long scoutKey)
        {
            if (!_scouts.TryGetValue(scoutKey, out ScoutMotes? scout))
            {
                return;
            }

            DestroyEmitter(scout);
            DropAllMotes(scout);
            _scouts.Remove(scoutKey);
        }

        /// <summary>Disable, mode change, level change and plugin unload all land here.</summary>
        internal void ReleaseAll()
        {
            foreach (ScoutMotes scout in _scouts.Values)
            {
                DestroyEmitter(scout);
                DropAllMotes(scout);
            }

            _scouts.Clear();
            _liveTotal = 0;
#if HAWCORE_EMBEDDED
            _hasExpiryScan = false;
            _lastExpiryScanAt = 0.0;
#endif
        }

        private void DestroyEmitter(ScoutMotes scout)
        {
            object? emitter = scout.Emitter;
            scout.Emitter = null;
            if (emitter == null)
            {
                return;
            }

            if (_bus.Clear(emitter))
            {
                // Particles are gone before the object is: a destroyed emitter never leaves frozen sparks.
            }

            if (_bus.Destroy(emitter))
            {
                EmittersDestroyed++;
            }
        }

        private void WarnOnce(string key, string message, Action<string>? logWarning)
        {
            if (_warned.Count >= MaxWarnKeys && !_warned.Contains(key))
            {
                return;
            }

            if (_warned.Add(key))
            {
                logWarning?.Invoke(message);
            }
        }

        private static int ClampInt(int value, int min, int max) => value < min ? min : (value > max ? max : value);

        private static double ClampDouble(double value, double min, double max)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                return min;
            }

            return value < min ? min : (value > max ? max : value);
        }
    }
}
