using System.Reflection;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using CellMenu;
using HarmonyLib;
using Player;
using SNetwork;
using UnityEngine;

namespace HawCore.HUDFix;

/// <summary>Presentation-only reconciliation for the local player's Tab map. All game state is read-only.</summary>
internal static class MapAmmoRepair
{
    internal const string HarmonyId = "HawCore.HUDFix.MapAmmo";
    internal const string LegacyGuid = "local.legacy.mapammofix";
    private static readonly InventorySlot[] EligibleSlots =
    {
        InventorySlot.GearStandard, InventorySlot.GearSpecial, InventorySlot.GearClass,
        InventorySlot.ResourcePack, InventorySlot.Consumable, InventorySlot.ConsumableHeavy,
    };
    private static readonly HashSet<(InventorySlot, MapAmmoAction)> Reported = new();
    private static Harmony? harmony;
    private static MethodInfo? target;
    private static ManualLogSource? logger;
    private static float lastSample = float.NegativeInfinity;
    private static bool duplicateReported, failureReported, disagreementReported;

    internal static bool Install(ManualLogSource? log)
    {
        if (harmony != null) return true;
        logger = log;
        lastSample = float.NegativeInfinity;
        duplicateReported = failureReported = disagreementReported = false;
        Reported.Clear();
        Harmony? candidate = null;
        try
        {
            var method = AccessTools.DeclaredMethod(typeof(CM_PageMap), nameof(CM_PageMap.Update), Type.EmptyTypes);
            if (method == null || method.ReturnType != typeof(void))
                return false;
            if (!NoLegacyConflict(method))
                return false;
            target = method;
            candidate = new Harmony(HarmonyId);
            var postfix = new HarmonyMethod(AccessTools.DeclaredMethod(typeof(MapAmmoRepair), nameof(AfterMapUpdate))) { priority = Priority.Last };
            candidate.Patch(method, postfix: postfix);
            harmony = candidate;
            return true;
        }
        catch (Exception error)
        {
            try { candidate?.UnpatchSelf(); } catch { }
            target = null;
            ReportFailure(error);
            return false;
        }
    }

    internal static void Uninstall()
    {
        var installed = harmony;
        harmony = null;
        target = null;
        try { installed?.UnpatchSelf(); } catch (Exception error) { ReportFailure(error); }
        lastSample = float.NegativeInfinity;
        Reported.Clear();
        logger = null;
    }

    private static bool NoLegacyConflict(MethodInfo method)
    {
        bool certain = false, plugin = false, patch = false;
        try
        {
            var plugins = IL2CPPChainloader.Instance?.Plugins;
            if (plugins != null)
            {
                plugin = plugins.ContainsKey(LegacyGuid);
                patch = Harmony.GetPatchInfo(method)?.Owners.Contains(LegacyGuid) == true;
                certain = true;
            }
        }
        catch (Exception error) { ReportFailure(error); }
        if (MapAmmoPolicy.CanRun(plugin, patch, certain)) return true;
        if (!duplicateReported)
        {
            duplicateReported = true;
            SafeLog(logger, false, "[HUD map ammo] suppressed: legacy plugin/patch present or coexistence could not be confirmed.");
        }
        return false;
    }

    private static void AfterMapUpdate(CM_PageMap __instance)
    {
        try
        {
            var method = target;
            if (method == null || __instance == null || !__instance.m_isActive) return;
            var now = Time.unscaledTime;
            if (!MapAmmoPolicy.ShouldSample(now, lastSample)) return;
            lastSample = now;
            // A plugin without a declared dependency may load after HawCore. Recheck before every sampled write.
            if (!NoLegacyConflict(method)) return;

            var player = SNet.LocalPlayer;
            var backpack = PlayerBackpackManager.LocalBackpack;
            var hud = GuiManager.PlayerLayer?.Inventory;
            if (player == null || backpack == null || hud == null) return;
            var panels = __instance.m_inventory;
            int index = player.PlayerSlotIndex();
            if (panels == null || index < 0 || index >= panels.Length) return;
            var map = panels[index];
            var ammo = backpack.AmmoStorage;
            if (map == null || ammo == null) return;
            // Preserve the distinction between a genuinely absent HUD owner and an invalidated wrapper.
            var hudOwner = hud.m_owner;
            bool hudOwnerAbsent = ReferenceEquals(hudOwner, null);
            nint hudOwnerPointer = hudOwnerAbsent ? IntPtr.Zero : hudOwner!.Pointer;
            if (!MapAmmoPolicy.CanUsePanels(new MapPanelEvidence(player.IsLocal, backpack.IsLocal, player.Pointer,
                    backpack.Owner?.Pointer ?? IntPtr.Zero, map.m_owner?.Pointer ?? IntPtr.Zero,
                    hudOwnerPointer, map.Pointer, hud.Pointer, hudOwnerAbsent))) return;

            var mapSlots = map.m_inventorySlots;
            var hudSlots = hud.m_inventorySlots;
            if (mapSlots == null || hudSlots == null) return;
            foreach (var slot in EligibleSlots)
            {
                try
                {
                    if (!mapSlots.TryGetValue(slot, out var destination) || !hudSlots.TryGetValue(slot, out var reference)
                        || destination == null || reference == null || destination.Pointer == IntPtr.Zero
                        || reference.Pointer == IntPtr.Zero || destination.Pointer == reference.Pointer) continue;
                    RepairSlot(slot, backpack, ammo, destination, reference);
                }
                catch (Exception error) { ReportFailure(error); }
            }
        }
        catch (Exception error) { ReportFailure(error); }
    }

    private static void RepairSlot(InventorySlot slot, PlayerBackpack backpack, PlayerAmmoStorage storage,
        PUI_InventoryItem destination, PUI_InventoryItem reference)
    {
        bool mapPresent = destination.CurrentState != ePUI_InventortyItemState.Empty;
        bool hudPresent = reference.CurrentState != ePUI_InventortyItemState.Empty;
        bool showsRelative = destination.ShowAmmoTotalRel;
        bool infinite = destination.ShowAmmoInfinite || reference.ShowAmmoInfinite;
        if (!mapPresent || !hudPresent || !showsRelative || infinite) return;
        if (!backpack.TryGetBackpackItem(slot, out var entry) || entry == null || entry.Instance == null) return;
        bool loaded = entry.IsLoaded;
        bool inBackpack = entry.Status == eInventoryItemStatus.InBackpack;
        if (!loaded || !inBackpack) return;
        var slotAmmo = storage.GetInventorySlotAmmo(slot);
        if (slotAmmo == null || slotAmmo.Slot != slot) return;

        int clip = 0;
        if (slot is InventorySlot.GearStandard or InventorySlot.GearSpecial)
        {
            var weapon = entry.Instance.TryCast<ItemEquippable>();
            if (weapon == null) return;
            clip = weapon.GetCurrentClip();
        }
        var slim = destination.m_slim_ammoTotal;
        var selected = destination.m_selected_ammoTotal;
        bool zero = (slim != null && slim.isActiveAndEnabled && slim.text == "0%")
            || (selected != null && selected.isActiveAndEnabled && selected.text == "0%");
        float hudValue = reference.m_ammoTotalRelVal;
        float mapValue = destination.m_ammoTotalRelVal;
        var result = MapAmmoPolicy.Decide(new MapAmmoSample(loaded, inBackpack, mapPresent, hudPresent, showsRelative,
            infinite, slotAmmo.Slot == slot, slotAmmo.BulletsInPack, clip, slotAmmo.BulletsToRelConv, hudValue, mapValue, zero));
        if (result == MapAmmoAction.SourcesDisagree)
        {
            if (!disagreementReported)
            {
                disagreementReported = true;
                SafeLog(logger, false, $"[HUD map ammo] {slot}: suspected mismatch, storage and HUD disagree; no write (hud={hudValue:0.###}, map={mapValue:0.###}).");
            }
            return;
        }
        // Only the local Tab-map item is a write target. Preserve both existing absolute display fields.
        if (result == MapAmmoAction.SetRelativeValue)
            destination.SetAll(destination.m_ammoClipAbsVal, destination.m_ammoTotalAbsVal, hudValue);
        else if (result == MapAmmoAction.RefreshText)
            destination.OnAmmoUpdated();
        else return;
        if (Reported.Add((slot, result))) SafeLog(logger, false, $"[HUD map ammo] {slot}: {result} (local UI only).");
    }

    internal static void SafeLog(ManualLogSource? sink, bool warning, string message)
    {
        try { sink?.Log(warning ? LogLevel.Warning : LogLevel.Info, message); }
        catch { /* A diagnostic listener must not throw into the native update. */ }
    }

    private static void ReportFailure(Exception error)
    {
        if (failureReported) return;
        failureReported = true;
        SafeLog(logger, true, $"[HUD map ammo] repair skipped: {error.GetType().Name}.");
    }
}
