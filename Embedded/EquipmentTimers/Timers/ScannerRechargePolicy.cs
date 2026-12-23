using System;

namespace HawChow.EquipmentTimers.Timers;

// Pure validation for the native scanner clock after the game applies player modifiers.
public static class ScannerRechargePolicy
{
    public static bool TryEffectiveDuration(bool hasOwner, bool modifierRead, float baseDuration, float effectiveDuration, out float duration)
    {
        duration = 0f;
        if (!hasOwner || !modifierRead || !IsFinitePositive(baseDuration) || !IsFinitePositive(effectiveDuration))
            return false;
        duration = effectiveDuration;
        return true;
    }

    public static bool TryRemaining(float duration, float rechargeStartTime, float now, out float remaining)
    {
        remaining = 0f;
        if (!IsFinitePositive(duration) || !IsFinite(rechargeStartTime) || rechargeStartTime < 0f
            || !IsFinite(now) || now < 0f || rechargeStartTime > now)
            return false;
        float value = rechargeStartTime + duration - now;
        if (!IsFinite(value))
            return false;
        remaining = value;
        return true;
    }

    private static bool IsFinitePositive(float value)
    {
        return IsFinite(value) && value > 0f;
    }

    private static bool IsFinite(float value)
    {
        return !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
