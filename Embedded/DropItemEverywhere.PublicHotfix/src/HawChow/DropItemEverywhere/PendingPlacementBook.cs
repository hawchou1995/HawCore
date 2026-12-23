using System;
using System.Collections.Generic;

namespace HawChow.DropItemEverywhere;

/// <summary>
/// Pure book of the placements this mod has asked for. A request is identified by the exact identity of the pickup
/// component that has to answer - native pointer *and* Unity instance id - so:
///  * two pickups placed at the very same spot keep two independent requests (A then B, or B then A, both are claimed),
///  * a stranger's answer for the same position (teammate, the game's own spawn) is rejected: it has no request,
///  * a new request for the same identity replaces the old one (the component is one object),
///  * a request that is never answered expires and is dropped.
/// Nothing in here looks at positions or distances: those are only recorded so the answer can be described in the log.
/// This type is deliberately free of IL2CPP types so the acceptance suite drives exactly the production book.
/// </summary>
internal sealed class PendingPlacementBook
{
	internal enum ClaimResult
	{
		/// <summary>The answer belongs to an open request and was recorded.</summary>
		Claimed,

		/// <summary>No request for that identity: never claim another object's answer.</summary>
		NoSuchRequest,

		/// <summary>The request existed but was answered after the window; it is dropped, not claimed.</summary>
		Expired
	}

	private readonly struct Key : IEquatable<Key>
	{
		internal readonly long Pointer;

		internal readonly int InstanceId;

		internal Key(long pointer, int instanceId)
		{
			Pointer = pointer;
			InstanceId = instanceId;
		}

		public bool Equals(Key other)
		{
			return Pointer == other.Pointer && InstanceId == other.InstanceId;
		}

		public override bool Equals(object obj)
		{
			return obj is Key other && Equals(other);
		}

		public override int GetHashCode()
		{
			return (Pointer.GetHashCode() * 397) ^ InstanceId;
		}
	}

	private readonly Dictionary<Key, double> _deadlines = new Dictionary<Key, double>();

	private readonly double _windowSeconds;

	internal PendingPlacementBook(double windowSeconds)
	{
		_windowSeconds = windowSeconds;
	}

	/// <summary>Number of open requests (diagnostics/tests).</summary>
	internal int Count => _deadlines.Count;

	/// <summary>Arms the request for exactly this component identity. A new request for the same identity replaces it.</summary>
	internal void Arm(long pointer, int instanceId, double nowSeconds)
	{
		if (pointer == 0L)
		{
			// No stable identity for this request: the placement still happens, it is just not tracked.
			return;
		}
		_deadlines[new Key(pointer, instanceId)] = nowSeconds + _windowSeconds;
	}

	/// <summary>Claims the answer of an armed component; an unknown identity is never claimed and never closes a request.</summary>
	internal ClaimResult TryClaim(long pointer, int instanceId, double nowSeconds)
	{
		Key key = new Key(pointer, instanceId);
		if (!_deadlines.TryGetValue(key, out var deadline))
		{
			return ClaimResult.NoSuchRequest;
		}
		_deadlines.Remove(key);
		return nowSeconds > deadline ? ClaimResult.Expired : ClaimResult.Claimed;
	}

	/// <summary>Drops one request (the component left the level or was set up again).</summary>
	internal void Forget(long pointer, int instanceId)
	{
		if (pointer != 0L)
		{
			_deadlines.Remove(new Key(pointer, instanceId));
		}
	}

	/// <summary>Drops every open request (level teardown / tests).</summary>
	internal void Clear()
	{
		_deadlines.Clear();
	}
}
