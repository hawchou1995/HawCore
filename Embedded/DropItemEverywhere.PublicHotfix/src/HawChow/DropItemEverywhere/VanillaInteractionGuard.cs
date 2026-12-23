using System;
using Agents;
using BepInEx.Logging;
using Il2CppInterop.Runtime.InteropTypes;
using Player;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HawChow.DropItemEverywhere;

internal static class VanillaInteractionGuard
{
	private static bool _reported;

	private static readonly ContainerStoreIntent StoreIntent = new ContainerStoreIntent();

	internal static bool IsLocalInteractionInstance(PlayerInteraction interaction)
	{
		try
		{
			if ((Object)(object)interaction == (Object)null || !PlacementController.TryGetAgent(out var agent))
			{
				return false;
			}
			LocalPlayerAgent owner = interaction.m_owner;
			bool flag = (Object)(object)owner != (Object)null;
			bool ownerMatchesLocalAgent = flag && ((Il2CppObjectBase)owner).Pointer == ((Il2CppObjectBase)agent).Pointer;
			return DropPolicy.IsLocalInteractionOwner(hasLocalController: true, ((Agent)agent).IsLocallyOwned, flag, ownerMatchesLocalAgent);
		}
		catch (Exception ex)
		{
			if (!_reported)
			{
				_reported = true;
				ManualLogSource logger = Plugin.Logger;
				if (logger != null)
				{
					logger.LogError((object)("Failed to verify the PlayerInteraction owner; preserving native interactions: " + ex));
				}
			}
			return false;
		}
	}

	internal static bool ObserveStoreIntent(bool keyHeld, bool validDepositTarget, bool eligibleStoreItem)
	{
		return StoreIntent.Observe(Time.frameCount, keyHeld, validDepositTarget, eligibleStoreItem, PlacementController.CanAcceptContainerIntent, PlacementController.KeepConsumedContainerHoldSuppressed, PlacementController.ContainerCooldownActive);
	}

	internal static void CancelCurrentHold()
	{
		StoreIntent.CancelCurrentHold();
	}

	internal static void ResetIntent()
	{
		StoreIntent.Reset();
	}

	internal static bool ShouldBlock()
	{
		//IL_0000: Unknown result type (might be due to invalid IL or missing references)
		//IL_007c: Unknown result type (might be due to invalid IL or missing references)
		//IL_007f: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b3: Expected I4, but got Unknown
		bool keyHeld = DropItemKeys.IsHeld(DropItemKeys.Container);
		try
		{
			if (!PlacementController.TryGetAgent(out var agent) || (Object)(object)((PlayerAgent)agent).Inventory == (Object)null)
			{
				return ObserveStoreIntent(keyHeld, validDepositTarget: false, eligibleStoreItem: false);
			}
			ItemEquippable wieldedItem = ((PlayerAgent)agent).Inventory.WieldedItem;
			if (!ItemDropper.TryGetInventorySlot(wieldedItem, out var inventorySlot) || !ItemDropper.IsItemUsable(wieldedItem))
			{
				return ObserveStoreIntent(keyHeld, validDepositTarget: false, eligibleStoreItem: false);
			}
			if (!SlotRegistry.TryGetSlotTarget((PlayerAgent)(object)agent, out var state, out var _))
			{
				return ObserveStoreIntent(keyHeld, validDepositTarget: false, eligibleStoreItem: true);
			}
			Transform anchor;
			bool validDepositTarget = DropPolicy.CanDeposit((int)inventorySlot, state.TryGetAnchor(inventorySlot, out anchor), state.IsOpen, state.IsEmptyFor(), (Object)(object)wieldedItem != (Object)null && wieldedItem.AllowPlayerInteraction, ItemDropper.IsPackUseActive(wieldedItem));
			bool validDepositTarget2 = DropPolicy.ShouldBlockVanillaInteractions(supportedItemWielded: true, (Object)(object)wieldedItem != (Object)null && wieldedItem.AllowPlayerInteraction, validDepositTarget);
			return ObserveStoreIntent(keyHeld, validDepositTarget2, eligibleStoreItem: true);
		}
		catch (Exception ex)
		{
			if (!_reported)
			{
				_reported = true;
				ManualLogSource logger = Plugin.Logger;
				if (logger != null)
				{
					logger.LogError((object)("Vanilla interaction guard failed: " + ex));
				}
			}
			return ObserveStoreIntent(keyHeld, validDepositTarget: false, eligibleStoreItem: false);
		}
	}
}
