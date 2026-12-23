using System.Collections.Generic;
using System;

namespace HawCore.Ammo;

/// <summary>
/// One weapon-ammo slot as read before the native give runs. <see cref="Missing"/> models
/// a slot without an equipped bullet weapon; it never contributes a missing-clip delta or
/// a surplus flag, matching Hikaria's TryGetBackpackItem guard.
/// </summary>
public readonly struct AmmoSlotState
{
    public AmmoSlotState(bool hasWeapon, float ammoMaxCap, float ammoInPack, int clipSize, int clip, float costOfBullet)
    {
        HasWeapon = hasWeapon;
        AmmoMaxCap = ammoMaxCap;
        AmmoInPack = ammoInPack;
        ClipSize = clipSize;
        Clip = clip;
        CostOfBullet = costOfBullet;
    }

    public bool HasWeapon { get; }
    public float AmmoMaxCap { get; }
    public float AmmoInPack { get; }
    public int ClipSize { get; }
    public int Clip { get; }
    public float CostOfBullet { get; }

    public static AmmoSlotState Missing => new AmmoSlotState(false, 0f, 0f, 0, 0, 0f);
}

/// <summary>
/// Inputs of the original Hikaria ReceiveAmmoGiveFix formula. Pool caps are the
/// PlayerDataBlock Ammo*ResourcePackMaxCap values used to convert relative shares.
/// </summary>
public readonly struct AmmoBalanceInput
{
    public AmmoBalanceInput(
        float StandardPoolMaxCap,
        float SpecialPoolMaxCap,
        float StandardRel,
        float SpecialRel,
        float ClassRel,
        AmmoSlotState Standard,
        AmmoSlotState Special)
    {
        this.StandardPoolMaxCap = StandardPoolMaxCap;
        this.SpecialPoolMaxCap = SpecialPoolMaxCap;
        this.StandardRel = StandardRel;
        this.SpecialRel = SpecialRel;
        this.ClassRel = ClassRel;
        this.Standard = Standard;
        this.Special = Special;
    }

    public float StandardPoolMaxCap { get; }
    public float SpecialPoolMaxCap { get; }
    public float StandardRel { get; }
    public float SpecialRel { get; }
    public float ClassRel { get; }
    public AmmoSlotState Standard { get; }
    public AmmoSlotState Special { get; }
}

/// <summary>
/// Result of the Hikaria formula. Max-cap deltas are applied temporarily around the native
/// ReceiveAmmoGive body by the runtime; this value object only describes the calculation.
/// </summary>
public readonly struct AmmoBalanceResult
{
    public AmmoBalanceResult(
        float standardRel,
        float specialRel,
        float classRel,
        float standardMaxCapDelta,
        float specialMaxCapDelta,
        float standardSurplus,
        float specialSurplus,
        bool changed)
    {
        StandardRel = standardRel;
        SpecialRel = specialRel;
        ClassRel = classRel;
        StandardMaxCapDelta = standardMaxCapDelta;
        SpecialMaxCapDelta = specialMaxCapDelta;
        StandardSurplus = standardSurplus;
        SpecialSurplus = specialSurplus;
        Changed = changed;
    }

    public float StandardRel { get; }
    public float SpecialRel { get; }
    public float ClassRel { get; }
    public float StandardMaxCapDelta { get; }
    public float SpecialMaxCapDelta { get; }
    public float StandardSurplus { get; }
    public float SpecialSurplus { get; }
    public bool Changed { get; }
}

/// <summary>
/// Snapshot of Fusion's LEGACY ResourceStation AmmoStation inputs before it clips
/// SupplyEfficiency against SupplyUplimit. RelBefore values are StandardAmmo.RelInPack and
/// SpecialAmmo.RelInPack read when AmmoStation.Replenish starts.
/// </summary>
public readonly struct StationSupplyContext
{
    public StationSupplyContext(
        float StandardEfficiency,
        float SpecialEfficiency,
        float StandardUplimit,
        float SpecialUplimit,
        float StandardRelBefore,
        float SpecialRelBefore)
    {
        this.StandardEfficiency = StandardEfficiency;
        this.SpecialEfficiency = SpecialEfficiency;
        this.StandardUplimit = StandardUplimit;
        this.SpecialUplimit = SpecialUplimit;
        this.StandardRelBefore = StandardRelBefore;
        this.SpecialRelBefore = SpecialRelBefore;
    }
    public float StandardEfficiency { get; }
    public float SpecialEfficiency { get; }
    public float StandardUplimit { get; }
    public float SpecialUplimit { get; }
    public float StandardRelBefore { get; }
    public float SpecialRelBefore { get; }
}

public readonly struct StationShareResult
{
    public StationShareResult(
        float standardRel,
        float specialRel,
        float standardTransferred,
        float specialTransferred,
        bool changed)
    {
        StandardRel = standardRel;
        SpecialRel = specialRel;
        StandardTransferred = standardTransferred;
        SpecialTransferred = specialTransferred;
        Changed = changed;
    }

    public float StandardRel { get; }
    public float SpecialRel { get; }
    public float StandardTransferred { get; }
    public float SpecialTransferred { get; }
    public bool Changed { get; }
}

public static class AmmoBalancePolicy
{
    /// <summary>
    /// Reproduces Hikaria.Core 1.0.x ReceiveAmmoGiveFix exactly:
    /// D_s = (ClipSize_s - Clip_s) * CostOfBullet_s;
    /// S_s = Rel_s * P_s + AmmoInPack_s - (AmmoMaxCap_s + D_s);
    /// only when exactly one side has S_s &gt; 0 does that surplus move to the other side.
    /// The original divides by the source pool cap (P_std for S_std, P_sp for S_sp),
    /// even though the value is written to the other pool's relative field; keep that
    /// behaviour for compatibility and test it explicitly. ClassRel is never modified.
    /// Invalid/non-finite inputs are a no-op instead of poisoning the native call.
    /// </summary>
    public static AmmoBalanceResult Evaluate(in AmmoBalanceInput input)
    {
        var unchanged = new AmmoBalanceResult(
            input.StandardRel,
            input.SpecialRel,
            input.ClassRel,
            0f,
            0f,
            0f,
            0f,
            changed: false);

        if (!IsFinite(input.StandardPoolMaxCap) || !IsFinite(input.SpecialPoolMaxCap) ||
            !IsFinite(input.StandardRel) || !IsFinite(input.SpecialRel) || !IsFinite(input.ClassRel))
        {
            return unchanged;
        }

        if (!TryMissingClipCost(input.Standard, out var standardCost) ||
            !TryMissingClipCost(input.Special, out var specialCost))
        {
            return unchanged;
        }

        var standardSurplus = 0f;
        var specialSurplus = 0f;
        var standardFlag = false;
        var specialFlag = false;

        if (input.Standard.HasWeapon)
        {
            standardSurplus = input.StandardRel * input.StandardPoolMaxCap + input.Standard.AmmoInPack -
                              (input.Standard.AmmoMaxCap + standardCost);
            if (!IsFinite(standardSurplus))
            {
                return unchanged;
            }

            standardFlag = standardSurplus > 0f;
        }

        if (input.Special.HasWeapon)
        {
            specialSurplus = input.SpecialRel * input.SpecialPoolMaxCap + input.Special.AmmoInPack -
                             (input.Special.AmmoMaxCap + specialCost);
            if (!IsFinite(specialSurplus))
            {
                return unchanged;
            }

            specialFlag = specialSurplus > 0f;
        }

        var standardRel = input.StandardRel;
        var specialRel = input.SpecialRel;

        if (standardFlag && !specialFlag && input.StandardPoolMaxCap > 0f)
        {
            var moved = standardSurplus / input.StandardPoolMaxCap;
            if (IsFinite(moved))
            {
                specialRel += moved;
                if (!IsFinite(specialRel))
                {
                    return unchanged;
                }
            }
        }
        else if (!standardFlag && specialFlag && input.SpecialPoolMaxCap > 0f)
        {
            var moved = specialSurplus / input.SpecialPoolMaxCap;
            if (IsFinite(moved))
            {
                standardRel += moved;
                if (!IsFinite(standardRel))
                {
                    return unchanged;
                }
            }
        }

        var changed = standardRel != input.StandardRel || specialRel != input.SpecialRel;
        return new AmmoBalanceResult(
            standardRel,
            specialRel,
            input.ClassRel,
            input.Standard.HasWeapon ? standardCost : 0f,
            input.Special.HasWeapon ? specialCost : 0f,
            standardSurplus,
            specialSurplus,
            changed);
    }

    /// <summary>
    /// Fusion AmmoStation clips each pool's SupplyEfficiency with SupplyUplimit before
    /// calling PlayerAgent.GiveAmmoRel(null, relStd, relSp, 0). A clipped part would be
    /// lost. This function moves that clipped efficiency to the other pool, capped by the
    /// other pool's remaining map uplimit room after its own observed share. It keeps the
    /// observed shares intact and reports the exact amounts moved.
    /// </summary>
    public static StationShareResult RescueStationEfficiency(
        StationSupplyContext? maybeContext,
        float observedStandardRel,
        float observedSpecialRel)
    {
        var unchanged = new StationShareResult(observedStandardRel, observedSpecialRel, 0f, 0f, false);
        if (!maybeContext.HasValue || !IsFinite(observedStandardRel) || !IsFinite(observedSpecialRel) ||
            observedStandardRel < 0f || observedSpecialRel < 0f)
        {
            return unchanged;
        }

        var c = maybeContext.Value;
        if (!IsFinite(c.StandardEfficiency) || !IsFinite(c.SpecialEfficiency) ||
            !IsFinite(c.StandardUplimit) || !IsFinite(c.SpecialUplimit) ||
            !IsFinite(c.StandardRelBefore) || !IsFinite(c.SpecialRelBefore))
        {
            return unchanged;
        }

        var efficiencyStandard = Math.Max(0f, c.StandardEfficiency);
        var efficiencySpecial = Math.Max(0f, c.SpecialEfficiency);

        // The station already gave observedStandardRel/observedSpecialRel. What it could
        // not give because of the per-pool uplimit is the difference to the intent.
        var clippedStandard = Math.Max(0f, efficiencyStandard - observedStandardRel);
        var clippedSpecial = Math.Max(0f, efficiencySpecial - observedSpecialRel);

        // Remaining room of the destination pool after its own observed share is applied.
        var roomStandardAfterOwn = Math.Max(0f, c.StandardUplimit - c.StandardRelBefore - observedStandardRel);
        var roomSpecialAfterOwn = Math.Max(0f, c.SpecialUplimit - c.SpecialRelBefore - observedSpecialRel);

        // Cross-transfer only. Each destination is distinct, so the two transfers cannot
        // double-fill one pool; if both pools are at their uplimit both rooms are zero.
        var movedStandardToSpecial = Math.Min(clippedStandard, roomSpecialAfterOwn);
        var movedSpecialToStandard = Math.Min(clippedSpecial, roomStandardAfterOwn);
        if (!IsFinite(movedStandardToSpecial) || !IsFinite(movedSpecialToStandard))
        {
            return unchanged;
        }

        var standardRel = observedStandardRel + movedSpecialToStandard;
        var specialRel = observedSpecialRel + movedStandardToSpecial;
        if (!IsFinite(standardRel) || !IsFinite(specialRel))
        {
            return unchanged;
        }

        return new StationShareResult(
            standardRel,
            specialRel,
            movedSpecialToStandard,
            movedStandardToSpecial,
            standardRel != observedStandardRel || specialRel != observedSpecialRel);
    }

    private static bool TryMissingClipCost(in AmmoSlotState state, out float cost)
    {
        cost = 0f;
        if (!state.HasWeapon)
        {
            return true;
        }

        if (!IsFinite(state.AmmoMaxCap) || !IsFinite(state.AmmoInPack) || !IsFinite(state.CostOfBullet))
        {
            return false;
        }

        cost = (state.ClipSize - state.Clip) * state.CostOfBullet;
        return IsFinite(cost);
    }

    private static bool IsFinite(float value)
    {
        return !float.IsNaN(value) && !float.IsInfinity(value);
    }
}

/// <summary>Re-entry gate: an inner ReceiveAmmoGive or GiveAmmoRel call never re-applies the same balance.</summary>
public sealed class AmmoCallGate
{
    private int depth;

    public int Depth => depth;

    public bool TryEnter()
    {
        if (depth != 0)
        {
            return false;
        }

        depth = 1;
        return true;
    }

    public void Exit()
    {
        if (depth > 0)
        {
            depth--;
        }
    }
}

/// <summary>
/// Journal for the temporary AmmoMaxCap writes. Entries are recorded before the write, so a
/// throw from the write itself or from the native body still restores every touched slot.
/// Restore is idempotent and continues to later entries if one callback throws.
/// </summary>
public sealed class AmmoRestorePlan
{
    private readonly List<(int Slot, float OriginalCap)> entries = new();

    public bool Restored { get; private set; }

    public int PendingCount => entries.Count;

    public void MarkWritten(int slot, float originalCap)
    {
        if (!Restored)
        {
            entries.Add((slot, originalCap));
        }
    }

    public void Restore(Action<int, float> apply)
    {
        if (Restored)
        {
            return;
        }

        Restored = true;
        foreach (var entry in entries)
        {
            try
            {
                apply(entry.Slot, entry.OriginalCap);
            }
            catch
            {
                // Continue restoring the other slot; callers log inside apply when needed.
            }
        }
    }
}

public static class AmmoCompatibility
{
    /// <summary>
    /// Identifies the original Hikaria patch by declaring type name, without a compile-time
    /// dependency on Hikaria. Both HawCore names and unrelated patch classes return false.
    /// </summary>
    public static bool IsHikariaReceiveAmmoFixTypeName(string? typeName)
    {
        if (string.IsNullOrEmpty(typeName))
        {
            return false;
        }

        var normalized = typeName!.Replace('+', '.');
        return normalized.StartsWith("Hikaria.Core.Features.Accessibility.ReceiveAmmoGiveFix", StringComparison.Ordinal) ||
               normalized.StartsWith("Hikaria.ReceiveAmmoGiveFix.Patches", StringComparison.Ordinal) ||
               normalized.StartsWith("Hikaria.ReceiveAmmoGiveFix.ReceiveAmmoGiveFix", StringComparison.Ordinal);
    }
}
