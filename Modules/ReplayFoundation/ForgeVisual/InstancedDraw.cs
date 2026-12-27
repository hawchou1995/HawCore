#nullable disable warnings
using UnityEngine;

namespace HawReplayVisual;

public readonly record struct InstancedDraw(Mesh Mesh, Material?[] Materials, Matrix4x4 Local, bool[]? ShadowOnly = null);
