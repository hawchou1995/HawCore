using System;
using HawChow.EquipmentTimers.Ui;
using Player;

namespace HawChow.EquipmentTimers.Audio;

// The one place in this assembly where a character line is spoken.
//
// Both spoken cues - the timer ready line and the alarm-door call - come through here, which is what keeps the
// guard invariant "the replicated voice action appears exactly once in the assembly" a meaningful statement
// line can leave this machine instead of a coincidence of file layout.
//
// LocalOnly speaks on this client's own PlayerVoice: exactly the call the game makes on every client when a
// replicated line arrives (PlayerVoiceManager.DoSayLine resolves the player id and ends in
// PlayerVoice.SayLine, whose five parameters are pSayLine's five payload fields). Everyone hands the line to
// the voice manager, whose say-line is an SNet_AuthorativeAction<pSayLine> and therefore replicates.
//
// A GTFO dialog event is not a plain sound event: its character voice switch and its dialog-volume RTPC live
// on the PlayerVoice's own emitter. Posting the same event id on the player's generic 2D emitter resolves
// against unset values, and the bank resolves that to silence while the call still reports success - that was
// the 1.1.11 defect. Hence the explicit gate: a voice that cannot speak here returns false so the caller can
// fall back to an audible local cue.
public static class CharacterVoice
{
    // Speaks with the audience the caller asked for. Returns false with a machine-readable reason when the
    // line could not be produced; the caller decides what to log and what to fall back to.
    public static bool TrySpeak(PlayerAgent player, uint eventId, ReadyCueAudience audience, out string failure)
    {
        if (audience == ReadyCueAudience.Everyone)
            return TrySpeakToEveryone(player, eventId, out failure);
        return TrySpeakLocally(player, eventId, out failure);
    }

    // This client only. Fail-closed: the gate from ReadyCueAudiencePolicy covers all three preconditions a
    // PlayerVoice needs before SayLine can be audible, and reads them before the speaking side effect.
    public static bool TrySpeakLocally(PlayerAgent player, uint eventId, out string failure)
    {
        failure = "no event id";
        if (eventId == 0u)
            return false;
        if (!IsUsable(player))
        {
            failure = "no local player";
            return false;
        }

        try
        {
            PlayerVoice voice = player.Voice;
            bool owned = player.IsLocallyOwned;
            // Unity's == null does not cover "native object destroyed, wrapper still alive" (contract section 8).
            bool present = TimerSlotRow.IsAlive(voice);
            bool setup = present && voice.m_isSetup;
            if (!ReadyCueAudiencePolicy.CanSpeakLocally(owned, present, setup))
            {
                failure = "owned=" + owned + "; voice=" + present + "; setup=" + setup;
                return false;
            }

            // The seed only chooses between recorded takes of the same line; a time-derived non-zero value
            // keeps the game's own randomisation instead of pinning one take.
            uint seed = unchecked((uint)Environment.TickCount);
            voice.SayLine(eventId, seed, 0u, 0u, 0u);
            failure = null;
            return true;
        }
        catch (Exception error)
        {
            failure = error.GetType().Name;
            return false;
        }
    }

    // The whole lobby. This is the only call site of the replicated voice action in the assembly.
    public static bool TrySpeakToEveryone(PlayerAgent player, uint eventId, out string failure)
    {
        failure = "no event id";
        if (eventId == 0u)
            return false;
        if (!IsUsable(player))
        {
            failure = "no local player";
            return false;
        }

        try
        {
            if (!player.IsLocallyOwned)
            {
                failure = "not locally owned";
                return false;
            }
            int playerId = player.CharacterID;
            PlayerVoiceManager.WantToSay(playerId, eventId);
            failure = null;
            return true;
        }
        catch (Exception error)
        {
            failure = error.GetType().Name;
            return false;
        }
    }

    private static bool IsUsable(PlayerAgent player)
    {
        return player != null && TimerSlotRow.IsAlive(player);
    }
}
