using System;

namespace RandomLevel.Core
{
    /// <summary>
    /// What one maintenance tick knows about the page's two slots, passed in so the hand-over decision is pure and
    /// regression-tested without Unity (the caller reads anchors, geometry and clones).
    /// </summary>
    public readonly struct HandoverFacts
    {
        /// <summary>The slot that currently owns the page's single entry placed it this tick.</summary>
        public readonly bool OwnerPlaced;

        /// <summary>The other slot's switch is on.</summary>
        public readonly bool OtherWanted;

        /// <summary>The two slots resolve to different native rows (so the hand-over could really change the geometry).</summary>
        public readonly bool DifferentAnchor;

        /// <summary>The other slot has a legal row in its own space, computed without building a clone.</summary>
        public readonly bool OtherCanPlace;

        public HandoverFacts(bool ownerPlaced, bool otherWanted, bool differentAnchor, bool otherCanPlace)
        {
            OwnerPlaced = ownerPlaced;
            OtherWanted = otherWanted;
            DifferentAnchor = differentAnchor;
            OtherCanPlace = otherCanPlace;
        }
    }

    /// <summary>
    /// Whether the page's single entry should move from the current owner to the other slot.
    ///
    /// The rule exists because "just try the other slot when this one is blocked" destroyed and rebuilt clones on every
    /// maintenance tick while the whole column was full: the blocked clone was detached, the other slot built its own
    /// clone, that one was blocked too, and the owner fell back - so the next tick repeated the pair. Two guards stop
    /// that: the hand-over needs a <b>different</b> native row (two slots that fall back onto the same row cannot change
    /// anything), and the other slot must be <b>known placeable</b> from geometry alone, before anything is destroyed.
    /// Nothing is ever handed over while the owner is placing, and no clone is built to answer the question.
    /// </summary>
    public static class OwnerHandoverPolicy
    {
        public const string ReasonOwnerPlaced = "the owner placed its entry";
        public const string ReasonOwnerWanted = "the owner's switch is off or the other slot is not wanted";
        public const string ReasonSameAnchor = "both slots resolve to the same native row";
        public const string ReasonOtherBlocked = "the other slot has no legal row either";
        public const string ReasonHandOver = "the other slot has a legal row on a different anchor";

        public static bool Decide(HandoverFacts facts, out string reason)
        {
            if (facts.OwnerPlaced)
            {
                reason = ReasonOwnerPlaced;
                return false;
            }
            if (!facts.OtherWanted)
            {
                reason = ReasonOwnerWanted;
                return false;
            }
            if (!facts.DifferentAnchor)
            {
                reason = ReasonSameAnchor;
                return false;
            }
            if (!facts.OtherCanPlace)
            {
                reason = ReasonOtherBlocked;
                return false;
            }
            reason = ReasonHandOver;
            return true;
        }
    }
}
