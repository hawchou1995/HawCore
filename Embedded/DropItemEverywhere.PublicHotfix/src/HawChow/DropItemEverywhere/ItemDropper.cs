using Agents;
using Gear;
using Il2CppInterop.Runtime.InteropTypes;
using LevelGeneration;
using Player;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HawChow.DropItemEverywhere;

internal static class ItemDropper
{
	internal static bool TryGetInventorySlot(ItemEquippable item, out InventorySlot inventorySlot)
	{
		if ((Object)(object)item == (Object)null)
		{
			inventorySlot = (InventorySlot)0;
			return false;
		}
		return TryGetInventorySlot((Item)(object)item, out inventorySlot);
	}

	internal static bool TryGetInventorySlot(Item item, out InventorySlot inventorySlot)
	{
		//IL_002a: Unknown result type (might be due to invalid IL or missing references)
		inventorySlot = (InventorySlot)0;
		if ((Object)(object)item == (Object)null || item.ItemDataBlock == null)
		{
			return false;
		}
		int num = (((Object)(object)((Il2CppObjectBase)item).TryCast<ArtifactPickup_Core>() != (Object)null) ? 7 : ((int)item.ItemDataBlock.inventorySlot));
		if (!DropPolicy.IsSupportedSlot(num))
		{
			return false;
		}
		inventorySlot = (InventorySlot)(byte)num;
		return true;
	}

	internal static bool IsPackUseActive(ItemEquippable item)
	{
		if ((Object)(object)item == (Object)null)
		{
			return false;
		}
		ResourcePackFirstPerson val = ((Il2CppObjectBase)item).TryCast<ResourcePackFirstPerson>();
		if ((Object)(object)val != (Object)null && (Object)(object)val.m_interactApplyResource != (Object)null)
		{
			return ((Interact_Timed)val.m_interactApplyResource).TimerIsActive;
		}
		return false;
	}

	internal static bool IsItemUsable(ItemEquippable item)
	{
		if ((Object)(object)item != (Object)null && item.AllowPlayerInteraction)
		{
			return !IsPackUseActive(item);
		}
		return false;
	}

	internal static bool TryDropToContainer(PlayerAgent player, ContainerSlotState slot, out string failure)
	{
		//IL_0077: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b3: Unknown result type (might be due to invalid IL or missing references)
		//IL_012b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0130: Unknown result type (might be due to invalid IL or missing references)
		//IL_0131: Unknown result type (might be due to invalid IL or missing references)
		//IL_0136: Unknown result type (might be due to invalid IL or missing references)
		//IL_0140: Unknown result type (might be due to invalid IL or missing references)
		//IL_0143: Unknown result type (might be due to invalid IL or missing references)
		//IL_0149: Unknown result type (might be due to invalid IL or missing references)
		failure = null;
		if ((Object)(object)player == (Object)null || (Object)(object)player.Inventory == (Object)null || slot == null)
		{
			failure = "missing player/inventory/slot";
			return false;
		}
		ItemEquippable wieldedItem = player.Inventory.WieldedItem;
		if (!TryGetInventorySlot(wieldedItem, out var inventorySlot))
		{
			failure = "unsupported wielded item (" + (((Object)(object)wieldedItem == (Object)null) ? "null" : ((Item)wieldedItem).PublicName) + ")";
			return false;
		}
		if (!slot.IsOpen)
		{
			failure = "container is not open";
			return false;
		}
		if (!slot.TryGetAnchor(inventorySlot, out var anchor))
		{
			failure = $"slot {slot.SlotIndex} has no anchor for {inventorySlot}";
			return false;
		}
		if (!slot.IsEmptyFor())
		{
			failure = $"slot {slot.SlotIndex} is occupied";
			return false;
		}
		if (!IsItemUsable(wieldedItem))
		{
			failure = "wielded item cannot be interacted with right now";
			return false;
		}
		if (!TryGetPickupSync(wieldedItem, out var sync, out var pickup))
		{
			failure = "no synchronized pickup component for the carried item";
			return false;
		}
		pItemData_Custom val = CopyRemainingAmmo(sync.GetCustomData(), inventorySlot);
		// Armed before the request: the sync answer is claimed by the identity of this very component (pointer + Unity
		// instance id). If the component cannot be resolved, the placement still happens - it is just not tracked.
		LeftoverPickupLedger.ArmPlacement(anchor.position, pickup);
		sync.AttemptPickupInteraction((ePickupItemInteractionType)1, player.Owner, val, anchor.position, anchor.rotation, slot.Container.SpawnNode, false, false);
		return true;
	}

	internal static bool TryDropToSurface(PlayerAgent player, Vector3 position, Quaternion rotation, out string failure)
	{
		//IL_0098: Unknown result type (might be due to invalid IL or missing references)
		//IL_009d: Unknown result type (might be due to invalid IL or missing references)
		//IL_009e: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a3: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ac: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ad: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ae: Unknown result type (might be due to invalid IL or missing references)
		failure = null;
		if ((Object)(object)player == (Object)null || (Object)(object)player.Inventory == (Object)null)
		{
			failure = "missing player/inventory";
			return false;
		}
		if (((Agent)player).CourseNode == null)
		{
			failure = "player has no course node";
			return false;
		}
		ItemEquippable wieldedItem = player.Inventory.WieldedItem;
		if (!TryGetInventorySlot(wieldedItem, out var inventorySlot))
		{
			failure = "unsupported wielded item (" + (((Object)(object)wieldedItem == (Object)null) ? "null" : ((Item)wieldedItem).PublicName) + ")";
			return false;
		}
		if (!IsItemUsable(wieldedItem))
		{
			failure = "wielded item cannot be interacted with right now";
			return false;
		}
		if (!TryGetPickupSync(wieldedItem, out var sync, out var pickup))
		{
			failure = "no synchronized pickup component for the carried item";
			return false;
		}
		pItemData_Custom val = CopyRemainingAmmo(sync.GetCustomData(), inventorySlot);
		// Same correlation as the container path: only the component this mod armed can be claimed as this mod's own (G)
		// placement, and only that instance may be released at the end of the level.
		LeftoverPickupLedger.ArmPlacement(position, pickup);
		sync.AttemptPickupInteraction((ePickupItemInteractionType)1, player.Owner, val, position, rotation, ((Agent)player).CourseNode, true, false);
		return true;
	}

	private static bool TryGetPickupSync(ItemEquippable wieldedItem, out iPickupItemSync sync, out LG_PickupItem_Sync pickup)
	{
		//IL_000f: Unknown result type (might be due to invalid IL or missing references)
		sync = null;
		pickup = null;
		if ((Object)(object)wieldedItem == (Object)null)
		{
			return false;
		}
		Item val = default(Item);
		if (!PlayerBackpackManager.TryGetItemInLevelFromItemData(((Item)wieldedItem).Get_pItemData(), out val))
		{
			return false;
		}
		ItemInLevel val2 = ((Il2CppObjectBase)val).TryCast<ItemInLevel>();
		if ((Object)(object)val2 == (Object)null)
		{
			return false;
		}
		sync = val2.GetSyncComponent();
		if (sync == null)
		{
			return false;
		}
		// The identity the ledger is armed with: the very component that answers through LG_PickupItem_Sync.OnStateChange.
		// When the sync component is not an LG_PickupItem_Sync the placement still happens, it is just not tracked.
		pickup = ((Il2CppObjectBase)sync).TryCast<LG_PickupItem_Sync>();
		return true;
	}

	private static pItemData_Custom CopyRemainingAmmo(pItemData_Custom customData, InventorySlot inventorySlot)
	{
		//IL_0000: Unknown result type (might be due to invalid IL or missing references)
		//IL_0002: Expected I4, but got Unknown
		//IL_000a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0038: Unknown result type (might be due to invalid IL or missing references)
		//IL_0028: Unknown result type (might be due to invalid IL or missing references)
		int num = (int)inventorySlot;
		if (num != 4 && num != 5)
		{
			return customData;
		}
		PlayerBackpack localBackpack = PlayerBackpackManager.LocalBackpack;
		if (((localBackpack != null) ? localBackpack.AmmoStorage : null) != null)
		{
			customData.ammo = localBackpack.AmmoStorage.GetInventorySlotAmmo(inventorySlot).AmmoInPack;
		}
		return customData;
	}
}
