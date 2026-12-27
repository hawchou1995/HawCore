#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using BepInEx.Logging;

namespace HawCore;

/// <summary>
/// Shared enemy-name table backed by KillFeed's existing HawChow.KillFeed.EnemyNames.json.
/// Resolve returns explicit rule -> enabled Names default -> caller fallback; TryResolveOverride
/// returns explicit Rules plus custom Names entries (new IDs or nicknames differing from the bundled
/// defaults, while UseHikariaDefaults is enabled). Unchanged bundled nicknames are never reported so
/// callers with their own language tables (e.g. MagicRin) keep their own names for stock enemies.
/// </summary>
public static class HawEnemyNames
{
    private const string FileName = "HawChow.KillFeed.EnemyNames.json";
    private const string DefaultSource = "Tuesday1028/GTFO_DamageAnalyzer@672db61e6ae2749588aa3c2c2e033fcfa5850075/Settings/EnemyIDNames.json";
    private static readonly object Gate = new();
    private static readonly NameFile Bundled = CreateBundled();
    private static readonly Dictionary<uint, string> BundledDefaults = BuildDefaults(Bundled.Names);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly ManualLogSource? Log = CreateLog();

    private static Snapshot _snapshot = Snapshot.Empty;
    private static volatile bool _loaded;
    private static string? _loadedPath;
    private static DateTime _stamp;
    private static float _tickCheckAt;
    private static long _wallCheckAt;
    private static int _revision;

    internal static Func<string?> LegacyConfigDirectoryProbe { get; set; } = DefaultLegacyDirectory;
    internal static Func<long> WallClockMs { get; set; } = static () => Environment.TickCount64;

    public static int Revision => Volatile.Read(ref _revision);

    public static string Resolve(uint id, string rawName, string fallback)
    {
        EnsureFresh();
        Snapshot snapshot = Volatile.Read(ref _snapshot);
        if (MatchRule(snapshot.Rules, id, rawName, out string? hit)) return hit!;
        string key = NormalizeRaw(rawName);
        if (snapshot.UseDefaults && snapshot.Defaults.TryGetValue(id, out string? name) && !string.IsNullOrWhiteSpace(name)) return name;
        return !string.IsNullOrWhiteSpace(fallback) ? fallback : key;
    }

    public static bool TryResolveOverride(uint id, string rawName, out string name)
    {
        EnsureFresh();
        Snapshot snapshot = Volatile.Read(ref _snapshot);
        if (MatchRule(snapshot.Rules, id, rawName, out string? hit)
            || snapshot.NameOverrides.TryGetValue(id, out hit))
        {
            name = hit!;
            return true;
        }
        name = null!;
        return false;
    }

    // Optional host tick (KillFeed already ticks names); direct Resolve/TryResolveOverride calls also
    // self-refresh on a 2-second wall-clock throttle so consumers without a tick loop still hot-reload.
    public static void Tick(float now)
    {
        lock (Gate)
        {
            if (_loaded && now < _tickCheckAt) return;
            _tickCheckAt = now + 2f;
            ReloadIfNeededLocked();
        }
    }

    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _snapshot = Snapshot.Empty;
            _loaded = false;
            _loadedPath = null;
            _stamp = default;
            _tickCheckAt = 0f;
            _wallCheckAt = 0;
            _revision = 0;
        }
    }

    private static bool MatchRule(Dictionary<(uint, string), string> rules, uint id, string? rawName, out string? display)
    {
        display = null;
        if (rules.Count == 0) return false;
        string key = NormalizeRaw(rawName);
        if (rules.TryGetValue((id, key), out display)) return true;
        if (id != 0 && rules.TryGetValue((0, key), out display)) return true;
        display = null;
        return false;
    }

    private static string NormalizeRaw(string? rawName) => string.IsNullOrWhiteSpace(rawName) ? "Unknown" : rawName!;

    private static void EnsureFresh()
    {
        long now = WallClockMs();
        if (_loaded && now < Volatile.Read(ref _wallCheckAt)) return;
        lock (Gate)
        {
            now = WallClockMs();
            if (_loaded && now < _wallCheckAt) return;
            _wallCheckAt = now + 2000;
            ReloadIfNeededLocked();
        }
    }

    private static string ResolveSharedPath() => Path.Combine(HawSettings.Root, FileName);

    private static string? DefaultLegacyDirectory()
    {
        try { return BepInEx.Paths.ConfigPath; } catch { return null; }
    }

    private static void ReloadIfNeededLocked()
    {
        string path;
        try { path = ResolveSharedPath(); } catch (Exception error) { Warn("path unavailable: " + error.Message); return; }

        bool pathChanged = !_loaded || !string.Equals(_loadedPath, path, StringComparison.Ordinal);
        DateTime stamp = File.GetLastWriteTimeUtc(path);
        if (!pathChanged && stamp == _stamp) return;

        // Record the attempted stamp before parsing (same contract as KillFeed): a broken file is not
        // retried until its timestamp changes, and the previous valid snapshot stays live.
        _loadedPath = path;
        _stamp = stamp;
        try
        {
            if (!File.Exists(path))
            {
                if (!pathChanged) throw new FormatException("Name file missing.");
                SeedMissingFile(path);
                _stamp = File.GetLastWriteTimeUtc(path);
            }

            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 256 * 1024) throw new FormatException("Name file missing or exceeds 256 KiB.");
            NameFile? config = JsonSerializer.Deserialize<NameFile>(File.ReadAllText(path), JsonOptions);
            if (config?.Rules == null || config.Rules.Count > 1024) throw new FormatException("Rules must be an array with at most 1024 entries.");
            var rules = IndexRules(config.Rules);
            var defaults = BuildDefaults(config.Names ?? Bundled.Names);
            var nameOverrides = BuildNameOverrides(defaults, config.UseHikariaDefaults);
            Volatile.Write(ref _snapshot, new Snapshot(rules, defaults, nameOverrides, config.UseHikariaDefaults));
            _loaded = true;
            Interlocked.Increment(ref _revision);
            Info($"[NAMES] shared enemy names loaded;defaults={defaults.Count};enabled={config.UseHikariaDefaults};overrides={config.Rules.Count};file={path}");
        }
        catch (Exception error)
        {
            Warn("keeping previous valid mappings: " + error.Message);
        }
    }

    private static void SeedMissingFile(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        if (File.Exists(path)) return;

        string? legacyDir = null;
        try { legacyDir = LegacyConfigDirectoryProbe?.Invoke(); } catch { }
        if (!string.IsNullOrWhiteSpace(legacyDir))
        {
            string legacyPath = Path.Combine(legacyDir!, FileName);
            bool sameFile = string.Equals(Path.GetFullPath(legacyPath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
            if (!sameFile && File.Exists(legacyPath))
            {
                try
                {
                    File.Copy(legacyPath, path, overwrite: false);
                    return;
                }
                catch (IOException) when (File.Exists(path)) { return; }
            }
        }

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(Bundled, JsonOptions);
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            stream.Write(bytes, 0, bytes.Length);
        }
        catch (IOException) when (File.Exists(path))
        {
            // Another writer created the shared file concurrently; load it normally below.
        }
    }

    private static Dictionary<(uint, string), string> IndexRules(IReadOnlyList<EnemyNameRule> rules)
    {
        var index = new Dictionary<(uint, string), string>(rules.Count);
        foreach (EnemyNameRule rule in rules)
        {
            if (!Valid(rule)) throw new FormatException("Rules need RawName and a single-line DisplayName up to 96 characters.");
            index.TryAdd((rule.DataBlockId, rule.RawName), rule.DisplayName); // first match wins, ordinal comparer
        }
        return index;
    }

    private static bool Valid(EnemyNameRule? rule)
        => rule != null && !string.IsNullOrWhiteSpace(rule.RawName) && !string.IsNullOrWhiteSpace(rule.DisplayName)
            && rule.RawName.Length <= 256 && rule.DisplayName.Length <= 96
            && !rule.DisplayName.Contains('\n') && !rule.DisplayName.Contains('\r');

    private static Dictionary<uint, string> BuildDefaults(List<NameGroup>? groups)
    {
        if (groups == null || groups.Count > 1024) throw new FormatException("Invalid default name groups.");
        var result = new Dictionary<uint, string>();
        foreach (NameGroup? group in groups)
        {
            if (group?.IDs == null || group.IDs.Count > 1024 || string.IsNullOrWhiteSpace(group.Name)
                || group.Name.Length > 96 || group.Name.Contains('\n') || group.Name.Contains('\r'))
                throw new FormatException("Invalid name group.");
            foreach (uint id in group.IDs) if (id != 0) result[id] = group.Name;
        }
        if (result.Count > 4096) throw new FormatException("Default map exceeds 4096 IDs.");
        return result;
    }

    private static NameFile CreateBundled() => new()
    {
        Source = DefaultSource,
        UseHikariaDefaults = true,
        Rules = new List<EnemyNameRule>(),
        Names = new List<NameGroup>
        {
            Group("菜花", 11, 26), Group("小白", 13, 24, 31), Group("大壮", 16, 28), Group("大姐", 18),
            Group("白触", 20), Group("隐身小白", 21), Group("瓜", 29), Group("黑刺", 30), Group("白刺", 33),
            Group("感染大姐", 34), Group("隐身大壮", 35), Group("妈", 36), Group("女皇", 37), Group("崽子", 38),
            Group("黑壮", 39), Group("隐身触手", 40), Group("黑触", 41), Group("大眼", 42, 43),
            Group("象拔蚌", 44, 58, 61), Group("装甲大眼", 45), Group("狗", 46), Group("黑瓜", 47),
            Group("变异菜花", 52), Group("变异小白", 53), Group("变异白触", 54), Group("变异女皇", 55),
            Group("变异大姐", 56), Group("变异大壮", 62), Group("变异崽子", 63)
        }
    };

    private static NameGroup Group(string name, params uint[] ids) => new() { Name = name, IDs = new List<uint>(ids) };

    private static ManualLogSource? CreateLog()
    {
        try { return Logger.CreateLogSource("HawCore.EnemyNames"); } catch { return null; }
    }

    private static void Info(string message) { try { Log?.LogInfo(message); } catch { } }
    private static void Warn(string message) { try { Log?.LogWarning("[NAMES] " + message); } catch { } }

    private static Dictionary<uint, string> BuildNameOverrides(Dictionary<uint, string> defaults, bool useDefaults)
    {
        var overrides = new Dictionary<uint, string>();
        if (!useDefaults) return overrides;
        foreach (var pair in defaults)
        {
            if (!BundledDefaults.TryGetValue(pair.Key, out string? bundledName)
                || !string.Equals(pair.Value, bundledName, StringComparison.Ordinal))
                overrides[pair.Key] = pair.Value;
        }
        return overrides;
    }

    private sealed class Snapshot
    {
        internal static readonly Snapshot Empty = new(new Dictionary<(uint, string), string>(), new Dictionary<uint, string>(), new Dictionary<uint, string>(), false);
        internal readonly Dictionary<(uint, string), string> Rules;
        internal readonly Dictionary<uint, string> Defaults;
        internal readonly Dictionary<uint, string> NameOverrides;
        internal readonly bool UseDefaults;
        internal Snapshot(Dictionary<(uint, string), string> rules, Dictionary<uint, string> defaults, Dictionary<uint, string> nameOverrides, bool useDefaults)
        { Rules = rules; Defaults = defaults; NameOverrides = nameOverrides; UseDefaults = useDefaults; }
    }

    private sealed class NameFile
    {
        public string? Source { get; set; }
        public bool UseHikariaDefaults { get; set; } = true;
        public List<NameGroup>? Names { get; set; }
        public List<EnemyNameRule>? Rules { get; set; } = new();
    }

    private sealed class NameGroup
    {
        public List<uint>? IDs { get; set; }
        public string? Name { get; set; }
    }

    private sealed class EnemyNameRule
    {
        public uint DataBlockId { get; set; }
        public string? RawName { get; set; }
        public string? DisplayName { get; set; }
    }
}
