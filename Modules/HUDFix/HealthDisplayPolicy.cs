using System;
using System.Globalization;
namespace HawCore.HUDFix;
internal readonly record struct HealthDisplaySample(bool InFirstPerson, bool LocallyOwned, bool Alive, bool NotDowned, bool HudActive,
    float AbsoluteHealth, float MaxHealth, float RelativeHealth, IntPtr PlayerId, IntPtr TextId, string? Text, float NativeHudRelative);

/// <summary>Conservative native local-health text validation. The inspected native game calculates
/// health / max and displays Max(relative, .01) * 100 for a living player. Its exact format string
/// could not be recovered offline: accept either adjacent integer rounding result. No inference of
/// percentage units for other HUDs or correction of decorated/decimal/nonpercentage text.</summary>
internal sealed class HealthDisplayPolicy
{
    private const double RatioTolerance = 0.0001; // 0.01 percentage points; native float rounding/quantization tolerance.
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
        if (!TryRead(sample, out double ratio, out int displayed, out bool spaced)) { Reset(); return null; }
        if (hasRepair)
        {
            if (SameHealth(repaired, sample)) { Reset(); return null; }
            // Real identity/max/health change, or new round, permits a new stable observation episode.
            hasRepair = false; repaired = default;
        }
        if (Matches(displayed, ratio)) { Reset(); return null; }
        if (samples == 0 || !Stable(pending, sample))
        {
            pending = sample; samples = 1; return null;
        }
        if (++samples < RequiredSamples) return null;
        Reset();
        int expected = (int)Math.Round(NativePercent(ratio), MidpointRounding.AwayFromZero);
        return expected.ToString(CultureInfo.InvariantCulture) + (spaced ? " %" : "%");
    }

    // Runtime re-observes source and widget before writing: if anything relevant changed, no write.
    internal static bool CanApply(HealthDisplaySample sampled, HealthDisplaySample current)
        => TryRead(sampled, out double originalRatio, out int originalDisplay, out _) && !Matches(originalDisplay, originalRatio) &&
           TryRead(current, out double ratio, out int display, out _) && !Matches(display, ratio) && Stable(sampled, current) &&
           Math.Round(NativePercent(originalRatio), MidpointRounding.AwayFromZero) == Math.Round(NativePercent(ratio), MidpointRounding.AwayFromZero);

    // Claim a repair only after successful text assignment. At most one attempt per real stable HP and widget.
    internal void MarkApplied(HealthDisplaySample sample) { repaired = sample; hasRepair = true; Reset(); }

    private static bool SameHealth(HealthDisplaySample a, HealthDisplaySample b)
        => a.PlayerId == b.PlayerId && a.TextId == b.TextId && a.MaxHealth == b.MaxHealth &&
           Math.Abs((double)a.AbsoluteHealth / a.MaxHealth - (double)b.AbsoluteHealth / b.MaxHealth) <= RatioTolerance &&
           Math.Abs((double)a.RelativeHealth - b.RelativeHealth) <= RatioTolerance;
    private static bool Stable(HealthDisplaySample a, HealthDisplaySample b)
        => SameHealth(a, b) && a.Text == b.Text && Math.Abs((double)a.NativeHudRelative - b.NativeHudRelative) <= RatioTolerance;

    private static bool TryRead(HealthDisplaySample sample, out double ratio, out int displayed, out bool spaced)
    {
        ratio = 0; displayed = 0; spaced = false;
        if (!sample.InFirstPerson || !sample.LocallyOwned || !sample.Alive || !sample.NotDowned || !sample.HudActive ||
            sample.PlayerId == IntPtr.Zero || sample.TextId == IntPtr.Zero || !ParsePercent(sample.Text, out displayed, out spaced) ||
            !float.IsFinite(sample.AbsoluteHealth) || !float.IsFinite(sample.MaxHealth) || sample.MaxHealth <= 0f || sample.AbsoluteHealth <= 0f ||
            !float.IsFinite(sample.RelativeHealth) || sample.RelativeHealth <= 0f || sample.RelativeHealth > 1f + RatioTolerance ||
            !float.IsFinite(sample.NativeHudRelative) || sample.NativeHudRelative < 0f || sample.NativeHudRelative > 1f + RatioTolerance) return false;
        ratio = (double)sample.AbsoluteHealth / sample.MaxHealth;
        if (!double.IsFinite(ratio) || ratio <= 0 || ratio > 1 + RatioTolerance || Math.Abs(ratio - sample.RelativeHealth) > RatioTolerance) return false;
        ratio = Math.Min(1d, ratio);
        // Native UpdateHealth stores its input in m_currentHealthRel, then formats the same ratio
        // (alive minimum 1%). A stale text with a current native ratio, or a stale native ratio
        // that explains the text, is coherent enough to repair. Three independent conflicting
        // values are ambiguous (other HUD writers, intermediate state) and must be left alone.
        if (Math.Abs(ratio - sample.NativeHudRelative) > RatioTolerance &&
            !Matches(displayed, sample.NativeHudRelative)) return false;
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

    private static double NativePercent(double ratio) => Math.Max(.01, Math.Min(1, ratio)) * 100d;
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



