using System.Collections.ObjectModel;

namespace HawCore.WeaponStatCard;

internal sealed record WeaponCardRow(string StableId, string GameplayId, int Slot, IReadOnlyList<double?> Metrics, int Ordinal, string ComparisonModel);
internal sealed record WeaponCardRating(IReadOnlyList<double?> Axes, double? WeightedPercent, double? Score, string? Grade, int PoolSize, string ComparisonModel);

/// <summary>Validated nonnegative weights, normalized without overflowing a sum of large finite inputs.</summary>
internal sealed class WeaponCardWeights
{
    private IReadOnlyList<double> values = Array.AsReadOnly(new[] { .30, .30, .15, .15, .10 });
    internal static WeaponCardWeights Default => new();
    internal IReadOnlyList<double> Values => values;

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
}

/// <summary>Five-axis comparison only within the same main/special slot and explicit comparison model.</summary>
internal static class WeaponCardRanking
{
    internal const int MetricCount = 5;
    internal const int OverallSortMetric = MetricCount; // Extra sort key, never a sixth metric axis.
    internal static bool IsRankedSlot(int slot) => slot is 1 or 2;
    internal static bool HasCompleteMetrics(WeaponCardRow row) => row != null
        && !string.IsNullOrWhiteSpace(row.ComparisonModel) && row.Metrics != null
        && row.Metrics.Count == MetricCount
        && row.Metrics.All(value => value.HasValue && double.IsFinite(value.Value) && value.Value >= 0);
    internal static bool IsGearSlot(int slot) => slot is 1 or 2 or 3 or 10;
    internal static double? Metric(WeaponCardRow row, int i)
    {
        if (i < 0 || i >= MetricCount || row.Metrics == null || row.Metrics.Count != MetricCount
            || string.IsNullOrWhiteSpace(row.ComparisonModel)) return null;
        double? raw = row.Metrics[i];
        return raw.HasValue && double.IsFinite(raw.Value) && raw.Value >= 0
            ? Quantize(raw.Value) : null;
    }
    private static double Quantize(double value) => Math.Round(value, 4, MidpointRounding.ToEven);
    private static WeaponCardRating Unrated(string? model) => new(Array.AsReadOnly(new double?[MetricCount]), null, null, null, 0, model ?? "");

    private sealed class Observation
    {
        internal readonly WeaponCardRow[] Rows;
        internal readonly double?[] Values;
        internal readonly double?[] Axes = new double?[MetricCount];
        internal double? Weighted;
        internal string? Grade;
        internal Observation(WeaponCardRow[] rows, double?[] values) { Rows=rows; Values=values; }
    }

    internal static IReadOnlyDictionary<(int Slot, string StableId), WeaponCardRating> Rate(IEnumerable<WeaponCardRow> rows, WeaponCardWeights weights)
    {
        var result = new Dictionary<(int Slot,string StableId),WeaponCardRating>();
        var valid = new List<WeaponCardRow>();
        // An ambiguous stable row ID is not silently assigned whichever skin/weapon was encountered last.
        foreach (var group in rows.Where(row => row != null && !string.IsNullOrWhiteSpace(row.StableId))
                     .GroupBy(row => (row.Slot,row.StableId)))
        {
            var first=group.First();
            result[group.Key]=Unrated(first.ComparisonModel);
            if (group.Count()==1 && IsRankedSlot(first.Slot) && !string.IsNullOrWhiteSpace(first.ComparisonModel)) valid.Add(first);
        }
        var normalized=weights.Values;
        foreach (var cohort in valid.GroupBy(row => (row.Slot,row.ComparisonModel)))
        {
            var observations = new List<Observation>();
            foreach (var gameplay in cohort.GroupBy(row => string.IsNullOrWhiteSpace(row.GameplayId) ? row.StableId : row.GameplayId, StringComparer.Ordinal))
            {
                var skins=gameplay.ToArray();
                double?[] values=Enumerable.Range(0,MetricCount).Select(i=>Metric(skins[0],i)).ToArray();
                // Equivalent skins count once only when their comparison data actually agrees, including missing values.
                if (skins.Skip(1).Any(row => !Enumerable.Range(0,MetricCount).Select(i=>Metric(row,i)).SequenceEqual(values))) continue;
                observations.Add(new Observation(skins,values));
            }
            for(int axis=0;axis<MetricCount;axis++)
            {
                var distinct=observations.Where(x=>x.Values[axis].HasValue).Select(x=>x.Values[axis]!.Value)
                    .Distinct().OrderByDescending(value=>value).ToArray();
                var tiers = new Dictionary<double,double>();
                for(int tier=0;tier<distinct.Length;tier++) tiers.Add(distinct[tier],distinct.Length==1?100:Quantize(100-50d*tier/(distinct.Length-1)));
                foreach(var observation in observations)
                    if(observation.Values[axis].HasValue) observation.Axes[axis]=tiers[observation.Values[axis]!.Value];
            }
            var complete = new List<Observation>();
            foreach(var observation in observations)
            {
                if(observation.Axes.Any(axis=>!axis.HasValue)) continue;
                double sum=0;
                for(int axis=0;axis<MetricCount;axis++) sum+=observation.Axes[axis]!.Value*normalized[axis];
                observation.Weighted=Quantize(sum);
                complete.Add(observation);
            }
            // Competition percentile over distinct gameplay candidates, rather than fixed score thresholds or skin count.
            int above=0;
            foreach(var tie in complete.GroupBy(o=>o.Weighted!.Value).OrderByDescending(g=>g.Key))
            {
                string grade = 10L*above < complete.Count ? "S"
                    : 100L*above < 30L*complete.Count ? "A"
                    : 2L*above < complete.Count ? "B" : "C";
                foreach(var observation in tie) observation.Grade=grade;
                above+=tie.Count();
            }
            foreach(var observation in observations)
            {
                var rating=new WeaponCardRating(Array.AsReadOnly(observation.Axes),observation.Weighted,observation.Weighted/10,
                    observation.Grade,complete.Count,cohort.Key.ComparisonModel);
                foreach(var row in observation.Rows) result[(row.Slot,row.StableId)]=rating;
            }
        }
        return new ReadOnlyDictionary<(int Slot,string StableId),WeaponCardRating>(result);
    }
}
