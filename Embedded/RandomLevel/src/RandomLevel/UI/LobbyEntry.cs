using System;
using System.Collections.Generic;
using CellMenu;
using RandomLevel.Core;
using UnityEngine;

namespace HawChow.RandomLevel
{
    /// <summary>
    /// The lobby entry: a native clone placed to the right of the game's own deploy/ready button, on the same row.
    /// It only ever changes anything while the local player hosts the lobby (enforced by <see cref="EntryPolicy"/>
    /// at show time and again at press time).
    ///
    /// Three rules keep it on the row the player is looking at:
    ///   * the anchor is the button that is <b>drawn</b> right now (the page swaps between the host's deploy button
    ///     and the ready button, and the hidden one keeps a stale rectangle). A greyed-out row is still drawn, so
    ///     the collider decides only between two drawn buttons - see <see cref="EntryAnchor.Pick"/>;
    ///   * the entry is the anchor's twin - same width, same height, same parent-space offset from its right edge -
    ///     so the cloned frame, arrow bar, caption and hold hint keep the native relative start (see
    ///     <see cref="NativeEntry.Adopt"/>). A clone is bound to the button <b>instance</b> it was built from: another
    ///     instance or another parent means a rebuild, never a move;
    ///   * the row is fixed: a moving page edge may only push the entry sideways, never onto another row, and when
    ///     there is nothing legal to sit on the entry is hidden and unclickable instead of being drawn over a
    ///     neighbour. The deploy button is part of the obstacle set, so the lobby entry never covers the drop.
    /// </summary>
    internal static class LobbyEntry
    {
        internal const string EntryName = "RandomLevel_LobbyEntry";

        /// <summary>How many full button widths to the right may be tried before the entry is declared blocked.</summary>
        private const int MaxSkippedColumns = 4;

        private static NativeEntry _entry;
        private static CM_PageLoadout _page;
        private static string _lastPlacement;
        private static bool _pageActive;
        private static PlacementAction _lastAction;

        /// <summary>Throttled "does this need placing again" decision (pure, regression-tested).</summary>
        private static readonly PlacementWatch Watch = new PlacementWatch(Pump.MaintainIntervalSeconds);

        internal static NativeEntry Current => _entry;

        /// <summary>
        /// Every entry point (page hook, config hot reload, relayout, pump tick) runs the same reconcile: pick the
        /// button that is drawn now, rebuild the clone when it belongs to another instance or another parent, and
        /// only then place it. Nothing may place a clone against an anchor it was not built from.
        /// </summary>
        internal static void Attach(CM_PageLoadout page)
        {
            if (page == null) return;
            _page = page;
            if (!Plugin.Switches.Wants(EntryPoint.Lobby))
            {
                Detach();
                Plugin.LogInfoOnce("lobby-disabled", "lobby entry is switched off in the config");
                return;
            }
            Maintain();
        }

        /// <summary>
        /// Creates, re-labels or destroys the clone so it follows the config switches and the button label
        /// while the game is running (config hot reload). Called on the main thread only.
        /// </summary>
        internal static void Sync()
        {
            if (!Plugin.Switches.Wants(EntryPoint.Lobby))
            {
                if (_entry == null) return;
                Plugin.LogInfo("lobby entry removed: General/LobbyButtonEnabled is off");
                Detach();
                return;
            }

            if (_entry != null && _entry.Alive()) _entry.SetLabel(Plugin.ButtonLabel.Value);
            if (_page != null && !_page.WasCollected) Maintain();
        }

        /// <summary>Re-applies the label to the live clone (config hot reload).</summary>
        internal static void Relabel()
        {
            if (_entry == null || !_entry.Alive()) return;
            _entry.SetLabel(Plugin.ButtonLabel.Value);
        }

        /// <summary>Expires a refused-press reason shown on the lobby entry and restores the caption.</summary>
        internal static void TickFeedback()
        {
            if (_entry == null || !_entry.Alive()) return;
            _entry.TickFeedback();
        }

        /// <summary>Records the page's own activation flag (the <c>CM_PageLoadout.SetPageActive</c> hook).</summary>
        internal static void OnPageActive(bool active)
        {
            _pageActive = active;
            if (!active) return;
            Watch.Forget();
            Maintain();
        }

        /// <summary>True when the lobby page is actually open.</summary>
        private static bool PageReady()
        {
            if (_page == null || _page.WasCollected) return false;
            if (_pageActive) return true;
            try { return _page.gameObject.activeInHierarchy; }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// The one reconcile + throttled maintenance pass. It picks the drawn anchor, rebuilds the clone when it was
        /// built from another button instance or another parent (the old listener and cursor entry are released by
        /// <see cref="Detach"/> first), and otherwise re-places it when the anchor moved, when the neighbouring
        /// buttons changed even though the anchor did not, or when the entry is blocked and the throttle elapsed.
        /// Identical observations do nothing and log nothing.
        /// </summary>
        internal static void Maintain()
        {
            if (!Plugin.Switches.Wants(EntryPoint.Lobby))
            {
                Detach();   // switched off in the config: never create
                return;
            }
            if (!PageReady()) return;

            CM_Item anchor;
            AnchorSlot slot = PickAnchor(_page, out anchor);
            if (slot == AnchorSlot.None || anchor == null)
            {
                // No row on screen: hide and unclick instead of keeping a rectangle the page no longer shows.
                HideNow("lobby-no-anchor");
                return;
            }

            bool hasEntry = _entry != null;
            bool alive = hasEntry && _entry.Alive();
            bool sameAnchor = alive && _entry.IsAnchor(anchor);
            bool sameParent = alive && _entry.IsSameParent(ParentOf(_page));
            if (EntryAnchor.NeedsRebuild(hasEntry, alive, sameAnchor, sameParent))
            {
                // Another button instance (even one with the same prefab name) or another parent: the clone was
                // copied from a different button, so it is unbound and rebuilt against the button on screen now.
                if (hasEntry && alive)
                {
                    Plugin.LogInfo("lobby anchor switched to '" + SafeName(anchor) + "' (same instance=" + sameAnchor
                                   + ", same parent=" + sameParent + "): clone rebuilt");
                }
                Detach();
                Watch.Forget();                 // one re-prime per transition, not per tick
                if (!Build(_page, anchor)) return;
                _lastAction = PlacementAction.Place;
                Entries.Apply(EntryPoint.Lobby); // the new clone is already placed by Build
                return;
            }

            Transform space = _entry.Parent;
            if (space == null) return;
            Box live = NativeEntry.BoxIn(anchor.RectTrans, space);
            // One snapshot for both the decision below and the placement (lobby row: this parent branch only).
            NeighbourSnapshot snapshot = Capture(space);
            if (snapshot == null) return;
            PlacementAction action = Watch.Observe(live, snapshot.Signature(), _entry.Blocked, Time.unscaledTime);
            if (action == PlacementAction.None) return;

            if (action != _lastAction)
            {
                _lastAction = action;
                Plugin.LogInfo("lobby maintenance: " + action + " (anchor " + live + ", neighbours=" + snapshot.Count
                               + ", scope=" + snapshot.Scope + (_entry.Blocked ? ", was blocked" : string.Empty) + ")");
            }
            VerifyPosition();
            Place(_entry, anchor, snapshot);
            Entries.Apply(EntryPoint.Lobby);
        }

        private static Transform ParentOf(CM_PageLoadout page)
        {
            try
            {
                CM_Item anchor = AnchorOf(page);
                return anchor != null ? anchor.transform.parent : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The lobby row scan scope: the clone's parent branch (the deploy button's branch) only.</summary>
        private static NeighbourSnapshot Capture(Transform space)
        {
            if (space == null) return null;
            return NativeEntry.Capture(_entry, space, space, null, Entries.OwnNames);
        }

        /// <summary>
        /// Which of the two row buttons the entry belongs to right now. Visibility decides - a row that is drawn but
        /// greyed out (collider off) is still the row the player is looking at - and interactability only breaks a
        /// tie between two drawn buttons. With neither drawn the answer is none and the caller hides the entry.
        /// </summary>
        private static AnchorSlot PickAnchor(CM_PageLoadout page, out CM_Item anchor)
        {
            anchor = null;
            if (page == null) return AnchorSlot.None;
            CM_Item drop = ReadButton(page, true);
            CM_Item ready = ReadButton(page, false);
            AnchorSlot slot = EntryAnchor.Pick(StateOf(drop), StateOf(ready));
            if (slot == AnchorSlot.Primary) anchor = drop;
            else if (slot == AnchorSlot.Secondary) anchor = ready;
            return anchor == null ? AnchorSlot.None : slot;
        }

        /// <summary>The anchor, or null when no row is drawn (used for the parent question only).</summary>
        private static CM_Item AnchorOf(CM_PageLoadout page)
        {
            CM_Item anchor;
            return PickAnchor(page, out anchor) == AnchorSlot.None ? null : anchor;
        }

        private static CM_Item ReadButton(CM_PageLoadout page, bool deploy)
        {
            try
            {
                return deploy ? page.m_dropButton : page.m_readyButton;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce(deploy ? "lobby-drop-button" : "lobby-ready-button", error);
                return null;
            }
        }

        /// <summary>
        /// One button's state: <c>Visible</c> is "drawn" (active in the hierarchy plus the native visibility flag),
        /// <c>Interactable</c> is "hit-testable" (the native collider is on). The two are never conflated.
        /// </summary>
        private static AnchorCandidate StateOf(CM_Item item)
        {
            if (item == null) return AnchorCandidate.Missing;
            try
            {
                if (item.WasCollected) return AnchorCandidate.Missing;
                bool visible = item.gameObject.activeInHierarchy && item.IsVisible;
                BoxCollider2D hit = item.m_collider;
                bool interactable = hit == null || hit.enabled;
                return new AnchorCandidate(true, visible, interactable);
            }
            catch (Exception)
            {
                return AnchorCandidate.Missing;
            }
        }

        private static RectTransform PageRect()
        {
            try { return _page != null && !_page.WasCollected ? _page.GetComponent<RectTransform>() : null; }
            catch (Exception error)
            {
                Plugin.WarnOnce("lobby-page-rect", error);
                return null;
            }
        }

        private static bool Build(CM_PageLoadout page, CM_Item anchor)
        {
            string label = Plugin.ButtonLabel.Value;
            _entry = NativeEntry.Build(page, EntryPoint.Lobby, anchor, EntryName, label);
            if (_entry == null)
            {
                Plugin.LogInfoOnce("lobby-anchor-missing",
                    "the lobby row has no buildable deploy/ready button yet; the entry is retried on the next"
                    + " page event or pump tick");
                return false;
            }

            Place(_entry, anchor);
            _entry.ApplyVisibility(false); // the white list decides right after, never "visible by default"
            Plugin.LogInfo("lobby entry injected right of '" + SafeName(anchor) + "': id=" + _entry.Item.ID
                           + " at " + _entry.LocalBox() + " (label='" + label + "')");
            return true;
        }

        /// <summary>
        /// Right of the anchor on the same row, never on top of it (the deploy button keeps priority). The entry is
        /// the anchor's twin: same height, same width, the native gutter away, and every child (frame, arrow bar,
        /// caption, hold hint) stays where the native row puts it - see <see cref="NativeEntry.Adopt"/>.
        /// </summary>
        private static void Place(NativeEntry entry, CM_Item anchor, NeighbourSnapshot snapshot = null)
        {
            Transform space = entry.Parent;
            if (space == null)
            {
                entry.Blocked = true;
                entry.ApplyVisibility(false);
                Plugin.WarnOnce("lobby-space", new InvalidOperationException("the clone has no parent transform"));
                return;
            }

            Box anchorBox = NativeEntry.BoxIn(anchor.RectTrans, space);
            if (!anchorBox.IsUsable)
            {
                // No trustworthy rectangle: fail closed. Keeping the last drawn rectangle is what let the entry sit
                // on a row that no longer existed.
                entry.Blocked = true;
                entry.ApplyVisibility(false);
                Plugin.LogInfoOnce("lobby-not-yet", "the deploy button has no measurable rectangle yet; the entry is"
                                                   + " hidden and placed on the next page event or pump tick");
                return;
            }

            // The entry is the same size as the button it sits next to: the page's own row is the only source for
            // that size, and a caption auto-fitted into an invented width is exactly how the inner bar and the two
            // text lines ended up pushed to the right.
            float width = anchorBox.Width;
            NeighbourSnapshot current = snapshot ?? Capture(space);
            var neighbours = new List<Box>();
            if (current != null) neighbours.AddRange(current.Boxes);
            // The deploy/ready button is an obstacle as well, so a clamped placement can never cover the drop.
            neighbours.Add(anchorBox);

            // The gutter the page itself uses around this row/column, measured on the live buttons; the constant is
            // only the last resort for a row that has no sibling at all. Passing width + Gap here (as 1.0.1 did)
            // put the entry a whole button width away from the drop button.
            float gap = UiPlacement.NativeGutter(anchorBox, neighbours, UiPlacement.Gap);
            Box bounds = NativeEntry.BoxIn(PageRect(), space);
            SlotResult result = UiPlacement.TrySlotRight(anchorBox, width, gap, UiPlacement.RowPadding, neighbours,
                MaxSkippedColumns, bounds, out Box placed, out int skipped);

            if (result == SlotResult.Placed)
            {
                entry.Blocked = false;
                Adopt(entry, anchor, anchorBox, placed);
                Report(anchorBox, gap, placed, bounds, neighbours.Count - 1, skipped, false, result);
                return;
            }

            entry.Blocked = true;
            Report(anchorBox, gap, default, bounds, neighbours.Count - 1, skipped, true, result);
            entry.ApplyVisibility(false);
            Entries.Apply(EntryPoint.Lobby);
        }

        /// <summary>Moves the clone onto <paramref name="target"/> as an exact twin of the button it was cloned from.</summary>
        private static void Adopt(NativeEntry entry, CM_Item anchor, Box anchorBox, Box target)
        {
            var offset = new Vector3(target.Left - anchorBox.Left, target.Top - anchorBox.Top, 0f);
            if (entry.Adopt(anchor, offset, target)) return;
            // The anchor's own transform was unreadable: say so instead of silently leaving the clone on the
            // template's geometry (which is what the wrong size / offset looked like in game).
            entry.Blocked = true;
            entry.ApplyVisibility(false);
            Plugin.WarnOnce("lobby-adopt", new InvalidOperationException(
                "the deploy/ready button's own transform could not be read; the entry is hidden instead of keeping"
                + " the clone's own geometry"));
        }

        private static void Report(Box anchorBox, float gap, Box placed, Box bounds, int neighbours, int skipped,
            bool blocked, SlotResult result)
        {
            string message = "lobby slot: anchor " + anchorBox + " gap=" + gap.ToString("0.##") + " placed " + placed
                             + " result=" + result
                             + " neighbours=" + neighbours + " skipped=" + skipped
                             + " pageBounds=" + bounds
                             + " parent='" + SafeName(_entry != null ? _entry.Parent : null) + "'";
            if (_lastPlacement != message)
            {
                _lastPlacement = message;
                if (blocked) Plugin.LogWarning("[placement] " + message);
                else Plugin.LogInfo(message);
            }
            if (skipped > 0 && result == SlotResult.Placed)
            {
                Plugin.WarnOnce("lobby-slot-skipped",
                    new InvalidOperationException("the slot right of the deploy button is owned by another button;"
                                                  + " the entry moved past it: " + message));
            }
            if (blocked)
            {
                Plugin.WarnOnce("lobby-blocked",
                    new InvalidOperationException("no legal slot right of the deploy button: the entry stays hidden"
                                                  + " and unclickable and is retried on the next page event/layout"
                                                  + " change: " + message));
            }
        }

        /// <summary>Reports a row the page moved after we placed the clone.</summary>
        private static void VerifyPosition()
        {
            if (_entry == null || !_entry.Alive()) return;
            if (_entry.StillWhereAsked(out Box live)) return;
            Plugin.WarnOnce("lobby-drift",
                new InvalidOperationException("the page moved the entry after it was placed: asked "
                                              + _entry.Asked + " but it is at " + live
                                              + " (parent='" + SafeName(_entry.Parent) + "')"));
        }

        /// <summary>
        /// Hides the entry and takes it out of every input path (object inactive, collider off, cursor entry
        /// removed) for the case where there is nothing to place it against. The clone itself is kept, so the entry
        /// comes back as soon as a row is drawn again.
        /// </summary>
        private static void HideNow(string reason)
        {
            if (_entry == null || !_entry.Alive()) return;
            if (_entry.Blocked && !_entry.Visible) return;
            _entry.Blocked = true;
            _entry.ApplyVisibility(false);
            Entries.Apply(EntryPoint.Lobby);
            Plugin.WarnOnce(reason, new InvalidOperationException(
                "neither the deploy nor the ready button is displayed on the lobby row: the entry is hidden and"
                + " unclickable until one of them is shown again"));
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
                return "deploy";
            }
        }

        private static string SafeName(Transform transform)
        {
            try { return transform == null ? "<none>" : transform.name; }
            catch (Exception) { return "<unreadable>"; }
        }

        internal static void Detach()
        {
            if (_entry == null) return;
            _entry.Destroy();
            _entry = null;
            _lastPlacement = null;
        }

        internal static void Relayout(CM_PageLoadout page)
        {
            // A resolution change rebuilds the row geometry; reconcile against the new anchor rect.
            if (page == null || !ReferenceEquals(page, _page)) return;
            Maintain();
        }
    }
}
