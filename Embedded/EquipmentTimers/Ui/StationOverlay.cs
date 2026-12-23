using System;
using System.Collections;
using System.Collections.Generic;
using HawChow.EquipmentTimers.Game;
using HawChow.EquipmentTimers.Timers;
using SNetwork;
using UnityEngine;

namespace HawChow.EquipmentTimers.Ui;

// All state stays managed; the injected EquipmentTimerOverlay is only the callback pump.
internal static class StationOverlay
{
    private const float SampleSeconds = 0.2f;
    private const float EntryDelay = 0.5f; // Keep station work off the equipment HUD's entry frame.
    private static readonly ResourceStationSource Legacy = new("LEGACY", "LEGACY.LegacyOverride.ResourceStations.");
    private static readonly ResourceStationSource Toa = new("TOA_Heavy_Industries", "TOA_Heavy_Industries.TOAPort.TOAOverride.ResourceStations.");
    private static readonly HashSet<string> Reported = new();
    private static readonly Dictionary<object, Entry> Entries = new(StationCardLayout.TrackedLimit, ReferenceEqualityComparer.Instance);
    private static readonly List<object> Removed = new(StationCardLayout.TrackedLimit);
    private static readonly Color Ink = new(0.02f, 0.025f, 0.035f, 1f);
    private static readonly Color TextColor = new(0.96f, 0.98f, 1f, 1f);
    private static GUIContent _text;
    private static GUIStyle _style;
    private static bool _active, _warned;
    private static float _sampleAfter, _bodyX, _bodyTop, _iconBottom;
    private static int _drawnFrame;
    private static Entry _drawn;
    private static string _focusMode;
    private static StationPromptFloor _promptFloor;
    private static int _recallRevision, _seenRecall;

    private sealed class Entry
    {
        internal GameObject Root, Marker;
        internal readonly StationWorldAnchor Anchor = new();
        internal Interact_Base Interact;
        internal StationStatus Status;
        internal StationView View;
        internal string Summary;
        internal int Dimension;
        internal bool Seen;
        internal float LastSeen;
    }

    // SNet may deliver this off the Unity thread. Only the pump touches Unity and the station cache.
    internal static void InvalidateForRecall() => System.Threading.Interlocked.Increment(ref _recallRevision);

    private static bool Enabled => Plugin.Ready && Plugin.Enabled?.Value == true && Plugin.ShowResourceStations?.Value == true;

    internal static void Reset()
    {
        Reported.Clear();
        Legacy.ResetDiagnostics();
        Toa.ResetDiagnostics();
        ClearStations();
    }

    private static void ClearStations()
    {
        Entries.Clear();
        Removed.Clear();
        _drawn = null;
        _active = false;
    }

    internal static void Tick()
    {
        _drawn = null;
        try
        {
            bool inLevel = GameStateManager.CurrentStateName == eGameStateName.InLevel;
            if (!Enabled || !inLevel)
            {
                if (_active) Reset();
                if (!inLevel) _promptFloor = default;
                return;
            }

            int recall = System.Threading.Volatile.Read(ref _recallRevision);
            if (_seenRecall != recall)
            {
                Reset();
                _seenRecall = recall;
            }
            float now = Time.unscaledTime;
            if (!_active)
            {
                _active = true;
                _sampleAfter = now + EntryDelay;
            }
            if (now >= _sampleAfter)
            {
                _sampleAfter = now + SampleSeconds;
                RefreshStations(now);
                if (Entries.Count > 0 && FocusStateManager.CurrentState == eFocusState.FPS)
                    _promptFloor.Observe(StationHudFont.ReadPromptFloor(), Screen.height);
            }
            if (Entries.Count > 0 && FocusStateManager.CurrentState == eFocusState.FPS) Project(now);
        }
        catch (Exception error)
        {
            ClearStations();
            WarnOnce(error);
        }
    }

    private static void RefreshStations(float now)
    {
        foreach (Entry entry in Entries.Values) entry.Seen = false;
        if (!Legacy.TryGetStations(out IDictionary legacy)) legacy = null;
        if (!Toa.TryGetStations(out IDictionary toa)) toa = null;
        int visited = 0, observed = 0;
        if (legacy?.Count > 0 || toa?.Count > 0)
        {
            bool isHost = SNet.IsMaster;
            observed += ReadStations(Legacy, legacy, isHost, now, ref visited, StationCardLayout.FirstReadLimit(toa?.Count ?? 0));
            observed += ReadStations(Toa, toa, isHost, now, ref visited, StationCardLayout.TrackedLimit);
        }

        // Hide unread stations now; retain their observation only for the bounded client-estimate gap.
        foreach (var pair in Entries)
            if (!pair.Value.Seen && StationStatus.ObservationExpired(pair.Value.LastSeen, now)) Removed.Add(pair.Key);
        foreach (object key in Removed) Entries.Remove(key);
        Removed.Clear();
        if (visited > 0 && observed == 0) ReportOnce("no-readable-stations");
    }

    private static int ReadStations(ResourceStationSource source, IDictionary stations, bool isHost, float now, ref int visited, int limit)
    {
        if (stations == null || visited >= limit) return 0;
        int observed = 0;
        foreach (DictionaryEntry pair in stations)
        {
            if (visited == limit) break;
            visited++;
            object key = pair.Value;
            if (key == null || !source.TryRead(key, isHost, out StationSnapshot sample, out GameObject root,
                    out GameObject marker, out Interact_Base interact, out int dimension) || root == null)
                continue;

            if (!Entries.TryGetValue(key, out Entry entry))
            {
                if (Entries.Count == StationCardLayout.TrackedLimit) continue;
                entry = new Entry();
                Entries.Add(key, entry);
            }
            if (entry.Root != root || entry.Interact != interact) entry.Status = default;
            if (entry.Root != root || entry.Marker != marker) entry.Anchor.Reset();
            entry.Root = root;
            entry.Marker = marker;
            entry.Interact = interact;
            entry.Seen = true;
            entry.LastSeen = now;
            observed++;
            entry.Dimension = dimension;
            StationView next = entry.Status.Observe(sample, isHost, now);
            if (entry.View != next) entry.Summary = next.Line(sample.Kind);
            entry.View = next;
        }
        return observed;
    }

    private static void Project(float now)
    {
        var player = TimerController.LocalPlayer;
        var dimension = player?.CourseNode?.m_dimension;
        if (dimension == null) { ReportOnce("no-dimension"); return; }
        Entry target = FindStationUnderAim(player, (int)dimension.DimensionIndex, now, out string focusMode);
        if (target == null) return;

        var navLayer = GuiManager.NavMarkerLayer;
        Camera camera = navLayer != null ? navLayer.m_cam : null;
        if (!IsWorldCamera(camera)) camera = Camera.main;
        if (!IsWorldCamera(camera)) { ReportOnce("no-world-camera"); return; }
        if (!target.Anchor.TryBody(target.Root, target.Marker, now, out Bounds box)
            || !StationWorldAnchor.TryProjectBody(camera, box, out float x, out float upper))
        {
            ReportOnce("no-station-body-anchor");
            return;
        }

        float sh = Screen.height;
        _bodyX = x;
        _bodyTop = sh - upper;
        _iconBottom = target.Anchor.TryIconBottom(camera, target.Marker, now, out float lower) ? sh - lower : float.NaN;
        _focusMode = focusMode;
        _drawn = target;
        _drawnFrame = Time.frameCount;
    }

    private static Entry FindStationUnderAim(Player.PlayerAgent player, int dimension, float now, out string mode)
    {
        mode = "model-hit";
        FPSCamera camera = player.FPSCamera;
        if (camera == null) return null;
        Vector3 origin = camera.Position, direction = camera.CameraRayDir;
        float length = direction.sqrMagnitude;
        if (!float.IsFinite(length) || length < .001f || !float.IsFinite(origin.sqrMagnitude)) return null;
        Vector3 forward = direction.normalized;

        // The native interaction box is solid, but is not the visible station mesh.
        int mask = (LayerManager.MASK_CAMERA_RAY | LayerManager.MASK_WORLD | LayerManager.MASK_PLAYER_INTERACT_BLOCKERS
            | LayerManager.MASK_DEFAULT) & ~(1 << LayerManager.LAYER_INTERACTION);
        if (mask == 0) return null;
        bool centerHit = Cast(origin, forward, mask, out RaycastHit center);
        Collider blocker = centerHit ? center.collider : null;
        Entry exact = MatchBody(blocker, dimension);
        if (exact != null) return exact;
        float centerDepth = centerHit ? center.distance : float.PositiveInfinity;
        Transform centerSurface = blocker != null ? blocker.transform : null;

        // The game's selection identifies one candidate, not proof of visibility. Recast to its body.
        var selected = player.Interaction?.m_bestSelectedInteract;
        if (selected != null)
        {
            foreach (Entry entry in Entries.Values)
            {
                if (!IsDrawable(entry, dimension) || entry.Interact == null || selected.Pointer != entry.Interact.Pointer || !entry.Interact.IsSelected) continue;
                if (entry.Anchor.TryBody(entry.Root, entry.Marker, now, out Bounds box))
                {
                    Vector3 toBody = box.center + Vector3.up * (box.extents.y * .25f) - origin;
                    if (Vector3.Dot(toBody, forward) > 0f
                        && Cast(origin, toBody.normalized, mask, out RaycastHit hit)
                        && MatchBody(hit.collider, dimension) == entry
                        && StationAimAssist.CanAssist(Vector3.Dot(hit.point - origin, forward), centerDepth,
                            StationWorldAnchor.Contains(entry.Root.transform, centerSurface)))
                    {
                        mode = "native-confirmed";
                        return entry;
                    }
                }
                break;
            }
        }

        // Fixed angular spread, no distance cap and no per-station multiplication of raycasts.
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        if (right.sqrMagnitude < .001f) right = Vector3.Cross(Vector3.forward, forward);
        right = right.normalized;
        Vector3 up = Vector3.Cross(forward, right);
        Entry best = null;
        float nearest = float.PositiveInfinity;
        foreach (var (x, y) in StationAimAssist.Offsets)
        {
            Vector3 probe = (forward + right * x + up * y).normalized;
            if (!Cast(origin, probe, mask, out RaycastHit hit)) continue;
            Entry entry = MatchBody(hit.collider, dimension);
            if (entry == null || hit.distance >= nearest || !StationAimAssist.CanAssist(Vector3.Dot(hit.point - origin, forward),
                    centerDepth, StationWorldAnchor.Contains(entry.Root.transform, centerSurface))) continue;
            best = entry;
            nearest = hit.distance;
        }
        mode = "edge-hit";
        return best;
    }

    private static bool Cast(Vector3 origin, Vector3 direction, int mask, out RaycastHit hit) =>
        Physics.Raycast(origin, direction, out hit, float.PositiveInfinity, mask, QueryTriggerInteraction.Ignore);

    private static bool IsDrawable(Entry entry, int dimension) => entry.Seen && entry.View.Visible
        && entry.Dimension == dimension && entry.Root != null && entry.Root.activeInHierarchy;

    private static Entry MatchBody(Collider collider, int dimension)
    {
        if (collider == null || collider.TryCast<MeshCollider>() == null) return null;
        Transform surface = collider.transform;
        foreach (Entry entry in Entries.Values)
        {
            if (!IsDrawable(entry, dimension) || !StationWorldAnchor.Contains(entry.Root.transform, surface)) continue;
            if (entry.Marker != null && StationWorldAnchor.Contains(entry.Marker.transform, surface)) continue;
            return entry;
        }
        return null;
    }

    private static bool IsWorldCamera(Camera camera) =>
        TimerSlotRow.IsAlive(camera) && camera.isActiveAndEnabled && camera.targetTexture == null;

    internal static void Draw()
    {
        Entry entry = _drawn;
        if (entry == null) return;
        try
        {
            if (Event.current.type != EventType.Repaint || !Enabled || GameStateManager.CurrentStateName != eGameStateName.InLevel
                || FocusStateManager.CurrentState != eFocusState.FPS || _seenRecall != System.Threading.Volatile.Read(ref _recallRevision)
                || _drawnFrame != Time.frameCount || entry.Root == null || !entry.Root.activeInHierarchy) return;
            _text ??= new GUIContent();
            _style ??= new GUIStyle { alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip, wordWrap = false, fontStyle = FontStyle.Bold };
            int screenHeight = Screen.height;
            float measuredPrompt = StationHudFont.ReadPromptFloor();
            float promptPixels = _promptFloor.Observe(measuredPrompt, screenHeight);
            if (!StationHudFont.TryApplyFloor(_style, promptPixels, screenHeight, out float capPixels, out float zoom, out string fontSource))
            {
                string reason = fontSource == "invalid-floor" ? "no-native-prompt-floor" : "no-font-at-prompt-floor";
                if (Reported.Add(reason)) Plugin.Instance?.Log.LogInfo($"[stations] hidden why={reason} tracked={Entries.Count} font={fontSource} promptCapPx={promptPixels:F2} screenH={screenHeight}");
                return;
            }
            _style.normal.textColor = Color.white;
            _text.text = entry.Summary;
            Vector2 textSize = _style.CalcSize(_text);
            float width = MathF.Ceiling(textSize.x) + 2f;
            float height = MathF.Ceiling(Math.Max(textSize.y, _style.lineHeight)) + 2f;
            if (!StationCardLayout.TryPlace(_bodyX, _bodyTop, _iconBottom, width * zoom, height * zoom, Screen.width, screenHeight,
                    out float left, out float top))
            {
                if (Reported.Add("no-room-at-prompt-font-floor"))
                    Plugin.Instance?.Log.LogInfo($"[stations] hidden why=no-room-at-prompt-font-floor tracked={Entries.Count} focus={_focusMode} font={fontSource} promptCapPx={promptPixels:F2} capPx={capPixels:F2} body={_bodyX:F1},{_bodyTop:F1} iconBottom={_iconBottom:F1} textSize={width * zoom:F1}x{height * zoom:F1} screen={Screen.width}x{screenHeight}");
                return;
            }
            var rect = new Rect(left, top, width * zoom, height * zoom);
            // Layout uses the scaled screen footprint; draw in the unscaled font's units.
            var local = new Rect(0f, 0f, width, height);
            var matrix = Matrix4x4.Translate(new Vector3(left, top, 0f)) * Matrix4x4.Scale(new Vector3(zoom, zoom, 1f));

            Color previous = GUI.color, content = GUI.contentColor;
            Matrix4x4 previousMatrix = GUI.matrix;
            try
            {
                GUI.matrix = matrix;
                GUI.color = Color.white;
                GUI.contentColor = Ink;
                float edge = StationCardLayout.Stroke * StationCardLayout.Scale(screenHeight) / zoom;
                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (dx == 0 && dy == 0) continue;
                    GUI.Label(new Rect(dx * edge, dy * edge, width, height), _text, _style);
                }
                GUI.contentColor = TextColor;
                GUI.Label(local, _text, _style);
                string floorSource = StationPromptFloor.Valid(measuredPrompt, screenHeight) ? "prompt" : "prompt-held";
                if (Reported.Add(_focusMode) | Reported.Add(floorSource))
                    Plugin.Instance?.Log.LogInfo($"[stations] drawn=1 focus={_focusMode} anchor=body iconBottom={_iconBottom:F1} bodyTop={_bodyTop:F1} text={rect.yMin:F1}..{rect.yMax:F1} promptCapPx={promptPixels:F2} capPx={capPixels:F2} fontSize={_style.fontSize} zoom={zoom:F3} floor={floorSource} font={fontSource} status={entry.View.Status}");
            }
            finally
            {
                GUI.color = previous;
                GUI.contentColor = content;
                GUI.matrix = previousMatrix;
            }
        }
        catch (Exception error) { WarnOnce(error); }
    }

    private static void ReportOnce(string reason)
    {
        if (Reported.Add(reason)) Plugin.Instance?.Log.LogInfo($"[stations] hidden why={reason} tracked={Entries.Count}");
    }

    private static void WarnOnce(Exception error)
    {
        if (_warned) return;
        _warned = true;
        Plugin.Instance?.Log.LogWarning($"[stations] overlay unavailable: {error.GetType().Name}: {error.Message}");
    }
}
