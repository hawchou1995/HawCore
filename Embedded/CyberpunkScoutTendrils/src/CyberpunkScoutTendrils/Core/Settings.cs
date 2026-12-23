using System;
using System.Collections.Generic;
using System.Globalization;

namespace CyberpunkScoutTendrils.Config
{
    public enum ColorOrderMode
    {
        Fixed = 0,
        Random = 1
    }

    public enum ColorIntervalMode
    {
        Fixed = 0,
        Random = 1
    }

    /// <summary>Raw, unvalidated values straight from BepInEx config entries.</summary>
    public sealed class SettingsInput
    {
        public bool Enabled { get; set; } = true;
        public bool GradientEnabled { get; set; } = true;
        public bool BreathEnabled { get; set; } = true;
        public bool GlowEnabled { get; set; } = true;
        public string? ColorList { get; set; } = "#00F5FF,#FF2BD6,#B8FF00,#8A5CFF";
        public string? ColorOrder { get; set; } = "Fixed";
        public string? IntervalMode { get; set; } = "Fixed";
        public double FixedIntervalSeconds { get; set; } = 2.5;
        public double RandomIntervalMinSeconds { get; set; } = 1.0;
        public double RandomIntervalMaxSeconds { get; set; } = 4.0;
        public double GradientDurationSeconds { get; set; } = 1.25;
        public double BreathPeriodSeconds { get; set; } = 2.4;
        public double BreathMinIntensity { get; set; } = 0.45;
        public double BreathMaxIntensity { get; set; } = 1.1;
        public double GlowIntensity { get; set; } = 3.0;
    }

    /// <summary>Validated, immutable runtime settings.</summary>
    public sealed class CyberpunkSettings
    {
        private static readonly RgbaColor[] s_defaultPalette =
        {
            new RgbaColor(0x00, 0xF5, 0xFF),
            new RgbaColor(0xFF, 0x2B, 0xD6),
            new RgbaColor(0xB8, 0xFF, 0x00),
            new RgbaColor(0x8A, 0x5C, 0xFF)
        };

        private CyberpunkSettings(
            SettingsInput input,
            List<RgbaColor> colors,
            ColorOrderMode order,
            ColorIntervalMode interval,
            double fixedInterval,
            double randomMin,
            double randomMax,
            double gradientDuration,
            double breathPeriod,
            double breathMin,
            double breathMax,
            double glowIntensity)
        {
            Enabled = input.Enabled;
            GradientEnabled = input.GradientEnabled;
            BreathEnabled = input.BreathEnabled;
            GlowEnabled = input.GlowEnabled;
            Colors = colors.AsReadOnly();
            ColorOrder = order;
            IntervalMode = interval;
            FixedIntervalSeconds = fixedInterval;
            RandomIntervalMinSeconds = randomMin;
            RandomIntervalMaxSeconds = randomMax;
            GradientDurationSeconds = gradientDuration;
            BreathPeriodSeconds = breathPeriod;
            BreathMinIntensity = breathMin;
            BreathMaxIntensity = breathMax;
            GlowIntensity = glowIntensity;
        }

        public bool Enabled { get; }
        public bool GradientEnabled { get; }
        public bool BreathEnabled { get; }
        public bool GlowEnabled { get; }
        public IReadOnlyList<RgbaColor> Colors { get; }
        public ColorOrderMode ColorOrder { get; }
        public ColorIntervalMode IntervalMode { get; }
        public double FixedIntervalSeconds { get; }
        public double RandomIntervalMinSeconds { get; }
        public double RandomIntervalMaxSeconds { get; }
        public double GradientDurationSeconds { get; }
        public double BreathPeriodSeconds { get; }
        public double BreathMinIntensity { get; }
        public double BreathMaxIntensity { get; }
        public double GlowIntensity { get; }

        public static CyberpunkSettings Defaults => Normalize(new SettingsInput());

        public static CyberpunkSettings Normalize(SettingsInput? input, Action<string>? warning = null)
        {
            input ??= new SettingsInput();

            List<RgbaColor> colors = ParseColorList(input.ColorList, warning);
            if (colors.Count == 0)
            {
                warning?.Invoke("Colors had no valid Hex entries; built-in neon palette restored.");
                colors.AddRange(s_defaultPalette);
            }

            ColorOrderMode order = ParseEnum(input.ColorOrder, ColorOrderMode.Fixed, "ColorOrder", warning);
            ColorIntervalMode interval = ParseEnum(input.IntervalMode, ColorIntervalMode.Fixed, "IntervalMode", warning);

            double fixedInterval = ClampFinite(input.FixedIntervalSeconds, 2.5, 0.05, 3600.0, "FixedIntervalSeconds", warning);
            double randomMin = ClampFinite(input.RandomIntervalMinSeconds, 1.0, 0.05, 3600.0, "RandomIntervalMinSeconds", warning);
            double randomMax = ClampFinite(input.RandomIntervalMaxSeconds, 4.0, 0.05, 3600.0, "RandomIntervalMaxSeconds", warning);
            if (randomMin > randomMax)
            {
                warning?.Invoke("Random interval minimum exceeded maximum; values swapped.");
                (randomMin, randomMax) = (randomMax, randomMin);
            }

            double gradient = ClampFinite(input.GradientDurationSeconds, 1.25, 0.0, 3600.0, "GradientDurationSeconds", warning);
            double breathPeriod = ClampFinite(input.BreathPeriodSeconds, 2.4, 0.1, 3600.0, "BreathPeriodSeconds", warning);
            double breathMin = ClampFinite(input.BreathMinIntensity, 0.45, 0.0, 16.0, "BreathMinIntensity", warning);
            double breathMax = ClampFinite(input.BreathMaxIntensity, 1.1, 0.0, 16.0, "BreathMaxIntensity", warning);
            if (breathMin > breathMax)
            {
                warning?.Invoke("Breath minimum intensity exceeded maximum; values swapped.");
                (breathMin, breathMax) = (breathMax, breathMin);
            }

            double glow = ClampFinite(input.GlowIntensity, 3.0, 0.0, 32.0, "GlowIntensity", warning);

            return new CyberpunkSettings(input, colors, order, interval, fixedInterval, randomMin, randomMax,
                gradient, breathPeriod, breathMin, breathMax, glow);
        }

        public static List<RgbaColor> ParseColorList(string? text, Action<string>? warning = null)
        {
            var result = new List<RgbaColor>();
            string[] parts = (text ?? string.Empty).Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts)
            {
                string entry = part.Trim();
                if (RgbaColor.TryParse(entry, out RgbaColor color))
                {
                    result.Add(color);
                }
                else
                {
                    warning?.Invoke($"Ignored invalid color '{entry}'. Use #RRGGBB or #RRGGBBAA.");
                }
            }

            return result;
        }

        private static T ParseEnum<T>(string? raw, T fallback, string key, Action<string>? warning)
            where T : struct, Enum
        {
            if (Enum.TryParse(raw?.Trim(), true, out T parsed) && Enum.IsDefined(typeof(T), parsed))
            {
                return parsed;
            }

            warning?.Invoke($"Invalid {key} '{raw}'; using {fallback}.");
            return fallback;
        }

        private static double ClampFinite(double value, double fallback, double min, double max, string key, Action<string>? warning)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                warning?.Invoke($"Invalid {key}; using {fallback.ToString(CultureInfo.InvariantCulture)}.");
                value = fallback;
            }

            double clamped = value < min ? min : (value > max ? max : value);
            if (Math.Abs(clamped - value) > 1e-9)
            {
                warning?.Invoke($"{key} clamped to [{min.ToString(CultureInfo.InvariantCulture)}, {max.ToString(CultureInfo.InvariantCulture)}].");
            }

            return clamped;
        }
    }
}
