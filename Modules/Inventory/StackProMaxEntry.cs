using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using HawCore;
using Player;
using SNetwork;

namespace HawChow.StackProMax;

/// <summary>
/// Adapted entry of StackProMax 1.3.10 (the active Gale release line) for the HawCore Inventory module.
/// Keeps the host-authoritative pickup stacking, the per-kind switches and the 1.3.10 consumption seam,
/// but drops the standalone BasePlugin / [BepInPlugin] / Harmony.PatchAll. Config is bound to the HawCore
/// module config file and only this namespace is patched through <c>HawPatches.PatchNamespace</c>.
/// </summary>
internal static class Plugin
{
    internal static ManualLogSource PluginLog;
    internal static ConfigFile Config;
    internal static ConfigEntry<bool> ResourcePacksEnabled;
    internal static ConfigEntry<int> ResourcePackStackLimit;
    internal static ConfigEntry<bool> ConsumablesEnabled;
    internal static ConfigEntry<int> ConsumableStackLimit;

    private static readonly string[] Descriptions =
    {
        "允许主机把拾取到的资源包并入已有的同类资源包堆。关闭后不再合并资源包，也不会改动已携带的数量。",
        "单个资源包堆最多能放几次使用（次数/口）。1 次 = 20 单位资源包弹药，默认 6 次 = 120 单位（1.2 个整包）。调小上限不会销毁已携带的弹药。",
        "允许主机把拾取到的消耗品并入已有的同类消耗品堆。关闭后不再合并消耗品，也不会改动已携带的数量。",
        "同一类消耗品最多能叠几个。默认 6 个；调小上限不会销毁已携带的消耗品。",
    };

    internal static Harmony HarmonyInstance;
    internal static bool Installed;

    private static string _appliedConfigHash;
    private static bool _masterReadWarningLogged;
    private static bool _stackErrorLogged;

    internal static void BindConfig(ConfigFile config, ManualLogSource logger)
    {
        Config = config;
        PluginLog = logger;

        ResourcePacksEnabled = config.Bind(
            "资源包", "启用资源包堆叠", true,
            Descriptions[0]);
        ResourcePackStackLimit = config.Bind(
            "资源包", "资源包最大堆叠次数", StackPolicy.DefaultStackLimit,
            new ConfigDescription(Descriptions[1], new AcceptableValueRange<int>(1, StackPolicy.MaximumStackLimit)));
        ConsumablesEnabled = config.Bind(
            "消耗品", "启用消耗品堆叠", true,
            Descriptions[2]);
        ConsumableStackLimit = config.Bind(
            "消耗品", "消耗品最大堆叠数量", StackPolicy.DefaultStackLimit,
            new ConfigDescription(Descriptions[3], new AcceptableValueRange<int>(1, StackPolicy.MaximumStackLimit)));
    }

    internal static void Install()
    {
        if (Installed) return;
        _appliedConfigHash = TryHashConfig(out _, out _) ? HashConfigFile() : string.Empty;

        HarmonyInstance = new Harmony("HawCore.Inventory.StackProMax");
        try
        {
            HawPatches.PatchNamespace(HarmonyInstance, typeof(Plugin));
        }
        catch (Exception error)
        {
            throw new InvalidOperationException("StackProMax patches could not be installed: " + error.Message, error);
        }

        MethodBase attemptInteract = AccessTools.Method(
            typeof(LevelGeneration.LG_PickupItem_Sync),
            nameof(LevelGeneration.LG_PickupItem_Sync.AttemptInteract));
        if (attemptInteract == null || !HasOwnPatch(HarmonyInstance, attemptInteract))
        {
            throw new InvalidOperationException("Required host pickup stacking patch was not installed.");
        }

        // 1.3.10 registers exactly one consumption seam entry (one prefix and one postfix) on
        // PlayerAmmoStorage.UpdateBulletsInPack. Prove that at load time so a half-installed seam cannot look healthy.
        MethodBase consumptionSeam = AccessTools.Method(typeof(PlayerAmmoStorage), "UpdateBulletsInPack");
        if (consumptionSeam == null || !HasOwnPatch(HarmonyInstance, consumptionSeam)
            || !HasSingleConsumptionEntry(consumptionSeam))
        {
            throw new InvalidOperationException(
                "Required native consumption seam patch was not installed as one prefix/postfix pair.");
        }

        Installed = true;
        PluginLog?.LogInfo($"{PluginInfo.Name} {PluginInfo.Version} loaded (HawCore built-in); host-authoritative pickup"
            + $" stacking active; resource packs={ResourcePacksEnabled.Value}, limit={ResourcePackStackLimit.Value};"
            + $" consumables={ConsumablesEnabled.Value}, limit={ConsumableStackLimit.Value}; native consumption seam"
            + " hooked once (ammo types 3/5); config hot reload checks the stable cfg before each host pickup interaction.");
    }

    internal static void Uninstall()
    {
        if (!Installed && HarmonyInstance == null) return;
        Installed = false;
        try
        {
            HarmonyInstance?.UnpatchSelf();
        }
        catch (Exception error)
        {
            PluginLog?.LogWarning("Harmony unpatch failed: " + error.Message);
        }
        HarmonyInstance = null;
    }

    internal static bool IsHost()
    {
        try
        {
            return SNet.IsMaster;
        }
        catch (Exception error)
        {
            if (!_masterReadWarningLogged)
            {
                _masterReadWarningLogged = true;
                PluginLog?.LogWarning("SNet.IsMaster could not be read; stacking remains disabled on this peer: " + error.Message);
            }
            return false;
        }
    }

    internal static void TryReloadConfig()
    {
        if (Config == null) return;
        try
        {
            if (!TryHashConfig(out string hash, out long lastWriteUtcTicks)) return;
            long ticks = DateTime.UtcNow.Ticks;
            if (!ConfigReloadPolicy.ShouldReload(_appliedConfigHash, hash, lastWriteUtcTicks, ticks)) return;
            Config.Reload();
            _appliedConfigHash = HashConfigFile();
            PluginLog?.LogInfo($"Config hot-reloaded: resource packs={ResourcePacksEnabled.Value}/{ResourcePackStackLimit.Value};"
                + $" consumables={ConsumablesEnabled.Value}/{ConsumableStackLimit.Value}.");
        }
        catch (Exception error)
        {
            PluginLog?.LogWarning("Config hot reload failed; previous values remain in use: " + error.Message);
        }
    }

    internal static void LogWarningOnce(string message)
    {
        if (_stackErrorLogged) return;
        _stackErrorLogged = true;
        PluginLog?.LogWarning(message);
    }

    private static bool HasOwnPatch(Harmony harmony, MethodBase target)
    {
        foreach (MethodBase patchedMethod in harmony.GetPatchedMethods())
        {
            if (patchedMethod == target) return true;
        }
        return false;
    }

    private static bool HasSingleConsumptionEntry(MethodBase target)
    {
        Patches patches = Harmony.GetPatchInfo(target);
        if (patches == null) return false;
        int ownPrefixes = 0;
        foreach (Patch patch in patches.Prefixes)
        {
            if (patch.owner == HarmonyInstance?.Id) ownPrefixes++;
        }
        int ownPostfixes = 0;
        foreach (Patch patch in patches.Postfixes)
        {
            if (patch.owner == HarmonyInstance?.Id) ownPostfixes++;
        }
        return ownPrefixes == 1 && ownPostfixes == 1;
    }

    private static bool TryHashConfig(out string hash, out long lastWriteUtcTicks)
    {
        hash = string.Empty;
        lastWriteUtcTicks = 0;
        string path = Config == null ? string.Empty : Config.ConfigFilePath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        FileInfo before = new FileInfo(path);
        before.Refresh();
        byte[] bytes = File.ReadAllBytes(path);
        FileInfo after = new FileInfo(path);
        after.Refresh();
        if (!after.Exists || before.Length != after.Length
            || before.LastWriteTimeUtc.Ticks != after.LastWriteTimeUtc.Ticks || bytes.Length != after.Length)
        {
            return false;
        }
        hash = Convert.ToHexString(SHA256.HashData(bytes));
        lastWriteUtcTicks = after.LastWriteTimeUtc.Ticks;
        return true;
    }

    private static string HashConfigFile()
    {
        return TryHashConfig(out string hash, out _) ? hash : string.Empty;
    }
}
