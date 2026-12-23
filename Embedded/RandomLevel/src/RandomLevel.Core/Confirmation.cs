using System;

namespace RandomLevel.Core
{
    /// <summary>
    /// What the game answered about one pending change, all of it read (never written), passed in so the confirmation
    /// rule itself stays pure and regression-testable without IL2CPP.
    /// </summary>
    public readonly struct ConfirmFacts
    {
        /// <summary>The authoritative read-back reports the target's tier, index and layout.</summary>
        public readonly bool PlaceMatches;

        /// <summary>
        /// <c>RundownManager.ActiveRundownKey</c> equals the target's key. This is the locally loaded rundown block, so
        /// it is evidence when it agrees and no evidence at all when it does not - a cross-block selection does not
        /// reload it.
        /// </summary>
        public readonly bool KeyAgrees;

        /// <summary>The active expedition row is a row of the target's own local rundown block.</summary>
        public readonly bool ActiveRowInTargetBlock;

        /// <summary>This is native selection with an explicit target block (<see cref="SwitchRoute.ExplicitTargetBlock"/>).</summary>
        public readonly bool SwitchRoute;

        /// <summary>The change is observed in the Steam room it was issued in, with this player still hosting.</summary>
        public readonly bool SameRoom;

        public ConfirmFacts(bool placeMatches, bool keyAgrees, bool activeRowInTargetBlock, bool switchRoute,
            bool sameRoom)
        {
            PlaceMatches = placeMatches;
            KeyAgrees = keyAgrees;
            ActiveRowInTargetBlock = activeRowInTargetBlock;
            SwitchRoute = switchRoute;
            SameRoom = sameRoom;
        }
    }

    /// <summary>
    /// The one rule that decides whether a pending change is confirmed, shared by both confirmation paths.
    ///
    /// The rule used to ask <c>RundownManager.ActiveRundownKey</c> whether the room runs the target's rundown. That
    /// getter is <c>"Local_" + Globals.Global.RundownIdToLoad</c> - the rundown data block LOADED locally - and the
    /// native selection method never writes it, so every cross-rundown switch was rejected after it had already landed
    /// (the Survival log: six switches reporting <c>sameObject=True</c>, same tier/index/layout, and
    /// <c>rundown=Local_3 expected=Local_1</c> until the 10 s deadline). The rule is therefore: the target's place must
    /// match, the active row must belong to the target's block, and a cross-rundown switch must still be the same room
    /// with this player hosting. The key string is reported, never required.
    /// </summary>
    public static class ConfirmationPolicy
    {
        public const string ReasonPlace = "the game does not report the target row (tier/index/layout)";
        public const string ReasonBlock = "the active row is not a row of the target's rundown block";
        public const string ReasonRoom = "the change is not observed in the room it was issued in";
        public const string ReasonNoKey = "the pending change names no rundown";
        public const string ReasonConfirmed = "confirmed";
        public const string ReasonConfirmedKeyLags =
            "confirmed (the locally loaded rundown block still reports another key, which a cross-block selection never changes)";

        public static bool Confirms(ConfirmFacts facts, out string reason)
        {
            if (!facts.PlaceMatches)
            {
                reason = ReasonPlace;
                return false;
            }
            if (!facts.ActiveRowInTargetBlock)
            {
                reason = ReasonBlock;
                return false;
            }
            if (facts.SwitchRoute && !facts.SameRoom)
            {
                reason = ReasonRoom;
                return false;
            }
            reason = facts.KeyAgrees ? ReasonConfirmed : ReasonConfirmedKeyLags;
            return true;
        }
    }
}
