using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using CyberpunkScoutTendrils.Config;

namespace CyberpunkScoutTendrils.Runtime
{
    /// <summary>
    /// Applies palette colour and emissive glow to the active tendrils of one Scout.
    ///
    /// Behaviour is recovered from the shipped 0.1.0 assembly and kept semantically identical
    /// (same colour maths, same restore-on-disable/cleanup/unload contract, same config keys),
    /// with these changes:
    ///   * reflective lookups are cached (see ReflectionAccess),
    ///   * the tendril and renderer collections are read into reusable buffers,
    ///   * every Scout has its own rate limiter (a shared one starves all but the first Scout of a
    ///     frame, because all Scouts are updated inside the same frame),
    ///   * renderer emission is re-resolved once per renderer and re-written only when the colour
    ///     actually changed, and unavailable glow is reported instead of being silent,
    ///   * a Scout that is destroyed or stops being updated has its colours, property blocks and
    ///     swapped shaders restored, so long sessions cannot pin Unity objects.
    /// </summary>
    internal sealed class ScoutTendrilEffect
    {
        private const int MaxActiveTendrils = 0x800;

        private sealed class TendrilState
        {
            public object? Tendril;
            public MemberInfo? ColorMember;
            public object? OriginalColor;
            public readonly List<object> Renderers = new();
            public bool NativeTendrilRenderer;
            public double RenderersBuiltAt = double.NegativeInfinity;
            public int RenderersVersion = -1;
        }

        private sealed class ScoutState
        {
            public readonly Dictionary<long, TendrilState> Tendrils = new();
            public readonly Dictionary<long, RendererState> Renderers = new();

            /// <summary>Rate limiter owned by this Scout only - never shared between Scouts.</summary>
            public readonly UpdateScheduler Scheduler = new();

            public object? Scout;
            public double LastSeenAt = double.NegativeInfinity;
            public int Version;
        }

        private readonly Dictionary<long, ScoutState> _scouts = new();
        private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
        private readonly ColorCycleEngine _cycle;
        private readonly RendererDiscovery _discovery = new();
        private readonly EmissiveApplier _emissive;
        private readonly ShaderDiagnostics _diagnostics = new();
        private readonly TendrilPoseReader _poses = new();
        private readonly TendrilFxDispatcher _fx;
        private readonly AnchorDiagnostics _anchors = new();
        private readonly List<object> _tendrilBuffer = new();
        private readonly List<long> _scratchKeys = new();
        private readonly HashSet<long> _seenTendrils = new();
        private readonly HashSet<long> _seenRenderers = new();

        private CyberpunkSettings? _settings;
        private RuntimeOptions _options = RuntimeOptions.Default;
        private bool _inApply;

        internal ScoutTendrilEffect()
            : this(null, null, null)
        {
        }

        internal ScoutTendrilEffect(
            IEmissiveShaderCatalog? catalog,
            PerfCounters? perf,
            IFxBus? fxBus = null,
            IMoteEmitterBus? moteBus = null)
        {
            _cycle = new ColorCycleEngine();
            _emissive = new EmissiveApplier(catalog ?? new UnityShaderCatalog());
            _fx = new TendrilFxDispatcher(fxBus, _poses, moteBus);
            Perf = perf ?? new PerfCounters();
            Perf.StopwatchFrequency = Stopwatch.Frequency;
        }

        internal PerfCounters Perf { get; }

        internal int ScoutStateCount => _scouts.Count;

        internal int ActiveTendrilStates
        {
            get
            {
                int total = 0;
                foreach (ScoutState scout in _scouts.Values)
                {
                    total += scout.Tendrils.Count;
                }

                return total;
            }
        }

        internal int ActiveRendererStates
        {
            get
            {
                int total = 0;
                foreach (ScoutState scout in _scouts.Values)
                {
                    total += scout.Renderers.Count;
                }

                return total;
            }
        }

        internal int MaterialSwapCount => _emissive.MaterialSwapCount;

        /// <summary>Cosmetic tracer dispatcher; exposed so the offline suite can assert its caps.</summary>
        internal TendrilFxDispatcher Fx => _fx;

        /// <summary>Clears the reflective + shader catalog caches. Called on plugin unload.</summary>
        internal void InvalidateCaches()
        {
            _emissive.InvalidateCaches();
            _fx.ClearCaches();
            _anchors.Clear();
        }

        internal void Apply(
            object? scoutInstance,
            CyberpunkSettings? settings,
            double now,
            Action<string>? logWarning = null,
            RuntimeOptions? options = null)
        {
            if (scoutInstance == null || settings == null)
            {
                return;
            }

            if (options != null)
            {
                _options = options;
            }

            if (!settings.Enabled)
            {
                RestoreAll();
                _settings = settings;
                return;
            }

            if (!ReferenceEquals(_settings, settings))
            {
                _settings = settings;
                _cycle.Configure(settings, now);
            }

            if (_inApply)
            {
                return;
            }

            long scoutKey = ReflectionAccess.Identity(scoutInstance);

            // Bounded, safe cleanup of Scouts that are gone (destroyed) or that stopped being
            // updated. Never considers the Scout currently being applied for.
            SweepStaleScouts(now, scoutKey);

            if (!_scouts.TryGetValue(scoutKey, out ScoutState? scout))
            {
                scout = new ScoutState();
                _scouts[scoutKey] = scout;
            }

            scout.Scout = scoutInstance;
            scout.LastSeenAt = now;
            scout.Scheduler.Hz = _options.UpdateHz;

            if (!scout.Scheduler.ShouldRun(now))
            {
                Perf.CountThrottled();
                return;
            }

            long startTicks = Stopwatch.GetTimestamp();
            _inApply = true;
            try
            {
                ApplyCore(scoutKey, scout, scoutInstance, settings, now, logWarning);
            }
            catch (Exception ex)
            {
                WarnOnce("apply-" + ex.GetType().Name, "Scout tendril update failed: " + ex.GetType().Name, logWarning);
            }
            finally
            {
                _inApply = false;
                Perf.CountCall(Stopwatch.GetTimestamp() - startTicks);
            }
        }

        private void ApplyCore(
            long scoutKey,
            ScoutState scout,
            object scoutInstance,
            CyberpunkSettings settings,
            double now,
            Action<string>? logWarning)
        {
            _seenTendrils.Clear();
            _seenRenderers.Clear();

            ColorSample sample = _cycle.Sample(now);
            bool glowActive = settings.GlowEnabled
                && settings.GlowIntensity > 0.0
                && _options.Emissive.Path != EmissivePathMode.Off;

            MemberInfo? activeMember = ReflectionAccess.FindMember(scoutInstance.GetType(), "m_activeTendrils");
            if (activeMember == null)
            {
                WarnOnce("active-member", "Could not find Scout m_activeTendrils; tint update skipped.", logWarning);
                return;
            }

            ReflectionAccess.ReadCollectionInto(
                ReflectionAccess.GetValue(activeMember, scoutInstance),
                MaxActiveTendrils,
                _tendrilBuffer);

            for (int i = 0; i < _tendrilBuffer.Count; i++)
            {
                object? tendril = _tendrilBuffer[i];
                if (tendril == null)
                {
                    continue;
                }

                Type tendrilType = tendril.GetType();
                MemberInfo? colorMember = ReflectionAccess.FindMember(tendrilType, "m_colorDefault");
                Type? colorType = ReflectionAccess.GetMemberType(colorMember);

                if (colorMember == null || colorType == null)
                {
                    WarnOnce("color-member", "Could not find Scout tendril m_colorDefault; tint update skipped.", logWarning);
                    continue;
                }

                long tendrilKey = ReflectionAccess.Identity(tendril);
                if (!_seenTendrils.Add(tendrilKey))
                {
                    continue;
                }

                if (!scout.Tendrils.TryGetValue(tendrilKey, out TendrilState? state))
                {
                    state = new TendrilState
                    {
                        Tendril = tendril,
                        ColorMember = colorMember,
                        OriginalColor = ReflectionAccess.GetValue(colorMember, tendril)
                    };
                    scout.Tendrils[tendrilKey] = state;
                    scout.Version++;
                }

                ColorSample glow = sample.MultiplyRgb((float)settings.GlowIntensity);
                bool brightnessOnly = false;
                if (glowActive)
                {
                    RefreshRenderers(scout, state, tendril, now);
                    brightnessOnly = _options.Emissive.Path == EmissivePathMode.Auto && state.NativeTendrilRenderer;
                }

                // Native Scout tendrils have no emissive channel and must keep their shader and
                // vertex inputs. Auto's compatible fallback only brightens the existing per-tendril
                // colour input; it is always recomputed from the palette sample so repeated ticks
                // never compound, and it is never used by explicit PropertyBlock/ShaderSwap/Off.
                ColorSample tint = brightnessOnly ? glow : sample;
                object? unityColor = EmissiveApplier.CreateUnityColor(colorType, tint);
                if (unityColor != null
                    && !ReflectionAccess.TrySetValue(colorMember, tendril, unityColor))
                {
                    WarnOnce("color-write", "Could not write Scout tendril m_colorDefault; renderer glow may still apply.", logWarning);
                }

                Perf.CountTendril();

                if (!glowActive)
                {
                    continue;
                }

                ApplyGlow(scout, state, tendril, colorType, glow, now, logWarning);
            }

            CleanupStaleTendrils(scout, _seenTendrils);

            if (glowActive)
            {
                CleanupStaleRenderers(scout, _seenRenderers);
            }
            else
            {
                // Glow disabled, intensity 0 or EmissivePath=Off: every renderer must be handed back
                // to the game (shader and property block restored) and its binding dropped.
                RestoreRenderers(scout);
            }

            // Cosmetic effects are independent of the glow route. The dispatcher re-checks its own switch,
            // caps and timings and never writes tendril state; the motes are coloured with the palette sample
            // that was just applied.
            _fx.Tick(scoutKey, now, _tendrilBuffer, _options.Vfx, sample, logWarning);


            // The ScoutState is deliberately kept even when it holds no tendril/renderer bookkeeping (a Scout whose
            // tendrils expose no m_colorDefault still has motes, and keeping the state is what lets
            // SweepStaleScouts see it, keeps its own rate limit across ticks and gives the mote dispatcher a chance
            // to release its emitter/quota when the Scout disappears). Dropping it here used to reset the limiter
            // every tick and made a Scout that stopped updating invisible to the stale sweep, which leaked its
            // emitter until the session ended.
        }

        /// <summary>
        /// Refreshes and caches the tendril's own renderer list. Also records whether that renderer
        /// uses the native Scout tendril shader family, which decides Auto's brightness-only fallback.
        /// </summary>
        private void RefreshRenderers(ScoutState scout, TendrilState state, object tendril, double now)
        {
            if (!ShouldRefreshRenderers(state, scout.Version, now))
            {
                Perf.CountCacheHit();
                return;
            }

            Perf.CountCacheMiss();
            IReadOnlyList<object> discovered = _discovery.ResolveTendrilRenderer(tendril);
            state.Renderers.Clear();
            state.NativeTendrilRenderer = false;
            for (int i = 0; i < discovered.Count; i++)
            {
                if (discovered[i] != null)
                {
                    state.Renderers.Add(discovered[i]);
                    if (!state.NativeTendrilRenderer && _emissive.IsNativeTendrilRenderer(discovered[i]))
                    {
                        state.NativeTendrilRenderer = true;
                    }
                }
            }

            state.RenderersBuiltAt = now;
            state.RenderersVersion = scout.Version;
        }

        private void ApplyGlow(
            ScoutState scout,
            TendrilState state,
            object tendril,
            Type colorType,
            ColorSample glow,
            double now,
            Action<string>? logWarning)
        {
            for (int i = 0; i < state.Renderers.Count; i++)
            {
                object renderer = state.Renderers[i];
                long rendererKey = ReflectionAccess.Identity(renderer);
                _seenRenderers.Add(rendererKey);

                if (!scout.Renderers.TryGetValue(rendererKey, out RendererState? binding))
                {
                    binding = new RendererState { Renderer = renderer };
                    scout.Renderers[rendererKey] = binding;
                }

                if (_emissive.TryApply(renderer, colorType, glow, binding, _options.Emissive, out string error))
                {
                    Perf.CountWrite();
                }
                else
                {
                    Perf.CountGlowFailure();

                    if (!string.IsNullOrEmpty(error))
                    {
                        if (_options.DumpShaderInfo)
                        {
                            object? material = ReflectionAccess.GetValue(
                                ReflectionAccess.FindMember(renderer.GetType(), "sharedMaterial"),
                                renderer);

                            string key = binding.ShaderName.Length > 0 ? binding.ShaderName : "unknown";
                            if (_diagnostics.TryReport(key, out string line, material))
                            {
                                WarnOnce("diag-shader-" + key, line, logWarning);
                            }
                        }

                        WarnOnce("glow-" + error, error, logWarning);
                    }
                }

                ReportAnchor(tendril, renderer, binding, now, logWarning);
            }

            if (state.Renderers.Count == 0)
            {
                // The tendril has no usable m_renderer. That is a different situation from "renderer
                // bound but glow unavailable", so it gets its own bounded line.
                ReportAnchor(tendril, null, null, now, logWarning);
            }
        }

        /// <summary>
        /// Opt-in anchor line: identity, state, source/current/target positions, the bound renderer and
        /// shader, and the route/skip reason. Bounded and cooled down inside
        /// <see cref="AnchorDiagnostics"/>; a no-op unless <see cref="RuntimeOptions.LogTendrilAnchors"/>
        /// is enabled.
        /// </summary>
        private void ReportAnchor(
            object? tendril,
            object? renderer,
            RendererState? binding,
            double now,
            Action<string>? logWarning)
        {
            if (!_options.LogTendrilAnchors || tendril == null)
            {
                return;
            }

            if (!_poses.TryRead(tendril, out TendrilPose pose))
            {
                return;
            }

            if (_anchors.TryBuild(tendril, pose, renderer, binding, now, out string line))
            {
                logWarning?.Invoke(line);
            }
        }

        private bool ShouldRefreshRenderers(TendrilState state, int scoutVersion, double now)
        {
            if (state.RenderersVersion != scoutVersion)
            {
                return true;
            }

            if (state.RenderersBuiltAt == double.NegativeInfinity)
            {
                return true;
            }

            if (_options.RendererRefreshSeconds <= 0.0)
            {
                return true;
            }

            double elapsed = now - state.RenderersBuiltAt;
            return elapsed < 0.0 || elapsed >= _options.RendererRefreshSeconds;
        }

        /// <summary>
        /// Drops state for Scouts that are destroyed (UnityEngine.Object equality semantics) or that
        /// have not been updated for <see cref="RuntimeOptions.StaleScoutSeconds"/>. Bounded by the
        /// number of tracked Scouts and never considers the Scout currently being applied for.
        /// </summary>
        private void SweepStaleScouts(double now, long currentKey)
        {
            if (_scouts.Count == 0)
            {
                return;
            }

            _scratchKeys.Clear();
            foreach (KeyValuePair<long, ScoutState> pair in _scouts)
            {
                if (pair.Key == currentKey)
                {
                    continue;
                }

                ScoutState scout = pair.Value;

                bool destroyed = ReflectionAccess.TryIsDestroyed(scout.Scout, out bool isDestroyed) && isDestroyed;
                bool expired = _options.StaleScoutSeconds > 0.0
                    && now - scout.LastSeenAt >= _options.StaleScoutSeconds;

                if (destroyed || expired)
                {
                    _scratchKeys.Add(pair.Key);
                }
            }

            for (int i = 0; i < _scratchKeys.Count; i++)
            {
                long key = _scratchKeys[i];
                if (!_scouts.TryGetValue(key, out ScoutState? scout))
                {
                    continue;
                }

                RestoreScout(scout);
                _scouts.Remove(key);
                _fx.Recycle(key);
                Perf.CountStaleScout();
            }
        }

        /// <summary>Restores one Scout's tendril colours and renderers, without touching the dict.</summary>
        private void RestoreScout(ScoutState scout)
        {
            foreach (TendrilState state in scout.Tendrils.Values)
            {
                if (state.OriginalColor != null)
                {
                    ReflectionAccess.TrySetValue(state.ColorMember, state.Tendril, state.OriginalColor);
                }
            }

            RestoreRenderers(scout);
            scout.Tendrils.Clear();
        }

        private void CleanupStaleTendrils(ScoutState scout, HashSet<long> seen)
        {
            _scratchKeys.Clear();
            foreach (long key in scout.Tendrils.Keys)
            {
                if (!seen.Contains(key))
                {
                    _scratchKeys.Add(key);
                }
            }

            for (int i = 0; i < _scratchKeys.Count; i++)
            {
                long key = _scratchKeys[i];
                if (!scout.Tendrils.TryGetValue(key, out TendrilState? state))
                {
                    continue;
                }

                if (state.OriginalColor != null)
                {
                    ReflectionAccess.TrySetValue(state.ColorMember, state.Tendril, state.OriginalColor);
                }

                scout.Tendrils.Remove(key);
                scout.Version++;
            }
        }

        private void CleanupStaleRenderers(ScoutState scout, HashSet<long> seen)
        {
            _scratchKeys.Clear();
            foreach (long key in scout.Renderers.Keys)
            {
                if (!seen.Contains(key))
                {
                    _scratchKeys.Add(key);
                }
            }

            for (int i = 0; i < _scratchKeys.Count; i++)
            {
                RestoreRenderer(scout, _scratchKeys[i]);
            }
        }

        private void RestoreRenderers(ScoutState scout)
        {
            if (scout.Renderers.Count == 0)
            {
                return;
            }

            _scratchKeys.Clear();
            foreach (long key in scout.Renderers.Keys)
            {
                _scratchKeys.Add(key);
            }

            for (int i = 0; i < _scratchKeys.Count; i++)
            {
                RestoreRenderer(scout, _scratchKeys[i]);
            }
        }

        private void RestoreRenderer(ScoutState scout, long key)
        {
            if (!scout.Renderers.TryGetValue(key, out RendererState? state))
            {
                return;
            }

            _emissive.Restore(state.Renderer, state);
            EmissiveApplier.ResetBinding(state);
            scout.Renderers.Remove(key);
        }

        /// <summary>Restores every touched tendril colour and renderer, then forgets all state.</summary>
        internal void RestoreAll()
        {
            foreach (ScoutState scout in _scouts.Values)
            {
                RestoreScout(scout);
            }

            _scouts.Clear();
            _seenTendrils.Clear();
            _seenRenderers.Clear();
            _anchors.Clear();
            _fx.ReleaseAll();
        }

        private void WarnOnce(string key, string message, Action<string>? logWarning)
        {
            if (_warned.Add(key))
            {
                logWarning?.Invoke(message);
            }
        }
    }
}
