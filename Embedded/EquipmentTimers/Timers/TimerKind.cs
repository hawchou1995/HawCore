namespace HawChow.EquipmentTimers.Timers;

// Which native clock a row mirrors. Nothing here touches the game; the kind only selects the
// completion rule inside TimerTracker.
public enum TimerKind
{
    None = 0,
    MeleeCharge = 1,
    Reload = 2,
    ScannerRecharge = 3,

    // GlueGun holds pressure over m_timeToMaxpressure instead of reloading; it exposes its own burst
    // shot count, so it is a kind of its own and never falls through to the generic Reload branch.
    GlueGunCharge = 4
}
