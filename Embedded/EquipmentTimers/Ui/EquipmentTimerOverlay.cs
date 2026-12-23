using System;
using UnityEngine;

namespace HawChow.EquipmentTimers.Ui;

// Injected into the IL2CPP domain by BepInEx/ClassInjector, so this type is a real IL2CPP class.
//
// It is deliberately EMPTY: no instance fields, no managed helper signatures. ClassInjector builds
// the IL2CPP instance layout from the eligible fields only, while managed collections and managed
// helper types are not eligible; carrying `List<TimerSlotRow>` / `Dictionary<..>` / `BoundedLog`
// state on this object risks a layout mismatch whose symptom is a delayed coreclr access violation.
// The workspace's SDTHostFix keeps its injected runner field-free for exactly the same reason.
//
// All state and logic live in TimerController, a plain managed static type that IL2CPP never sees.
public sealed class EquipmentTimerOverlay : MonoBehaviour
{
    public EquipmentTimerOverlay(IntPtr pointer) : base(pointer) { }

    private void Awake()
    {
        try
        {
            TimerController.Initialize();
        }
        catch (Exception error)
        {
            Plugin.Instance?.Log.LogWarning("[hud] controller init failed: " + error.GetType().Name);
        }
    }

    private void Update()
    {
        try
        {
            TimerController.Tick(Time.time);
        }
        catch (Exception error)
        {
            Plugin.Instance?.Log.LogWarning("[hud] pump failed: " + error.GetType().Name);
        }
    }

    private void LateUpdate() => StationOverlay.Tick();

    private void OnGUI() => StationOverlay.Draw();

    private void OnDestroy()
    {
        StationOverlay.Reset();
        try
        {
            TimerController.Shutdown();
        }
        catch (Exception error)
        {
            Plugin.Instance?.Log.LogWarning("[hud] shutdown failed: " + error.GetType().Name);
        }
    }
}
