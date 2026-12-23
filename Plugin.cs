using System;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;

namespace HawCore;

[BepInPlugin(HawPluginInfo.Guid, HawPluginInfo.Name, HawPluginInfo.Version)]
public sealed class HawCorePlugin : BasePlugin
{
    private readonly HawPluginLifecycle lifecycle = new();
    private HawConfigPoller? poller;

    // Set while the plugin is loaded; CombatPanel and other consumers look this up through
    // HawCorePlugin.Current without a compile-time reference to HawCore.
    public static HawCorePlugin? Current { get; private set; }

    public HawCoreService? Service => lifecycle.Service;

    // Real SNet transport (0xFFFD/HAWC frames); ReceivePatch is installed on the game byte channel in Load.
    public SnetTransport? Transport { get; private set; }

    // Stable consumer API for CombatPanel/KillFeed/NativeSpectator (handshake gate + Host health + events).
    public HawConsumerApi? Consumer { get; private set; }

    private Harmony? harmony;

    public override void Load()
    {
        Current = this;
        Transport = new SnetTransport();
        harmony = new Harmony(HawPluginInfo.Guid);
        // Only the HAWC transport receive prefix; module patches are installed explicitly by each
        // module through HawPatches.PatchNamespace / its own Harmony instance.
        harmony.CreateClassProcessor(typeof(SnetTransport.ReceivePatch)).Patch();
        Log.LogInfo(lifecycle.Load());
        Consumer = lifecycle.Service != null ? new HawConsumerApi(lifecycle.Service, message => Log.LogInfo(message)) : null;
        HawSettings.Initialize();
        try
        {
            poller = AddComponent<HawConfigPoller>();
        }
        catch (Exception ex)
        {
            HawSettings.ReportError($"[HawCore] config poller could not be added: {ex.GetType().Name}: {ex.Message}");
        }
        Log.LogInfo("[HawCore] SNet transport installed; frames use key 0xFFFD magic HAWC; v8 0xFFFE/CMPL passes through.");
    }

    // Called when a new expedition starts: the previous round's sequence and health cache are dropped.
    public void BeginRound(string round)
    {
        Log.LogInfo(lifecycle.BeginRound(round));
        Consumer?.ResetHandshake();
    }

    public override bool Unload()
    {
        HawSettings.Shutdown();
        if (poller != null)
        {
            try
            {
                UnityEngine.Object.Destroy(poller);
            }
            catch (Exception ex)
            {
                HawSettings.ReportError($"[HawCore] config poller could not be destroyed: {ex.GetType().Name}: {ex.Message}");
            }
            poller = null;
        }

        if (ReferenceEquals(Current, this))
        {
            Current = null;
        }

        harmony?.UnpatchSelf();
        harmony = null;
        Transport = null;
        Consumer = null;
        Log.LogInfo(lifecycle.Unload());
        return true;
    }
}
