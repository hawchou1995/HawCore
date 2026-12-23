using System;

namespace HawChow.EquipmentTimers.Audio;

// Who gets to hear a ready cue.
//
// The distinction exists because exactly one of the cue sources is networked: the character voice line goes
// through PlayerVoiceManager, whose say-line is an SNet_AuthorativeAction<pSayLine> (measured on the shipped
// assembly), so every client in the lobby hears it. A line spoken on this client's own PlayerVoice, a Wwise
// event posted through CellSoundPlayer and a local WAV file all stay on this machine.
public enum ReadyCueAudience
{
    // Default. The cue is produced on this client only: the character line is spoken by the local player's own
    // PlayerVoice component (PlayerVoice.SayLine), which is the same call the game makes on every client when a
    // replicated line arrives - minus the SNet action that would broadcast it.
    LocalOnly = 0,

    // The pre-1.1.11 behaviour: a character line is handed to the game's own voice system and is replicated.
    Everyone = 1
}

// Pure decision table, so the head-less suite can assert every combination instead of trusting the call site.
public static class ReadyCueAudiencePolicy
{
    public const string LocalOnlyText = "LocalOnly";
    public const string EveryoneText = "Everyone";

    // The cfg key this policy owns. BepInEx writes it as "ReadyCueAudience = LocalOnly" under [General].
    public const string ConfigKey = "ReadyCueAudience";

    // Config values are strings, because BepInEx's AcceptableValueList<T> rejects an enum as its type parameter
    // (an enum does not implement IEquatable<itself>). Anything unrecognised keeps the safer answer, LocalOnly.
    public static bool TryParse(string text, out ReadyCueAudience audience)
    {
        audience = ReadyCueAudience.LocalOnly;
        if (string.IsNullOrEmpty(text))
            return false;
        string trimmed = text.Trim();
        if (string.Equals(trimmed, EveryoneText, StringComparison.OrdinalIgnoreCase))
        {
            audience = ReadyCueAudience.Everyone;
            return true;
        }
        if (string.Equals(trimmed, LocalOnlyText, StringComparison.OrdinalIgnoreCase))
        {
            audience = ReadyCueAudience.LocalOnly;
            return true;
        }
        return false;
    }

    // Reads the value straight out of the cfg text.
    //
    // Why the file and not just ConfigEntry.Value: this BepInEx build ships no cfg file watcher (there is no
    // FileSystemWatcher anywhere in BepInEx.Core), so a hand-edited setting never raises SettingChanged and
    // ConfigEntry.Value keeps the value it had at load. The file is the same source BepInEx reads, so reading
    // it here makes a hand edit apply on the next ready cue without depending on Reload() semantics.
    // Unknown, missing or malformed text returns false and the caller falls back to the entry.
    public static bool TryReadFromIni(string iniText, out ReadyCueAudience audience)
    {
        return TryReadFromIni(iniText, ConfigKey, out audience);
    }

    // Same reader with an explicit key. One cfg file carries more than one audience switch (the ready cue and
    // the alarm-door call), so the key is a parameter instead of a constant read in the middle of the parser.
    public static bool TryReadFromIni(string iniText, string key, out ReadyCueAudience audience)
    {
        audience = ReadyCueAudience.LocalOnly;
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

            string value = line.Substring(equals + 1);
            // A trailing "# ..." or "; ..." comment is not part of the value; the accepted values contain neither.
            int hash = value.IndexOf('#');
            int semicolon = value.IndexOf(';');
            int comment = hash < 0 ? semicolon : (semicolon < 0 ? hash : Math.Min(hash, semicolon));
            if (comment >= 0)
                value = value.Substring(0, comment);
            if (TryParse(value, out ReadyCueAudience parsed))
            {
                audience = parsed;
                found = true;
            }
        }
        return found;
    }

    // True only for the one route that leaves this client: the game's replicated voice action.
    public static bool UsesGameVoice(ReadyCueAudience audience, ReadyCueSource source)
    {
        return audience == ReadyCueAudience.Everyone && source == ReadyCueSource.PlayerVoice;
    }

    // A character line still plays locally; it just stops being handed to the networked voice manager.
    public static bool PostsVoiceLocally(ReadyCueAudience audience, ReadyCueSource source)
    {
        return audience == ReadyCueAudience.LocalOnly && source == ReadyCueSource.PlayerVoice;
    }

    // Whether the local voice can actually be spoken right now.
    //
    // All three facts are required, and the answer is fail-closed on purpose: PlayerVoice.SayLine posts a
    // switch- and RTPC-driven dialog event, so calling it on a voice that is not owned by this client, missing,
    // or not set up produces silence rather than an error. Returning false makes the caller fall back to the
    // native ready event, which is audible, instead of reporting a cue nobody hears.
    public static bool CanSpeakLocally(bool locallyOwned, bool voicePresent, bool voiceSetup)
    {
        return locallyOwned && voicePresent && voiceSetup;
    }

    // Every other source is already local, whatever the audience is set to.
    public static bool IsAlwaysLocal(ReadyCueSource source)
    {
        return source == ReadyCueSource.WwiseEvent || source == ReadyCueSource.WavFile
            || source == ReadyCueSource.Native || source == ReadyCueSource.None;
    }
}
