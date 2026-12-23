using System;

namespace HawChow.EquipmentTimers.Timers;

// Pure translation rules from native readings to "this action really finished".
//
// The point of keeping them here is that the exact rule the game adapter uses is the rule the
// head-less tests execute; a test can never pass against a rule the mod does not run.
public static class NativeRules
{
    private const float MinimumWindow = 0.05f;

    internal static bool CanReadMelee(bool canAct, bool enabledAndWielded, IntPtr item, IntPtr held) =>
        canAct && enabledAndWielded && item != IntPtr.Zero && item == held;

    // Melee: the explicit m_chargeUpDone flag wins; a live m_elapsed that has reached
    // m_maxDamageTime is the same native evidence (the charge state itself reports both), which
    // covers the frame where the state flips right after the charge completes. Nothing outside the
    // charge state can ever produce a completion.
    public static bool IsChargeComplete(bool nativeDone, float elapsed, float maxDamageTime)
    {
        if (nativeDone)
            return true;
        if (!(maxDamageTime > MinimumWindow))
            return false;
        if (!(elapsed > 0f))
            return false;
        return elapsed >= maxDamageTime - 1e-4f;
    }

    // Reload: a session that ended is only a completed reload when
    //   * the magazine is full (ClipIsFull), or
    //   * the clip grew during this session AND the reserve that was non-empty when the session
    //     started is provably empty now (natural exhaustion of the reserve).
    // An interrupt (firing mid-reload) grows the clip but leaves reserve ammo, so it stays silent.
    // An unreadable reserve can never be claimed as exhaustion.
    public static bool IsReloadComplete(bool clipFull, bool clipGrew, bool reserveKnownAtStart, int reserveAtStart, bool reserveKnownNow, int reserveNow)
    {
        if (clipFull)
            return true;
        if (!clipGrew)
            return false;
        if (!reserveKnownAtStart || !reserveKnownNow)
            return false;
        if (reserveAtStart <= 0)
            return false;
        return reserveNow <= 0;
    }

    // Scanner: native idle is authoritative; a validated effective clock reaching zero is also a
    // terminal edge because some builds leave m_recharging set until the scanner is equipped again.
    public static bool IsScannerComplete(bool rechargingNow, bool remainingKnown, float remaining)
    {
        if (!rechargingNow)
            return true;
        if (!remainingKnown || float.IsNaN(remaining) || float.IsInfinity(remaining))
            return false;
        return remaining <= 0f;
    }


    // ---------------------------------------------------------------- GlueGun pressure

    // The native charge state (Updatepressure 0x139B36C..0x139B395): trigger held, not cooling down,
    // not mid-burst, and pressure already accumulated. Read-only; nothing here fires anything.
    public static bool IsChargeInput(bool fireButtonDown, bool reCharging, bool firing, float pressure)
    {
        if (firing || reCharging || !fireButtonDown)
            return false;
        if (float.IsNaN(pressure) || float.IsInfinity(pressure))
            return false;
        return pressure > 0f;
    }

    // The normalized pressure the native FireBurst/GetShotCount call receives:
    //   (m_pressure - m_pressureProgressToFire) / (1 - m_pressureProgressToFire)
    // False when the denominator is degenerate (progressToFire >= 1) or any input is unusable: the
    // caller then reports "shots unknown" instead of inventing a number.
    public static bool TryNormalizedChargePressure(float pressure, float progressToFire, out float normalized)
    {
        normalized = 0f;
        if (float.IsNaN(pressure) || float.IsInfinity(pressure))
            return false;
        if (float.IsNaN(progressToFire) || float.IsInfinity(progressToFire))
            return false;
        float threshold = progressToFire < 0f ? 0f : progressToFire;
        float denominator = 1f - threshold;
        if (!(denominator > 1e-4f))
            return false;
        float value = (pressure - threshold) / denominator;
        if (float.IsNaN(value) || float.IsInfinity(value))
            return false;
        normalized = value < 0f ? 0f : (value > 1f ? 1f : value);
        return true;
    }

    // Below m_pressureProgressToFire the weapon cannot fire yet, so the magazine contribution is 0.
    public static bool IsFireThresholdPassed(float pressure, float progressToFire)
    {
        if (float.IsNaN(pressure) || float.IsInfinity(pressure))
            return false;
        if (float.IsNaN(progressToFire) || float.IsInfinity(progressToFire))
            return false;
        return pressure > progressToFire;
    }

    // Forward-counted charge time: m_pressure * TimeToMaxpressure. Never a remaining time, never
    // negative, and never NaN/Inf - an unusable measurement is reported as unknown.
    public static bool TryElapsedCharge(float pressure, float timeToMaxPressure, out float elapsed)
    {
        elapsed = 0f;
        if (float.IsNaN(pressure) || float.IsInfinity(pressure))
            return false;
        if (float.IsNaN(timeToMaxPressure) || float.IsInfinity(timeToMaxPressure))
            return false;
        if (!(timeToMaxPressure > 0f))
            return false;
        float clamped = pressure < 0f ? 0f : (pressure > 1f ? 1f : pressure);
        float value = clamped * timeToMaxPressure;
        if (float.IsNaN(value) || float.IsInfinity(value))
            return false;
        elapsed = value;
        return true;
    }
    // A ready cue is only meaningful for a real event id and an enabled switch.
    public static bool ShouldPostReadyCue(bool enabled, uint eventId)
    {
        return enabled && eventId != 0u;
    }
}
