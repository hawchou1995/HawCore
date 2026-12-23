namespace TeamModVersions;

/// <summary>
/// 旧版 conflictmodlist 配置的只读识别：旧文件里的 [Display] ShowMatchingMods 迁移到中文配置项。
/// 纯字符串解析，不写文件、不依赖 BepInEx 配置实现，供宿主与离线测试共用。
/// </summary>
public static class ConflictLegacyConfig
{
    public static bool HasKey(string configText, string section, string key)
        => TryReadRaw(configText, section, key, out _);

    public static bool TryReadBool(string configText, string section, string key, out bool value)
    {
        value = false;
        if (!TryReadRaw(configText, section, key, out var raw)) return false;
        var text = raw.Trim();
        if (text.Equals("true", System.StringComparison.OrdinalIgnoreCase)) { value = true; return true; }
        if (text.Equals("false", System.StringComparison.OrdinalIgnoreCase)) { value = false; return true; }
        return false;
    }

    public static bool TryReadLegacyShowMatching(string configText, out bool value)
        => TryReadBool(configText, ConflictDisplayOptions.LegacySection, ConflictDisplayOptions.LegacyShowMatchingModsKey, out value);

    private static bool TryReadRaw(string configText, string section, string key, out string value)
    {
        value = string.Empty;
        if (string.IsNullOrEmpty(configText)) return false;
        string? current = null;
        foreach (var rawLine in configText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("#", System.StringComparison.Ordinal) || line.StartsWith(";", System.StringComparison.Ordinal)) continue;
            if (line.StartsWith("[", System.StringComparison.Ordinal) && line.EndsWith("]", System.StringComparison.Ordinal))
            {
                current = line.Substring(1, line.Length - 2).Trim();
                continue;
            }
            if (!string.Equals(current, section, System.StringComparison.OrdinalIgnoreCase)) continue;
            var equals = line.IndexOf('=');
            if (equals <= 0) continue;
            if (string.Equals(line.Substring(0, equals).Trim(), key, System.StringComparison.OrdinalIgnoreCase))
            {
                value = line.Substring(equals + 1).Trim();
                return true;
            }
        }
        return false;
    }
}
