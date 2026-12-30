using System;
using System.Collections.Generic;
using System.Threading;
using GameData;
using Gear;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Player;

namespace HawCore;

// Runtime data source for the shared combo window. Tick reads the active rundown's offered
// primary/secondary weapon pool on the native loadout offer path:
//   RundownManager.ActiveRundownKey/ActiveExpeditionUniqueKey -> GearManager.GetAllGearForSlot(slot)
//   -> GearIDRange components -> GearCategoryDataBlock -> ItemDataBlock -> GearBuilder.GetArchetypeID
//   -> active ArchetypeDataBlock.DefaultReloadTime.
// MOD-rewritten active datablocks and projected offer lists are read as-is; no weapon id, map value
// or KillFeed/WeaponStatCard dependency is embedded. EWC ReloadMod is a TriggerStack property that
// expires after Duration (EWC 4.15.9 TriggerMod.cs), so triggered multipliers (e.g. 1.5x on Kill)
// are never treated as the steady full-reload baseline.
//
// Cost model: each Tick only compares the two scope keys (no string allocation). Every
// CheckIntervalSeconds a fast check re-resolves the cached gear ids through the active datablocks
// so same-id MOD rewrites apply within 250ms; the costly offered-list scan (GearManager) runs only
// on scope change, when the fast check sees a datablock change, or once per PoolRefreshSeconds.
// A slot whose offer list is transiently null/throwing keeps its cached entries, so a partial read
// cannot drop the slower weapon and shrink a known window; a legitimately single-column pool has
// no cached entries for the missing slot and still raises/lowers normally.
public static partial class CombatComboTiming
{
    private const float CheckIntervalSeconds = 0.25f;
    private const float PoolRefreshSeconds = 5f;

    private struct PoolEntry
    {
        public InventorySlot Slot;
        public uint CategoryId;
        public uint FireMode;
        public double Reload;
    }

    private static string? _rundown;
    private static string? _expedition;
    private static bool _hasScope;
    private static bool _hasKnownWindow;
    private static int _knownWindowMs = MinimumWindowMs;
    private static float _nextCheckAt = float.NegativeInfinity;
    private static float _nextPoolAt = float.NegativeInfinity;
    private static float _lastTickAt = float.NegativeInfinity;
    private static PoolEntry[] _pool = Array.Empty<PoolEntry>();
    private static int _poolCount;

    // Call from the Unity main thread (wired by the core service).
    internal static void Tick(float now)
    {
        string? rundown = null, expedition = null;
        try { rundown = RundownManager.ActiveRundownKey; } catch { }
        try { expedition = RundownManager.ActiveExpeditionUniqueKey; } catch { }
        bool scopeChanged = !_hasScope
            || !string.Equals(rundown, _rundown, StringComparison.Ordinal)
            || !string.Equals(expedition, _expedition, StringComparison.Ordinal);
        if (scopeChanged)
        {
            _rundown = rundown;
            _expedition = expedition;
            _hasScope = true;
            _hasKnownWindow = false;
            _knownWindowMs = MinimumWindowMs;
            _pool = Array.Empty<PoolEntry>();
            _poolCount = 0;
            Volatile.Write(ref _windowMs, MinimumWindowMs);
            _nextCheckAt = float.NegativeInfinity;
            _nextPoolAt = float.NegativeInfinity;
        }
        if (string.IsNullOrEmpty(rundown) && string.IsNullOrEmpty(expedition)) return;
        bool clockWentBack = float.IsFinite(now) && float.IsFinite(_lastTickAt) && now < _lastTickAt;
        if (float.IsFinite(now)) _lastTickAt = now;
        bool forced = clockWentBack || !float.IsFinite(now);
        if (!forced && now < _nextCheckAt && now < _nextPoolAt) return;
        if (forced)
        {
            _nextCheckAt = float.IsFinite(now) ? now + CheckIntervalSeconds : float.NegativeInfinity;
            _nextPoolAt = float.IsFinite(now) ? now + PoolRefreshSeconds : float.NegativeInfinity;
            RescanPool();
            return;
        }
        if (now >= _nextPoolAt)
        {
            _nextCheckAt = now + CheckIntervalSeconds;
            _nextPoolAt = now + PoolRefreshSeconds;
            RescanPool();
            return;
        }
        _nextCheckAt = now + CheckIntervalSeconds;
        if (!KnownPoolChanged()) return;
        _nextPoolAt = now + PoolRefreshSeconds;
        RescanPool();
    }

    static partial void ResetTimingState()
    {
        _rundown = null;
        _expedition = null;
        _hasScope = false;
        _hasKnownWindow = false;
        _knownWindowMs = MinimumWindowMs;
        _nextCheckAt = float.NegativeInfinity;
        _nextPoolAt = float.NegativeInfinity;
        _lastTickAt = float.NegativeInfinity;
        _pool = Array.Empty<PoolEntry>();
        _poolCount = 0;
    }

    // Fast path: re-resolve the cached gear ids against the live datablocks (no GearManager call).
    private static bool KnownPoolChanged()
    {
        for (int i = 0; i < _poolCount; i++)
        {
            PoolEntry entry = _pool[i];
            if (!TryReadReloadFrom(entry.CategoryId, entry.FireMode, entry.Slot, out double reload)) return true;
            if (reload != entry.Reload) return true;
        }
        return false;
    }

    // Slow path: read the offered primary/secondary gear lists. A slot that throws or returns null
    // keeps its previously cached entries, so a transient failure cannot erase the slower weapon.
    private static void RescanPool()
    {
        var next = new List<PoolEntry>(_poolCount);
        bool hasValue = false;
        double max = 0d;
        for (int index = 0; index < 2; index++)
        {
            InventorySlot slot = index == 0 ? InventorySlot.GearStandard : InventorySlot.GearSpecial;
            Il2CppReferenceArray<GearIDRange>? offered = null;
            try { offered = GearManager.GetAllGearForSlot(slot); } catch { offered = null; }
            if (offered != null)
            {
                int length = offered.Length;
                for (int i = 0; i < length; i++)
                {
                    if (!TryReadGear(slot, offered[i], out uint categoryId, out uint fireMode, out double reload)) continue;
                    next.Add(new PoolEntry { Slot = slot, CategoryId = categoryId, FireMode = fireMode, Reload = reload });
                    if (!hasValue || reload > max) max = reload;
                    hasValue = true;
                }
                continue;
            }
            for (int i = 0; i < _poolCount; i++)
            {
                PoolEntry cached = _pool[i];
                if (cached.Slot != slot) continue;
                if (!TryReadReloadFrom(cached.CategoryId, cached.FireMode, slot, out double reload)) continue;
                next.Add(new PoolEntry { Slot = slot, CategoryId = cached.CategoryId, FireMode = cached.FireMode, Reload = reload });
                if (!hasValue || reload > max) max = reload;
                hasValue = true;
            }
        }
        _pool = next.Count == 0 ? Array.Empty<PoolEntry>() : next.ToArray();
        _poolCount = _pool.Length;
        if (!hasValue)
        {
            // No valid read now: keep this same pool's known value; a new scope was reset above.
            Volatile.Write(ref _windowMs, _hasKnownWindow ? _knownWindowMs : MinimumWindowMs);
            return;
        }
        int window = Resolve(max);
        _knownWindowMs = window;
        _hasKnownWindow = true;
        Volatile.Write(ref _windowMs, window);
    }

    private static bool TryReadGear(InventorySlot slot, GearIDRange? gear, out uint categoryId, out uint fireMode, out double reload)
    {
        categoryId = 0u;
        fireMode = 0u;
        reload = 0d;
        if (gear == null) return false;
        try
        {
            categoryId = gear.GetCompID(eGearComponent.Category);
            fireMode = gear.GetCompID(eGearComponent.FireMode);
        }
        catch { return false; }
        return TryReadReloadFrom(categoryId, fireMode, slot, out reload);
    }

    private static bool TryReadReloadFrom(uint categoryId, uint fireMode, InventorySlot slot, out double reload)
    {
        reload = 0d;
        if (categoryId == 0u) return false;
        try
        {
            GearCategoryDataBlock? category = GameDataBlockBase<GearCategoryDataBlock>.GetBlock(categoryId);
            if (category == null) return false;
            ItemDataBlock? item = GameDataBlockBase<ItemDataBlock>.GetBlock(category.BaseItem);
            if (item == null || (int)item.inventorySlot != (int)slot) return false;
            eWeaponFireMode mode = (eWeaponFireMode)fireMode;
            mode = mode switch
            {
                eWeaponFireMode.SentryGunSemi => eWeaponFireMode.Semi,
                eWeaponFireMode.SentryGunAuto => eWeaponFireMode.Auto,
                eWeaponFireMode.SentryGunBurst => eWeaponFireMode.Burst,
                eWeaponFireMode.SentryGunShotgunSemi => eWeaponFireMode.Semi,
                _ => mode
            };
            if (mode is not (eWeaponFireMode.Semi or eWeaponFireMode.Burst or eWeaponFireMode.Auto or eWeaponFireMode.SemiBurst))
                return false;
            uint archetypeId = GearBuilder.GetArchetypeID(category, mode);
            if (archetypeId == 0u) return false;
            ArchetypeDataBlock? archetype = GameDataBlockBase<ArchetypeDataBlock>.GetBlock(archetypeId);
            if (archetype == null) return false;
            float seconds = archetype.DefaultReloadTime;
            if (!float.IsFinite(seconds) || seconds <= 0f) return false;
            reload = seconds;
            return true;
        }
        catch { return false; }
    }
}
