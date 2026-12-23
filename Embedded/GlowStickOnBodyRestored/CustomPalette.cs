using System;
using System.Globalization;

namespace GlowStickOnBodyRestored
{
    internal readonly struct PaletteColor
    {
        public readonly float R, G, B, A;
        public PaletteColor(float r, float g, float b, float a) { R = r; G = g; B = b; A = a; }
        public PaletteColor LightColor() => new PaletteColor(R * A, G * A, B * A, A);
    }

    internal static class PaletteParser
    {
        // 用户在中文输入法下常输入全角符号和中文分隔符；统一按常见写法拆分，避免整组失效回落默认彩虹。
        private static readonly char[] Separators =
        {
            '|', '｜', '，', '、', '；', ',', ';', ' ', '\u3000', '\t', '\r', '\n'
        };

        // A bad entry invalidates the complete list; do not silently omit user colors.
        public static bool TryParse(string text, out PaletteColor[] colors)
        {
            colors = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string[] parts = text.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return false;
            var parsed = new PaletteColor[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                string hex = parts[i].Trim().Trim('"', '\'', '“', '”', '‘', '’').Trim();
                hex = hex.Replace('＃', '#');
                if (hex.StartsWith("#", StringComparison.Ordinal)) hex = hex.Substring(1);
                if ((hex.Length != 6 && hex.Length != 8) ||
                    !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint n)) return false;
                if (hex.Length == 6) n = (n << 8) | 255u;
                parsed[i] = new PaletteColor(((n >> 24) & 255) / 255f, ((n >> 16) & 255) / 255f,
                    ((n >> 8) & 255) / 255f, (n & 255) / 255f);
            }
            colors = parsed;
            return true;
        }
    }

    internal sealed class PaletteCycle
    {
        private uint _rng;
        private PaletteColor[] _palette;
        private bool _randomOrder, _randomInterval;
        private double _min, _max, _remaining;
        private int _index;
        public int Index => _index;
        public double Remaining => _remaining;
        public int SwitchCount { get; private set; }

        public PaletteCycle(uint seed) { _rng = seed == 0 ? 1u : seed; }

        public PaletteColor Evaluate(PaletteColor[] palette, bool randomOrder, bool randomInterval,
            double fixedSeconds, double minSeconds, double maxSeconds, double deltaSeconds)
        {
            if (palette == null || palette.Length == 0) throw new ArgumentException("Palette must contain a color", nameof(palette));
            double lo = ValidInterval(randomInterval ? minSeconds : fixedSeconds);
            double hi = randomInterval ? ValidInterval(maxSeconds) : lo;
            if (hi < lo) { double tmp = lo; lo = hi; hi = tmp; }
            if (!ReferenceEquals(_palette, palette) || _randomOrder != randomOrder ||
                _randomInterval != randomInterval || _min != lo || _max != hi)
            {
                _palette = palette; _randomOrder = randomOrder; _randomInterval = randomInterval;
                _min = lo; _max = hi; _index = 0; SwitchCount = 0; _remaining = NextInterval();
            }
            if (palette.Length == 1) return palette[0];
            if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0) return palette[_index];
            // A large frame jump advances at most 1024 colors, preventing an unbounded stall.
            double elapsed = deltaSeconds;
            int steps = 0;
            while (elapsed >= _remaining && steps++ < 1024)
            {
                elapsed -= _remaining;
                if (randomOrder)
                {
                    int next = (int)(NextFloat() * (palette.Length - 1));
                    _index = next >= _index ? next + 1 : next;
                }
                else _index = (_index + 1) % palette.Length;
                SwitchCount++;
                _remaining = NextInterval();
            }
            if (elapsed < _remaining) _remaining -= elapsed;
            return palette[_index];
        }

        private static double ValidInterval(double value) => double.IsFinite(value) ? Math.Max(0.05, Math.Min(value, 3600)) : 1;
        private double NextInterval() => _randomInterval ? _min + (_max - _min) * NextFloat() : _min;
        private double NextFloat()
        {
            _rng = unchecked(_rng * 1664525u + 1013904223u);
            return (_rng >> 8) / 16777216.0;
        }
    }
}
