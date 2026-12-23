using System.Collections.Generic;
using Agents;
using Player;
using TargetTransforms;
using UnityEngine;

namespace GlowStickOnBodyRestored;

// 原版 StickManager 的忠实移植：本地荧光棒挂胸口（跟随相机），远端视角挂右腿骨骼
internal static class StickManager
{
    public static readonly Dictionary<int, bool> IsLocalStick = new();
    public static readonly Dictionary<int, bool> IsValidStick = new();

    private static readonly Vector3 Pos1 = new(0f, 3f, 0f);
    private static readonly Vector3 Pos2 = new(0f, 1f, 0f);
    private static readonly Vector3 PosLeg = new(-0.14f, 0f, 0.1f);
    private static readonly Vector3 AngLeg = new(0f, 90f, 100f);
    private static readonly Vector3 Scale = new(1e-05f, 1e-05f, 1e-05f);

    public static void SetParent(Item item)
    {
        PlayerAgent owner = item.Owner;
        if (owner == null)
        {
            return;
        }
        GameObject ownerGo = owner.transform.gameObject;
        GameObject stickGo = item.transform.gameObject;

        var box = stickGo.GetComponent<BoxCollider>();
        if (box != null)
        {
            box.enabled = false;
        }
        var rb = stickGo.GetComponent<Rigidbody>();
        if (rb != null)
        {
            rb.mass = 0f;
            rb.velocity = Vector3.zero;
            rb.detectCollisions = false;
            rb.useGravity = false;
            rb.freezeRotation = true;
        }
        foreach (var stick in owner.gameObject.GetComponentsInChildren<GlowstickInstance>())
        {
            int id = stick.transform.gameObject.GetInstanceID();
            if (IsValidStick.ContainsKey(id))
            {
                IsValidStick[id] = false;
            }
        }

        stickGo.transform.parent = owner.transform;
        IsValidStick[stickGo.GetInstanceID()] = true;

        if (owner.IsLocallyOwned)
        {
            stickGo.transform.localPosition = Pos1;
            IsLocalStick[stickGo.GetInstanceID()] = true;
            stickGo.transform.localScale = Scale;
            return;
        }

        stickGo.transform.localPosition = Pos2;
        IsLocalStick[stickGo.GetInstanceID()] = false;
        foreach (var tt in owner.GetComponentsInChildren<TargetTransform>(true))
        {
            if (tt.gameObject.name == "RightUpperLeg_Roll")
            {
                stickGo.transform.parent = tt.gameObject.transform;
                stickGo.transform.localPosition = PosLeg;
                stickGo.transform.localEulerAngles = AngLeg;
                break;
            }
        }
    }
}
