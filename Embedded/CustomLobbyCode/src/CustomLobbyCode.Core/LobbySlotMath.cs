using System;
using System.Collections.Generic;

namespace CustomLobbyCode.Core
{
    /// <summary>
    /// Slot/player arithmetic for %OpenSlots%, following the game's own R6+ slot rules:
    /// <list type="bullet">
    /// <item>a slot is a player slot when <c>IsHumanPermittedInSlot(index)</c> <b>or</b>
    /// <c>IsBotPermittedInSlot(index)</c> is true (a bot-only slot therefore still counts);</item>
    /// <item>if no slot reports permission at all the raw slot count is used;</item>
    /// <item>the player count only counts players whose <c>IsBot</c> is false.</item>
    /// </list>
    /// These rules are kept behind a pure function so restricted and bot-only layouts can be regression tested
    /// without the game running.
    /// </summary>
    public static class LobbySlotMath
    {
        /// <summary>Number of permitted player slots, falling back to the raw count when no slot reports permission.</summary>
        public static int CountPermittedSlots(IReadOnlyList<bool> humanPermitted, IReadOnlyList<bool> botPermitted)
        {
            if (humanPermitted == null || botPermitted == null) return 0;
            int count = Math.Min(humanPermitted.Count, botPermitted.Count);
            int permitted = 0;
            for (int i = 0; i < count; i++)
            {
                if (humanPermitted[i] || botPermitted[i]) permitted++;
            }
            if (permitted > 0) return permitted;
            return Math.Max(humanPermitted.Count, botPermitted.Count);
        }

        /// <summary>Number of human (non bot) players.</summary>
        public static int CountHumanPlayers(IReadOnlyList<bool> isBot)
        {
            if (isBot == null) return 0;
            int humans = 0;
            for (int i = 0; i < isBot.Count; i++)
            {
                if (!isBot[i]) humans++;
            }
            return humans;
        }

        /// <summary>max − humans, never negative; null when either side is unknown.</summary>
        public static int? OpenSlots(int? maxSlots, int? humanPlayers)
        {
            if (!maxSlots.HasValue || !humanPlayers.HasValue) return null;
            return Math.Max(0, maxSlots.Value - humanPlayers.Value);
        }
    }
}
