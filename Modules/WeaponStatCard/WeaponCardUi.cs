using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace HawCore.WeaponStatCard;

/// <summary>Pure presentation, placement, markup and font decisions for the weapon hover card.</summary>
internal static class WeaponCardUi
{
    internal const int MetricCount = 5;
    internal static readonly string[] MetricLabels = { "普通DPS", "标准弱点DPS", "弹匣总伤", "20% 补给效率", "扳机伤害" };
    private static readonly string[] RadarLabels = { "DPS", "弱点", "弹匣", "补给", "扳机" };
    private static readonly HashSet<string> SafeColors = new(StringComparer.OrdinalIgnoreCase)
    { "yellow", "red", "green", "blue", "white", "black", "cyan", "magenta", "orange", "purple", "gray", "grey" };
    private const string FontProbe = "武器情报";
    private static readonly string[] ReadableFonts =
    { "Microsoft YaHei UI", "Microsoft YaHei", "Source Han Sans SC", "Noto Sans CJK SC", "DengXian", "SimHei" };

    internal static string RadarLabel(int index) => index >= 0 && index < MetricCount ? RadarLabels[index] : string.Empty;

    internal static double? MetricValue(WeaponStatCardData data, int index)
        => index >= 0 && index < data.Metrics.Length && data.Metrics[index] is double value
            && double.IsFinite(value) && value >= 0 ? value : null;

    internal static string FormatMetric(int index, double? value, double? axis)
    {
        if (index < 0 || index >= MetricCount) return string.Empty;
        if (value is not double v || !double.IsFinite(v) || v < 0) return string.Empty;
        string text = v.ToString("0.##", CultureInfo.InvariantCulture) + (index == 3 ? "%" : index < 2 ? "/s" : " 伤害");
        string score = axis is double a && double.IsFinite(a)
            ? "　[" + a.ToString("0", CultureInfo.InvariantCulture) + "/100]" : string.Empty;
        return MetricLabels[index] + "：" + text + score;
    }

    internal static string OverallText(WeaponCardRating? rating)
    {
        if (rating?.Score is double score && double.IsFinite(score))
            return "综合 " + score.ToString("0.00", CultureInfo.InvariantCulture) + " / 10　"
                + (string.IsNullOrWhiteSpace(rating.Grade) ? "未评级" : rating.Grade);
        return "综合 未评级";
    }

    // Only a complete, finite five-axis rating forms a closed pentagon; never invent missing scores.
    internal static double[]? RadarValues(WeaponCardRating? rating)
    {
        var axes = rating?.Axes;
        if (axes == null || axes.Count != MetricCount) return null;
        var result = new double[MetricCount];
        for (int i = 0; i < MetricCount; i++)
        {
            if (axes[i] is not double value || !double.IsFinite(value) || value < 0) return null;
            result[i] = Math.Clamp(value / 100d, 0d, 1d);
        }
        return result;
    }

    internal static string SafeMarkup(string? raw) => Sanitize(raw, true);
    internal static string PlainText(string? raw) => Sanitize(raw, false);

    private static string Sanitize(string? raw, bool keepSafe)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        var text = new StringBuilder(raw.Length);
        int openColors = 0;
        for (int i = 0; i < raw.Length;)
        {
            if (raw[i] == '<')
            {
                int close = raw.IndexOf('>', i + 1);
                if (close > i)
                {
                    string tag = raw.Substring(i + 1, close - i - 1);
                    if (IsSafeColorTag(tag, out bool closing))
                    {
                        if (closing)
                        {
                            if (openColors > 0) { openColors--; if (keepSafe) text.Append(raw, i, close - i + 1); }
                        }
                        else { openColors++; if (keepSafe) text.Append(raw, i, close - i + 1); }
                        i = close + 1; continue;
                    }
                    if (LooksLikeTag(tag)) { i = close + 1; continue; }
                }
            }
            text.Append(raw[i++]);
        }
        if (keepSafe) for (int i = 0; i < openColors; i++) text.Append("</color>");
        return text.ToString();
    }

    private static bool IsSafeColorTag(string tag, out bool closing)
    {
        closing = string.Equals(tag, "/color", StringComparison.OrdinalIgnoreCase);
        if (closing) return true;
        if (!tag.StartsWith("color=", StringComparison.OrdinalIgnoreCase)) return false;
        string value = tag.Substring(6).Trim();
        if (value.Length > 1 && value[0] == '#')
        {
            if (value.Length is not (4 or 5 or 7 or 9)) return false;
            for (int i = 1; i < value.Length; i++) if (!IsHex(value[i])) return false;
            return true;
        }
        return SafeColors.Contains(value);
    }

    private static bool IsHex(char c) => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';

    private static bool LooksLikeTag(string tag)
    {
        if (tag.Length == 0) return false;
        if (tag[0] == '/') return tag.Length > 1 && char.IsLetter(tag[1]);
        if (!char.IsLetter(tag[0])) return false;
        foreach (char c in tag) if (c == '<' || c == '>') return false;
        return true;
    }

    private static float CardMargin(WeaponUiRect screen) => screen.W < 480 || screen.H < 360 ? 4f : 8f;

    /// <summary>Preferred region starts at frame.Info and expands right; only tiny screens use full width.</summary>
    internal static WeaponUiRect CardArea(WeaponUiRect info, WeaponUiRect screen)
    {
        if (!screen.Valid) return default;
        float margin = CardMargin(screen);
        float minX = screen.X + margin, maxX = screen.Right - margin, minY = screen.Y + margin, maxY = screen.Bottom - margin;
        if (maxX <= minX || maxY <= minY) return default;
        float x = minX, w = maxX - minX;
        if (info.Valid && screen.W >= 480)
        {
            x = Math.Clamp(info.X, minX, maxX);
            w = maxX - x;
            if (w <= 0) return default;
        }
        return new WeaponUiRect(x, minY, w, maxY - minY);
    }

    internal static WeaponUiRect PlaceCard(WeaponUiRect info, WeaponUiRect screen, float width, float height)
    {
        var area = CardArea(info, screen);
        if (!area.Valid || !float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0) return default;
        float w = Math.Min(width, area.W), h = Math.Min(height, area.H);
        if (w <= 0 || h <= 0) return default;
        float maxY = Math.Max(area.Y, area.Bottom - h);
        float y = Math.Clamp(info.Valid ? info.Y : area.Y, area.Y, maxY);
        return new WeaponUiRect(area.X, y, w, h);
    }

    internal static bool TryReuseFont(GUISkin? skin, out Font? font)
    {
        font = null;
        if (skin is null) return false;
        Font? label = null;
        try { label = skin.label?.font; } catch { label = null; }
        if (ReusableFont(label)) { font = label; return true; }
        Font? skinFont = null;
        try { skinFont = skin.font; } catch { skinFont = null; }
        if (skinFont is not null && !SameFont(skinFont, label) && ReusableFont(skinFont))
        { font = skinFont; return true; }
        return false;
    }

    private static bool SameFont(Font a, Font? b)
    {
        if (b is null) return false;
        try { return a.Pointer == b.Pointer; } catch { return false; }
    }

    private static bool ReusableFont(Font? font)
    {
        if (font is null) return false;
        try
        {
            if (font.WasCollected || font.Pointer == IntPtr.Zero || !font.dynamic) return false;
            string name = (font.name ?? string.Empty).ToLowerInvariant();
            bool cjk = false;
            foreach (string marker in new[] { "yahei", "simhei", "simsun", "dengxian", "source han", "noto sans cjk", "microsoft jhenghei", "wenquanyi", "arial unicode" })
                if (name.Contains(marker, StringComparison.Ordinal)) { cjk = true; break; }
            if (!cjk) return false;
            for (int i = 0; i < FontProbe.Length; i++) if (!font.HasCharacter(FontProbe[i])) return false;
            return true;
        }
        catch { return false; }
    }

    // Same IL2CPP-safe path as SettingsUI/TeamVersionsDriver; NoInlining keeps type-load failures local.
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static Font? CreateReadableFont()
    {
        var created = new Font();
        try
        {
            Font.Internal_CreateDynamicFont(created, new Il2CppStringArray(ReadableFonts), 18);
            if (!created.HasCharacter('武') || !created.HasCharacter('情'))
            { UnityEngine.Object.Destroy(created); return null; }
            return created;
        }
        catch { try { UnityEngine.Object.Destroy(created); } catch { } return null; }
    }
}
