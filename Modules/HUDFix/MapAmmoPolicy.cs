namespace HawCore.HUDFix;

internal readonly record struct MapPanelEvidence(bool PlayerLocal, bool PackLocal, nint Player, nint BackpackOwner, nint MapOwner, nint HudOwner, nint MapPanel, nint HudPanel, bool HudOwnerAbsent);
internal readonly record struct MapAmmoSample(bool EntryLoaded, bool EntryInBackpack, bool MapItemPresent, bool HudItemPresent, bool ShowsRelative, bool Infinite, bool AmmoSlotMatches, int Reserve, int Clip, float Scale, float Hud, float Map, bool VisibleZero);
internal enum MapAmmoAction { None, SetRelativeValue, RefreshText, SourcesDisagree }

/// <summary>Pure fail-closed reconciliation. The weapon and backpack values are evidence, never write targets.</summary>
internal static class MapAmmoPolicy
{
    internal static bool CanUsePanels(MapPanelEvidence e) => e.PlayerLocal && e.PackLocal && e.Player != 0
        && e.BackpackOwner == e.Player && e.MapOwner == e.Player
        // The HUD is obtained only from the local GuiManager.PlayerLayer; when its owner is available it must agree.
        && (e.HudOwnerAbsent ? e.HudOwner == 0 : e.HudOwner == e.Player)
        && e.MapPanel != 0 && e.HudPanel != 0 && e.MapPanel != e.HudPanel;

    internal static MapAmmoAction Decide(MapAmmoSample e)
    {
        if (!e.EntryLoaded || !e.EntryInBackpack || !e.MapItemPresent || !e.HudItemPresent || !e.ShowsRelative
            || e.Infinite || !e.AmmoSlotMatches || e.Reserve < 0 || e.Clip < 0 || !float.IsFinite(e.Scale) || e.Scale <= 0
            || !float.IsFinite(e.Hud) || e.Hud < 0 || !float.IsFinite(e.Map) || e.Map < 0)
            return MapAmmoAction.None;

        // Match the observed vanilla calculation without int overflow or artificially clamping custom map ammo limits.
        float expected = (e.Reserve + (float)e.Clip) * e.Scale;
        if (!float.IsFinite(expected))
            return MapAmmoAction.None;
        if (Math.Abs(expected - e.Hud) > 0.00001f)
            return Math.Abs(e.Map - e.Hud) > 0.00001f || (e.VisibleZero && Math.Max(expected, e.Hud) >= 0.01f)
                ? MapAmmoAction.SourcesDisagree : MapAmmoAction.None;
        if (Math.Abs(e.Map - e.Hud) > 0.00001f)
            return MapAmmoAction.SetRelativeValue;
        return e.VisibleZero && e.Hud >= 0.01f ? MapAmmoAction.RefreshText : MapAmmoAction.None;
    }

    internal static bool CanRun(bool plugin, bool patch, bool certain) => certain && !plugin && !patch;
    internal static bool ShouldSample(float now, float last) => float.IsFinite(now)
        && (!float.IsFinite(last) || now < last || now - last >= 0.25f);
}
