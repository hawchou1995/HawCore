#nullable disable warnings
using System.Numerics;

namespace HawReplayVisual;

public sealed record GunGripEntry(string Preset, Vector3? Muzzle, Vector3? Sight, GunHandAdjust Right, GunHandAdjust Left)
{
	public Vector3? ShellEject { get; init; }

	public Vector3? Flashlight { get; init; }
}
