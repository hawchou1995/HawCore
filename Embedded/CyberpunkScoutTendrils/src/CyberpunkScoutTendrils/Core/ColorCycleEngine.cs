using System;
using CyberpunkScoutTendrils.Config;

namespace CyberpunkScoutTendrils.Runtime
{
    /// <summary>
    /// Palette sampler: fixed/random ordering, fixed/random intervals, optional gradient
    /// interpolation and optional brightness "breathing". Behaviour recovered from the shipped
    /// 0.1.0 assembly (ColorCycleEngine::Configure/Sample/ChooseNextIndex/ChooseInterval).
    /// </summary>
    public sealed class ColorCycleEngine
    {
        private const int MaxCatchUpSwitches = 0x800;

        private readonly Random _random;
        private CyberpunkSettings? _settings;

        private bool _initialized;
        private int _currentIndex;
        private int _targetIndex;
        private RgbaColor _from;
        private RgbaColor _to;
        private double _transitionStart;
        private double _transitionDuration;
        private double _nextSwitchAt;
        private double _nextInterval;

        public ColorCycleEngine(int? randomSeed = null)
        {
            _random = randomSeed.HasValue ? new Random(randomSeed.Value) : new Random();
        }

        public int CurrentIndex => _currentIndex;
        public int TargetIndex => _targetIndex;
        public double LastIntervalSeconds => _nextInterval;

        public void Configure(CyberpunkSettings settings, double now)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            _settings = settings;

            _currentIndex = settings.ColorOrder == ColorOrderMode.Random && settings.Colors.Count > 1
                ? _random.Next(settings.Colors.Count)
                : 0;

            _targetIndex = _currentIndex;
            _to = settings.Colors[_currentIndex];
            _from = _to;
            _transitionStart = now;
            _transitionDuration = 0.0;
            _nextInterval = ChooseInterval(settings);
            _nextSwitchAt = now + _nextInterval;
            _initialized = true;
        }

        public ColorSample Sample(double now)
        {
            CyberpunkSettings settings = _settings
                ?? throw new InvalidOperationException("Configure must be called before Sample.");

            if (!_initialized)
            {
                Configure(settings, now);
            }

            // Advance through elapsed intervals, bounded so a long frame hitch (or a paused game)
            // cannot spin here for an unbounded number of iterations.
            int guard = 0;
            while (now >= _nextSwitchAt)
            {
                double previousSwitch = _nextSwitchAt;
                _currentIndex = _targetIndex;
                _from = _to;
                _targetIndex = ChooseNextIndex(settings, _currentIndex);
                _to = settings.Colors[_targetIndex];
                _transitionStart = previousSwitch;
                _nextInterval = ChooseInterval(settings);
                _transitionDuration = settings.GradientEnabled
                    ? Math.Min(settings.GradientDurationSeconds, _nextInterval)
                    : 0.0;
                _nextSwitchAt = previousSwitch + _nextInterval;

                if (++guard >= MaxCatchUpSwitches)
                {
                    break;
                }
            }

            if (guard >= MaxCatchUpSwitches && now >= _nextSwitchAt)
            {
                // Re-anchor instead of trying to catch up on a very long stall.
                _transitionStart = now;
                _nextSwitchAt = now + ChooseInterval(settings);
            }

            float t = _transitionDuration > 0.0
                ? (float)((now - _transitionStart) / _transitionDuration)
                : 1f;
            t = RgbaColor.Clamp01(t);

            ColorSample sample = ColorSample.Lerp(
                ColorSample.From(_from, 1f),
                ColorSample.From(_to, 1f),
                t);

            if (!settings.BreathEnabled)
            {
                return sample;
            }

            double breath = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * now / settings.BreathPeriodSeconds);
            float intensity = (float)(settings.BreathMinIntensity
                + (settings.BreathMaxIntensity - settings.BreathMinIntensity) * breath);

            return sample.MultiplyRgb(intensity);
        }

        private int ChooseNextIndex(CyberpunkSettings settings, int current)
        {
            int count = settings.Colors.Count;
            if (count <= 1)
            {
                return 0;
            }

            if (settings.ColorOrder == ColorOrderMode.Fixed)
            {
                return (current + 1) % count;
            }

            int candidate = _random.Next(count - 1);
            return candidate < current ? candidate : candidate + 1;
        }

        private double ChooseInterval(CyberpunkSettings settings)
        {
            if (settings.IntervalMode == ColorIntervalMode.Random)
            {
                return settings.RandomIntervalMinSeconds
                    + _random.NextDouble() * (settings.RandomIntervalMaxSeconds - settings.RandomIntervalMinSeconds);
            }

            return settings.FixedIntervalSeconds;
        }
    }
}
