#nullable disable warnings
using HarmonyLib;

namespace HawReplayFoundation;

internal static class HoldPointShutHook
{
	[HarmonyPatch(typeof(Interact_Timed), "SetActive")]
	[HarmonyPrefix]
	[HarmonyPriority(800)]
	private static void Keep(Interact_Timed __instance, ref bool __0)
	{
		if (__0 && HoldPoint.IsShut(__instance))
		{
			__0 = false;
		}
	}
}
