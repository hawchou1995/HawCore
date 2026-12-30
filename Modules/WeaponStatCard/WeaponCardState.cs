using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HawCore.WeaponStatCard;

internal readonly record struct WeaponCardScope(string Profile, string Rundown, int Slot);

/// <summary>Pure picker preferences with independent pin identity and never a mutation of GearManager.</summary>
internal sealed class WeaponCardState
{
    private sealed class ScopeState
    {
        internal readonly List<string> Pins = new(); // newest first, no cap
        internal readonly HashSet<string> PinSet = new(StringComparer.Ordinal);
        internal int? Metric;
        internal bool Descending = false;
        internal void RestorePins(IEnumerable<string> pins)
        {
            foreach(string pin in pins) { Pins.Add(pin); PinSet.Add(pin); }
        }
    }
    private readonly Dictionary<WeaponCardScope,ScopeState> state = new();
    private string? loadedPath;
    private string? expectedHash;
    internal bool CanSave { get; private set; } = true;
    internal string? LoadError { get; private set; }

    private static bool ValidScope(WeaponCardScope scope) => !string.IsNullOrWhiteSpace(scope.Profile)
        && !string.IsNullOrWhiteSpace(scope.Rundown) && WeaponCardRanking.IsGearSlot(scope.Slot);
    private static bool ValidMetric(WeaponCardScope scope,int? metric) => !metric.HasValue
        || (WeaponCardRanking.IsRankedSlot(scope.Slot) && metric.Value>=0 && metric.Value<=WeaponSortMenuPolicy.MaxMetric);
    private ScopeState GetOrCreate(WeaponCardScope scope)
    {
        if (!state.TryGetValue(scope,out var entry)) state.Add(scope,entry=new ScopeState());
        return entry;
    }
    internal bool TogglePin(WeaponCardScope scope,string id)
    {
        if (!ValidScope(scope) || string.IsNullOrWhiteSpace(id)) return false;
        var entry=GetOrCreate(scope);
        if (entry.PinSet.Remove(id)) { entry.Pins.Remove(id); return false; }
        entry.PinSet.Add(id); entry.Pins.Insert(0,id); return true;
    }
    internal bool IsPinned(WeaponCardScope scope,string id) => state.TryGetValue(scope,out var entry) && entry.PinSet.Contains(id);
    internal (int? Metric,bool Descending) GetSort(WeaponCardScope scope) => state.TryGetValue(scope,out var entry)
        ? (entry.Metric,entry.Descending) : (null,false);
    internal bool SetSort(WeaponCardScope scope,int? metric,bool descending)
    {
        if (!ValidScope(scope) || !ValidMetric(scope,metric)) return false;
        var entry=GetOrCreate(scope); entry.Metric=metric; entry.Descending=descending; return true;
    }
    internal void ClearSort(WeaponCardScope scope) => SetSort(scope,null,false);

    /// <summary>Rewrites legacy instance-bound pin keys to the current stable identity in place,
    /// preserving newest-first order and never touching other scopes or removing unmatched pins.</summary>
    internal bool MigratePins(WeaponCardScope scope,IReadOnlyDictionary<string,string> aliases)
    {
        if(!ValidScope(scope)||aliases.Count==0||!state.TryGetValue(scope,out var entry))return false;
        var next=new List<string>(entry.Pins.Count);
        var seen=new HashSet<string>(StringComparer.Ordinal);
        bool changed=false;
        foreach(string old in entry.Pins)
        {
            string mapped=aliases.TryGetValue(old,out string? target)?target:old;
            if(!string.Equals(mapped,old,StringComparison.Ordinal))changed=true;
            if(!seen.Add(mapped)){changed=true;continue;}
            next.Add(mapped);
        }
        if(!changed)return false;
        entry.Pins.Clear(); entry.Pins.AddRange(next);
        entry.PinSet.Clear(); foreach(string id in next) entry.PinSet.Add(id);
        return true;
    }

    /// <summary>Builds unambiguous legacy->stable aliases from a verified roster and migrates pins in place.</summary>
    internal bool MigratePinAliases(WeaponCardScope scope,IEnumerable<(string? LegacyId,string StableId)> rows)
    {
        var aliases=rows.Where(x=>x.LegacyId!=null&&!string.Equals(x.LegacyId,x.StableId,StringComparison.Ordinal))
            .GroupBy(x=>x.LegacyId!,StringComparer.Ordinal)
            .Where(g=>g.Select(x=>x.StableId).Distinct(StringComparer.Ordinal).Count()==1)
            .ToDictionary(g=>g.Key,g=>g.First().StableId,StringComparer.Ordinal);
        return MigratePins(scope,aliases);
    }


    internal IReadOnlyList<WeaponCardRow> Order(WeaponCardScope scope,IEnumerable<WeaponCardRow> rows)
    {
        TryOrder(scope,rows,out var ordered); return ordered;
    }
    internal bool TryOrder(WeaponCardScope scope,IEnumerable<WeaponCardRow> rows,out IReadOnlyList<WeaponCardRow> ordered)
        => TryOrder(scope,rows,out ordered,out _);

    internal bool TryOrder(WeaponCardScope scope,IEnumerable<WeaponCardRow> rows,out IReadOnlyList<WeaponCardRow> ordered,out bool metricSortApplied)
        => TryOrder(scope,rows,out ordered,out metricSortApplied,null);

    /// <summary>False only means ambiguous/invalid roster; true permits applying the returned order.
    /// A requested metric can be unavailable while a safe pin-first, original-ordinal fallback remains valid.
    /// Ratings are optional precomputed scores for Metric=5; null computes them with default weights.</summary>
    internal bool TryOrder(WeaponCardScope scope,IEnumerable<WeaponCardRow> rows,out IReadOnlyList<WeaponCardRow> ordered,out bool metricSortApplied,
        IReadOnlyDictionary<(int Slot,string StableId),WeaponCardRating>? ratings)
    {
        var input=rows.ToArray();
        ordered=input;
        metricSortApplied=false;
        if (!ValidScope(scope) || input.Any(row=>row==null || row.Slot!=scope.Slot || string.IsNullOrWhiteSpace(row.StableId) || row.Ordinal<0)
            || input.Select(row=>row.StableId).Distinct(StringComparer.Ordinal).Count()!=input.Length
            || input.Select(row=>row.Ordinal).Distinct().Count()!=input.Length) return false;
        state.TryGetValue(scope,out var entry);
        var ranks=entry?.Pins.Select((id,i)=>(id,i)).ToDictionary(x=>x.id,x=>x.i,StringComparer.Ordinal)
            ?? new Dictionary<string,int>(StringComparer.Ordinal);
        int PinRank(WeaponCardRow row)=>ranks.TryGetValue(row.StableId,out int rank)?rank:int.MaxValue;
        var pinned=input.Where(row=>PinRank(row)!=int.MaxValue).OrderBy(PinRank).ToArray();
        var loose=input.Where(row=>PinRank(row)==int.MaxValue);
        var sort=GetSort(scope);
        if (!sort.Metric.HasValue)
        {
            var looseOrdered=sort.Descending?loose.OrderByDescending(row=>row.Ordinal):loose.OrderBy(row=>row.Ordinal);
            ordered=pinned.Concat(looseOrdered).ToArray();
            return true;
        }
        int metric=sort.Metric.Value;
        // Metric 5 is the existing composite score; 6..10 are single-axis sort keys over the same full-pool metric model.
        var scores=metric==WeaponCardRanking.OverallSortMetric ? ratings??WeaponCardRanking.Rate(input,WeaponCardWeights.Default) : null;
        var extents=new Dictionary<string,double>(StringComparer.Ordinal);
        double SortExtent(WeaponCardRow row)
        {
            if(metric<=WeaponCardRanking.OverallSortMetric||string.IsNullOrWhiteSpace(row.ComparisonModel))return 0d;
            string model=row.ComparisonModel??string.Empty;
            if(!extents.TryGetValue(model,out double extent))
                extents[model]=extent=WeaponCardRanking.RangeExtent(input.Where(other=>string.Equals(other.ComparisonModel,row.ComparisonModel,StringComparison.Ordinal)));
            return extent;
        }
        var measured=loose.Select(row=>(Row:row,Value:scores!=null?OverallScore(row,scores):WeaponCardRanking.SortValue(row,metric,SortExtent(row)))).ToArray();
        // The requested metric cannot compare heterogeneous models. Preserve valid pin order and native
        // loose order; keep the preference for a later compatible roster, never silently conflate models.
        if(measured.Where(x=>x.Value.HasValue).Select(x=>x.Row.ComparisonModel).Distinct(StringComparer.Ordinal).Skip(1).Any())
        {
            ordered=pinned.Concat(loose.OrderBy(row=>row.Ordinal)).ToArray();
            return true;
        }
        var byAvailability=measured.OrderBy(x=>x.Value.HasValue?0:1);
        var byMetric=sort.Descending?byAvailability.ThenByDescending(x=>x.Value):byAvailability.ThenBy(x=>x.Value);
        ordered=pinned.Concat(byMetric.ThenBy(x=>x.Row.Ordinal).Select(x=>x.Row)).ToArray();
        metricSortApplied=measured.Any(x=>x.Value.HasValue);
        return true;
    }
    private static double? OverallScore(WeaponCardRow row,IReadOnlyDictionary<(int Slot,string StableId),WeaponCardRating> ratings)
        => WeaponCardRanking.HasCompleteMetrics(row)
            && ratings.TryGetValue((row.Slot,row.StableId),out var rating)
            && rating?.Score is double score && double.IsFinite(score)
            && (string.IsNullOrEmpty(rating.ComparisonModel) || string.Equals(rating.ComparisonModel,row.ComparisonModel,StringComparison.Ordinal))
            ? score : null;

    private sealed class StoreDto
    {
        public int Version {get;set;}
        public List<ScopeDto?>? Scopes {get;set;}
    }
    private sealed class ScopeDto
    {
        public string? Profile {get;set;}
        public string? Rundown {get;set;}
        public int Slot {get;set;}
        public List<string>? Pins {get;set;}
        public int? Metric {get;set;}
        public bool Descending {get;set;}=true;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? OriginalDescending {get;set;}
    }
    private static readonly JsonSerializerOptions Format=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase,WriteIndented=true};
    private static byte[]? ReadIfPresent(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
    }
    private static string? Hash(byte[]? content)=>content==null?null:Convert.ToHexString(SHA256.HashData(content));

    internal static WeaponCardState Load(string path)
    {
        var result=new WeaponCardState();
        try
        {
            result.loadedPath=Path.GetFullPath(path);
            var bytes=ReadIfPresent(result.loadedPath);
            result.expectedHash=Hash(bytes);
            if(bytes==null) return result;
            var dto=JsonSerializer.Deserialize<StoreDto>(bytes,Format);
            if(dto==null || dto.Version!=1 || dto.Scopes==null) throw new InvalidDataException("Unsupported weapon card state schema.");
            foreach(var item in dto.Scopes)
            {
                if(item==null || item.Pins==null) throw new InvalidDataException("Missing scope data.");
                var scope=new WeaponCardScope(item.Profile??"",item.Rundown??"",item.Slot);
                if(!ValidScope(scope) || !ValidMetric(scope,item.Metric) || result.state.ContainsKey(scope)
                    || item.Pins.Any(string.IsNullOrWhiteSpace) || item.Pins.Distinct(StringComparer.Ordinal).Count()!=item.Pins.Count)
                    throw new InvalidDataException("Invalid or ambiguous weapon card scope.");
                var entry=result.GetOrCreate(scope); entry.RestorePins(item.Pins); entry.Metric=item.Metric;
                entry.Descending=item.Metric.HasValue?item.Descending:item.OriginalDescending??false;
            }
        }
        catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException)
        {
            // Never rewrite a malformed file with an empty store. Session-only state still works.
            result.state.Clear(); result.CanSave=false; result.LoadError=error.GetType().Name;
        }
        return result;
    }

    internal bool Save(string path)
    {
        if(!CanSave) return false;
        string? temp=null;
        bool tempOwned=false;
        try
        {
            string full=Path.GetFullPath(path);
            // A new state may create a file, but never overwrite one it did not successfully load.
            if(loadedPath!=null && !string.Equals(loadedPath,full,StringComparison.Ordinal)) return false;
            string? directory=Path.GetDirectoryName(full);
            if(string.IsNullOrEmpty(directory)) return false;
            var dto=new StoreDto{Version=1,Scopes=state.OrderBy(x=>x.Key.Profile,StringComparer.Ordinal).ThenBy(x=>x.Key.Rundown,StringComparer.Ordinal).ThenBy(x=>x.Key.Slot)
                .Select(x=>(ScopeDto?)new ScopeDto{Profile=x.Key.Profile,Rundown=x.Key.Rundown,Slot=x.Key.Slot,Pins=new List<string>(x.Value.Pins),Metric=x.Value.Metric,Descending=x.Value.Descending,OriginalDescending=x.Value.Metric.HasValue?null:x.Value.Descending}).ToList()};
            byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(dto,Format);
            string nextHash=Hash(bytes)!;
            // Serialize cooperating writers without blocking the game thread. Hash checks are best effort for
            // unrelated external writers: a noncooperating edit between final hash and rename cannot be excluded.
            using var mutex=new Mutex(false,"HawCoreWeaponCard-"+Hash(Encoding.UTF8.GetBytes(OperatingSystem.IsWindows()?full.ToUpperInvariant():full)));
            bool owned=false;
            try
            {
                try { owned=mutex.WaitOne(0); } catch(AbandonedMutexException){owned=true;}
                if(!owned || !string.Equals(Hash(ReadIfPresent(full)),expectedHash,StringComparison.Ordinal)) return false;
                if(nextHash==expectedHash) return true;
                Directory.CreateDirectory(directory);
                temp=Path.Combine(directory,Path.GetFileName(full)+"."+Guid.NewGuid().ToString("N")+".tmp");
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                { tempOwned=true; stream.Write(bytes); stream.Flush(true); }
                if(!string.Equals(Hash(ReadIfPresent(full)),expectedHash,StringComparison.Ordinal)) return false;
                // Same-directory rename: initial create cannot clobber a new file; replacement is one filesystem operation.
                File.Move(temp,full,overwrite:expectedHash!=null);
                tempOwned=false; temp=null; loadedPath=full; expectedHash=nextHash;
                return true;
            }
            finally { if(owned) mutex.ReleaseMutex(); }
        }
        catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException or WaitHandleCannotBeOpenedException)
        { return false; }
        finally { if(tempOwned && temp!=null) { try { File.Delete(temp); } catch { } } }
    }
}
