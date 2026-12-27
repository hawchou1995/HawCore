using System.Globalization;
using System.Text.RegularExpressions;

namespace TeamModVersions;

// The matrix is a view of *confirmed transmitted loaded-plugin lists*, not installed files.
// Unreceived lists are excluded from both columns and every comparison.
public sealed record ModEntry(string Id, string Name, string Version);
public sealed record PlayerColumn(ulong Id, string Name, ModEntry[]? Mods);
public enum CellKind { Highest, Lower, UnknownVersion, NotReported, NotSynced }
public sealed record VersionCell(string Text, CellKind Kind);
public sealed record ModRow(string Id, string Name, int Players, VersionCell[] Cells)
{
    public bool Conflict { get; init; }
    public bool VersionConflict {get;init;}
    public bool PresenceConflict {get;init;}
}
public sealed record ModSections(ModRow[] Differences, ModRow[] Matches)
{
    public ModRow[] Unverified {get;init;}=Array.Empty<ModRow>();
    public ModRow[] Singles {get;init;}=Array.Empty<ModRow>();
}

public static class Matrix
{
    // A duplicate roster identity is not two independent confirmed peers. Exclude ambiguous
    // identity snapshots, preserving the existing stable roster ordering for the others.
    public static PlayerColumn[] ConfirmedColumns(IReadOnlyList<PlayerColumn> players)
    {
        var unique=players.GroupBy(p=>p.Id).Where(g=>g.Count()==1).Select(g=>g.Key).ToHashSet();
        return players.Where(p=>p.Mods!=null&&unique.Contains(p.Id)).ToArray();
    }
    private sealed record Observation(string Name,string Text,ModVersion? Version,bool Ambiguous);

    private static Observation ReadGuid(IEnumerable<ModEntry> duplicates,string id)
    {
        var items=duplicates.ToArray();
        string name=items.Where(m=>!string.IsNullOrWhiteSpace(m.Name)).Select(m=>m.Name)
            .OrderBy(x=>x,StringComparer.Ordinal).FirstOrDefault()??id;
        string text=items.Select(m=>m.Version??"").OrderBy(x=>x,StringComparer.Ordinal).FirstOrDefault()??"";
        var versions=items.Select(m=>ModVersion.Parse(m.Version)).ToArray();
        if(items.Length==1)return new(name,text,versions[0],false);
        var first=versions[0];
        bool same=first!=null&&versions.All(v=>v!=null&&v.CompareTo(first)==0);
        // Unknown duplicate strings are still only unknown; conflicting duplicate entries cannot
        // be arbitrarily "last wins" and manufacture a lower or higher version for this peer.
        bool identicalUnknown=first==null&&versions.All(v=>v==null)&&items.All(m=>string.Equals(m.Version,text,StringComparison.Ordinal));
        return same?new(name,text,first,false):new(name,text,null,!identicalUnknown);
    }

    public static ModSections Build(IReadOnlyList<PlayerColumn> players, bool showMatches=false, bool rosterConfirmed=true)
    {
        // The lobby roster flag is displayed as uncertainty only. A decoded, unique current
        // member list is usable even while other member lists or the complete roster are unknown.
        var synced=ConfirmedColumns(players);
        var all=new Dictionary<string,Observation?[]>(StringComparer.Ordinal);
        for(int p=0;p<synced.Length;p++)
        {
            foreach(var group in synced[p].Mods!.Where(m=>m!=null&&!string.IsNullOrWhiteSpace(m.Id))
                         .GroupBy(m=>m.Id,StringComparer.Ordinal))
            {
                if(!all.TryGetValue(group.Key,out var cells))all.Add(group.Key,cells=new Observation?[synced.Length]);
                cells[p]=ReadGuid(group,group.Key);
            }
        }
        var rows=all.Select(entry=>
        {
            var(id,values)=entry;
            ModVersion? max=null;
            foreach(var v in values)if(v?.Version is ModVersion ver&&(max==null||ver.CompareTo(max)>0))max=ver;
            var cells=new VersionCell[synced.Length];
            int present=0,known=0;
            bool lower=false;
            for(int p=0;p<synced.Length;p++)
            {
                var observation=values[p];
                if(observation==null){cells[p]=new("清单无",CellKind.NotReported);continue;}
                present++;
                if(observation.Version==null){cells[p]=new(observation.Ambiguous?"重复GUID/未知":"版本未知",CellKind.UnknownVersion);continue;}
                known++;
                bool highest=observation.Version.CompareTo(max)==0;
                if(!highest)lower=true;
                cells[p]=new(observation.Text,highest?CellKind.Highest:CellKind.Lower);
            }
            string name=values.Where(x=>x!=null).Select(x=>x!.Name).OrderBy(x=>x,StringComparer.Ordinal).FirstOrDefault()??id;
            bool versionConflict=known>=2&&lower;
            // Even one confirmed loaded copy vs another confirmed list missing it is evidence.
            bool presenceConflict=synced.Length>=2&&present>=1&&present<synced.Length;
            return new ModRow(id,name,present,cells){Conflict=versionConflict||presenceConflict,VersionConflict=versionConflict,PresenceConflict=presenceConflict};
        }).ToArray();
        bool Match(ModRow row)=>row.Players>=2&&row.Players==synced.Length&&row.Cells.All(c=>c.Kind==CellKind.Highest);
        var differences=Sort(rows.Where(r=>r.VersionConflict)).Concat(Sort(rows.Where(r=>!r.VersionConflict&&r.PresenceConflict))).ToArray();
        var matches=showMatches?Sort(rows.Where(r=>!r.Conflict&&Match(r))):Array.Empty<ModRow>();
        return new ModSections(differences,matches)
        {
            Unverified=showMatches?Sort(rows.Where(r=>!r.Conflict&&r.Players>=2&&!Match(r))):Array.Empty<ModRow>(),
            Singles=showMatches?Sort(rows.Where(r=>!r.Conflict&&r.Players==1)):Array.Empty<ModRow>(),
        };
    }
    // Retain the original stable secondary order within each independent group.
    private static ModRow[] Sort(IEnumerable<ModRow> rows)=>rows.OrderByDescending(r=>r.Players)
        .ThenByDescending(r=>r.Name,StringComparer.OrdinalIgnoreCase).ThenBy(r=>r.Id,StringComparer.Ordinal).ToArray();
}
public sealed record ModVersion(int Major, int Minor, int Patch, int Revision, string[] Pre) : IComparable<ModVersion>
{
    private static readonly Regex Pattern = new(@"^([0-9]+)\.([0-9]+)(?:\.([0-9]+))?(?:\.([0-9]+))?(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$", RegexOptions.CultureInvariant);

    public static ModVersion? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 128) return null;
        var match = Pattern.Match(text.Trim());
        if (!match.Success) return null;
        var n = new int[4];
        for (int i = 0; i < 4; i++)
            if (match.Groups[i + 1].Success && !int.TryParse(match.Groups[i + 1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out n[i])) return null;
        return new(n[0], n[1], n[2], n[3], match.Groups[5].Success ? match.Groups[5].Value.Split('.') : Array.Empty<string>());
    }

    public int CompareTo(ModVersion? other)
    {
        if (other is null) return 1;
        int c = Major.CompareTo(other.Major);
        if (c == 0) c = Minor.CompareTo(other.Minor);
        if (c == 0) c = Patch.CompareTo(other.Patch);
        if (c == 0) c = Revision.CompareTo(other.Revision);
        if (c != 0) return c;
        if (Pre.Length == 0 || other.Pre.Length == 0) return (other.Pre.Length == 0 ? 0 : 1) - (Pre.Length == 0 ? 0 : 1);
        for (int i = 0; i < Math.Min(Pre.Length, other.Pre.Length); i++)
        {
            var a = Pre[i]; var b = other.Pre[i];
            bool na = a.All(ch => ch is >= '0' and <= '9'), nb = b.All(ch => ch is >= '0' and <= '9');
            if (na && nb)
            {
                a = a.TrimStart('0'); b = b.TrimStart('0');
                c = a.Length.CompareTo(b.Length);
                if (c == 0) c = string.CompareOrdinal(a, b);
            }
            else c = na != nb ? (na ? -1 : 1) : string.CompareOrdinal(a, b);
            if (c != 0) return c;
        }
        return Pre.Length.CompareTo(other.Pre.Length);
    }
}
