namespace HawChow.EquipmentTimers.Timers;

// Pure dispatch table: which timer kinds own a completion tracker, and which of them may therefore
// ever play a ready cue. Keeping it here lets the head-less tests assert the whole dispatch instead
// of trusting the switch statements in the HUD.
public static class TimerKindRules
{
    // Melee / weapon / BioTracker count a native action down to a real completion edge.
    public static bool HasTracker(TimerKind kind)
    {
        switch (kind)
        {
            case TimerKind.MeleeCharge:
            case TimerKind.Reload:
            case TimerKind.ScannerRecharge:
                return true;
            default:
                return false;
        }
    }

    // Read-outs mirror native values that are true right now; they never have a completion edge, so
    // they must not play a sound and must not run the tracker rules.
    public static bool IsReadout(TimerKind kind)
    {
        switch (kind)
        {
            case TimerKind.GlueGunCharge:
                return true;
            default:
                return false;
        }
    }

    // The cue name a completion of this kind uses, or null when the kind can never complete.
    public static string CueName(TimerKind kind)
    {
        switch (kind)
        {
            case TimerKind.Reload:
                return HawChow.EquipmentTimers.Audio.ReadySoundConfig.CueWeapon;
            case TimerKind.ScannerRecharge:
                return HawChow.EquipmentTimers.Audio.ReadySoundConfig.CueScanner;
            case TimerKind.MeleeCharge:
                return HawChow.EquipmentTimers.Audio.ReadySoundConfig.CueMelee;
            default:
                return null;
        }
    }

    // One sound per completion, and only for kinds that can really complete.
    public static bool CanPlayReadyCue(TimerKind kind)
    {
        return CueName(kind) != null;
    }


}
