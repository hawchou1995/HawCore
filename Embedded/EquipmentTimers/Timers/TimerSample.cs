namespace HawChow.EquipmentTimers.Timers;

// One native reading for one row. Every field is a value the interop surface really exposes; the
// host fills it once per frame per row and the tracker never reads the game itself.
public struct TimerSample
{
    public TimerKind Kind;

    // UnityEngine.Time.time equivalent, supplied by the host so tests can drive synthetic clocks.
    public float Now;

    // Native in-progress flag: IsReloading / charging-before-Done / m_recharging. Melee Done is terminal.
    public bool Active;

    // Native "reached the charged state" flag. Only the melee charge-up state exposes one.
    public bool Done;
    // Native warning that the completed melee charge is about to release the thrust.
    public bool MeleeReleaseWarning;

    // Seconds left according to the native fields, clamped by the tracker. Negative means unknown.
    // GlueGun does not use this: its label counts the charge time that has already passed.
    public float Remaining;

    // ScannerRecharge only: false keeps the native recharge session observed but suppresses an
    // untrusted countdown; it never turns a missing modifier/clock into a completion.
    public bool RemainingKnown;
    // ScannerRecharge only: whether native m_recharging was readable this frame. False means the
    // native state is unknown, not idle; the tracker preserves its observed session/latch.
    public bool ScannerStateKnown;

    // ScannerRecharge diagnostics emitted once per observed recharge session.
    public float ScannerBaseDuration;
    public float ScannerEffectiveDuration;
    public bool ScannerModifierKnown;
    // Start-time identity distinguishes a new scanner use from a modifier change during a stale native episode.
    public float ScannerStartTime;
    public bool ScannerStartTimeKnown;
    // Melee only: the native weapon really is inside MWS_ChargeUp this frame. A melee row exists
    // only while this is true, so no idle READY and no stale green window can survive it.
    public bool InChargeState;

    // Reload only: GetCurrentClip() for this frame.
    public int Clip;

    // Reload only: ClipIsFull() for this frame.
    public bool ClipFull;

    // Reload only: reserve ammo as reported by the item itself. ReserveKnown is false when the
    // native getter failed, so the tracker can never invent "reserve exhausted".
    public bool ReserveKnown;

    public int Reserve;

    // Reload only: the countdown window came from an observed insert interval rather than the native
    // ReloadTime, so the label is rendered with a leading '~'.
    public bool Approximate;

    // Host-declared abort: HUD teardown, slot emptied, item instance replaced, level cleanup.
    public bool Cancelled;

    // Reload / weapon only: GetMaxClip() for this frame and whether both it and GetCurrentClip()
    // were readable. The magazine state (READY / RELOAD) may only be claimed from a known pair.
    public int MaxClip;

    public bool ClipKnown;

    // GlueGun only: the native GetShotCount() answer for this frame's normalized pressure, plus
    // whether it could be read at all (Owner null / denominator degenerate => unknown, never 0).
    public int Shots;

    public bool ShotsKnown;

    // GlueGun only: forwards-counted charge time, m_pressure * TimeToMaxpressure.
    public float ChargeElapsed;

    public bool ChargeElapsedKnown;
}
