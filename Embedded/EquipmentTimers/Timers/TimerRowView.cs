namespace HawChow.EquipmentTimers.Timers;

// How a row is painted. The tone is decided by the pure display policy from native state alone, so
// the colour on screen is always explained by a value the game really exposes:
//   Completion      - a watched native completion, or the native "magazine full / BioTracker idle"
//                     ready state. Green.
//   ReloadAvailable - a partially filled magazine. Yellow if reserve data is unavailable.
//   ReloadEmpty     - an empty magazine. Red if reserve data is unavailable.
//   Warning         - the melee charge is about to release the thrust (m_releaseWarning). Red.
public enum TimerRowTone
{
    Neutral = 0,
    Completion,
    ReloadAvailable,
    ReloadEmpty,
    Warning
}

public readonly struct TimerRowView
{
    // Neutral text for "the native action is running but there is no trustworthy number" (overrun).
    public const string PendingText = "--";

    // Neutral text for an idle row, used when the configured ready text is empty.
    public const string IdleText = "READY";

    // A weapon magazine that is not full and still holds rounds.
    public const string ReloadText = "RELOAD";

    // The charge is complete and the native weapon wants the thrust released now.
    public const string WarningText = "!";

    private TimerRowView(bool visible, string text, TimerRowTone tone)
    {
        Visible = visible;
        Text = text;
        Tone = tone;
    }

    public bool Visible { get; }

    public string Text { get; }

    public TimerRowTone Tone { get; }

    // Kept for the 1.0.x contract: green is only ever the completion tone.
    public bool Ready
    {
        get { return Tone == TimerRowTone.Completion; }
    }

    public static TimerRowView Hidden
    {
        get { return default; }
    }

    public static TimerRowView Countdown(string text)
    {
        return new TimerRowView(true, text, TimerRowTone.Neutral);
    }

    public static TimerRowView Completed(string text)
    {
        return new TimerRowView(true, text, TimerRowTone.Completion);
    }

    public static TimerRowView Toned(string text, TimerRowTone tone)
    {
        return new TimerRowView(true, text, tone);
    }

    // The tracker owns completion and cue semantics; this mapper only selects display text.
    // Countdown and confirmed completion views always pass through unchanged.
    // Active unknown, canceled, overrun, or suppressed terminal frames use neutral "--".
    // Idle READY is controlled per gear kind so an uncharged melee row can remain blank.
    public static TimerRowView ForAlwaysVisible(
        TimerRowView view,
        bool sampleActive,
        bool overrunHidden,
        string readyText,
        bool sampleCancelled = false,
        bool sessionSuppressed = false,
        bool showIdleReady = true)
    {
        if (view.Visible)
            return view;
        if (sampleActive || sampleCancelled || overrunHidden || sessionSuppressed)
            return new TimerRowView(true, PendingText, TimerRowTone.Neutral);
        if (!showIdleReady)
            return Hidden;
        return new TimerRowView(true, IdleTextOr(readyText), TimerRowTone.Neutral);
    }

    public static string IdleTextOr(string readyText)
    {
        return string.IsNullOrWhiteSpace(readyText) ? IdleText : readyText;
    }
}
