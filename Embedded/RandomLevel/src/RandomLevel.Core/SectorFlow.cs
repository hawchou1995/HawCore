using System;

namespace RandomLevel.Core
{
    /// <summary>What a bounded pending press should do next. Only the plugin performs side effects.</summary>
    public enum SectorAction
    {
        /// <summary>Nothing to do (no pending press).</summary>
        None = 0,
        /// <summary>Invoke the game's own rundown-selection button for the wanted sector (the ring itself).</summary>
        InvokeSector = 1,
        /// <summary>Wait (bounded) for the page to show the wanted sector / build its icons.</summary>
        WaitSector = 2,
        /// <summary>Invoke the game's own expedition-icon handler (preview route).</summary>
        InvokeIcon = 3,
        /// <summary>Invoke the game's own change-expedition handler (hosted lobby).</summary>
        InvokeChange = 4,
        /// <summary>Stop the pending press without touching the game; the level is not recorded.</summary>
        Abandon = 5,
    }

    /// <summary>
    /// The facts one pending press is decided on. Every field is read from the game (or from our own config) at the
    /// moment of the decision; nothing here is inferred from a method name.
    /// </summary>
    public readonly struct SectorProgress
    {
        /// <summary>True when the route is the hosted lobby (CHANGE); false means the preview route.</summary>
        public readonly bool InLobby;

        /// <summary>The sector the drawn level belongs to (native rundown key).</summary>
        public readonly string TargetSector;

        /// <summary>The sector the page actually shows now, or null when the page reports none (selection stage).</summary>
        public readonly string PageSector;

        /// <summary>The sector we already asked the game to select, or null when nothing was requested.</summary>
        public readonly string RequestedSector;

        /// <summary>True when the page draws an expedition icon for the target level (preview needs it).</summary>
        public readonly bool TargetIconDrawn;

        /// <summary>The sector the page showed when the press started (null when it showed none).</summary>
        public readonly string StartedSector;

        /// <summary>Seconds since the press (or since the last native step of it).</summary>
        public readonly float Elapsed;

        /// <summary>How long the press may stay pending.</summary>
        public readonly float Budget;

        /// <summary>False when the white list or the entry's switch no longer allows this press.</summary>
        public readonly bool StillAllowed;

        /// <summary>True when the lobby host changed (the room is no longer ours to change).</summary>
        public readonly bool HostChanged;

        public SectorProgress(bool inLobby, string targetSector, string pageSector, string requestedSector,
            string startedSector, bool targetIconDrawn, float elapsed, float budget, bool stillAllowed,
            bool hostChanged)
        {
            InLobby = inLobby;
            TargetSector = targetSector;
            PageSector = pageSector;
            RequestedSector = requestedSector;
            StartedSector = startedSector;
            TargetIconDrawn = targetIconDrawn;
            Elapsed = elapsed;
            Budget = budget;
            StillAllowed = stillAllowed;
            HostChanged = hostChanged;
        }
    }

    /// <summary>
    /// The bounded pending machine for a press that has to cross sectors (or wait for the page to build them).
    ///
    /// Why it exists: on the selection page the game has not placed a rundown yet, so there is no block, no icon and
    /// no key to write back - a press there cannot be answered in the press frame. Instead of refusing (the 1.0.3
    /// behaviour: "无可用行动数据") or waiting blindly, the press is driven as a small, bounded sequence of native
    /// steps, each of them decided from facts the game reports:
    ///
    /// <list type="number">
    /// <item>a hosted lobby is answered by the game's own CHANGE handler, in place: the target sector's expedition is
    /// handed to the game through its own window and the room is never left (the press then waits on the
    /// authoritative active expedition, not on the lobby's old level);</item>
    /// <item>otherwise (the preview route) the page must show the target sector: the game's own rundown-selection
    /// button - the ring - is invoked once (<see cref="SectorAction.InvokeSector"/>), exactly like clicking it; when
    /// the page does not draw the ring in its current stage, its own "select rundown" affordance is invoked once to
    /// open the selection stage and the ring is pressed as soon as the page draws it;</item>
    /// <item>wait, bounded, until the page reports that sector and its icons exist ({<see cref="SectorAction.WaitSector"/>});</item>
    /// <item>then the ordinary route: the game's own expedition-icon handler.</item>
    /// </list>
    ///
    /// It gives up - without touching anything and without recording anything - when the switch is turned off, the
    /// white list stops allowing the press, the host changes, the player picks another sector by hand (a manual
    /// selection is never fought or overwritten), or the budget runs out.
    /// </summary>
    public static class SectorFlowPolicy
    {
        public const string ReasonNoTarget = "no target sector";
        public const string ReasonSwitchOff = "entry switched off or no longer allowed";
        public const string ReasonHostChanged = "the lobby host changed during the pending press";
        public const string ReasonManualSector = "the player selected another sector by hand; not overriding it";
        public const string ReasonSectorTimeout = "the game did not show the wanted sector in time";
        public const string ReasonIconTimeout = "the game did not draw the target's expedition icon in time";
        /// <summary>Budget spent while the press was still waiting: never dispatch a native call this late.</summary>
        public const string ReasonBudget = "the pending press ran out of its time budget";
        public const string ReasonSwitchOnce = "one sector switch per press";
        public const string ReasonSameSector = "the page already shows the target sector";
        public const string ReasonWaitingSector = "waiting for the game to show the target sector";
        public const string ReasonWaitingIcon = "waiting for the target's expedition icon";
        public const string ReasonReadyChange = "hosted lobby: change the room in place";
        public const string ReasonReadyPreview = "no lobby: select the level through the game's own icon";
        /// <summary>The page opened its own selection stage; the ring for the target is selected as soon as drawn.</summary>
        public const string ReasonWaitingSelectionStage = "waiting for the page to draw the sector rings";
        /// <summary>The page's own "select rundown" affordance was invoked to open the sector selection stage.</summary>
        public const string ReasonOpeningSelectionStage = "opening the page's own sector selection stage";

        /// <summary>
        /// The next step. Pure: the same inputs always produce the same answer, so every give-up path is tested.
        /// </summary>
        public static SectorAction Decide(SectorProgress progress, out string reason)
        {
            if (string.IsNullOrEmpty(progress.TargetSector))
            {
                reason = ReasonNoTarget;
                return SectorAction.Abandon;
            }
            if (!progress.StillAllowed)
            {
                reason = ReasonSwitchOff;
                return SectorAction.Abandon;
            }
            if (progress.HostChanged)
            {
                reason = ReasonHostChanged;
                return SectorAction.Abandon;
            }

            // Route-specific early success (the 1.0.3 behaviour, kept): the page already draws this level's own
            // expedition icon, so the ordinary preview route runs now - no sector step, no waiting.
            if (!progress.InLobby && progress.TargetIconDrawn)
            {
                reason = ReasonReadyPreview;
                return SectorAction.InvokeIcon;
            }

            // Hosted lobby: the game's own CHANGE handler is the room change. It is handed the target sector's
            // expedition through the game's own window and is confirmed by the authoritative active expedition
            // (rundown key included), so the host stays in the room while the sector changes. Walking the page's
            // rundown selection first would navigate the host out of the lobby for no benefit - and waiting on the
            // lobby's authoritative level, which only changes after the change lands, would be a dead wait.
            if (progress.InLobby)
            {
                reason = ReasonReadyChange;
                return SectorAction.InvokeChange;
            }

            bool pageIsTarget = !string.IsNullOrEmpty(progress.PageSector) &&
                                string.Equals(progress.PageSector, progress.TargetSector, StringComparison.Ordinal);
            bool requested = !string.IsNullOrEmpty(progress.RequestedSector);

            if (!pageIsTarget)
            {
                // A page sector that is neither the target nor the one the page showed when the press started is
                // somebody else's decision: the player clicked another ring (or had already selected another
                // sector before the press). It is never fought or overwritten - the press stops exactly once.
                // The comparison uses the *observed* page sector, never our own request: a request that always
                // writes the target can never be evidence of a manual choice.
                if (requested && !string.IsNullOrEmpty(progress.PageSector) &&
                    !SameSector(progress.PageSector, progress.StartedSector))
                {
                    reason = ReasonManualSector;
                    return SectorAction.Abandon;
                }
                if (!requested)
                {
                    // Nothing asked yet: the sector press is the first step (a no-op when the sector is already
                    // shown, which the page's own button tolerates - the caller only calls it once per press).
                    reason = ReasonSwitchOnce;
                    return SectorAction.InvokeSector;
                }
                if (progress.Elapsed > progress.Budget)
                {
                    reason = ReasonBudget;
                    return SectorAction.Abandon;
                }
                reason = ReasonWaitingSector;
                return SectorAction.WaitSector;
            }

            if (!progress.TargetIconDrawn)
            {
                if (progress.Elapsed > progress.Budget)
                {
                    reason = ReasonBudget;
                    return SectorAction.Abandon;
                }
                reason = ReasonWaitingIcon;
                return SectorAction.WaitSector;
            }

            // Unreachable in practice (the early success above already answered it); kept so the decision is total.
            reason = ReasonReadyPreview;
            return SectorAction.InvokeIcon;
        }

        /// <summary>
        /// Late-binding guard, used by the caller right before it invokes anything: a pending press whose budget is
        /// already spent must not dispatch a native handler in the same frame it finally became ready (the game would
        /// then be changed by a press the player has long stopped waiting for). Pure, so the rule is tested.
        /// </summary>
        public static bool MayInvoke(SectorAction action, float elapsed, float budget, out string reason)
        {
            reason = string.Empty;

            if (action != SectorAction.InvokeIcon && action != SectorAction.InvokeChange &&
                action != SectorAction.InvokeSector)
            {
                return false;
            }
            if (elapsed > budget)
            {
                reason = ReasonBudget;
                return false;
            }
            return true;
        }

        /// <summary>
        /// True when the page moved to a sector <b>nobody asked for</b>: not the one it showed last time, not the one it
        /// showed when the press started, and not the target. That is the player picking a ring by hand (or the game
        /// following that pick), and it is checked on every press step - including the window this mod opened itself
        /// before any ring was pressed, where the only signal is the page's own moving sector.
        /// A residual value from before the press is never matched: it equals <paramref name="startedSector"/>.
        /// </summary>
        public static bool IsManualChoice(string pageSector, string previousSector, string startedSector,
            string targetSector)
        {
            if (string.IsNullOrEmpty(pageSector) || string.IsNullOrEmpty(previousSector)) return false;
            if (SameSector(pageSector, previousSector)) return false;
            if (SameSector(pageSector, startedSector)) return false;
            if (SameSector(pageSector, targetSector)) return false;
            return true;
        }

        /// <summary>True when the pending press still has a sector step to perform (used for the button caption).</summary>
        public static bool IsWaiting(SectorAction action)
        {
            return action == SectorAction.WaitSector || action == SectorAction.InvokeSector;
        }

        /// <summary>The sector the page is showing, as far as a press is concerned: null and empty are both "unknown".</summary>
        public static bool SameSector(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            return string.Equals(a, b, StringComparison.Ordinal);
        }
    }
}
