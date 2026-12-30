using System;
using System.Globalization;
namespace HawCore.HUDFix;
internal readonly record struct HealthDisplaySample(bool InFirstPerson, bool LocallyOwned, bool Alive, bool NotDowned, bool HudActive,
    float AbsoluteHealth, float MaxHealth, float RelativeHealth, IntPtr PlayerId, IntPtr TextId, string? Text, float NativeHudRelative,
    float Bar1Fill = float.NaN, float Bar2Fill = float.NaN, bool MeleeBuff = false);

/// <summary>Conservative native local-health display validation. The native HUD writes the health text and
/// both bar sprites in PUI_LocalPlayerStatus.UpdateHealth from Math.Max(.01, healthRel), and stores the same
/// input in m_currentHealthRel. When the native state is stale, only the text is repaired by older builds,
/// leaving the bars at the stale fill. Bar fill is now observed independently of the text.</summary>
internal sealed class HealthDisplayPolicy
{
    internal const string NativeRefresh = ""; // Observe result: call native PUI_LocalPlayerStatus.UpdateHealth to restore bars and text together.
    private const double RatioTolerance = 0.0001; // 0.01 percentage points; native float rounding/quantization tolerance.
    private const double BarTolerance = 0.0002; // Sprite size = width * fill, within float round-trip error.
    private const double IntegerTolerance = 0.001;
    private const int RequiredSamples = 3; // 0.5 s from first observation at the existing 0.25 s cadence.
    private HealthDisplaySample pending, repaired;
    private int samples;
    private bool hasRepair;

    // Transient unavailability, focus changes, and clock rewinds invalidate the observation, not the
    // same-HP ownership guard. A writer that restores its own text must not be fought every repaint.
    internal void Reset() { pending = default; samples = 0; }
    internal void ResetRound() { Reset(); repaired = default; hasRepair = false; }

    internal string? Observe(HealthDisplaySample sample)
    {
        if (!TryRead(sample, out double ratio, out int displayed, out bool spaced, out bool barWrong)) { Reset(); return null; }
        bool textWrong = !Matches(displayed, ratio);
        if (!textWrong && !barWrong) { Reset(); return null; }
        if (hasRepair)
        {
            if (!SameHealth(repaired, sample)) { hasRepair = false; repaired = default; }
            else if (!barWrong) { Reset(); return null; } // A text-only writer restoring its own text is left alone; a wrong bar is still repaired.
        }
        if (samples == 0 || !Stable(pending, sample))
        {
            pending = sample; samples = 1; return null;
        }
        if (++samples < RequiredSamples) return null;
        Reset();
        if (barWrong) return NativeRefresh;
        int expected = (int)Math.Round(NativePercent(ratio), MidpointRounding.AwayFromZero);
        return expected.ToString(CultureInfo.InvariantCulture) + (spaced ? " %" : "%");
    }

    // Runtime re-observes source, bar and widget before writing: if anything relevant changed, no write.
    internal static bool CanApply(HealthDisplaySample sampled, HealthDisplaySample current)
        => TryRead(sampled, out double originalRatio, out int originalDisplay, out _, out bool originalBarWrong) &&
           TryRead(current, out double ratio, out int display, out _, out bool barWrong) &&
           Stable(sampled, current) &&
           Math.Round(NativePercent(originalRatio), MidpointRounding.AwayFromZero) == Math.Round(NativePercent(ratio), MidpointRounding.AwayFromZero) &&
           (originalBarWrong || !Matches(originalDisplay, originalRatio)) && (barWrong || !Matches(display, ratio));

    internal static bool IsTextCorrect(HealthDisplaySample sample)
        => TryRead(sample, out double ratio, out int displayed, out _, out _) && Matches(displayed, ratio);

    // Claim a repair only after successful write. At most one attempt per real stable HP and widget.
    internal void MarkApplied(HealthDisplaySample sample) { repaired = sample; hasRepair = true; Reset(); }

    private static bool SameHealth(HealthDisplaySample a, HealthDisplaySample b)
        => a.PlayerId == b.PlayerId && a.TextId == b.TextId && a.MaxHealth == b.MaxHealth &&
           Math.Abs((double)a.AbsoluteHealth / a.MaxHealth - (double)b.AbsoluteHealth / b.MaxHealth) <= RatioTolerance &&
           Math.Abs((double)a.RelativeHealth - b.RelativeHealth) <= RatioTolerance;
    private static bool Stable(HealthDisplaySample a, HealthDisplaySample b)
        => SameHealth(a, b) && a.Text == b.Text && a.MeleeBuff == b.MeleeBuff &&
           Math.Abs((double)a.NativeHudRelative - b.NativeHudRelative) <= RatioTolerance &&
           SameBar(a.Bar1Fill, b.Bar1Fill) && SameBar(a.Bar2Fill, b.Bar2Fill);
    private static bool SameBar(float a, float b)
        => float.IsNaN(a) ? float.IsNaN(b) : !float.IsNaN(b) && Math.Abs((double)a - b) <= BarTolerance;

    private static bool TryRead(HealthDisplaySample sample, out double ratio, out int displayed, out bool spaced, out bool barWrong)
    {
        ratio = 0; displayed = 0; spaced = false; barWrong = false;
        if (!sample.InFirstPerson || !sample.LocallyOwned || !sample.Alive || !sample.NotDowned || !sample.HudActive ||
            sample.PlayerId == IntPtr.Zero || sample.TextId == IntPtr.Zero || !ParsePercent(sample.Text, out displayed, out spaced) ||
            !float.IsFinite(sample.AbsoluteHealth) || !float.IsFinite(sample.MaxHealth) || sample.MaxHealth <= 0f || sample.AbsoluteHealth <= 0f ||
            !float.IsFinite(sample.RelativeHealth) || sample.RelativeHealth <= 0f || sample.RelativeHealth > 1f + RatioTolerance ||
            !float.IsFinite(sample.NativeHudRelative) || sample.NativeHudRelative < 0f || sample.NativeHudRelative > 1f + RatioTolerance) return false;
        ratio = (double)sample.AbsoluteHealth / sample.MaxHealth;
        if (!double.IsFinite(ratio) || ratio <= 0 || ratio > 1 + RatioTolerance || Math.Abs(ratio - sample.RelativeHealth) > RatioTolerance) return false;
        ratio = Math.Min(1d, ratio);
        // A stale native state must be explained by either the stale text or a text that already matches
        // actual health (the post-old-HUDFix state). An unrelated third percentage is ambiguous.
        if (Math.Abs(ratio - sample.NativeHudRelative) > RatioTolerance &&
            !Matches(displayed, sample.NativeHudRelative) && !Matches(displayed, ratio)) return false;
        bool hasBar1 = float.IsFinite(sample.Bar1Fill), hasBar2 = float.IsFinite(sample.Bar2Fill);
        if (hasBar1 != hasBar2) return false;
        if (hasBar1)
        {
            if (!BarValid(sample.Bar1Fill) || !BarValid(sample.Bar2Fill) || Math.Abs(sample.Bar1Fill - sample.Bar2Fill) > BarTolerance) return false;
            double fill = ((double)sample.Bar1Fill + sample.Bar2Fill) * 0.5;
            barWrong = Math.Abs(fill - NativeFill(ratio)) > BarTolerance;
        }
        else
        {
            // Native bars are written with m_currentHealthRel by the same call; if bars were not observed,
            // a stale native state whose text already matches actual health still needs a native refresh.
            barWrong = Matches(displayed, ratio) && Math.Abs(ratio - sample.NativeHudRelative) > RatioTolerance;
        }
        return true;
    }

    internal static bool ParsePercent(string? text, out int value, out bool spaced)
    {
        value = 0; spaced = false;
        if (text == null || text.Length < 2 || text.Length > 5 || text[text.Length - 1] != '%') return false;
        int digits = text.Length - 1;
        if (text[digits - 1] == ' ') { spaced = true; digits--; }
        if (digits < 1 || digits > 3 || (digits > 1 && text[0] == '0')) return false;
        for (int i = 0; i < digits; i++)
        {
            char c = text[i];
            if (c < '0' || c > '9') return false;
            value = value * 10 + c - '0';
        }
        return value <= 100;
    }

    private static bool BarValid(float fill) => fill >= 0f && fill <= 1.001f;
    private static double NativeFill(double ratio) => Math.Max(.01, Math.Min(1, ratio));
    private static double NativePercent(double ratio) => NativeFill(ratio) * 100d;
    private static bool Matches(int displayed, double ratio)
    {
        double percent = NativePercent(ratio);
        double nearest = Math.Round(percent);
        // Around an exact integer do not allow a spurious adjacent percentage due to float noise.
        if (Math.Abs(percent - nearest) <= IntegerTolerance) return displayed == nearest;
        return displayed == Math.Floor(percent) || displayed == Math.Ceiling(percent);
    }
}
/// <summary>Monotonic sampling gate. Rewinds invalidate transient observations rather than stall.</summary>
internal struct HealthDisplayCadence
{
    private const double Interval = 0.25;
    private float last;
    private double next;
    private bool observed;

    internal bool ShouldPoll(float now, out bool invalidate)
    {
        invalidate = !float.IsFinite(now) || (observed && now < last);
        if (!float.IsFinite(now)) return false;
        if (invalidate) Reset();
        if (observed && now == last) return false;
        last = now;
        if (observed && now < next) return false;
        observed = true;
        next = (double)now + Interval;
        return true;
    }

    internal void Reset() { observed = false; last = 0; next = 0; }
}
