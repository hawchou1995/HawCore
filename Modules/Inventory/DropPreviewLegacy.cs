using System;
using BepInEx.Logging;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace HawChow.DropItemEverywhere;

/// <summary>
/// Adapted copy of DropItemEverywhere 1.0.14 DropPreview.cs. Only the type usings differ: HawCore compiles with
/// ImplicitUsings enabled, so the game's IL2CPP Dictionary/List are fully qualified to avoid colliding with
/// System.Collections.Generic. The preview logic is unchanged (including disabling every ghost collider and
/// making its rigidbodies kinematic).
/// </summary>
internal static class DropPreview
{
    private const int PreviewItemMode = 2;
    private const float GhostAlpha = 0.25f;
    private const float RetrySeconds = 30f;
    private static GameObject _ghost;
    private static int _ghostItemCrc;
    private static float _retryAt;
    private static bool _reported;

    internal static void Show(ItemEquippable item, Vector3 position, Quaternion rotation)
    {
        if (Plugin.ShowGhostPreview != null && !Plugin.ShowGhostPreview.Value)
        {
            Hide();
            return;
        }
        if (Time.realtimeSinceStartup < _retryAt) return;
        try
        {
            if (!TryGetItemCrc(item, out int crc))
            {
                Hide();
                return;
            }
            if ((Object)_ghost == (Object)null || _ghostItemCrc != crc)
            {
                Hide();
                GameObject prefab = ResolvePrefab(crc);
                if ((Object)prefab == (Object)null) return;
                // Neutralise the clone only: the source prefab and every real item stay untouched.
                _ghost = Object.Instantiate<GameObject>(prefab, position, rotation);
                _ghostItemCrc = crc;
                DisableGhostInteraction(_ghost);
                ApplyGhostLook(_ghost);
            }
            Transform transform = _ghost.transform;
            transform.position = position;
            transform.rotation = rotation;
        }
        catch (Exception exception)
        {
            Report("Failed to draw the placement preview: ", exception);
            Hide();
        }
    }

    internal static void Hide()
    {
        if ((Object)_ghost == (Object)null)
        {
            _ghostItemCrc = 0;
            return;
        }
        try
        {
            Object.Destroy((Object)_ghost);
        }
        catch (Exception exception)
        {
            Report("Failed to destroy the placement preview: ", exception);
        }
        _ghost = null;
        _ghostItemCrc = 0;
    }

    private static bool TryGetItemCrc(ItemEquippable item, out int crc)
    {
        crc = 0;
        if ((Object)item == (Object)null) return false;
        if (((Item)item).ItemDataBlock == null) return false;
        crc = (int)((Item)item).Get_pItemData().itemID_gearCRC;
        return crc != 0;
    }

    private static GameObject ResolvePrefab(int crc)
    {
        Il2CppReferenceArray<Il2CppSystem.Collections.Generic.Dictionary<uint, Il2CppSystem.Collections.Generic.List<GameObject>>> loadedPrefabsPerItemMode = ItemSpawnManager.m_loadedPrefabsPerItemMode;
        if (loadedPrefabsPerItemMode == null
            || ((Il2CppArrayBase<Il2CppSystem.Collections.Generic.Dictionary<uint, Il2CppSystem.Collections.Generic.List<GameObject>>>)(object)loadedPrefabsPerItemMode).Length <= 2
            || ((Il2CppArrayBase<Il2CppSystem.Collections.Generic.Dictionary<uint, Il2CppSystem.Collections.Generic.List<GameObject>>>)(object)loadedPrefabsPerItemMode)[2] == null)
        {
            return null;
        }
        Il2CppSystem.Collections.Generic.List<GameObject> list =
            ((Il2CppArrayBase<Il2CppSystem.Collections.Generic.Dictionary<uint, Il2CppSystem.Collections.Generic.List<GameObject>>>)(object)loadedPrefabsPerItemMode)[2][(uint)crc];
        if (list == null || list.Count < 1) return null;
        return list[0];
    }

    /// <summary>
    /// Makes the preview clone purely cosmetic. GetComponentsInChildren(true) also returns the colliders that sit
    /// under inactive children, so every collider of the clone ends up disabled: neither this mod's slot ray nor the
    /// vanilla interaction selection can select the ghost while it is shown. The kinematic flag keeps physics from moving
    /// the clone; the source prefab and every real item are never touched.
    /// </summary>
    private static void DisableGhostInteraction(GameObject ghost)
    {
        Il2CppArrayBase<Collider> colliders = ghost.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
        {
            Collider collider = colliders[i];
            if (!((Object)collider == (Object)null)) collider.enabled = false;
        }
        Il2CppArrayBase<Rigidbody> rigidbodies = ghost.GetComponentsInChildren<Rigidbody>(true);
        for (int j = 0; j < rigidbodies.Length; j++)
        {
            Rigidbody body = rigidbodies[j];
            if (!((Object)body == (Object)null)) body.isKinematic = true;
        }
    }

    private static void ApplyGhostLook(GameObject ghost)
    {
        Shader shader = Shader.Find("Transparent/Diffuse");
        Il2CppArrayBase<Renderer> renderers = ghost.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if ((Object)renderer == (Object)null) continue;
            renderer.shadowCastingMode = (ShadowCastingMode)0;
            renderer.receiveShadows = false;
            Il2CppReferenceArray<Material> materials = renderer.materials;
            for (int j = 0; j < ((Il2CppArrayBase<Material>)(object)materials).Length; j++)
            {
                Material material = ((Il2CppArrayBase<Material>)(object)materials)[j];
                if ((Object)material == (Object)null) continue;
                if ((Object)shader != (Object)null) material.shader = shader;
                Color black = Color.black;
                material.color = black.AlphaMultiplied(0.25f);
            }
        }
    }

    private static void Report(string prefix, Exception exception)
    {
        _retryAt = Time.realtimeSinceStartup + 30f;
        if (_reported) return;
        _reported = true;
        Plugin.Logger?.LogError(prefix + exception);
    }
}
