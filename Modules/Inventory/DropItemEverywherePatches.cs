using System;
using Gear;
using HarmonyLib;
using LevelGeneration;
using Player;
using SNetwork;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HawChow.DropItemEverywhere;

// Adapted patch classes of DropItemEverywhere 1.0.14. The original project declared them in the global
// namespace, where HawPatches.PatchNamespace cannot scope them. They live in the plugin's own namespace here
// and keep the original hook bodies unchanged.
[HarmonyPatch(typeof(Globals.Global), nameof(Globals.Global.OnLevelCleanup))]
internal static class LevelCleanupPatch
{
    [HarmonyPrefix]
    private static void Prefix()
    {
        try
        {
            SlotRegistry.BeginLevelCleanup();
        }
        catch (Exception ex)
        {
            Plugin.Logger?.LogError($"Failed to snapshot slot claims before level cleanup: {ex}");
        }
    }

    [HarmonyPostfix]
    private static void Postfix()
    {
        try
        {
            LeftoverPickupLedger.ReleaseLeftovers();
        }
        catch (Exception ex)
        {
            Plugin.Logger?.LogError($"Failed to retire old pickup entities after level cleanup: {ex}");
        }
        try
        {
            SlotRegistry.EndLevelCleanup();
        }
        catch (Exception ex)
        {
            Plugin.Logger?.LogError($"Failed to release slot claims after level cleanup: {ex}");
        }
    }

    [HarmonyFinalizer]
    private static void Finalizer(Exception __exception)
    {
        try
        {
            if (__exception != null)
            {
                SlotRegistry.DiscardLevelClaims();
                LeftoverPickupLedger.DiscardPlacements();
                Plugin.Logger?.LogError($"Level cleanup was interrupted; old pickup retirement may not have run: {__exception}");
            }
        }
        finally
        {
            SlotRegistry.CompleteLevelCleanup();
        }
    }
}

[HarmonyPatch(typeof(Builder), nameof(Builder.Build))]
internal static class LevelBuildPickupAuditPatch
{
    [HarmonyPrefix]
    private static void Prefix()
    {
        try
        {
            LeftoverPickupLedger.VerifyRetiredRoots();
        }
        catch (Exception ex)
        {
            Plugin.Logger?.LogWarning($"Could not verify previous expedition pickup destruction: {ex.Message}");
        }
    }
}

[HarmonyPatch(typeof(LocalPlayerAgent), "Setup")]
internal static class LocalPlayerSetupPatch
{
    [HarmonyPostfix]
    private static void Postfix(LocalPlayerAgent __instance) => Attach(__instance);

    internal static void Attach(LocalPlayerAgent __instance)
    {
        try
        {
            GameObject playerObject = ((Component)__instance).gameObject;
            var existing = playerObject.GetComponent<PlacementController>();
            if (existing == null || !existing.enabled)
            {
                playerObject.AddComponent<PlacementController>().Agent = __instance;
                Plugin.Diag("PlacementController attached to the local player.");
            }
        }
        catch (Exception ex)
        {
            Plugin.Logger?.LogError($"Failed to attach the placement controller: {ex}");
        }
    }
}

[HarmonyPatch(typeof(LG_PickupItem_Sync), "Setup")]
internal static class PickupItemSetupPatch
{
    [HarmonyPostfix]
    private static void Postfix(LG_PickupItem_Sync __instance)
    {
        try
        {
            // Invalidate this lease even if the later slot association fails.
            LeftoverPickupLedger.OnPickupSetup(__instance);
            SlotRegistry.OnItemSetup(__instance);
        }
        catch (Exception ex)
        {
            Plugin.Logger?.LogError($"Failed to associate a spawned item with a container slot: {ex}");
        }
    }
}

[HarmonyPatch(typeof(LG_PickupItem_Sync), "OnStateChange")]
internal static class PickupItemStatePatch
{
    [HarmonyPrefix]
    private static void Prefix(LG_PickupItem_Sync __instance, pPickupItemState newState, bool isRecall, out PickupStateChangeScope __state)
    {
        __state = SlotRegistry.CaptureScope(__instance);
        if (SlotOwnershipPolicy.ShouldSkipLiveBookkeeping(isRecall, newState.updateCustomDataOnly, SlotRegistry.LevelCleanupInProgress))
        {
            return;
        }
        try
        {
            SlotRegistry.BeforeItemStateChange(__instance, newState);
        }
        catch (Exception ex)
        {
            Plugin.Logger?.LogError($"Failed to update container-slot state before item sync: {ex}");
        }
    }

    [HarmonyPostfix]
    private static void Postfix(LG_PickupItem_Sync __instance, pPickupItemState newState, bool isRecall, PickupStateChangeScope __state)
    {
        // Recall cannot create a placement lease, but an authoritative pickup revokes one.
        if (!newState.updateCustomDataOnly && newState.status == ePickupItemStatus.PickedUp)
        {
            LeftoverPickupLedger.Forget(__instance);
        }
        if (!SlotOwnershipPolicy.ShouldSkipLiveBookkeeping(isRecall, newState.updateCustomDataOnly, SlotRegistry.LevelCleanupInProgress))
        {
            try
            {
                SlotRegistry.AfterItemStateChange(__instance, newState);
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogError($"Failed to update container-slot state after item sync: {ex}");
            }
        }
        // E and G confirm by the exact armed sync identity, never by proximity.
        LeftoverPickupLedger.TryClaimPlacement(__instance, newState, isRecall);
        SlotRegistry.RefreshCullingAfterStateChange(__instance, __state.Bucket);
    }
}

[HarmonyPatch(typeof(PlayerInteraction), "UpdateWorldInteractions")]
internal static class PlayerInteractionBlockPatch
{
    private static bool _reported;

    [HarmonyPrefix]
    private static bool Prefix(PlayerInteraction __instance)
    {
        if (!VanillaInteractionGuard.IsLocalInteractionInstance(__instance) || !VanillaInteractionGuard.ShouldBlock())
        {
            return true;
        }
        try
        {
            if (__instance.m_bestSelectedInteract != null)
            {
                __instance.UnSelectCurrentBestInteraction();
            }
        }
        catch (Exception ex)
        {
            if (!_reported)
            {
                _reported = true;
                Plugin.Logger?.LogError("Failed to clear the stale world interaction selection; preserving native interaction processing: " + ex);
            }
            return DropPolicy.ShouldRunVanillaAfterUnselect(false);
        }
        return DropPolicy.ShouldRunVanillaAfterUnselect(true);
    }
}

[HarmonyPatch(typeof(LG_ResourceContainer_Storage), "SpawnContent")]
internal static class ResourceContainerContentSpawnPatch
{
    [HarmonyPostfix]
    private static void Postfix(LG_ResourceContainer_Storage __instance)
    {
        try
        {
            SlotRegistry.OnStorageContentSpawned(__instance);
        }
        catch (Exception ex)
        {
            Plugin.Logger?.LogError($"Failed to initialize existing container items: {ex}");
        }
    }
}

[HarmonyPatch(typeof(ResourcePackFirstPerson), "UpdateInteraction")]
internal static class ResourcePackInteractionBlockPatch
{
    [HarmonyPrefix]
    private static bool Prefix()
    {
        return !VanillaInteractionGuard.ShouldBlock();
    }
}

[HarmonyPatch(typeof(SNet_SyncManager), "OnRecallDone")]
internal static class SyncManagerRecallPatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        try
        {
            SlotRegistry.RescanAfterRecall();
        }
        catch (Exception ex)
        {
            Plugin.Logger?.LogError($"Failed to rebuild container-slot bookkeeping after recall: {ex}");
        }
    }
}

[HarmonyPatch(typeof(LG_WeakResourceContainer), "Setup")]
internal static class WeakResourceContainerSetupPatch
{
    [HarmonyPostfix]
    private static void Postfix(LG_WeakResourceContainer __instance)
    {
        try
        {
            SlotRegistry.CreateSlots(__instance);
        }
        catch (Exception ex)
        {
            Plugin.Logger?.LogError($"Failed to create container placement slots: {ex}");
        }
    }
}
