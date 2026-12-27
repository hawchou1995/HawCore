using System.Diagnostics;
using System.Globalization;
using System.Text;
using Gear;
using HawChow.EquipmentTimers.Diagnostics;
using HawChow.EquipmentTimers.Timers;
using Player;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HawChow.EquipmentTimers.Ui;

// One row of the HUD overlay: a TextMeshPro that lives next to one native equipment name.
// Rows are created only for slots the native HUD already shows, so there is never a second label
// for the same slot.
//
// The label instance is STABLE. The native slot alternates its name object between two siblings
// ("Archetype Name" / "Archetype Name (1)") on many frames; 1.0.2 destroyed and rebuilt the label on
// every flip, which both burned the bounded log budget and kept TextMeshPro from ever generating a
// glyph mesh. The label is now moved (rebind) instead of recreated, and the anchor is chosen through
// the sticky AnchorLatch so a single frame of flicker cannot steal it.
//
// Every native touch is guarded and every guard path clears the cached references: a destroyed
// Unity object can turn any getter into an exception, and a row that keeps a dead reference would
// never recover (and could throw again from a Harmony postfix path).
internal sealed class TimerSlotRow
{
    private const string LabelObjectName = "EquipmentTimersLabel";

    // A TMP that still has no geometry after this many forced updates will not get one; stop asking so
    // the frame pump stays quiet instead of rebuilding the mesh forever.
    private const int MeshRetryLimit = 3;

    // Full font/material/shader comparison cadence (frames). Right after a create/rebind the comparison
    // runs immediately; afterwards this keeps a native font/material swap visible within ~0.25 s.
    private const int SurfaceCompareInterval = 15;

    // The label must never look smaller than the native equipment name. The fit measures the on-screen
    // glyph height (textBounds.size.y * lossyScale.y) on both sides; these tolerances keep a sub-pixel
    // difference from rewriting the font size every frame.
    private const float FontScaleEpsilon = 0.001f;
    private const float FontSizeEpsilon = 0.01f;

    // Guard rail: a broken measurement can never blow the label up past this multiple of the native
    // size. The pure ratio itself already returns 1 for every unusable input.
    private const float MaxFontScale = 8f;

    // Below this, a textBounds height is an empty mesh rather than a measurement.
    private const float MinGlyphHeight = 0.0001f;

    private readonly AnchorLatch _latch = new AnchorLatch();

    // Bounded grace clocks (see SlotGrace): started by the first failed item / anchor read and cleared the
    // moment the row is healthy again, so a transient miss cannot blank or freeze a label.
    private float _itemLostSince = float.NaN;
    private float _anchorLostSince = float.NaN;

    // Delayed visible-sample state: armed when the row first becomes valid on screen, reported one frame
    // later, at most once per label.
    private bool _visibleSampleArmed;
    private float _shownAt = float.NegativeInfinity;
    private int _invalidMeshReports;
    private string _pendingInvalidNote;

    private RectTransform _anchorRect;
    private RectTransform _labelRect;
    private string _text;
    private TimerRowTone _tone = TimerRowTone.Neutral;
    private bool _dirtyColor = true;
    private float? _paintedReserveRatio;
    private float _paintedReloadAlpha = 1f;
    private int _meshRetries = MeshRetryLimit;
    private bool _surfaceDirty = true;
    private int _surfaceTicks;

    // One-shot cost split for the frame this row first appeared, printed on its single visible-sample
    // line: which Unity frame the real label creation happened on, what creating the label's own TMP
    // cost, and what its first glyph mesh cost. Negative means "not measured (yet)"; all three are
    // cleared whenever the label is destroyed, so a rebuilt label measures itself again. Diagnostics only.
    private long _createTicks = -1L;
    private long _firstMeshTicks = -1L;
    private int _createFrame = -1;

    // Font fit state: the multiplier applied on top of anchor.fontSize (never < 1, never shrinking the
    // label below the native name) plus the two glyph heights the visible sample reports.
    private float _fontScale = 1f;
    private float _fontSize;
    private float _nativeGlyphHeight;
    private float _labelGlyphHeight;

    public TimerSlotRow(InventorySlot slot)
    {
        Slot = slot;
    }

    public InventorySlot Slot { get; }

    public PUI_InventoryItem UiItem { get; set; }

    public ItemEquippable Item { get; set; }

    public TimerKind Kind { get; set; }

    public TimerTracker Tracker { get; set; }

    public ReloadClock Clock { get; set; }
    public bool ScannerLogActive { get; set; }
    // Diagnostics only: the last left-value log key and how many band lines this row already printed.
    internal int ReloadLogKey = int.MinValue;
    internal int ReloadLogCount;

    public TextMeshPro Anchor { get; private set; }

    public TextMeshPro Label { get; private set; }

    // Diagnostics only: set once the row has actually drawn a value next to a resolved native name.
    public bool SampleLogged { get; set; }

    // Diagnostics only: last reported mesh state, so the pump logs a transition instead of a frame.
    public int MeshLogged { get; set; } = -1;

    public bool HasLabel
    {
        get { return Label != null; }
    }

    public bool Alive
    {
        get { return Label != null && Anchor != null; }
    }

    // Unity's fake-null semantics are correct for a live wrapper, but any interop call on a wrapper
    // whose native object is already gone can throw. Never assume "== null is enough".
    internal static bool IsAlive(Object value)
    {
        if (value == null)
            return false;
        try
        {
            return value != null;
        }
        catch
        {
            return false;
        }
    }

    // A usable anchor is alive AND actually rendering: an inactive name (slim/selected swap) must not
    // hold the label, otherwise the timer would sit next to an invisible text.
    public static bool IsUsable(TextMeshPro value)
    {
        if (!IsAlive(value))
            return false;
        try
        {
            return value.gameObject.activeInHierarchy && value.enabled;
        }
        catch
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ label lifetime

    // Creates the label once and afterwards only ever rebinds it: the instance, its RectTransform and
    // its TMP mesh survive an anchor swap.
    //
    // `admission` is this frame's creation budget, and this is the ONLY place it is spent: a label is
    // created here and nowhere else, so gating this one statement is what actually limits how many
    // TextMeshPro labels one frame can build (the managed row for a slot is registered in ScanSlots,
    // which stays unpaced so item binding and first sampling keep their original frame).
    //   * an existing label and a rebind of it cost nothing and never touch the budget;
    //   * a candidate that is not usable this frame returns before spending anything;
    //   * a real attempt spends the budget BEFORE trying, so a name that makes CreateLabel fail cannot
    //     be retried by every remaining row in the same frame.
    public bool EnsureLabel(TextMeshPro candidate, TimerStyle style, float now, ref RowAdmission admission)
    {
        bool candidateUsable = IsUsable(candidate);
        bool heldUsable = IsUsable(Anchor);
        // "The anchor we hold stopped rendering" (destroyed, or its GameObject went inactive because the
        // HUD swapped to the sibling name): the switch may happen at once instead of after the hold
        // window. A rebind no longer destroys or clears anything, so there is no cost to debounce.
        bool heldInactive = !IsAlive(Anchor) || !IsActiveAnchor(Anchor);

        if (Label == null)
        {
            if (!candidateUsable)
                return false;
            if (!admission.CanBuild)
                return false;
            admission.Consume();
            return CreateLabel(candidate, style);
        }

        try
        {
            if (candidateUsable && HasParent(candidate))
            {
                long pointer = candidate.Pointer.ToInt64();
                // Transactional adopt: commit the latch only once the label really moved to it.
                if (_latch.ShouldAdopt(pointer, heldUsable, now, AnchorLatch.DefaultHoldSeconds, heldInactive)
                    && RebindAnchor(candidate, style))
                    _latch.Commit(pointer);
            }
            else
            {
                // No usable target this frame: drop any armed switch so it cannot fire later by itself.
                _latch.CancelPending();
            }

            if (!candidateUsable && !heldUsable)
                return false;

            EnsureSurface(style);
            return true;
        }
        catch
        {
            DestroyLabel();
            return false;
        }
    }

    // activeInHierarchy of the held anchor, guarded: a destroyed wrapper may throw on the read.
    private static bool IsActiveAnchor(TextMeshPro value)
    {
        if (!IsAlive(value))
            return false;
        try
        {
            return value.gameObject.activeInHierarchy;
        }
        catch
        {
            return false;
        }
    }

    private bool CreateLabel(TextMeshPro anchor, TimerStyle style)
    {
        TimerPerfDiagnostics.Note(TimerPerfCounter.Create);
        GameObject owner = null;
        long createStart = Stopwatch.GetTimestamp();
        try
        {
            RectTransform anchorRect = anchor.transform.TryCast<RectTransform>();
            if (anchorRect == null)
                return false;

            owner = new GameObject(LabelObjectName);
            // Created INACTIVE with the renderer off BEFORE AddComponent: on an active GameObject TMP gets
            // a renderer + CanvasRenderer immediately, and its default (empty) quad can reach the screen
            // for one frame before any text is assigned - a short white sliver.
            try { owner.SetActive(false); } catch { }
            owner.transform.SetParent(anchor.transform.parent, false);

            var label = owner.AddComponent<TextMeshPro>();
            if (label == null)
            {
                Object.Destroy(owner);
                return false;
            }
            try
            {
                Renderer createdRenderer = label.renderer;
                if (createdRenderer != null)
                    createdRenderer.enabled = false;
            }
            catch { }

            _anchorRect = anchorRect;
            Anchor = anchor;
            Label = label;

            CopyFontFrom(anchor, style);
            label.text = string.Empty;
            // Wipe TMP's default mesh while the object is still inactive.
            HideRenderer();
            ClearMeshSafe();

            // Same draw order as the native name it sits next to.
            try
            {
                Renderer ownRenderer = label.renderer;
                Renderer nativeRenderer = anchor.renderer;
                if (ownRenderer != null && nativeRenderer != null)
                {
                    ownRenderer.sortingLayerID = nativeRenderer.sortingLayerID;
                    ownRenderer.sortingOrder = nativeRenderer.sortingOrder;
                }
            }
            catch { }

            // The RectTransform must exist BEFORE the style is applied: the 1.0.3 first build called
            // ApplyRectStyle one line early, it saw _labelRect == null, returned, and the label kept the
            // default pivot/anchors/sizeDelta until some later rebind.
            _labelRect = label.transform.TryCast<RectTransform>();
            if (!SurfaceSync.CanApplyLayout(_labelRect != null))
            {
                DestroyLabel();
                return false;
            }

            ApplyRectStyle(anchor, anchorRect, style);
            _surfaceDirty = true;

            _text = null;
            _tone = TimerRowTone.Neutral;
            _dirtyColor = true;
            _meshRetries = MeshRetryLimit;
            _latch.Hold(anchor.Pointer.ToInt64());

            // The layer decides the canvas culling mask; without it the text renders nowhere.
            try { label.gameObject.layer = anchor.gameObject.layer; } catch { }

            // Still inactive: the row only becomes visible through ShowOnlyWhenValid().
            try { label.gameObject.SetActive(false); } catch { }
            _visibleSampleArmed = false;
            // Placement is deliberately NOT repeated here. The pump already runs SyncLayout for this row in
            // this same frame, and the shared column places it in the third pass; calling SyncTransform here
            // laid the new label out three times in the one frame it was created.
            _createFrame = Time.frameCount;
            _createTicks = Stopwatch.GetTimestamp() - createStart;
            return true;
        }
        catch
        {
            if (owner != null)
            {
                try { Object.Destroy(owner); } catch { }
            }
            Label = null;
            Anchor = null;
            _labelRect = null;
            _anchorRect = null;
            return false;
        }
    }

    // Moves the existing label onto the newly chosen native name. Transactional: nothing is committed
    // until the label really sits under the new parent, so a candidate without a usable parent (or a
    // SetParent that throws) leaves the latch on the old anchor and the next frame retries.
    //
    // Since 1.0.9 a rebind is NON-DESTRUCTIVE: the label keeps its GameObject, its renderer state, its
    // text and (when the font did not change) its glyph mesh. The old version switched the renderer off,
    // wiped the mesh and nulled the text, so the row was blank until the next mesh build - the visible
    // flicker on every equipment switch. The mesh only has to be rebuilt when the new name carries a
    // DIFFERENT font asset, because another atlas means another glyph metric.
    private bool RebindAnchor(TextMeshPro anchor, TimerStyle style)
    {
        TimerPerfDiagnostics.Note(TimerPerfCounter.Rebind);
        if (Label == null)
            return false;

        RectTransform anchorRect;
        try
        {
            anchorRect = anchor.transform.TryCast<RectTransform>();
        }
        catch
        {
            return false;
        }
        if (anchorRect == null)
            return false;

        Transform target;
        try
        {
            target = anchor.transform.parent;
        }
        catch
        {
            return false;
        }
        if (target == null)
            return false;

        bool fontChanged = FontPointer(anchor) != FontPointer(Label);

        try
        {
            Transform current = Label.transform.parent;
            if (current == null || current.Pointer != target.Pointer)
                Label.transform.SetParent(target, false);
        }
        catch
        {
            // Could not move the label: keep the old anchor bound so the caller does not commit.
            return false;
        }

        try { Label.gameObject.layer = anchor.gameObject.layer; } catch { }

        Anchor = anchor;
        _anchorRect = anchorRect;
        _surfaceDirty = true;
        _dirtyColor = true;

        if (fontChanged)
        {
            // Another font asset: glyph metrics and material changed, so re-point the surface and rebuild
            // ONCE in this same frame (still no hide, no text wipe).
            CopyFontFrom(anchor, style);
            ApplyRectStyle(anchor, anchorRect, style);
            SyncTransform(style);
            ForceMeshUpdate();
            return true;
        }

        // Same surface: keep the text and the existing mesh, only re-place the rect under the new parent.
        ApplyRectStyle(anchor, anchorRect, style);
        SyncTransform(style);
        return true;
    }

    private static long FontPointer(TextMeshPro text)
    {
        if (!IsAlive(text))
            return 0L;
        try
        {
            TMP_FontAsset font = text.font;
            return font == null ? 0L : font.Pointer.ToInt64();
        }
        catch
        {
            return 0L;
        }
    }

    // A native name without a parent cannot host the label; asking the latch about it would only arm a
    // switch that can never complete.
    private static bool HasParent(TextMeshPro value)
    {
        if (!IsAlive(value))
            return false;
        try
        {
            return value.transform.parent != null;
        }
        catch
        {
            return false;
        }
    }

    // Repairs what a native HUD rebuild can strip from our label, and follows font / material / shader
    // swaps that happen on the SAME native TMP (pointer unchanged). The previous "repair nulls only"
    // version could not see those and left a stale material on the label.
    private void EnsureSurface(TimerStyle style)
    {
        if (Label == null)
            return;

        try
        {
            if (!Label.enabled)
                Label.enabled = true;
        }
        catch { }

        try
        {
            Renderer renderer = Label.renderer;
            if (renderer != null && !renderer.enabled)
                renderer.enabled = true;
        }
        catch { }

        try
        {
            if (IsAlive(Anchor) && Label.gameObject.layer != Anchor.gameObject.layer)
                Label.gameObject.layer = Anchor.gameObject.layer;
        }
        catch { }

        // Each comparison costs a native getter, so the full pass runs right after a create/rebind and
        // then every SurfaceCompareInterval frames (about 4 Hz at 60 fps): timely, never per-frame.
        bool full = _surfaceDirty || (_surfaceTicks++ % SurfaceCompareInterval) == 0;
        if (full)
        {
            _surfaceDirty = false;
            bool fontChanged = SyncFont();
            bool materialChanged;
            bool shaderChanged;
            SyncMaterial(out materialChanged, out shaderChanged);
            if (SurfaceSync.RequiresMeshRebuild(fontChanged, materialChanged, shaderChanged))
                ForceMeshUpdate();
        }

        EnsureMesh();
    }

    // Re-points the label's font when the native TMP swapped it (skin / language change), even though
    // the native object pointer stayed the same.
    private bool SyncFont()
    {
        try
        {
            TMP_FontAsset native = IsAlive(Anchor) ? Anchor.font : null;
            long nativePointer = native == null ? 0L : native.Pointer.ToInt64();
            TMP_FontAsset current = Label == null ? null : Label.font;
            long currentPointer = current == null ? 0L : current.Pointer.ToInt64();
            if (!SurfaceSync.NeedsSync(currentPointer, nativePointer))
                return false;
            Label.font = native;
            // Another font asset means another glyph metric: the previous fit is meaningless.
            ResetFontFit();
            return true;
        }
        catch
        {
            return false;
        }
    }

    // Same for the shared material and its shader. A material that is kept but whose shader changed
    // still needs the mesh rebuilt, so both cases are reported.
    private void SyncMaterial(out bool materialChanged, out bool shaderChanged)
    {
        materialChanged = false;
        shaderChanged = false;
        try
        {
            Material native = IsAlive(Anchor) ? Anchor.fontSharedMaterial : null;
            long nativePointer = native == null ? 0L : native.Pointer.ToInt64();
            if (native == null && Label != null && Label.font != null)
            {
                try
                {
                    native = Label.font.material;
                    nativePointer = native == null ? 0L : native.Pointer.ToInt64();
                }
                catch
                {
                    native = null;
                    nativePointer = 0L;
                }
            }

            Material current = Label == null ? null : Label.fontSharedMaterial;
            long currentPointer = current == null ? 0L : current.Pointer.ToInt64();
            if (SurfaceSync.NeedsSync(currentPointer, nativePointer))
            {
                Label.fontSharedMaterial = native;
                materialChanged = true;
                current = native;
            }

            if (current == null || native == null)
                return;

            long currentShader = 0L;
            long nativeShader = 0L;
            try { currentShader = current.shader == null ? 0L : current.shader.Pointer.ToInt64(); } catch { currentShader = 0L; }
            try { nativeShader = native.shader == null ? 0L : native.shader.Pointer.ToInt64(); } catch { nativeShader = 0L; }
            if (SurfaceSync.NeedsShaderSync(currentShader, nativeShader))
            {
                Label.fontSharedMaterial = native;
                shaderChanged = true;
            }
        }
        catch
        {
        }
    }

    private void CopyFontFrom(TextMeshPro anchor, TimerStyle style)
    {
        if (Label == null)
            return;

        try
        {
            if (anchor.font != null)
                Label.font = anchor.font;
        }
        catch { }

        try
        {
            Material material = anchor.fontSharedMaterial;
            if (material != null)
                Label.fontSharedMaterial = material;
            else if (Label.font != null)
                Label.fontSharedMaterial = Label.font.material;
        }
        catch { }

        try
        {
            Label.fontSize = anchor.fontSize;
            // Baseline for the glyph-height fit: until FitFontToNative() measures both texts, the label
            // simply uses the native size (a fitted size must never survive a rebind).
            _fontSize = anchor.fontSize;
        }
        catch { }
        ResetFontFit();
        try { Label.fontStyle = anchor.fontStyle; } catch { }
        // Left alignment + left pivot: every label starts on the shared column and grows rightwards,
        // so all four timers share one visual left edge.
        try { Label.alignment = TextAlignmentOptions.Left; } catch { }
        try { Label.enableWordWrapping = false; } catch { }
        try { Label.enableAutoSizing = false; } catch { }
        try { Label.overflowMode = TextOverflowModes.Overflow; } catch { }
        try { Label.raycastTarget = false; } catch { }
        try { Label.richText = false; } catch { }
        try { Label.color = style.Neutral(anchor.color); } catch { }
    }

    // Rect style is written in exactly one place (and only when the geometry actually changed).
    private void ApplyRectStyle(TextMeshPro anchor, RectTransform anchorRect, TimerStyle style)
    {
        if (_labelRect == null || anchorRect == null)
            return;

        try
        {
            bool rectChanged = false;
            Vector2 point = PointAnchorOf(anchorRect);
            if (!TimerLayout.SameAnchor(_labelRect.anchorMin.x, point.x)
                || !TimerLayout.SameAnchor(_labelRect.anchorMin.y, point.y)
                || !TimerLayout.SameAnchor(_labelRect.anchorMax.x, point.x)
                || !TimerLayout.SameAnchor(_labelRect.anchorMax.y, point.y))
            {
                _labelRect.anchorMin = point;
                _labelRect.anchorMax = point;
                rectChanged = true;
            }
            if (!TimerLayout.SameAnchor(_labelRect.pivot.x, 0f) || !TimerLayout.SameAnchor(_labelRect.pivot.y, 0.5f))
            {
                _labelRect.pivot = new Vector2(0f, 0.5f);
                rectChanged = true;
            }

            // The rect follows the EFFECTIVE size (native size times the glyph-height fit), otherwise a
            // fitted label would be clipped by a box sized for the native font.
            float size = EffectiveFontSize(anchor);
            Vector2 wanted = new Vector2(
                TimerLayout.LabelWidth(size, style.WidthRatio, style.MinWidth),
                LabelHeight(anchorRect.rect.height, size));
            if (rectChanged
                || !TimerLayout.SameAnchor(_labelRect.sizeDelta.x, wanted.x)
                || !TimerLayout.SameAnchor(_labelRect.sizeDelta.y, wanted.y))
            {
                _labelRect.sizeDelta = wanted;
            }
        }
        catch
        {
            // Geometry repairs itself on the next frame; the label stays alive either way.
        }
    }

    // TextMeshPro needs Awake/OnEnable before textInfo is available. Initialize it with the renderer held off.
    private void ActivateForMeshBuild()
    {
        if (Label == null)
            return;

        DisableRendererOnly();
        try
        {
            if (!Label.gameObject.activeSelf)
                Label.gameObject.SetActive(true);
        }
        catch (System.Exception error)
        {
            ReportInvalidMesh("activate:" + error.GetType().Name);
        }
        // TMP may enable its renderer during OnEnable; disable it again before any draw can occur.
        DisableRendererOnly();
    }

    private void DisableRendererOnly()
    {
        if (Label == null)
            return;
        try
        {
            Renderer renderer = Label.renderer;
            if (renderer != null && renderer.enabled)
                renderer.enabled = false;
        }
        catch { }
    }

    private void ForceMeshUpdate()
    {
        if (Label == null)
            return;
        TimerPerfDiagnostics.Note(TimerPerfCounter.Mesh);
        // The first forced rebuild of a label is the one that generates its glyphs (and, for a glyph the
        // shared atlas has not seen yet, rasterises it). It is timed once, and the total appears on this
        // row's single visible-sample line, so the next session can split the entry frame by phase.
        bool firstBuild = _firstMeshTicks < 0L;
        long buildStart = firstBuild ? Stopwatch.GetTimestamp() : 0L;
        if (VisibilityPolicy.HasText(_text))
            ActivateForMeshBuild();
        // Failures are reported instead of swallowed: a silent catch here hid the fact that TMP never
        // rebuilt the mesh, which is exactly the state that left an unusable label on screen.
        try { Label.havePropertiesChanged = true; } catch (System.Exception error) { ReportInvalidMesh("props:" + error.GetType().Name); }
        try { Label.SetAllDirty(); } catch (System.Exception error) { ReportInvalidMesh("dirty:" + error.GetType().Name); }
        try { Label.ForceMeshUpdate(true, true); } catch (System.Exception error) { ReportInvalidMesh("force:" + error.GetType().Name); }
        if (firstBuild)
            _firstMeshTicks = Stopwatch.GetTimestamp() - buildStart;
    }

    // Bounded retry: a text that still has no glyphs gets a few forced rebuilds, then we stop asking.
    private void EnsureMesh()
    {
        if (Label == null)
            return;
        if (!VisibilityPolicy.HasText(_text))
            return;
        if (!VisibilityPolicy.CanRetryMesh(_meshRetries))
            return;
        if (VisibilityPolicy.CanShow(CharacterCount(), VertexCount()))
            return;

        DisableRendererOnly();
        _meshRetries++;
        ForceMeshUpdate();
    }

    // Renderer and GameObject off, in that order, without touching the text.
    private void HideRenderer()
    {
        if (Label == null)
            return;
        DisableRendererOnly();
        try
        {
            if (Label.gameObject.activeSelf)
                Label.gameObject.SetActive(false);
        }
        catch { }
    }

    // Wipes TMP's vertex/index buffers so an old or default quad cannot be drawn later. Verified against
    // the interop: TMP_Text.ClearMesh() is public, and TextMeshPro.ClearMesh(bool) is the fallback.
    private void ClearMeshSafe()
    {
        if (Label == null)
            return;
        try
        {
            Label.ClearMesh();
            return;
        }
        catch (System.Exception error)
        {
            ReportInvalidMesh("clear:" + error.GetType().Name);
        }
        try { Label.ClearMesh(false); } catch (System.Exception error) { ReportInvalidMesh("clear2:" + error.GetType().Name); }
    }

    // Hidden AND mesh-free, while keeping the text so the retry budget stays bounded.
    private void HideAndClear()
    {
        HideRenderer();
        if (CharacterCount() > 0 || VertexCount() > 0)
            ClearMeshSafe();
        _visibleSampleArmed = false;
    }

    // Only a label with characters AND vertices may become visible; anything else stays hidden and is
    // cleared. vertexCount capacity may exceed 4*chars, so both facts are required instead of assuming a
    // non-zero vertex count implies readable glyphs.
    private bool ShowOnlyWhenValid(float now)
    {
        if (Label == null)
            return false;

        int characters = CharacterCount();
        int vertices = VertexCount();
        if (!VisibilityPolicy.ShouldShow(!string.IsNullOrEmpty(_text), characters, vertices))
        {
            DisableRendererOnly();
            if (vertices > 0 || characters > 0)
                ClearMeshSafe();
            ReportInvalidMesh("chars=" + characters + " vtx=" + vertices);
            return false;
        }

        try
        {
            Renderer renderer = Label.renderer;
            if (renderer != null && !renderer.enabled)
                renderer.enabled = true;
        }
        catch { }
        try
        {
            if (!Label.gameObject.activeSelf)
                Label.gameObject.SetActive(true);
        }
        catch { }

        if (!SampleLogged && !_visibleSampleArmed)
        {
            _visibleSampleArmed = true;
            _shownAt = now;
        }
        return true;
    }

    // ------------------------------------------------------------------ geometry / diagnostics

    // Layout that does NOT depend on the shared column: mirrored native scale, measured font fit, rect
    // style and the single-point anchor. Runs before the text is written, so the fit still measures the
    // previous frame's text (unchanged 1.0.x behaviour). Position is written by PlaceOnColumn.
    public void SyncLayout(TimerStyle style)
    {
        if (Label == null || Anchor == null)
            return;

        try
        {
            if (_anchorRect == null)
                _anchorRect = Anchor.transform.TryCast<RectTransform>();
            if (_labelRect == null)
                _labelRect = Label.transform.TryCast<RectTransform>();
            if (_anchorRect == null || _labelRect == null)
            {
                DestroyLabel();
                return;
            }

            // The native name carries its own localScale; without mirroring it the timer renders at a
            // fraction of the native glyph height, and the fit below would compare two different spaces.
            SyncLocalScale();
            FitFontToNative();
            // Width and height follow the size that is really applied, not the bare anchor.fontSize.
            ApplyRectStyle(Anchor, _anchorRect, style);
        }
        catch
        {
            DestroyLabel();
        }
    }

    public void SyncTransform(TimerStyle style)
    {
        SyncLayout(style);
        PlaceOnColumn(style, float.NaN);
    }

    // Puts the label's LEFT edge (pivot 0, TMP Left) on the one column the whole overlay agreed on.
    // columnWorldX is that edge in world/screen space; it is projected back into this row's own parent
    // through the parent's rect and the label's own anchor, so a non-centred pivot or a stretch anchor in
    // the parent cannot shift the row (LOW-3). When the column is unavailable this frame the previous
    // per-row arithmetic runs, and THAT fallback also keeps the label's right end one gap left of the
    // native name, so a missing column can never cause an overlap either.
    public void PlaceOnColumn(TimerStyle style, float columnWorldX)
    {
        if (Label == null || Anchor == null || _anchorRect == null || _labelRect == null)
            return;

        try
        {
            Vector2 nativePosition = _anchorRect.anchoredPosition;
            Rect nativeBounds = _anchorRect.rect;
            Vector2 pivot = _anchorRect.pivot;
            float gap = TimerLayout.Gap(Anchor.fontSize, style.GapRatio, style.MinGap, style.MaxGap);

            Vector2 current = _labelRect.anchoredPosition;
            float left = current.x;
            if (TrySharedColumnLocal(columnWorldX, out float columnAnchoredX))
            {
                left = columnAnchoredX;
            }
            else if (TryFallbackAnchoredX(style, nativePosition.x, nativeBounds, pivot.x, gap, out float fallbackX))
            {
                left = fallbackX;
            }

            float top = TimerLayout.LabelAnchoredY(nativePosition.y, nativeBounds.height, pivot.y);
            // Exact comparison against the real RectTransform value: equal components are skipped,
            // anything else (including NaN) is written exactly as before.
            if (current.x != left || current.y != top)
                _labelRect.anchoredPosition = new Vector2(left, top);
        }
        catch
        {
            DestroyLabel();
        }
    }

    // World/screen X of this row's native-name left edge: the real glyph edge while textBounds holds a
    // mesh, the rect's left edge otherwise. False whenever it cannot be measured, so the overlay skips
    // this row in the shared column instead of pulling it to an imaginary zero.
    public bool TryMeasureNativeLeftEdge(out float worldX)
    {
        return TmpColumnProbe.TryMeasureLeftEdge(Anchor, _anchorRect, out worldX);
    }

    // This row's vote for the shared column: its native name's glyph left edge, the width its label really
    // paints and its configured gap, all in world/screen units. Rows that show no text this frame do not
    // vote - a hidden row must never drag the column. The width is the MEASURED glyph width (TMP runs with
    // Overflow, so the rect is not the text width); only a row whose mesh does not exist yet falls back to
    // its box width, which is the conservative bound.
    public bool TryMeasureColumnVote(TimerStyle style, out float nameLeftEdge, out float labelWidth, out float gap)
    {
        nameLeftEdge = 0f;
        labelWidth = 0f;
        gap = 0f;
        if (Label == null || _labelRect == null)
            return false;
        if (!VisibilityPolicy.HasText(_text))
            return false;
        if (!TryMeasureNativeLeftEdge(out nameLeftEdge))
            return false;
        if (!TryMeasureLabelWidthLocal(out float widthLocal))
            return false;

        float scale;
        float fontSize;
        try
        {
            scale = System.Math.Abs(_labelRect.lossyScale.x);
            fontSize = Anchor == null ? 0f : Anchor.fontSize;
        }
        catch
        {
            return false;
        }
        if (float.IsNaN(scale) || float.IsInfinity(scale) || !(scale > 0f))
            return false;

        float gapLocal = TimerLayout.Gap(fontSize, style.GapRatio, style.MinGap, style.MaxGap);
        labelWidth = widthLocal * scale;
        gap = gapLocal * scale;
        return !float.IsNaN(labelWidth) && !float.IsInfinity(labelWidth) && !float.IsNaN(gap) && !float.IsInfinity(gap);
    }

    // Width the label really paints, in its own local units. textBounds is the glyph extent TMP actually
    // produced; while that mesh does not exist yet the rect width is used instead, which is the
    // conservative bound of the box we asked for (never narrower than the requested width).
    private bool TryMeasureLabelWidthLocal(out float width)
    {
        width = 0f;
        if (Label == null || _labelRect == null)
            return false;

        bool measured = false;
        float text = 0f;
        try
        {
            Bounds bounds = Label.textBounds;
            if (bounds.size.x > MinGlyphHeight && !float.IsNaN(bounds.size.x) && !float.IsInfinity(bounds.size.x))
            {
                text = bounds.size.x;
                measured = true;
            }
        }
        catch
        {
            measured = false;
        }

        if (measured)
        {
            width = text > 0f ? text : 0f;
        }
        else
        {
            try { width = System.Math.Abs(_labelRect.rect.width); }
            catch { width = 0f; }
        }

        if (float.IsNaN(width) || float.IsInfinity(width) || !(width > 0f))
            return false;
        return true;
    }

    // The shared world column as this label's anchoredPosition.x, folding out the parent's anchor
    // reference point (see TimerLayout.TryPlaceLeftEdge). False whenever any input is unusable.
    private bool TrySharedColumnLocal(float columnWorldX, out float anchoredX)
    {
        anchoredX = 0f;
        if (float.IsNaN(columnWorldX) || float.IsInfinity(columnWorldX))
            return false;

        try
        {
            RectTransform parent = ParentRect();
            if (parent == null)
                return false;
            Rect parentRect = parent.rect;
            Vector2 anchor = _labelRect.anchorMin;
            return TimerLayout.TryPlaceLeftEdge(
                columnWorldX,
                parent.position.x,
                parent.lossyScale.x,
                parentRect.xMin,
                parentRect.width,
                anchor.x,
                out anchoredX);
        }
        catch
        {
            return false;
        }
    }

    // Fail-closed per-row placement: the label's right end stays one gap left of this row's native name,
    // written as an anchoredPosition through the parent's anchor reference point.
    private bool TryFallbackAnchoredX(TimerStyle style, float nativeAnchoredX, Rect nativeBounds, float nativePivotX, float gap, out float anchoredX)
    {
        anchoredX = 0f;
        try
        {
            RectTransform parent = ParentRect();
            if (parent == null)
                return false;
            Rect parentRect = parent.rect;
            Vector2 anchor = _labelRect.anchorMin;

            float width;
            if (!TryMeasureLabelWidthLocal(out width))
                width = TimerLayout.LabelWidth(EffectiveFontSize(Anchor), style.WidthRatio, style.MinWidth);

            float nativeLeftLocal;
            if (TryGlyphLeftDelta(out float glyphDelta))
                nativeLeftLocal = TimerLayout.LabelAnchoredXFromGlyph(nativeAnchoredX, glyphDelta, 0f);
            else
                nativeLeftLocal = TimerLayout.LabelAnchoredX(nativeAnchoredX, nativeBounds.width, nativePivotX, 0f);

            float reference = TimerLayout.AnchorReferenceLocalX(parentRect.xMin, parentRect.width, anchor.x);
            float value = nativeLeftLocal - gap - width - reference;
            if (float.IsNaN(value) || float.IsInfinity(value))
                return false;
            anchoredX = value;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private RectTransform ParentRect()
    {
        try
        {
            if (_labelRect == null)
                return null;
            Transform parent = _labelRect.parent;
            if (parent == null)
                return null;
            return parent.TryCast<RectTransform>();
        }
        catch
        {
            return null;
        }
    }
    // ------------------------------------------------------------------ font fit

    // Exactly the native localScale, written only when it differs: the label is a sibling of the native
    // name, so the same local scale makes one canvas unit mean the same on both sides. Without it a
    // scaled HUD row renders the timer at a fraction of the native glyph height.
    private void SyncLocalScale()
    {
        if (Label == null || !IsAlive(Anchor))
            return;

        Vector3 native;
        Vector3 current;
        try
        {
            native = Anchor.transform.localScale;
            current = Label.transform.localScale;
        }
        catch
        {
            return;
        }

        if (SameScale(current, native))
            return;
        try { Label.transform.localScale = native; } catch { }
    }

    private static bool SameScale(Vector3 left, Vector3 right)
    {
        return System.Math.Abs(left.x - right.x) <= 0.0005f
            && System.Math.Abs(left.y - right.y) <= 0.0005f
            && System.Math.Abs(left.z - right.z) <= 0.0005f;
    }

    // Grows the label until its on-screen glyph height matches the native name's. Measured, not guessed:
    // textBounds is in the text's own local units, so the rendered height is textBounds.size.y *
    // lossyScale.y on BOTH sides - the 1.0.6 defect was copying anchor.fontSize alone while the native
    // TMP also carried a localScale, which left a label that logged chars=4 vtx=20 and was unreadable.
    //
    // The factor multiplies the one already applied and only ever rises (FontScaleToMatchGlyphHeight
    // never returns < 1). That is what makes the loop converge in one step instead of oscillating
    // between the native size and the fitted size: once the glyph heights match, the next ratio is 1.
    private void FitFontToNative()
    {
        if (Label == null || !IsAlive(Anchor))
            return;

        float nativeSize;
        try
        {
            nativeSize = Anchor.fontSize;
        }
        catch
        {
            return;
        }
        if (float.IsNaN(nativeSize) || float.IsInfinity(nativeSize) || nativeSize <= 0f)
            return;

        // The overrun placeholder is two short dash glyphs; fitting its tiny bounds would ratchet the
        // cached scale upward and make the next real countdown oversized. Keep the last native fit.
        if (_text == TimerRowView.PendingText)
        {
            _nativeGlyphHeight = 0f;
            _labelGlyphHeight = 0f;
            ApplyFontSize(nativeSize * _fontScale);
            return;
        }

        float nativeHeight = 0f;
        float labelHeight = 0f;
        bool measured = MeasureGlyphHeight(Anchor, out nativeHeight);
        if (measured)
            measured = MeasureGlyphHeight(Label, out labelHeight);
        if (measured)
            measured = SameFontAsNative();

        _nativeGlyphHeight = measured ? nativeHeight : 0f;
        _labelGlyphHeight = measured ? labelHeight : 0f;

        if (measured)
        {
            float step = TimerLayout.FontScaleToMatchGlyphHeight(nativeHeight, labelHeight);
            if (step > 1f + FontScaleEpsilon)
            {
                float next = _fontScale * step;
                _fontScale = next > MaxFontScale ? MaxFontScale : next;
            }
        }

        // Fit unavailable (no mesh yet, different font, degenerate bounds): the effective size stays on
        // anchor.fontSize, and nothing here can make the label or its mesh invalid.
        ApplyFontSize(nativeSize * _fontScale);
    }

    // On-screen glyph height of one TMP: local textBounds height times the vertical lossy scale. A text
    // whose mesh has not been generated reports a degenerate height and is reported as "no measurement"
    // instead of a zero that would divide the font size into the sky.
    private static bool MeasureGlyphHeight(TextMeshPro text, out float height)
    {
        height = 0f;
        if (!IsAlive(text))
            return false;
        try
        {
            float local = System.Math.Abs(text.textBounds.size.y);
            float scale = System.Math.Abs(text.transform.lossyScale.y);
            if (float.IsNaN(local) || float.IsInfinity(local) || local <= MinGlyphHeight)
                return false;
            if (float.IsNaN(scale) || float.IsInfinity(scale) || scale <= MinGlyphHeight)
                return false;
            height = local * scale;
            return true;
        }
        catch
        {
            return false;
        }
    }

    // The fit is only meaningful between two texts that share the font asset: another font has other
    // glyph metrics, so the ratio would resize the label for the wrong reason.
    private bool SameFontAsNative()
    {
        try
        {
            TMP_FontAsset native = IsAlive(Anchor) ? Anchor.font : null;
            TMP_FontAsset current = Label == null ? null : Label.font;
            if (native == null || current == null)
                return false;
            return native.Pointer == current.Pointer;
        }
        catch
        {
            return false;
        }
    }

    // Writes the effective size only when it really changed, then rebuilds the mesh so the next
    // measurement (and the rect that follows the effective size) sees the new glyph height at once.
    private void ApplyFontSize(float size)
    {
        if (Label == null)
            return;
        if (float.IsNaN(size) || float.IsInfinity(size) || size <= 0f)
            return;

        float current;
        try
        {
            current = Label.fontSize;
        }
        catch
        {
            return;
        }
        if (System.Math.Abs(current - size) <= FontSizeEpsilon)
        {
            _fontSize = current;
            return;
        }

        try { Label.fontSize = size; } catch { return; }
        _fontSize = size;
        _meshRetries = 0;
        ForceMeshUpdate();
    }

    // Rebind or font swap: the previous fit was measured against another anchor / another font asset.
    private void ResetFontFit()
    {
        _fontScale = 1f;
        _nativeGlyphHeight = 0f;
        _labelGlyphHeight = 0f;
    }

    // The one line the visible sample carries so the next round can verify the fit quantitatively.
    private string DescribeFontFit()
    {
        var text = new StringBuilder(96);
        float labelSize = 0f;
        try { labelSize = Label == null ? 0f : Label.fontSize; } catch { labelSize = 0f; }
        float nativeSize = 0f;
        try { nativeSize = IsAlive(Anchor) ? Anchor.fontSize : 0f; } catch { nativeSize = 0f; }
        text.Append(" fontSize=").Append(F(labelSize));
        text.Append(" native.fontSize=").Append(F(nativeSize));
        text.Append(" nativeGlyphHeight=").Append(F(_nativeGlyphHeight));
        text.Append(" labelGlyphHeight=").Append(F(_labelGlyphHeight));
        text.Append(" fontScale=").Append(F(_fontScale));
        return text.ToString();
    }

    // The one-shot entry record of the frame this row first appeared, carried on the single
    // visible-sample line instead of a line of its own: "create" is the label's own TMP build
    // (GameObject, component, font/material copy, rect), "firstmesh" is its first forced rebuild,
    // which generates the glyphs, and "createframe" is the Unity frame the real creation happened on.
    // All three are measured once per label and cleared by DestroyLabel, so this can never turn into
    // per-frame logging: a row prints at most one such line for its whole life.
    private string DescribeEntryCost()
    {
        if (_createTicks < 0L && _firstMeshTicks < 0L && _createFrame < 0)
            return string.Empty;
        return " create=" + Ms(_createTicks) + " firstmesh=" + Ms(_firstMeshTicks)
            + " createframe=" + (_createFrame < 0 ? "unmeasured" : _createFrame.ToString(CultureInfo.InvariantCulture));
    }

    // Stopwatch ticks to milliseconds; "unmeasured" rather than a zero the next round would misread.
    private static string Ms(long ticks)
    {
        if (ticks < 0L)
            return "unmeasured";
        return ((double)ticks * 1000.0 / Stopwatch.Frequency).ToString("0.0", CultureInfo.InvariantCulture) + "ms";
    }

    // The size the label really uses: the fit result once it is known, otherwise exactly the native
    // size (a rebound row must never inherit the fitted size of the previous anchor or font).
    private float EffectiveFontSize(TextMeshPro anchor)
    {
        if (_fontSize > 0f)
            return _fontSize;
        try
        {
            return anchor == null ? 0f : anchor.fontSize;
        }
        catch
        {
            return 0f;
        }
    }

    // One line of geometry for the single "drawn" entry. It is what separates "the label exists in the
    // HUD but nothing is on screen" (off-rect, clipped by a parent rect, transparent, inactive) from
    // "the label was never placed". Every read is guarded: a destroyed native object must not throw.
    public string DescribeGeometry()
    {
        RectTransform label = _labelRect;
        if (label == null)
            return "label=none";

        var text = new StringBuilder(320);
        try { text.Append("ancMin=").Append(V2(label.anchorMin)); } catch { text.Append("ancMin=?"); }
        try { text.Append(" ancMax=").Append(V2(label.anchorMax)); } catch { text.Append(" ancMax=?"); }
        try { text.Append(" pivot=").Append(V2(label.pivot)); } catch { text.Append(" pivot=?"); }
        try { text.Append(" anchored=").Append(V2(label.anchoredPosition)); } catch { text.Append(" anchored=?"); }
        try { text.Append(" sizeDelta=").Append(V2(label.sizeDelta)); } catch { text.Append(" sizeDelta=?"); }
        try
        {
            Rect rect = label.rect;
            text.Append(" rect=").Append(F(rect.x)).Append(',').Append(F(rect.y)).Append(',')
                .Append(F(rect.width)).Append(',').Append(F(rect.height));
        }
        catch { text.Append(" rect=?"); }
        try
        {
            Vector3 scale = label.lossyScale;
            text.Append(" scale=").Append(F(scale.x)).Append(',').Append(F(scale.y)).Append(',').Append(F(scale.z));
        }
        catch { text.Append(" scale=?"); }
        try { text.Append(" active=").Append(label.gameObject.activeInHierarchy ? "1" : "0"); } catch { text.Append(" active=?"); }
        try { text.Append(" enabled=").Append(Label != null && Label.enabled ? "1" : "0"); } catch { text.Append(" enabled=?"); }
        try
        {
            Canvas canvas = Label == null ? null : Label.canvas;
            text.Append(" canvas=").Append(canvas == null ? "none" : canvas.renderMode.ToString());
        }
        catch { text.Append(" canvas=?"); }
        try
        {
            CanvasGroup group = Label == null ? null : Label.GetComponentInParent<CanvasGroup>();
            text.Append(" group=").Append(group == null ? "none" : F(group.alpha));
        }
        catch { text.Append(" group=?"); }
        try
        {
            Canvas canvas = Label == null ? null : Label.canvas;
            Camera camera = canvas == null ? null : canvas.worldCamera;
            Vector3 world = label.position;
            Vector3 screen = camera != null
                ? camera.WorldToScreenPoint(world)
                : RectTransformUtility.WorldToScreenPoint(null, world);
            text.Append(" screen=").Append(F(screen.x)).Append(',').Append(F(screen.y));
        }
        catch { text.Append(" screen=?"); }
        try
        {
            if (Label != null)
            {
                Bounds glyph = Label.textBounds;
                text.Append(" glyph=").Append(F(glyph.center.x)).Append(',').Append(F(glyph.center.y)).Append(',')
                    .Append(F(glyph.size.x)).Append(',').Append(F(glyph.size.y));
            }
        }
        catch { text.Append(" glyph=?"); }
        try
        {
            if (_anchorRect != null)
            {
                text.Append(" native.anc=").Append(V2(_anchorRect.anchorMin)).Append("..")
                    .Append(V2(_anchorRect.anchorMax)).Append(" pv=").Append(V2(_anchorRect.pivot));
            }
        }
        catch { }
        try { text.Append(" text='").Append(_text == null ? string.Empty : _text).Append("'"); } catch { text.Append(" text=?"); }
        text.Append(' ').Append(DescribeSurface());
        return text.ToString();
    }

    // Everything TMP needs to actually rasterise glyphs: character count, vertex count, renderer state
    // and the font / material / shader the label is using.
    public string DescribeSurface()
    {
        if (Label == null)
            return "surface=none";

        var text = new StringBuilder(160);
        text.Append("chars=").Append(CharacterCount());
        text.Append(" vtx=").Append(VertexCount());
        try
        {
            Renderer renderer = Label.renderer;
            text.Append(" rend=").Append(renderer == null ? "none" : (renderer.enabled ? "1" : "0"));
            text.Append(" vis=").Append(renderer == null ? "none" : (renderer.isVisible ? "1" : "0"));
        }
        catch { text.Append(" rend=? vis=?"); }
        try { text.Append(" font=").Append(Label.font == null ? "none" : Label.font.name); } catch { text.Append(" font=?"); }
        try { text.Append(" mat=").Append(Label.fontSharedMaterial == null ? "none" : Label.fontSharedMaterial.name); } catch { text.Append(" mat=?"); }
        try
        {
            Material material = Label.fontSharedMaterial;
            text.Append(" shader=").Append(material == null || material.shader == null ? "none" : material.shader.name);
        }
        catch { text.Append(" shader=?"); }
        return text.ToString();
    }

    // The delayed, confirmed-visibility sample: at most once per row, and only when the label is really
    // active with a real glyph mesh. The 1.0.4 one-shot fired while the row was still inactive and empty,
    // which made the log look healthy while nothing was on screen.
    public string TakeVisibleSample(float now)
    {
        if (!VisibilityPolicy.VisibleSampleEligible(SampleLogged, _visibleSampleArmed, _shownAt, now)
            || Label == null || Anchor == null)
            return null;
        if (!VisibilityPolicy.CanReportVisibleSample(
                SampleLogged,
                _visibleSampleArmed,
                _shownAt,
                now,
                IsActiveInHierarchy(),
                CharacterCount(),
                VertexCount()))
            return null;

        SampleLogged = true;
        _visibleSampleArmed = false;
        return "[hud] slot " + Slot + " visible sample; " + DescribeVisibleState();
    }

    // Bounded reason for hiding instead of showing a quad nobody can read.
    public string TakeInvalidMeshNote()
    {
        string note = _pendingInvalidNote;
        _pendingInvalidNote = null;
        return note;
    }

    private void ReportInvalidMesh(string reason)
    {
        if (_invalidMeshReports >= VisibilityPolicy.InvalidMeshReportLimit)
            return;
        _invalidMeshReports++;
        _pendingInvalidNote = "[hud] slot " + Slot + " label kept hidden; " + reason;
    }

    private bool IsActiveInHierarchy()
    {
        if (Label == null)
            return false;
        try
        {
            return Label.gameObject.activeInHierarchy;
        }
        catch
        {
            return false;
        }
    }

    // Everything that decides whether the label can be seen, in one line.
    public string DescribeVisibleState()
    {
        var text = new StringBuilder(256);
        try { text.Append("text='").Append(_text == null ? string.Empty : _text).Append('\''); } catch { text.Append("text=?"); }
        try { text.Append(" activeInHierarchy=").Append(Label != null && Label.gameObject.activeInHierarchy ? "1" : "0"); } catch { text.Append(" activeInHierarchy=?"); }
        text.Append(" chars=").Append(CharacterCount());
        text.Append(" vtx=").Append(VertexCount());
        try
        {
            Renderer renderer = Label == null ? null : Label.renderer;
            text.Append(" rend=").Append(renderer == null ? "none" : (renderer.enabled ? "1" : "0"));
            text.Append(" vis=").Append(renderer == null ? "none" : (renderer.isVisible ? "1" : "0"));
        }
        catch { text.Append(" rend=? vis=?"); }
        try
        {
            Mesh mesh = Label == null ? null : Label.mesh;
            if (mesh == null)
            {
                text.Append(" bounds=none");
            }
            else
            {
                Bounds bounds = mesh.bounds;
                text.Append(" bounds=").Append(F(bounds.center.x)).Append(',').Append(F(bounds.center.y)).Append(',')
                    .Append(F(bounds.size.x)).Append(',').Append(F(bounds.size.y));
            }
        }
        catch { text.Append(" bounds=?"); }
        try
        {
            Material material = Label == null ? null : Label.fontSharedMaterial;
            text.Append(" shader=").Append(material == null || material.shader == null ? "none" : material.shader.name);
            Material native = IsAlive(Anchor) ? Anchor.fontSharedMaterial : null;
            text.Append(" matShared=").Append(material == null ? "none" : material.name);
            text.Append(" matInstance=").Append(material == null || native == null
                ? "unknown"
                : (material.Pointer == native.Pointer ? "shared" : "own"));
        }
        catch { text.Append(" shader=? matShared=? matInstance=?"); }
        text.Append(DescribeFontFit());
        text.Append(DescribeEntryCost());
        return text.ToString();
    }

    // Cheap transition key for the pump: it only logs when these two facts change.
    public int MeshSignature()
    {
        int characters = CharacterCount() > 0 ? 1 : 0;
        int vertices = VertexCount() > 0 ? 2 : 0;
        return characters | vertices;
    }

    public int CharacterCount()
    {
        if (Label == null)
            return -1;
        try
        {
            TMP_TextInfo info = Label.textInfo;
            return info == null ? -1 : info.characterCount;
        }
        catch
        {
            return -1;
        }
    }

    public int VertexCount()
    {
        if (Label == null)
            return -1;
        try
        {
            Mesh mesh = Label.mesh;
            return mesh == null ? -1 : mesh.vertexCount;
        }
        catch
        {
            return -1;
        }
    }

    // ------------------------------------------------------------------ frame work

    public void Apply(TimerRowView view, TimerStyle style, float now, float? reserveRatio = null)
    {
        if (Label == null || Anchor == null)
            return;

        try
        {
            bool wantsText = view.Visible && VisibilityPolicy.HasText(view.Text);
            if (!wantsText)
            {
                HideAndClear();
                _text = null;
                _meshRetries = 0;
                return;
            }

            if (_text != view.Text)
            {
                // Hide and wipe BEFORE handing the new string to TMP: an update on a visible object can
                // upload geometry in the same frame, and an empty/default quad is a visible white sliver
                // next to the native name.
                DisableRendererOnly();
                ClearMeshSafe();
                Label.text = view.Text;
                _text = view.Text;
                _meshRetries = 0;
                ForceMeshUpdate();
            }

            float reloadAlpha = TimerColor.ReloadAlpha(reserveRatio, now);
            if (_dirtyColor || _tone != view.Tone || _paintedReserveRatio != reserveRatio || _paintedReloadAlpha != reloadAlpha)
            {
                Label.color = style.Tone(view.Tone, Anchor.color, reserveRatio, reloadAlpha);
                _tone = view.Tone;
                _paintedReserveRatio = reserveRatio;
                _paintedReloadAlpha = reloadAlpha;
                _dirtyColor = false;
            }

            if (ShowOnlyWhenValid(now))
                return;

            // Still hidden: the text has no glyphs yet. Bounded retries only.
            EnsureMesh();
        }
        catch
        {
            DestroyLabel();
        }
    }

    public void Hide()
    {
        if (Label == null)
            return;

        try
        {
            HideAndClear();
            _text = null;
            _meshRetries = 0;
            _dirtyColor = true;
        }
        catch
        {
            DestroyLabel();
        }
    }

    public void DestroyLabel()
    {
        TextMeshPro label = Label;
        Label = null;
        Anchor = null;
        _labelRect = null;
        _anchorRect = null;
        _text = null;
        _tone = TimerRowTone.Neutral;
        _dirtyColor = true;
        _meshRetries = MeshRetryLimit;
        ResetFontFit();
        _fontSize = 0f;
        _visibleSampleArmed = false;
        _invalidMeshReports = 0;
        _pendingInvalidNote = null;
        _createTicks = -1L;
        _firstMeshTicks = -1L;
        _createFrame = -1;
        _latch.Reset();

        if (label == null)
            return;

        // Object.Destroy is deferred to the end of the frame, so renderer and GameObject have to be
        // switched off NOW: otherwise a label being replaced can still draw its last quad on the very
        // frame it was destroyed (the 1.0.4 "short white line" candidate).
        try
        {
            Renderer renderer = label.renderer;
            if (renderer != null)
                renderer.enabled = false;
        }
        catch { }
        try
        {
            if (label.gameObject.activeSelf)
                label.gameObject.SetActive(false);
        }
        catch { }
        try { label.ClearMesh(); } catch { }

        try
        {
            Object.Destroy(label.gameObject);
        }
        catch
        {
            // The native object was already gone; the references above are cleared either way.
        }
    }

    // Drops the label and every binding so the overlay can rebuild this slot from scratch.
    public void Invalidate()
    {
        DestroyLabel();
        SampleLogged = false;
        MeshLogged = -1;
        Item = null;
        Kind = TimerKind.None;
        Tracker = null;
        Clock = null;
        ScannerLogActive = false;
    }


    // Drops the item binding while keeping the label instance. Used when a slot has no live native item
    // source this frame (the interop only exposes a per-slot item while that slot is wielded), so the row
    // hides instead of holding a stale weapon or tool.
    public void DetachItem()
    {
        if (Kind == TimerKind.MeleeCharge)
            Hide(); // Clear the old text before Kind=None can bypass the melee-only guard.
        Item = null;
        Kind = TimerKind.None;
        Tracker = null;
        Clock = null;
        ScannerLogActive = false;
    }
    public void ResetTimer()
    {
        Tracker?.Reset();
        Clock?.Reset();
        ScannerLogActive = false;
    }

    // The native slot item behind this row was replaced (equipment switch / menu rebuild). The label
    // instance and its anchor keep living: only the item binding is dropped, so the row can bind the new
    // item in the same frame instead of being destroyed and rebuilt (which produced the visible flicker).
    public void RebindUiItem(PUI_InventoryItem ui)
    {
        UiItem = ui;
        DetachItem();
        SampleLogged = false;
        MeshLogged = -1;
        SlotGrace.Clear(ref _itemLostSince);
        SlotGrace.Clear(ref _anchorLostSince);
    }

    // Bounded grace for a transient failed item probe: the previous binding is kept for the grace
    // window (a frame or two around a swap), then the caller detaches it as before.
    public bool HoldThroughItemLoss(float now)
    {
        if (Item == null)
            return false;
        if (IsAlive(Item))
        {
            SlotGrace.Clear(ref _itemLostSince);
            return true;
        }
        float lost = SlotGrace.Elapsed(now, ref _itemLostSince);
        return SlotGrace.KeepPrevious(true, lost, SlotGrace.DefaultItemSeconds);
    }

    // Bounded grace for a transient unusable native name (HUD rebuild / selected-slim swap): the label
    // stays where it is for a moment instead of being hidden and re-shown.
    public bool HoldThroughAnchorLoss(float now)
    {
        if (Label == null)
            return false;
        float lost = SlotGrace.Elapsed(now, ref _anchorLostSince);
        return SlotGrace.KeepPrevious(true, lost, SlotGrace.DefaultAnchorSeconds);
    }

    public void NoteItemPresent()
    {
        SlotGrace.Clear(ref _itemLostSince);
    }

    public void NoteAnchorPresent()
    {
        SlotGrace.Clear(ref _anchorLostSince);
    }

    // ------------------------------------------------------------------ helpers

    // Single-point anchor mirroring the native anchor's own reference point (see TimerLayout.PointAnchorX).
    private static Vector2 PointAnchorOf(RectTransform native)
    {
        return new Vector2(
            TimerLayout.PointAnchorX(native.anchorMin.x, native.anchorMax.x, native.pivot.x),
            TimerLayout.PointAnchorY(native.anchorMin.y, native.anchorMax.y, native.pivot.y));
    }

    // A stretch anchor reports the parent's height; a label taller than two text lines is pointless and
    // the text is middle-aligned, so clamping keeps the baseline centred without inheriting the parent.
    private static float LabelHeight(float nativeHeight, float fontSize)
    {
        float line = fontSize > 0f ? fontSize : 12f;
        if (float.IsNaN(nativeHeight) || float.IsInfinity(nativeHeight) || nativeHeight <= 0f)
            return line;
        return nativeHeight > line * 2f ? line * 2f : nativeHeight;
    }

    private static string F(float value)
    {
        if (float.IsNaN(value))
            return "nan";
        if (float.IsInfinity(value))
            return "inf";
        return value.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static string V2(Vector2 value)
    {
        return F(value.x) + "," + F(value.y);
    }

    // Distance from the native transform origin to its real glyph left edge, in the parent's local
    // units. Returns false while the TMP mesh has not been generated yet (empty or degenerate
    // textBounds), so the caller falls back to the rect.
    private bool TryGlyphLeftDelta(out float delta)
    {
        delta = 0f;
        try
        {
            Bounds bounds = Anchor.textBounds;
            if (bounds.size.x <= 0.0001f)
                return false;

            Transform parent = _labelRect.parent;
            if (parent == null)
                return false;

            Vector3 glyphEdge = Anchor.transform.TransformPoint(new Vector3(bounds.min.x, bounds.center.y, 0f));
            Vector3 origin = Anchor.transform.position;
            Vector3 local = parent.InverseTransformVector(glyphEdge - origin);
            if (float.IsNaN(local.x) || float.IsInfinity(local.x))
                return false;
            delta = local.x;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
