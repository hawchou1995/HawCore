using System;
using HawChow.EquipmentTimers.Ui;
using Player;
using UnityEngine;

namespace HawChow.EquipmentTimers.Audio;

// Runtime half of the alarm-door call: the dedupe window, the audience lookup, and the one place the line is
// actually produced for this feature. All decisions delegate to AlarmDoorCallPolicy so the head-less suite
// covers them without the game.
//
// Whoever opened the door, the call happens: it reacts to the alarm going live. The two hooks can both see the
// same opening, so the dedupe window is what keeps it to one line.
internal static class AlarmDoorCall
{
    // Negative means "nothing has been said yet". A real clock reading (UnityEngine.Time.time), not a delta,
    // which is why the policy takes plain floats.
    private static float _lastCallTime = -1f;

    // The replicated door status moved into "puzzle activated". This hook fires on every client.
    internal static void ReportStateChange(bool wasLockedWithAlarm, bool nowPuzzleActivated)
    {
        if (!AlarmDoorCallPolicy.IsAlarmDoorOpened(wasLockedWithAlarm, nowPuzzleActivated))
            return;

        Report("state");
    }

    // The interaction entry point saw the door end up with its puzzle activated.
    internal static void ReportInteraction()
    {
        Report("interaction");
    }

    private static void Report(string route)
    {
        try
        {
            if (!Plugin.AlarmDoorCallEnabled)
                return;

            float now = Time.time;
            if (!AlarmDoorCallPolicy.PassesDedupe(_lastCallTime, now, AlarmDoorCallPolicy.DedupeSeconds))
                return;

            PlayerAgent player = TimerController.LocalPlayer;
            uint eventId = Plugin.AlarmDoorCallEventId;
            ReadyCueAudience audience = Plugin.AlarmDoorAudience;

            _lastCallTime = now;
            if (CharacterVoice.TrySpeak(player, eventId, audience, out string failure))
            {
                Plugin.Instance?.Log.LogInfo("[call] alarm door opened (" + route + "); '"
                                             + AlarmDoorCallPolicy.OnMeSymbol + "' spoken (" + audience + ").");
            }
            else if (ReadySoundPlayer.ShouldWarn("alarmvoice:" + audience))
            {
                // Repeat-gated like every other cue path: a voice that stays un-set-up must not produce one
                // warning per alarm door for a whole session.
                Plugin.Instance?.Log.LogWarning("[call] the alarm-door line was not spoken (" + route + "); "
                                                + failure + ".");
            }
        }
        catch (Exception error)
        {
            // A patch body must never throw into the game's door or state-replication path.
            try
            {
                Plugin.Instance?.Log.LogWarning("[call] alarm-door call failed: " + error.GetType().Name);
            }
            catch
            {
            }
        }
    }

    // Level transition: nothing from the previous level may leak into the next one.
    internal static void Reset()
    {
        _lastCallTime = -1f;
    }
}
