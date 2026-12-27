using System;
using Player;
using SNetwork;
using TMPro;

namespace HawCore.HUDFix;

/// <summary>Local first-person HUD text only, using the existing main-thread poller.
/// Never patches native methods, invokes health setters, refreshes damage logic, or touches networking.</summary>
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
            if (!TryCapture(out var sample, out _)) { Policy.Reset(); return; }
            string? fix = Policy.Observe(sample);
            if (fix == null) return;
            // Capture again only on an intended write. Validate current local owner, focus, widget,
            // health, native HUD state and exact original display before committing a text-only fix.
            if (!TryCapture(out var current, out var text) || text == null || !HealthDisplayPolicy.CanApply(sample, current) || text.text != current.Text)
            { Policy.Reset(); return; }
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

    private static bool TryCapture(out HealthDisplaySample sample, out TextMeshPro? text)
    {
        sample = default; text = null;
        if (GameStateManager.CurrentStateName != eGameStateName.InLevel || FocusStateManager.CurrentState != eFocusState.FPS) return false;
        var agent = PlayerManager.GetLocalPlayerAgent();
        if (agent == null || agent.WasCollected || !agent.IsLocallyOwned || !agent.Alive) return false;
        var owner = agent.Owner;
        var local = SNet.LocalPlayer;
        if (owner == null || local == null || owner.Lookup == 0 || owner.Lookup != local.Lookup) return false;
        var locomotion = agent.Locomotion;
        if (locomotion == null || locomotion.WasCollected || locomotion.m_currentStateEnum == PlayerLocomotion.PLOC_State.Downed) return false;
        var status = GuiManager.PlayerLayer?.m_playerStatus;
        text = status != null && !status.WasCollected && status.isActiveAndEnabled ? status.m_healthText : null;
        if (status == null || text == null || text.WasCollected || !text.isActiveAndEnabled) return false;
        string shown = text.text;
        if (!HealthDisplayPolicy.ParsePercent(shown, out _, out _)) return false;
        var damage = agent.Damage;
        if (damage == null || damage.WasCollected) return false;
        float hp = damage.Health, max = damage.HealthMax, relative = damage.GetHealthRel();
        sample = new(true, true, true, true, true, hp, max, relative, agent.Pointer, text.Pointer, shown, status.m_currentHealthRel);
        return true;
    }
}
