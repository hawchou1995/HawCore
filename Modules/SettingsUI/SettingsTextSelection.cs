using System;
namespace HawCore.SettingsUI;

// Cursor/selection boundaries must not split UTF-16 surrogate pairs.
internal static class SettingsTextSelection
{
    internal static int Boundary(string text, int index)
    {
        int p = Math.Clamp(index, 0, text.Length);
        if (p > 0 && p < text.Length && char.IsLowSurrogate(text[p]) && char.IsHighSurrogate(text[p - 1])) p--;
        return p;
    }
    internal static int Previous(string text, int index) => Boundary(text, Math.Max(0, index - 1));
    internal static int Next(string text, int index)
    {
        int p = Math.Clamp(index + 1, 0, text.Length);
        if (p < text.Length && p > 0 && char.IsLowSurrogate(text[p]) && char.IsHighSurrogate(text[p - 1])) p++;
        return p;
    }
    internal static int Hit(string text, float x, Func<string, float> measure)
    {
        if (!float.IsFinite(x) || x <= 0) return 0;
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (measure(text.Substring(0, Boundary(text, mid))) <= x) lo = mid; else hi = mid - 1;
        }
        lo = Boundary(text, lo);
        int next = Next(text, lo);
        if (next > lo && measure(text.Substring(0, next)) - x < x - measure(text.Substring(0, lo))) return next;
        return lo;
    }
}
