using System.Collections.ObjectModel;

namespace HawCore.WeaponStatCard;

internal sealed record WeaponCardRow(string StableId, string GameplayId, int Slot, IReadOnlyList<double?> Metrics, int Ordinal, string ComparisonModel)
{
    internal WeaponCardExtra? Extra { get; init; }
}
internal sealed record WeaponCardRating(IReadOnlyList<double?> Axes, double? WeightedPercent, double? Score, string? Grade, int PoolSize, string ComparisonModel)
{
    internal double RangeMeters { get; init; }
    internal IReadOnlyList<bool> EnabledAxes { get; init; } = WeaponCardRanking.DefaultEnabledAxes;
    internal IReadOnlyList<double> AxisWeights { get; init; } = Array.Empty<double>();
}

/// <summary>Eight-axis scoring weights plus the untouched legacy five-axis tuple used for old-value validation.</summary>
internal sealed class WeaponCardWeights
{
    private IReadOnlyList<double> values = Array.AsReadOnly(new[] { .30, .30, .15, .15, .10 });
    private IReadOnlyList<double> axes = Array.AsReadOnly(new[] { .12, .08, .15, .15, .10, .18, .10, .12 });
    private IReadOnlyList<bool> enabled = Array.AsReadOnly(Enumerable.Repeat(true, WeaponCardRanking.AxisCount).ToArray());
    internal static WeaponCardWeights Default => new();
    /// <summary>Legacy five-axis normalized weights; kept only for the old five-value contract.</summary>
    internal IReadOnlyList<double> Values => values;
    /// <summary>Normalized eight scoring-axis weights; disabled axes are zero.</summary>
    internal IReadOnlyList<double> AxisValues => axes;
    internal IReadOnlyList<bool> Enabled => enabled;

    internal bool TrySet(IReadOnlyList<double> proposed)
    {
        if (proposed == null || proposed.Count != WeaponCardRanking.MetricCount) return false;
        var next = new double[WeaponCardRanking.MetricCount];
        double maximum = 0;
        for (int i = 0; i < next.Length; i++)
        {
            double value = proposed[i];
            if (!double.IsFinite(value) || value < 0) return false;
            next[i] = value;
            maximum = Math.Max(maximum, value);
        }
        if (maximum == 0) return false;
        double total = 0;
        for (int i = 0; i < next.Length; i++)
        {
            next[i] /= maximum;
            total += next[i];
        }
        for (int i = 0; i < next.Length; i++) next[i] /= total;
        values = Array.AsReadOnly(next);
        return true;
    }

    internal bool TrySetAxes(IReadOnlyList<double> proposed, IReadOnlyList<bool> proposedEnabled)
    {
        if (proposed == null || proposedEnabled == null
            || proposed.Count != WeaponCardRanking.AxisCount || proposedEnabled.Count != WeaponCardRanking.AxisCount) return false;
        var next = new double[WeaponCardRanking.AxisCount];
        var flags = new bool[WeaponCardRanking.AxisCount];
        int active = 0;
        double maximum = 0;
        for (int i = 0; i < next.Length; i++)
        {
            double value = proposed[i];
            if (!double.IsFinite(value) || value < 0) return false;
            flags[i] = proposedEnabled[i];
            if (flags[i])
            {
                active++;
                next[i] = value;
                maximum = Math.Max(maximum, value);
            }
        }
        if (active < WeaponCardRanking.MinimumEnabledAxes || active > WeaponCardRanking.AxisCount || maximum == 0) return false;
        double total = 0;
        for (int i = 0; i < next.Length; i++)
        {
            if (!flags[i]) continue;
            next[i] /= maximum;
            total += next[i];
        }
        for (int i = 0; i < next.Length; i++) next[i] = flags[i] ? next[i] / total : 0;
        axes = Array.AsReadOnly(next);
        enabled = Array.AsReadOnly(flags);
        return true;
    }
}

/// <summary>Eight-axis comparison within the same ranked slot and comparison model, sharing one pool range.</summary>
internal static class WeaponCardRanking
{
    internal const int MetricCount = 5; // Legacy raw metric tuple: 0 DPS, 1 weakness DPS, 2 full-carry, 3 refill, 4 trigger.
    internal const int AxisCount = 8; // Scoring axes: 0 DPS, 1 precision, 2 full-carry, 3 refill, 4 trigger, 5 range, 6 stagger DPS, 7 reload efficiency.
    internal const int MinimumEnabledAxes = 5;
    internal const int OverallSortMetric = MetricCount; // Permanent overall-sort key 5; never a scoring-axis index.
    internal const int MaxSortMetric = 10;
    internal static readonly IReadOnlyList<bool> DefaultEnabledAxes = Array.AsReadOnly(Enumerable.Repeat(true, AxisCount).ToArray());
    internal static bool IsRankedSlot(int slot) => slot is 1 or 2;
    internal static bool IsGearSlot(int slot) => slot is 1 or 2 or 3 or 10;
    internal static bool HasCompleteMetrics(WeaponCardRow row) => row != null
        && !string.IsNullOrWhiteSpace(row.ComparisonModel) && row.Metrics != null
        && row.Metrics.Count == MetricCount
        && row.Metrics.All(value => value.HasValue && double.IsFinite(value.Value) && value.Value >= 0);
    internal static double? Metric(WeaponCardRow row, int i)
    {
        if (i < 0 || i >= MetricCount || row.Metrics == null || row.Metrics.Count != MetricCount
            || string.IsNullOrWhiteSpace(row.ComparisonModel)) return null;
        double? raw = row.Metrics[i];
        return raw.HasValue && double.IsFinite(raw.Value) && raw.Value >= 0
            ? Quantize(raw.Value) : null;
    }
    private static double Quantize(double value) => Math.Round(value, 4, MidpointRounding.ToEven);

    /// <summary>Largest valid finite positive EndMeters in the supplied pool; zero when none exists.</summary>
    internal static double RangeExtent(IEnumerable<WeaponCardRow> rows)
    {
        double maximum = 0;
        if (rows == null) return 0;
        foreach (var row in rows)
        {
            double? end = row?.Extra?.Falloff?.EndMeters;
            if (end.HasValue && double.IsFinite(end.Value) && end.Value > 0 && end.Value > maximum) maximum = end.Value;
        }
        return maximum;
    }

    /// <summary>Original sort 0..4 use the legacy tuple, 6..10 the new axes, 5 is overall handled outside.</summary>
    internal static double? SortValue(WeaponCardRow row, int sortId, double extentMeters)
    {
        if (row == null) return null;
        if (sortId >= 0 && sortId < MetricCount) return Metric(row, sortId);
        if (string.IsNullOrWhiteSpace(row.ComparisonModel)) return null;
        return sortId switch
        {
            6 => NonNegative(row.Extra?.Precision),
            7 => Range(row, extentMeters),
            8 => NonNegative(row.Extra?.StaggerDps),
            9 => NonNegative(row.Extra?.ReloadSeconds),
            10 => Percent(row.Extra?.ReloadEfficiency),
            _ => null,
        };
    }

    private static double? RawAxis(WeaponCardRow row, int axis, double extentMeters)
    {
        if (row == null || string.IsNullOrWhiteSpace(row.ComparisonModel)) return null;
        return axis switch
        {
            0 => Metric(row, 0),
            1 => NonNegative(row.Extra?.Precision),
            2 => Metric(row, 2),
            3 => Metric(row, 3),
            4 => Metric(row, 4),
            5 => Range(row, extentMeters),
            6 => NonNegative(row.Extra?.StaggerDps),
            7 => Percent(row.Extra?.ReloadEfficiency),
            _ => null,
        };
    }
    private static double? NonNegative(double? value)
        => value.HasValue && double.IsFinite(value.Value) && value.Value >= 0 ? Quantize(value.Value) : null;
    private static double? Percent(double? value)
        => value.HasValue && double.IsFinite(value.Value) && value.Value >= 0 && value.Value <= 100 ? Quantize(value.Value) : null;
    private static double? Range(WeaponCardRow row, double extentMeters)
        => double.IsFinite(extentMeters) && extentMeters > 0 ? Percent(row.Extra?.Falloff?.AveragePercent(extentMeters)) : null;

    private static WeaponCardRating Unrated(string? model, double rangeMeters, IReadOnlyList<bool> enabledAxes, IReadOnlyList<double> axisWeights)
        => new(Array.AsReadOnly(new double?[AxisCount]), null, null, null, 0, model ?? "")
        {
            RangeMeters = rangeMeters,
            EnabledAxes = enabledAxes,
            AxisWeights = axisWeights,
        };

    private sealed class Observation
    {
        internal readonly WeaponCardRow[] Rows;
        internal readonly double?[] Values;
        internal readonly double?[] Axes = new double?[AxisCount];
        internal double? Weighted;
        internal string? Grade;
        internal Observation(WeaponCardRow[] rows, double?[] values) { Rows = rows; Values = values; }
    }

    internal static IReadOnlyDictionary<(int Slot, string StableId), WeaponCardRating> Rate(IEnumerable<WeaponCardRow> rows, WeaponCardWeights weights)
    {
        var result = new Dictionary<(int Slot, string StableId), WeaponCardRating>();
        var input = rows.ToArray();
        var enabled = weights.Enabled;
        var normalized = weights.AxisValues;
        var rangeByPool = new Dictionary<(int Slot, string ComparisonModel), double>();
        foreach (var pool in input.Where(row => row != null && IsRankedSlot(row.Slot) && !string.IsNullOrWhiteSpace(row.ComparisonModel))
                     .GroupBy(row => (row.Slot, row.ComparisonModel)))
            rangeByPool[pool.Key] = RangeExtent(pool);
        var valid = new List<WeaponCardRow>();
        // An ambiguous stable row ID is not silently assigned whichever skin/weapon was encountered last.
        foreach (var group in input.Where(row => row != null && !string.IsNullOrWhiteSpace(row.StableId))
                     .GroupBy(row => (row.Slot, row.StableId)))
        {
            var first = group.First();
            double rangeMeters = IsRankedSlot(first.Slot) && !string.IsNullOrWhiteSpace(first.ComparisonModel)
                && rangeByPool.TryGetValue((first.Slot, first.ComparisonModel), out double poolRange) ? poolRange : 0;
            result[group.Key] = Unrated(first.ComparisonModel, rangeMeters, enabled, normalized);
            if (group.Count() == 1 && IsRankedSlot(first.Slot) && !string.IsNullOrWhiteSpace(first.ComparisonModel)) valid.Add(first);
        }
        foreach (var cohort in valid.GroupBy(row => (row.Slot, row.ComparisonModel)))
        {
            double extent = rangeByPool.TryGetValue(cohort.Key, out double poolExtent) ? poolExtent : RangeExtent(cohort);
            var observations = new List<Observation>();
            foreach (var gameplay in cohort.GroupBy(row => string.IsNullOrWhiteSpace(row.GameplayId) ? row.StableId : row.GameplayId, StringComparer.Ordinal))
            {
                var skins = gameplay.ToArray();
                double?[] values = Enumerable.Range(0, AxisCount).Select(axis => RawAxis(skins[0], axis, extent)).ToArray();
                // Equivalent skins count once only when all eight raw comparison values agree, including missing ones.
                if (skins.Skip(1).Any(row => !Enumerable.Range(0, AxisCount).Select(axis => RawAxis(row, axis, extent)).SequenceEqual(values))) continue;
                observations.Add(new Observation(skins, values));
            }
            for (int axis = 0; axis < AxisCount; axis++)
            {
                if (!enabled[axis]) continue;
                var distinct = observations.Where(x => x.Values[axis].HasValue).Select(x => x.Values[axis]!.Value)
                    .Distinct().OrderByDescending(value => value).ToArray();
                var tiers = new Dictionary<double, double>();
                for (int tier = 0; tier < distinct.Length; tier++) tiers.Add(distinct[tier], distinct.Length == 1 ? 100 : Quantize(100 - 50d * tier / (distinct.Length - 1)));
                foreach (var observation in observations)
                    if (observation.Values[axis].HasValue) observation.Axes[axis] = tiers[observation.Values[axis]!.Value];
            }
            var complete = new List<Observation>();
            foreach (var observation in observations)
            {
                bool completeAxes = true;
                for (int axis = 0; axis < AxisCount && completeAxes; axis++)
                    if (enabled[axis] && !observation.Axes[axis].HasValue) completeAxes = false;
                if (!completeAxes) continue;
                double sum = 0;
                for (int axis = 0; axis < AxisCount; axis++)
                    if (enabled[axis]) sum += observation.Axes[axis]!.Value * normalized[axis];
                observation.Weighted = Quantize(sum);
                complete.Add(observation);
            }
            // Competition percentile over distinct gameplay candidates, rather than fixed score thresholds or skin count.
            int above = 0;
            foreach (var tie in complete.GroupBy(o => o.Weighted!.Value).OrderByDescending(g => g.Key))
            {
                string grade = 10L * above < complete.Count ? "S"
                    : 100L * above < 30L * complete.Count ? "A"
                    : 2L * above < complete.Count ? "B" : "C";
                foreach (var observation in tie) observation.Grade = grade;
                above += tie.Count();
            }
            foreach (var observation in observations)
            {
                var rating = new WeaponCardRating(Array.AsReadOnly(observation.Axes), observation.Weighted, observation.Weighted / 10,
                    observation.Grade, complete.Count, cohort.Key.ComparisonModel)
                {
                    RangeMeters = extent,
                    EnabledAxes = enabled,
                    AxisWeights = normalized,
                };
                foreach (var row in observation.Rows) result[(row.Slot, row.StableId)] = rating;
            }
        }
        return new ReadOnlyDictionary<(int Slot, string StableId), WeaponCardRating>(result);
    }
}
