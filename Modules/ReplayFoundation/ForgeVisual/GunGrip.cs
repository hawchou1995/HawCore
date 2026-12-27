#nullable disable warnings
using System.Numerics;

namespace HawReplayVisual;

public readonly record struct GunGrip(Vector3 Position, Quaternion? Rotation = null);
