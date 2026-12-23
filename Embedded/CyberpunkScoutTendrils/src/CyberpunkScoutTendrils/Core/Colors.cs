using System;
using System.Globalization;

namespace CyberpunkScoutTendrils.Config
{
    /// <summary>
    /// 8-bit sRGB colour with optional alpha, parsed from "#RRGGBB" / "#RRGGBBAA".
    /// Pure managed code: no Unity dependency.
    /// </summary>
    public readonly struct RgbaColor : IEquatable<RgbaColor>
    {
        public readonly byte R;
        public readonly byte G;
        public readonly byte B;
        public readonly byte A;

        public RgbaColor(byte r, byte g, byte b, byte a = 0xFF)
        {
            R = r;
            G = g;
            B = b;
            A = a;
        }

        public float Red => R / 255f;
        public float Green => G / 255f;
        public float Blue => B / 255f;
        public float Alpha => A / 255f;

        public static bool TryParse(string? text, out RgbaColor color)
        {
            color = default;
            if (text == null)
            {
                return false;
            }

            string trimmed = text.Trim();
            if ((trimmed.Length != 7 && trimmed.Length != 9) || trimmed[0] != '#')
            {
                return false;
            }

            if (!byte.TryParse(trimmed.Substring(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r)
                || !byte.TryParse(trimmed.Substring(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g)
                || !byte.TryParse(trimmed.Substring(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
            {
                return false;
            }

            byte a = 0xFF;
            if (trimmed.Length == 9
                && !byte.TryParse(trimmed.Substring(7, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out a))
            {
                return false;
            }

            color = new RgbaColor(r, g, b, a);
            return true;
        }

        public string ToHex(bool includeAlpha = false)
        {
            return includeAlpha || A != 0xFF
                ? $"#{R:X2}{G:X2}{B:X2}{A:X2}"
                : $"#{R:X2}{G:X2}{B:X2}";
        }

        public static RgbaColor Lerp(RgbaColor from, RgbaColor to, float t)
        {
            t = Clamp01(t);
            return new RgbaColor(
                ToByte(from.R + (to.R - from.R) * t),
                ToByte(from.G + (to.G - from.G) * t),
                ToByte(from.B + (to.B - from.B) * t),
                ToByte(from.A + (to.A - from.A) * t));
        }

        private static byte ToByte(float value)
        {
            return (byte)Math.Min(0xFF, Math.Max(0, (int)Math.Round((double)value, MidpointRounding.AwayFromZero)));
        }

        public static float Clamp01(float value)
        {
            if (value < 0f)
            {
                return 0f;
            }

            return value > 1f ? 1f : value;
        }

        public bool Equals(RgbaColor other)
        {
            return R == other.R && G == other.G && B == other.B && A == other.A;
        }

        public override bool Equals(object? obj)
        {
            return obj is RgbaColor other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = R;
                hash = hash * 397 ^ G;
                hash = hash * 397 ^ B;
                hash = hash * 397 ^ A;
                return hash;
            }
        }

        public override string ToString() => ToHex(A != 0xFF);
    }

    /// <summary>
    /// Linear float colour used for rendering. RGB is intentionally allowed above 1.0 so that
    /// HDR emission (and therefore post-process bloom) is representable.
    /// </summary>
    public readonly struct ColorSample
    {
        public readonly float R;
        public readonly float G;
        public readonly float B;
        public readonly float A;

        public ColorSample(float r, float g, float b, float a)
        {
            R = r;
            G = g;
            B = b;
            A = a;
        }

        public static ColorSample From(RgbaColor color, float multiplier = 1f)
        {
            return new ColorSample(color.Red * multiplier, color.Green * multiplier, color.Blue * multiplier, color.Alpha);
        }

        public static ColorSample Lerp(ColorSample from, ColorSample to, float t)
        {
            t = RgbaColor.Clamp01(t);
            return new ColorSample(
                from.R + (to.R - from.R) * t,
                from.G + (to.G - from.G) * t,
                from.B + (to.B - from.B) * t,
                from.A + (to.A - from.A) * t);
        }

        public ColorSample MultiplyRgb(float multiplier)
        {
            return new ColorSample(R * multiplier, G * multiplier, B * multiplier, A);
        }

        public bool NearlyEquals(ColorSample other, float epsilon)
        {
            return Math.Abs(R - other.R) <= epsilon
                && Math.Abs(G - other.G) <= epsilon
                && Math.Abs(B - other.B) <= epsilon
                && Math.Abs(A - other.A) <= epsilon;
        }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "({0:F3},{1:F3},{2:F3},{3:F3})", R, G, B, A);
        }
    }
}
