using System;
using Agents;
using Enemies;
using HarmonyLib;
using SNetwork;
using UnityEngine;
using Player;
namespace HawCore;

// IL2CPP game hooks. Every method only reads game state and forwards observations to
// HostKillCapture; no game value is written and no exception escapes into the game.
internal static class HostKillCapturePatches
{
    internal static bool IsMaster()
    {
        try { return SNet.IsMaster; } catch { return false; }
    }

    internal static int Frame()
    {
        try { return Time.frameCount; } catch { return 0; }
    }

    private static double Now()
    {
        try { return Time.time; } catch { return 0.0; }
    }

    private static ulong LookupOf(pAgent source)
    {
        try
        {
            if (!source.TryGet(out Agent agent) || agent == null) return 0UL;
            var player = agent.TryCast<PlayerAgent>();
            var owner = player?.Owner;
            return owner == null ? 0UL : owner.Lookup;
        }
        catch { return 0UL; }

    }
    private static sbyte ReadSleeping(Dam_EnemyDamageBase damage)
    {
        try
        {
            var owner = damage?.Owner;
            var locomotion = owner?.Locomotion;
            if (owner == null || locomotion == null || damage == null) return -1;
            var state = locomotion.CurrentStateEnum;
            if (state == ES_StateEnum.None || state == ES_StateEnum.Dead
                || state == ES_StateEnum.DeadFlyer || state == ES_StateEnum.DeadSquidBoss)
                return -1;
            // Scouts do not use Hibernate: before their actual scream they are asleep.
            if (owner.IsScout)
            {
                if (HostKillCapture.IsScoutScreamed(damage.Pointer)) return 0;
                var scream = locomotion.ScoutScream;
                if (state == ES_StateEnum.ScoutScream && scream != null
                    && (scream.m_state == ES_ScoutScream.ScoutScreamState.Scream
                        || scream.m_state == ES_ScoutScream.ScoutScreamState.Response
                        || scream.m_state == ES_ScoutScream.ScoutScreamState.Done))
                {
                    HostKillCapture.NoteScoutScream(damage.Pointer);
                    return 0;
                }
                return 1;
            }
            return state == ES_StateEnum.Hibernate ? (sbyte)1 : (sbyte)0;
        }
        catch { return -1; }
    }

    private static HostKillScope? Begin(Dam_EnemyDamageBase damage, byte cause, pAgent source)
    {
        if (!IsMaster() || damage == null) return null;
        try
        {
            var owner = damage.Owner;
            return HostKillCapture.Begin(true, damage.Pointer, owner?.Pointer ?? IntPtr.Zero,
                cause, LookupOf(source), damage.Health, ReadSleeping(damage),
                owner?.IsScout ?? false, Frame(), Now());
        }
        catch { return null; }
    }

    private static Exception? Complete(Dam_EnemyDamageBase damage, HostKillScope? scope, Exception? error)
    {
        if (scope == null) return error;
        try
        {
            var owner = damage?.Owner;
            HostKillCapture.Complete(true, scope, damage == null ? float.NaN : damage.Health,
                error == null, owner?.GlobalID ?? 0, damage?.HealthMax ?? 0f,
                owner?.IsScout ?? false, Frame());
        }
        catch
        {
            // An unreadable health must still close the scope so no later blow inherits it.
            HostKillCapture.Complete(true, scope, float.NaN, false, 0, 0f, false, Frame());
        }
        return error;
    }

    internal static void BulletPrefix(Dam_EnemyDamageBase __instance, pBulletDamageData data,
        out HostKillScope? __state) => __state = Begin(__instance, 1, data.source);
    internal static Exception? BulletFinalizer(Dam_EnemyDamageBase __instance, pBulletDamageData data,
        HostKillScope? __state, Exception? __exception) => Complete(__instance, __state, __exception);

    internal static void MeleePrefix(Dam_EnemyDamageBase __instance, pFullDamageData data,
        out HostKillScope? __state) => __state = Begin(__instance, 2, data.source);
    internal static Exception? MeleeFinalizer(Dam_EnemyDamageBase __instance, pFullDamageData data,
        HostKillScope? __state, Exception? __exception) => Complete(__instance, __state, __exception);

    internal static void PushPrefix(Dam_EnemyDamageBase __instance, pFullDamageData data,
        out HostKillScope? __state) => __state = Begin(__instance, 5, data.source);
    internal static Exception? PushFinalizer(Dam_EnemyDamageBase __instance, pFullDamageData data,
        HostKillScope? __state, Exception? __exception) => Complete(__instance, __state, __exception);

    internal static void FirePrefix(Dam_EnemyDamageBase __instance, pSmallDamageData data,
        out HostKillScope? __state) => __state = Begin(__instance, 4, data.source);
    internal static Exception? FireFinalizer(Dam_EnemyDamageBase __instance, pSmallDamageData data,
        HostKillScope? __state, Exception? __exception) => Complete(__instance, __state, __exception);

    // pExplosionDamageData carries no owner. Begin only attributes it from a confirmed Hint;
    // otherwise the scope stays ownerless and never emits a kill.
    internal static void ExplosionPrefix(Dam_EnemyDamageBase __instance, pExplosionDamageData data,
        out HostKillScope? __state) => __state = Begin(__instance, 3, default);
    internal static Exception? ExplosionFinalizer(Dam_EnemyDamageBase __instance, pExplosionDamageData data,
        HostKillScope? __state, Exception? __exception) => Complete(__instance, __state, __exception);

    internal static void DamageSetupPostfix(Dam_EnemyDamageBase __instance)
    {
        if (!IsMaster()) return;
        try
        {
            var owner = __instance.Owner;
            HostKillCapture.OnSetup(true, __instance.Pointer, owner?.Pointer ?? IntPtr.Zero,
                owner?.GlobalID ?? 0, __instance.HealthMax, owner?.IsScout ?? false);
        }
        catch { }
    }

    internal static void AgentSetupPostfix(EnemyAgent __instance)
    {
        if (!IsMaster() || __instance == null) return;
        try
        {
            var damage = __instance.Damage;
            HostKillCapture.OnSetup(true, damage?.Pointer ?? IntPtr.Zero, __instance.Pointer,
                __instance.GlobalID, damage?.HealthMax ?? 0f, __instance.IsScout);
        }
        catch { }
    }

    internal static void InstantDeadPostfix(Dam_EnemyDamageBase __instance)
    {
        if (!IsMaster() || __instance == null) return;
        try
        {
            var owner = __instance.Owner;
            HostKillCapture.NativeDeath(true, __instance.Pointer, owner?.Pointer ?? IntPtr.Zero,
                owner?.GlobalID ?? 0, __instance.HealthMax, owner?.IsScout ?? false, Frame());
        }
        catch { }
    }

    internal static void AgentDeadPostfix(EnemyAgent __instance)
    {
        if (!IsMaster() || __instance == null) return;
        try
        {
            var damage = __instance.Damage;
            HostKillCapture.NativeDeath(true, damage?.Pointer ?? IntPtr.Zero, __instance.Pointer,
                __instance.GlobalID, damage?.HealthMax ?? 0f, __instance.IsScout, Frame());
        }
        catch { }
    }

    internal static void StatePrefix(eGameStateName nextState)
    {
        if (!IsMaster()) return;
        try { HostKillCapture.ObserveState(true, nextState.ToString()); } catch { }
    }
}
