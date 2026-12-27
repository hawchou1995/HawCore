#nullable disable warnings
using System.Collections.Generic;
using System.Numerics;

namespace HawReplayVisual;

public sealed record GunSightFit(string Sight, Vector3 At, IReadOnlyList<string> Replace);
