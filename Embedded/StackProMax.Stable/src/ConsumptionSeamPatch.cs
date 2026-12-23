using System;
using System.Globalization;
using System.Threading;
using BepInEx.Logging;
using HarmonyLib;
using Player;

namespace HawChow.StackProMax;

/// <summary>
/// The one and only Harmony entry point on the native consumption seam
/// <c>PlayerAmmoStorage.UpdateBulletsInPack</c> (RVA 0x174ADD0). It owns a single Harmony <c>__state</c> slot and hands
/// the call to exactly one per-pool policy: consumables (<c>AmmoType.CurrentConsumable</c> = 5) or resource packs
/// (<c>AmmoType.ResourcePackRel</c> = 3). Every other <c>AmmoType</c> is never captured.
/// </summary>
/// <remarks>
/// 1.3.8 put two independent patch classes on this same native method (one state type each). 1.3.9 keeps the two
/// policies, their diagnostics quotas and their warning slots apart, but registers only this class with Harmony, so the
/// seam has exactly one prefix and one postfix and one state slot for the whole process. The per-pool classes are no
/// longer patch classes: they are the pool implementations this entry dispatches to (and what the managed harness
/// drives directly).
/// Nothing here writes <c>AmmoMaxCap</c>, <c>RelInPack</c>, <c>BulletsToRelConv</c>, the HUD denominator or any network,
/// supply, polling or removal path, and no <c>AmmoType</c> other than 3 and 5 is touched.
/// </remarks>
[HarmonyPatch(typeof(PlayerAmmoStorage), "UpdateBulletsInPack")]
internal static class ConsumptionSeamPatch
{
	/// <summary>
	/// Process-wide upper bound for the first-call trace: the counters belong to the loaded assembly and are not reset per
	/// expedition, so at most eight lines are written for the lifetime of the game process.
	/// </summary>
	internal const int TraceLineLimit = 8;

	/// <summary>
	/// Per-pool share of <see cref="TraceLineLimit"/>. Without it one busy pool (usually resource packs) could spend the
	/// whole budget and leave the other pool with no first-call evidence at all.
	/// </summary>
	internal const int TraceLineLimitPerPool = 4;

	/// <summary>
	/// Marker every first-call line starts with. It is deliberately different from the correction and warning needles so a
	/// live log can be read as: no line at all = the seam hook never ran; <c>captured=False</c> = the seam ran and the pool
	/// gate declined this call.
	/// </summary>
	internal const string TraceNeedle = "consumption seam call:";

	/// <summary>
	/// Separate budget for the post-call line, so a real high-stack decrement is never crowded out by ordinary seam traffic:
	/// it is only spent on genuine consumption (<c>bulletCount &lt; 0</c>), i.e. never on pickups, grants or zero deltas.
	/// </summary>
	internal const int ResultTraceLineLimit = 8;

	/// <summary>
	/// Marker of the post-call line, which carries what the first-call line cannot know: the native result, the value the
	/// slot finally holds, and whether this seam changed it.
	/// </summary>
	internal const string ResultTraceNeedle = "consumption seam result:";

	private static int _traceLinesConsumable;

	private static int _traceLinesPack;

	private static int _resultTraceLines;

	/// <summary>
	/// Independent one-shot flag for a fault in this dispatcher. The pool classes keep their own warning slots, so a
	/// dispatch fault can never swallow (or be swallowed by) a pool fault.
	/// </summary>
	private static int _dispatchFaultLogged;

	[HarmonyPrefix]
	private static void Prefix(PlayerAmmoStorage __instance, AmmoType ammoType, int bulletCount, out object __state)
	{
		__state = null;
		try
		{
			if (__instance == null)
			{
				return;
			}
			int type = (int)ammoType;
			if (type == ConsumableOverflowPolicy.ConsumableAmmoType)
			{
				ConsumableConsumptionPatch.Prefix(__instance, ammoType, bulletCount, out ConsumableConsumptionPatch.ConsumptionCall consumableCall);
				__state = consumableCall;
				TraceFirstCalls(__instance, type, bulletCount, consumableCall != null, Plugin.ConsumablesEnabled, Plugin.ConsumableStackLimit, ref _traceLinesConsumable);
				return;
			}
			if (type == ResourcePackOverflowPolicy.ResourcePackAmmoType)
			{
				ResourcePackConsumptionPatch.Prefix(__instance, ammoType, bulletCount, out ResourcePackConsumptionPatch.ConsumptionCall packCall);
				__state = packCall;
				TraceFirstCalls(__instance, type, bulletCount, packCall != null, Plugin.ResourcePacksEnabled, Plugin.ResourcePackStackLimit, ref _traceLinesPack);
			}
		}
		catch (Exception ex)
		{
			// Fail open: no state means the postfix does nothing and the native result stands.
			__state = null;
			LogDispatchFault(ex);
		}
	}

	[HarmonyPostfix]
	private static void Postfix(PlayerAmmoStorage __instance, AmmoType ammoType, int bulletCount, ref float __result, object __state)
	{
		float nativeResult = __result;
		try
		{
			if (__state is ConsumableConsumptionPatch.ConsumptionCall consumableCall)
			{
				ConsumableConsumptionPatch.Postfix(__instance, ammoType, bulletCount, ref __result, consumableCall);
			}
			else if (__state is ResourcePackConsumptionPatch.ConsumptionCall packCall)
			{
				ResourcePackConsumptionPatch.Postfix(__instance, ammoType, bulletCount, ref __result, packCall);
			}
		}
		catch (Exception ex)
		{
			LogDispatchFault(ex);
		}
		finally
		{
			// Runs after any pool correction, so "actual" is the value the slot finally holds. Only genuine consumption is
			// traced and only the first few of those, so this can never become a hot-path stream.
			if (bulletCount < 0)
			{
				TraceResult(__instance, ammoType, bulletCount, nativeResult, __result, __state);
			}
		}
	}

	/// <summary>
	/// Bounded first-call evidence for this seam. The values are read from the slot the native body itself would use
	/// (<c>0x174AE1E -> m_ammoStorage[type]</c>), never from a constant, and <paramref name="captured"/> tells a live
	/// reader whether the pool gate accepted the call. It writes nothing to any pool.
	/// </summary>
	private static void TraceFirstCalls(PlayerAmmoStorage storage, int ammoType, int bulletCount, bool captured, BepInEx.Configuration.ConfigEntry<bool> enabledEntry, BepInEx.Configuration.ConfigEntry<int> limitEntry, ref int counter)
	{
		ManualLogSource log = Plugin.PluginLog;
		// Check the logger before the counter: a null log must not burn one of the bounded lines.
		if (log == null)
		{
			return;
		}
		if (Interlocked.Increment(ref counter) > TraceLineLimitPerPool)
		{
			return;
		}
		float before = float.NaN;
		float cost = float.NaN;
		float cap = float.NaN;
		ReadSlot(storage, ammoType, ref before, ref cost, ref cap);
		bool enabled = false;
		int limit = 0;
		try
		{
			enabled = enabledEntry != null && enabledEntry.Value;
			limit = (limitEntry != null) ? limitEntry.Value : 0;
		}
		catch (Exception)
		{
			// Diagnostic only: a broken config read must not disturb the native path.
		}
		log.LogInfo((object)(TraceNeedle + " ammoType=" + ((int)ammoType).ToString(CultureInfo.InvariantCulture) + ", bulletCount=" + bulletCount.ToString(CultureInfo.InvariantCulture) + ", before=" + Format(before) + ", cost=" + Format(cost) + ", cap=" + Format(cap) + ", limit=" + limit.ToString(CultureInfo.InvariantCulture) + ", enabled=" + (enabled ? "True" : "False") + ", captured=" + (captured ? "True" : "False") + "."));
	}

	/// <summary>
	/// Bounded post-call evidence: the native result, the stored value that survived this seam, and whether the pool policy
	/// changed anything. This is what separates "the native clamp deleted the surplus" from "the correction ran".
	/// <paramref name="before"/> and the slot cost/cap come from the captured measurement, or from the slot itself when the
	/// pool gate declined the call.
	/// </summary>
	private static void TraceResult(PlayerAmmoStorage storage, AmmoType ammoType, int bulletCount, float nativeResult, float result, object state)
	{
		ManualLogSource log = Plugin.PluginLog;
		if (log == null)
		{
			return;
		}
		if (Interlocked.Increment(ref _resultTraceLines) > ResultTraceLineLimit)
		{
			return;
		}
		float before = float.NaN;
		float cost = float.NaN;
		float cap = float.NaN;
		bool captured = false;
		if (state is ConsumableConsumptionPatch.ConsumptionCall consumableCall)
		{
			captured = true;
			before = consumableCall.Before;
			cost = consumableCall.CostOfBullet;
			cap = consumableCall.AmmoMaxCap;
		}
		else if (state is ResourcePackConsumptionPatch.ConsumptionCall packCall)
		{
			captured = true;
			before = packCall.Before;
			cost = packCall.CostOfBullet;
			cap = packCall.AmmoMaxCap;
		}
		float actual = float.NaN;
		try
		{
			InventorySlotAmmo slot = storage.GetInventorySlotAmmo(ammoType);
			if (slot != null)
			{
				actual = slot.AmmoInPack;
				if (!captured)
				{
					cost = slot.CostOfBullet;
					cap = slot.AmmoMaxCap;
				}
			}
		}
		catch (Exception)
		{
			// Diagnostic only.
		}
		bool corrected = result != nativeResult;
		log.LogInfo((object)(ResultTraceNeedle + " ammoType=" + ((int)ammoType).ToString(CultureInfo.InvariantCulture) + ", bulletCount=" + bulletCount.ToString(CultureInfo.InvariantCulture) + ", before=" + Format(before) + ", native=" + Format(nativeResult) + ", actual=" + Format(actual) + ", result=" + Format(result) + ", corrected=" + (corrected ? "True" : "False") + ", cost=" + Format(cost) + ", cap=" + Format(cap) + ", captured=" + (captured ? "True" : "False") + "."));
	}

	private static void ReadSlot(PlayerAmmoStorage storage, int ammoType, ref float before, ref float cost, ref float cap)
	{
		try
		{
			InventorySlotAmmo slot = storage.GetInventorySlotAmmo((AmmoType)ammoType);
			if (slot != null)
			{
				before = slot.AmmoInPack;
				cost = slot.CostOfBullet;
				cap = slot.AmmoMaxCap;
			}
		}
		catch (Exception)
		{
			// The trace is diagnostic only; a failing read leaves NaN and never changes the call.
		}
	}

	/// <summary>
	/// One bounded warning per process for a fault in this dispatcher. The pool warning slots are untouched, so each of
	/// the three hazards (pickup, consumable pool, resource-pack pool) keeps exactly one line.
	/// </summary>
	private static void LogDispatchFault(Exception ex)
	{
		ManualLogSource log = Plugin.PluginLog;
		if (log == null || Interlocked.Exchange(ref _dispatchFaultLogged, 1) != 0)
		{
			return;
		}
		log.LogWarning((object)("Consumption seam dispatch skipped; the native result is kept: " + ex.GetType().Name + ": " + ex.Message));
	}

	private static string Format(float value)
	{
		return value.ToString("F1", CultureInfo.InvariantCulture);
	}
}
