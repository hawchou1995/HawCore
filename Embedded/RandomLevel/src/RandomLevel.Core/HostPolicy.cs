namespace RandomLevel.Core
{
    /// <summary>
    /// What one frame of the room step knows, passed in so the decision is pure and regression-tested without Unity
    /// (the caller reads <c>SNet</c>, the menu page and the active expedition).
    /// </summary>
    public readonly struct HostFacts
    {
        /// <summary>The window's own host button was invoked (once) by this press.</summary>
        public readonly bool Pressed;

        /// <summary><c>SNet.IsInLobby</c> this frame.</summary>
        public readonly bool InLobby;

        /// <summary><c>SNet.IsMaster</c> this frame.</summary>
        public readonly bool Master;

        /// <summary>The authoritative active expedition reports this press's level (tier/index/layout in its rundown).</summary>
        public readonly bool TargetActive;

        /// <summary>The menu layer's own page is the loadout page.</summary>
        public readonly bool LoadoutShown;

        /// <summary>The Steam lobby id this press has already seen (0 while none was ever readable).</summary>
        public readonly ulong RoomId;

        /// <summary>The Steam lobby id read this frame (0 when no room is readable now).</summary>
        public readonly ulong RoomIdNow;

        /// <summary>The lobby deadline has not passed yet.</summary>
        public readonly bool WithinDeadline;

        /// <summary>
        /// True once this player was ACTUALLY seen as the host while <see cref="RoomId"/> was readable in the same
        /// frame. The id alone is not evidence of a room this press owned: the native host coroutine publishes the
        /// Steam lobby id before SNet propagates the host flag to the local peer.
        /// </summary>
        public readonly bool HostConfirmed;

        /// <summary>
        /// True when <see cref="InLobby"/> and <see cref="Master"/> are actual readings. False means the read itself did
        /// not answer this frame (a throw): the two values are then meaningless, and a latched room must NOT be called
        /// left or lost on them.
        /// </summary>
        public readonly bool HostStateKnown;

        /// <summary>
        /// True when <see cref="RoomIdNow"/> is an actual reading. False means the identity read did not answer, which is
        /// not a room that went away and not a room that can be claimed.
        /// </summary>
        public readonly bool RoomIdNowKnown;

        public HostFacts(bool pressed, bool inLobby, bool master, bool targetActive, bool loadoutShown,
            ulong roomId, ulong roomIdNow, bool withinDeadline, bool hostConfirmed = false,
            bool hostStateKnown = true, bool roomIdNowKnown = true)
        {
            Pressed = pressed;
            InLobby = inLobby;
            Master = master;
            TargetActive = targetActive;
            LoadoutShown = loadoutShown;
            RoomId = roomId;
            RoomIdNow = roomIdNow;
            WithinDeadline = withinDeadline;
            HostConfirmed = hostConfirmed;
            HostStateKnown = hostStateKnown;
            RoomIdNowKnown = roomIdNowKnown;
        }
    }

    /// <summary>What the room step does with one frame.</summary>
    public enum HostVerdict
    {
        /// <summary>Pressed and inside the deadline, no verdict yet (this is also the first join/master propagation).</summary>
        WaitForRoom,

        /// <summary>This press really produced the room: host, this level, and the machine's own loadout page.</summary>
        Created,

        /// <summary>The room this press had produced is gone: left it, or it was replaced by another room.</summary>
        RoomGone,

        /// <summary>This player hosted the room and lost the host role (never a late success).</summary>
        NotHost,

        /// <summary>Deadline passed and no room identity was ever readable.</summary>
        LateNoRoomId,

        /// <summary>Deadline passed, a room exists, but the active expedition never reported this level.</summary>
        LateTargetMismatch,

        /// <summary>Deadline passed, room and level confirmed, but the native loadout page was not reached.</summary>
        LateLoadoutMissing,

        /// <summary>
        /// Deadline passed, a room identity was readable, but this player was never reported as its host - the press's
        /// own room whose host flag never arrived, or a room somebody else hosts. Never claimed as this press's room.
        /// </summary>
        LateNeverHosted,

        /// <summary>
        /// Deadline passed with everything confirmed (this player hosts the same room, the authoritative target and the
        /// native loadout page) - reported as late instead of swallowing the budget, so the log never claims a room the
        /// step had already given up on.
        /// </summary>
        LateAfterDeadline,

        /// <summary>
        /// Deadline passed and the lobby/host state itself could not be read on the deciding frame: nothing is claimed and
        /// nothing is reported as a leave or a lost room, because an unanswered read is neither.
        /// </summary>
        LateUnreadable
    }

    /// <summary>
    /// The room step's rule ("did this press create the room?"), kept out of the MonoBehaviour so it can be tested
    /// without the game.
    ///
    /// Three things make this more than "a lobby exists": the room is identified by the Steam lobby id
    /// (<c>SNet.Lobby.Identifier.ID</c>, never the expedition's sessionGUID - the game issues a new one per
    /// expedition), the level must be the one the press asked for, and the native host coroutine's own last step
    /// (the loadout page) must have happened.
    ///
    /// The host role is latched (<see cref="HostFacts.HostConfirmed"/>), not inferred from the id. 1.0.4 rev6 Survival
    /// measured the reason: the native <c>CreateLobbyAndSelectExpedition</c> publishes the lobby id while SNet still
    /// reports <c>IsMaster = false</c> for the local peer, so the very first frame that carried the id looked like
    /// "host role lost" and the press cancelled a room it had just created (three presses, one frame before
    /// <c>inLobby = True / isMaster = True</c>). A room that a CONFIRMED host then leaves, replaces or loses the host
    /// role of is still a cancel, not a late success.
    /// </summary>
    public static class HostPolicy
    {
        public const string ReasonWaiting = "waiting inside the room deadline";
        public const string ReasonCreated = "room, level and the native loadout page all reported";
        public const string ReasonLeftRoom = "the room this press produced is gone (no lobby)";
        public const string ReasonOtherRoom = "another room is up now";
        public const string ReasonLostHost = "this player is no longer the host of the room";
        public const string ReasonNotTheHost = "a room exists but this player is not its host";
        public const string ReasonNeverHosted = "this player was never confirmed as the host of the room it saw";
        public const string ReasonNoRoomId = "no room identity was readable";
        public const string ReasonIdentityUnreadable = "the room identity seen earlier could not be read again";
        public const string ReasonStateUnreadable = "the lobby/host state could not be read";
        public const string ReasonTargetNotActive = "the room exists but its active expedition is not this level";
        public const string ReasonNoLoadout = "the room and the level were confirmed but the native loadout page was not reached";
        public const string ReasonAfterDeadline = "the room, this level and the loadout page were first read together after the budget";

        public static HostVerdict Decide(HostFacts facts, out string reason)
        {
            // A different non-zero room id is a different room: the only identity that has no propagation delay, so it
            // ends the attempt at once even before the host role was ever confirmed. Only an ANSWERED read can say this.
            if (facts.RoomIdNowKnown && facts.RoomId != 0 && facts.RoomIdNow != 0 && facts.RoomIdNow != facts.RoomId)
            {
                reason = ReasonOtherRoom;
                return HostVerdict.RoomGone;
            }

            // Only a room this player was really seen hosting can be lost, and only an explicit false may say so: a read
            // that did not answer this frame is neither a leave nor a lost host role. Without that latch the first frames
            // after the native button (id readable, host flag not yet propagated) are a transition, not a verdict.
            if (facts.HostConfirmed && facts.HostStateKnown)
            {
                if (!facts.InLobby)
                {
                    reason = ReasonLeftRoom;
                    return HostVerdict.RoomGone;
                }
                if (!facts.Master)
                {
                    reason = ReasonLostHost;
                    return HostVerdict.NotHost;
                }
            }

            // Success inside the deadline: this player hosts THE SAME room, read again THIS frame, the authoritative
            // active expedition reports this level, and the native host coroutine reached its own loadout page. A
            // historical id whose current reading is missing is not a room this press may claim.
            if (facts.WithinDeadline && facts.HostStateKnown && facts.InLobby && facts.Master &&
                facts.RoomIdNowKnown && facts.RoomId != 0 && facts.RoomIdNow == facts.RoomId &&
                facts.TargetActive && facts.LoadoutShown)
            {
                reason = ReasonCreated;
                return HostVerdict.Created;
            }

            // Everything else inside the deadline is the press's own room still propagating (lobby flag, host flag, active
            // expedition, loadout page), a room still being filled in, or a read that did not answer: wait, never a
            // verdict.
            if (facts.WithinDeadline)
            {
                reason = ReasonWaiting;
                return HostVerdict.WaitForRoom;
            }

            // Past the deadline the facts are reported as they are - six different sentences, none of which claims a room
            // this press did not prove, and none of which turns an unanswered read into a fact.
            if (facts.RoomId == 0)
            {
                reason = ReasonNoRoomId;
                return HostVerdict.LateNoRoomId;
            }
            if (!facts.RoomIdNowKnown || facts.RoomIdNow == 0)
            {
                // A room was seen earlier but its current identity is unconfirmed: it cannot be called this press's room.
                reason = ReasonIdentityUnreadable;
                return HostVerdict.LateNoRoomId;
            }
            if (!facts.HostStateKnown)
            {
                reason = ReasonStateUnreadable;
                return HostVerdict.LateUnreadable;
            }
            if (!facts.HostConfirmed && !facts.Master)
            {
                reason = facts.InLobby ? ReasonNotTheHost : ReasonNeverHosted;
                return HostVerdict.LateNeverHosted;
            }
            if (facts.InLobby && facts.Master && facts.TargetActive && facts.LoadoutShown)
            {
                reason = ReasonAfterDeadline;
                return HostVerdict.LateAfterDeadline;
            }
            if (!facts.TargetActive)
            {
                reason = ReasonTargetNotActive;
                return HostVerdict.LateTargetMismatch;
            }
            reason = ReasonNoLoadout;
            return HostVerdict.LateLoadoutMissing;
        }
    }

    /// <summary>What the menu says about the rundown page this frame.</summary>
    public enum PageSighting
    {
        /// <summary>The menu layer reports the rundown page (or its map).</summary>
        Here,

        /// <summary>The menu layer reports another page: the player really left the rundown screen.</summary>
        Elsewhere,

        /// <summary>The menu layer or the page object could not be read this frame (a rebuild, a throw, a transition).</summary>
        Unreadable
    }

    /// <summary>
    /// Whether the rundown page is gone, without turning a one-frame unreadable scene object into a verdict.
    ///
    /// A destroyed/rebuilt UI object reads as "unreadable" for a frame or two while it is being replaced, and the
    /// 1.0.4 evidence shows the page's own rect drifting mid-reveal for the same reason. Only the menu's page field
    /// naming another page is a real leave; "nothing readable" must persist for a bounded grace before the room step
    /// gives up. This is a page-presence question, not the old stage gate: no stage (map/selection) is required here.
    /// </summary>
    public static class PageGracePolicy
    {
        public const string ReasonLeftPage = "the menu is on another page now";
        public const string ReasonUnreadable = "the rundown page could not be read for longer than the grace";

        /// <param name="sighting">What this frame saw.</param>
        /// <param name="unreadableSince">The frame the page first became unreadable (0 when it is readable).</param>
        /// <param name="now">Now, on the same clock.</param>
        /// <param name="grace">How long "unreadable" is treated as a transient rebuild.</param>
        public static bool Gone(PageSighting sighting, float unreadableSince, float now, float grace, out string reason)
        {
            if (sighting == PageSighting.Elsewhere)
            {
                reason = ReasonLeftPage;
                return true;
            }
            if (sighting == PageSighting.Here)
            {
                reason = string.Empty;
                return false;
            }
            if (unreadableSince > 0f && now - unreadableSince >= grace)
            {
                reason = ReasonUnreadable;
                return true;
            }
            reason = ReasonUnreadable;
            return false;
        }
    }
}
