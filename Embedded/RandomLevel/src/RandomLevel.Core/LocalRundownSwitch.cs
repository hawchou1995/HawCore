
namespace RandomLevel.Core
{
    /// <summary>Which native route applies a hosted-lobby change for one target.</summary>
    public enum SwitchRoute
    {
        /// <summary>The target was not proven to be a real row of a known local rundown: nothing may be invoked.</summary>
        Refuse = 0,

        /// <summary>The native CHANGE callback's loaded block argument matches the target block.</summary>
        SameRundownChange = 1,

        /// <summary>The native selection method is called with the verified target block explicitly.</summary>
        ExplicitTargetBlock = 2,
    }

    /// <summary>
    /// The facts one hosted-lobby change is decided from. Every field is something the game answered, passed in so the
    /// decision itself stays pure and regression-testable (no IL2CPP, no clock, no side effects).
    /// </summary>
    public readonly struct LocalRundownFacts
    {
        /// <summary>The block's own local key reads back as a local rundown key (<c>GetLocalRundownKey(block)</c>).</summary>
        public readonly bool IsLocalKey;

        /// <summary>The key round trips: <c>GetLocalRundownKey(block)</c> is the wanted key AND the key maps back to this id.</summary>
        public readonly bool KeyRoundTrips;

        /// <summary>The target object belongs to its block (the catalog verifies the native tier/index).</summary>
        public readonly bool RowMatches;

        /// <summary>The target's <c>LevelLayoutData</c>. Zero is the game's "empty slot" and is never a target.</summary>
        public readonly uint WantedLayout;

        /// <summary>The local UI's loaded rundown id (<c>Globals.Global.RundownIdToLoad</c>), or 0 on the chooser.</summary>
        public readonly uint LoadedBlockId;

        /// <summary>The target's local rundown block id (<c>persistentID</c>), or 0 when unknown.</summary>
        public readonly uint TargetBlockId;

        public bool NativeChangeArgumentMatches => LoadedBlockId != 0 && LoadedBlockId == TargetBlockId;

        public LocalRundownFacts(bool isLocalKey, bool keyRoundTrips, bool rowMatches, uint wantedLayout,
            uint loadedBlockId, uint targetBlockId)
        {
            IsLocalKey = isLocalKey;
            KeyRoundTrips = keyRoundTrips;
            RowMatches = rowMatches;
            WantedLayout = wantedLayout;
            LoadedBlockId = loadedBlockId;
            TargetBlockId = targetBlockId;
        }
    }

    /// <summary>
    /// The game's CHANGE callback passes <c>Globals.Global.RundownIdToLoad</c> to
    /// <c>MasterSelectActiveExpedition</c> as the block id. It is local UI state and can be zero on the chooser,
    /// even while the Steam lobby has an active expedition. In that case, or when it names a different block,
    /// pass the verified target block id directly to the same native method.
    /// </summary>
    public static class LocalRundownSwitchPolicy
    {
        public const string ReasonSameRundown = "loaded-block-native-change";
        public const string ReasonExplicitTargetBlock = "target-block-native-switch";

        public const string ReasonNotLocal = "target-is-not-a-local-rundown-block";
        public const string ReasonEmptyLayout = "target-has-no-level-layout (the drawn slot is empty)";
        public const string ReasonNoRoundTrip = "target-key-does-not-round-trip-to-its-block";
        public const string ReasonRowMismatch = "target-row-does-not-match-tier-index-layout";
        public const string ReasonNoLoadedBlock = "no-loaded-block-using-target-block";
        public const string ReasonNoTargetBlock = "the-target-block-id-is-unknown";

        public static SwitchRoute Decide(LocalRundownFacts facts, out string reason)
        {
            // The loaded UI block only selects the route after the target has been verified.
            if (!facts.IsLocalKey)
            {
                reason = ReasonNotLocal;
                return SwitchRoute.Refuse;
            }
            if (facts.WantedLayout == 0)
            {
                // The real "empty" the player saw: a slot whose row has no layout. It must never be sent anywhere.
                reason = ReasonEmptyLayout;
                return SwitchRoute.Refuse;
            }
            if (!facts.KeyRoundTrips)
            {
                reason = ReasonNoRoundTrip;
                return SwitchRoute.Refuse;
            }
            if (!facts.RowMatches)
            {
                reason = ReasonRowMismatch;
                return SwitchRoute.Refuse;
            }
            if (facts.TargetBlockId == 0)
            {
                reason = ReasonNoTargetBlock;
                return SwitchRoute.Refuse;
            }
            if (facts.NativeChangeArgumentMatches)
            {
                reason = ReasonSameRundown;
                return SwitchRoute.SameRundownChange;
            }

            reason = facts.LoadedBlockId == 0 ? ReasonNoLoadedBlock : ReasonExplicitTargetBlock;
            return SwitchRoute.ExplicitTargetBlock;
        }
    }
}
