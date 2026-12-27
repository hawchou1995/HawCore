namespace HawCore.WeaponStatCard;

/// <summary>Keep the last valid raw configuration and its normalized runtime counterpart together.</summary>
internal sealed class WeaponCardWeightConfig
{
    private IReadOnlyList<double> raw=Array.AsReadOnly(new[]{30d,30d,15d,15d,10d});
    internal WeaponCardWeights Weights {get;}=WeaponCardWeights.Default;
    internal IReadOnlyList<double> Raw=>raw;

    internal static bool MayRestoreOnDisk(bool revisionMatches,bool currentMatches,bool stableStamp,bool stableHash)
        =>revisionMatches&&currentMatches&&stableStamp&&stableHash;
    internal bool TryAccept(IReadOnlyList<double> proposed,out bool changed)
    {
        changed=false;
        if(proposed==null||proposed.Count!=WeaponCardRanking.MetricCount)return false;
        var snapshot=proposed.ToArray();
        if(raw.SequenceEqual(snapshot))return true;
        if(!Weights.TrySet(snapshot))return false;
        raw=Array.AsReadOnly(snapshot); changed=true;
        return true;
    }
}
