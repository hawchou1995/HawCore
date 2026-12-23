using System;

namespace HawChow.EquipmentTimers.Audio;

// When the local character calls out "On me" because an alarm door was opened.
//
// Only the decisions live here; the door enums stay in the patch file, which compiles against the game and
// therefore fails loudly if a member is renamed. Everything that can be reasoned about without the game is a
// pure function, so the head-less suite can cover every combination instead of trusting the call site.
//
// Any opener counts, the local player included: the call is a reaction to the alarm going live, not a report
// about somebody else. That also keeps the two hooks independent - the state hook cannot tell who opened the
// door, so nothing downstream may depend on it.
public static class AlarmDoorCallPolicy
{
    // The cfg keys this policy owns, written by BepInEx under [General].
    public const string ConfigKey = "AlarmDoorCallAudience";
    public const string FlagKey = "AlarmDoorCall";

    // The vanilla command-list line this feature speaks: AK.EVENTS.PLAY_CL_ONME ("On me!").
    public const string OnMeSymbol = "PLAY_CL_ONME";

    // Two independent game hooks observe the same opening (the interaction entry point and the replicated door
    // state), so the second observation inside this window is dropped instead of doubling the line. The window is
    // deliberately shared rather than per door: two alarm doors inside three seconds is a squad-wide push, and
    // one call for it is the intended behaviour.
    public const float DedupeSeconds = 3f;

    // "An alarm door is being opened": the door was locked with the alarm variant of the chained-puzzle lock and
    // the puzzle has just been activated on it. An ordinary chained-puzzle door moves through the same
    // ChainedPuzzleActivated status, so the previous status has to be the alarm variant, never merely "locked".
    public static bool IsAlarmDoorOpened(bool wasLockedWithAlarm, bool nowPuzzleActivated)
    {
        return wasLockedWithAlarm && nowPuzzleActivated;
    }

    // One call per opening. A window of zero or less disables the gate, and a negative "last call" means
    // "nothing has been said yet".
    public static bool PassesDedupe(float lastCallSeconds, float nowSeconds, float windowSeconds)
    {
        if (windowSeconds <= 0f)
            return true;
        if (lastCallSeconds < 0f)
            return true;
        return nowSeconds - lastCallSeconds >= windowSeconds;
    }

    // Reads the on/off switch straight out of the cfg text, the same way the audience is read: this BepInEx build
    // has no cfg file watcher, so a hand-edited `AlarmDoorCall = false` would otherwise never reach the cached
    // entry and the feature would keep talking for the rest of the session. Unknown or malformed text returns
    // false and the caller falls back to the entry.
    public static bool TryReadFlagFromIni(string iniText, string key, out bool value)
    {
        value = true;
        if (string.IsNullOrEmpty(iniText))
            return false;

        bool found = false;
        string[] lines = iniText.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == ';' || line[0] == '[')
                continue;
            int equals = line.IndexOf('=');
            if (equals <= 0)
                continue;
            if (!string.Equals(line.Substring(0, equals).Trim(), key, StringComparison.OrdinalIgnoreCase))
                continue;

            string text = line.Substring(equals + 1);
            // A trailing "# ..." or "; ..." comment is not part of the value.
            int hash = text.IndexOf('#');
            int semicolon = text.IndexOf(';');
            int comment = hash < 0 ? semicolon : (semicolon < 0 ? hash : Math.Min(hash, semicolon));
            if (comment >= 0)
                text = text.Substring(0, comment);
            text = text.Trim();

            if (string.Equals(text, "true", StringComparison.OrdinalIgnoreCase))
            {
                value = true;
                found = true;
            }
            else if (string.Equals(text, "false", StringComparison.OrdinalIgnoreCase))
            {
                value = false;
                found = true;
            }
        }
        return found;
    }
}
