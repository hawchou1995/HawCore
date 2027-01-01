using System.Diagnostics;
using UnityEngine;

namespace HawCore.WeaponStatCard;

/// <summary>
/// Plugin-lifetime readable CJK font for the weapon hover card. The expensive one-time dynamic font
/// creation runs once during plugin loading on the Unity main thread (Prewarm) and is shared by the
/// picker, so the first hover frame never pays creation or defers; a failed prewarm leaves the
/// existing one-frame deferred fallback untouched. Released with the plugin lifetime.
/// </summary>
internal static class ReadableFontCache
{
    private static Font? cached;
    private static bool owned;
    private static bool prewarmTried;

    internal static bool TryBorrow(out Font? font)
    {
        font = WeaponCardRenderGuard.FontOrNull(cached);
        if (font is not null) return true;
        if (cached is not null) { cached = null; owned = false; }
        return false;
    }

    // Loading-phase prewarm on the Unity main thread; never reads GUI.skin outside a GUI callback.
    internal static Font? Prewarm()
    {
        if (TryBorrow(out var ready)) return ready;
        Font? created = null;
        try { created = WeaponCardUi.CreateReadableFont(); } catch { created = null; }
        if (created is null) return null;
        cached = created; owned = true;
        return created;
    }

    // One-shot main-thread prewarm gate: inactive startup does nothing, a later enable prepares
    // once, and weight edits/toggles or a failed attempt never retry in a loop.
    internal static bool EnsurePrewarm(bool active,out bool attempted,out string stage,out long ticks)
    {
        attempted=false;stage="skipped";ticks=0;
        if(!active)return false;
        if(prewarmTried){stage="cached";return TryBorrow(out _);}
        prewarmTried=true;attempted=true;
        long started=Stopwatch.GetTimestamp();
        bool hadCached=TryBorrow(out _);
        Font? font=Prewarm();
        ticks=Stopwatch.GetTimestamp()-started;
        stage=font is null?"failed":hadCached?"cached":"created";
        return font is not null;
    }

    // Failed-prewarm fallback: always creates an owned font; shared cached fonts are borrowed by
    // the overlay before this path so release never destroys the plugin-owned shared font.
    internal static Font? CreateOwned()=>WeaponCardUi.CreateReadableFont();

    internal static void Release()
    {
        var font = cached; bool destroy = owned;
        cached = null; owned = false; prewarmTried = false;
        if (!destroy || font is null || !WeaponCardRenderGuard.Alive(font)) return;
        try { UnityEngine.Object.Destroy(font); } catch { }
    }
}
