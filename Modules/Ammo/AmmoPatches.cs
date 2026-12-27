using System;
using System.Collections.Generic;
using System.Reflection;
using GameData;
using Gear;
using HarmonyLib;
using Player;
using SNetwork;

namespace HawCore.Ammo;

/// <summary>
/// Runtime state created by <see cref="AmmoPatches.ReceivePrefix"/>. It remembers exactly what was
/// changed so Postfix and Finalizer can restore the original AmmoMaxCap values even if the native
/// ReceiveAmmoGive throws.
/// </summary>
internal sealed class BalanceRestoreState
{
    public AmmoCallGate Gate = null!;
    public AmmoRestorePlan Plan = new();
    public PlayerAmmoStorage? Storage;
    public InventorySlotAmmo? StandardAmmo;
    public InventorySlotAmmo? SpecialAmmo;
    public float StandardOriginalCap;
    public float SpecialOriginalCap;
    public bool HasStandardSlot;
    public bool HasSpecialSlot;
    public bool Restored;
    public int DiagnosticEvent;
}

internal static class AmmoPatches
{
    public const string HarmonyId = "HawCore.Ammo.ReceiveAmmoGiveFix";

    [ThreadStatic]
    private static AmmoCallGate? receiveGate;

    [ThreadStatic]
    private static AmmoCallGate? giveGate;

    public static MethodBase? ReceiveTargetMethod;

    /// <summary>测试接缝：替换真实 Harmony 补丁安装，记录安装/卸载调用。</summary>
    internal static Action<Harmony, Type> PatchInstaller = HawPatches.PatchNamespace;

    /// <summary>测试接缝：替换资源站可选反射补丁安装；返回 true 表示已装。</summary>
    internal static Func<Harmony, bool> StationPatchInstaller = AmmoStationAdapter.TryInstallReplenishPatch;

    /// <summary>测试接缝：替换 Hikaria 同类补丁检测，默认读 Harmony 元数据。</summary>
    internal static Func<bool>? HikariaDetectorForTests;

    private static AmmoCallGate ReceiveGate => receiveGate ??= new AmmoCallGate();
    private static AmmoCallGate GiveGate => giveGate ??= new AmmoCallGate();

    private static Harmony? harmony;
    private static bool stationPatched;
    private static bool hikariaWarned;

    internal static bool Installed => harmony != null;

    internal static bool StationPatched => stationPatched;

    internal static int ReceiveGateDepth => ReceiveGate.Depth;

    internal static int GiveGateDepth => GiveGate.Depth;

    internal static void Install(BepInEx.Configuration.ConfigFile config, BepInEx.Logging.ManualLogSource? log)
    {
        if (harmony != null)
        {
            return;
        }

        AmmoLog.Attach(log);
        AmmoStationTracker.Reset();
        AmmoStationAdapter.ResetState();

        Harmony created;
        try
        {
            created = new Harmony(HarmonyId);
        }
        catch (Exception ex)
        {
            AmmoLog.ErrorOnce("Harmony 实例创建失败: " + ex.GetType().Name + ": " + ex.Message);
            return;
        }

        try
        {
            PatchInstaller(created, typeof(ReceiveAmmoGiveFixRegistrar));
        }
        catch (Exception ex)
        {
            try { created.UnpatchSelf(); } catch { }
            AmmoLog.ErrorOnce("安装 ReceiveAmmoGive 补丁失败: " + ex.GetType().Name + ": " + ex.Message);
            return;
        }

        harmony = created;
        ReceiveTargetMethod = TryFindReceiveTarget();
        hikariaWarned = false;
        AmmoStationAdapter.HookAssemblyLoad();
        TryEnsureStationPatched("安装时");
    }

    /// <summary>
    /// Fusion 弹药站的可选反射补丁与 Hikaria 兼容性无关：即使同时装了 Hikaria.Core，资源站
    /// 预裁剪补回也必须生效（Hikaria 只补 ReceiveAmmoGive 接收端）。Fusion 可能晚于本模块加载，
    /// 因此每次进入 GiveAmmoRel 前都在主线程重试一次，直到找到并装上为止。
    /// </summary>
    internal static bool TryEnsureStationPatched(string reason)
    {
        var current = harmony;
        if (current == null || stationPatched)
        {
            return stationPatched;
        }

        try
        {
            if (!AmmoStationAdapter.EnsureResolved())
            {
                return false;
            }

            stationPatched = StationPatchInstaller(current);
            if (stationPatched)
            {
                AmmoLog.Info("已发现 LEGACY/Fusion 弹药站并安装可选补丁（" + reason + "）：仅主机本人使用时处理预裁剪；客机及远端玩家无此能力。");
            }
        }
        catch (Exception ex)
        {
            AmmoLog.WarnOnce("安装资源站反射补丁失败（" + reason + "）: " + ex.GetType().Name + ": " + ex.Message);
        }

        return stationPatched;
    }

    internal static void Uninstall()
    {
        var current = harmony;
        harmony = null;
        stationPatched = false;
        hikariaWarned = false;
        if (current != null)
        {
            try { current.UnpatchSelf(); } catch { }
        }

        AmmoStationTracker.Reset();
        AmmoStationAdapter.UnhookAssemblyLoad();
        AmmoStationAdapter.ResetState();
        AmmoLog.Detach();
    }

    public static void ReceivePrefix(ref pAmmoGive __0, out BalanceRestoreState? __state)
    {
        __state = null;
        var gate = ReceiveGate;
        if (!gate.TryEnter())
        {
            return;
        }

        BalanceRestoreState? state = null;
        int trace = 0;
        try
        {
            if (IsHikariaOriginalPatchActive())
            {
                if (!hikariaWarned)
                {
                    hikariaWarned = true;
                    AmmoLog.WarnOnce("检测到 Hikaria 同类 ReceiveAmmoGiveFix 补丁，本机接收端修复退让以避免重复补给。");
                }

                if (AmmoLog.DiagnosticEnabled)
                {
                    // Resolve only for diagnostic local attribution; keep old early-return behavior.
                    try
                    {
                        var otherTarget = __0.targetPlayer;
                        if (otherTarget.TryGetPlayer(out SNet_Player? other) && other != null && other.IsLocal)
                        {
                            int delegated = AmmoLog.TryDiagnosticEvent();
                            if (delegated != 0) AmmoLog.Trace(delegated, $"receive local skip=hikaria-active");
                        }
                    }
                    catch { }
                }
                gate.Exit();
                return;
            }

            var target = __0.targetPlayer;
            if (!target.TryGetPlayer(out SNet_Player? player) || player == null || !player.IsLocal)
            {
                gate.Exit();
                return;
            }

            trace = AmmoLog.TryDiagnosticEvent();
            var backpack = PlayerBackpackManager.LocalBackpack;
            if (backpack == null)
            {
                if (trace != 0) AmmoLog.Trace(trace, $"receive local skip=no-backpack");
                gate.Exit();
                return;
            }

            var storage = backpack.AmmoStorage;
            if (storage == null)
            {
                if (trace != 0) AmmoLog.Trace(trace, $"receive local skip=no-storage");
                gate.Exit();
                return;
            }

            var standardAmmo = storage.StandardAmmo;
            var specialAmmo = storage.SpecialAmmo;
            if (standardAmmo == null || specialAmmo == null)
            {
                if (trace != 0) AmmoLog.Trace(trace, $"receive local skip=no-ammo-pools");
                gate.Exit();
                return;
            }

            var slot1 = (InventorySlot)1;
            var slot2 = (InventorySlot)2;
            var hasItem1 = TryReadItem(backpack, slot1, out var item1);
            var hasItem2 = TryReadItem(backpack, slot2, out var item2);
            var standardState = ReadSlotState(item1, standardAmmo);
            var specialState = ReadSlotState(item2, specialAmmo);

            var playerData = GameDataBlockBase<PlayerDataBlock>.GetBlock(1u);
            if (playerData == null)
            {
                if (trace != 0) AmmoLog.Trace(trace, $"receive local skip=no-player-data");
                gate.Exit();
                return;
            }

            var input = new AmmoBalanceInput(
                playerData.AmmoStandardResourcePackMaxCap,
                playerData.AmmoSpecialResourcePackMaxCap,
                __0.ammoStandardRel,
                __0.ammoSpecialRel,
                __0.ammoClassRel,
                standardState,
                specialState);
            var result = AmmoBalancePolicy.Evaluate(input);

            state = new BalanceRestoreState
            {
                Gate = gate,
                Storage = storage,
                StandardAmmo = standardAmmo,
                SpecialAmmo = specialAmmo,
                StandardOriginalCap = standardAmmo.AmmoMaxCap,
                SpecialOriginalCap = specialAmmo.AmmoMaxCap,
                HasStandardSlot = hasItem1,
                HasSpecialSlot = hasItem2,
                DiagnosticEvent = trace
            };

            if (hasItem1 && result.StandardMaxCapDelta != 0f)
            {
                state.Plan.MarkWritten(1, state.StandardOriginalCap);
                standardAmmo.AmmoMaxCap = state.StandardOriginalCap + result.StandardMaxCapDelta;
            }

            if (hasItem2 && result.SpecialMaxCapDelta != 0f)
            {
                state.Plan.MarkWritten(2, state.SpecialOriginalCap);
                specialAmmo.AmmoMaxCap = state.SpecialOriginalCap + result.SpecialMaxCapDelta;
            }

            if (result.Changed)
            {
                __0.ammoStandardRel = result.StandardRel;
                __0.ammoSpecialRel = result.SpecialRel;
            }

            if (trace != 0)
            {
                AmmoLog.Trace(trace, $"receive local apply slots={standardState.HasWeapon}/{specialState.HasWeapon} reserve={standardState.AmmoInPack:R}/{specialState.AmmoInPack:R} cap={state.StandardOriginalCap:R}/{state.SpecialOriginalCap:R} clip={standardState.Clip}/{standardState.ClipSize},{specialState.Clip}/{specialState.ClipSize} pool={input.StandardPoolMaxCap:R}/{input.SpecialPoolMaxCap:R} rel-before={input.StandardRel:R}/{input.SpecialRel:R} rel-after={result.StandardRel:R}/{result.SpecialRel:R} temp-delta={result.StandardMaxCapDelta:R}/{result.SpecialMaxCapDelta:R} surplus={result.StandardSurplus:R}/{result.SpecialSurplus:R} changed={result.Changed}");
            }

            // ClassRel is deliberately left untouched (result.ClassRel == __0.ammoClassRel).
            __state = state;
        }
        catch (Exception ex)
        {
            if (trace != 0) AmmoLog.Trace(trace, $"receive local skip=prefix-error");
            AmmoLog.ErrorOnce("ReceiveAmmoGive prefix failed: " + ex.GetType().Name + ": " + ex.Message);
            if (state != null)
            {
                Restore(state);
            }
            else
            {
                gate.Exit();
            }

            __state = null;
        }
    }

    public static void ReceivePostfix(BalanceRestoreState? __state)
    {
        Restore(__state);
    }

    public static Exception? ReceiveFinalizer(Exception __exception, BalanceRestoreState? __state)
    {
        Restore(__state);
        return __exception;
    }

    public static void GivePrefix(
        PlayerAgent __instance,
        PlayerAgent __0,
        ref float __1,
        ref float __2,
        ref float __3)
    {
        // ReferenceEquals avoids UnityEngine.Object's overloaded null check, which forces IL2CPP
        // static initialization and would throw before the runtime exists (e.g. early startup/tests).
        if (!ReferenceEquals(__0, null) || ReferenceEquals(__instance, null))
        {
            if (AmmoLog.DiagnosticEnabled && !ReferenceEquals(__instance, null))
            {
                try
                {
                    var owner = __instance.Owner;
                    if (!ReferenceEquals(owner, null) && owner.IsLocal)
                    {
                        int packTrace = AmmoLog.TryDiagnosticEvent();
                        if (packTrace != 0) AmmoLog.Trace(packTrace, $"give local pack rel={__1:R}/{__2:R}; sender pass-through");
                    }
                }
                catch { }
            }
            return;
        }

        var gate = GiveGate;
        if (!gate.TryEnter())
        {
            return;
        }

        try
        {
            var owner = __instance.Owner;
            if (ReferenceEquals(owner, null) || !owner.IsLocal)
            {
                // Preserve Hikaria's non-local receiver policy: this process does not rewrite the
                // share sent to a remote player; that player's local ReceiveAmmoGive handles it.
                return;
            }

            int stationTrace = AmmoLog.TryDiagnosticEvent();
            // Fusion may load after this module (or after a map load); retry the optional station
            // patch here on the main thread while a local ammo station call is going through.
            TryEnsureStationPatched("运行时重试");

            var maybeContext = AmmoStationAdapter.TryTakeContext(__instance);
            if (!maybeContext.HasValue)
            {
                if (stationTrace != 0) AmmoLog.Trace(stationTrace, $"give local giver-null skip=no-station-context rel={__1:R}/{__2:R}");
                return;
            }

            var result = AmmoBalancePolicy.RescueStationEfficiency(
                maybeContext,
                __1,
                __2);
            if (stationTrace != 0) AmmoLog.Trace(stationTrace, $"give local station rel-before={__1:R}/{__2:R} rel-after={result.StandardRel:R}/{result.SpecialRel:R} moved={result.StandardTransferred:R}/{result.SpecialTransferred:R} changed={result.Changed}");
            if (!result.Changed)
            {
                return;
            }

            __1 = result.StandardRel;
            __2 = result.SpecialRel;
            // __3 (class ammo) is intentionally untouched.
        }
        catch (Exception ex)
        {
            AmmoLog.ErrorOnce("GiveAmmoRel prefix failed: " + ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            gate.Exit();
        }
    }

    internal static bool IsHikariaOriginalPatchActive()
    {
        var detector = HikariaDetectorForTests;
        if (detector != null)
        {
            try
            {
                return detector();
            }
            catch
            {
                return false;
            }
        }

        var target = ReceiveTargetMethod;
        if (target == null)
        {
            return false;
        }

        try
        {
            var info = Harmony.GetPatchInfo(target);
            if (info == null)
            {
                return false;
            }

            if (ContainsHikaria(info.Prefixes) || ContainsHikaria(info.Postfixes))
            {
                return true;
            }
        }
        catch
        {
            // If Harmony metadata cannot be read, keep our own path; the gate still prevents nesting.
        }

        return false;
    }

    private static bool ContainsHikaria(IEnumerable<Patch> patches)
    {
        foreach (var patch in patches)
        {
            if (string.Equals(patch.owner, HarmonyId, StringComparison.Ordinal))
            {
                continue;
            }

            var method = patch.PatchMethod;
            if (method?.DeclaringType != null &&
                AmmoCompatibility.IsHikariaReceiveAmmoFixTypeName(method.DeclaringType.FullName))
            {
                return true;
            }
        }

        return false;
    }

    private static MethodBase? TryFindReceiveTarget()
    {
        try
        {
            return AccessTools.Method(typeof(PlayerBackpackManager), nameof(PlayerBackpackManager.ReceiveAmmoGive), new[] { typeof(pAmmoGive) });
        }
        catch
        {
            return null;
        }
    }

    private static bool TryReadItem(PlayerBackpack backpack, InventorySlot slot, out BackpackItem? item)
    {
        item = null;
        try
        {
            if (backpack.TryGetBackpackItem(slot, out BackpackItem found) && found != null)
            {
                item = found;
            }
        }
        catch (Exception ex)
        {
            AmmoLog.ErrorOnce("could not read backpack slot " + slot + ": " + ex.GetType().Name + ": " + ex.Message);
        }

        return item != null;
    }

    private static AmmoSlotState ReadSlotState(BackpackItem? item, InventorySlotAmmo ammo)
    {
        if (item == null || item.Instance == null)
        {
            return AmmoSlotState.Missing;
        }

        try
        {
            var weapon = item.Instance.TryCast<BulletWeapon>();
            if (weapon == null)
            {
                return AmmoSlotState.Missing;
            }

            var equippable = (ItemEquippable)weapon;
            var archetype = equippable.ArchetypeData;
            if (archetype == null)
            {
                return AmmoSlotState.Missing;
            }

            return new AmmoSlotState(
                hasWeapon: true,
                ammo.AmmoMaxCap,
                ammo.AmmoInPack,
                equippable.ClipSize,
                weapon.m_clip,
                archetype.CostOfBullet);
        }
        catch (Exception ex)
        {
            AmmoLog.ErrorOnce("could not read weapon slot: " + ex.GetType().Name + ": " + ex.Message);
            return AmmoSlotState.Missing;
        }
    }

    private static void Restore(BalanceRestoreState? state)
    {
        if (state == null)
        {
            return;
        }

        if (state.Restored)
        {
            return;
        }

        state.Restored = true;
        try
        {
            state.Plan.Restore((slot, originalCap) =>
            {
                var ammo = slot == 1 ? state.StandardAmmo : state.SpecialAmmo;
                if (ammo == null)
                {
                    return;
                }

                try
                {
                    ammo.AmmoMaxCap = originalCap;
                }
                catch (Exception ex)
                {
                    AmmoLog.ErrorOnce("could not restore AmmoMaxCap for slot " + slot + ": " +
                                      ex.GetType().Name + ": " + ex.Message);
                }
            });

            if (state.Storage != null)
            {
                if (state.HasStandardSlot)
                {
                    try
                    {
                        state.Storage.UpdateSlotAmmoUI((InventorySlot)1);
                    }
                    catch (Exception ex)
                    {
                        AmmoLog.ErrorOnce("could not refresh standard ammo UI: " + ex.GetType().Name + ": " + ex.Message);
                    }
                }

                if (state.HasSpecialSlot)
                {
                    try
                    {
                        state.Storage.UpdateSlotAmmoUI((InventorySlot)2);
                    }
                    catch (Exception ex)
                    {
                        AmmoLog.ErrorOnce("could not refresh special ammo UI: " + ex.GetType().Name + ": " + ex.Message);
                    }
                }
            }
        }
        finally
        {
            if (state.DiagnosticEvent != 0)
            {
                try
                {
                    var std = state.StandardAmmo?.AmmoMaxCap;
                    var sp = state.SpecialAmmo?.AmmoMaxCap;
                    AmmoLog.Trace(state.DiagnosticEvent, $"receive local restore cap-now={std:R}/{sp:R} original={state.StandardOriginalCap:R}/{state.SpecialOriginalCap:R} verified={std == state.StandardOriginalCap && sp == state.SpecialOriginalCap} reserve-now={state.StandardAmmo?.AmmoInPack:R}/{state.SpecialAmmo?.AmmoInPack:R}");
                }
                catch { /* A diagnostic read failure must never interfere with gate cleanup. */ }
            }
            state.Gate.Exit();
        }
    }
}

/// <summary>
/// ReceiveAmmoGive 接收端补丁（本模块唯一主补丁）。方法体仍由原版执行一次；
/// 只在 Hikaria 同类补丁不存在时生效，Postfix 与 Finalizer 共用幂等还原。
/// </summary>
[HarmonyPatch(typeof(PlayerBackpackManager), nameof(PlayerBackpackManager.ReceiveAmmoGive))]
internal static class ReceiveAmmoGivePatch
{
    [HarmonyPrefix]
    private static void Prefix(ref pAmmoGive __0, out BalanceRestoreState? __state)
    {
        AmmoPatches.ReceivePrefix(ref __0, out __state);
    }

    [HarmonyPostfix]
    private static void Postfix(BalanceRestoreState? __state)
    {
        AmmoPatches.ReceivePostfix(__state);
    }

    [HarmonyFinalizer]
    private static Exception? Finalizer(Exception __exception, BalanceRestoreState? __state)
    {
        return AmmoPatches.ReceiveFinalizer(__exception, __state);
    }
}

/// <summary>
/// GiveAmmoRel 发送端补丁：只处理 giverAgent == null（非资源包直接来源、即资源站）的本机接收者，
/// 把资源站被地图上限预裁剪掉的效率补到另一槽。用反射定位目标，避免依赖签名细节。
/// </summary>
[HarmonyPatch]
internal static class GiveAmmoRelPatch
{
    private static MethodBase? TargetMethod()
    {
        try
        {
            var methods = typeof(PlayerAgent).GetMethods(BindingFlags.Public | BindingFlags.Instance);
            foreach (var method in methods)
            {
                if (!string.Equals(method.Name, nameof(PlayerAgent.GiveAmmoRel), StringComparison.Ordinal))
                {
                    continue;
                }

                var parameters = method.GetParameters();
                if (parameters.Length == 4 &&
                    parameters[0].ParameterType == typeof(PlayerAgent) &&
                    parameters[1].ParameterType == typeof(float) &&
                    parameters[2].ParameterType == typeof(float) &&
                    parameters[3].ParameterType == typeof(float))
                {
                    return method;
                }
            }
        }
        catch
        {
            // Fall through to Harmony's "no target" error, logged by HawPatches.
        }

        return null;
    }

    [HarmonyPrefix]
    private static void Prefix(PlayerAgent __instance, PlayerAgent __0, ref float __1, ref float __2, ref float __3)
    {
        AmmoPatches.GivePrefix(__instance, __0, ref __1, ref __2, ref __3);
    }
}
