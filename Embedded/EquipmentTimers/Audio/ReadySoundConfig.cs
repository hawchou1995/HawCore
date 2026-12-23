using System;
using System.Collections.Generic;
using System.IO;

namespace HawChow.EquipmentTimers.Audio;

// Where one ready cue takes its sound from. "Native" is the pre-1.0.9 behaviour: the Wwise event the
// user picked in the config (ReadySoundEvent / PlayReadySound).
public enum ReadyCueSource
{
    Native = 0,
    None,
    WwiseEvent,
    PlayerVoice,
    WavFile
}

// One cue definition, already validated. Immutable so the per-completion path never re-parses anything.
public sealed class ReadyCueEntry
{
    public ReadyCueEntry(ReadyCueSource source, string eventName, string wavFile, float volume)
    {
        Source = source;
        EventName = eventName;
        WavFile = wavFile;
        Volume = volume;
    }

    public ReadyCueSource Source { get; }

    // Wwise event symbol (WwiseEvent) or native player-voice event symbol (PlayerVoice).
    public string EventName { get; }

    // Path relative to the plugin's Assets/Audio folder, '/'-separated (WavFile only).
    public string WavFile { get; }

    public float Volume { get; }

    public static ReadyCueEntry Native()
    {
        return new ReadyCueEntry(ReadyCueSource.Native, null, null, 1f);
    }

    public static ReadyCueEntry Silent()
    {
        return new ReadyCueEntry(ReadyCueSource.None, null, null, 1f);
    }
}

// The editable sound map. Everything here is pure: the game adapter resolves the event symbols and plays
// the WAV files, so the head-less tests can cover parsing, fallbacks and path safety on their own.
public sealed class ReadySoundConfig
{
    public const string FileName = "ready-sounds.json";
    public const string AudioFolder = "Audio";
    public const string AssetsFolder = "Assets";

    // Cue names that really exist in this mod: one per timer kind that owns a completion tracker. The
    // GlueGun read-out is a live charge display, not a completion, so it must NOT be listed here.
    public const string CueWeapon = "weapon";
    public const string CueScanner = "scanner";
    public const string CueMelee = "melee";

    private readonly Dictionary<string, ReadyCueEntry> _cues;

    private ReadySoundConfig(ReadyCueEntry fallback, Dictionary<string, ReadyCueEntry> cues, List<string> warnings)
    {
        Fallback = fallback ?? ReadyCueEntry.Native();
        _cues = cues ?? new Dictionary<string, ReadyCueEntry>(StringComparer.OrdinalIgnoreCase);
        Warnings = warnings ?? new List<string>();
    }

    // Used for a cue that has no entry of its own, and for every cue when the JSON cannot be read.
    public ReadyCueEntry Fallback { get; }

    public IReadOnlyList<string> Warnings { get; }

    public IReadOnlyDictionary<string, ReadyCueEntry> Cues
    {
        get { return _cues; }
    }

    // The shipped behaviour: every cue keeps the native Wwise event, except the BioTracker completion,
    // which plays the current character's own "Scan" voice line through the game's voice system.
    public static ReadySoundConfig Default()
    {
        var cues = new Dictionary<string, ReadyCueEntry>(StringComparer.OrdinalIgnoreCase)
        {
            { CueWeapon, ReadyCueEntry.Native() },
            { CueMelee, ReadyCueEntry.Native() },
            { CueScanner, new ReadyCueEntry(ReadyCueSource.PlayerVoice, "PLAY_CL_SCAN", null, 1f) }
        };
        return new ReadySoundConfig(ReadyCueEntry.Native(), cues, new List<string>());
    }

    // The cue that decides a row's sound. Unknown cue names always fall back to the default entry, so a
    // config edited for another mod version can never silence or invent a cue.
    public ReadyCueEntry For(string cueName)
    {
        if (cueName != null && _cues.TryGetValue(cueName, out ReadyCueEntry entry) && entry != null)
            return entry;
        return Fallback;
    }

    public bool TryGetExplicit(string cueName, out ReadyCueEntry entry)
    {
        entry = null;
        return cueName != null && _cues.TryGetValue(cueName, out entry) && entry != null;
    }

    public static bool TryParse(string json, out ReadySoundConfig config, out string error)
    {
        config = null;
        if (!MiniJson.TryParse(json, out JsonValue root, out error))
            return false;
        if (root.Kind != JsonKind.Object)
        {
            error = "the document root must be an object.";
            return false;
        }

        var warnings = new List<string>();
        ReadyCueEntry fallback = ReadyCueEntry.Native();
        if (root.TryGet("default", out JsonValue defaultNode))
        {
            if (TryReadEntry(defaultNode, "default", warnings, out ReadyCueEntry parsed))
                fallback = parsed;
            else
                warnings.Add("'default' is not a usable cue; keeping the native event.");
        }

        var cues = new Dictionary<string, ReadyCueEntry>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGet("cues", out JsonValue cuesNode))
        {
            if (cuesNode.Kind != JsonKind.Object)
            {
                warnings.Add("'cues' must be an object; every cue keeps the default sound.");
            }
            else
            {
                foreach (KeyValuePair<string, JsonValue> pair in cuesNode.Members)
                {
                    string name = pair.Key == null ? string.Empty : pair.Key.Trim().ToLowerInvariant();
                    if (name.Length == 0)
                    {
                        warnings.Add("a cue entry has an empty name and was ignored.");
                        continue;
                    }
                    if (TryReadEntry(pair.Value, name, warnings, out ReadyCueEntry parsed))
                        cues[name] = parsed;
                    else
                        warnings.Add("cue '" + name + "' is not usable; it keeps the default sound.");
                }
            }
        }
        else
        {
            warnings.Add("no 'cues' object; every cue keeps the default sound.");
        }

        config = new ReadySoundConfig(fallback, cues, warnings);
        error = null;
        return true;
    }

    private static bool TryReadEntry(JsonValue node, string name, List<string> warnings, out ReadyCueEntry entry)
    {
        entry = null;
        if (node == null || node.Kind != JsonKind.Object)
            return false;

        string type = node.TryGet("type", out JsonValue typeNode) ? typeNode.AsString() : null;
        if (type == null)
            return false;

        float volume = 1f;
        if (node.TryGet("volume", out JsonValue volumeNode) && volumeNode.TryAsDouble(out double requested))
            volume = requested < 0d ? 0f : (requested > 1d ? 1f : (float)requested);
        else if (volumeNode != null)
            warnings.Add("cue '" + name + "' has a non-numeric volume; using 1.0.");

        switch (type.Trim().ToLowerInvariant())
        {
            case "native":
            case "default":
                entry = ReadyCueEntry.Native();
                return true;
            case "none":
            case "off":
            case "silent":
                entry = ReadyCueEntry.Silent();
                return true;
            case "wwise":
            case "event":
            {
                string symbol = node.TryGet("event", out JsonValue eventNode) ? eventNode.AsString() : null;
                if (!ReadySoundSymbols.IsSafeSymbol(symbol))
                    return false;
                entry = new ReadyCueEntry(ReadyCueSource.WwiseEvent, symbol.Trim().ToUpperInvariant(), null, volume);
                return true;
            }
            case "playervoice":
            case "voice":
            {
                string symbol = node.TryGet("event", out JsonValue eventNode) ? eventNode.AsString() : null;
                if (!ReadySoundSymbols.IsSafeSymbol(symbol))
                    return false;
                entry = new ReadyCueEntry(ReadyCueSource.PlayerVoice, symbol.Trim().ToUpperInvariant(), null, volume);
                return true;
            }
            case "wav":
            case "file":
            case "audio":
            {
                string file = node.TryGet("file", out JsonValue fileNode) ? fileNode.AsString() : null;
                if (!ReadySoundPaths.IsSafeRelativeWav(file, out string normalized, out string reason))
                {
                    warnings.Add("cue '" + name + "' has an unusable file path (" + reason + ").");
                    return false;
                }
                entry = new ReadyCueEntry(ReadyCueSource.WavFile, null, normalized, volume);
                return true;
            }
            default:
                warnings.Add("cue '" + name + "' uses the unknown type '" + type + "'.");
                return false;
        }
    }
}

// Event symbols a user config may reference. Only symbols this mod can actually map to a verified
// interop constant are accepted: anything else is rejected instead of silently playing nothing.
public static class ReadySoundSymbols
{
    public const string PlayerVoiceScan = "PLAY_CL_SCAN";

    private static readonly string[] Known =
    {
        PlayerVoiceScan,
        "IMPLANTREADY",
        "IMPLANTREADYSMALL",
        "HUD_SCAN_COMPLETE_INDICATION",
        "BUTTONGENERICBLIPACTIVATED",
        "BUTTONGENERICBLIPONE"
    };

    public static bool IsSafeSymbol(string symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol))
            return false;
        string trimmed = symbol.Trim();
        if (trimmed.Length > 48)
            return false;
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_';
            if (!ok)
                return false;
        }
        return Array.IndexOf(Known, trimmed.ToUpperInvariant()) >= 0;
    }

    public static bool IsKnown(string symbol)
    {
        return IsSafeSymbol(symbol);
    }
}

// Path rules for a user-supplied WAV. A sound file may only come from inside the plugin's own
// Assets/Audio folder: no absolute path, no drive letter, no "..", no wildcard, no nested escape.
public static class ReadySoundPaths
{
    public const int MaxPathLength = 180;

    // The audio folder only exists relative to an ABSOLUTE plugin directory. A null/empty/relative base is
    // refused instead of being resolved against the process working directory, so a WAV can never be
    // picked up from wherever the game happened to start (fail closed -> the native event is used).
    public static string AudioRoot(string pluginDirectory)
    {
        if (!IsUsableRoot(pluginDirectory))
            return null;
        return Path.Combine(Path.Combine(pluginDirectory, ReadySoundConfig.AssetsFolder), ReadySoundConfig.AudioFolder);
    }

    public static string ConfigPath(string pluginDirectory)
    {
        string root = AudioRoot(pluginDirectory);
        return root == null ? null : Path.Combine(root, ReadySoundConfig.FileName);
    }

    public static bool IsUsableRoot(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return false;
        try
        {
            return Path.IsPathRooted(directory) && Path.GetFullPath(directory).Length > 3;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsSafeRelativeWav(string relative, out string normalized, out string reason)
    {
        normalized = null;
        reason = null;
        if (string.IsNullOrWhiteSpace(relative))
        {
            reason = "empty path";
            return false;
        }

        string trimmed = relative.Trim();
        if (trimmed.Length > MaxPathLength)
        {
            reason = "longer than " + MaxPathLength + " characters";
            return false;
        }
        if (trimmed.IndexOf(':') >= 0)
        {
            reason = "drive letters and stream names are not allowed";
            return false;
        }
        if (trimmed.StartsWith("/", StringComparison.Ordinal) || trimmed.StartsWith("\\", StringComparison.Ordinal))
        {
            reason = "absolute paths are not allowed";
            return false;
        }

        string[] segments = trimmed.Replace('\\', '/').Split('/');
        var rebuilt = new System.Text.StringBuilder(trimmed.Length);
        for (int i = 0; i < segments.Length; i++)
        {
            string segment = segments[i];
            if (segment.Length == 0)
            {
                reason = "empty path segment";
                return false;
            }
            if (segment == "." || segment == "..")
            {
                reason = "relative traversal is not allowed";
                return false;
            }
            for (int c = 0; c < segment.Length; c++)
            {
                char ch = segment[c];
                bool ok = (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9')
                          || ch == '_' || ch == '-' || ch == ' ' || ch == '.';
                if (!ok)
                {
                    reason = "unsupported character '" + ch + "'";
                    return false;
                }
            }
            if (i > 0)
                rebuilt.Append('/');
            rebuilt.Append(segment);
        }

        string candidate = rebuilt.ToString();
        if (!candidate.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
        {
            reason = "the file must end with .wav";
            return false;
        }
        string baseName = candidate.Substring(Math.Max(0, candidate.LastIndexOf('/') + 1));
        if (baseName.Length <= 4)
        {
            reason = "the file name is empty";
            return false;
        }
        normalized = candidate;
        return true;
    }

    // Full path of a validated relative path, or false when the result would leave the audio folder.
    public static bool TryResolve(string audioRoot, string relative, out string fullPath, out string reason)
    {
        fullPath = null;
        if (!IsSafeRelativeWav(relative, out string normalized, out reason))
            return false;
        if (!IsUsableRoot(audioRoot))
        {
            reason = "the plugin audio folder is unknown (no absolute plugin path)";
            return false;
        }

        try
        {
            string root = Path.GetFullPath(audioRoot);
            string combined = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
            string prefix = root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? root
                : root + Path.DirectorySeparatorChar;
            if (!combined.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                reason = "the resolved path leaves the audio folder";
                return false;
            }
            fullPath = combined;
            return true;
        }
        catch (Exception failure)
        {
            reason = failure.GetType().Name + ": " + failure.Message;
            return false;
        }
    }
}
