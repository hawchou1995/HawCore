using System;
using System.Globalization;
using System.Threading;
using BepInEx.Logging;
using HarmonyLib;
using Player;

namespace HawChow.StackProMax;

/// <summary>
/// Gate and arithmetic for the one thing the pickup stacking patch cannot express on the consumable pool: the amount a
/// stack that grows past that slot's native ceiling loses the first time one unit is thrown/used.
/// </summary>
/// <remarks>
/// Native evidence (GameAssembly.dll 57070592 B, 2026-10-17; read-only disassembly):
/// <c>Player.PlayerAmmoStorage.UpdateBulletsInPack</c> RVA 0x174ADD0 computes
/// <c>Mathf.Clamp(AmmoInPack + (float)bulletCount * CostOfBullet, 0, AmmoMaxCap)</c> (mulss 0x174AE56, addss
/// 0x174AE71, Clamp 0x174AE82), stores it into <c>AmmoInPack</c> (0x174AE99) and returns it (0x174AED8). Consumables
/// reach that same sink: <c>ThrowingWeapon.Throw</c> calls it with <c>AmmoType.CurrentConsumable</c> and
/// <c>bulletCount = -1</c> at 0x14018C1, <c>LockMelterFirstPerson.UseLockMelter</c> at 0x12E2CF9, and the
/// mine/barrier/glue/nanoswarm "use one" sites share the same shape. The float entry point <c>UpdateAmmoInPack</c>
/// (0x174ABA0) has exactly one caller (SentryGun pickup), so it is not part of this path and is not hooked.
/// The merge side writes through <c>SetAmmo</c> (RVA 0x1749F30, bare store at 0x174A110, no clamp), which is how a
/// consumable stack can sit above an unchanged <c>AmmoMaxCap</c>; only this clamp deletes the surplus.
/// This type is deliberately free of game types so the test harness can drive the production rule directly.
/// </remarks>
internal static class ConsumableOverflowPolicy
{
	/// <summary><c>Player.AmmoType.CurrentConsumable</c> (Modules-ASM dump; the enum is Standard=0, Special=1, Class=2, ResourcePackRel=3, None=4, CurrentConsumable=5).</summary>
	internal const int ConsumableAmmoType = 5;

	internal static bool TryCorrect(
		bool consumablesEnabled,
		int consumableStackLimit,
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

		// Consumables.Enabled stays the only authority; no separate switch was introduced.
		if (!consumablesEnabled)
		{
			return false;
		}

		// Only the consumable pool. Resource packs (3) keep their own policy, weapon ammo (0/1/2) and None (4) are never touched.
		if (ammoType != ConsumableAmmoType)
		{
			return false;
		}

		// Only consumption. Positive grants (pickup/supply) and zero-delta calls stay exactly native.
		if (bulletCount >= 0)
		{
			return false;
		}

		if (consumableStackLimit < 1 || consumableStackLimit > StackPolicy.MaximumStackLimit)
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

		// Config capability gate in this pool's own unit: StackPolicy.CapacityFor(Consumable) is exactly
		// Consumables.MaxStackCount ammo units, so a stack can only sit above the native ceiling when the configured
		// limit is above that slot's own AmmoMaxCap. Comparing against StackPolicy.DefaultStackLimit instead (the
		// resource-pack gate) would disable the correction for every slot whose native cap is below the default.
		if ((float)consumableStackLimit <= ammoMaxCap)
		{
			return false;
		}

		// The native expression itself (0x174AE56 mulss + 0x174AE71 addss); CostOfBullet and bulletCount are the
		// values this native call actually received, never a hard-coded 1 and never an assumed -1.
		float ideal = ammoInPackBefore + (float)bulletCount * costOfBullet;
		if (!float.IsFinite(ideal) || ideal <= 0f)
		{
			return false;
		}

		// Nothing was truncated: the native result already is the consumed amount. That is every stack at or below the
		// ceiling (5 -> 4, 1 -> 0, a 6 -> 5 call on a cap-5 slot, partially filled stacks).
		if (ideal <= ammoMaxCap)
		{
			return false;
		}

		// Recompute the native clamp (0x174AE82) and require the observed result to match, so a changed native contract
		// or a skipped original call fails open instead of being overridden.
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
/// Consumable pool implementation for one native consumption call (<c>AmmoType.CurrentConsumable</c> = 5).
/// </summary>
/// <remarks>
/// This is no longer a Harmony patch class: <see cref="ConsumptionSeamPatch"/> is the single registered entry on
/// <c>PlayerAmmoStorage.UpdateBulletsInPack</c> and calls <see cref="Prefix"/> / <see cref="Postfix"/> for this pool only.
/// 1.3.8 registered this class and <see cref="ResourcePackConsumptionPatch"/> as two patch classes on the same method,
/// each with its own <c>__state</c> type; 1.3.9 keeps the per-pool state, the per-pool diagnostic quota and the per-pool
/// warning slot exactly as they were, but only the seam class is registered with Harmony.
/// Nothing here writes <c>AmmoMaxCap</c>, <c>RelInPack</c>, <c>BulletsToRelConv</c> or any other pool, and no network,
/// supply, polling or removal path is added: the native caller keeps running its own follow-up (for the throw/use sites
/// that is the native <c>SendLocalAmmoData</c> path), <c>NeedsSync</c> is the flag the native body itself sets and
/// <c>UpdateSlotAmmoUI(slot, 0)</c> is the native HUD refresh (0x174AECE -> 0x174AF10).
/// </remarks>
internal static class ConsumableConsumptionPatch
{
	/// <summary>
	/// Process-wide upper bound for the one-line diagnostic: the counter belongs to the loaded assembly and is not reset
	/// per expedition, so at most 32 lines are written for the lifetime of the game process.
	/// </summary>
	internal const int DiagnosticLineLimit = 32;

	private static int _diagnosticLines;

	/// <summary>
	/// Independent one-shot flag for hook faults. The baseline pickup patch owns <c>Plugin._stackErrorLogged</c> and the
	/// resource-pack patch owns its own flag; sharing either would let one side swallow the other's single warning.
	/// </summary>
	private static int _hookFaultLogged;

	internal sealed class ConsumptionCall
	{
		internal InventorySlotAmmo Slot;

		/// <summary>
		/// Non-zero native pointer of <see cref="Slot"/>, i.e. the identity two lookups of the same slot can share. The
		/// managed wrapper cannot serve as that identity: the interop builds a new one per lookup and
		/// <c>Il2CppObjectBase</c> defines no <c>==</c>/<c>!=</c> override (see <see cref="Postfix"/>).
		/// </summary>
		internal IntPtr SlotPointer;

		internal AmmoType AmmoType;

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
			if (__instance == null || (int)ammoType != ConsumableOverflowPolicy.ConsumableAmmoType || bulletCount >= 0)
			{
				return;
			}
			if (!Plugin.ConsumablesEnabled.Value)
			{
				return;
			}
			// Same lookup the native body performs (0x174AE1E -> m_ammoStorage[type]).
			InventorySlotAmmo slot = __instance.GetInventorySlotAmmo(ammoType);
			if (slot == null)
			{
				return;
			}
			// The native identity of this slot, read once: Modules-ASM `GetInventorySlotAmmo` returns
			// `(intPtr2 != IntPtr.Zero) ? new InventorySlotAmmo(intPtr2) : null`, so the wrapper object is rebuilt on every
			// lookup while the native pointer stays the same for the same slot. A zero/absent pointer cannot be verified
			// later, so it fails open here instead of guessing.
			IntPtr slotPointer;
			try
			{
				slotPointer = slot.Pointer;
			}
			catch (Exception)
			{
				// Reading the identity threw (Il2CppObjectBase.Pointer raises when the target is gone): stay native.
				return;
			}
			if (slotPointer == IntPtr.Zero)
			{
				return;
			}
			ConsumptionCall call = new ConsumptionCall
			{
				Slot = slot,
				SlotPointer = slotPointer,
				AmmoType = ammoType,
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
			if (__instance == null)
			{
				return;
			}
			// Identity must not have drifted: this pool must still resolve to the same native slot object this call
			// measured, and that slot must still carry the cost/cap this call computed with. The comparison uses the
			// non-zero native pointer, never the wrapper: Modules-ASM `GetInventorySlotAmmo` builds a new wrapper per
			// lookup (`new InventorySlotAmmo(intPtr2)`) and Il2CppObjectBase overrides no `==`/`!=`, so comparing wrappers
			// is reference identity and is always "different" for the same slot. A real slot swap, an absent slot or a
			// mid-call cap/cost change means the measurement no longer describes this write, so stay native.
			InventorySlotAmmo slot = __instance.GetInventorySlotAmmo(__state.AmmoType);
			if (slot == null || slot.Pointer != __state.SlotPointer)
			{
				return;
			}
			if (slot.CostOfBullet != __state.CostOfBullet || slot.AmmoMaxCap != __state.AmmoMaxCap)
			{
				return;
			}
			if (!ConsumableOverflowPolicy.TryCorrect(
				Plugin.ConsumablesEnabled.Value,
				Plugin.ConsumableStackLimit.Value,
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
			// The native path refreshes the HUD right after its own write (0x174AECE -> UpdateSlotAmmoUI(ammo, 0)); the
			// HUD numerator derives from AmmoInPack, so it has to be re-rendered with the restored value.
			__instance.UpdateSlotAmmoUI(slot, 0);
			LogCorrection(__state, nativeResult, corrected);
		}
		catch (Exception ex)
		{
			LogHookFault(ex);
		}
	}

	/// <summary>
	/// One bounded warning per process for a fault inside this hook, kept separate from the pickup and resource-pack
	/// warning slots. The null-logger check runs first so a missing logger does not consume the single slot.
	/// </summary>
	private static void LogHookFault(Exception ex)
	{
		ManualLogSource log = Plugin.PluginLog;
		if (log == null || Interlocked.Exchange(ref _hookFaultLogged, 1) != 0)
		{
			return;
		}
		log.LogWarning((object)("Consumable consumption hook skipped; the native result is kept: " + ex.GetType().Name + ": " + ex.Message));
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
		log.LogInfo((object)("consumable overflow preserved: before=" + Format(call.Before) + ", native=" + Format(nativeResult) + ", corrected=" + Format(corrected) + ", cost=" + Format(call.CostOfBullet) + ", cap=" + Format(call.AmmoMaxCap) + "."));
	}

	private static string Format(float value)
	{
		return value.ToString("F1", CultureInfo.InvariantCulture);
	}
}
