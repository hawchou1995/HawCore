#nullable disable warnings
using System.Collections.Generic;

namespace HawReplayVisual;

public sealed record ImportedFacingPart(int VertexStart, int VertexCount, float[] Pivot, float Yaw, IReadOnlyList<ImportedSubmesh> Submeshes);
