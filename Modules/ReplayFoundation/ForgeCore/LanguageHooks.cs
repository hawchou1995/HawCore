#nullable disable warnings
using HarmonyLib;
using Localization;

namespace HawReplayFoundation;

internal static class LanguageHooks
{
	[HarmonyPatch(typeof(GameDataTextLocalizationService), "SetCurrentLanguage")]
	[HarmonyPostfix]
	private static void Set()
	{
		GameEvents.NoteLanguage();
	}
}
