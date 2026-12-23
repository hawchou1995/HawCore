using System;
using System.Collections.Generic;
using System.IO;

namespace HawCore.Modules.Lobby;

// Minimal INI value reader used only to carry values from old English RandomLevel keys into the
// new Chinese keys. It never writes; BepInEx ConfigFile stays the only writer of the module cfg.
internal sealed class LegacyIniValues
{
    private readonly Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    private LegacyIniValues() { }

    internal static LegacyIniValues Load(string path)
    {
        var result = new LegacyIniValues();
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return result;
            var section = string.Empty;
            foreach (var raw in File.ReadAllText(path).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith(";", StringComparison.Ordinal))
                {
                    continue;
                }

                if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal))
                {
                    section = line.Substring(1, line.Length - 2).Trim();
                    continue;
                }

                var equals = line.IndexOf('=');
                if (equals <= 0) continue;
                var key = line.Substring(0, equals).Trim();
                var value = line.Substring(equals + 1).Trim();
                var id = section + "\u0000" + key;
                if (!result.values.ContainsKey(id)) result.values[id] = value;
            }
        }
        catch
        {
            // Compatibility is best effort; a missing or broken legacy file simply keeps defaults.
        }

        return result;
    }

    internal bool TryGet(string section, string key, out string value)
        => values.TryGetValue(section + "\u0000" + key, out value);

    internal bool GetBool(string section, string key, bool fallback)
    {
        if (!TryGet(section, key, out var raw)) return fallback;
        if (string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase)) return false;
        return fallback;
    }

    internal int GetInt(string section, string key, int fallback)
        => TryGet(section, key, out var raw) && int.TryParse(raw, out var value) ? value : fallback;

    internal string GetString(string section, string key, string fallback)
        => TryGet(section, key, out var raw) ? raw : fallback;
}
