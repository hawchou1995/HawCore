using System;

namespace GlowStickOnBodyRestored
{
    // 纯逻辑层：刻意不引用 UnityEngine，因此 tests\GlowStickOnBodyRestored.Smoke 能直接编译本文件做断言。
    // 变色的全部数学都在这里，Patches.cs 只负责把结果写进游戏的 Light / Material。
    internal enum RainbowStyle
    {
        SmoothHue = 0,   // 平滑色相环：连续彩虹循环
        RandomVivid = 1, // 随机艳色过渡：参考 Rainbow_Scouts 的"随机目标色 + 定时平滑过渡"结构
        CustomPalette = 2 // 自定义色组：按用户配置的 RGBA 颜色列表循环
    }
    internal struct Rgb
    {
        public float R;
        public float G;
        public float B;

        public Rgb(float r, float g, float b)
        {
            R = r;
            G = g;
            B = b;
        }

        public float Max => Math.Max(R, Math.Max(G, B));
        public float Min => Math.Min(R, Math.Min(G, B));

        // HSV 色相，返回 0..1；灰度（无彩）返回 -1
        public float Hue()
        {
            float max = Max;
            float d = max - Min;
            if (d <= 1e-6f)
            {
                return -1f;
            }
            float h;
            if (max - R <= 1e-7f)
            {
                h = ((G - B) / d) % 6f;
            }
            else if (max - G <= 1e-7f)
            {
                h = (B - R) / d + 2f;
            }
            else
            {
                h = (R - G) / d + 4f;
            }
            if (h < 0f)
            {
                h += 6f;
            }
            return h / 6f;
        }

        // 全饱和全亮色相 -> RGB。最大分量恒等于 1，保证"鲜艳"这个性质可断言。
        public static Rgb FromHue(float hue)
        {
            float wrap = hue - (float)Math.Floor(hue);
            float h6 = wrap * 6f;
            int sector = (int)Math.Floor(h6) % 6;
            float f = h6 - (float)Math.Floor(h6);
            float q = 1f - f;
            switch (sector)
            {
                case 0: return new Rgb(1f, f, 0f);
                case 1: return new Rgb(q, 1f, 0f);
                case 2: return new Rgb(0f, 1f, f);
                case 3: return new Rgb(0f, q, 1f);
                case 4: return new Rgb(f, 0f, 1f);
                default: return new Rgb(1f, 0f, q);
            }
        }

        public override string ToString()
        {
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, "({0:0.000},{1:0.000},{2:0.000})", R, G, B);
        }
    }

    internal struct RainbowSettings
    {
        public bool Enabled;
        public RainbowStyle Style;
        public double PeriodSeconds;
        public double IntervalSeconds;
        public bool OnlyMounted;

        // config 里存的是中文风格名，解析成枚举；未知值回落到平滑色相环
        // config 里存的是中文风格名，兼容旧英文值与常见别名；未知值回落到平滑色相环
        public static RainbowStyle ParseStyle(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return RainbowStyle.SmoothHue;
            string text = value.Trim().Trim('"', '\'', '“', '”', '‘', '’').Trim();
            if (text.IndexOf("随机", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("RandomVivid", StringComparison.OrdinalIgnoreCase) >= 0)
                return RainbowStyle.RandomVivid;
            if (text.IndexOf("自定义", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("custom", StringComparison.OrdinalIgnoreCase) >= 0)
                return RainbowStyle.CustomPalette;
            return RainbowStyle.SmoothHue;
        }
    }

    internal static class RainbowPolicy
    {
        // enabled=false 一律不动颜色；onlyMounted=true 时只对挂身的荧光棒生效
        public static bool ShouldApply(bool enabled, bool onlyMounted, bool isMounted)
        {
            return enabled && (!onlyMounted || isMounted);
        }
    }

    internal sealed class RainbowCycle
    {
        private const float MinHueStep = 0.12f;    // 随机风格的相邻目标色最小色相差
        private const double MinPeriod = 0.01;
        private const double MinInterval = 0.05;

        private uint _rng;
        private bool _primed;
        private double _timer;
        private float _hueFrom;
        private float _hueTo;

        public RainbowCycle(uint seed = 0x9E3779B9u)
        {
            _rng = seed == 0u ? 1u : seed;
        }

        public int SwitchCount { get; private set; }
        public int EvaluateCount { get; private set; }
        public float CurrentHue { get; private set; }
        public Rgb SegmentStart => Rgb.FromHue(_hueFrom);
        public Rgb SegmentEnd => Rgb.FromHue(_hueTo);

        // 平滑色相环：时间 -> 色相，周期内走完一整圈
        public static Rgb EvaluateSmoothHue(double time, double periodSeconds)
        {
            double period = periodSeconds <= MinPeriod ? MinPeriod : periodSeconds;
            double t = time % period;
            if (t < 0)
            {
                t += period;
            }
            return Rgb.FromHue((float)(t / period));
        }

        // 色相空间最短弧插值：避免 RGB 空间插值在两个远端色相之间穿过灰色
        public static float LerpHue(float from, float to, float t)
        {
            float d = to - from;
            if (d > 0.5f)
            {
                d -= 1f;
            }
            else if (d < -0.5f)
            {
                d += 1f;
            }
            float h = from + d * t;
            return h - (float)Math.Floor(h);
        }

        public Rgb Evaluate(double time, double deltaSeconds, RainbowStyle style, double periodSeconds, double intervalSeconds)
        {
            EvaluateCount++;

            if (style == RainbowStyle.SmoothHue)
            {
                Rgb smooth = EvaluateSmoothHue(time, periodSeconds);
                CurrentHue = smooth.Hue();
                return smooth;
            }

            double interval = intervalSeconds <= MinInterval ? MinInterval : intervalSeconds;
            if (!_primed)
            {
                _hueFrom = NextHue(0f);
                _hueTo = NextHue(_hueFrom);
                _primed = true;
                _timer = 0;
            }

            _timer += deltaSeconds > 0 ? deltaSeconds : 0;
            if (_timer >= interval)
            {
                // 与 Rainbow_Scouts 相同的节拍：到点后换目标色，计时归零
                _timer = 0;
                _hueFrom = _hueTo;
                _hueTo = NextHue(_hueFrom);
                SwitchCount++;
            }

            double frac = _timer / interval;
            if (frac > 1)
            {
                frac = 1;
            }
            float hue = LerpHue(_hueFrom, _hueTo, (float)frac);
            CurrentHue = hue;
            return Rgb.FromHue(hue);
        }

        // 带开关与"仅挂身"策略的入口：不生效时逐位返回原始颜色（透传）
        public Rgb Apply(double time, double deltaSeconds, Rgb original, RainbowSettings settings, bool isMounted)
        {
            if (!RainbowPolicy.ShouldApply(settings.Enabled, settings.OnlyMounted, isMounted))
            {
                CurrentHue = original.Hue();
                return original;
            }
            return Evaluate(time, deltaSeconds, settings.Style, settings.PeriodSeconds, settings.IntervalSeconds);
        }

        public void Reset()
        {
            _primed = false;
            _timer = 0;
            SwitchCount = 0;
        }

        private float NextHue(float previous)
        {
            for (int i = 0; i < 32; i++)
            {
                float candidate = NextFloat();
                float d = Math.Abs(candidate - previous);
                if (d > 0.5f)
                {
                    d = 1f - d;
                }
                if (d >= MinHueStep)
                {
                    return candidate;
                }
            }
            return LerpHue(previous, previous + 0.5f, 1f);
        }

        // 确定性 LCG：同种子同序列，便于测试与复现
        private float NextFloat()
        {
            _rng = _rng * 1664525u + 1013904223u;
            return (_rng >> 8) / 16777216f;
        }
    }
}
