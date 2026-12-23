namespace HawChow.EquipmentTimers.Timers;

// Pure "what does this row say this frame" mapping, one entry per gear kind.
//
// Every branch is decided by native state that the game really exposes this frame:
//   * a weapon magazine is green READY only while full; idle RELOAD uses the reserve tint in the HUD;
//   * the BioTracker is green READY whenever its native recharge flag clears or its validated,
//     modifier-adjusted cooldown deadline expires;
//   * the melee row exists only inside MWS_ChargeUp - countdown while charging, green READY once the
//     charge is complete, red WarningText while m_releaseWarning wants the thrust released, and
//     nothing at all before or after that state;
//   * the GlueGun shows the native burst shot count and the elapsed charge time on one line, and
//     only while the native charge state is really running.
//
// A failed/unusable reading never turns into a number: it stays the neutral placeholder.
public static class TimerDisplayPolicy
{
    // ---------------------------------------------------------------- weapon (Reload kind)

    public static TimerRowView ForWeapon(
        TimerRowView trackerView,
        bool reloading,
        bool clipKnown,
        int clip,
        int maxClip,
        bool cancelled,
        bool overrunHidden,
        bool sessionSuppressed,
        string readyText)
    {
        if (cancelled)
            return Pending();

        // A live countdown, or the tracker's own green completion window.
        if (trackerView.Visible)
            return trackerView;

        if (reloading || overrunHidden || sessionSuppressed)
            return TimerRowView.ForAlwaysVisible(trackerView, reloading, overrunHidden, readyText, false, sessionSuppressed, false);

        // The magazine pair could not be read: no READY and no RELOAD may be claimed from it.
        if (!clipKnown || maxClip <= 0)
            return Pending();

        if (clip >= maxClip)
            return TimerRowView.Toned(TimerRowView.IdleTextOr(readyText), TimerRowTone.Completion);

        return TimerRowView.Toned(TimerRowView.ReloadText, clip > 0 ? TimerRowTone.ReloadAvailable : TimerRowTone.ReloadEmpty);
    }

    // ---------------------------------------------------------------- BioTracker (ScannerRecharge)

    public static TimerRowView ForScanner(
        TimerRowView trackerView,
        bool recharging,
        bool cancelled,
        bool overrunHidden,
        bool sessionSuppressed,
        string readyText)
    {
        if (cancelled)
            return Pending();
        if (trackerView.Visible)
            return trackerView;
        if (recharging || overrunHidden || sessionSuppressed)
            return TimerRowView.ForAlwaysVisible(trackerView, recharging, overrunHidden, readyText, false, sessionSuppressed, false);

        // Not recharging is the native ready state of the scanner.
        return TimerRowView.Toned(TimerRowView.IdleTextOr(readyText), TimerRowTone.Completion);
    }

    // ---------------------------------------------------------------- melee (MeleeCharge)

    public static TimerRowView ForMelee(
        TimerRowView trackerView,
        bool inChargeState,
        bool done,
        bool releaseWarning,
        bool cancelled,
        string readyText)
    {
        // Outside MWS_ChargeUp there is no melee row at all: no idle READY, no leftover "--", and no
        // green window surviving the frame the swing was released.
        if (!inChargeState || cancelled)
            return TimerRowView.Hidden;

        // Still winding up: the countdown owns the row.
        if (trackerView.Visible && !trackerView.Ready)
            return trackerView;

        // Charged and about to release the thrust: red hint instead of the green READY.
        if (releaseWarning)
            return TimerRowView.Toned(TimerRowView.WarningText, TimerRowTone.Warning);

        if (trackerView.Visible)
            return trackerView;

        if (done)
            return TimerRowView.Toned(TimerRowView.IdleTextOr(readyText), TimerRowTone.Completion);

        // Inside the charge state without a trustworthy number.
        return Pending();
    }

    // ---------------------------------------------------------------- GlueGun (GlueGunCharge)

    public static TimerRowView ForGlueGun(
        TimerPolicy policy,
        bool charging,
        bool shotsKnown,
        int shots,
        bool elapsedKnown,
        float elapsedSeconds)
    {
        // Release, m_reCharging and m_firing all end the charge state; the row disappears with it and
        // never shows an idle READY or a countdown of its own.
        if (!charging)
            return TimerRowView.Hidden;

        TimerPolicy active = policy ?? TimerPolicy.Default();
        return TimerRowView.Toned(
            active.FormatGlueGunCharge(shotsKnown, shots, elapsedKnown, elapsedSeconds),
            TimerRowTone.Neutral);
    }

    private static TimerRowView Pending()
    {
        return TimerRowView.Toned(TimerRowView.PendingText, TimerRowTone.Neutral);
    }
}
