namespace HawCore.WeaponStatCard;

/// <summary>Keeps the last valid five-axis compatibility tuple and the eight-axis scoring tuple together.</summary>
internal sealed class WeaponCardWeightConfig
{
    private static readonly double[] legacyDefaults = { 30d, 30d, 15d, 15d, 10d };
    private static readonly double[] axisDefaults = { 12d, 8d, 15d, 15d, 10d, 18d, 10d, 12d };
    private static readonly IReadOnlyList<double> defaultAxisRaw = Array.AsReadOnly(axisDefaults);
    private IReadOnlyList<double> raw = Array.AsReadOnly(legacyDefaults);
    private IReadOnlyList<double> axisRaw = Array.AsReadOnly(axisDefaults);
    private IReadOnlyList<bool> axisEnabled = Array.AsReadOnly(Enumerable.Repeat(true, WeaponCardRanking.AxisCount).ToArray());
    internal WeaponCardWeights Weights { get; } = WeaponCardWeights.Default;
    /// <summary>Legacy five-key raw values; untouched by the eight-axis path and kept for rollback.</summary>
    internal IReadOnlyList<double> Raw => raw;
    internal IReadOnlyList<double> AxisRaw => axisRaw;
    internal IReadOnlyList<bool> AxisEnabled => axisEnabled;
    internal static IReadOnlyList<double> DefaultAxisRaw => defaultAxisRaw;

    internal static bool MayRestoreOnDisk(bool revisionMatches, bool currentMatches, bool stableStamp, bool stableHash)
        => revisionMatches && currentMatches && stableStamp && stableHash;

    // Legacy five-key validation/normalization: unchanged, and never feeds the eight-axis scoring weights.
    internal bool TryAccept(IReadOnlyList<double> proposed, out bool changed)
    {
        changed = false;
        if (proposed == null || proposed.Count != WeaponCardRanking.MetricCount) return false;
        var snapshot = proposed.ToArray();
        if (raw.SequenceEqual(snapshot)) return true;
        if (!Weights.TrySet(snapshot)) return false;
        raw = Array.AsReadOnly(snapshot);
        changed = true;
        return true;
    }

    internal bool TryAcceptAxes(IReadOnlyList<double> proposed, IReadOnlyList<bool> proposedEnabled, out bool changed)
    {
        changed = false;
        if (proposed == null || proposedEnabled == null
            || proposed.Count != WeaponCardRanking.AxisCount || proposedEnabled.Count != WeaponCardRanking.AxisCount) return false;
        var snapshot = proposed.ToArray();
        var flags = proposedEnabled.ToArray();
        if (axisRaw.SequenceEqual(snapshot) && axisEnabled.SequenceEqual(flags)) return true;
        if (!Weights.TrySetAxes(snapshot, flags)) return false;
        axisRaw = Array.AsReadOnly(snapshot);
        axisEnabled = Array.AsReadOnly(flags);
        changed = true;
        return true;
    }

    /// <summary>
    /// Migrates old five raw weights to the eight raw axes without rewriting disk keys.
    /// The exact old default group becomes the new default as a whole, so a default install never
    /// carries 60% DPS into the new score. For explicit custom tuples the four old non-weakness
    /// axes keep their values, the old weakness weight is never treated as precision, and the
    /// precision/range/stagger/reload axes take their new defaults. Invalid input falls back to defaults.
    /// </summary>
    internal static double[] MigrateLegacy(IReadOnlyList<double>? legacy)
    {
        var fallback = axisDefaults.ToArray();
        if (legacy == null || legacy.Count != WeaponCardRanking.MetricCount) return fallback;
        double total = 0;
        for (int i = 0; i < legacy.Count; i++)
        {
            double value = legacy[i];
            if (!double.IsFinite(value) || value < 0) return fallback;
            total += value;
        }
        if (!(total > 0)) return fallback;
        bool isDefault = true;
        for (int i = 0; i < legacy.Count; i++)
        {
            if (Math.Abs(legacy[i] - legacyDefaults[i]) > 1e-9 * Math.Max(1, Math.Abs(legacyDefaults[i])))
            {
                isDefault = false;
                break;
            }
        }
        if (isDefault) return fallback;
        return new[] { legacy[0], axisDefaults[1], legacy[2], legacy[3], legacy[4], axisDefaults[5], axisDefaults[6], axisDefaults[7] };
    }
}
