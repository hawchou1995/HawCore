#nullable disable warnings
using System.Numerics;

namespace HawReplayVisual;

public readonly record struct GunHoldResult(float Scale, Vector3 Origin, GunFrame Right, GunFrame Left, float ShownLength);
