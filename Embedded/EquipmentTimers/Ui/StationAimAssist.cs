using System;

namespace HawChow.EquipmentTimers.Ui;

internal static class StationAimAssist
{
    private const float Radius = 0.04f; // tan(2.29°), independent of camera FOV and target distance.
    private const float Diagonal = Radius * 0.70710678f;
    private static readonly (float X, float Y)[] Rays =
    {
        (Radius, 0f), (-Radius, 0f), (0f, Radius), (0f, -Radius),
        (Diagonal, Diagonal), (-Diagonal, Diagonal), (Diagonal, -Diagonal), (-Diagonal, -Diagonal)
    };

    internal static ReadOnlySpan<(float X, float Y)> Offsets => Rays;

    // A clear offset ray must not select past a nearer obstruction on the center ray.
    internal static bool CanAssist(float hitDepth, float centerDepth, bool centerBelongsToStation) =>
        float.IsFinite(hitDepth) && hitDepth > 0f && (centerBelongsToStation || hitDepth <= centerDepth + 0.05f);
}
