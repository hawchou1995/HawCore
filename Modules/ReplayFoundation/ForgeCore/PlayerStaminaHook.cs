#nullable disable warnings
using HarmonyLib;

namespace HawReplayFoundation;

[HarmonyPatch(typeof(PlayerStamina), "UseStamina")]
internal static class PlayerStaminaHook
{
	[HarmonyPrefix]
	private static bool Before(PlayerStamina __instance)
	{
		return !PlayerStats.StaminaFree(__instance.m_owner);
	}
}
