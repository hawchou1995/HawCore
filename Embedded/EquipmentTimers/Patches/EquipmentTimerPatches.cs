using System;
using CellMenu;
using HarmonyLib;
using HawChow.EquipmentTimers.Ui;
using Player;

namespace HawChow.EquipmentTimers.Patches;

// Harmony is used only to learn *when* the native HUD and the local player are (re)created. No
// gameplay method is replaced, no value is written back, and the overlay never polls the scene.
//
// The postfixes call TimerController (plain managed static), never the injected MonoBehaviour: the
// injected type is a field-free pump and must stay that way.

[HarmonyPatch(typeof(GuiManager), nameof(GuiManager.RegisterLocalPlayerAgent), new Type[] { typeof(PlayerAgent) })]
internal static class LocalPlayerRegisteredPatch
{
    [HarmonyPostfix]
    private static void Postfix(PlayerAgent player)
    {
        TimerController.AttachLocalPlayer(player);
    }
}

// PUI_Inventory.Setup / ResetAllSlots are called by the native HUD every frame in the main menu
// (~80 Hz). The controller turns that into a no-op unless the HUD instance actually changed, so no
// managed work, allocation or log line happens per frame.
[HarmonyPatch(typeof(PUI_Inventory), nameof(PUI_Inventory.Setup), new Type[0])]
internal static class InventorySetupPatch
{
    [HarmonyPostfix]
    private static void Postfix(PUI_Inventory __instance)
    {
        TimerController.NotifyHudRebuilt(__instance);
    }
}

[HarmonyPatch(typeof(PUI_Inventory), nameof(PUI_Inventory.ResetAllSlots), new Type[0])]
internal static class InventoryResetPatch
{
    [HarmonyPostfix]
    private static void Postfix(PUI_Inventory __instance)
    {
        TimerController.NotifyHudRebuilt(__instance);
    }
}

[HarmonyPatch(typeof(CellSound), nameof(CellSound.OnLevelCleanup), new Type[0])]
internal static class LevelCleanupPatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        TimerController.NotifyLevelCleanup();
        StationOverlay.Reset();
    }
}
