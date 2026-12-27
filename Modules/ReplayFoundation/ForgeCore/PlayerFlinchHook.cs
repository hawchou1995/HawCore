#nullable disable warnings
using HarmonyLib;

namespace HawReplayFoundation;

[HarmonyPatch(typeof(Dam_PlayerDamageLocal), "Hitreact")]
internal static class PlayerFlinchHook
{
	[HarmonyPrefix]
	private static bool Before()
	{
		return !PlayerStats.Calm();
	}
}
