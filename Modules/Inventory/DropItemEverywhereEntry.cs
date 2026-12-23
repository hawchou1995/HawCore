using System;
using System.IO;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using HawCore;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Gear;
using LevelGeneration;
using Localization;
using Player;
using SNetwork;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HawChow.DropItemEverywhere;

/// <summary>
/// Adapted entry of DropItemEverywhere 1.0.14 for the HawCore Inventory module.
/// It keeps every production feature, config entry, hot reload and runtime probe of the original Plugin.cs,
/// but drops the standalone BasePlugin / [BepInPlugin] / Harmony.PatchAll: the module registrar binds the
/// config to the global HawCore module config file and installs only this namespace's patches through
/// <c>HawPatches.PatchNamespace</c>.
/// </summary>
internal static class Plugin
{
    internal static ManualLogSource Logger;
    internal static ConfigFile Config;

    internal static ConfigEntry<string> ContainerKey;
    internal static ConfigEntry<string> PlaceKey;
    internal static ConfigEntry<float> ContainerHoldSeconds;
    internal static ConfigEntry<float> PlaceHoldSeconds;
    internal static ConfigEntry<float> ContainerReachMeters;
    internal static ConfigEntry<float> SurfaceReachMeters;
    internal static ConfigEntry<float> SurfaceOffsetMeters;
    internal static ConfigEntry<float> ClearanceSearchMeters;
    internal static ConfigEntry<bool> VerboseLogging;
    internal static ConfigEntry<bool> ShowGhostPreview;
    internal static ConfigEntry<bool> ShowProgressBar;
    internal static ConfigEntry<bool> EnableSurfacePlacement;

    private static readonly string[] Descriptions =
    {
        "瞄准容器的空位，按住此键存入手中的物品。更改游戏的使用键不会影响这个按键。",
        "瞄准要放置的位置，按住此键放下物品。建议与使用键分开设置，避免误用资源包。",
        "按住存入键达到设定时间后，物品会存入容器。设为 0 时按一下即可。",
        "按住放置键达到设定时间后，物品会放在准星指向的位置。",
        "超过这个距离就无法选中容器里的空位。",
        "准星指向的位置超出这个距离时，无法放置物品。",
        "放置时，物品与放置表面至少保持这段距离。",
        "如果物品会与障碍物重叠，就从目标表面向外寻找空位，最多搜索这段距离。",
        "开启后可以把物品放在准星指向的表面上。关闭后，放置键和放置预览都不会生效。",
        "用半透明轮廓预览物品存入或放置后的位置。",
        "显示游戏自带的交互提示和长按进度。",
        "记录存放和放置物品时的详细信息。排查问题时可开启。",
    };

    internal static Harmony HarmonyInstance;
    internal static bool Installed;
    private static GameObject _probeObject;

    private static ConfigReloadGate? _configGate;
    private static bool _configReloadPendingApply;

    internal static void BindConfig(ConfigFile config, ManualLogSource logger)
    {
        Config = config;
        Logger = logger;

        ContainerKey = config.Bind(
            "按键", "容器键", "E",
            Descriptions[0]);
        PlaceKey = config.Bind(
            "按键", "放置键", "G",
            Descriptions[1]);
        ContainerHoldSeconds = config.Bind(
            "交互", "容器按住秒数", 0.4f,
            Descriptions[2]);
        PlaceHoldSeconds = config.Bind(
            "交互", "放置按住秒数", 0.25f,
            Descriptions[3]);
        ContainerReachMeters = config.Bind(
            "交互", "容器可及距离米", 2f,
            Descriptions[4]);
        SurfaceReachMeters = config.Bind(
            "放置", "表面可及距离米", 3f,
            Descriptions[5]);
        SurfaceOffsetMeters = config.Bind(
            "放置", "表面抬升距离米", 0.1f,
            Descriptions[6]);
        ClearanceSearchMeters = config.Bind(
            "放置", "净空搜索距离米", 1f,
            Descriptions[7]);
        EnableSurfacePlacement = config.Bind(
            "放置", "启用表面放置", false,
            Descriptions[8]);
        ShowGhostPreview = config.Bind(
            "反馈", "显示虚影", true,
            Descriptions[9]);
        ShowProgressBar = config.Bind(
            "反馈", "显示进度条", true,
            Descriptions[10]);
        VerboseLogging = config.Bind(
            "诊断", "详细日志", true,
            Descriptions[11]);
    }

    internal static void Install()
    {
        if (Installed) return;
        _configGate = new ConfigReloadGate();
        ApplyKeyBindings();
        SubscribeConfigReload();

        // IL2CPP type registration outlives the scene and all module toggles.
        if (!ClassInjector.IsTypeRegisteredInIl2Cpp(typeof(ResourceContainerSlot))) ClassInjector.RegisterTypeInIl2Cpp<ResourceContainerSlot>();
        if (!ClassInjector.IsTypeRegisteredInIl2Cpp(typeof(PlacementController))) ClassInjector.RegisterTypeInIl2Cpp<PlacementController>();
        if (!ClassInjector.IsTypeRegisteredInIl2Cpp(typeof(UiProbeRunner))) ClassInjector.RegisterTypeInIl2Cpp<UiProbeRunner>();
        _probeObject = new GameObject("HawCore.Inventory.UiProbe");
        Object.DontDestroyOnLoad(_probeObject);
        _probeObject.AddComponent<UiProbeRunner>();

        HarmonyInstance = new Harmony("HawCore.Inventory.DropItemEverywhere");
        HawPatches.PatchNamespace(HarmonyInstance, typeof(Plugin));
        Installed = true;
        RestoreLiveScene();
        ReportUiProbe("load");
        ReportPatchState();
        Logger?.LogInfo($"{PluginInfo.Name} {PluginInfo.Version} loaded (HawCore built-in);"
            + $" container storage key={DropItemKeys.Container}, surface placement key={DropItemKeys.Place},"
            + $" surface placement={(EnableSurfacePlacement.Value ? "enabled" : "disabled by config")}.");
    }

    private static void RestoreLiveScene()
    {
        // Setup has already fired for the current expedition. Future objects use the normal patches.
        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<LocalPlayerAgent>()))
        {
            var player = obj.TryCast<LocalPlayerAgent>();
            if (player != null && player.gameObject.scene.IsValid()) LocalPlayerSetupPatch.Attach(player);
        }
        bool foundContainer = false;
        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<LG_WeakResourceContainer>()))
        {
            var container = obj.TryCast<LG_WeakResourceContainer>();
            if (container == null || !container.gameObject.scene.IsValid()) continue;
            foundContainer = true;
            try { SlotRegistry.CreateSlots(container); }
            catch (Exception ex) { Logger?.LogWarning("Could not restore container slots: " + ex.Message); }
        }
        if (foundContainer) SlotRegistry.RescanAfterRecall();
    }

    private static void ReleaseLiveScene()
    {
        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<PlacementController>()))
        {
            var controller = obj.TryCast<PlacementController>();
            if (controller == null || !controller.gameObject.scene.IsValid()) continue;
            controller.enabled = false;
            Object.Destroy(controller);
        }
        VanillaInteractionGuard.ResetIntent();
        DropPreview.Hide();
        InteractionPrompt.Hide();
        // Detach only our slot markers. A hot toggle is not a level exit: never retire live pickups.
        LeftoverPickupLedger.DiscardPlacements();
        if (SlotRegistry.LevelCleanupInProgress) return;
        try
        {
            SlotRegistry.BeginLevelCleanup();
            SlotRegistry.EndLevelCleanup();
        }
        finally { SlotRegistry.CompleteLevelCleanup(); }
    }

    internal static void Uninstall()
    {
        bool hadScene = Installed;
        Installed = false;
        _configGate = null;
        _configReloadPendingApply = false;
        if (hadScene)
        {
            try { ReleaseLiveScene(); }
            catch (Exception ex) { Logger?.LogWarning("Could not release placement scene: " + ex.Message); }
        }
        try
        {
            if (HarmonyInstance != null)
            {
                HarmonyInstance.UnpatchSelf();
                HarmonyInstance = null;
            }
        }
        catch (Exception exception)
        {
            Logger?.LogWarning("Harmony unpatch failed: " + exception.Message);
        }
        try
        {
            if (_probeObject != null)
            {
                Object.Destroy(_probeObject);
                _probeObject = null;
            }
        }
        catch (Exception exception)
        {
            Logger?.LogWarning("Could not destroy the UI probe object: " + exception.Message);
        }
        try
        {
            if (Config != null) Config.ConfigReloaded -= OnConfigReloaded;
        }
        catch
        {
            // best effort on shutdown
        }
    }

    internal static void Diag(string message)
    {
        if (VerboseLogging == null || VerboseLogging.Value)
        {
            Logger?.LogInfo("[DIAG] " + message);
        }
    }

    private static void ApplyKeyBindings()
    {
        DropItemKeys.Container = (KeyCode)DropPolicy.ResolveKeyCode(
            ContainerKey.Value, (int)DropItemKeys.Container, out bool parsed);
        if (!parsed)
        {
            Logger?.LogWarning($"ContainerKey '{ContainerKey.Value}' is not a recognised key name; keeping "
                + $"{(int)DropItemKeys.Container} ({DropItemKeys.Container}).");
        }
        DropItemKeys.Place = (KeyCode)DropPolicy.ResolveKeyCode(
            PlaceKey.Value, (int)DropItemKeys.Place, out bool parsedPlace);
        if (!parsedPlace)
        {
            Logger?.LogWarning($"PlaceKey '{PlaceKey.Value}' is not a recognised key name; keeping "
                + $"{(int)DropItemKeys.Place} ({DropItemKeys.Place}).");
        }
    }

    private static void SubscribeConfigReload()
    {
        try
        {
            if (Config != null)
            {
                Config.ConfigReloaded += OnConfigReloaded;
            }
            Diag($"config hot reload armed: polling '{SafeConfigPath()}' every "
                + $"{ConfigReloadGate.PollIntervalSeconds:F1}s and listening to ConfigFile.ConfigReloaded.");
        }
        catch (Exception exception)
        {
            Logger?.LogWarning("ConfigFile.ConfigReloaded could not be subscribed; the file poll still applies"
                + " config changes: " + exception);
        }

        ConfigFileStamp stamp = ReadConfigStamp();
        _configGate?.Prime(stamp.Exists, stamp.Length, stamp.WriteTicks);
    }

    internal static void PollConfigReload()
    {
        if (!Installed || Config == null || _configGate == null)
        {
            return;
        }
        try
        {
            if (!_configGate.IsPollDue(Time.realtimeSinceStartup)) return;
            ConfigFileStamp stamp = ReadConfigStamp();
            if (!_configGate.ShouldReload(stamp.Exists, stamp.Length, stamp.WriteTicks)) return;
            ReloadConfigFile();
        }
        catch (Exception exception)
        {
            ReportConfigReloadFailure(exception);
        }
    }

    private static bool ReloadConfigFile()
    {
        _configReloadPendingApply = true;
        try
        {
            Config.Reload();
        }
        catch (Exception exception)
        {
            _configReloadPendingApply = false;
            ReportConfigReloadFailure(exception);
            return false;
        }
        if (_configReloadPendingApply)
        {
            _configReloadPendingApply = false;
            ApplyReloadedConfig();
        }
        return true;
    }

    private static void OnConfigReloaded(object sender, EventArgs e)
    {
        _configReloadPendingApply = false;
        ApplyReloadedConfig();
    }

    private static void ApplyReloadedConfig()
    {
        ApplyKeyBindings();
        ConfigFileStamp stamp = ReadConfigStamp();
        _configGate?.OnReloadSucceeded(stamp.Exists, stamp.Length, stamp.WriteTicks);
        Logger?.LogInfo("[DIAG] config reloaded: " + DescribeConfigValues());
    }

    private static void ReportConfigReloadFailure(Exception exception)
    {
        if (_configGate == null || !_configGate.OnReloadFailed()) return;
        Logger?.LogError("[DIAG] config reload failed; the values that were already in effect stay and the next"
            + " poll retries: " + exception);
    }

    private static string DescribeConfigValues()
    {
        return $"containerKey={ContainerKey.Value}({(int)DropItemKeys.Container} {DropItemKeys.Container})"
            + $" placeKey={PlaceKey.Value}({(int)DropItemKeys.Place} {DropItemKeys.Place})"
            + $" containerHold={ContainerHoldSeconds.Value:F2}s placeHold={PlaceHoldSeconds.Value:F2}s"
            + $" containerReach={ContainerReachMeters.Value:F2}m surfaceReach={SurfaceReachMeters.Value:F2}m"
            + $" surfaceOffset={SurfaceOffsetMeters.Value:F2}m clearanceSearch={ClearanceSearchMeters.Value:F2}m"
            + $" surfacePlacement={EnableSurfacePlacement.Value} ghostPreview={ShowGhostPreview.Value}"
            + $" progressBar={ShowProgressBar.Value} verboseLogging={VerboseLogging.Value}.";
    }

    private static string SafeConfigPath()
    {
        try
        {
            return Config == null ? "<no config>" : Config.ConfigFilePath;
        }
        catch (Exception exception)
        {
            return "<" + exception.GetType().Name + ">";
        }
    }

    private static ConfigFileStamp ReadConfigStamp()
    {
        try
        {
            string path = Config?.ConfigFilePath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return default;
            var info = new FileInfo(path);
            return new ConfigFileStamp(true, info.Length, info.LastWriteTimeUtc.Ticks);
        }
        catch (Exception)
        {
            return default;
        }
    }

    private readonly struct ConfigFileStamp
    {
        internal readonly bool Exists;
        internal readonly long Length;
        internal readonly long WriteTicks;

        internal ConfigFileStamp(bool exists, long length, long writeTicks)
        {
            Exists = exists;
            Length = length;
            WriteTicks = writeTicks;
        }
    }

    private static void ReportPatchState()
    {
        try
        {
            Diag("patch state: " + PatchState("container.Setup", AccessTools.Method(typeof(LG_WeakResourceContainer), "Setup"))
                + " | " + PatchState("pickup.Setup", AccessTools.Method(typeof(LG_PickupItem_Sync), "Setup"))
                + " | " + PatchState("pickup.OnStateChange", AccessTools.Method(typeof(LG_PickupItem_Sync), "OnStateChange"))
                + " | " + PatchState("storage.SpawnContent", AccessTools.Method(typeof(LG_ResourceContainer_Storage), "SpawnContent"))
                + " | " + PatchState("player.Setup", AccessTools.Method(typeof(LocalPlayerAgent), "Setup"))
                + " | " + PatchState("playerInteraction.UpdateWorldInteractions", AccessTools.Method(typeof(PlayerInteraction), "UpdateWorldInteractions"))
                + " | " + PatchState("pack.UpdateInteraction", AccessTools.Method(typeof(ResourcePackFirstPerson), "UpdateInteraction"))
                + " | " + PatchState("syncManager.OnRecallDone", AccessTools.Method(typeof(SNet_SyncManager), "OnRecallDone"))
                + " | " + PatchState("global.OnLevelCleanup", AccessTools.Method(typeof(Globals.Global), "OnLevelCleanup")));
        }
        catch (Exception exception)
        {
            Logger?.LogError("Failed to report patch state: " + exception);
        }
        Diag("engine input probe: GetKey reachable=" + DropItemKeys.Probe()
            + $" container({DropItemKeys.Container})={DropItemKeys.IsHeld(DropItemKeys.Container)}"
            + $" place({DropItemKeys.Place})={DropItemKeys.IsHeld(DropItemKeys.Place)}");
    }

    private static string PatchState(string name, MethodBase method)
    {
        if (method == null) return name + "=missing";
        Patches patches = Harmony.GetPatchInfo(method);
        if (patches == null) return name + "=unpatched";
        return name + $"=pre:{patches.Prefixes.Count},post:{patches.Postfixes.Count}";
    }

    internal static void ReportUiProbe(string stage)
    {
        try
        {
            string layer = "unavailable";
            try
            {
                layer = GuiManager.InteractionLayer == null ? "null" : "present";
            }
            catch (Exception exception)
            {
                layer = "<" + exception.GetType().Name + ">";
            }
            Diag($"ui probe ({stage}): interactionLayer={layer}"
                + $" dropText='{ProbeText(864u)}' buttonText='{ProbeText(827u)}'"
                + $" previewPrefabs={ProbePreviewPrefabs()} useBinding='{ProbeBinding()}'");
        }
        catch (Exception exception)
        {
            Logger?.LogError($"UI probe ({stage}) failed: " + exception);
        }
    }

    private static string ProbeText(uint textId)
    {
        try
        {
            string value = Text.Get(textId);
            return string.IsNullOrEmpty(value) ? "<empty>" : value;
        }
        catch (Exception exception)
        {
            return "<" + exception.GetType().Name + ">";
        }
    }

    private static string ProbeBinding()
    {
        try
        {
            string name = InputMapper.GetBindingName(InputAction.Use);
            return string.IsNullOrEmpty(name) ? "<empty>" : name;
        }
        catch (Exception exception)
        {
            return "<" + exception.GetType().Name + ">";
        }
    }

    private static int ProbePreviewPrefabs()
    {
        try
        {
            Il2CppReferenceArray<Il2CppSystem.Collections.Generic.Dictionary<uint, Il2CppSystem.Collections.Generic.List<GameObject>>> modes = ItemSpawnManager.m_loadedPrefabsPerItemMode;
            if (modes == null || modes.Length <= 2 || modes[2] == null) return -1;
            return modes[2].Count;
        }
        catch (Exception exception)
        {
            Logger?.LogError("Preview prefab probe failed: " + exception);
            return -2;
        }
    }
}
