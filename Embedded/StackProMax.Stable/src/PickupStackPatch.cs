using System;
using HarmonyLib;
using LevelGeneration;
using Player;
using SNetwork;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HawChow.StackProMax;

[HarmonyPatch(typeof(LG_PickupItem_Sync), "AttemptInteract")]
internal static class PickupStackPatch
{
	[HarmonyPrefix]
	private static bool Prefix(LG_PickupItem_Sync __instance, pPickupItemInteraction interaction)
	{
		if (!Plugin.IsHost())
		{
			return true;
		}
		Plugin.TryReloadConfig();
		try
		{
			if ((Object)(object)__instance == (Object)null || (int)interaction.type != 0)
			{
				return true;
			}
			Item item = __instance.item;
			if ((Object)(object)item == (Object)null)
			{
				return true;
			}
			InventorySlot slot = item.pItemData.slot;
			StackKind stackKind = (((int)slot == 4) ? StackKind.ResourcePack : (((int)slot == 5) ? StackKind.Consumable : StackKind.None));
			bool value;
			switch (stackKind)
			{
			case StackKind.None:
				return true;
			default:
				value = Plugin.ConsumablesEnabled.Value;
				break;
			case StackKind.ResourcePack:
				value = Plugin.ResourcePacksEnabled.Value;
				break;
			}
			bool flag = value;
			if (!flag)
			{
				return true;
			}
			int stackLimit = ((stackKind == StackKind.ResourcePack) ? Plugin.ResourcePackStackLimit.Value : Plugin.ConsumableStackLimit.Value);
			SNet_Player val = null;
			if (!interaction.pPlayer.TryGetPlayer(out val) || (Object)(object)val == (Object)null || !val.HasCharacterSlot)
			{
				return true;
			}
			PlayerBackpack val2 = default(PlayerBackpack);
			if (!PlayerBackpackManager.TryGetBackpack(val, out val2) || val2 == null)
			{
				return true;
			}
			BackpackItem val3 = default(BackpackItem);
			bool flag2 = val2.TryGetBackpackItem(slot, out val3) && val3 != null && (Object)(object)val3.Instance != (Object)null;
			if (!flag2)
			{
				return true;
			}
			Item instance = val3.Instance;
			bool flag3 = instance.pItemData.itemID_gearCRC == item.pItemData.itemID_gearCRC;
			if (!flag3)
			{
				return true;
			}
			PlayerAmmoStorage ammoStorage = val2.AmmoStorage;
			if (ammoStorage == null)
			{
				return true;
			}
			AmmoType val4 = (AmmoType)((stackKind == StackKind.ResourcePack) ? 3 : 5);
			float ammoInPack = ammoStorage.GetAmmoInPack(val4);
			float ammo = item.pItemData.custom.ammo;
			bool isPickupInteraction = (int)interaction.type == 0;
			bool featureEnabled = flag;
			if (!StackPolicy.TryPlan((int)slot, isHost: true, isPickupInteraction, featureEnabled, flag2, flag3, stackLimit, ammoInPack, ammo, out var plan))
			{
				return true;
			}
			pItemData_Custom customData = item.GetCustomData();
			return TryApplyPlan(__instance, val2, instance, val, ammoStorage, slot, item.pItemData.itemID_gearCRC, val4, ammoInPack, customData, plan);
		}
		catch (Exception ex)
		{
			Plugin.LogWarningOnce("Stack evaluation failed before mutation; vanilla pickup continues: " + ex.GetType().Name + ": " + ex.Message);
			return true;
		}
	}

	private static bool TryApplyPlan(LG_PickupItem_Sync sync, PlayerBackpack backpack, Item existingItem, SNet_Player player, PlayerAmmoStorage ammoStorage, InventorySlot inventorySlot, uint itemIdGearCrc, AmmoType ammoType, float originalStoredAmmo, pItemData_Custom originalCustomData, StackPlan plan)
	{
		pItemData_Custom val = originalCustomData;
		val.ammo = plan.PickupAmmo;
		bool flag = false;
		bool flag2 = false;
		bool flag3 = false;
		try
		{
			flag = true;
			sync.SetCustomData(val, true);
			if (plan.RemoveExistingItem)
			{
				flag2 = true;
				PlayerBackpackManager.MasterRemoveItem(existingItem, player);
			}
			else if (plan.OverflowAmmo > 0f)
			{
				flag3 = true;
				ammoStorage.SetAmmo(ammoType, plan.OverflowAmmo);
			}
			return true;
		}
		catch (Exception ex)
		{
			bool flag4 = true;
			if (flag3)
			{
				try
				{
					ammoStorage.SetAmmo(ammoType, originalStoredAmmo);
				}
				catch
				{
					flag4 = false;
				}
			}
			if (flag2)
			{
				try
				{
					BackpackItem val2 = default(BackpackItem);
					if (!backpack.TryGetBackpackItem(inventorySlot, itemIdGearCrc, out val2) || val2 == null || !((Object)(object)val2.Instance != (Object)null))
					{
						PlayerBackpackManager.MasterAddItem(existingItem, player);
					}
				}
				catch
				{
					flag4 = false;
				}
			}
			if (flag)
			{
				try
				{
					sync.SetCustomData(originalCustomData, true);
				}
				catch
				{
					flag4 = false;
				}
			}
			Plugin.LogWarningOnce("Stack transaction failed; vanilla pickup cancelled and rollbackComplete=" + flag4 + " (" + ex.GetType().Name + ": " + ex.Message + ").");
			return false;
		}
	}
}
