#nullable disable warnings
using System;
using Enemies;
using HarmonyLib;

namespace HawReplayFoundation;

[HarmonyPatch(typeof(EnemyAgent), "OnDestroy")]
internal static class EnemyDestroyedHook
{
	[HarmonyPrefix]
	[HarmonyPriority(800)]
	private static void Before(EnemyAgent __instance)
	{
		GameHooks.EnemyDestroyed.RunBefore(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPriority(0)]
	private static void After(EnemyAgent __instance, bool __runOriginal)
	{
		GameHooks.EnemyDestroyed.RunAfter(__instance, __runOriginal);
	}

	[HarmonyFinalizer]
	[HarmonyPriority(0)]
	private static Exception? Faulted(Exception? __exception, EnemyAgent __instance)
	{
		if (__exception != null)
		{
			GameHooks.EnemyDestroyed.RunFaulted(__instance, __exception);
		}
		return __exception;
	}
}
