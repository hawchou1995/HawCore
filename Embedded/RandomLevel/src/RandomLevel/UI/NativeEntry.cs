using System;
using System.Collections.Generic;
using CellMenu;
using Il2CppInterop.Runtime;
using RandomLevel.Core;
using UnityEngine;
using UnityEngine.Events;

namespace HawChow.RandomLevel
{
    /// <summary>
    /// One injected native button: a clone of one of the page's own CM_Item buttons, re-labelled, stripped of the
    /// template's serialized callbacks and given exactly one press callback of our own. Visibility is applied by
    /// deactivating the GameObject (no renderer, no raycast), switching the native collider off and removing the
    /// entry from the page's own cursor table - so a hidden entry cannot be clicked by any input path.
    ///
    /// Geometry: every rectangle (anchor, foreign button, our clone, the page edge) is built from its four corners
    /// transformed into the parent space the clone lives in (<see cref="BoxIn"/>). Nothing is derived from
    /// <c>localPosition</c> plus an assumed centred pivot, so a non-centred pivot, a scaled row or an anchor that
    /// sits in a different parent cannot shift the numbers.
    /// </summary>
    internal sealed class NativeEntry
    {
        internal EntryPoint Point;
        internal string Name;
        internal CM_PageBase Page;
        internal CM_Item Item;
        internal RectTransform Rect;
        internal BoxCollider2D Hit;
        internal Transform Parent;
        /// <summary>Native pointer of <see cref="Parent"/>. Interop wrappers are new objects on every access, so
        /// the parent is compared by pointer, never with ReferenceEquals.</summary>
        internal IntPtr ParentPointer;
        internal Il2CppSystem.Action<int> PressDelegate;
        internal bool Bound;
        internal bool Visible;
        /// <summary>True when the last placement found no legal slot: the entry must stay hidden until one exists.</summary>
        internal bool Blocked;
        internal bool HaveAsked;
        internal Box Asked;
        /// <summary>Native pointer of the button this clone was built from (drop vs ready, copy-id button).</summary>
        internal IntPtr AnchorPointer;
        /// <summary>Prefab name of that button (<c>CM_TimedExpeditionButton(Clone)</c>): a different name means a
        /// different template, and its cloned children may not match the new button at all.</summary>
        internal string TemplateName = string.Empty;
        /// <summary>
        /// The short reason currently shown instead of the label, with its deadline. The expiry/label decision is
        /// pure (<see cref="RandomLevel.Core.EntryFeedback"/>); this entry only writes the resulting text.
        /// </summary>
        internal FeedbackState Feedback;
        /// <summary>The text this entry last wrote into the button's caption (null: nothing written yet).</summary>
        internal string AppliedText;
        /// <summary>Index of the caption this entry writes, or -1 while it is unknown (learned from <c>GetTexts</c>).</summary>
        internal int CaptionIndex = -1;
        /// <summary>Verified write attempts spent on a caption text that has not landed yet.</summary>
        private int _captionAttempts;
        /// <summary>Time.unscaledTime before which a failed caption write is not retried (bounded backoff).</summary>
        private float _captionRetryAt;
        /// <summary>The text the current attempt/backoff belongs to; a new text resets both.</summary>
        private string _captionText;
        /// <summary>True once <see cref="ApplyVisibility"/> really ran, so a repeated identical request is a no-op.</summary>
        private bool _visibilityApplied;

        /// <summary>
        /// Clones <paramref name="anchor"/> into its own parent through the page's GUI layer. Returns null (and
        /// leaves nothing behind) when the page or the anchor is not ready yet.
        /// </summary>
        internal static NativeEntry Build(CM_PageBase page, EntryPoint point, CM_Item anchor, string name,
            string label)
        {
            if (page == null || anchor == null) return null;
            MainMenuGuiLayer layer = null;
            Transform parent = null;
            try
            {
                layer = page.m_guiLayer;
                parent = anchor.transform.parent;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("entry-anchor", error);
                return null;
            }
            if (layer == null || parent == null) return null;

            CM_Item item = null;
            try
            {
                // Remove copies a previous injection (our own rebuild, or a stale object after a scene rebuild)
                // left in this parent, so the idempotency check has something trustworthy to look at.
                RemoveStaleCopies(page, parent, name);

                RectTransformComp comp = layer.AddRectComp(anchor.gameObject, GuiAnchor.MidLeft, Vector2.zero, parent);
                item = comp == null ? null : comp.TryCast<CM_Item>();
                if (item == null)
                {
                    Plugin.WarnOnce("entry-clone", new InvalidOperationException("clone is not a CM_Item"));
                    return null;
                }

                item.gameObject.name = name;
                item.ID = CM_PageBase.NextCellItemID();
                // The template's serialized listeners belong to the game's own button; this clone owns none.
                item.m_onBtnPress = new UnityEvent();
                item.OnBtnPressCallback = null;
                item.OnBtnHoverChanged = null;
                item.m_showOnHover = null;
                item.m_alphaSpriteOnHover = false;
                item.m_alphaTextOnHover = false;
                item.m_clickBlink = false;
                // The caption is written after the entry exists, so it goes through the same verified writer the
                // flash/expiry path uses (one place that knows which TMP child is the caption).

                RectTransform rect = item.RectTrans;
                if (rect == null) throw new InvalidOperationException("clone has no RectTransform");
                // A sane starting state only: the real geometry (anchors, pivot, size, scale) is adopted from the
                // anchor button in Adopt(), so the clone renders exactly like the native row it came from.
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
                rect.localRotation = Quaternion.identity;

                BoxCollider2D hit = item.GetComponent<BoxCollider2D>();
                if (hit == null) hit = item.gameObject.AddComponent<BoxCollider2D>();
                foreach (Collider2D collider in item.GetComponentsInChildren<Collider2D>(true))
                {
                    if (collider != null) collider.enabled = ReferenceEquals(collider, hit);
                }
                hit.offset = Vector2.zero;
                hit.autoTiling = false;
                item.m_collider = hit;

                var entry = new NativeEntry
                {
                    Point = point,
                    Name = name,
                    Page = page,
                    Item = item,
                    Rect = rect,
                    Hit = hit,
                    Parent = parent,
                    ParentPointer = SafePointer(parent),
                    AnchorPointer = SafeItemPointer(anchor),
                    TemplateName = SafeObjectName(anchor),
                };

                // One listener, bound once. Re-showing a hidden entry never binds a second one.
                entry.PressDelegate = DelegateSupport.ConvertDelegate<Il2CppSystem.Action<int>>(
                    (Action<int>)(_ => entry.InvokePress()));
                item.SetOnBtnPressCallback(entry.PressDelegate);
                entry.Bound = true;
                entry.WriteCaption(label);
                item.SetButtonEnabled(true);
                return entry;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("entry-build", error);
                if (item != null) DestroyObject(item);
                return null;
            }
        }

        /// <summary>Native pointer of a transform, or zero when it cannot be read.</summary>
        internal static IntPtr SafePointer(Transform transform)
        {
            try { return transform == null ? IntPtr.Zero : transform.Pointer; }
            catch (Exception) { return IntPtr.Zero; }
        }


        /// <summary>Native pointer of a button (<see cref="CM_Item"/>) - the identity every comparison uses.</summary>
        internal static IntPtr SafeItemPointer(CM_Item item)
        {
            try { return item == null || item.WasCollected ? IntPtr.Zero : item.Pointer; }
            catch (Exception) { return IntPtr.Zero; }
        }

        /// <summary>
        /// True when this clone was built from exactly that button <b>instance</b>. Same prefab name is not enough:
        /// the children and the scale were copied from the instance the clone was created from.
        /// </summary>
        internal bool IsAnchor(CM_Item anchor)
        {
            IntPtr pointer = SafeItemPointer(anchor);
            return pointer != IntPtr.Zero && pointer == AnchorPointer;
        }
        /// <summary>Prefab name of a button (<c>CM_TimedExpeditionButton(Clone)</c>), or empty; used for logging only.</summary>
        internal static string SafeObjectName(CM_Item item)
        {
            try
            {
                if (item == null || item.gameObject == null) return string.Empty;
                string name = item.gameObject.name;
                return name ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>True when <paramref name="other"/> is the same native transform as <see cref="Parent"/>.</summary>
        internal bool IsSameParent(Transform other)
        {
            IntPtr pointer = SafePointer(other);
            if (pointer == IntPtr.Zero) return Parent == null;
            return pointer == ParentPointer;
        }

        private void InvokePress()
        {
            try
            {
                Entries.OnPress(Point, this);
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("entry-press", error);
            }
        }

        /// <summary>
        /// Tight axis-aligned rectangle of <paramref name="target"/>, expressed in <paramref name="space"/>.
        /// Built from the four corners of the target's rect mapped through the transform hierarchy, which is the
        /// only way to stay correct for a non-centred pivot, a scaled row, or two different parents.
        /// </summary>
        internal static Box BoxIn(RectTransform target, Transform space)
        {
            if (target == null || space == null) return default;
            try
            {
                Rect area = target.rect;
                Vector3 a = space.InverseTransformPoint(target.TransformPoint(new Vector3(area.xMin, area.yMin, 0f)));
                Vector3 b = space.InverseTransformPoint(target.TransformPoint(new Vector3(area.xMax, area.yMin, 0f)));
                Vector3 c = space.InverseTransformPoint(target.TransformPoint(new Vector3(area.xMax, area.yMax, 0f)));
                Vector3 d = space.InverseTransformPoint(target.TransformPoint(new Vector3(area.xMin, area.yMax, 0f)));
                return UiPlacement.FromCorners(
                    new Point(a.x, a.y), new Point(b.x, b.y), new Point(c.x, c.y), new Point(d.x, d.y));
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("entry-box-in", error);
                return default;
            }
        }

        /// <summary>Our own rectangle, in our parent's space (this is the space every placement number is in).</summary>
        internal Box LocalBox()
        {
            if (Rect == null) return default;
            Box box = BoxIn(Rect, Parent);
            if (box.IsUsable) return box;
            // Fallback for a clone whose parent wrapper is already gone: the centred-pivot shortcut is exact there.
            Vector2 size = Rect.rect.size;
            Vector3 at = Rect.localPosition;
            return new Box(at.x - size.x * 0.5f, at.y - size.y * 0.5f, at.x + size.x * 0.5f, at.y + size.y * 0.5f);
        }

        /// <summary>Hard cap so the throttled occupancy snapshot stays a small-page operation.</summary>
        private const int NeighbourCap = 512;

        /// <summary>
        /// The scan scope of one page: the clone's own parent branch (the clone is built into
        /// <c>anchor.transform.parent</c>, so this is the anchor's branch as well) plus, when it is a different
        /// subtree, the page's own moving-content holder - the container the game and the other mods create their
        /// buttons in. Two small subtrees, never the scene, and the same pair is used by the occupancy snapshot and
        /// by the placement because both are fed from one <see cref="Capture"/> call.
        /// </summary>
        internal static ScanScope ScopeFor(Transform cloneParent, Transform pageHolder)
        {
            return new ScanScope(SafePointer(cloneParent).ToInt64(), SafePointer(pageHolder).ToInt64());
        }

        /// <summary>
        /// One occupancy snapshot over <paramref name="scope"/>, expressed in the clone's parent space
        /// (<paramref name="space"/>). A button reachable through both subtrees is collected once, keyed by native
        /// pointer; our own clones (current and pending delete) and anything under a hidden page chain are skipped.
        /// Both the "do I need to re-place?" decision and the placement read this single snapshot, so they cannot
        /// disagree about which buttons exist.
        /// </summary>
        internal static NeighbourSnapshot Capture(NativeEntry self, Transform space, Transform primary,
            Transform secondary, IReadOnlyList<string> ownNames)
        {
            var scope = ScopeFor(primary, secondary);
            var snapshot = new NeighbourSnapshot(scope);
            IntPtr selfPointer = IntPtr.Zero;
            try { if (self != null && self.Item != null) selfPointer = self.Item.Pointer; }
            catch (Exception) { }

            Collect(space, primary, ownNames, snapshot, selfPointer);
            if (SafePointer(secondary) != IntPtr.Zero && SafePointer(secondary) != SafePointer(primary))
                Collect(space, secondary, ownNames, snapshot, selfPointer);
            return snapshot;
        }

        private static void Collect(Transform space, Transform root, IReadOnlyList<string> ownNames,
            NeighbourSnapshot snapshot, IntPtr selfPointer)
        {
            if (root == null || space == null) return;
            try
            {
                foreach (CM_Item other in root.GetComponentsInChildren<CM_Item>(false))
                {
                    if (snapshot.Count >= NeighbourCap) return;
                    if (other == null || other.WasCollected) continue;
                    if (selfPointer != IntPtr.Zero && other.Pointer == selfPointer) continue;
                    if (IsOwnName(other, ownNames)) continue;
                    if (!other.gameObject.activeInHierarchy) continue;
                    Box box = BoxIn(other.RectTrans, space);
                    if (!box.IsUsable) continue;
                    snapshot.Add(other.Pointer.ToInt64(), box);
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("entry-neighbour-capture", error);
            }
        }

        private static bool IsOwnName(CM_Item item, IReadOnlyList<string> ownNames)
        {
            if (ownNames == null) return false;
            try
            {
                string name = item.gameObject.name;
                for (int i = 0; i < ownNames.Count; i++)
                {
                    if (ownNames[i] != null && ownNames[i] == name) return true;
                }
            }
            catch (Exception) { }
            return false;
        }

        /// <summary>
        /// Makes the clone an exact geometric twin of <paramref name="anchor"/> - the anchor's own anchors, pivot,
        /// size and scale - and then moves it by <paramref name="offset"/> expressed in the clone's parent space.
        ///
        /// Copying the anchor's transform instead of setting a measured size is what keeps the cloned children in
        /// the native relative position: the frame, the arrow/grey bar, the caption and the hold hint are anchored
        /// to the template's rectangle, so a clone sized (or scaled) differently from the native row pushes all of
        /// them sideways - the "arrow bar and both text lines shifted right" defect. It also keeps the hit box the
        /// same size as the native row's, so the clickable area matches what is drawn.
        /// </summary>
        /// <returns>True when the geometry was adopted; the caller then treats <paramref name="target"/> as asked.</returns>
        internal bool Adopt(CM_Item anchor, Vector3 offset, Box target)
        {
            if (Rect == null || Parent == null || anchor == null) return false;
            RectTransform source = null;
            try { source = anchor.RectTrans; }
            catch (Exception error) { Plugin.WarnOnce("entry-adopt-source", error); }
            if (source == null) return false;

            try
            {
                Vector2 anchorMin = source.anchorMin;
                Vector2 anchorMax = source.anchorMax;
                Vector2 pivot = source.pivot;
                Vector2 size = source.sizeDelta;
                Vector3 scale = source.localScale;
                Quaternion rotation = source.localRotation;
                Vector3 at = source.position;

                Rect.anchorMin = anchorMin;
                Rect.anchorMax = anchorMax;
                Rect.pivot = pivot;
                Rect.sizeDelta = size;
                Rect.localScale = scale;
                Rect.localRotation = rotation;

                // The offset is in the parent's units, so it has to travel through the parent's transform: both
                // objects share that parent, which makes the delta exact for any pivot, anchor and scale.
                Vector3 shift = Parent.TransformVector(offset);
                Rect.position = new Vector3(at.x + shift.x, at.y + shift.y, at.z);

                // The hit box is the button's own: mirror the *native* collider (size and offset) instead of
                // assuming a centred pivot at the rect's origin - a template with an off-centre pivot or a
                // collider offset would otherwise get a hit area that does not match what is drawn. When the
                // anchor's collider sits on another object (or cannot be read), fall back to the clone's own
                // rect including its non-zero centre.
                if (Hit != null)
                {
                    BoxCollider2D sourceHit = null;
                    try { sourceHit = anchor.m_collider; }
                    catch (Exception error) { Plugin.WarnOnce("entry-adopt-collider", error); }

                    bool sameObject = false;
                    try
                    {
                        sameObject = sourceHit != null && sourceHit.gameObject != null &&
                                     SafePointer(sourceHit.transform) == SafePointer(anchor.transform);
                    }
                    catch (Exception) { sameObject = false; }

                    if (sameObject)
                    {
                        Hit.size = sourceHit.size;
                        Hit.offset = sourceHit.offset;
                    }
                    else
                    {
                        Rect area = Rect.rect;
                        Hit.size = area.size;
                        Hit.offset = area.center;
                    }
                }

                Asked = target;
                HaveAsked = true;
                return true;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("entry-adopt", error);
                return false;
            }
        }

        /// <summary>
        /// True while the clone still sits where <see cref="Adopt"/> put it. The page - or a layout group a
        /// neighbouring mod added to the container - can move a clone after it was placed; that silent drift is
        /// reported instead of being trusted.
        /// </summary>
        internal bool StillWhereAsked(out Box live)
        {
            live = default;
            if (Rect == null || !HaveAsked) return true;
            live = LocalBox();
            return live.Near(Asked, 0.5f);
        }

        /// <summary>Re-labels the live clone (used when the cfg label changes while the page is open).</summary>
        internal void SetLabel(string label)
        {
            if (Item == null) return;
            // While a reason is showing the reason stays: the new label is what the expiry writes back.
            if (Feedback.Active) return;
            WriteCaption(label);
        }

        /// <summary>
        /// Shows a short reason on the button itself for <paramref name="seconds"/> instead of changing the game.
        /// A refused press (a guest lobby, nothing playable loaded, a change still being confirmed) used to look
        /// exactly like a dead button; this is the visible answer, and it restores the configured label on its own
        /// (<see cref="TickFeedback"/>).
        /// </summary>
        internal void Flash(string text, float seconds = EntryFeedback.DefaultSeconds)
        {
            if (Item == null || string.IsNullOrEmpty(text)) return;
            try
            {
                Feedback = EntryFeedback.Start(text, Now(), seconds);
                // A new flash gets its own attempts: a caption text that used up its retries before is tried again.
                ResetCaptionRetry();
                WriteCaption(text);
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("entry-feedback", error);
            }
        }

        /// <summary>
        /// Puts the caption back once a flash expired. Runs from the main-thread pump, i.e. from every frame - not
        /// from a page's Update - and writes only when the text really differs, so a live flash is never cut short
        /// and an unchanged caption is never rewritten.
        /// </summary>
        internal void TickFeedback()
        {
            float now = Now();
            string wanted = EntryFeedback.Resolve(Feedback, now, Plugin.ButtonLabel.Value);
            bool expired = Feedback.Active && EntryFeedback.Expired(Feedback, now);
            if (expired) Feedback = default;
            if (Item == null) return;

            // The caption is compared with what it SHOULD read, never with what this entry thinks it wrote: a flash (or
            // anything else) may have left the real text somewhere else, and a stale AppliedText must not hide that.
            bool showsWanted = CaptionReads(wanted);
            if (!showsWanted && AppliedText != null &&
                !string.Equals(AppliedText, wanted, StringComparison.Ordinal))
            {
                AppliedText = null;          // the button does not show what was believed: dirty again
            }
            if (!showsWanted || EntryFeedback.NeedsWrite(AppliedText, wanted)) WriteCaption(wanted);
        }

        /// <summary>
        /// True while the identified caption really reads <paramref name="text"/>. False when it reads something else
        /// <b>and</b> when it cannot be read at all: an unreadable caption is never assumed to be correct.
        /// </summary>
        private bool CaptionReads(string text)
        {
            if (text == null) return false;
            if (CaptionIndex < 0) return false;
            string now = ReadTextAt(Item, CaptionIndex);
            if (now == null) return false;
            return string.Equals(now, text, StringComparison.Ordinal);
        }

        /// <summary>
        /// One verified caption writer. <c>CM_Item.SetText</c> is the native route; the text it actually leaves on the
        /// button is read back through <c>GetTexts</c>. The caption child is identified as <b>the one the setter really
        /// changed</b> - never "any child that happens to read the wanted text" - and when the setter does not reach
        /// it, that same identified index is written directly. Only that child is touched, so the template's hold hint
        /// keeps its own text.
        ///
        /// The result is <b>reported</b>: a write that could not be verified leaves <see cref="AppliedText"/> behind, so
        /// the next tick still sees a difference and retries it (bounded by
        /// <see cref="EntryFeedback.MaxCaptionAttempts"/> with a growing backoff). Advancing it on an unverified write
        /// is exactly how the button used to stay stuck on an old caption for good.
        /// </summary>
        internal void WriteCaption(string text)
        {
            if (Item == null) return;
            string wanted = text ?? string.Empty;

            // A different text is a fresh attempt: the backoff and the attempt count belong to one text only, so a new
            // wanted value is never delayed by the failures of the previous one.
            if (!string.Equals(_captionText, wanted, StringComparison.Ordinal))
            {
                _captionText = wanted;
                ResetCaptionRetry();
            }

            float now = Now();
            if (_captionRetryAt > now) return;       // short backoff, then a steady low-frequency retry (never silence)

            try
            {
                CaptionWrite result = ApplyLabel(Item, wanted, ref CaptionIndex);
                bool verified = result == CaptionWrite.Verified;
                AppliedText = EntryFeedback.AdvanceApplied(AppliedText, wanted, verified);
                if (verified)
                {
                    ResetCaptionRetry();
                    return;
                }

                _captionAttempts++;
                _captionRetryAt = EntryFeedback.CaptionRetryAt(_captionAttempts, now);
                Plugin.LogInfoOnce("caption-write-" + SafeItemPointer(Item).ToInt64().ToString("X"),
                    "the caption write is not verified ('" + wanted + "', result=" + result + ", caption index "
                    + CaptionIndex + ", attempt " + _captionAttempts + "): AppliedText stays '"
                    + (AppliedText ?? "<none>") + "', so it is retried ("
                    + (_captionAttempts <= EntryFeedback.MaxCaptionAttempts ? "0.25..1 s" : EntryFeedback.IdleRetrySeconds + " s")
                    + " apart, indefinitely); no other TextMeshPro child is written");
            }
            catch (Exception error)
            {
                // A throwing write is not an applied write: the caption stays dirty and is retried, slowly if needed.
                _captionAttempts++;
                _captionRetryAt = EntryFeedback.CaptionRetryAt(_captionAttempts, Now());
                Plugin.WarnOnce("entry-label", error);
            }
        }

        /// <summary>A new flash starts its own attempts; a caption stuck in the slow lane gets a normal try again.</summary>
        private void ResetCaptionRetry()
        {
            _captionAttempts = 0;
            _captionRetryAt = 0f;
        }

        private static float Now()
        {
            try { return Time.unscaledTime; }
            catch (Exception) { return 0f; }
        }

        /// <summary>What one caption write actually achieved.</summary>
        private enum CaptionWrite
        {
            /// <summary>The caption really reads the wanted text (read back from the button).</summary>
            Verified,
            /// <summary>The setter did not reach a readable caption (or the texts cannot be read at all): not applied.</summary>
            Failed,
        }

        private static CaptionWrite ApplyLabel(CM_Item item, string label, ref int captionIndex)
        {
            if (item == null) return CaptionWrite.Failed;
            string wanted = label ?? string.Empty;
            string[] before = SnapshotTexts(item);
            if (before == null)
            {
                // The button's texts cannot be read at all: the setter is issued but nothing can be verified, so this is
                // a failure like any other - the caption stays dirty and is retried (slowly), never counted as applied.
                try { item.SetText(wanted); } catch (Exception error) { Plugin.WarnOnce("caption-set", error); }
                return CaptionWrite.Failed;
            }

            // The item's own text root is the native statement of which child is its caption; when it says nothing the
            // setter's own single change is the only evidence allowed to bind a slot (never "any changed child").
            int expected = captionIndex >= 0 ? captionIndex : RootCaptionIndex(item);

            item.SetText(wanted);
            int changed;
            int changedCount;
            CountChangedTo(item, before, wanted, out changed, out changedCount);
            if (changedCount == 1 && (expected < 0 || changed == expected))
            {
                captionIndex = changed;
                return CaptionWrite.Verified;
            }
            if (captionIndex >= 0 && Matches(item, captionIndex, wanted))
            {
                return CaptionWrite.Verified;     // the identified caption already reads it
            }
            if (changedCount > 1 && expected < 0)
            {
                Plugin.LogInfoOnce("caption-ambiguous-" + SafeItemPointer(item).ToInt64().ToString("X"),
                    "the native setter changed " + changedCount + " text children at once and the item exposes no text"
                    + " root: no caption slot is bound blindly and the write is not counted ('" + wanted + "')");
                return CaptionWrite.Failed;
            }
            if (expected < 0) return CaptionWrite.Failed;

            item.SetText(wanted, expected);
            if (Matches(item, expected, wanted))
            {
                captionIndex = expected;
                return CaptionWrite.Verified;
            }
            if (WriteTextAt(item, expected, wanted) && Matches(item, expected, wanted))
            {
                captionIndex = expected;
                return CaptionWrite.Verified;
            }
            return CaptionWrite.Failed;
        }

        /// <summary>
        /// The caption slot the item's own text root (<c>m_textMeshRoot</c>) points at, or -1 when the item does not say.
        /// This is native metadata, not a guess: the TMP under that root is matched against <c>GetTexts()</c> by pointer.
        /// </summary>
        private static int RootCaptionIndex(CM_Item item)
        {
            try
            {
                if (!item.m_hasTextMeshRoot) return -1;
                Transform root = item.m_textMeshRoot;
                if (root == null) return -1;
                TMPro.TextMeshPro own = root.GetComponent<TMPro.TextMeshPro>();
                if (own == null) return -1;
                var texts = item.GetTexts();
                if (texts == null) return -1;
                IntPtr pointer = own.Pointer;
                for (int i = 0; i < texts.Length; i++)
                {
                    if (texts[i] == null) continue;
                    if (texts[i].Pointer == pointer) return i;
                }
            }
            catch (Exception)
            {
            }
            return -1;
        }

        /// <summary>Every text child as it reads right now, or null when they cannot be read at all.</summary>
        private static string[] SnapshotTexts(CM_Item item)
        {
            try
            {
                var texts = item.GetTexts();
                if (texts == null || texts.Length == 0) return null;
                var snapshot = new string[texts.Length];
                for (int i = 0; i < texts.Length; i++)
                {
                    snapshot[i] = texts[i] == null ? null : texts[i].text;
                }
                return snapshot;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// The child (or children) the setter really wrote: changed since <paramref name="before"/> and now reading
        /// <paramref name="wanted"/>. <paramref name="index"/> is the first such child (-1 when none); the count says
        /// whether the setter's target is unambiguous.
        /// </summary>
        private static void CountChangedTo(CM_Item item, string[] before, string wanted,
            out int index, out int count)
        {
            index = -1;
            count = 0;
            try
            {
                var texts = item.GetTexts();
                if (texts == null) return;
                int limit = Math.Min(texts.Length, before.Length);
                for (int i = 0; i < limit; i++)
                {
                    if (texts[i] == null) continue;
                    if (!string.Equals(texts[i].text, wanted, StringComparison.Ordinal)) continue;
                    if (string.Equals(before[i], wanted, StringComparison.Ordinal)) continue;   // it already read that
                    if (index < 0) index = i;
                    count++;
                }
            }
            catch (Exception)
            {
            }
        }

        private static string ReadTextAt(CM_Item item, int index)
        {
            try
            {
                var texts = item.GetTexts();
                if (texts == null || index < 0 || index >= texts.Length) return null;
                var text = texts[index];
                return text == null ? null : text.text;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool Matches(CM_Item item, int index, string wanted)
        {
            return string.Equals(ReadTextAt(item, index), wanted, StringComparison.Ordinal);
        }

        /// <summary>Last resort: write the already-identified caption child itself. True when the write did not throw.</summary>
        private static bool WriteTextAt(CM_Item item, int index, string wanted)
        {
            try
            {
                var texts = item.GetTexts();
                if (texts == null || index < 0 || index >= texts.Length) return false;
                var text = texts[index];
                if (text == null) return false;
                text.text = wanted;
                return true;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("caption-direct", error);
                return false;
            }
        }

        /// <summary>
        /// Visible + clickable, or neither. Hiding deactivates the object, switches the collider off and removes
        /// the entry from the page cursor table; showing adds it back (pointer-deduplicated) in the same call.
        /// A blocked entry (no legal slot) ignores "show" and stays hidden.
        ///
        /// A request that matches what is already applied returns immediately: without that, every maintenance tick
        /// that re-placed a hidden entry rebuilt the page's cursor table twice (the repeated <c>cursor entry
        /// released ... kept=</c> lines in the Survival log) for no visible change.
        /// </summary>
        internal void ApplyVisibility(bool visible)
        {
            if (Item == null) return;
            if (_visibilityApplied && Visible == visible) return;
            _visibilityApplied = true;
            Visible = visible;
            try
            {
                if (Item.gameObject.activeSelf != visible) Item.gameObject.SetActive(visible);
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("entry-active", error);
            }
            try
            {
                if (Hit != null) Hit.enabled = visible;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("entry-collider", error);
            }
            try
            {
                Item.SetButtonEnabled(visible);
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("entry-enabled", error);
            }

            try
            {
                if (visible) CursorRegistry.EnsureRegistered(Page, this);
                else CursorRegistry.Unregister(Page, Item.Pointer);
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("entry-cursor", error);
            }
        }

        internal bool Alive()
        {
            try
            {
                return Item != null && !Item.WasCollected && Item.gameObject != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal void Destroy()
        {
            CM_Item item = Item;
            CM_PageBase page = Page;
            IntPtr pointer = IntPtr.Zero;
            Transform clone = null;
            try
            {
                if (item != null)
                {
                    pointer = item.Pointer;
                    clone = item.transform;
                }
            }
            catch (Exception) { }

            Item = null;
            Rect = null;
            Hit = null;
            Page = null;
            Parent = null;
            Bound = false;
            AnchorPointer = IntPtr.Zero;
            TemplateName = string.Empty;
            Blocked = false;
            HaveAsked = false;
            ParentPointer = IntPtr.Zero;
            PressDelegate = null;
            try
            {
                if (item != null)
                {
                    item.OnBtnPressCallback = null;
                    item.OnBtnHoverChanged = null;
                }
            }
            catch (Exception error) { Plugin.WarnOnce("entry-unbind", error); }
            RetireClone(page, clone, pointer);
        }

        internal static void RetireClone(CM_PageBase page, Transform clone, IntPtr pointer)
        {
            if (clone != null)
            {
                try
                {
                    clone.gameObject.SetActive(false);
                    // Destroy is deferred. Detach now so another native cursor scan cannot find the old clone.
                    clone.SetParent(null, false);
                }
                catch (Exception error) { Plugin.WarnOnce("entry-detach", error); }
            }
            CursorRegistry.Unregister(page, pointer);
            try { if (clone != null) UnityEngine.Object.Destroy(clone.gameObject); }
            catch (Exception error) { Plugin.WarnOnce("entry-destroy", error); }
        }

        private static void DestroyObject(CM_Item item)
        {
            if (item == null) return;
            try
            {
                item.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(item.gameObject);
            }
            catch (Exception)
            {
            }
        }

        private static void RemoveStaleCopies(CM_PageBase page, Transform parent, string name)
        {
            try
            {
                var children = new List<Transform>(parent.childCount);
                for (int i = 0; i < parent.childCount; i++)
                {
                    Transform child = parent.GetChild(i);
                    if (child != null && child.name == name) children.Add(child);
                }
                foreach (Transform child in children)
                {
                    IntPtr pointer = IntPtr.Zero;
                    Box was = default;
                    try
                    {
                        var stale = child.GetComponent<CM_Item>();
                        if (stale != null)
                        {
                            pointer = stale.Pointer;
                            was = BoxIn(stale.RectTrans, parent);
                        }
                    }
                    catch (Exception) { }
                    Plugin.LogInfo("removing a stale injected entry: " + name + " at " + was);
                    RetireClone(page, child, pointer);
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("entry-stale", error);
            }
        }
    }
}
