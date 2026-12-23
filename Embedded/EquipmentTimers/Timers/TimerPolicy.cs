using System;
using System.Globalization;

namespace HawChow.EquipmentTimers.Timers;

// Pure formatting / timing policy shared by the HUD and the head-less tests. No Unity types.
public sealed class TimerPolicy
{
    public const float DefaultReadyHoldSeconds = 0.6f;
    public const float DefaultOverrunGraceSeconds = 2.5f;
    public const float MinimumWindowSeconds = 0.05f;

    public TimerPolicy()
    {
        ReadyHoldSeconds = DefaultReadyHoldSeconds;
        OverrunGraceSeconds = DefaultOverrunGraceSeconds;
        UnitSuffix = true;
        ReadyText = "READY";
        DecimalDigits = 1;
    }

    // How long the green READY state stays on screen after the native completion edge.
    public float ReadyHoldSeconds { get; set; }

    // Weapon countdowns reaching 0 without a native edge are not completions; ScannerRecharge uses
    // its separately validated modifier-adjusted deadline.
    public float OverrunGraceSeconds { get; set; }
    public bool UnitSuffix { get; set; }

    public string ReadyText { get; set; }

    public int DecimalDigits { get; set; }

    public static TimerPolicy Default()
    {
        return new TimerPolicy();
    }

    public static TimerPolicy Sanitized(float readyHoldSeconds, float overrunGraceSeconds, bool unitSuffix, string readyText, int decimalDigits)
    {
        var policy = new TimerPolicy();
        policy.ReadyHoldSeconds = Clamp(readyHoldSeconds, 0.2f, 3f);
        policy.OverrunGraceSeconds = Clamp(overrunGraceSeconds, 0.5f, 10f);
        policy.UnitSuffix = unitSuffix;
        policy.ReadyText = string.IsNullOrWhiteSpace(readyText) ? "READY" : readyText.Trim();
        policy.DecimalDigits = Math.Clamp(decimalDigits, 0, 2);
        return policy;
    }

    // Rounds up so an active native action never reads 0.0 while it is still running; the label
    // only shows a true zero in the (silent, grace-limited) overrun state. An approximate window
    // (observed insert interval instead of the native ReloadTime) is prefixed with '~'.
    public string FormatCountdown(float remaining)
    {
        return FormatCountdown(remaining, false);
    }

    public string FormatCountdown(float remaining, bool approximate)
    {
        string prefix = approximate ? "~" : string.Empty;
        double value = remaining > 0f ? remaining : 0f;
        double scale = Math.Pow(10d, DecimalDigits);
        double rounded = Math.Ceiling(value * scale - 1e-4) / scale;
        if (!(rounded > 0d))
            rounded = 0d;
        if (DecimalDigits <= 0)
            return prefix + ((long)rounded).ToString(CultureInfo.InvariantCulture) + (UnitSuffix ? "s" : string.Empty);
        string format = "0." + new string('0', DecimalDigits);
        return prefix + rounded.ToString(format, CultureInfo.InvariantCulture) + (UnitSuffix ? "s" : string.Empty);
    }

    // GlueGun counts the charge time that has ALREADY passed, so it is rounded down to the displayed
    // precision (never a "remaining" number) and can legitimately read 0.0s at the first frame.
    public string FormatElapsed(float elapsedSeconds)
    {
        double value = elapsedSeconds > 0f ? elapsedSeconds : 0f;
        double scale = Math.Pow(10d, DecimalDigits);
        double rounded = Math.Floor(value * scale + 1e-4) / scale;
        if (!(rounded > 0d))
            rounded = 0d;
        if (DecimalDigits <= 0)
            return ((long)rounded).ToString(CultureInfo.InvariantCulture) + (UnitSuffix ? "s" : string.Empty);
        string format = "0." + new string('0', DecimalDigits);
        return rounded.ToString(format, CultureInfo.InvariantCulture) + (UnitSuffix ? "s" : string.Empty);
    }

    // One line, both facts: "<shots>x <elapsed>s" (e.g. "3x 1.2s"). An unreadable shot count keeps the
    // neutral placeholder in front of the clock instead of inventing a burst size; an unusable clock
    // keeps the placeholder behind the count. "x" is ASCII so the label needs no extra glyphs.
    public string FormatGlueGunCharge(bool shotsKnown, int shots, bool elapsedKnown, float elapsedSeconds)
    {
        string count = shotsKnown && shots >= 0 ? shots.ToString(CultureInfo.InvariantCulture) : TimerRowView.PendingText;
        if (!elapsedKnown)
            return shotsKnown ? count + UnitSeparator + TimerRowView.PendingText : TimerRowView.PendingText;
        return count + UnitSeparator + FormatElapsed(elapsedSeconds);
    }

    public string UnitSeparator
    {
        get { return "x "; }
    }
    public static float Clamp(float value, float min, float max)
    {
        if (float.IsNaN(value))
            return min;
        if (value < min)
            return min;
        if (value > max)
            return max;
        return value;
    }

    public static float Window(float reloadSeconds)
    {
        return reloadSeconds > MinimumWindowSeconds ? reloadSeconds : MinimumWindowSeconds;
    }
}
