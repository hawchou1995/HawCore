#nullable disable warnings
using UnityEngine;

namespace HawReplayVisual;

public static class Decals
{
	public const int SharedCapacity = 128;

	private static DecalRing? _shared;
	private static bool _aheadDone;

	public static DecalRing? Shared
	{
		get
		{
			if (_shared != null && _shared.Alive)
			{
				return _shared;
			}
			return _shared = SpritePool.CreateDecals(128);
		}
	}

	// Only invoked during map generation, before the original landing step. If generation
	// ends early, Prepare still synchronously completes the missing objects at its original time.
	internal static void PrepareAhead()
	{
		if (_aheadDone) return;
		try
		{
			_aheadDone = (_shared != null && _shared.Alive) || SpritePool.WarmSharedDecalsAhead();
		}
		catch (System.Exception ex)
		{
			_aheadDone = true; // diagnostic optimization failure must not suppress the original path
			Plugin.Logger.ErrorOnce("visual-decal-prewarm-failed", "Decal reserve cannot be prepared ahead; landing uses the normal path: " + ex);
		}
	}

	internal static void Prepare()
	{
		int before = SpritePool.PreparedCount;
		long start = System.Diagnostics.Stopwatch.GetTimestamp();
		DecalRing? ring = Shared;
		_aheadDone = true;
		try
		{
			double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - start) *
				(1000d / System.Diagnostics.Stopwatch.Frequency);
			HawCore.HawCorePlugin.Current?.Log.LogInfo("[HAW_PARTICLE_WARM] landing reserveBefore=" + before +
				" reserveAfter=" + SpritePool.PreparedCount + " available=" + (ring != null) +
				" ms=" + ms.ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
		}
		catch { /* Reporting cannot change the landing result. */ }
	}

	public static bool Stick(Vector3 from, Vector3 direction, float reach, out Vector3 point, out Vector3 normal)
	{
		if (direction.sqrMagnitude > 1E-08f && reach > 0f && Physics.Raycast(from, direction, out var hitInfo, reach, Scene.WorldMask, QueryTriggerInteraction.Ignore))
		{
			point = hitInfo.point;
			normal = hitInfo.normal;
			return true;
		}
		point = (normal = Vector3.zero);
		return false;
	}
}
