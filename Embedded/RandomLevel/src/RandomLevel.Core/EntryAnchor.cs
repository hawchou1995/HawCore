using System;

namespace RandomLevel.Core
{
    /// <summary>
    /// What one of the row's two candidate buttons looks like right now. Visibility and interactability are kept
    /// apart on purpose: a greyed-out row is still drawn and is still the row the player is looking at, so
    /// "the collider is off" must not disqualify it - only decide between two drawn buttons.
    /// </summary>
    public readonly struct AnchorCandidate
    {
        /// <summary>True when the button object was readable at all.</summary>
        public readonly bool Exists;
        /// <summary>
        /// Drawn: the row is present, active in the hierarchy and has a measurable rectangle. This is the object graph,
        /// not <c>CM_Item.IsVisible</c> - on the real page that flag is false for rows that are painted on screen and
        /// only flips true while the page plays its own reveal, so it must never be a gate.
        /// </summary>
        public readonly bool Visible;
        /// <summary>Hit-testable: the native collider is enabled (false for a greyed-out row that is still drawn).</summary>
        public readonly bool Interactable;
        /// <summary>The native <c>CM_Item.IsVisible</c> flag, carried for the diagnostics only. Never a gate.</summary>
        public readonly bool NativeVisible;

        public AnchorCandidate(bool exists, bool visible, bool interactable, bool nativeVisible = false)
        {
            Exists = exists;
            Visible = visible;
            Interactable = interactable;
            NativeVisible = nativeVisible;
        }

        /// <summary>A button that could not be read at all (null, collected, or a throwing accessor).</summary>
        public static AnchorCandidate Missing => new AnchorCandidate(false, false, false, false);
    }

    /// <summary>Which of the row's two buttons the entry belongs to.</summary>
    public enum AnchorSlot
    {
        /// <summary>Neither button is drawn: there is no row to sit on.</summary>
        None,
        /// <summary>The host's deploy button.</summary>
        Primary,
        /// <summary>The ready button.</summary>
        Secondary
    }

    /// <summary>
    /// The two decisions the lobby entry must not get wrong, kept Unity-free so they are regression-tested:
    /// which of the two row buttons is the one on screen, and whether the clone may be moved or has to be rebuilt.
    /// </summary>
    public static class EntryAnchor
    {
        /// <summary>
        /// Visibility decides which button the entry belongs to; interactability only breaks a tie between two
        /// drawn buttons (a greyed-out row is still the row on screen, and the hidden one keeps a stale rectangle
        /// - anchoring on that put the entry one row off).
        /// </summary>
        public static AnchorSlot Pick(AnchorCandidate primary, AnchorCandidate secondary)
        {
            bool primaryVisible = primary.Exists && primary.Visible;
            bool secondaryVisible = secondary.Exists && secondary.Visible;
            if (primaryVisible != secondaryVisible)
                return primaryVisible ? AnchorSlot.Primary : AnchorSlot.Secondary;
            if (!primaryVisible && !secondaryVisible)
                return AnchorSlot.None;

            bool primaryUsable = primary.Interactable;
            bool secondaryUsable = secondary.Interactable;
            if (primaryUsable != secondaryUsable)
                return primaryUsable ? AnchorSlot.Primary : AnchorSlot.Secondary;

            // Both drawn and equally usable: the deploy button is the stable choice, matching the earlier default.
            return AnchorSlot.Primary;
        }

        /// <summary>
        /// True when the clone must be rebuilt instead of moved. Another button <b>instance</b> is enough - a clone
        /// copied from one prefab cannot be trusted to match another button even when the prefab name is the same -
        /// and so is another parent. Never inferred from names.
        /// </summary>
        public static bool NeedsRebuild(bool hasEntry, bool alive, bool sameAnchor, bool sameParent)
        {
            return !hasEntry || !alive || !sameAnchor || !sameParent;
        }
    }
}
