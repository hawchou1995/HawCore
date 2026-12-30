using System;
using Player;
using SNetwork;
using TMPro;

namespace HawCore.HUDFix;

/// <summary>Local first-person HUD only, using the existing main-thread poller.
/// Repairs the native health text/bar display through the game's own PUI_LocalPlayerStatus.UpdateHealth
/// when the bar fill is stale, or writes only the text when the bar is already correct. Never patches
/// native methods, invokes health setters, refreshes damage logic, or touches networking.</summary>
internal static class HealthDisplayRuntime
{
    private static readonly HealthDisplayPolicy Policy = new();
    private static Action<string>? log;
    private static bool enabled, inRound;
    private static HealthDisplayCadence cadence;
    private static int logCount;
    private static double nextLogAt;

    internal static void Install(Action<string>? report = null)
    {
        if (enabled) return;
        enabled = true; log = report; inRound = false;
        cadence.Reset(); ResetRound();
    }

    internal static void Uninstall()
    {
        enabled = inRound = false; log = null;
        cadence.Reset(); ResetRound();
    }

    private static void ResetRound()
    {
        Policy.ResetRound(); logCount = 0; nextLogAt = 0;
    }

    internal static void Tick(float now)
    {
        if (!enabled) return;
        bool poll = cadence.ShouldPoll(now, out bool invalidate);
        if (invalidate) Policy.Reset();
        if (!poll) return;
        try
        {
            if (GameStateManager.CurrentStateName != eGameStateName.InLevel)
            {
                if (inRound) ResetRound();
                inRound = false;
                return;
            }
            if (!inRound) { inRound = true; ResetRound(); }
            if (!TryCapture(out var sample, out _, out _)) { Policy.Reset(); return; }
            string? fix = Policy.Observe(sample);
            if (fix == null) return;
            // Capture again only on an intended write. Validate current local owner, focus, widget,
            // health, native HUD state, bar sprites and exact original display before committing.
            if (!TryCapture(out var current, out var text, out var status) || text == null || status == null ||
                text.text != current.Text || !HealthDisplayPolicy.CanApply(sample, current))
            { Policy.Reset(); return; }
            if (fix.Length == 0)
            {
                float value = Math.Clamp(current.RelativeHealth, 0f, 1f);
                status.UpdateHealth(value, current.MeleeBuff);
                if (HealthDisplayPolicy.IsTextCorrect(current) && text.text != current.Text) text.text = current.Text;
                Policy.MarkApplied(current);
                if (logCount < 4 && now >= nextLogAt)
                {
                    logCount++; nextLogAt = (double)now + 10d;
                    log?.Invoke($"[HUDFix] native local health bar/text refresh; text={current.Text}; bar={current.Bar1Fill:R}/{current.Bar2Fill:R}; absolute={current.AbsoluteHealth:R}/{current.MaxHealth:R}; gameRelative={current.RelativeHealth:R}; hudRelative={current.NativeHudRelative:R}; display-only");
                }
                return;
            }
            text.text = fix;
            Policy.MarkApplied(current);
            if (logCount < 4 && now >= nextLogAt)
            {
                logCount++; nextLogAt = (double)now + 10d;
                log?.Invoke($"[HUDFix] native local health text {current.Text} -> {fix}; absolute={current.AbsoluteHealth:R}/{current.MaxHealth:R}; gameRelative={current.RelativeHealth:R}; hudRelative={current.NativeHudRelative:R}; display-only");
            }
        }
        catch { Policy.Reset(); } // Native wrappers may disappear during transitions. No retry in this frame.
    }

    private static bool TryCapture(out HealthDisplaySample sample, out TextMeshPro? text, out PUI_LocalPlayerStatus? status)
    {
        sample = default; text = null; status = null;
        if (GameStateManager.CurrentStateName != eGameStateName.InLevel || FocusStateManager.CurrentState != eFocusState.FPS) return false;
        var agent = PlayerManager.GetLocalPlayerAgent();
        if (agent == null || agent.WasCollected || !agent.IsLocallyOwned || !agent.Alive) return false;
        var owner = agent.Owner;
        var local = SNet.LocalPlayer;
        if (owner == null || local == null || owner.Lookup == 0 || owner.Lookup != local.Lookup) return false;
        var locomotion = agent.Locomotion;
        if (locomotion == null || locomotion.WasCollected || locomotion.m_currentStateEnum == PlayerLocomotion.PLOC_State.Downed) return false;
        var playerStatus = GuiManager.PlayerLayer?.m_playerStatus;
        text = playerStatus != null && !playerStatus.WasCollected && playerStatus.isActiveAndEnabled ? playerStatus.m_healthText : null;
        if (playerStatus == null || text == null || text.WasCollected || !text.isActiveAndEnabled) return false;
        string shown = text.text;
        if (!HealthDisplayPolicy.ParsePercent(shown, out _, out _)) return false;
        var damage = agent.Damage;
        if (damage == null || damage.WasCollected) return false;
        var bar1 = playerStatus.m_health1;
        var bar2 = playerStatus.m_health2;
        if (bar1 == null || bar1.WasCollected || bar2 == null || bar2.WasCollected ||
            !bar1.enabled || !bar1.gameObject.activeInHierarchy || !bar2.enabled || !bar2.gameObject.activeInHierarchy) return false;
        float width = playerStatus.m_healthWidth;
        if (!float.IsFinite(width) || width <= 0f) return false;
        float fill1 = bar1.size.x / width, fill2 = bar2.size.x / width;
        if (!float.IsFinite(fill1) || !float.IsFinite(fill2)) return false;
        float hp = damage.Health, max = damage.HealthMax, relative = damage.GetHealthRel();
        sample = new(true, true, true, true, true, hp, max, relative, agent.Pointer, text.Pointer, shown, playerStatus.m_currentHealthRel,
            fill1, fill2, playerStatus.m_meleeBuffActive);
        status = playerStatus;
        return true;
    }
}
