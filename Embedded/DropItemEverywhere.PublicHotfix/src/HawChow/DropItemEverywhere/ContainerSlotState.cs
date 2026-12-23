using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes;
using LevelGeneration;
using Player;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HawChow.DropItemEverywhere;

internal sealed class ContainerSlotState
{
	private readonly Dictionary<IntPtr, LG_PickupItem_Sync> _items = new Dictionary<IntPtr, LG_PickupItem_Sync>();

	/// <summary>Unity instance id recorded per tracked item, so a reused native pointer is never mistaken for identity.</summary>
	private readonly Dictionary<IntPtr, int> _instanceIds = new Dictionary<IntPtr, int>();

	internal ResourceContainerSlot Marker { get; }

	internal LG_WeakResourceContainer Container { get; }

	internal LG_ResourceContainer_Storage Storage { get; }

	internal StorageSlot StorageSlot { get; }

	internal int SlotIndex { get; }

	internal IEnumerable<LG_PickupItem_Sync> Items => _items.Values;

	internal bool IsOpen
	{
		get
		{
			//IL_0042: Unknown result type (might be due to invalid IL or missing references)
			//IL_0048: Invalid comparison between Unknown and I4
			if ((Object)(object)Container == (Object)null)
			{
				return false;
			}
			if (Container.ISOpen)
			{
				return true;
			}
			iResourceContainerGraphics graphics = Container.m_graphics;
			LG_WeakResourceContainer_Graphics val = ((graphics == null) ? null : ((Il2CppObjectBase)graphics).TryCast<LG_WeakResourceContainer_Graphics>());
			if ((Object)(object)val != (Object)null)
			{
				return (int)val.m_status == 3;
			}
			return false;
		}
	}

	internal bool HasAnyAnchor
	{
		get
		{
			if (StorageSlot != null)
			{
				if (!((Object)(object)StorageSlot.ResourcePack != (Object)null) && !((Object)(object)StorageSlot.Consumable != (Object)null))
				{
					return (Object)(object)StorageSlot.Keycard != (Object)null;
				}
				return true;
			}
			return false;
		}
	}

	internal ContainerSlotState(ResourceContainerSlot marker, LG_WeakResourceContainer container, LG_ResourceContainer_Storage storage, StorageSlot slot, int slotIndex)
	{
		Marker = marker;
		Container = container;
		Storage = storage;
		StorageSlot = slot;
		SlotIndex = slotIndex;
	}

	internal bool TryGetAnchor(InventorySlot inventorySlot, out Transform anchor)
	{
		//IL_0000: Unknown result type (might be due to invalid IL or missing references)
		//IL_0002: Expected I4, but got Unknown
		switch ((int)inventorySlot)
		{
		case 4:
		{
			StorageSlot storageSlot3 = StorageSlot;
			anchor = ((storageSlot3 != null) ? storageSlot3.ResourcePack : null);
			return (Object)(object)anchor != (Object)null;
		}
		case 5:
		{
			StorageSlot storageSlot2 = StorageSlot;
			anchor = ((storageSlot2 != null) ? storageSlot2.Consumable : null);
			return (Object)(object)anchor != (Object)null;
		}
		case 7:
		{
			StorageSlot storageSlot = StorageSlot;
			anchor = ((storageSlot != null) ? storageSlot.Keycard : null);
			return (Object)(object)anchor != (Object)null;
		}
		default:
			anchor = null;
			return false;
		}
	}

	internal Transform GetAnchor(InventorySlot inventorySlot)
	{
		//IL_0001: Unknown result type (might be due to invalid IL or missing references)
		if (!TryGetAnchor(inventorySlot, out var anchor))
		{
			return null;
		}
		return anchor;
	}

	internal bool IsEmptyFor(LG_PickupItem_Sync itemBeingPlaced = null)
	{
		//IL_0032: Unknown result type (might be due to invalid IL or missing references)
		//IL_0037: Unknown result type (might be due to invalid IL or missing references)
		foreach (KeyValuePair<IntPtr, LG_PickupItem_Sync> item in _items)
		{
			LG_PickupItem_Sync value = item.Value;
			if ((Object)(object)value == (Object)null || (Object)(object)value == (Object)(object)itemBeingPlaced)
			{
				continue;
			}
			try
			{
				if ((int)value.GetCurrentState().status == 0)
				{
					return false;
				}
			}
			catch (Exception)
			{
			}
		}
		StorageSlot storageSlot = StorageSlot;
		if (!AnchorContainsItem((storageSlot != null) ? storageSlot.ResourcePack : null, itemBeingPlaced))
		{
			StorageSlot storageSlot2 = StorageSlot;
			if (!AnchorContainsItem((storageSlot2 != null) ? storageSlot2.Consumable : null, itemBeingPlaced))
			{
				StorageSlot storageSlot3 = StorageSlot;
				return !AnchorContainsItem((storageSlot3 != null) ? storageSlot3.Keycard : null, itemBeingPlaced);
			}
		}
		return false;
	}

	internal void ClearItems()
	{
		_items.Clear();
		_instanceIds.Clear();
	}

	internal void Track(LG_PickupItem_Sync item)
	{
		if (!((Object)(object)item == (Object)null))
		{
			IntPtr pointer = ((Il2CppObjectBase)item).Pointer;
			_items[pointer] = item;
			_instanceIds[pointer] = ((Object)item).GetInstanceID();
		}
	}

	internal void Remove(LG_PickupItem_Sync item)
	{
		if ((Object)(object)item != (Object)null)
		{
			RemoveByPointer(((Il2CppObjectBase)item).Pointer);
		}
	}

	internal void RemoveByPointer(IntPtr pointer)
	{
		_items.Remove(pointer);
		_instanceIds.Remove(pointer);
	}

	/// <summary>
	/// True only when this slot recorded exactly this object. The native pointer alone is not an identity: the runtime
	/// reuses pointers, so a destroyed object's slot must never be handed to the object that now lives at that address.
	/// </summary>
	internal bool IsTrackedInstance(IntPtr pointer, int instanceId)
	{
		if (!_instanceIds.TryGetValue(pointer, out var value))
		{
			return false;
		}
		return value == instanceId && _items.ContainsKey(pointer);
	}


	internal string Describe(InventorySlot inventorySlot)
	{
		//IL_007a: Unknown result type (might be due to invalid IL or missing references)
		Transform anchor;
		return $"slot={SlotIndex} locker={(Object)(object)Container != (Object)null && Container.m_isLocker} open={IsOpen} anchor={TryGetAnchor(inventorySlot, out anchor)} empty={IsEmptyFor()}";
	}

	private bool AnchorContainsItem(Transform anchor, LG_PickupItem_Sync itemBeingPlaced)
	{
		//IL_0052: Unknown result type (might be due to invalid IL or missing references)
		//IL_0057: Unknown result type (might be due to invalid IL or missing references)
		if ((Object)(object)anchor == (Object)null)
		{
			return false;
		}
		foreach (ItemInLevel componentsInChild in ((Component)anchor).GetComponentsInChildren<ItemInLevel>(true))
		{
			if ((Object)(object)componentsInChild == (Object)null)
			{
				continue;
			}
			try
			{
				iPickupItemSync syncComponent = componentsInChild.GetSyncComponent();
				LG_PickupItem_Sync val = ((syncComponent == null) ? null : ((Il2CppObjectBase)syncComponent).TryCast<LG_PickupItem_Sync>());
				if ((Object)(object)val != (Object)null && (Object)(object)val != (Object)(object)itemBeingPlaced && (int)val.GetCurrentState().status == 0)
				{
					return true;
				}
			}
			catch (Exception)
			{
			}
		}
		return false;
	}
}
