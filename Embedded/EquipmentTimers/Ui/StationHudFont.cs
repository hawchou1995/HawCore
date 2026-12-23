using System;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace HawChow.EquipmentTimers.Ui;

internal static class StationHudFont
{
    private const string Probe = "AMT"; // First cap of AMMO, MED and TOOL.
    private static TextGenerator _generator;
    private static Font _osFont, _face;
    private static IntPtr _skin;
    private static int _requestSize, _fontSize;
    private static FontStyle _variant;
    private static float _cap, _retryAfter;
    private static string _source = "not-probed";

    internal static float ReadPromptFloor()
    {
        try
        {
            var layer = GuiManager.InteractionLayer;
            if (layer == null) return 0f;
            var prompt = layer.m_interactPrompt;
            var hud = layer.GuiLayerBase;
            if (prompt == null || hud == null) return 0f;
            // The vanilla Header/Text prefab contains both the title and the coloured hold-key line.
            var label = prompt.m_headerText;
            if (label == null) return 0f;
            var font = label.font;
            if (font == null) return 0f;
            var face = font.faceInfo;
            // Auto-sizing can retain a smaller value from the previous prompt, even when hidden.
            float size = label.enableAutoSizing ? Math.Max(label.fontSize, label.fontSizeMax) : label.fontSize;
            float height = StationCardLayout.PromptCapHeight(size, face.pointSize, face.scale,
                face.capLine - face.baseline, label.isOrthographic);
            if (height <= 0f) return 0f;

            Transform transform = label.transform;
            var canvas = hud.m_cellUICanvas;
            var root = canvas != null ? canvas.m_rectTransform : null;
            bool manual = root != null && transform.IsChildOf(root);
            Camera camera = manual ? canvas.m_UICamera : hud.GetWorldCamera();
            if (camera == null || (camera.cullingMask & (1 << label.gameObject.layer)) == 0) return 0f;
            if (manual)
            {
                Rect viewport = camera.rect;
                var target = camera.targetTexture;
                int w = target != null ? target.width : camera.pixelWidth;
                int h = target != null ? target.height : camera.pixelHeight;
                if (viewport.x != 0f || viewport.y != 0f || viewport.width != 1f || viewport.height != 1f
                    || w <= 0 || h <= 0 || Screen.height <= 0 || Math.Abs(w - canvas.m_pixelWidth) > 1f
                    || Math.Abs(h - canvas.m_pixelHeight) > 1f || Math.Abs(w * (float)Screen.height / h - Screen.width) > 2f)
                    return 0f;
            }
            else if (!camera.isActiveAndEnabled || camera.targetTexture != null) return 0f;

            Vector3 low = camera.WorldToViewportPoint(transform.position);
            Vector3 high = camera.WorldToViewportPoint(transform.TransformPoint(Vector3.up * height));
            if (!(low.z > 0f && high.z > 0f)) return 0f;
            float pixels = Math.Abs(high.y - low.y) * (manual ? Screen.height : camera.pixelHeight);
            return float.IsFinite(pixels) && pixels > 0f ? pixels : 0f;
        }
        catch { return 0f; }
    }

    internal static bool TryApplyFloor(GUIStyle style, float promptPixels, int screenHeight, out float capPixels, out float zoom, out string source)
    {
        capPixels = 0f;
        zoom = 1f;
        source = "invalid-floor";
        if (!StationPromptFloor.Valid(promptPixels, screenHeight)) return false;

        Font skin = GUI.skin.font;
        IntPtr skinId = skin != null ? skin.Pointer : IntPtr.Zero;
        int size = Math.Max(StationCardLayout.PreferredFontSize(screenHeight), (int)MathF.Ceiling(promptPixels));
        if (skinId != _skin || size != _requestSize || (_face == null && Time.unscaledTime >= _retryAfter))
        {
            _skin = skinId;
            _requestSize = size;
            _face = null;
            string primary = TrySelect(skin, size);
            if (primary == null) _source = "skin-mesh";
            else
            {
                string fallback = TrySelectOsFont(size);
                _source = fallback == null ? "arial-mesh" : $"skin:{primary},arial:{fallback}";
                _retryAfter = Time.unscaledTime + 1f;
            }
        }

        source = _source;
        if (_face == null) return false;
        zoom = StationCardLayout.GlyphUpscale(_cap, promptPixels);
        capPixels = _cap * zoom;
        if (!StationCardLayout.MeetsGlyphFloor(capPixels, promptPixels)) return false;
        if (style.font != _face) style.font = _face;
        if (style.fontStyle != _variant) style.fontStyle = _variant;
        if (style.fontSize != _fontSize) style.fontSize = _fontSize;
        return true;
    }

    private static string TrySelectOsFont(int size)
    {
        try
        {
            if (_osFont == null)
            {
                var names = new Il2CppStringArray(1L);
                names[0] = "Arial";
                _osFont = Font.CreateDynamicFontFromOSFont(names, 16);
            }
            return TrySelect(_osFont, size);
        }
        catch (Exception error) { return error.GetType().Name; }
    }

    private static string TrySelect(Font font, int size)
    {
        try
        {
            if (font == null) return "missing-font";
            bool dynamic = font.dynamic;
            int fontSize = dynamic ? size : 0;
            FontStyle variant = dynamic ? FontStyle.Bold : FontStyle.Normal;
            // Measure generated quads, not the font atlas's CharacterInfo lookup or line box.
            _generator ??= new TextGenerator(Probe.Length);
            var settings = new TextGenerationSettings
            {
                font = font, fontSize = fontSize, fontStyle = variant, color = Color.white,
                scaleFactor = 1f, lineSpacing = 1f, richText = false, resizeTextForBestFit = false,
                resizeTextMinSize = 0, resizeTextMaxSize = 0, updateBounds = false,
                verticalOverflow = VerticalWrapMode.Overflow, horizontalOverflow = HorizontalWrapMode.Overflow,
                textAnchor = TextAnchor.UpperLeft, generationExtents = Vector2.zero, pivot = Vector2.zero,
                alignByGeometry = false, generateOutOfBounds = true
            };
            _generator.Invalidate();
            if (!_generator.Populate(Probe, settings)) return "populate-failed";
            var vertices = _generator.GetVerticesArray();
            if (vertices == null || vertices.Length < Probe.Length * 4) return "mesh-empty";
            float cap = float.PositiveInfinity;
            for (int i = 0; i < Probe.Length; i++)
            {
                int v = i * 4;
                float h = StationCardLayout.GlyphQuadHeight(vertices[v].position.y, vertices[v + 1].position.y,
                    vertices[v + 2].position.y, vertices[v + 3].position.y);
                if (h <= 0f) return "mesh-empty-glyph";
                cap = Math.Min(cap, h);
            }
            _face = font;
            _cap = cap;
            _fontSize = fontSize;
            _variant = variant;
            return null;
        }
        catch (Exception error) { return error.GetType().Name; }
    }
}
