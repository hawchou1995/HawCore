using System;
using System.Collections.Generic;

namespace HawCore;

public readonly struct CombatDamageCredit
{
    public CombatDamageCredit(ulong playerLookup, IntPtr enemyDamage, double damage, long lifeToken)
    {
        PlayerLookup = playerLookup;
        EnemyDamage = enemyDamage;
        Damage = damage;
        LifeToken = lifeToken;
    }

    public ulong PlayerLookup { get; }
    public IntPtr EnemyDamage { get; }
    public double Damage { get; }
    public long LifeToken { get; }
}

// 共享层对外稳定入口：MagicRin 延迟死亡播报查询已确认扣血与本次生命令牌；KillFeed 积分账本订阅有效扣血提交。
public static class CombatContributions
{
    private sealed class Subscription : IDisposable
    {
        private Action<CombatDamageCredit> handler;
        internal Subscription(Action<CombatDamageCredit> handler) { this.handler = handler; }
        public void Dispose()
        {
            var current = handler;
            if (current == null) return;
            handler = null;
            CombatContributions.Unsubscribe(current);
        }
    }

    private static readonly object Gate = new object();
    private static readonly List<Action<CombatDamageCredit>> Handlers = new List<Action<CombatDamageCredit>>();

    public static bool Available => CombatSharingRuntime.Active;

    public static event Action<CombatDamageCredit> EffectiveDamageSubmitted
    {
        add { if (value != null) lock (Gate) Handlers.Add(value); }
        remove { if (value != null) Unsubscribe(value); }
    }

    public static IDisposable SubscribeEffectiveDamage(Action<CombatDamageCredit> handler)
    {
        if (handler == null) return null;
        lock (Gate) Handlers.Add(handler);
        return new Subscription(handler);
    }

    private static void Unsubscribe(Action<CombatDamageCredit> handler)
    {
        lock (Gate) Handlers.Remove(handler);
    }

    public static bool TryGetDamage(IntPtr enemyDamage, ulong playerLookup, out double damage)
    {
        damage = 0;
        if (!Available) return false;
        try { return HawChow.GTFOCombatPanel.CombatTracker.TryGetConfirmedDamage(enemyDamage, playerLookup, out damage); }
        catch { damage = 0; return false; }
    }

    public static long LifeToken(IntPtr enemyDamage)
    {
        if (!Available) return 0;
        try { return HawChow.GTFOCombatPanel.CombatTracker.EnemyLifeToken(enemyDamage); }
        catch { return 0; }
    }

    // 仅由共享账本在已去重/已确认的有效玩家对敌扣血入账（含 EWC 残差）时在主线程调用。
    internal static void Publish(ulong playerLookup, IntPtr enemyDamage, double damage, long lifeToken)
    {
        if (playerLookup == 0 || enemyDamage == IntPtr.Zero || !(damage > 0) || !double.IsFinite(damage) || lifeToken <= 0) return;
        // 核心积分账本接线（无第三方订阅者也执行）：TeamScoreSync 自行过滤非主机/未激活会话，
        // 传入的是已去重、非友伤、扣过量后的实际有效扣血，由共享 TeamScoreLedger 统一累计。
        try { global::HawCore.TeamScoreSync.RecordEffectiveDamage(playerLookup, damage); } catch { }
        Action<CombatDamageCredit>[] snapshot;
        lock (Gate)
        {
            if (Handlers.Count == 0) return;
            snapshot = Handlers.ToArray();
        }
        var credit = new CombatDamageCredit(playerLookup, enemyDamage, damage, lifeToken);
        for (int i = 0; i < snapshot.Length; i++)
        {
            try { snapshot[i](credit); }
            catch { /* 单个订阅方异常不得影响账本或其他订阅方。 */ }
        }
    }

    internal static void ResetForTests()
    {
        lock (Gate) Handlers.Clear();
    }
}
