using System;

namespace RandomLevel.Core
{
    /// <summary>Which native path a press takes. Decided from the live lobby facts, never from the page on screen.</summary>
    public enum ApplyRoute
    {
        /// <summary>No lobby: only the game's own expedition icon is pressed (local selection / preview).</summary>
        Preview = 0,
        /// <summary>Hosted lobby: only the game's own change-expedition handler is pressed.</summary>
        Change = 1,
    }

    /// <summary>The two read-backs that can make a press a no-op, probed separately.</summary>
    public readonly struct RouteProbe
    {
        /// <summary>The game reports this expedition as the <b>authoritative</b> active one (RundownManager).</summary>
        public readonly bool ActiveMatches;
        /// <summary>The expedition window's selection already points at this expedition (local preview state).</summary>
        public readonly bool WindowMatches;

        public RouteProbe(bool activeMatches, bool windowMatches)
        {
            ActiveMatches = activeMatches;
            WindowMatches = windowMatches;
        }

        public override string ToString()
        {
            return "active=" + ActiveMatches + " window=" + WindowMatches;
        }
    }

    /// <summary>
    /// Route selection and the "already there" short-circuit, kept pure so the failure this class exists for is
    /// regression-tested: the two read-backs are <b>not</b> interchangeable.
    ///
    /// <list type="bullet">
    /// <item>In a hosted lobby (<see cref="ApplyRoute.Change"/>) only the authoritative active expedition counts. A
    /// window that already shows the level is just the local preview; skipping the native CHANGE because of it would
    /// silently leave the room unchanged.</item>
    /// <item>With no lobby (<see cref="ApplyRoute.Preview"/>) only the window selection counts. The active-expedition
    /// read-back belongs to the session (it can be a leftover from a previous lobby) and skipping the icon press
    /// because of it would leave the page showing the old level.</item>
    /// </list>
    /// </summary>
    public static class ApplyRoutePolicy
    {
        /// <summary>Lobby facts → route. No lobby is always the preview route (the game's icon handler).</summary>
        public static ApplyRoute For(bool inLobby)
        {
            return inLobby ? ApplyRoute.Change : ApplyRoute.Preview;
        }

        /// <summary>
        /// True when this press must be answered as already applied, without invoking anything. Deliberately
        /// route-specific: the other read-back never short-circuits.
        /// </summary>
        public static bool EarlySuccess(ApplyRoute route, RouteProbe probe)
        {
            return route == ApplyRoute.Change ? probe.ActiveMatches : probe.WindowMatches;
        }

        /// <summary>
        /// The confirmation predicate of the same route: CHANGE is confirmed by the authoritative active expedition,
        /// PREVIEW by the window selection. Used by the pending poll so a pending press can never be confirmed by the
        /// other route's state.
        /// </summary>
        public static bool Confirms(ApplyRoute route, RouteProbe probe)
        {
            return route == ApplyRoute.Change ? probe.ActiveMatches : probe.WindowMatches;
        }
    }
}
