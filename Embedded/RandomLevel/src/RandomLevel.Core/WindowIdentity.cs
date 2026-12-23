namespace RandomLevel.Core
{
    /// <summary>
    /// What one look at the expedition window says about "is this the level this press asked for?", passed in so the
    /// decision is pure and regression-tested without Unity (the caller reads the page, the window and the catalog).
    /// </summary>
    public readonly struct WindowFacts
    {
        /// <summary>The rundown key the window itself reports (<c>CM_ExpeditionWindow.m_rundownKey</c>), or null.</summary>
        public readonly string WindowKey;

        /// <summary>The rundown key of the level the press asked for, or null.</summary>
        public readonly string TargetKey;

        /// <summary>The window's tier and index are the target's.</summary>
        public readonly bool SamePlace;

        /// <summary>The window's row carries the target's layout id.</summary>
        public readonly bool SameLayout;

        /// <summary>The window's row IS the target's native row object.</summary>
        public readonly bool SameObject;

        public WindowFacts(string windowKey, string targetKey, bool samePlace, bool sameLayout, bool sameObject)
        {
            WindowKey = windowKey;
            TargetKey = targetKey;
            SamePlace = samePlace;
            SameLayout = sameLayout;
            SameObject = sameObject;
        }

        public bool WindowKeyKnown => !string.IsNullOrEmpty(WindowKey);

        public bool TargetKeyKnown => !string.IsNullOrEmpty(TargetKey);

        public bool KeysAgree => WindowKeyKnown && TargetKeyKnown &&
                                 string.Equals(WindowKey, TargetKey, System.StringComparison.Ordinal);
    }

    /// <summary>What the window says about the target.</summary>
    public enum WindowIdentity
    {
        /// <summary>This window is the target: same slot, and an identity that can carry it.</summary>
        Match,

        /// <summary>This window is provably not the target (another rundown, another slot, another level).</summary>
        Mismatch,

        /// <summary>Nothing that could decide: the window's key has not been filled in yet and the row object is not
        /// proven - the caller must wait rather than claim or refuse.</summary>
        Undecided
    }

    /// <summary>
    /// One identity rule for the three places that ask "does the window show this level?". They used to differ:
    /// the preview's early success and the room step's per-frame probe compared tier/index/layout and the row object,
    /// while only the pending poll compared the window's own rundown key - so a window showing another rundown's row
    /// with the same tier/index/layout could be accepted by two of them. (The 1.0.4 Survival log has fourteen such
    /// reads: <c>window shows tier1/exp1/layout65531 rundown=Local_3 expected=Local_1 sameObject=True</c>.)
    ///
    /// The rule: a slot that differs is a mismatch; an explicit key conflict is a mismatch; two equal keys with the
    /// same slot are a match; when a key is missing, only the row OBJECT can carry the identity - a layout id alone is
    /// not identity, because the same layout exists in more than one rundown.
    /// </summary>
    public static class WindowIdentityPolicy
    {
        public const string ReasonMatchKey = "same slot and the window's rundown key agrees";
        public const string ReasonMatchObject = "same slot and the window holds the target's own row object";
        public const string ReasonKeyConflict = "the window's rundown key names another rundown";
        public const string ReasonPlace = "the window shows another tier/index";
        public const string ReasonOtherLevel = "the window shows another level at the same tier/index";
        public const string ReasonUndecided = "the window's rundown key is not readable and the row object is not proven";

        public static WindowIdentity Decide(WindowFacts facts, out string reason)
        {
            if (!facts.SamePlace)
            {
                reason = ReasonPlace;
                return WindowIdentity.Mismatch;
            }

            if (facts.WindowKeyKnown && facts.TargetKeyKnown && !facts.KeysAgree)
            {
                reason = ReasonKeyConflict;
                return WindowIdentity.Mismatch;
            }

            if (facts.KeysAgree)
            {
                if (facts.SameObject || facts.SameLayout)
                {
                    reason = ReasonMatchKey;
                    return WindowIdentity.Match;
                }
                reason = ReasonUndecided;
                return WindowIdentity.Undecided;
            }

            // At least one key is missing: only the native row object can identify the level. Same layout is not
            // identity - a layout id is reused across rundowns, which is exactly the case this rule exists for.
            if (facts.SameObject)
            {
                reason = ReasonMatchObject;
                return WindowIdentity.Match;
            }
            if (facts.SameLayout)
            {
                reason = ReasonUndecided;
                return WindowIdentity.Undecided;
            }
            reason = ReasonOtherLevel;
            return WindowIdentity.Mismatch;
        }
    }
}
