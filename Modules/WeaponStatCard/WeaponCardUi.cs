using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace HawCore.WeaponStatCard;

/// <summary>Pure presentation, placement, markup and font decisions for the weapon hover card.</summary>
internal sealed record RadarModel(int[] Axes, double[] Values);
internal sealed record WeaponCurveModel(double XMax, double YMax, double[] Xs, double[] Ys, double[] KeyX, double[] KeyY,
    string[] KeyLabels, double XStep, double YStep, double TriggerDamage, WeaponFalloff Falloff,
    double StartMeters, double? HalfMeters, double FloorMeters);
internal static class WeaponCardUi
{
    internal const int MetricCount = 5;
    internal static readonly string[] MetricLabels = { "普通DPS", "标准弱点DPS", "弹匣总伤", "补给效率", "扳机伤害" };
    private static readonly string[] RadarLabels = { "DPS", "弱点", "弹匣", "补给", "扳机" };
    private static readonly HashSet<string> SafeColors = new(StringComparer.OrdinalIgnoreCase)
    { "yellow", "red", "green", "blue", "white", "black", "cyan", "magenta", "orange", "purple", "gray", "grey" };
    private const string FontProbe = "武器情报";
    private static readonly string[] ReadableFonts =
    { "Microsoft YaHei UI", "Microsoft YaHei", "Source Han Sans SC", "Noto Sans CJK SC", "DengXian", "SimHei" };

    internal static string RadarLabel(int index) => index >= 0 && index < MetricCount ? RadarLabels[index] : string.Empty;
    internal const int AxisCount = 8;
    // Display order only; scoring keeps the canonical 0..7 axis identity.
    internal static readonly int[] AxisDisplayOrder = { 5, 2, 3, 0, 7, 4, 6, 1 };
    internal static readonly string[] AxisLabels = { "普通 DPS", "精准倍率", "满弹总伤", "补给效率", "单次扳机伤害", "有效射程", "硬直 DPS", "换弹效率" };
    internal static readonly string[] AxisShortLabels = { "普通", "精准", "满弹", "补给", "扳机", "射程", "硬直", "换弹" };

    internal static double? AxisRaw(WeaponStatCardData data, int axis, double extentMeters)
    {
        double? raw = axis switch
        {
            0 => MetricRaw(data, 0),
            1 => NonNegative(data.Extra?.Precision),
            2 => MetricRaw(data, 2),
            3 => PercentRaw(MetricRaw(data, 3)),
            4 => MetricRaw(data, 4),
            5 => extentMeters > 0 && double.IsFinite(extentMeters) ? PercentRaw(data.Extra?.Falloff?.AveragePercent(extentMeters)) : null,
            6 => NonNegative(data.Extra?.StaggerDps),
            7 => PercentRaw(data.Extra?.ReloadEfficiency),
            _ => null,
        };
        return raw.HasValue && double.IsFinite(raw.Value) ? raw : null;
    }
    private static double? MetricRaw(WeaponStatCardData data, int index)
        => index >= 0 && index < data.Metrics.Length && data.Metrics[index] is double value && double.IsFinite(value) && value >= 0 ? value : null;
    private static double? NonNegative(double? value) => value.HasValue && double.IsFinite(value.Value) && value.Value >= 0 ? value : null;
    private static double? PercentRaw(double? value) => value.HasValue && double.IsFinite(value.Value) && value.Value >= 0 && value.Value <= 100 ? value : null;
    internal static string Number(double value, string format = "0.##") => value.ToString(format, CultureInfo.InvariantCulture);
    internal static string FmtMeters(double value) => Number(value) + " m";
    internal static string AxisUnit(int axis) => axis is 3 or 5 or 7 ? "%" : string.Empty;
    internal static string AxisValue(int axis, double? raw) => axis >= 0 && axis < AxisCount && raw is double v && double.IsFinite(v) && v >= 0 ? Number(v) : string.Empty;
    internal static string AxisWeightText(WeaponCardRating? rating, int axis)
    {
        if (rating?.AxisWeights is not { } weights || weights.Count != AxisCount || axis < 0 || axis >= AxisCount) return string.Empty;
        double weight = weights[axis];
        if (!double.IsFinite(weight) || weight <= 0) return string.Empty;
        return Number(Math.Round(weight * 100), "0") + "%";
    }
    internal static string DisplayLabel(string label)
        => label.StartsWith("20%",StringComparison.Ordinal)&&label.EndsWith("补给效率",StringComparison.Ordinal)?"补给效率":label;
    // Splits a trailing display unit so the value stays large and its unit never wraps alone.
    internal static void SplitValue(string raw, out string value, out string unit)
    {
        value = (raw ?? string.Empty).Trim(); unit = string.Empty;
        if (value.Length == 0) return;
        int space = value.LastIndexOf(' ');
        if (space > 0 && space < value.Length - 1)
        {
            string tail = value.Substring(space + 1).Trim();
            if (tail.Length <= 6 && tail.Length > 0 && !char.IsDigit(tail[0]) && tail.IndexOfAny(new[] { '–', '~', '～' }) < 0)
            {
                value = value.Substring(0, space).Trim(); unit = tail; return;
            }
        }
        char last = value[value.Length - 1];
        if (value.Length > 1 && (last == '%' || last == '×'))
        {
            string head = value.Substring(0, value.Length - 1);
            if (double.TryParse(head, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) { value = head; unit = last.ToString(); }
        }
    }
    internal static double PoolExtent(WeaponCardRating? rating, WeaponStatCardData data)
    {
        double pool = rating?.RangeMeters ?? 0;
        if (double.IsFinite(pool) && pool > 0) return pool;
        double end = data.Extra?.Falloff?.EndMeters ?? 0;
        return double.IsFinite(end) && end > 0 ? end : 0;
    }
    internal static int EnabledAxisCount(WeaponCardRating? rating)
    {
        var flags = rating?.EnabledAxes;
        if (flags == null) return AxisCount;
        int count = 0;
        for (int i = 0; i < AxisCount && i < flags.Count; i++) if (flags[i]) count++;
        return count;
    }
    internal static double? WeaknessDps(WeaponStatCardData data)
    {
        double? value = MetricRaw(data, 1);
        return value.HasValue && double.IsFinite(value.Value) ? value : null;
    }
    internal static string? FalloffLine(WeaponStatCardData data)
    {
        var falloff = data.Extra?.Falloff;
        if (falloff == null || falloff.RetentionAt(0) == null || !double.IsFinite(falloff.StartMeters) || !double.IsFinite(falloff.EndMeters)) return null;
        return Number(falloff.StartMeters) + "–" + Number(falloff.EndMeters);
    }
    internal static float EstimateWidth(string text, float fontSize)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        float width = 0;
        foreach (char ch in text) width += ch >= 0x2E80 ? fontSize : ch == ' ' ? fontSize * .35f : fontSize * .62f;
        return (float)Math.Ceiling(width) + 2;
    }
    internal static double NiceStep(double span, int target)
    {
        if (!(span > 0) || target < 1) return 1;
        double raw = span / target, power = Math.Pow(10, Math.Floor(Math.Log10(raw))), norm = raw / power;
        double step = norm <= 1 ? 1 : norm <= 2 ? 2 : norm <= 2.5 ? 2.5 : norm <= 5 ? 5 : 10;
        return step * power;
    }
    internal static double[] Ticks(double max, double step)
    {
        if (!(max > 0) || !(step > 0) || !double.IsFinite(max) || !double.IsFinite(step)) return Array.Empty<double>();
        var list = new List<double>();
        for (int i = 0; i <= 64; i++)
        {
            double value = i * step;
            if (value > max + 1e-9) break;
            list.Add(value);
        }
        if (list.Count == 0) list.Add(0);
        return list.ToArray();
    }
    internal static string CurveReadout(WeaponFalloff? falloff, double triggerDamage, double meters)
    {
        if (falloff == null || meters < 0 || falloff.RetentionAt(meters) is not double retention || !double.IsFinite(retention)) return string.Empty;
        double damage = triggerDamage * retention;
        if (!double.IsFinite(damage)) return string.Empty;
        return Number(meters, "0.0") + " m　伤害 " + Number(damage) + "　保留 " + Number(retention * 100, "0.0") + "%";
    }
    // Enabled axes in reference display order; an enabled axis without a real score returns null so the radar never shrinks into a pseudo shape.
    internal static RadarModel? RadarPolygon(WeaponCardRating? rating)
    {
        var axes = rating?.Axes;
        if (axes == null || axes.Count != AxisCount) return null;
        var flags = rating!.EnabledAxes;
        var indices = new List<int>(AxisCount);
        var values = new List<double>(AxisCount);
        foreach (int i in AxisDisplayOrder)
        {
            if (flags != null && i < flags.Count && !flags[i]) continue;
            if (axes[i] is not double score || !double.IsFinite(score) || score < 0) return null;
            indices.Add(i);
            values.Add(Math.Clamp((score - 50d) / 50d, 0d, 1d));
        }
        return indices.Count >= WeaponCardRanking.MinimumEnabledAxes ? new RadarModel(indices.ToArray(), values.ToArray()) : null;
    }
    // Builds the distance-damage curve over the shared pool range with a small display margin.
    internal static WeaponCurveModel? BuildCurve(WeaponStatCardData data, double poolExtent)
    {
        var falloff = data.Extra?.Falloff;
        if (falloff == null || falloff.RetentionAt(0) is not double) return null;
        if (data.Metrics.Length <= 4 || data.Metrics[4] is not double trigger || !double.IsFinite(trigger) || trigger < 0) return null;
        double extent = double.IsFinite(poolExtent) && poolExtent > 0 ? poolExtent : falloff.EndMeters;
        if (!double.IsFinite(extent) || extent <= 0) return null;
        double xMax = Math.Max(extent, falloff.EndMeters) * 1.08;
        if (!double.IsFinite(xMax) || xMax <= 0) return null;
        double yMax = trigger > 0 ? trigger * 1.12 : 1;
        var xs = new List<double>(); var ys = new List<double>();
        void Point(double x, double y)
        {
            x = Math.Clamp(x, 0, xMax); y = Math.Clamp(y, 0, yMax);
            xs.Add(x); ys.Add(y);
        }
        double start = Math.Clamp(falloff.StartMeters, 0, xMax);
        double full = trigger, floorDamage = trigger * falloff.MinimumRetention;
        if (falloff.IsStep)
        {
            if (falloff.StartMeters <= 0) { Point(0, floorDamage); if (xMax > 0) Point(xMax, floorDamage); }
            else if (falloff.StartMeters >= xMax) { Point(0, full); Point(xMax, full); }
            else
            {
                Point(0, full); Point(start, full); Point(start, floorDamage); Point(xMax, floorDamage);
            }
        }
        else
        {
            var samples = new List<double> { 0, xMax };
            void Sample(double x) { if (x > 0 && x < xMax) samples.Add(x); }
            Sample(falloff.StartMeters); Sample(falloff.FloorMeters); Sample(falloff.EndMeters);
            if (falloff.HalfMeters is double half) Sample(half);
            samples.Sort();
            double last = double.NaN;
            foreach (double x in samples)
            {
                if (x <= last + 1e-9) continue;
                last = x;
                double retention = falloff.RetentionAt(x) ?? falloff.MinimumRetention;
                Point(x, trigger * retention);
            }
            if (xs.Count == 1) Point(xMax, trigger * (falloff.RetentionAt(xMax) ?? falloff.MinimumRetention));
        }
        if (xs.Count < 2) return null;
        var keyX = new List<double>(); var keyY = new List<double>(); var labels = new List<string>();
        keyX.Add(start); keyY.Add(full); labels.Add("起衰 " + FmtMeters(falloff.StartMeters));
        // A step jumps straight from full damage to its floor; a half point would sit on the vertical edge and stack on the start/floor labels.
        if (falloff.HalfMeters is double halfMeters && !falloff.IsStep)
        {
            keyX.Add(Math.Clamp(halfMeters, 0, xMax)); keyY.Add(trigger * 0.5); labels.Add("半伤 " + FmtMeters(halfMeters));
        }
        double floorX = Math.Clamp(falloff.FloorMeters, 0, xMax);
        keyX.Add(floorX); keyY.Add(trigger * (falloff.RetentionAt(floorX) ?? falloff.MinimumRetention)); labels.Add("触底 " + FmtMeters(falloff.FloorMeters));
        double xStep = NiceStep(xMax, 5), yStep = NiceStep(yMax, 5);
        return new WeaponCurveModel(xMax, yMax, xs.ToArray(), ys.ToArray(), keyX.ToArray(), keyY.ToArray(), labels.ToArray(),
            xStep, yStep, trigger, falloff, falloff.StartMeters, falloff.HalfMeters, falloff.FloorMeters);
    }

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

    // Complete finite axes (legacy five or eight) form the compatibility polygon; never invent missing scores.
    internal static double[]? RadarValues(WeaponCardRating? rating)
    {
        var axes = rating?.Axes;
        if (axes == null || (axes.Count != MetricCount && axes.Count != AxisCount)) return null;
        var result = new double[axes.Count];
        for (int i = 0; i < axes.Count; i++)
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
