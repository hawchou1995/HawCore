using System;
using UnityEngine;

namespace HawChow.EquipmentTimers.Ui;

// Stationary level props: cache body and marker geometry relative to their origins.
internal sealed class StationWorldAnchor
{
    private Bounds _body, _icon;
    private bool _hasBody, _hasIcon;
    private float _retryBody, _retryIcon;
    private int _bodyAttempts;

    internal void Reset()
    {
        _hasBody = _hasIcon = false;
        _retryBody = _retryIcon = 0f;
        _bodyAttempts = 0;
    }

    internal static bool Contains(Transform root, Transform element) =>
        element != null && (element == root || element.IsChildOf(root));

    internal bool TryBody(GameObject root, GameObject marker, float now, out Bounds body)
    {
        Vector3 origin = root.transform.position;
        if (!_hasBody && _bodyAttempts < 3 && now >= _retryBody)
        {
            _bodyAttempts++;
            _retryBody = now + 0.5f;
            Transform icon = marker != null ? marker.transform : null;
            var meshes = root.GetComponentsInChildren<MeshRenderer>(false);
            for (int i = 0; i < Math.Min(meshes.Length, 24); i++)
            {
                MeshRenderer mesh = meshes[i];
                if (mesh == null || !mesh.enabled || (icon != null && Contains(icon, mesh.transform))) continue;
                AddLocal(ref _body, ref _hasBody, mesh.bounds, origin, 3f);
            }
        }
        body = new Bounds(_body.center + origin, _body.size);
        return _hasBody;
    }

    internal bool TryIconBottom(Camera camera, GameObject marker, float now, out float lower)
    {
        lower = 0f;
        if (marker == null) return false;
        Vector3 origin = marker.transform.position;
        if (!_hasIcon && now >= _retryIcon)
        {
            _retryIcon = now + 0.5f;
            var renderers = marker.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < Math.Min(renderers.Length, 8); i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null) continue;
                // Source geometry works even if the marker object or renderer is disabled.
                var sprite = renderer.TryCast<SpriteRenderer>()?.sprite;
                var mesh = renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (sprite == null && mesh == null)
                {
                    AddLocal(ref _icon, ref _hasIcon, renderer.bounds, origin, 1.5f);
                    continue;
                }
                Bounds bounds = sprite != null ? sprite.bounds : mesh.bounds;
                Matrix4x4 matrix = renderer.localToWorldMatrix;
                Bounds world = new(matrix.MultiplyPoint3x4(Corner(bounds.center, bounds.extents, 0)), Vector3.zero);
                for (int corner = 1; corner < 8; corner++)
                    world.Encapsulate(matrix.MultiplyPoint3x4(Corner(bounds.center, bounds.extents, corner)));
                AddLocal(ref _icon, ref _hasIcon, world, origin, 1.5f);
            }
        }
        return _hasIcon && TryProjectVertical(camera, new Bounds(_icon.center + origin, _icon.size), out _, out lower);
    }

    private static void AddLocal(ref Bounds measured, ref bool valid, Bounds world, Vector3 origin, float limit)
    {
        Vector3 center = world.center - origin;
        float size = world.extents.sqrMagnitude, offset = center.sqrMagnitude;
        if (!float.IsFinite(size) || !float.IsFinite(offset) || size < .0001f || size > limit * limit || offset > limit * limit) return;
        Bounds local = new(center, world.size);
        if (valid) measured.Encapsulate(local);
        else { measured = local; valid = true; }
    }

    internal static bool TryProjectBody(Camera camera, Bounds bounds, out float x, out float top)
    {
        Vector3 screen = camera.WorldToScreenPoint(bounds.center + Vector3.up * bounds.extents.y);
        x = screen.x;
        top = screen.y;
        if (!CanProject(screen, camera.nearClipPlane)) return false;
        if (TryProjectVertical(camera, bounds, out float upper, out _)) top = upper;
        return true;
    }

    private static Vector3 Corner(Vector3 center, Vector3 extent, int i) => center + new Vector3(
        (i & 1) == 0 ? -extent.x : extent.x, (i & 2) == 0 ? -extent.y : extent.y, (i & 4) == 0 ? -extent.z : extent.z);

    private static bool TryProjectVertical(Camera camera, Bounds bounds, out float upper, out float lower)
    {
        upper = float.NegativeInfinity;
        lower = float.PositiveInfinity;
        Vector3 center = bounds.center, extent = bounds.extents;
        float near = camera.nearClipPlane;
        for (int i = 0; i < 8; i++)
        {
            Vector3 screen = camera.WorldToScreenPoint(Corner(center, extent, i));
            if (!CanProject(screen, near)) return false;
            upper = Math.Max(upper, screen.y);
            lower = Math.Min(lower, screen.y);
        }
        return upper > lower;
    }

    private static bool CanProject(Vector3 screen, float near) =>
        float.IsFinite(screen.x) && float.IsFinite(screen.y) && float.IsFinite(screen.z) && screen.z > near;
}
