using System;
using System.Collections.Generic;
using CellMenu;
using RandomLevel.Core;
using UnityEngine;

namespace HawChow.RandomLevel
{
    /// <summary>
    /// The two entries on the game's rundown page (<c>CM_PageRundown_New</c>), at the two positions the game itself
    /// draws in its left column - verified against a real screenshot (OCR, 2560x1440): "选择行动" at y324..355 and
    /// "MATCHMAKE DISABLED" at y480..498, i.e. two separate native rows of the same page:
    ///
    /// <list type="bullet">
    /// <item><b>select slot</b> - one native row <b>above</b> <c>m_selectRundownButton</c> (caption 选择行动);</item>
    /// <item><b>matchmake slot</b> - one native row <b>above</b> <c>m_matchmakeAllButton</c> (caption
    /// "MATCHMAKE" + the disabled state = "MATCHMAKE DISABLED").</item>
    /// </list>
    ///
    /// They are <b>independent</b>: each has its own switch, its own clone, its own throttle and its own anchor. There
    /// is no "primary / fallback" pairing - if one anchor is not drawn, that slot hides and the other one stays where
    /// it is. Both are native clones of the button they sit above (twin geometry, native cursor table), and placement
    /// uses the page's real geometry only.
    ///
    /// When the ideal row is taken (another mod's button, or the other slot's own clone) the slot searches the
    /// <b>same area</b> for a free row: first upwards (bounded), then downwards (bounded, still inside the page). The
    /// search order is fixed and the later slot treats the earlier clone as an obstacle, so the two entries can
    /// neither overlap nor chase each other (no feedback loop between them).
    /// </summary>
    internal static class RundownEntry
    {
        internal const string SelectEntryName = "RandomLevel_RundownSelectEntry";
        internal const string MatchmakeEntryName = "RandomLevel_RundownMatchmakeEntry";

        /// <summary>The two fixed clone names, used to sweep a stale clone of this mod from anywhere on the page.</summary>
        private static readonly string[] EntryNames = { SelectEntryName, MatchmakeEntryName };

        /// <summary>
        /// How many rows above the anchor the bounded area search may walk. Three native rows: the 1.0.4 log shows the
        /// row above the matchmake button owned by "选择行动" and the row above that by the tutorial row, so a wider
        /// search would leave the entry's half of the column.
        /// </summary>
        private const int MaxRowsAbove = 3;

        /// <summary>
        /// How many rows below the anchor the bounded area search may walk. Three: the same log proves the third row
        /// below the matchmake button was empty while the two above it and the two below it were taken - the row the
        /// entry actually landed on. The old "one row per direction" limit is why the selection stage showed no button
        /// for 28 maintenance ticks, and a wider unclamped walk is what once put the entry at y=-785.
        /// </summary>
        private const int MaxRowsBelow = 3;

        /// <summary>One injected button: its own clone, throttle, switch and log state.</summary>
        private sealed class Slot
        {
            internal EntryPoint Point;
            internal string EntryName;
            internal string LogLabel;
            internal NativeEntry Entry;
            internal PlacementWatch Watch;
            internal PlacementAction LastAction;
            internal string LastPlacement;
        }

        private static readonly Slot SelectSlot = new Slot
        {
            Point = EntryPoint.RundownSelect,
            EntryName = SelectEntryName,
            LogLabel = "rundown-select",
            Watch = new PlacementWatch(Pump.MaintainIntervalSeconds),
        };

        private static readonly Slot MatchmakeSlot = new Slot
        {
            Point = EntryPoint.RundownMatchmake,
            EntryName = MatchmakeEntryName,
            LogLabel = "rundown-matchmake",
            Watch = new PlacementWatch(Pump.MaintainIntervalSeconds),
        };

        /// <summary>Fixed order: the select slot is placed first, the matchmake slot then avoids it.</summary>
        private static readonly Slot[] Slots = { SelectSlot, MatchmakeSlot };

        private static CM_PageRundown_New _page;
        private static bool _pageActive;

        /// <summary>The frame the sweep last ran in: Maintain can run twice in one frame, and Destroy lands at the end of it.</summary>
        private static int _sweptFrame = -1;

        /// <summary>Which slot currently owns the page entry, so the owner only changes when it really has to.</summary>
        private static Slot _owner;

        /// <summary>The live clone of one rundown-page location, or null.</summary>
        internal static NativeEntry Current(EntryPoint point)
        {
            Slot slot = SlotFor(point);
            return slot == null ? null : slot.Entry;
        }

        private static Slot SlotFor(EntryPoint point)
        {
            if (point == EntryPoint.RundownSelect) return SelectSlot;
            if (point == EntryPoint.RundownMatchmake) return MatchmakeSlot;
            return null;
        }

        /// <summary>Page hook: builds/refreshes both entries. Safe to call from any page event.</summary>
        internal static void Attach(CM_PageRundown_New page)
        {
            if (page == null) return;
            _page = page;
            Maintain();
        }

        /// <summary>Records the page's own activation flag (<c>CM_PageRundown_New.SetPageActive</c>).</summary>
        internal static void OnPageActive(bool active)
        {
            _pageActive = active;
            if (!active) return;
            for (int i = 0; i < Slots.Length; i++) Slots[i].Watch.Forget();
            Maintain();
        }

        /// <summary>Resolution change: the page rebuilds its layout, so reconcile against the new rectangles.</summary>
        internal static void Relayout(CM_PageRundown_New page)
        {
            if (page == null || !ReferenceEquals(page, _page)) return;
            Maintain();
        }

        /// <summary>
        /// Config hot reload, part 1: honour the switches of both locations right now. A location switched off is
        /// destroyed (no invisible/clickable leftover); a location switched on is created/placed immediately, even
        /// while the page is open. A label change is pushed onto live clones.
        /// </summary>
        internal static void Sync()
        {
            for (int i = 0; i < Slots.Length; i++)
            {
                Slot slot = Slots[i];
                if (!Plugin.Switches.Wants(slot.Point))
                {
                    if (slot.Entry == null) continue;
                    Plugin.LogInfo("rundown entry removed: " + slot.Point + " is switched off in the config");
                    Detach(slot);
                    continue;
                }
                if (slot.Entry != null && slot.Entry.Alive()) slot.Entry.SetLabel(Plugin.ButtonLabel.Value);
            }
            if (_page != null && !_page.WasCollected) Maintain();
        }

        /// <summary>Config hot reload, part 2: re-apply the shared caption to both live clones.</summary>
        internal static void Relabel()
        {
            for (int i = 0; i < Slots.Length; i++)
            {
                NativeEntry entry = Slots[i].Entry;
                if (entry == null || !entry.Alive()) continue;
                entry.SetLabel(Plugin.ButtonLabel.Value);
            }
        }

        /// <summary>Expires a refusal/success flash and puts the configured caption back.</summary>
        internal static void TickFeedback()
        {
            for (int i = 0; i < Slots.Length; i++)
            {
                NativeEntry entry = Slots[i].Entry;
                if (entry == null || !entry.Alive()) continue;
                entry.TickFeedback();
            }
        }

        /// <summary>
        /// Throttled maintenance for the rundown page's single entry (called from the main-thread pump).
        ///
        /// The page carries <b>one</b> entry, never two. Two clones on one page were the "two, sometimes three buttons
        /// with the same label" defect of 1.0.4, and the third one appeared because a stale clone in an abandoned parent
        /// was never swept.
        ///
        /// The owner is the slot that <b>really placed</b> the page's entry: it keeps the page while it can place, and a
        /// slot that cannot place hands it to the other one - but only when the other slot anchors on a different
        /// native row, so two slots that fall back onto the same row can never ping-pong. The 1.0.4 log is the reason
        /// for the second half: the select slot stayed blocked for 28 ticks while the matchmake row was drawn, and the
        /// old "the anchor is drawn, so the owner is fine" test never let the other slot try.
        /// </summary>
        internal static void Maintain()
        {
            bool selectWanted = Plugin.Switches.Wants(EntryPoint.RundownSelect);
            bool matchmakeWanted = Plugin.Switches.Wants(EntryPoint.RundownMatchmake);
            if (!selectWanted && !matchmakeWanted)
            {
                Detach(SelectSlot);
                Detach(MatchmakeSlot);
                _owner = null;
                return;
            }
            if (!PageReady()) return;

            SweepStaleClones();

            Slot preferred = selectWanted ? SelectSlot : MatchmakeSlot;
            Slot owner = _owner ?? LiveSlot() ?? preferred;
            if (!Wanted(owner))
            {
                Detach(owner);
                owner = preferred;
            }

            Slot chosen = owner;
            bool placed = MaintainSlot(chosen);

            // Hand the page over only when the other slot has a legal row on a DIFFERENT anchor, computed without
            // building anything. That is what stops the churn: while the whole column is full nothing is detached or
            // rebuilt, the owner simply stays (hidden and blocked), and the next tick does the same single placement
            // attempt instead of a destroy/build pair for both slots.
            Slot other = Other(chosen);
            bool otherWanted = Wanted(other);
            bool differentAnchor = otherWanted && !SameAnchorAs(chosen, other);
            bool otherCanPlace = false;
            if (differentAnchor && !placed)
            {
                otherCanPlace = CanPlace(other, out string canReason);
                // The probe's own success is not a rejection. Logging it unconditionally reported a refusal even when
                // the other slot had found a legal row, which read like a failure in a support log.
                if (!otherCanPlace)
                {
                    Plugin.LogInfoOnce("rundown-handover-probe-" + other.Point + "-" + Stage(),
                        "rundown entry hand-over probe: " + other.Point + " cannot take the page (" + canReason + "); "
                        + chosen.Point + " keeps it and its clone is left alone");
                }
            }

            var facts = new HandoverFacts(placed, otherWanted, differentAnchor, otherCanPlace);
            if (OwnerHandoverPolicy.Decide(facts, out string handover))
            {
                // Only now, and only because the other slot is known placeable, is the current clone destroyed.
                Detach(chosen);
                chosen = MaintainSlot(other) ? other : owner;
            }

            // The page carries one entry: sweep the idle clone only when the chosen slot really holds one, so a failed
            // hand-over cannot leave the page with no clone and cannot destroy the only clone that exists.
            Slot idle = Other(chosen);
            if (idle.Entry != null && chosen.Entry != null)
            {
                Plugin.LogInfo("rundown entry removed: " + idle.Point + " stands down - the page carries one entry only"
                               + " (" + chosen.Point + " owns it in stage '" + Stage() + "')");
                Detach(idle);
            }

            Slot previous = _owner;
            _owner = chosen;
            if (!ReferenceEquals(previous, chosen))
            {
                bool usable = chosen.Entry != null && chosen.Entry.Alive() && !chosen.Entry.Blocked;
                Plugin.LogInfo("rundown entry owner: " + (previous == null ? "<none>" : previous.Point.ToString())
                               + " -> " + chosen.Point + " (stage '" + Stage() + "', " + handover + ")"
                               + (usable ? string.Empty : ", no legal slot yet"));
            }
        }

        /// <summary>The other slot of the pair.</summary>
        private static Slot Other(Slot slot)
        {
            return ReferenceEquals(slot, SelectSlot) ? MatchmakeSlot : SelectSlot;
        }

        /// <summary>
        /// True when that slot has a legal row right now, answered from geometry only: its anchor's own parent space, the
        /// live neighbours in that space, the page rect and the same bounded search the real placement uses. Nothing is
        /// created, moved or destroyed - this is the试算 the hand-over needs before it may touch the current clone.
        /// </summary>
        private static bool CanPlace(Slot slot, out string why)
        {
            why = "no anchor";
            CM_Item anchor = AnchorOf(slot, out string which);
            if (anchor == null) return false;
            Transform space = null;
            try { space = anchor.transform.parent; }
            catch (Exception error) { Plugin.WarnOnce(slot.LogLabel + "-probe-parent", error); }
            if (space == null)
            {
                why = "the anchor has no parent transform";
                return false;
            }
            if (!Measure(slot, anchor, space, null, out Box anchorBox, out List<Box> neighbours, out Box bounds, out _))
            {
                why = "the anchor has no measurable rectangle";
                return false;
            }
            float pitchAbove = UiPlacement.RowPitchAbove(anchorBox, neighbours, UiPlacement.NativeRowPitch);
            float pitchBelow = UiPlacement.RowPitch(anchorBox, neighbours, UiPlacement.NativeRowPitch);
            SlotResult result = UiPlacement.TrySlotNear(anchorBox, pitchAbove, pitchBelow, UiPlacement.RowPadding,
                neighbours, MaxRowsAbove, MaxRowsBelow, bounds, out _, out _, out _);
            why = "anchor '" + which + "': " + result;
            return result == SlotResult.Placed;
        }


        /// <summary>True when that slot's switch is on (its own key, not the master switch).</summary>
        private static bool Wanted(Slot slot)
        {
            return Plugin.Switches.Wants(slot.Point);
        }

        /// <summary>The slot that currently holds a live clone, or null (a config reload can leave one behind).</summary>
        private static Slot LiveSlot()
        {
            for (int i = 0; i < Slots.Length; i++)
            {
                NativeEntry entry = Slots[i].Entry;
                if (entry != null && entry.Alive()) return Slots[i];
            }
            return null;
        }

        /// <summary>Runs one slot's throttled maintenance; true when it ends with a visible, unblocked entry.</summary>
        private static bool MaintainSlot(Slot slot)
        {
            Maintain(slot);
            return slot.Entry != null && slot.Entry.Alive() && !slot.Entry.Blocked;
        }

        /// <summary>
        /// True when both slots currently resolve to the same native row. Handing the page over between two slots that
        /// anchor on one row cannot change the geometry - it would only destroy and rebuild the same clone every tick.
        /// </summary>
        private static bool SameAnchorAs(Slot a, Slot b)
        {
            CM_Item one = AnchorOf(a, out _);
            CM_Item two = AnchorOf(b, out _);
            if (one == null || two == null) return false;
            IntPtr first = NativeEntry.SafeItemPointer(one);
            return first != IntPtr.Zero && first == NativeEntry.SafeItemPointer(two);
        }

        /// <summary>
        /// Destroys every clone of this mod left anywhere on the page. A page rebuild can move its left column to another
        /// parent, and a clone left in the old parent was never looked at again - that is how a third button appeared. Only
        /// objects carrying one of the two fixed names are touched, and a slot's own live clone is never swept.
        /// </summary>
        private static void SweepStaleClones()
        {
            if (_page == null || _page.WasCollected) return;
            // Destroy only takes effect at the end of the frame, so a second call in the same frame would find the same
            // (already deactivated) clone by name and destroy/log it again. One sweep per frame is enough.
            int frame = -1;
            try { frame = UnityEngine.Time.frameCount; } catch (Exception) { }
            if (frame >= 0 && frame == _sweptFrame) return;
            _sweptFrame = frame;
            try
            {
                Transform root = _page.transform;
                if (root == null) return;
                var matches = new List<Transform>();
                for (int i = 0; i < EntryNames.Length; i++) CollectByName(root, EntryNames[i], matches);
                for (int i = 0; i < matches.Count; i++)
                {
                    Transform stale = matches[i];
                    if (stale == null || IsLiveClone(stale)) continue;
                    CM_Item item = stale.GetComponent<CM_Item>();
                    IntPtr pointer = item == null ? IntPtr.Zero : item.Pointer;
                    Plugin.LogInfo("rundown entry: removed a stale clone '" + stale.name + "' from '"
                                   + SafeName(stale.parent) + "' (the page had moved its rows)");
                    NativeEntry.RetireClone(_page, stale, pointer);
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("rundown-sweep", error);
            }
        }

        /// <summary>Collects every transform with that exact name under <paramref name="root"/>.</summary>
        private static void CollectByName(Transform root, string name, List<Transform> into)
        {
            if (root == null || into == null) return;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform child = root.GetChild(i);
                if (child == null) continue;
                if (string.Equals(child.name, name, StringComparison.Ordinal)) into.Add(child);
                CollectByName(child, name, into);
            }
        }

        private static bool IsLiveClone(Transform transform)
        {
            for (int i = 0; i < Slots.Length; i++)
            {
                NativeEntry entry = Slots[i].Entry;
                if (entry == null || !entry.Alive()) continue;
                try
                {
                    if (entry.Item != null && entry.Item.transform == transform) return true;
                }
                catch (Exception) { }
            }
            return false;
        }

        private static void Maintain(Slot slot)
        {
            if (!Plugin.Switches.Wants(slot.Point))
            {
                Detach(slot);   // switched off in the config: never create
                return;
            }
            if (!PageReady()) return;

            CM_Item anchor = AnchorOf(slot, out string which);
            if (anchor == null)
            {
                // This slot's own anchor is not drawn. Hiding is correct, but it must be *explained*: the page
                // decides which left-column row it draws (its own TryShowSelectRundownButton / TryShowMatchmakeButton),
                // so a missing anchor in the selection stage is not a layout conflict and not a state gate either.
                HideNow(slot);
                Plugin.LogInfoOnce(slot.LogLabel + "-anchor-absent-" + Stage(),
                    slot.LogLabel + " anchor '" + which + "' is not drawn in the page stage '" + Stage()
                    + "' (field " + AnchorField(slot) + ", tutorial row " + Describe(StateOf(TutorialAnchor()))
                    + ", matchmake row " + Describe(StateOf(MatchmakeAnchor())) + "): this slot stays hidden and is placed"
                    + " again on the next page event or as soon as the page draws the row; no layout is changed");
                return;
            }

            bool hasEntry = slot.Entry != null;
            bool alive = hasEntry && slot.Entry.Alive();
            bool sameAnchor = alive && slot.Entry.IsAnchor(anchor);
            bool sameParent = alive && slot.Entry.IsSameParent(anchor.transform.parent);
            if (EntryAnchor.NeedsRebuild(hasEntry, alive, sameAnchor, sameParent))
            {
                if (hasEntry && alive)
                {
                    Plugin.LogInfo(slot.LogLabel + " anchor switched to '" + SafeName(anchor) + "' (same instance=" + sameAnchor
                                   + ", same parent=" + sameParent + "): clone rebuilt");
                }
                Detach(slot);
                slot.Watch.Forget();            // one re-prime per transition, not per tick
                if (!Build(slot, anchor, which)) return;
                slot.LastAction = PlacementAction.Place;
                Entries.Apply(slot.Point);      // the new clone is already placed by Build
                return;
            }

            Transform space = slot.Entry.Parent;
            if (space == null) return;
            Box live = NativeEntry.BoxIn(anchor.RectTrans, space);
            NeighbourSnapshot snapshot = Capture(space);
            if (snapshot == null) return;
            PlacementAction action = slot.Watch.Observe(live, snapshot.Signature(), slot.Entry.Blocked, Time.unscaledTime);
            if (action == PlacementAction.None) return;

            if (action != slot.LastAction)
            {
                slot.LastAction = action;
                Plugin.LogInfo(slot.LogLabel + " maintenance: " + action + " (anchor " + live + ", neighbours="
                               + snapshot.Count + ", scope=" + snapshot.Scope
                               + (slot.Entry.Blocked ? ", was blocked" : string.Empty) + ")");
            }
            VerifyPosition(slot);
            Place(slot, slot.Entry, anchor, which, snapshot);
            Entries.Apply(slot.Point);
        }

        private static bool PageReady()
        {
            if (_page == null || _page.WasCollected) return false;
            if (_pageActive) return true;
            try { return _page.gameObject.activeInHierarchy; }
            catch (Exception) { return false; }
        }

        private static RectTransform PageRect()
        {
            try { return _page != null && !_page.WasCollected ? _page.GetComponent<RectTransform>() : null; }
            catch (Exception error)
            {
                Plugin.WarnOnce("rundown-page-rect", error);
                return null;
            }
        }

        private static NeighbourSnapshot Capture(Transform space)
        {
            if (space == null) return null;
            return NativeEntry.Capture(SlotEntryFor(space), space, space, null, Entries.OwnNames);
        }

        /// <summary>The clone that lives in <paramref name="space"/>, so a capture never counts its own button.</summary>
        private static NativeEntry SlotEntryFor(Transform space)
        {
            for (int i = 0; i < Slots.Length; i++)
            {
                NativeEntry entry = Slots[i].Entry;
                if (entry == null || !entry.Alive()) continue;
                if (entry.IsSameParent(space)) return entry;
            }
            return null;
        }

        /// <summary>
        /// Which native button this slot sits above. The page decides itself which of its left-column rows it draws in
        /// each reveal stage (its own <c>TryShowSelectRundownButton</c> / <c>TryShowMatchmakeButton</c>), so a slot
        /// whose nominal row is not drawn in this stage uses the next row of its own fixed candidate list instead of
        /// staying hidden: on the map stage the "选择行动" row is normally gone, and 1.0.3 simply disappeared there.
        ///
        /// The list ends with the tutorial row, which the real page draws in every stage (the 1.0.4 regression showed
        /// both red boxes floating above a column whose tutorial row was on screen while both nominal rows reported
        /// "not drawn"). A greyed-out row that is still drawn stays valid, exactly like the lobby row's rule. The list
        /// order is fixed and the later slot treats the earlier clone as an obstacle, so a fallback can never make the
        /// two slots chase each other.
        /// </summary>
        private static CM_Item AnchorOf(Slot slot, out string which)
        {
            which = "none";
            if (_page == null || _page.WasCollected) return null;
            string[] candidates = slot.Point == EntryPoint.RundownSelect ? SelectAnchorCandidates : MatchmakeAnchorCandidates;
            string seen = string.Empty;
            for (int i = 0; i < candidates.Length; i++)
            {
                CM_Item item = null;
                AnchorCandidate state;
                try
                {
                    item = Field(candidates[i]);
                    state = StateOf(item);
                }
                catch (Exception error)
                {
                    Plugin.WarnOnce(slot.LogLabel + "-anchor-" + candidates[i], error);
                    state = AnchorCandidate.Missing;
                }
                if (seen.Length > 0) seen += ", ";
                seen += candidates[i] + "=" + Describe(state);
                if (!state.Exists || !state.Visible) continue;

                which = candidates[i];
                if (i > 0)
                {
                    Plugin.LogInfoOnce(slot.LogLabel + "-anchor-fallback-" + Stage(),
                        slot.LogLabel + ": the nominal row '" + candidates[0] + "' is not drawn in the page stage '"
                        + Stage() + "'; this slot uses the page's own '" + candidates[i] + "' row instead ("
                        + seen + ")");
                }
                return item;
            }
            which = "none (" + seen + ")";
            return null;
        }

        /// <summary>Select slot: its own row first, then the page's other drawn left-column row, then the tutorial row.</summary>
        private static readonly string[] SelectAnchorCandidates =
            { "m_selectRundownButton", "m_matchmakeAllButton", "m_tutorialButton" };

        /// <summary>Matchmake slot: same rule, opposite order, so the two slots only meet when both nominal rows are gone.</summary>
        private static readonly string[] MatchmakeAnchorCandidates =
            { "m_matchmakeAllButton", "m_selectRundownButton", "m_tutorialButton" };

        /// <summary>The page's own row by field name (no reflection: four named fields of the verified page type).</summary>
        private static CM_Item Field(string name)
        {
            switch (name)
            {
                case "m_selectRundownButton": return _page.m_selectRundownButton;
                case "m_matchmakeAllButton": return _page.m_matchmakeAllButton;
                case "m_tutorialButton": return _page.m_tutorialButton;
                default: return null;
            }
        }

        /// <summary>
        /// Visible ("drawn") and interactable ("hit-testable") are kept apart, as on the lobby row.
        ///
        /// "Drawn" is decided by the object graph - present, active in the hierarchy, measurable rectangle - and
        /// <b>never</b> by <c>CM_Item.IsVisible</c>. The 1.0.4 machine log proves why: on the chooser ('revealing'),
        /// the selection ('selection') and the map stage every left-column row reported
        /// <c>not-drawn</c> - tutorial row included, which was painted on screen in the very same frame - and only
        /// flipped to <c>drawn</c> briefly while the page played its own reveal, which is why both buttons appeared
        /// for a moment and then hid again. The flag is a reveal transient, not a paint state, so gating on it must
        /// not hide a row that the page is drawing. A greyed-out row stays a legal anchor: its collider is reported
        /// and never required.
        /// </summary>
        private static AnchorCandidate StateOf(CM_Item item)
        {
            if (item == null) return AnchorCandidate.Missing;
            try
            {
                if (item.WasCollected) return AnchorCandidate.Missing;
                bool active;
                try { active = item.gameObject.activeInHierarchy; }
                catch (Exception) { active = false; }
                bool drawn = active && Measurable(item);
                // The collider is diagnostics only (a greyed-out row is still a legal anchor), so a throwing read must
                // never turn the whole candidate into "missing" - it just leaves "interactable" unproven.
                bool interactable = true;
                try
                {
                    BoxCollider2D hit = item.m_collider;
                    interactable = hit == null || hit.enabled;
                }
                catch (Exception error)
                {
                    Plugin.WarnOnce("rundown-anchor-collider", error);
                    interactable = true;
                }
                bool nativeVisible = false;
                try { nativeVisible = item.IsVisible; }
                catch (Exception) { nativeVisible = false; }
                return new AnchorCandidate(true, drawn, interactable, nativeVisible);
            }
            catch (Exception)
            {
                return AnchorCandidate.Missing;
            }
        }

        /// <summary>True when the row has a rectangle the page is actually painting (a zero-sized row is not drawn).</summary>
        private static bool Measurable(CM_Item item)
        {
            try
            {
                RectTransform rect = item.RectTrans;
                if (rect == null) return false;
                Rect size = rect.rect;
                return size.width > 1f && size.height > 1f;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>One candidate as the log states it: the verdict plus the three fields it was decided from.</summary>
        private static string Describe(AnchorCandidate state)
        {
            if (!state.Exists) return "missing";
            return (state.Visible ? "drawn" : "not-drawn")
                   + "[nativeVisible=" + (state.NativeVisible ? "True" : "False")
                   + ",interactable=" + (state.Interactable ? "True" : "False") + "]";
        }

        private static bool Build(Slot slot, CM_Item anchor, string which)
        {
            string label = Plugin.ButtonLabel.Value;
            slot.Entry = NativeEntry.Build(_page, slot.Point, anchor, slot.EntryName, label);
            if (slot.Entry == null)
            {
                Plugin.LogInfoOnce(slot.LogLabel + "-anchor-missing",
                    slot.LogLabel + ": the page has no buildable '" + which + "' button yet; the entry is retried on"
                    + " the next page event or pump tick");
                return false;
            }

            Place(slot, slot.Entry, anchor, which);
            slot.Entry.ApplyVisibility(false);   // the white list decides right after, never "visible by default"
            Plugin.LogInfo(slot.LogLabel + " entry injected above '" + SafeName(anchor) + "' (anchor=" + which + "): id="
                           + slot.Entry.Item.ID + " at " + slot.Entry.LocalBox() + " (label='" + label + "')");
            return true;
        }

        /// <summary>
        /// One row above the anchor; when that row (or the next few) is taken, the same area is searched downwards as
        /// well, bounded, so a crowded page still gets a legal slot instead of an overlap. The later slot
        /// (matchmake) also treats the earlier clone (select) as an obstacle, in a fixed order, so the two entries can
        /// never chase each other.
        /// </summary>
        private static void Place(Slot slot, NativeEntry entry, CM_Item anchor, string which, NeighbourSnapshot snapshot = null)
        {
            Transform space = entry.Parent;
            if (space == null)
            {
                entry.Blocked = true;
                entry.ApplyVisibility(false);
                Plugin.WarnOnce(slot.LogLabel + "-space", new InvalidOperationException("the clone has no parent transform"));
                return;
            }

            Box anchorBox = NativeEntry.BoxIn(anchor.RectTrans, space);
            if (!anchorBox.IsUsable)
            {
                entry.Blocked = true;
                entry.ApplyVisibility(false);
                Plugin.LogInfoOnce(slot.LogLabel + "-not-yet", "the '" + which + "' button has no measurable rectangle"
                                                               + " yet; the entry is hidden and placed on the next page event or pump tick");
                return;
            }

            NeighbourSnapshot current = snapshot ?? Capture(space);
            var neighbours = new List<Box>();
            if (current != null) neighbours.AddRange(current.Boxes);
            // The anchor itself is an obstacle: no clamp may push the entry onto the button it belongs to.
            neighbours.Add(anchorBox);
            // Fixed order, later slot avoids the earlier clone (see Slots) - one direction only, so no oscillation.
            int earlier = ArenaOtherSlotBox(slot, space, neighbours);
            // The expedition window's own host/join area is never a slot: it stays an obstacle even though it lives under
            // another parent (the 1.0.4 log shows an injected button landing right next to the join/lobby rows).
            AddHostAreaObstacle(space, neighbours);

            Box bounds = NativeEntry.BoxIn(PageRect(), space);
            float pitchAbove = UiPlacement.RowPitchAbove(anchorBox, neighbours, UiPlacement.NativeRowPitch);
            float pitchBelow = UiPlacement.RowPitch(anchorBox, neighbours, UiPlacement.NativeRowPitch);
            // Nearest legal row first, bounded in both directions, and never clamped: see UiPlacement.TrySlotNear.
            // The page rect only bounds the search vertically while it really covers the anchor's own row.
            SlotResult result = UiPlacement.TrySlotNear(anchorBox, pitchAbove, pitchBelow, UiPlacement.RowPadding,
                neighbours, MaxRowsAbove, MaxRowsBelow, bounds, out Box placed, out int skipped, out int rowsUp);
            Report(slot, anchorBox, result, placed, bounds, neighbours.Count - 1 - Math.Max(0, earlier), skipped,
                "pitch=" + pitchAbove.ToString("0.##") + "/" + pitchBelow.ToString("0.##"), rowsUp);

            if (result == SlotResult.Placed)
            {
                entry.Blocked = false;
                Adopt(slot, entry, anchor, anchorBox, placed);
                return;
            }

            entry.Blocked = true;
            entry.ApplyVisibility(false);
            Entries.Apply(slot.Point);
        }

        /// <summary>
        /// The geometry one slot's placement is decided from, in the space its clone would live in, with <b>nothing
        /// created or moved</b>: the anchor's own box, the live neighbours (plus the anchor, the window's host area and the
        /// earlier slot's clone), the page rect and the row pitch. <see cref="Place"/> and the hand-over probe
        /// (<see cref="CanPlace"/>) share it, so a probe can never disagree with the placement it is predicting.
        /// </summary>
        private static bool Measure(Slot slot, CM_Item anchor, Transform space, NeighbourSnapshot snapshot,
            out Box anchorBox, out List<Box> neighbours, out Box bounds, out int earlier)
        {
            neighbours = new List<Box>();
            bounds = default;
            earlier = 0;
            anchorBox = default;
            if (slot == null || anchor == null || space == null) return false;
            try
            {
                anchorBox = NativeEntry.BoxIn(anchor.RectTrans, space);
            }
            catch (Exception error)
            {
                Plugin.WarnOnce(slot.LogLabel + "-measure", error);
                return false;
            }
            if (!anchorBox.IsUsable) return false;

            NeighbourSnapshot current = snapshot ?? Capture(space);
            if (current != null) neighbours.AddRange(current.Boxes);
            neighbours.Add(anchorBox);
            earlier = ArenaOtherSlotBox(slot, space, neighbours);
            AddHostAreaObstacle(space, neighbours);
            bounds = NativeEntry.BoxIn(PageRect(), space);
            return true;
        }

        /// <summary>
        /// Adds the expedition window's host/join area to the obstacle set (in the clone's own parent space). The window
        /// keeps that area under its own transform, so it is invisible to a capture limited to the left column's parent.
        /// </summary>
        private static void AddHostAreaObstacle(Transform space, List<Box> neighbours)
        {
            if (space == null || neighbours == null) return;
            try
            {
                CM_ExpeditionWindow window = _page == null || _page.WasCollected ? null : _page.m_expeditionWindow;
                if (window == null) return;
                Transform align = window.m_hostButtonAlign;
                if (align == null) return;
                RectTransform rect = align as RectTransform ?? align.GetComponent<RectTransform>();
                if (rect == null) return;
                Box box = NativeEntry.BoxIn(rect, space);
                if (box.IsUsable) neighbours.Add(box);
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("rundown-host-area", error);
            }
        }

        /// <summary>
        /// Adds the earlier slot's own placed rectangle to the obstacle set (returns 1 when it was added). Only the
        /// later slot does this - the earlier one is placed against the page alone - so the pair is stable.
        /// </summary>
        private static int ArenaOtherSlotBox(Slot slot, Transform space, List<Box> neighbours)
        {
            if (ReferenceEquals(slot, Slots[0])) return 0;
            for (int i = 0; i < Slots.Length; i++)
            {
                if (ReferenceEquals(Slots[i], slot)) continue;
                NativeEntry other = Slots[i].Entry;
                if (other == null || !other.Alive() || !other.IsSameParent(space)) continue;
                Box box = other.LocalBox();
                if (!box.IsUsable) continue;
                neighbours.Add(box);
                return 1;
            }
            return 0;
        }

        /// <summary>Moves the clone onto <paramref name="target"/> as an exact geometric twin of its anchor.</summary>
        private static void Adopt(Slot slot, NativeEntry entry, CM_Item anchor, Box anchorBox, Box target)
        {
            var offset = new Vector3(target.Left - anchorBox.Left, target.Top - anchorBox.Top, 0f);
            if (entry.Adopt(anchor, offset, target)) return;
            entry.Blocked = true;
            entry.ApplyVisibility(false);
            Plugin.WarnOnce(slot.LogLabel + "-adopt", new InvalidOperationException(
                "the anchor's own transform could not be read; the entry is hidden instead of keeping the clone's"
                + " own geometry"));
        }

        private static void Report(Slot slot, Box anchorBox, SlotResult result, Box placed, Box bounds,
            int neighbours, int skipped, string measure, int rowsUp)
        {
            string row = result != SlotResult.Placed
                ? string.Empty
                : rowsUp > 0 ? " (row +" + rowsUp + " above the anchor)" : " (row " + skipped + " below the anchor)";
            string message = slot.LogLabel + " slot: anchor " + anchorBox + " " + measure
                             + " placed " + placed + " result=" + result + row
                             + " neighbours=" + neighbours + " skipped=" + skipped
                             + " pageBounds=" + bounds
                             + " parent='" + SafeName(slot.Entry != null ? slot.Entry.Parent : null) + "'";
            if (slot.LastPlacement != message)
            {
                slot.LastPlacement = message;
                if (result == SlotResult.Blocked) Plugin.LogWarning("[placement] " + message);
                else Plugin.LogInfo(message);
            }
            if (skipped > 0 && result == SlotResult.Placed)
            {
                Plugin.WarnOnce(slot.LogLabel + "-slot-skipped", new InvalidOperationException(
                    "the nearest row(s) around the anchor are owned by another button; the entry moved to the first"
                    + " free row in the same area: " + message));
            }
            if (result == SlotResult.Blocked)
            {
                Plugin.WarnOnce(slot.LogLabel + "-blocked", new InvalidOperationException(
                    "no legal row within " + MaxRowsAbove + " row(s) above / " + MaxRowsBelow + " row(s) below the"
                    + " anchor: the entry stays hidden and unclickable and is retried on the next page event/layout"
                    + " change: " + message));
            }
        }

        private static void VerifyPosition(Slot slot)
        {
            if (slot.Entry == null || !slot.Entry.Alive()) return;
            if (slot.Entry.StillWhereAsked(out Box live)) return;
            Plugin.WarnOnce(slot.LogLabel + "-drift", new InvalidOperationException(
                "the page moved the entry after it was placed: asked " + slot.Entry.Asked + " but it is at " + live
                + " (parent='" + SafeName(slot.Entry.Parent) + "')"));
        }

        private static void HideNow(Slot slot)
        {
            if (slot.Entry == null || !slot.Entry.Alive()) return;
            if (slot.Entry.Blocked && !slot.Entry.Visible) return;
            slot.Entry.Blocked = true;
            slot.Entry.ApplyVisibility(false);
            Entries.Apply(slot.Point);
            Plugin.WarnOnce(slot.LogLabel + "-no-anchor", new InvalidOperationException(
                "the page does not draw the '" + slot.LogLabel + "' anchor: this slot is hidden and unclickable until"
                + " it is shown again (the other slot is independent)"));
        }

        /// <summary>Destroys the clone of one slot (switch off, page gone, rebuild).</summary>
        private static void Detach(Slot slot)
        {
            if (ReferenceEquals(_owner, slot)) _owner = null;
            if (slot.Entry == null) return;
            slot.Entry.Destroy();
            slot.Entry = null;
            slot.LastPlacement = null;
            slot.Watch.Forget();
        }

        /// <summary>Destroys both clones (plugin unload).</summary>
        internal static void Detach()
        {
            for (int i = 0; i < Slots.Length; i++) Detach(Slots[i]);
            _page = null;
            _pageActive = false;
            _owner = null;
            _sweptFrame = -1;
        }

        /// <summary>
        /// Which stage of the page is on screen, straight from the page's own reveal flags. The page draws different
        /// rows in the two stages (its own <c>TryShowSelectRundownButton</c> / <c>TryShowMatchmakeButton</c> decide),
        /// so the stage is what tells "this anchor is not drawn in this stage" apart from "the state is closed" and
        /// from "the slot is occupied".
        /// </summary>
        private static string Stage()
        {
            try
            {
                if (_page == null || _page.WasCollected) return "no-page";
                if (_page.m_rundownIsRevealed) return "map";
                if (_page.m_selectionIsRevealed) return "selection";
                return "revealing";
            }
            catch (Exception)
            {
                return "unknown";
            }
        }

        private static string AnchorField(Slot slot)
        {
            return slot.Point == EntryPoint.RundownSelect ? "m_selectRundownButton" : "m_matchmakeAllButton";
        }

        private static CM_Item TutorialAnchor()
        {
            try { return _page == null || _page.WasCollected ? null : _page.m_tutorialButton; }
            catch (Exception) { return null; }
        }

        private static CM_Item MatchmakeAnchor()
        {
            try { return _page == null || _page.WasCollected ? null : _page.m_matchmakeAllButton; }
            catch (Exception) { return null; }
        }

        private static string SafeName(CM_Item item)
        {
            try
            {
                string name = item.Name;
                return string.IsNullOrEmpty(name) ? item.gameObject.name : name;
            }
            catch (Exception)
            {
                return "rundown";
            }
        }

        private static string SafeName(Transform transform)
        {
            try { return transform == null ? "<none>" : transform.name; }
            catch (Exception) { return "<unreadable>"; }
        }
    }
}
