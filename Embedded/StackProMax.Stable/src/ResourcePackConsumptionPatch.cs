using System;
using System.Globalization;
using System.Threading;
using BepInEx.Logging;
using HarmonyLib;
using Player;

namespace HawChow.StackProMax;

/// <summary>
/// Gate and arithmetic for the one thing the pickup stacking patch cannot express: the amount a stack that
/// grows past the native resource-pack ceiling loses the first time it is used.
/// </summary>
/// <remarks>
/// Native evidence (GameAssembly.dll 57070592 B, 2026-10-17):
/// <c>Player.PlayerAmmoStorage.UpdateBulletsInPack</c> RVA 0x174ADD0 computes
/// <c>Mathf.Clamp(AmmoInPack + (float)bulletCount * CostOfBullet, 0, AmmoMaxCap)</c>, stores it into
/// <c>AmmoInPack</c> (0x174AE99) and returns it in xmm0 (epilogue 0x174AED8). The only consumer of the
/// resource-pack decrement, <c>ResourcePackFirstPerson.ApplyPack</c> 0x13BF41B, discards that return value.
/// <c>SetAmmo</c> RVA 0x1749F30 writes <c>AmmoInPack</c> without any clamp (0x174A110), which is how the stacking
/// patch can put 140+ units into a slot whose <c>AmmoMaxCap</c> stays at the native ceiling (100 units = 5 uses).
/// So the surplus is real and only this clamp deletes it.
/// This type is deliberately free of game types so the test harness can drive the production rule directly.
/// </remarks>
internal static class ResourcePackOverflowPolicy
{
	/// <summary><c>Player.AmmoType.ResourcePackRel</c> (Modules-ASM dump TypeDefIndex 14692).</summary>
	internal const int ResourcePackAmmoType = 3;

	internal static bool TryCorrect(
		bool resourcePacksEnabled,
		int resourcePackStackLimit,
		int ammoType,
		int bulletCount,
		float ammoInPackBefore,
		float costOfBullet,
		float ammoMaxCap,
		float nativeResult,
		float actualAmmoInPack,
		out float corrected)
	{
		corrected = 0f;

		// ResourcePacks.Enabled stays the only authority; no separate switch was introduced.
		if (!resourcePacksEnabled)
		{
			return false;
		}

		// Only the resource-pack pool. Weapon ammo, consumables and quest items are never touched.
		if (ammoType != ResourcePackAmmoType)
		{
			return false;
		}

		// Only consumption. Positive grants and zero-delta calls stay exactly native.
		if (bulletCount >= 0)
		{
			return false;
		}

		// Only when the user asked for more than the default six full packs; <=6 keeps the byte-identical native path.
		if (resourcePackStackLimit <= StackPolicy.DefaultStackLimit || resourcePackStackLimit > StackPolicy.MaximumStackLimit)
		{
			return false;
		}

		if (!float.IsFinite(ammoInPackBefore) || !float.IsFinite(costOfBullet) || !float.IsFinite(ammoMaxCap)
			|| !float.IsFinite(nativeResult) || !float.IsFinite(actualAmmoInPack))
		{
			return false;
		}

		if (ammoInPackBefore < 0f || costOfBullet <= 0f || ammoMaxCap < 0f)
		{
			return false;
		}

		// The native expression itself (0x174AE56 mulss + 0x174AE71 addss); CostOfBullet and bulletCount are the
		// values the native call actually passed, never a hard-coded 20.
		float ideal = ammoInPackBefore + (float)bulletCount * costOfBullet;
		if (!float.IsFinite(ideal) || ideal <= 0f)
		{
			return false;
		}

		// Nothing was truncated: the native result is already the consumed amount. This is the <=6 path, 6->5, 5->4,
		// 1->0 and every partially filled stack.
		if (ideal <= ammoMaxCap)
		{
			return false;
		}

		// Recompute the native clamp (0x174AE82 Mathf.Clamp(value, 0, AmmoMaxCap)) and require the observed result to
		// match, so a changed native contract or a skipped original call fails open instead of being overridden.
		float expectedNative = Math.Clamp(ideal, 0f, ammoMaxCap);
		if (nativeResult != expectedNative)
		{
			return false;
		}

		// Someone else already moved the stored value (another patch's postfix, a resync, ...): keep their value.
		if (actualAmmoInPack != expectedNative)
		{
			return false;
		}

		corrected = ideal;
		return true;
	}
}

/// <summary>
/// Resource-pack pool implementation for one native consumption call (<c>AmmoType.ResourcePackRel</c> = 3).
/// </summary>
/// <remarks>
/// This is no longer a Harmony patch class: <see cref="ConsumptionSeamPatch"/> is the single registered entry on
/// <c>PlayerAmmoStorage.UpdateBulletsInPack</c> and calls <see cref="Prefix"/> / <see cref="Postfix"/> for this pool only.
/// 1.3.8 registered this class and <see cref="ConsumableConsumptionPatch"/> as two patch classes on the same method; the
/// per-pool state, diagnostic quota and warning slot are unchanged in 1.3.9.
/// Per-call <c>__state</c> only; the type carries no static call state (its two static ints are process-wide diagnostic
/// counters). Nested calls, interleaved storages and re-entrancy keep their own before/cap/cost. Nothing here writes
/// <c>AmmoMaxCap</c>, <c>RelInPack</c>, <c>BulletsToRelConv</c> or any weapon/consumable pool, and no network, supply or
/// polling path is added: <c>NeedsSync</c> and the follow-up <c>SendLocalAmmoData</c> (0x13BF871) are the ones the native
/// path already runs after this call.
/// </remarks>
internal static class ResourcePackConsumptionPatch
{
	/// <summary>
	/// Process-wide upper bound for the one-line diagnostic: the counter belongs to the loaded assembly and is not reset
	/// per expedition, so at most 32 lines are written for the lifetime of the game process.
	/// </summary>
	internal const int DiagnosticLineLimit = 32;

	private static int _diagnosticLines;

	/// <summary>
	/// Independent one-shot flag for hook faults. The baseline pickup patch owns <c>Plugin._stackErrorLogged</c>; sharing
	/// it would let a consumption-side fault swallow the pickup patch's single warning (or the other way round).
	/// </summary>
	private static int _hookFaultLogged;

	internal sealed class ConsumptionCall
	{
		internal InventorySlotAmmo Slot;

		internal float Before;

		internal float CostOfBullet;

		internal float AmmoMaxCap;
	}

	/// <summary>
	/// Captures this pool's per-call measurement. Called by <see cref="ConsumptionSeamPatch.Prefix"/> after the seam has
	/// already restricted the call to this <c>AmmoType</c>; the gates here are the pool's own (enabled, limit, slot values).
	/// </summary>
	internal static void Prefix(PlayerAmmoStorage __instance, AmmoType ammoType, int bulletCount, out ConsumptionCall __state)
	{
		__state = null;
		try
		{
			if (__instance == null || (int)ammoType != ResourcePackOverflowPolicy.ResourcePackAmmoType || bulletCount >= 0)
			{
				return;
			}
			if (!Plugin.ResourcePacksEnabled.Value || Plugin.ResourcePackStackLimit.Value <= StackPolicy.DefaultStackLimit)
			{
				return;
			}
			// Same lookup the native body performs (0x174AE1E -> m_ammoStorage[type]).
			InventorySlotAmmo slot = __instance.GetInventorySlotAmmo(ammoType);
			if (slot == null)
			{
				return;
			}
			ConsumptionCall call = new ConsumptionCall
			{
				Slot = slot,
				Before = slot.AmmoInPack,
				CostOfBullet = slot.CostOfBullet,
				AmmoMaxCap = slot.AmmoMaxCap
			};
			if (!float.IsFinite(call.Before) || !float.IsFinite(call.CostOfBullet) || !float.IsFinite(call.AmmoMaxCap))
			{
				return;
			}
			__state = call;
		}
		catch (Exception ex)
		{
			LogHookFault(ex);
		}
	}

	/// <summary>
	/// Restores the surplus the native clamp truncated, for this pool only. Called by
	/// <see cref="ConsumptionSeamPatch.Postfix"/> with the measurement <see cref="Prefix"/> returned.
	/// </summary>
	internal static void Postfix(PlayerAmmoStorage __instance, AmmoType ammoType, int bulletCount, ref float __result, ConsumptionCall __state)
	{
		if (__state == null)
		{
			return;
		}
		try
		{
			InventorySlotAmmo slot = __state.Slot;
			if (__instance == null || slot == null)
			{
				return;
			}
			if (!ResourcePackOverflowPolicy.TryCorrect(
				Plugin.ResourcePacksEnabled.Value,
				Plugin.ResourcePackStackLimit.Value,
				(int)ammoType,
				bulletCount,
				__state.Before,
				__state.CostOfBullet,
				__state.AmmoMaxCap,
				__result,
				slot.AmmoInPack,
				out float corrected))
			{
				return;
			}
			float nativeResult = __result;
			slot.AmmoInPack = corrected;
			// The native return value is the resulting AmmoInPack (xmm6 -> xmm0 at 0x174AED8), same unit as the field.
			__result = corrected;
			__instance.NeedsSync = true;
			// The native path refreshes the HUD right after its own write (0x174AECE -> UpdateSlotAmmoUI(ammo, 0));
			// the HUD numerator derives from AmmoInPack, so it has to be re-rendered with the restored value.
			__instance.UpdateSlotAmmoUI(slot, 0);
			LogCorrection(__state, nativeResult, corrected);
		}
		catch (Exception ex)
		{
			LogHookFault(ex);
		}
	}

	/// <summary>
	/// One bounded warning per process for a fault inside the hook, kept separate from the baseline pickup warning slot.
	/// The null-logger check runs first so a missing logger does not consume the single slot.
	/// </summary>
	private static void LogHookFault(Exception ex)
	{
		ManualLogSource log = Plugin.PluginLog;
		if (log == null || Interlocked.Exchange(ref _hookFaultLogged, 1) != 0)
		{
			return;
		}
		log.LogWarning((object)("Resource-pack consumption hook skipped; the native result is kept: " + ex.GetType().Name + ": " + ex.Message));
	}

	private static void LogCorrection(ConsumptionCall call, float nativeResult, float corrected)
	{
		// Check the logger before the counter: a null log must not burn one of the 32 process-wide lines.
		ManualLogSource log = Plugin.PluginLog;
		if (log == null)
		{
			return;
		}
		// Process-wide bound; Interlocked keeps the counter exact without a reset lifecycle or polling.
		if (Interlocked.Increment(ref _diagnosticLines) > DiagnosticLineLimit)
		{
			return;
		}
		log.LogInfo((object)("resource-pack overflow preserved: before=" + Format(call.Before) + ", native=" + Format(nativeResult) + ", corrected=" + Format(corrected) + ", cost=" + Format(call.CostOfBullet) + ", cap=" + Format(call.AmmoMaxCap) + "."));
	}

	private static string Format(float value)
	{
		return value.ToString("F1", CultureInfo.InvariantCulture);
	}
}
