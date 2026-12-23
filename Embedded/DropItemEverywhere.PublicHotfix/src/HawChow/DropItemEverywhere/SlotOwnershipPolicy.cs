using System;

namespace HawChow.DropItemEverywhere;

/// <summary>
/// Pure decisions for the container-slot bookkeeping that <see cref="SlotRegistry"/> keeps. Everything in here is
/// deliberately free of IL2CPP types so the acceptance suite can pin the behaviour without a game install.
///
/// The rules exist because the bookkeeping is "our claim about the world", not the world itself:
///  * a sync state change that the game replays during a recall must not be turned into a live claim again,
///  * a recorded slot is only reused while the item really overlaps that same slot - distance is never an argument,
///    because neighbouring locker slots are 0.30 m / 0.35 m apart and the floor next to a cabinet is inside any
///    "reasonable" radius,
///  * a claim may only be released when it is provably this mod's own: same instance (Unity instance id) and the exact
///    recorded storage pointer,
///  * the culler refresh is a one-item, state-change-only side effect that does not depend on the recall flag.
/// </summary>
internal static class SlotOwnershipPolicy
{
	/// <summary>
	/// Which slot (if any) the item really occupies after the sync.
	/// </summary>
	internal enum SlotLookupVerdict
	{
		/// <summary>Not a single slot; the item is somewhere else (floor, another container, ...).</summary>
		NoSlot,

		/// <summary>The item really overlaps the slot it was recorded in.</summary>
		UseRecorded,

		/// <summary>The item really overlaps a different slot, so that one is the truth now.</summary>
		UseActualHit,

		/// <summary>The replicated position cannot be used at all, so the setup-verified record stays the fallback.</summary>
		RecordedFallback
	}

	/// <summary>
	/// A replicated pickup placement is usable whenever it is finite. World origin is a legal position, so it must not
	/// be treated as "not initialised".
	/// </summary>
	internal static bool IsFinitePlacementPosition(float x, float y, float z)
	{
		return IsFinite(x) && IsFinite(y) && IsFinite(z);
	}

	/// <summary>
	/// Recall replays every pickup state through OnStateChange. Those transitions are the game restoring its own
	/// world, so they must not be recorded as fresh live claims; the rescan after the recall is the authoritative
	/// rebuild. The same holds while Global.OnLevelCleanup runs: that is the end of the level, not a new claim, and a
	/// record written there would survive into the next run as a lease on an object the game has already collected.
	/// </summary>
	internal static bool ShouldSkipLiveBookkeeping(bool isRecall, bool updateCustomDataOnly, bool levelTeardownInProgress)
	{
		return levelTeardownInProgress || isRecall || updateCustomDataOnly;
	}

	/// <summary>
	/// The actual slot hit is the authority whenever the item really overlaps a slot: a hit that is not the recorded
	/// slot means the record is outdated (the item was moved into a neighbouring slot), and no hit at all means the item
	/// is in no slot (it was put down on the floor). Only an unusable replicated position may fall back to the record
	/// that setup already verified.
	/// </summary>
	internal static SlotLookupVerdict ResolveSlotLookup(bool placementPositionFinite, bool actualHitFound, bool actualHitIsRecorded)
	{
		if (!placementPositionFinite)
		{
			return SlotLookupVerdict.RecordedFallback;
		}
		if (!actualHitFound)
		{
			return SlotLookupVerdict.NoSlot;
		}
		return actualHitIsRecorded ? SlotLookupVerdict.UseRecorded : SlotLookupVerdict.UseActualHit;
	}

	/// <summary>
	/// Ownership is provable only for the very same instance (Unity instance id, not a native pointer which the runtime
	/// may reuse) and only while the container the item carries right now is exactly the storage this mod recorded.
	/// Anything else belongs to the game (or to another container) and is left alone.
	/// </summary>
	internal static bool IsProvableOwnership(bool instanceMatches, IntPtr currentContainer, IntPtr recordedStorage)
	{
		if (!instanceMatches)
		{
			return false;
		}
		if (currentContainer == IntPtr.Zero || recordedStorage == IntPtr.Zero)
		{
			return false;
		}
		return currentContainer == recordedStorage;
	}

	/// <summary>
	/// After a recall rescan, a claim that the rescan did not re-establish is released - but only for the same instance
	/// and only while the item still points at the exact storage this mod wrote. Re-claimed items and items whose
	/// container the game (or another mod) set are untouched.
	/// </summary>
	internal static bool ShouldReleaseStaleOwnership(bool instanceMatches, bool reClaimed, IntPtr currentContainer, IntPtr recordedStorage)
	{
		if (reClaimed)
		{
			return false;
		}
		return IsProvableOwnership(instanceMatches, currentContainer, recordedStorage);
	}

	/// <summary>
	/// Culler/shadow refresh: the game leaves a stale node entry in every bucket a pickup has left, so the bucket the
	/// item is in now and the bucket it was in before the call are both refreshed - and nothing else is touched. The
	/// decision is per item and per state change (never per frame) and deliberately independent of the recall flag,
	/// because the game replays recall state changes through the same method.
	/// </summary>
	internal static bool ShouldRefreshCulling(bool hasCurrentBucket, bool hasPriorBucket)
	{
		return hasCurrentBucket || hasPriorBucket;
	}

	/// <summary>
	/// Two wrappers denote the same culler bucket only when their native pointers are equal; a managed reference
	/// comparison would report a false difference for two wrappers of the same native object.
	/// </summary>
	internal static bool SameBucket(IntPtr current, IntPtr prior)
	{
		return current != IntPtr.Zero && current == prior;
	}

	/// <summary>
	/// Level-teardown detach: only the very object this mod recorded (same Unity instance id), only while it is still
	/// alive after the native cleanup, and only while the parent it hangs under is this mod's own slot marker. Anything
	/// else - a pooled object already returned, a foreign parent, a reused pointer - is left alone.
	/// </summary>
	internal static bool ShouldDetachAtLevelCleanup(bool instanceMatches, bool itemStillAlive, bool parentIsOwnMarker)
	{
		return instanceMatches && itemStillAlive && parentIsOwnMarker;
	}

	/// <summary>
	/// This mod may destroy a slot marker object only while it is still alive and nothing is parented under it any more.
	/// A marker that still carries a pickup is kept, because destroying it would take that pickup with it and bypass
	/// whatever ownership the game (or its pool) has over it.
	/// </summary>
	internal static bool ShouldDestroyOwnedMarker(bool markerStillAlive, int pickupChildrenUnderMarker)
	{
		return markerStillAlive && pickupChildrenUnderMarker == 0;
	}

	/// <summary>
	/// A leftover may only be de-rendered/de-interacted while it is provably this mod's own object: still alive after the
	/// native teardown and still the very instance the ledger recorded (Unity instance id, not a reused pointer).
	/// </summary>
	internal static bool ShouldSuppressLeftover(bool itemStillAlive, bool instanceMatches)
	{
		return itemStillAlive && instanceMatches;
	}

	private static bool IsFinite(float value)
	{
		return !float.IsNaN(value) && !float.IsInfinity(value);
	}
}
