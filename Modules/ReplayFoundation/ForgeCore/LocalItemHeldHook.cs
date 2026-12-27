#nullable disable warnings
using HarmonyLib;
using Player;

namespace HawReplayFoundation;

[HarmonyPatch(typeof(PlayerBackpackManager), "HasItem_Local")]
internal static class LocalItemHeldHook
{
	[HarmonyPostfix]
	[HarmonyPriority(0)]
	private static void After(InventorySlot slot, ref bool __result)
	{
		if (__result && GameHooks.LocalItemHeld.Hidden(slot))
		{
			__result = false;
		}
	}
}
