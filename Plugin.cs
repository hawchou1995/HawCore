using System;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;
using HawChow.GTFOCombatPanel;

namespace HawCore;

[BepInPlugin(HawPluginInfo.Guid, HawPluginInfo.Name, HawPluginInfo.Version)]
[BepInDependency("dev.gtfomodding.gtfo-api", ">=0.6.1")]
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
    private HawNetworkCoordinator? netCoordinator;
    private HawNetPoller? netPoller;
    private bool replayFoundationStarted;
    internal void StartReplayFoundation(System.Reflection.Assembly businessAssembly)
    {
        if (!ReferenceEquals(Current,this)) throw new InvalidOperationException("HawCore unavailable");
        if (replayFoundationStarted) throw new InvalidOperationException("Replay support already started");
        ReplaySupportOwnership.Bind(businessAssembly);
        replayFoundationStarted = true;
        var cfg = new BepInEx.Configuration.ConfigFile(System.IO.Path.Combine(Paths.ConfigPath,"HawChow.NativeSpectator.Core.cfg"), false);
        HawReplayFoundation.Plugin.Start(this,cfg);
    }
    internal void AddReplayFoundationDriver() => AddComponent<HawReplayFoundation.CoreDriver>();

    public override void Load()
    {
        Current = this;
        SnetTransport.ResetPending();
        Transport = new SnetTransport();
        harmony = new Harmony(HawPluginInfo.Guid);
        // Only the HAWC transport receive prefix; module patches are installed explicitly by each
        // module through HawPatches.PatchNamespace / its own Harmony instance.
        harmony.CreateClassProcessor(typeof(SnetTransport.ReceivePatch)).Patch();
        // Do not hook Dam_SyncedDamageBase.set_Health: IL2CPP shares its native body with unrelated setters.
        // Specific enemy callbacks plus the bounded host probe capture health without unsafe aliases.
        harmony.CreateClassProcessor(typeof(HawHealthProcessDamagePatch)).Patch();
        harmony.CreateClassProcessor(typeof(HawHealthInstantDeadPatch)).Patch();
        harmony.CreateClassProcessor(typeof(HawHealthSetupPatch)).Patch();
        try
        {
            if (!HostKillCapture.Install(harmony))
                Log.LogWarning($"[HawCore] host kill capture inactive; host capability stays false for downstream fallback ({HostKillCapture.LastInstallError})");
        }
        catch (Exception ex)
        {
            Log.LogWarning($"[HawCore] host kill capture install failed; host capability stays false for downstream fallback ({ex.GetType().Name}: {ex.Message})");
        }
        Log.LogInfo(lifecycle.LoadForHost(GameHawNetworkContext.IsMasterNow()));
        Consumer = lifecycle.Service != null ? new HawConsumerApi(lifecycle.Service, message => Log.LogInfo(message)) : null;
        if (lifecycle.Service != null && Consumer != null && Transport != null)
        {
            netCoordinator = new HawNetworkCoordinator(lifecycle.Service, Consumer, Transport,
                GameHawNetworkContext.Capture, message => Log.LogInfo(message), GameHawEnemyProbe.Capture);
        }
        HawSettings.Initialize();
        // CombatSharing：同一份面板采集/Squad v8 协议源码编入核心；在唯一 Harmony owner 上显式安装统计模块补丁。
        try
        {
            CombatSharingRuntime.Install(harmony);
        }
        catch (Exception ex)
        {
            HawSettings.ReportError($"[HawCore] CombatSharing install failed: {ex.GetType().Name}: {ex.Message}");
        }
        try
        {
            poller = AddComponent<HawConfigPoller>();
            netPoller = AddComponent<HawNetPoller>();
        }
        catch (Exception ex)
        {
            HawSettings.ReportError($"[HawCore] config poller could not be added: {ex.GetType().Name}: {ex.Message}");
        }
        Log.LogInfo("[HawCore] SNet transport installed; frames use key 0xFFFD magic HAWC; v8 0xFFFE/CMPL passes through.");
    }

    internal void TickNetwork(float now)
    {
        netCoordinator?.Tick(now);
        CombatSharingRuntime.Tick(now);
    }

    // Called when a new expedition starts: the previous round's sequence and health cache are dropped.
    public void BeginRound(string round)
    {
        Log.LogInfo(lifecycle.BeginRound(round));
        Consumer?.ResetHandshake();
    }

    public override bool Unload()
    {
        // The shared foundation installs process-lifetime IL2CPP hooks. Refuse partial hot unload.
        if (replayFoundationStarted) return false;
        try { CombatSharingRuntime.Shutdown(); } catch { }
        HawSettings.Shutdown();
        netCoordinator?.Dispose();
        netCoordinator = null;
        if (netPoller != null)
        {
            try
            {
                UnityEngine.Object.Destroy(netPoller);
            }
            catch (Exception ex)
            {
                HawSettings.ReportError($"[HawCore] network poller could not be destroyed: {ex.GetType().Name}: {ex.Message}");
            }
            netPoller = null;
        }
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

        HostKillCapture.Uninstall(harmony);
        harmony?.UnpatchSelf();
        SnetTransport.ResetPending();
        harmony = null;
        Transport = null;
        Consumer = null;
        Log.LogInfo(lifecycle.Unload());
        return true;
    }
}
