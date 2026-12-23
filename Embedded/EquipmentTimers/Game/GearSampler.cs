using System;
using System.Collections.Generic;
using Gear;
using HawChow.EquipmentTimers.Timers;
using Player;
using SNetwork;

namespace HawChow.EquipmentTimers.Game;

// Reads the verified interop surface of the local player's gear and turns it into a TimerSample.
// Nothing is written back into the game: every member touched here is a getter, so reload speed,
// charge speed, damage and scan cooldown stay exactly as vanilla. No native action is invoked except
// GlueGun.GetShotCount(), which is a pure function of its argument plus read-only ammo fields.
internal static class GearSampler
{
    // Which clock, if any, this item exposes. Type tests come before the generic reload check so a
    // tool that happens to have a clip count is still treated as a tool, and GlueGun - a Weapon with a
    // clip - is never mistaken for a plain primary/secondary reload.
    public static TimerKind KindOf(ItemEquippable item)
    {
        if (item == null)
            return TimerKind.None;
        if (item.TryCast<EnemyScanner>() != null)
            return TimerKind.ScannerRecharge;
        if (item.TryCast<MeleeWeaponFirstPerson>() != null)
            return TimerKind.MeleeCharge;
        if (item.TryCast<GlueGun>() != null)
            return TimerKind.GlueGunCharge;

        // The sentry tool is an ItemEquippable that also reports a non-zero clip, so without this it falls
        // through to the generic Reload branch and draws READY / RELOAD / a reload countdown on the left of
        // its native name. It has no timer this mod can honestly show: it does not reload on a clock, and its
        // own ammo read-out was removed in 1.1.9. Measured on the native class (SentryGunFirstPerson owns
        // `bullets` / `OnBulletsUpdate` / `Ammo`), so this is a type test, never a name or clip heuristic.
        if (item.TryCast<SentryGunFirstPerson>() != null)
            return TimerKind.None;

        // The trip-mine deployer has the same shape as the sentry tool: it is an ItemEquippable that overrides
        // GetCurrentClip with its own remaining mines and inherits a non-zero ClipSize, so without this it falls
        // into the generic Reload branch and draws READY / RELOAD / a reload countdown on the left of its native
        // name. Deploying a mine is not a reload on a clock, so there is no timer this mod can honestly show.
        // Measured on the native class (MineDeployerFirstPerson owns PlaceMine / GetCurrentClip /
        // m_mineIdToSpawn); a type test, never a name or clip-count guess.
        if (item.TryCast<MineDeployerFirstPerson>() != null)
            return TimerKind.None;

        int maxClip;
        try
        {
            maxClip = item.GetMaxClip();
        }
        catch
        {
            maxClip = 0;
        }

        if (maxClip > 0)
            return TimerKind.Reload;

        int clipSize;
        try
        {
            clipSize = item.ClipSize;
        }
        catch
        {
            clipSize = 0;
        }

        return clipSize > 0 ? TimerKind.Reload : TimerKind.None;
    }

    internal static bool CanReadMelee(PlayerAgent player, ItemEquippable item)
    {
        if (player == null || item == null) return false;
        try
        {
            var locomotion = player.Locomotion;
            bool canAct = player.Alive && locomotion != null
                && locomotion.m_currentStateEnum != PlayerLocomotion.PLOC_State.Downed;
            var held = player.FPItemHolder?.WieldedItem;
            return NativeRules.CanReadMelee(canAct, item.IsEnabled && item.m_isWielded,
                item.Pointer, held == null ? IntPtr.Zero : held.Pointer);
        }
        catch
        {
            return false;
        }
    }

    public static bool SampleMelee(ItemEquippable item, float now, out TimerSample sample)
    {
        sample = new TimerSample { Kind = TimerKind.MeleeCharge, Now = now };
        var melee = item == null ? null : item.TryCast<MeleeWeaponFirstPerson>();
        if (melee == null)
            return false;

        // If the native state is unreadable during a transition, do not infer a charge session.
        MWS_Base state;
        MWS_ChargeUp charge;
        try
        {
            state = melee.CurrentState;
            charge = state == null ? null : state.TryCast<MWS_ChargeUp>();
        }
        catch
        {
            sample.InChargeState = false;
            sample.Active = false;
            return true;
        }
        if (charge == null)
        {
            // Idle or attacking: no charge session exists, and no completion may be invented. The
            // controller drops the row outright on this frame.
            sample.InChargeState = false;
            sample.Active = false;
            return true;
        }

        float max = charge.m_maxDamageTime;
        float elapsed = charge.m_elapsed;
        bool nativeDone = charge.m_chargeUpDone;

        sample.InChargeState = true;
        sample.Done = NativeRules.IsChargeComplete(nativeDone, elapsed, max);
        sample.MeleeReleaseWarning = charge.m_releaseWarning;
        sample.Active = elapsed > 0f && !sample.Done;
        sample.Remaining = max > 0f && elapsed <= max ? max - elapsed : 0f;
        if (float.IsNaN(sample.Remaining) || float.IsInfinity(sample.Remaining))
            sample.Remaining = 0f;
        return true;
    }

    public static bool SampleReload(ItemEquippable item, ReloadClock clock, float now, PlayerAgent player, out TimerSample sample)
    {
        sample = new TimerSample { Kind = TimerKind.Reload, Now = now };
        if (item == null || clock == null)
            return false;

        bool reloading = item.IsReloading;
        int clip = item.GetCurrentClip();
        float reloadTime = item.ReloadTime;
        bool active = clock.Tick(now, reloading, reloadTime, clip, out float remaining);

        sample.Active = active;
        sample.Clip = clip;
        sample.ClipFull = item.ClipIsFull();
        sample.Remaining = remaining;
        // The '~' the HUD shows for a shell-by-shell estimate comes straight from the clock.
        sample.Approximate = clock.Estimated;

        // The magazine state (green READY vs yellow/red RELOAD) may only be claimed when both halves of
        // the native pair were read this frame.
        int maxClip = 0;
        bool clipKnown = false;
        try
        {
            maxClip = item.GetMaxClip();
            clipKnown = maxClip > 0;
        }
        catch
        {
            maxClip = 0;
            clipKnown = false;
        }

        sample.MaxClip = maxClip;
        sample.ClipKnown = clipKnown;

        // GetClassAmmoInPackAbs is hard-wired to the tool pool, even on a weapon.
        // A missing reserve reading cannot be used as proof of exhaustion.
        try
        {
            InventorySlot slot = item.ItemDataBlock?.inventorySlot ?? InventorySlot.None;
            InventorySlotAmmo ammo = ReadLocalAmmoPool(player, slot);
            sample.Reserve = ammo == null ? 0 : ammo.BulletsInPack;
            sample.ReserveKnown = ammo != null && sample.Reserve >= 0;
        }
        catch
        {
            sample.ReserveKnown = false;
        }

        return true;
    }

    private static InventorySlotAmmo ReadLocalAmmoPool(PlayerAgent player, InventorySlot slot)
    {
        if (player == null || (slot != InventorySlot.GearStandard && slot != InventorySlot.GearSpecial && slot != InventorySlot.GearClass))
            return null;
        SNet_Player owner = player.Owner;
        if (owner == null || !PlayerBackpackManager.TryGetBackpack(owner, out PlayerBackpack backpack)
            || backpack == null || !backpack.IsLocal)
            return null;
        InventorySlotAmmo ammo = backpack.AmmoStorage?.GetInventorySlotAmmo(slot);
        return ammo != null && ammo.Slot == slot ? ammo : null;
    }

    public static bool SampleScanner(ItemEquippable item, PlayerAgent playerAgent, float now, out TimerSample sample)
    {
        sample = new TimerSample { Kind = TimerKind.ScannerRecharge, Now = now };
        EnemyScanner scanner;
        try
        {
            scanner = item == null ? null : item.TryCast<EnemyScanner>();
        }
        catch
        {
            // A transient wrapper/cast failure is unknown state, not a native idle edge.
            return true;
        }
        if (scanner == null)
            return true;

        bool recharging;
        try
        {
            recharging = scanner.m_recharging;
            sample.ScannerStateKnown = true;
        }
        catch
        {
            // Preserve tracker state until the native flag can be read again.
            return true;
        }
        sample.Active = recharging;
        if (!recharging)
            return true;

        float baseDuration;
        float start;
        try
        {
            baseDuration = scanner.m_rechargeDuration;
            start = scanner.m_rechargeStartTime;
        }
        catch
        {
            // Keep observing m_recharging, but leave the duration unknown (neutral -- in the HUD).
            return true;
        }

        sample.ScannerBaseDuration = baseDuration;
        bool hasOwner = false;
        try
        {
            hasOwner = playerAgent != null && playerAgent.Owner != null;
        }
        catch
        {
            hasOwner = false;
        }

        bool modifierRead = false;
        float effectiveDuration = 0f;
        if (hasOwner)
        {
            try
            {
                effectiveDuration = AgentModifierManager.ApplyModifier(
                    playerAgent, AgentModifier.ScannerRechargeSpeed, baseDuration);
                modifierRead = true;
            }
            catch
            {
                modifierRead = false;
            }
        }

        sample.ScannerEffectiveDuration = effectiveDuration;
        sample.ScannerModifierKnown = modifierRead;
        if (!ScannerRechargePolicy.TryEffectiveDuration(
                hasOwner, modifierRead, baseDuration, effectiveDuration, out float validatedDuration))
            return true;
        if (!ScannerRechargePolicy.TryRemaining(validatedDuration, start, now, out float remaining))
            return true;

        sample.ScannerStartTime = start;
        sample.ScannerStartTimeKnown = true;
        sample.Remaining = remaining;
        sample.RemainingKnown = true;
        return true;
    }

    // GlueGun: the row exists only while the native charge state really runs
    // (m_fireButtonDown && !m_reCharging && !m_firing && m_pressure > 0). The shot count is the native
    // GetShotCount() answer for this frame's normalized pressure - never a re-implementation of the
    // formula - and the clock counts the charge time that has already passed.
    public static bool SampleGlueGun(ItemEquippable item, float now, out TimerSample sample)
    {
        sample = new TimerSample { Kind = TimerKind.GlueGunCharge, Now = now };
        var gun = item == null ? null : item.TryCast<GlueGun>();
        if (gun == null)
            return false;

        float pressure = gun.m_pressure;
        sample.Active = NativeRules.IsChargeInput(gun.m_fireButtonDown, gun.m_reCharging, gun.m_firing, pressure);
        if (!sample.Active)
        {
            // Released, cooling down or already firing: nothing to show, and no idle READY either.
            return true;
        }

        sample.ChargeElapsedKnown = NativeRules.TryElapsedCharge(pressure, gun.TimeToMaxpressure, out float elapsed);
        sample.ChargeElapsed = sample.ChargeElapsedKnown ? elapsed : 0f;

        float progressToFire = gun.m_pressureProgressToFire;
        if (!NativeRules.TryNormalizedChargePressure(pressure, progressToFire, out float normalized))
        {
            // Degenerate threshold / non-finite pressure: the count is unknown, not zero.
            sample.Shots = 0;
            sample.ShotsKnown = false;
            return true;
        }

        if (!NativeRules.IsFireThresholdPassed(pressure, progressToFire))
        {
            // Below m_pressureProgressToFire the weapon cannot fire yet, so the burst size is 0 by
            // definition; calling the native method with a made-up pressure would invent a number.
            sample.Shots = 0;
            sample.ShotsKnown = true;
            return true;
        }

        try
        {
            // Exact native answer: it also clamps by the class ammo still in the pack.
            sample.Shots = gun.GetShotCount(normalized);
            sample.ShotsKnown = true;
        }
        catch
        {
            // Owner null (the native method dereferences Item.Owner) or any interop refusal: unknown.
            sample.Shots = 0;
            sample.ShotsKnown = false;
        }

        return true;
    }

    public static TimerSample Sample(TimerKind kind, ItemEquippable item, ReloadClock clock, float now, PlayerAgent playerAgent = null)
    {
        bool ok;
        TimerSample sample;
        switch (kind)
        {
            case TimerKind.MeleeCharge:
                ok = SampleMelee(item, now, out sample);
                break;
            case TimerKind.Reload:
                ok = SampleReload(item, clock, now, playerAgent, out sample);
                break;
            case TimerKind.ScannerRecharge:
                ok = SampleScanner(item, playerAgent, now, out sample);
                break;
            case TimerKind.GlueGunCharge:
                ok = SampleGlueGun(item, now, out sample);
                break;
            default:
                sample = new TimerSample { Kind = TimerKind.None, Now = now };
                ok = false;
                break;
        }

        if (!ok)
            sample.Cancelled = true;
        return sample;
    }
}
