using System;
using System.Collections.Generic;
using BepInEx.Logging;
using Il2CppInterop.Runtime.InteropTypes;
using LevelGeneration;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HawChow.DropItemEverywhere;

internal static class LeftoverPickupLedger
{
	private static readonly PendingPlacementBook Pending = new PendingPlacementBook(2.0);
	private static readonly Dictionary<IntPtr, (LG_PickupItem_Sync Sync, int SyncId, ItemInLevel Owner, int OwnerId, GameObject Root, int RootId)> PlacedItems = new();
	private static readonly Dictionary<int, (GameObject Root, int ScheduledFrame)> AwaitingDestructionCheck = new();
	private static bool _failureReported;

	internal static void ArmPlacement(Vector3 position, LG_PickupItem_Sync component)
	{
		if (component == null || SlotRegistry.LevelCleanupInProgress)
		{
			return;
		}
		Pending.Arm(component.Pointer.ToInt64(), component.GetInstanceID(), NowSeconds());
		Plugin.Diag($"placement request armed at {DescribePosition(position)}; {Pending.Count} awaiting exact pickup confirmation.");
	}

	internal static bool TryClaimPlacement(LG_PickupItem_Sync item, pPickupItemState newState, bool isRecall)
	{
		if (item == null || isRecall || newState.updateCustomDataOnly || SlotRegistry.LevelCleanupInProgress ||
			newState.status != ePickupItemStatus.PlacedInLevel)
		{
			return false;
		}
		try
		{
			IntPtr pointer = item.Pointer;
			int instanceId = item.GetInstanceID();
			PendingPlacementBook.ClaimResult result = Pending.TryClaim(pointer.ToInt64(), instanceId, NowSeconds());
			if (result != PendingPlacementBook.ClaimResult.Claimed)
			{
				if (result == PendingPlacementBook.ClaimResult.Expired)
					Plugin.Diag("placement confirmation arrived after its tracking window.");
				return false;
			}
			ItemInLevel owner = GetOwner(item);
			if (owner == null)
			{
				Plugin.Diag($"confirmed placement sync={instanceId} has no ItemInLevel owner; not eligible for cleanup.");
				return false;
			}
			GameObject root = GetExclusivePickupRoot(item, owner);
			if (root == null)
			{
				Plugin.Diag($"confirmed placement sync={instanceId} has no exclusive pickup root; not eligible for cleanup.");
				return false;
			}
			int ownerId = owner.GetInstanceID();
			int rootId = root.GetInstanceID();
			PlacedItems[pointer] = (item, instanceId, owner, ownerId, root, rootId);
			Plugin.Diag($"confirmed placement sync={instanceId} owner={ownerId} root={rootId} at {DescribePosition(newState.placement.position)}; {PlacedItems.Count} tracked for teardown.");
			return true;
		}
		catch (Exception ex)
		{
			ReportFailure("Failed to identify a confirmed placement: ", ex);
			return false;
		}
	}

	internal static void Forget(LG_PickupItem_Sync item)
	{
		if (item == null)
			return;
		IntPtr pointer = item.Pointer;
		int instanceId = item.GetInstanceID();
		Pending.Forget(pointer.ToInt64(), instanceId);
		if (PlacedItems.TryGetValue(pointer, out var record) && record.SyncId == instanceId)
			PlacedItems.Remove(pointer);
	}

	internal static void OnPickupSetup(LG_PickupItem_Sync item)
	{
		Forget(item);
	}

	internal static void ReleaseLeftovers()
	{
		if (!SlotRegistry.LevelCleanupInProgress)
			return;

		int scheduled = 0;
		int collected = 0;
		int skipped = 0;
		int failed = 0;
		int tracked = PlacedItems.Count;
		try
		{
			// Read live leases after native cleanup; take only the keys so callbacks can revoke a lease safely.
			foreach (IntPtr pointer in new List<IntPtr>(PlacedItems.Keys))
			{
				if (!PlacedItems.TryGetValue(pointer, out var record))
				{
					skipped++;
					continue;
				}
				try
				{
					GameObject root = record.Root;
					if (root == null)
					{
						collected++;
						continue;
					}
					if (AwaitingDestructionCheck.TryGetValue(record.RootId, out var audit) && audit.Root == root && audit.ScheduledFrame >= 0)
					{
						skipped++;
						continue;
					}
					AwaitingDestructionCheck[record.RootId] = (root, -1);
					if (record.Sync == null || record.Owner == null || record.Sync.Pointer != pointer ||
						record.Sync.GetInstanceID() != record.SyncId || record.Owner.GetInstanceID() != record.OwnerId ||
						root.GetInstanceID() != record.RootId || GetExclusivePickupRoot(record.Sync, record.Owner, allowClearedLinks: true) != root)
					{
						skipped++;
						Plugin.Diag($"old placement sync={record.SyncId} owner={record.OwnerId} root={record.RootId} no longer owns its recorded pickup hierarchy; left alone.");
						continue;
					}
					// Clear only the old slot lease we wrote, then retire the verified whole pickup hierarchy.
					SlotRegistry.PrepareRetiringPickup(record.Sync, record.Owner);
					if (!PlacedItems.TryGetValue(pointer, out var live) || live.SyncId != record.SyncId || live.RootId != record.RootId ||
						GetExclusivePickupRoot(record.Sync, record.Owner, allowClearedLinks: true) != root)
					{
						skipped++;
						continue;
					}
					Object.Destroy(root);
					AwaitingDestructionCheck[record.RootId] = (root, Time.frameCount);
					scheduled++;
					Plugin.Diag($"old placement sync={record.SyncId} owner={record.OwnerId} root={record.RootId}: pickup GameObject destruction scheduled.");
				}
				catch (Exception ex)
				{
					failed++;
					ReportFailure($"Unable to retire old pickup sync={record.SyncId}: ", ex);
				}
			}
		}
		finally
		{
			DiscardPlacements();
		}
		Plugin.Diag($"level cleanup pickup entities: tracked={tracked} destroyScheduled={scheduled} alreadyCollected={collected} identityOrHierarchySkipped={skipped} failed={failed}.");
	}

	internal static void DiscardPlacements()
	{
		PlacedItems.Clear();
		Pending.Clear();
	}

	private static ItemInLevel GetOwner(LG_PickupItem_Sync item)
	{
		Item source = item.item;
		return source == null ? null : source.TryCast<ItemInLevel>();
	}

	private static GameObject GetExclusivePickupRoot(LG_PickupItem_Sync sync, ItemInLevel owner, bool allowClearedLinks = false)
	{
		if (sync == null || owner == null)
			return null;
		// The two links must agree at placement. At teardown native may clear either, but must not bind another item.
		Item source = sync.item;
		if (source == null ? !allowClearedLinks : source != owner)
			return null;
		iPickupItemSync currentSync = owner.GetSyncComponent();
		bool noSync = currentSync == null || currentSync.Pointer == IntPtr.Zero;
		if (noSync ? !allowClearedLinks : currentSync.Pointer != sync.Pointer)
			return null;

		GameObject syncObject = sync.gameObject;
		GameObject ownerObject = owner.gameObject;
		GameObject root;
		if (syncObject == ownerObject || ownerObject.transform.IsChildOf(syncObject.transform))
			root = syncObject;
		else if (syncObject.transform.IsChildOf(ownerObject.transform))
			root = ownerObject;
		else
			return null; // Never choose a common parent that is not the pickup or its own ItemInLevel.

		var syncs = root.GetComponentsInChildren<LG_PickupItem_Sync>(true);
		var items = root.GetComponentsInChildren<ItemInLevel>(true);
		return syncs != null && syncs.Length == 1 && syncs[0] == sync &&
			items != null && items.Length == 1 && items[0] == owner ? root : null;
	}

	// Destroy is deferred; on next build report what is actually gone. Never modify scene objects here.
	internal static void VerifyRetiredRoots()
	{
		if (AwaitingDestructionCheck.Count == 0)
			return;
		int total = AwaitingDestructionCheck.Count;
		int gone = 0;
		int deferred = 0;
		foreach (var entry in AwaitingDestructionCheck)
		{
			if (entry.Value.Root == null)
			{
				gone++;
			}
			else if (entry.Value.ScheduledFrame == Time.frameCount)
			{
				deferred++;
			}
			else
			{
				Plugin.Logger?.LogWarning($"Old pickup root={entry.Key} still exists at next build (destroyScheduled={entry.Value.ScheduledFrame >= 0}); left untouched.");
			}
		}
		AwaitingDestructionCheck.Clear();
		Plugin.Diag($"next level pickup check: gone={gone}/{total} stillAlive={total - gone - deferred} sameFrameDeferred={deferred}.");
	}

	private static double NowSeconds() => Time.realtimeSinceStartup;

	private static string DescribePosition(Vector3 position)
	{
		return SlotOwnershipPolicy.IsFinitePlacementPosition(position.x, position.y, position.z)
			? $"({position.x:F2}, {position.y:F2}, {position.z:F2})" : "an unusable replicated position";
	}

	private static void ReportFailure(string message, Exception exception)
	{
		if (_failureReported)
			return;
		_failureReported = true;
		ManualLogSource logger = Plugin.Logger;
		logger?.LogError((object)(message + exception));
	}
}
