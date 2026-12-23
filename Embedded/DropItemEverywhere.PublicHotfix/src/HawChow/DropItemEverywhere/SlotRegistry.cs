using System;
using System.Collections.Generic;
using BepInEx.Logging;
using CullingSystem;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using LevelGeneration;
using Player;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HawChow.DropItemEverywhere;

/// <summary>
/// Per-call carrier for the Harmony <c>__state</c>: the culler bucket the item was in *before* the native state change.
/// The game moves the item between culler nodes and leaves the bucket it left behind dirty, so the postfix needs the
/// pre-call bucket to refresh it even when the item has no bucket any more.
/// </summary>
internal readonly struct PickupStateChangeScope
{
	internal readonly C_CullBucket Bucket;

	internal PickupStateChangeScope(C_CullBucket bucket)
	{
		Bucket = bucket;
	}
}

internal static class SlotRegistry
{
	private readonly struct SlotGeometry
	{
		internal readonly Vector3 LocalPosition;

		internal readonly Vector3 LocalScale;

		internal SlotGeometry(Vector3 localPosition, Vector3 localScale)
		{
			//IL_0001: Unknown result type (might be due to invalid IL or missing references)
			//IL_0002: Unknown result type (might be due to invalid IL or missing references)
			//IL_0008: Unknown result type (might be due to invalid IL or missing references)
			//IL_0009: Unknown result type (might be due to invalid IL or missing references)
			LocalPosition = localPosition;
			LocalScale = localScale;
		}
	}

	private static readonly SlotGeometry[] LockerSlots = new SlotGeometry[6]
	{
		new SlotGeometry(new Vector3(-0.724f, -0.252f, 1.754f), new Vector3(0.42f, 0.433f, 0.3f)),
		new SlotGeometry(new Vector3(-0.672f, -0.252f, 1.454f), new Vector3(0.5f, 0.433f, 0.25f)),
		new SlotGeometry(new Vector3(-0.672f, -0.252f, 1.154f), new Vector3(0.5f, 0.433f, 0.25f)),
		new SlotGeometry(new Vector3(-0.672f, -0.252f, 0.854f), new Vector3(0.5f, 0.433f, 0.25f)),
		new SlotGeometry(new Vector3(-0.672f, -0.252f, 0.354f), new Vector3(0.5f, 0.433f, 0.67f)),
		new SlotGeometry(new Vector3(-0.276f, -0.252f, 1.754f), new Vector3(0.42f, 0.433f, 0.3f))
	};

	private static readonly SlotGeometry[] BoxSlots = new SlotGeometry[3]
	{
		new SlotGeometry(new Vector3(0.009f, 0f, 0.163f), new Vector3(0.33f, 0.54f, 0.323f)),
		new SlotGeometry(new Vector3(-0.343f, 0f, 0.163f), new Vector3(0.34f, 0.54f, 0.323f)),
		new SlotGeometry(new Vector3(0.358f, 0f, 0.163f), new Vector3(0.33f, 0.54f, 0.323f))
	};

	private static readonly Dictionary<IntPtr, ContainerSlotState> StatesByMarker = new Dictionary<IntPtr, ContainerSlotState>();

	private static readonly Dictionary<IntPtr, List<ContainerSlotState>> StatesByContainer = new Dictionary<IntPtr, List<ContainerSlotState>>();

	private static readonly Dictionary<IntPtr, ContainerSlotState> StatesByItem = new Dictionary<IntPtr, ContainerSlotState>();

	private static int _containersLogged;

	private static bool _cullRefreshFailureReported;

	private static bool _scopeFailureReported;

	// Level-teardown guard. Global.OnLevelCleanup is the game's own end-of-level entry point (GTFO-API raises its
	// LevelAPI.LevelCleanup from a postfix on the same method), so nothing may create a new claim while it runs: a
	// record written there survives into the next level as a lease on an object the game already collected.
	private static bool _levelCleanupInProgress;

	private static int _levelCleanupSlots;

	private static int _levelCleanupItems;

	private static int _levelCleanupAliveItems;

	// Snapshot exact slot ownership before native teardown can unregister the markers.
	private static readonly List<ContainerSlotState> _teardownStates = new List<ContainerSlotState>();

	private static readonly List<LG_PickupItem_Sync> _teardownItems = new List<LG_PickupItem_Sync>();

	private static readonly List<int> _teardownInstanceIds = new List<int>();

	private static readonly List<ResourceContainerSlot> _teardownMarkers = new List<ResourceContainerSlot>();

	private static readonly List<LG_WeakResourceContainer> _teardownContainers = new List<LG_WeakResourceContainer>();

	/// <summary>True while the game's own end-of-level entry point runs; no new claim may be created then.</summary>
	internal static bool LevelCleanupInProgress => _levelCleanupInProgress;

	internal static int InteractionLayerMask
	{
		get
		{
			if (LayerManager.LAYER_INTERACTION < 0)
			{
				return 0;
			}
			return 1 << LayerManager.LAYER_INTERACTION;
		}
	}

	internal static void CreateSlots(LG_WeakResourceContainer container)
	{
		//IL_0232: Unknown result type (might be due to invalid IL or missing references)
		//IL_0237: Unknown result type (might be due to invalid IL or missing references)
		//IL_023f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0251: Unknown result type (might be due to invalid IL or missing references)
		//IL_0260: Unknown result type (might be due to invalid IL or missing references)
		//IL_026a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0270: Unknown result type (might be due to invalid IL or missing references)
		//IL_027a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0289: Unknown result type (might be due to invalid IL or missing references)
		//IL_0293: Unknown result type (might be due to invalid IL or missing references)
		if (_levelCleanupInProgress)
		{
			// The level is being torn down: a slot built now would be a claim on objects the game is collecting.
			return;
		}
		if ((Object)(object)container == (Object)null || container.m_storage == null || container.m_sync == null)
		{
			Plugin.Diag($"container Setup skipped: null container/storage/sync (container={(Object)(object)container != (Object)null}).");
			return;
		}
		IntPtr pointer = ((Il2CppObjectBase)container).Pointer;
		if (StatesByContainer.TryGetValue(pointer, out var value) && value.Count > 0)
		{
			ContainerSlotState containerSlotState = value[0];
			if ((Object)(object)containerSlotState.Container != (Object)null && ((Il2CppObjectBase)containerSlotState.Container).Pointer == pointer && (Object)(object)containerSlotState.Marker != (Object)null && ((Il2CppObjectBase)containerSlotState.Marker).Pointer != IntPtr.Zero)
			{
				return;
			}
			StatesByContainer.Remove(pointer);
			Plugin.Diag("container slot registry held stale entries for a reused container pointer; rebuilding that container's slots.");
		}
		LG_ResourceContainer_Storage val = ((Il2CppObjectBase)container.m_storage).TryCast<LG_ResourceContainer_Storage>();
		LG_ResourceContainer_Sync val2 = ((Il2CppObjectBase)container.m_sync).TryCast<LG_ResourceContainer_Sync>();
		if ((Object)(object)val == (Object)null || (Object)(object)val2 == (Object)null || val.m_storageSlots == null)
		{
			Plugin.Diag($"container Setup skipped: storage={(Object)(object)val != (Object)null} sync={(Object)(object)val2 != (Object)null} slots={((val != null) ? val.m_storageSlots : null) != null}.");
			return;
		}
		int lAYER_INTERACTION = LayerManager.LAYER_INTERACTION;
		if (lAYER_INTERACTION < 0)
		{
			Plugin.Logger.LogError((object)"GTFO LAYER_INTERACTION is unavailable; container slots were not created.");
			return;
		}
		SlotGeometry[] array = (container.m_isLocker ? LockerSlots : BoxSlots);
		int num = Math.Min(((Il2CppArrayBase<StorageSlot>)(object)val.m_storageSlots).Length, array.Length);
		List<ContainerSlotState> list = new List<ContainerSlotState>(num);
		StatesByContainer[pointer] = list;
		int num2 = 0;
		for (int i = 0; i < num; i++)
		{
			StorageSlot val3 = ((Il2CppArrayBase<StorageSlot>)(object)val.m_storageSlots)[i];
			if (val3 != null)
			{
				GameObject val4 = new GameObject($"DropItemEverywhere_Slot_{i}")
				{
					layer = lAYER_INTERACTION
				};
				val4.transform.SetParent(((Component)container).transform, false);
				val4.transform.localPosition = array[i].LocalPosition;
				val4.transform.localRotation = Quaternion.identity;
				// The slot marker keeps the container's scale: the trigger geometry lives on the BoxCollider instead of the
				// transform. Scaling the marker also scaled anything later parented under it (the stored pickups); the
				// collider size gives the same world-space trigger volume without that inherited scale.
				BoxCollider val5 = val4.AddComponent<BoxCollider>();
				((Collider)val5).isTrigger = true;
				val5.size = array[i].LocalScale;
				ResourceContainerSlot resourceContainerSlot = val4.AddComponent<ResourceContainerSlot>();
				ContainerSlotState containerSlotState2 = new ContainerSlotState(resourceContainerSlot, container, val, val3, i);
				StatesByMarker[((Il2CppObjectBase)resourceContainerSlot).Pointer] = containerSlotState2;
				list.Add(containerSlotState2);
				num2++;
			}
		}
		if (_containersLogged < 8)
		{
			_containersLogged++;
			Plugin.Diag($"container slots created: locker={container.m_isLocker} slots={num} created={num2} layer={lAYER_INTERACTION}. anchors[s0]={((num > 0) ? ContainerSlotStateSummary(list) : "n/a")}");
		}
		foreach (LG_PickupItem_Sync componentsInChild in ((Component)container).GetComponentsInChildren<LG_PickupItem_Sync>(true))
		{
			OnItemSetup(componentsInChild);
		}
	}

	private static string ContainerSlotStateSummary(List<ContainerSlotState> states)
	{
		if (states.Count == 0)
		{
			return "none";
		}
		ContainerSlotState containerSlotState = states[0];
		return $"pack={(Object)(object)containerSlotState.StorageSlot.ResourcePack != (Object)null} consumable={(Object)(object)containerSlotState.StorageSlot.Consumable != (Object)null} keycard={(Object)(object)containerSlotState.StorageSlot.Keycard != (Object)null}";
	}

	internal static bool TryGetState(ResourceContainerSlot marker, out ContainerSlotState state)
	{
		state = null;
		if ((Object)(object)marker == (Object)null)
		{
			return false;
		}
		return StatesByMarker.TryGetValue(((Il2CppObjectBase)marker).Pointer, out state);
	}

	internal static bool TryGetSlotTarget(PlayerAgent player, out ContainerSlotState state, out RaycastHit hit)
	{
		//IL_0004: Unknown result type (might be due to invalid IL or missing references)
		//IL_004c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0057: Unknown result type (might be due to invalid IL or missing references)
		state = null;
		hit = default(RaycastHit);
		int interactionLayerMask = InteractionLayerMask;
		if ((Object)(object)player == (Object)null || (Object)(object)player.FPSCamera == (Object)null || interactionLayerMask == 0)
		{
			return false;
		}
		float num = Mathf.Clamp(Plugin.ContainerReachMeters.Value, 0.25f, 5f);
		if (!Physics.Raycast(player.FPSCamera.Position, player.FPSCamera.Forward, out hit, num, interactionLayerMask, (QueryTriggerInteraction)2) || (Object)(object)hit.collider == (Object)null)
		{
			return false;
		}
		return TryGetState(((Component)hit.collider).GetComponent<ResourceContainerSlot>(), out state);
	}

	internal static bool IsAnySlotTargeted(PlayerAgent player)
	{
		ContainerSlotState state;
		RaycastHit hit;
		return TryGetSlotTarget(player, out state, out hit);
	}

	internal static bool TryFindAt(Vector3 position, out ContainerSlotState state)
	{
		//IL_000e: Unknown result type (might be due to invalid IL or missing references)
		state = null;
		int interactionLayerMask = InteractionLayerMask;
		if (interactionLayerMask == 0)
		{
			return false;
		}
		foreach (Collider item in (Il2CppArrayBase<Collider>)(object)Physics.OverlapSphere(position, 0.025f, interactionLayerMask, (QueryTriggerInteraction)2))
		{
			if (!((Object)(object)item == (Object)null) && TryGetState(((Component)item).GetComponent<ResourceContainerSlot>(), out state))
			{
				return true;
			}
		}
		state = null;
		return false;
	}

	internal static bool TryFindForItem(LG_PickupItem_Sync item, Vector3 statePosition, out ContainerSlotState state)
	{
		//IL_002b: Unknown result type (might be due to invalid IL or missing references)
		state = null;
		if ((Object)(object)item == (Object)null)
		{
			return false;
		}
		IntPtr pointer = ((Il2CppObjectBase)item).Pointer;
		int instanceId = ((Object)item).GetInstanceID();
		bool hasRecord = StatesByItem.TryGetValue(pointer, out var value);
		bool recordOwned = hasRecord && value != null && value.IsTrackedInstance(pointer, instanceId);
		bool positionFinite = SlotOwnershipPolicy.IsFinitePlacementPosition(statePosition.x, statePosition.y, statePosition.z);
		ContainerSlotState hit = null;
		bool hasHit = positionFinite && TryFindAt(statePosition, out hit);
		switch (SlotOwnershipPolicy.ResolveSlotLookup(positionFinite, hasHit, hasHit && recordOwned && hit == value))
		{
		case SlotOwnershipPolicy.SlotLookupVerdict.UseRecorded:
		case SlotOwnershipPolicy.SlotLookupVerdict.RecordedFallback:
			if (recordOwned)
			{
				state = value;
				return true;
			}
			break;
		case SlotOwnershipPolicy.SlotLookupVerdict.UseActualHit:
			// The item really overlaps a different slot now, so the old record is dropped as bookkeeping only; the new
			// slot's occupancy is decided by the normal empty-slot rule in the caller.
			if (hasRecord)
			{
				ForgetRecord(pointer, value);
			}
			state = hit;
			return true;
		}
		if (recordOwned)
		{
			Plugin.Diag("released a stale container-slot lease: the item no longer overlaps that slot.");
			ReleaseLeaseOwnership(value, item);
		}
		else if (hasRecord)
		{
			// A different object lives at that pointer now (reused pointer). Only this mod's bookkeeping is dropped - no
			// container field or parent of the new instance is ever written.
			ForgetRecord(pointer, value);
		}
		return false;
	}

	internal static void RescanAfterRecall()
	{
		if (_levelCleanupInProgress)
		{
			return;
		}
		// Everything this mod claimed before the recall is re-derived from the live world below. A lease is only kept as a
		// candidate for release while it is provably the same instance; the release itself additionally needs the exact
		// recorded storage pointer, so a container the game (or another mod) owns is never touched. The old recorded slot
		// is snapshotted too, so a claim the rescan does not re-establish can also drop the parent *this mod* set - a
		// stored item left parented to our marker would otherwise follow that container when it moves or is destroyed.
		List<LG_PickupItem_Sync> list = new List<LG_PickupItem_Sync>();
		List<LG_ResourceContainer_Storage> list2 = new List<LG_ResourceContainer_Storage>();
		List<ContainerSlotState> list3 = new List<ContainerSlotState>();
		foreach (KeyValuePair<IntPtr, ContainerSlotState> item in StatesByMarker)
		{
			ContainerSlotState value = item.Value;
			if (value == null)
			{
				continue;
			}
			foreach (LG_PickupItem_Sync item2 in value.Items)
			{
				if (!((Object)(object)item2 == (Object)null) && value.IsTrackedInstance(((Il2CppObjectBase)item2).Pointer, ((Object)item2).GetInstanceID()))
				{
					list.Add(item2);
					list2.Add(value.Storage);
					list3.Add(value);
				}
			}
			value.ClearItems();
		}
		StatesByItem.Clear();
		foreach (LG_PickupItem_Sync item3 in Object.FindObjectsOfType<LG_PickupItem_Sync>())
		{
			if (OnItemSetup(item3))
			{
				// The rescan just re-parented and re-marked this item, so its culler/shadow buffer is stale by definition.
				RefreshCullingAfterStateChange(item3, null);
			}
		}
		int num = 0;
		int num2 = 0;
		for (int i = 0; i < list.Count; i++)
		{
			LG_PickupItem_Sync val = list[i];
			if ((Object)(object)val == (Object)null)
			{
				continue;
			}
			IntPtr pointer = ((Il2CppObjectBase)val).Pointer;
			bool reClaimed = StatesByItem.TryGetValue(pointer, out var value2) && value2 != null && value2.IsTrackedInstance(pointer, ((Object)val).GetInstanceID());
			bool flag = ClearStoredInContainerIfOwned(val, list2[i], instanceMatches: true, reClaimed);
			// Only the very same instance that the rescan did not re-claim, and only while its parent is still the marker
			// this mod set (DetachFromSlot checks that and keeps the world pose). Another parent - native, or a slot the
			// rescan re-established - is never touched, and the container field is not wiped just because it is non-null.
			bool flag2 = !reClaimed && DetachFromSlot(list3[i], val);
			if (flag || flag2)
			{
				num += (flag ? 1 : 0);
				num2 += (flag2 ? 1 : 0);
				// Un-hooked from its slot, so its culler/shadow buffer has to be refreshed as well.
				RefreshCullingAfterStateChange(val, null);
			}
		}
		Plugin.Diag($"container slot registry rebuilt after recall ({StatesByMarker.Count} slots, {StatesByItem.Count} stored items, {num} stale container claims released, {num2} stale slot parents released).");
	}

	internal static void Unregister(ResourceContainerSlot marker)
	{
		if ((Object)(object)marker == (Object)null)
		{
			return;
		}
		IntPtr pointer = ((Il2CppObjectBase)marker).Pointer;
		if (!StatesByMarker.TryGetValue(pointer, out var value))
		{
			return;
		}
		StatesByMarker.Remove(pointer);
		if ((Object)(object)value.Container != (Object)null)
		{
			IntPtr pointer2 = ((Il2CppObjectBase)value.Container).Pointer;
			if (StatesByContainer.TryGetValue(pointer2, out var value2))
			{
				value2.Remove(value);
				if (value2.Count == 0)
				{
					StatesByContainer.Remove(pointer2);
				}
			}
		}
		foreach (LG_PickupItem_Sync item in value.Items)
		{
			if ((Object)(object)item != (Object)null)
			{
				StatesByItem.Remove(((Il2CppObjectBase)item).Pointer);
			}
		}
		value.ClearItems();
	}

	internal static void OnStorageContentSpawned(LG_ResourceContainer_Storage storage)
	{
		if ((Object)(object)storage == (Object)null)
		{
			return;
		}
		foreach (LG_PickupItem_Sync componentsInChild in ((Component)storage).GetComponentsInChildren<LG_PickupItem_Sync>(true))
		{
			OnItemSetup(componentsInChild);
		}
	}

	internal static bool OnItemSetup(LG_PickupItem_Sync item)
	{
		if (_levelCleanupInProgress)
		{
			return false;
		}
		//IL_000a: Unknown result type (might be due to invalid IL or missing references)
		//IL_000f: Unknown result type (might be due to invalid IL or missing references)
		//IL_001d: Unknown result type (might be due to invalid IL or missing references)
		//IL_003b: Unknown result type (might be due to invalid IL or missing references)
		if (!((Object)(object)item == (Object)null) && (int)item.GetCurrentState().status == 0 && TryFindAt(((Component)item).transform.position, out var state) && ItemDropper.TryGetInventorySlot(item.item, out var inventorySlot) && state.TryGetAnchor(inventorySlot, out var _))
		{
			TrackItem(state, item);
			MarkStoredInContainer(item, state);
			ParentToSlot(state, item);
			return true;
		}
		return false;
	}

	internal static void BeforeItemStateChange(LG_PickupItem_Sync item, pPickupItemState newState)
	{
		//IL_0009: Unknown result type (might be due to invalid IL or missing references)
		//IL_0012: Unknown result type (might be due to invalid IL or missing references)
		//IL_0013: Unknown result type (might be due to invalid IL or missing references)
		//IL_0019: Invalid comparison between Unknown and I4
		//IL_0028: Unknown result type (might be due to invalid IL or missing references)
		//IL_0029: Unknown result type (might be due to invalid IL or missing references)
		//IL_0030: Unknown result type (might be due to invalid IL or missing references)
		//IL_0031: Unknown result type (might be due to invalid IL or missing references)
		//IL_0036: Unknown result type (might be due to invalid IL or missing references)
		//IL_0054: Unknown result type (might be due to invalid IL or missing references)
		if (!((Object)(object)item == (Object)null) && !newState.updateCustomDataOnly)
		{
			ContainerSlotState state;
			InventorySlot inventorySlot;
			Transform anchor;
			if ((int)newState.status == 1)
			{
				// Only a claim this mod itself holds is released, and only while it is provably ours: same instance and
				// the item's container pointer is exactly the storage that was recorded. A container the game (or another
				// mod) owns is left alone, so a real container item can still be picked up normally.
				LG_ResourceContainer_Storage storage;
				if (TryGetLeaseStorage(item, out storage))
				{
					ClearStoredInContainerIfOwned(item, storage, instanceMatches: true, reClaimed: false);
				}
				RemoveItem(item);
			}
			else if ((int)newState.status == 0 && TryFindAt(newState.placement.position, out state) && ItemDropper.TryGetInventorySlot(item.item, out inventorySlot) && state.TryGetAnchor(inventorySlot, out anchor) && state.IsEmptyFor(item))
			{
				TrackItem(state, item);
				MarkStoredInContainer(item, state);
			}
		}
	}

	internal static bool AfterItemStateChange(LG_PickupItem_Sync item, pPickupItemState newState)
	{
		//IL_0009: Unknown result type (might be due to invalid IL or missing references)
		//IL_0012: Unknown result type (might be due to invalid IL or missing references)
		//IL_0013: Unknown result type (might be due to invalid IL or missing references)
		//IL_0019: Expected I4, but got Unknown
		if ((Object)(object)item == (Object)null || newState.updateCustomDataOnly)
		{
			return false;
		}
		int num = (int)newState.status;
		if (num == 0)
		{
			if (!TryFindForItem(item, newState.placement.position, out var state))
			{
				return false;
			}
			// The slot-empty rule is never bypassed: an occupied slot stays occupied, whatever the record says.
			if (!state.IsEmptyFor(item))
			{
				return false;
			}
			TrackItem(state, item);
			MarkStoredInContainer(item, state);
			ParentToSlot(state, item);
			return true;
		}
		if (num == 1)
		{
			// BeforeItemStateChange already released this mod's claim - and the container ownership, guarded by the
			// lease - so the post-sync pass only has to keep the bookkeeping clean. "Was involved" is reported by the
			// Harmony __state captured before the native call, because the prefix has already removed the record here.
			RemoveItem(item);
			return false;
		}
		return false;
	}

	internal static void OnItemDestroyed(LG_PickupItem_Sync item)
	{
		RemoveItem(item);
	}

	private static void TrackItem(ContainerSlotState state, LG_PickupItem_Sync item)
	{
		if (state != null && !((Object)(object)item == (Object)null))
		{
			IntPtr pointer = ((Il2CppObjectBase)item).Pointer;
			if (StatesByItem.TryGetValue(pointer, out var value) && value != state)
			{
				value.Remove(item);
			}
			state.Track(item);
			StatesByItem[pointer] = state;
		}
	}

	private static void RemoveItem(LG_PickupItem_Sync item)
	{
		if (!((Object)(object)item == (Object)null))
		{
			IntPtr pointer = ((Il2CppObjectBase)item).Pointer;
			if (StatesByItem.TryGetValue(pointer, out var value))
			{
				StatesByItem.Remove(pointer);
				value.Remove(item);
			}
		}
	}

	private static void MarkStoredInContainer(LG_PickupItem_Sync item, ContainerSlotState state)
	{
		ItemInLevel itemInLevel = GetItemInLevel(item);
		if ((Object)(object)itemInLevel != (Object)null && state != null && (Object)(object)state.Storage != (Object)null)
		{
			itemInLevel.container = state.Storage;
		}
	}

	private static void ParentToSlot(ContainerSlotState state, LG_PickupItem_Sync item)
	{
		if (state != null && !((Object)(object)item == (Object)null) && !((Object)(object)state.Marker == (Object)null))
		{
			Transform transform = ((Component)item).transform;
			if ((Object)(object)transform.parent != (Object)(object)((Component)state.Marker).transform)
			{
				transform.SetParent(((Component)state.Marker).transform, true);
			}
		}
	}

	/// <summary>
	/// The bucket the item is in now is refreshed, and so is the bucket it was in before this native call: the game moves
	/// a pickup between culler nodes on a state change and the bucket it left keeps a stale node entry until something
	/// marks it dirty. Only this one item is touched, only on a state change (never per frame), and a missing culler or a
	/// null bucket is simply tolerated - the game keeps whatever it set.
	/// </summary>
	internal static void RefreshCullingAfterStateChange(LG_PickupItem_Sync item, C_CullBucket priorBucket)
	{
		try
		{
			if ((Object)(object)item == (Object)null)
			{
				return;
			}
			C_CullBucket val = TryGetCullBucket(item);
			bool currentUsable = IsBucketUsable(val);
			// Fixed coverage: every state change refreshes the bucket the item is in *now*, including the same-bucket
			// case (upstream Post_OnStateChange does the same). Skipping it was the original hole.
			if (SlotOwnershipPolicy.ShouldRefreshCulling(currentUsable, false))
			{
				MarkBucketDirty(val);
			}
			bool priorUsable = IsBucketUsable(priorBucket);
			bool sameBucket = currentUsable && priorUsable && SlotOwnershipPolicy.SameBucket(((Il2CppObjectBase)val).Pointer, ((Il2CppObjectBase)priorBucket).Pointer);
			// The game left a stale node entry in the bucket the pickup just left; refresh it once, never twice.
			if (SlotOwnershipPolicy.ShouldRefreshCulling(false, priorUsable && !sameBucket))
			{
				MarkBucketDirty(priorBucket);
			}
		}
		catch (Exception ex)
		{
			if (!_cullRefreshFailureReported)
			{
				_cullRefreshFailureReported = true;
				ManualLogSource logger = Plugin.Logger;
				if (logger != null)
				{
					logger.LogError((object)("Failed to refresh the item culler after a container-slot state change; the item stays as the game left it: " + ex));
				}
			}
		}
	}

	private static void MarkBucketDirty(C_CullBucket bucket)
	{
		if (bucket != null)
		{
			bucket.NeedsShadowRefresh = true;
			bucket.SetDirtyCMDBuffer();
		}
	}

	/// <summary>
	/// Liveness of a culler bucket. <c>C_CullBucket : C_Cullable : Il2CppSystem.Object</c> - it is *not* a UnityEngine.Object,
	/// so there is no Unity fake-null and no hard cast to one: only the wrapper and its native pointer are checked, and a
	/// bucket that dies between the check and the write is caught by the caller's per-item try/catch.
	/// </summary>
	private static bool IsBucketUsable(C_CullBucket bucket)
	{
		return bucket != null && ((Il2CppObjectBase)bucket).Pointer != IntPtr.Zero;
	}

	private static C_CullBucket TryGetCullBucket(LG_PickupItem_Sync item)
	{
		if ((Object)(object)item == (Object)null)
		{
			return null;
		}
		ItemCuller culler = ((Component)item).GetComponent<ItemCuller>();
		if ((Object)(object)culler == (Object)null)
		{
			return null;
		}
		return culler.CullBucket;
	}

	/// <summary>
	/// Snapshot taken before the native state change: the culler bucket the item is in right now. The postfix needs it
	/// because the game may move the pickup out of that bucket (or into another one) during the call, and the bucket it
	/// left keeps a stale node entry until something marks it dirty.
	/// </summary>
	internal static PickupStateChangeScope CaptureScope(LG_PickupItem_Sync item)
	{
		C_CullBucket bucket = null;
		try
		{
			if (!((Object)(object)item == (Object)null))
			{
				bucket = TryGetCullBucket(item);
			}
		}
		catch (Exception ex)
		{
			ReportScopeFailure(ex);
		}
		return new PickupStateChangeScope(bucket);
	}

	private static void ReportScopeFailure(Exception exception)
	{
		if (!_scopeFailureReported)
		{
			_scopeFailureReported = true;
			ManualLogSource logger = Plugin.Logger;
			if (logger != null)
			{
				logger.LogError((object)("Failed to capture the pre-sync container-slot scope; that state change keeps the vanilla behaviour: " + exception));
			}
		}
	}

	private static bool TryGetLeaseStorage(LG_PickupItem_Sync item, out LG_ResourceContainer_Storage storage)
	{
		storage = null;
		if ((Object)(object)item == (Object)null)
		{
			return false;
		}
		IntPtr pointer = ((Il2CppObjectBase)item).Pointer;
		if (!StatesByItem.TryGetValue(pointer, out var value) || value == null || !value.IsTrackedInstance(pointer, ((Object)item).GetInstanceID()))
		{
			return false;
		}
		storage = value.Storage;
		return true;
	}

	private static void ForgetRecord(IntPtr pointer, ContainerSlotState recorded)
	{
		if (StatesByItem.TryGetValue(pointer, out var value) && (recorded == null || value == recorded))
		{
			StatesByItem.Remove(pointer);
		}
		if (recorded != null)
		{
			recorded.RemoveByPointer(pointer);
		}
	}

	private static void ReleaseLeaseOwnership(ContainerSlotState recorded, LG_PickupItem_Sync item)
	{
		if (recorded == null || (Object)(object)item == (Object)null)
		{
			return;
		}
		IntPtr pointer = ((Il2CppObjectBase)item).Pointer;
		bool instanceMatches = recorded.IsTrackedInstance(pointer, ((Object)item).GetInstanceID());
		ForgetRecord(pointer, recorded);
		ClearStoredInContainerIfOwned(item, recorded.Storage, instanceMatches, reClaimed: false);
		if (instanceMatches)
		{
			DetachFromSlot(recorded, item);
		}
	}

	private static bool ClearStoredInContainerIfOwned(LG_PickupItem_Sync item, LG_ResourceContainer_Storage storage, bool instanceMatches, bool reClaimed)
	{
		ItemInLevel itemInLevel = GetItemInLevel(item);
		if ((Object)(object)itemInLevel == (Object)null)
		{
			return false;
		}
		Il2CppObjectBase container = itemInLevel.container;
		IntPtr currentContainer = ((container == null) ? IntPtr.Zero : container.Pointer);
		IntPtr recordedStorage = (((Object)(object)storage == (Object)null) ? IntPtr.Zero : ((Il2CppObjectBase)storage).Pointer);
		if (!SlotOwnershipPolicy.ShouldReleaseStaleOwnership(instanceMatches, reClaimed, currentContainer, recordedStorage))
		{
			return false;
		}
		itemInLevel.container = null;
		return true;
	}

	private static bool DetachFromSlot(ContainerSlotState recorded, LG_PickupItem_Sync item)
	{
		if (recorded == null || (Object)(object)item == (Object)null || (Object)(object)recorded.Marker == (Object)null)
		{
			return false;
		}
		Transform transform = ((Component)item).transform;
		if (!((Object)(object)transform.parent == (Object)(object)((Component)recorded.Marker).transform))
		{
			return false;
		}
		// worldPositionStays: the item keeps its pose, only this mod's own parent is dropped.
		transform.SetParent(null, true);
		return true;
	}

	private static ItemInLevel GetItemInLevel(LG_PickupItem_Sync item)
	{
		if ((Object)(object)item == (Object)null || (Object)(object)item.item == (Object)null)
		{
			return null;
		}
		return ((Il2CppObjectBase)item.item).TryCast<ItemInLevel>();
	}

	// ------------------------------------------------------------------ level teardown
	// Slot registration includes native spawns. Only the confirmed-placement ledger retires pickup entities.
	// Give any surviving child back to its native container; never turn a slot child into a loose scene root.

	internal static void BeginLevelCleanup()
	{
		_levelCleanupInProgress = true;
		_teardownStates.Clear();
		_teardownItems.Clear();
		_teardownInstanceIds.Clear();
		_teardownMarkers.Clear();
		_teardownContainers.Clear();
		int items = 0;
		foreach (ContainerSlotState state in StatesByMarker.Values)
		{
			if (state == null)
			{
				continue;
			}
			_teardownStates.Add(state);
			foreach (LG_PickupItem_Sync item in state.Items)
			{
				items++;
				if (item == null || !state.IsTrackedInstance(item.Pointer, item.GetInstanceID()))
				{
					continue;
				}
				_teardownItems.Add(item);
				_teardownInstanceIds.Add(((Object)item).GetInstanceID());
				_teardownMarkers.Add(state.Marker);
				_teardownContainers.Add(state.Container);
			}
		}
		_levelCleanupSlots = _teardownStates.Count;
		_levelCleanupItems = items;
		_levelCleanupAliveItems = _teardownItems.Count;
		Plugin.Diag($"level cleanup begins: {_levelCleanupSlots} slot markers, {items} tracked stored pickups ({_levelCleanupAliveItems} alive as the level ends), {StatesByItem.Count} item records; identity snapshot taken before the native cleanup.");
	}

	internal static void EndLevelCleanup()
	{
		int detached = 0;
		int alreadyCollected = _levelCleanupItems - _teardownItems.Count;
		int foreignInstances = 0;
		int markersDestroyed = 0;
		int markersKept = 0;
		try
		{
			for (int i = 0; i < _teardownItems.Count; i++)
			{
				LG_PickupItem_Sync item = _teardownItems[i];
				if ((Object)(object)item == (Object)null)
				{
					// The native cleanup collected it after the snapshot was taken: nothing of this mod's is left.
					alreadyCollected++;
					continue;
				}
				if (((Object)item).GetInstanceID() != _teardownInstanceIds[i])
				{
					// The pointer now belongs to another object; no field or parent of that object is ever written.
					foreignInstances++;
					continue;
				}
				ResourceContainerSlot marker = _teardownMarkers[i];
				LG_WeakResourceContainer container = _teardownContainers[i];
				if (container != null && IsParentedTo(marker, item) && marker.transform.parent == container.transform)
				{
					item.transform.SetParent(container.transform, true);
					detached++;
				}
			}
			foreach (ContainerSlotState state in _teardownStates)
			{
				if (state == null || (Object)(object)state.Marker == (Object)null)
				{
					continue;
				}
				ResourceContainerSlot marker = state.Marker;
				if (marker.transform.childCount != 0)
				{
					BoxCollider trigger = marker.GetComponent<BoxCollider>();
					if (trigger != null)
						trigger.enabled = false;
					markersKept++;
					continue;
				}
				// This mod's own marker object, and only now that nothing of the level hangs under it.
				Object.Destroy((Object)(object)((Component)marker).gameObject);
				markersDestroyed++;
			}
		}
		catch (Exception ex)
		{
			ManualLogSource logger = Plugin.Logger;
			if (logger != null)
			{
				logger.LogError((object)("Failed to release this mod's container-slot claims at level cleanup; the game keeps whatever it collected: " + ex));
			}
		}
		finally
		{
			DiscardLevelClaims();
		}
		Plugin.Diag($"level cleanup slot markers: {_levelCleanupSlots} markers / {_levelCleanupItems} tracked, {_levelCleanupAliveItems} snapshotted, {detached} restored to their native container, {markersDestroyed} empty markers removed, {markersKept} occupied markers retained without their slot trigger, {alreadyCollected} unavailable, {foreignInstances} reused records.");
	}

	internal static void PrepareRetiringPickup(LG_PickupItem_Sync item, ItemInLevel owner)
	{
		if (!_levelCleanupInProgress || item == null || owner == null ||
			!StatesByItem.TryGetValue(item.Pointer, out var state) || !state.IsTrackedInstance(item.Pointer, item.GetInstanceID()))
			return;
		if (state.Storage != null && owner.container == state.Storage)
			owner.container = null;
		DetachFromSlot(state, item);
	}

	internal static void DiscardLevelClaims()
	{
		StatesByMarker.Clear();
		StatesByContainer.Clear();
		StatesByItem.Clear();
		_teardownStates.Clear();
		_teardownItems.Clear();
		_teardownInstanceIds.Clear();
		_teardownMarkers.Clear();
		_teardownContainers.Clear();
	}

	// Finalizer also runs when a native or another mod's cleanup callback throws.
	internal static void CompleteLevelCleanup()
	{
		_levelCleanupInProgress = false;
	}

	private static bool IsParentedTo(ResourceContainerSlot marker, LG_PickupItem_Sync item)
	{
		if ((Object)(object)marker == (Object)null || (Object)(object)item == (Object)null)
		{
			return false;
		}
		return (Object)(object)((Component)item).transform.parent == (Object)(object)((Component)marker).transform;
	}
}
