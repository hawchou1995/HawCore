using System;

namespace RandomLevel.Core
{
    /// <summary>Why an entry has to be placed again.</summary>
    public enum PlacementAction
    {
        /// <summary>Nothing relevant changed; do not touch the entry and do not log.</summary>
        None,
        /// <summary>First observation for this page/entry.</summary>
        Place,
        /// <summary>The anchor rectangle itself moved.</summary>
        AnchorMoved,
        /// <summary>The anchor is unchanged, but the set of buttons around the slot changed (created, shown, hidden, moved in/out, or an overlapping button with another parent).</summary>
        NeighboursChanged,
        /// <summary>Nothing changed, but the last placement found no legal slot: retry on the throttle.</summary>
        RetryBlocked
    }

    /// <summary>
    /// Decides whether an entry has to be placed again. Pure logic (no Unity, no clock), so the failure this
    /// replaces is regression-tested: the previous implementation returned as soon as the anchor rectangle was
    /// unchanged, which meant a button appearing in - or being moved into - our slot was never noticed, and a
    /// <c>Blocked</c> entry never recovered when the slot became free again.
    ///
    /// The rule is: re-place when the anchor moved, OR when the occupancy signature of the surrounding buttons
    /// changed, OR (throttled) when the entry is blocked. Identical observations return <see cref="PlacementAction.None"/>
    /// so nothing is rebound and nothing is logged while the layout is stable.
    /// </summary>
    public sealed class PlacementWatch
    {
        /// <summary>Sub-pixel slack when comparing the anchor rectangle (the page nudges its layout by fractions).</summary>
        public const float AnchorAbsoluteTolerance = 0.75f;

        /// <summary>
        /// Slack as a fraction of the row width. A page that is still playing its reveal/scale animation changes
        /// every rectangle by a few tenths of a percent on every tick; treating that as "the anchor moved" made the
        /// entry re-place (and rebuild the page's cursor table) twice a second for no reason, which is the
        /// "the map page takes forever and the button flickers" symptom. A real move of one row is ~70px on a
        /// 242px row, i.e. far above this slack.
        /// </summary>
        public const float AnchorRelativeTolerance = 0.0025f;

        private readonly float _intervalSeconds;
        private bool _hasObservation;
        private Box _anchor;
        private string _neighbours = string.Empty;
        private float _nextRetry;

        public PlacementWatch(float intervalSeconds)
        {
            _intervalSeconds = intervalSeconds > 0.01f ? intervalSeconds : 0.5f;
        }

        /// <summary>Forgets the last observation (page shown again, entry rebuilt, config touched).</summary>
        public void Forget()
        {
            _hasObservation = false;
            _neighbours = string.Empty;
            _anchor = default;
            _nextRetry = 0f;
        }

        /// <summary>
        /// One observation. <paramref name="anchor"/> must be in the clone's parent space;
        /// <paramref name="neighbours"/> is any stable signature of the surrounding buttons (order-independent,
        /// rounded, own entries excluded); <paramref name="blocked"/> is the entry's current verdict.
        /// </summary>
        public PlacementAction Observe(Box anchor, string neighbours, bool blocked, float now)
        {
            if (!anchor.IsUsable) return PlacementAction.None;   // anchor not built yet: the caller attaches later

            string signature = neighbours ?? string.Empty;
            PlacementAction action;
            if (!_hasObservation)
            {
                action = PlacementAction.Place;
            }
            else if (!anchor.SameAs(_anchor, AnchorAbsoluteTolerance, AnchorRelativeTolerance))
            {
                action = PlacementAction.AnchorMoved;
            }
            else if (!string.Equals(signature, _neighbours, StringComparison.Ordinal))
            {
                // The anchor did not move, but a neighbour was created / shown / hidden / moved in or out.
                action = PlacementAction.NeighboursChanged;
            }
            else if (blocked && now >= _nextRetry)
            {
                action = PlacementAction.RetryBlocked;
            }
            else
            {
                return PlacementAction.None;
            }

            _hasObservation = true;
            _anchor = anchor;
            _neighbours = signature;
            _nextRetry = now + _intervalSeconds;
            return action;
        }
    }
}
