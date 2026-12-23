using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace HawCore;

/// Module registrar for the shared networking layer. The generic API types (HawLobbySharingSession, HawShareGate,
/// HawPeerWireGate, HawPublishLedger, HawPeerRetryTable, SteamHawLobbyBackend, SteamHawP2PChannel) are compiled into
/// HawCore.dll for any consumer; this registrar owns the module entry (id Sharing, category 辅助, default on) and
/// installs the single Steam P2P session-request forwarding patch only while the module is active. The patch is
/// applied by exact patch class (<see cref="HawSteamSessionRequestPatch"/>), never by namespace scan: the anchor
/// lives in namespace HawCore, whose namespace also holds SnetTransport.ReceivePatch and other core patches.
/// </summary>
public sealed class SharingModuleRegistrar : IHawModule
{
    public void Register()
    {
        HawModule module = HawSettings.Register(
            "Sharing",
            "共享网络",
            "辅助",
            "通用 Steam 大厅能力发现、逐队友握手、会话收发与门控，供 ItemMarkerProMax 等外部模组复用；关闭时不安装 P2P 会话请求转发补丁，ItemMarkerProMax 的会话共享也不启动（不发布、不收发、不接受会话请求，本地标记不受影响）。",
            true,
            restartRequired: false);
        HawSharingModule.Initialize(module);
    }
}

/// <summary>Runtime state of the Sharing module: active flag and the Harmony instance that owns its patch.</summary>
public static class HawSharingModule
{
    internal const string HarmonyId = "HawChow.HawCore.Sharing";

    private static readonly System.Func<Harmony, System.Type, System.Collections.Generic.List<System.Reflection.MethodInfo>> DefaultPatchClass =
        (owner, patchClass) => owner.CreateClassProcessor(patchClass).Patch();

    private static Harmony? harmony;

    /// <summary>Test seam: applies exactly the given patch class. Production uses the single-class Harmony processor.</summary>
    internal static System.Func<Harmony, System.Type, System.Collections.Generic.List<System.Reflection.MethodInfo>> PatchClass = DefaultPatchClass;

    /// <summary>The registered module entry, or null before registration.</summary>
    public static HawModule? Module { get; private set; }

    /// <summary>True when the module is active (registered and currently enabled) and the forwarding patch is installed.</summary>
    public static bool Active { get; private set; }

    private static bool shutdownRegistered;

    internal static void Initialize(HawModule module)
    {
        Module = module;
        // The unload callback is registered even when the module is disabled at startup or the patch fails, so
        // Active/Module are always cleared by the core teardown; it is registered at most once per registration.
        if (!shutdownRegistered)
        {
            HawSettings.OnUnload(Shutdown);
            shutdownRegistered = true;
            module.BindRuntime(() =>
            {
                if (!Install()) throw new InvalidOperationException("Sharing forwarding patch unavailable");
            }, Stop);
        }
    }

    /// <summary>
    /// Installs only <see cref="HawSteamSessionRequestPatch"/>. Never scans a namespace and never touches any other
    /// patch class in HawCore (SnetTransport.ReceivePatch, SettingsUI, ...). A failed or empty apply is reported.
    /// </summary>
    internal static bool Install()
    {
        if (Active)
            return true;

        Harmony? owner = null;
        try
        {
            owner = new Harmony(HarmonyId);
            System.Collections.Generic.List<System.Reflection.MethodInfo>? patched = PatchClass(owner, typeof(HawSteamSessionRequestPatch));
            if (patched == null || patched.Count == 0)
            {
                HawSettings.ReportError("[HawCore] Sharing patch class 'HawCore.HawSteamSessionRequestPatch' applied no patches; check its [HarmonyPatch] target.");
                owner.UnpatchSelf();
                return false;
            }

            harmony = owner;
            Active = true;
            return true;
        }
        catch (Exception ex)
        {
            HawSettings.ReportError($"[HawCore] Sharing patch could not be applied: {ex.GetType().Name}: {ex.Message}");
            try
            {
                owner?.UnpatchSelf();
            }
            catch
            {
                // Rollback must never throw into module registration.
            }

            return false;
        }
    }

    private static void Shutdown()
    {
        shutdownRegistered = false;
        Stop();
        Module = null;
    }

    private static void Stop()
    {
        Active = false;
        try
        {
            harmony?.UnpatchSelf();
        }
        catch
        {
            // Unloading must never throw into the core teardown.
        }

        harmony = null;
    }

    /// <summary>Test isolation: restores the production seam and clears state.</summary>
    internal static void ResetForTests()
    {
        Shutdown();
        PatchClass = DefaultPatchClass;
        HawSettings.ResetForTests();
    }
}
