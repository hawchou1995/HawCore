using System;
using System.Collections.Generic;
using System.Reflection;
using Agents;
using Enemies;
using HarmonyLib;

namespace HawCore;

// One damage scope per incoming blow. Stacked so nested game callbacks cannot credit one corpse twice.
internal sealed class HostKillScope
{
    internal IntPtr Enemy;
    internal IntPtr Agent;
    internal ulong Attacker;
    internal byte Cause;
    internal float Before;
    internal sbyte Sleeping;
    internal bool IsScout;
    internal bool Closed;
    internal HostKillScope? Parent;
}

// Host-only kill capture. Game hooks forward pre-hit observations here; the ledger decides
// attribution and emits one confirmed death per enemy life through Sink.
internal static class HostKillCapture
{
    private const int NativeDeathFrameWindow = 1;

    internal static bool Installed { get; private set; }

    // Network group binds Sink; Reset and Uninstall never overwrite it. A GlobalID=0 death is
    // emitted through Sink(0, ...) for local delivery; the network layer rejects 0 on the wire.
    internal static Action<ushort, ulong, float, byte, bool, sbyte>? Sink { get; set; }

    internal static string? LastInstallError { get; private set; }

    private sealed class Life
    {
        internal IntPtr Agent;
        internal ushort GlobalId;
        internal float MaxHealth;
        internal bool IsScout;
        internal ulong LastAttacker;
        internal byte LastCause;
        internal sbyte LastSleeping = -1;
        internal int LastAttackFrame = int.MinValue;
        internal bool Credited;
        internal readonly List<HostKillScope> Active = new();
    }

    private sealed class HintState
    {
        internal ulong Attacker;
        internal byte Cause;
        internal sbyte Sleeping;
        internal int Frame;
    }

    private static readonly Dictionary<IntPtr, Life> Lives = new();
    private static readonly Dictionary<IntPtr, IntPtr> DamageByAgent = new();
    private static readonly Dictionary<IntPtr, HintState> Hints = new();
    private static readonly HashSet<IntPtr> ScreamedScouts = new();
    private static readonly List<(MethodBase Target, MethodInfo Patch)> Patched = new();

    private static bool lifecycleArmed, lifecycleStarted;

    internal static void Reset()
    {
        Lives.Clear();
        DamageByAgent.Clear();
        Hints.Clear();
        ScreamedScouts.Clear();
    }

    internal static bool IsScoutScreamed(IntPtr damage)
        => damage != IntPtr.Zero && ScreamedScouts.Contains(damage);

    internal static void NoteScoutScream(IntPtr damage)
    {
        if (damage != IntPtr.Zero) ScreamedScouts.Add(damage);
    }
    private static Life FreshLife(IntPtr damage, IntPtr agent, ushort globalId, float maxHealth, bool isScout)
    {
        // A reused pointer is a new enemy: no credited flag, no active scope, no old attacker.
        Hints.Remove(damage);
        ScreamedScouts.Remove(damage);
        return new Life
        {
            Agent = agent, GlobalId = globalId, MaxHealth = maxHealth, IsScout = isScout,
        };
    }

    internal static void OnSetup(bool isMaster, IntPtr damage, IntPtr agent, ushort globalId,
        float maxHealth, bool isScout)
    {
        if (!isMaster) return;
        if (agent != IntPtr.Zero && damage != IntPtr.Zero) DamageByAgent[agent] = damage;
        if (damage == IntPtr.Zero) return; // Setup can run before Damage exists; Begin will adopt the life.
        Lives[damage] = FreshLife(damage, agent, globalId, maxHealth, isScout);
    }

    // Confirmed source forwarded by CombatPanel for tools, mines and sentries. Accepted only on
    // the host from a valid current blow; applied to the open scope or the next blow on this enemy.
    internal static void Hint(IntPtr enemy, ulong attacker, byte cause, sbyte sleeping)
        => Hint(HostKillCapturePatches.IsMaster(), enemy, attacker, cause, sleeping,
            HostKillCapturePatches.Frame());

    internal static void Hint(bool isMaster, IntPtr enemy, ulong attacker, byte cause, sbyte sleeping, int frame)
    {
        if (!isMaster || enemy == IntPtr.Zero || attacker == 0UL || cause > 6 || sleeping < -1 || sleeping > 1)
            return;
        if (Lives.TryGetValue(enemy, out Life? life) && life.Active.Count > 0)
        {
            var open = life.Active[life.Active.Count - 1];
            open.Attacker = attacker;
            open.Cause = cause;
            if (sleeping >= 0) open.Sleeping = sleeping;
            life.LastAttacker = attacker;
            life.LastCause = cause;
            if (sleeping >= 0) life.LastSleeping = sleeping;
            life.LastAttackFrame = frame;
            Hints.Remove(enemy); // nested hint must not leak into a later nested scope
            return;
        }
        Hints[enemy] = new HintState { Attacker = attacker, Cause = cause, Sleeping = sleeping, Frame = frame };
    }

    internal static HostKillScope? Begin(bool isMaster, IntPtr damage, IntPtr agent, byte cause,
        ulong attacker, float healthBefore, sbyte sleeping, bool isScout, int frame, double now)
    {
        if (!isMaster || damage == IntPtr.Zero || !float.IsFinite(healthBefore) || healthBefore <= 0f)
            return null;
        if (!Lives.TryGetValue(damage, out Life? life) || (agent != IntPtr.Zero && life.Agent != agent))
            life = FreshLife(damage, agent, 0, 0f, isScout);
        Lives[damage] = life;
        if (agent != IntPtr.Zero) DamageByAgent[agent] = damage;
        life.IsScout |= isScout;

        ulong source = attacker;
        byte resolvedCause = cause;
        sbyte resolvedSleeping = sleeping;
        if (Hints.TryGetValue(damage, out HintState? hint))
        {
            bool usable = hint.Attacker != 0UL && (hint.Frame == frame || life.Active.Count > 0);
            Hints.Remove(damage);
            if (usable)
            {
                source = hint.Attacker;
                resolvedCause = hint.Cause;
                if (hint.Sleeping >= 0) resolvedSleeping = hint.Sleeping;
            }
        }
        // Explosion payloads name no owner. Only a confirmed Hint (tool / mine / sentry native owner)
        // may supply one; otherwise leave the blow ownerless instead of guessing from another enemy.

        var parent = life.Active.Count > 0 ? life.Active[life.Active.Count - 1] : null;
        if (resolvedSleeping < -1 || resolvedSleeping > 1) resolvedSleeping = -1;
        var scope = new HostKillScope
        {
            Enemy = damage,
            Agent = agent,
            Attacker = source,
            Cause = resolvedCause != 0 ? resolvedCause : parent?.Cause ?? 0,
            Before = healthBefore,
            Sleeping = resolvedSleeping >= 0 ? resolvedSleeping : parent?.Sleeping ?? life.LastSleeping,
            IsScout = isScout || (parent?.IsScout ?? life.IsScout),
            Parent = parent,
        };
        life.Active.Add(scope);

        if (source != 0UL)
        {
            life.LastAttacker = source;
            life.LastCause = scope.Cause;
            life.LastSleeping = scope.Sleeping;
            life.LastAttackFrame = frame;
            life.LastAttackFrame = frame;
        }
        return scope;
    }

    internal static void Complete(bool isMaster, HostKillScope? scope, float healthAfter, bool succeeded,
        ushort globalId, float maxHealth, bool isScout, int frame)
    {
        if (!isMaster || scope == null || scope.Closed) return;
        scope.Closed = true;
        if (!Lives.TryGetValue(scope.Enemy, out Life? life)) return;
        life.Active.Remove(scope);
        if (!succeeded || !float.IsFinite(healthAfter) || healthAfter > 0.0001f || healthAfter >= scope.Before)
            return;
        if (life.Credited || scope.Attacker == 0UL) return;
        life.Credited = true;
        Emit(globalId != 0 ? globalId : life.GlobalId, scope.Attacker,
            maxHealth > 0f ? maxHealth : life.MaxHealth, scope.Cause,
            isScout || scope.IsScout || life.IsScout, scope.Sleeping, frame);
    }

    // InstantDead / OnDead when no damage scope is on the stack. Only a confirmed attack from
    // this same frame or the previous one may be credited; an environment kill stays unassigned.
    internal static void NativeDeath(bool isMaster, IntPtr damage, IntPtr agent, ushort globalId,
        float maxHealth, bool isScout, int frame)
    {
        if (!isMaster) return;
        if (damage == IntPtr.Zero && agent != IntPtr.Zero
            && DamageByAgent.TryGetValue(agent, out IntPtr mapped))
            damage = mapped;
        if (damage == IntPtr.Zero || !Lives.TryGetValue(damage, out Life? life)) return;
        if (life.Active.Count > 0 || life.Credited) return;
        if (life.LastAttacker == 0UL || frame - life.LastAttackFrame > NativeDeathFrameWindow) return;
        life.Credited = true;
        Emit(globalId != 0 ? globalId : life.GlobalId, life.LastAttacker,
            maxHealth > 0f ? maxHealth : life.MaxHealth, life.LastCause,
            isScout || life.IsScout, life.LastSleeping, frame);
    }

    private static void Emit(ushort globalId, ulong killer, float maxHealth, byte cause,
        bool isScout, sbyte sleeping, int frame)
    {
        try { Sink?.Invoke(globalId, killer, maxHealth, cause, isScout, sleeping); }
        catch { /* A consumer fault must never become a game fault. */ }
    }

    // Same expedition boundaries CombatPanel uses: Generating / Lobby / NoLobby clear the
    // previous run, while InLevel and results do not discard in-flight captures.
    internal static void ObserveState(bool isMaster, string? state)
    {
        if (!isMaster || state == null) return;
        if (state == "Generating")
        {
            if (lifecycleArmed && !lifecycleStarted) return;
            lifecycleArmed = true; lifecycleStarted = false;
            Reset();
        }
        else if (state == "InLevel")
        {
            if (lifecycleStarted) return;
            lifecycleStarted = true;
            if (lifecycleArmed) return;
            lifecycleArmed = true;
            Reset();
        }
        else if (state == "Lobby" || state == "NoLobby")
        {
            lifecycleArmed = false; lifecycleStarted = false;
            Reset();
        }
    }

    private static int Patch(Harmony harmony, Type type, string method, string? prefix = null,
        string? postfix = null, string? finalizer = null, Type[]? parameters = null)
    {
        MethodInfo? target = parameters == null
            ? AccessTools.DeclaredMethod(type, method)
            : AccessTools.DeclaredMethod(type, method, parameters);
        if (target == null) throw new MissingMethodException(type.FullName, method);
        HarmonyMethod? pre = prefix == null ? null : new HarmonyMethod(typeof(HostKillCapturePatches), prefix);
        HarmonyMethod? post = postfix == null ? null : new HarmonyMethod(typeof(HostKillCapturePatches), postfix);
        HarmonyMethod? fin = finalizer == null ? null : new HarmonyMethod(typeof(HostKillCapturePatches), finalizer);
        var patched = harmony.Patch(target, prefix: pre, postfix: post, finalizer: fin);
        if (patched == null) throw new InvalidOperationException($"Harmony refused {type.Name}.{method}");
        if (pre?.method != null) Patched.Add((target, pre.method));
        if (post?.method != null) Patched.Add((target, post.method));
        if (fin?.method != null) Patched.Add((target, fin.method));
        return 1;
    }

    internal static bool Install(Harmony harmony)
    {
        if (harmony == null) { LastInstallError = "no Harmony instance"; return false; }
        Uninstall(harmony);
        try
        {
            Type enemyDamage = typeof(Dam_EnemyDamageBase);
            Type enemyAgent = typeof(EnemyAgent);
            int count = 0;
            count += Patch(harmony, enemyDamage, "ReceiveBulletDamage",
                nameof(HostKillCapturePatches.BulletPrefix), finalizer: nameof(HostKillCapturePatches.BulletFinalizer));
            count += Patch(harmony, enemyDamage, "ReceiveMeleeDamage",
                nameof(HostKillCapturePatches.MeleePrefix), finalizer: nameof(HostKillCapturePatches.MeleeFinalizer));
            count += Patch(harmony, enemyDamage, "ReceivePushDamage",
                nameof(HostKillCapturePatches.PushPrefix), finalizer: nameof(HostKillCapturePatches.PushFinalizer));
            count += Patch(harmony, enemyDamage, "ReceiveFireDamage",
                nameof(HostKillCapturePatches.FirePrefix), finalizer: nameof(HostKillCapturePatches.FireFinalizer));
            count += Patch(harmony, enemyDamage, "ReceiveExplosionDamage",
                nameof(HostKillCapturePatches.ExplosionPrefix), finalizer: nameof(HostKillCapturePatches.ExplosionFinalizer));
            count += Patch(harmony, enemyDamage, "InstantDead", postfix: nameof(HostKillCapturePatches.InstantDeadPostfix));
            count += Patch(harmony, enemyDamage, "Setup",
                postfix: nameof(HostKillCapturePatches.DamageSetupPostfix),
                parameters: new[] { typeof(EnemyAgent), typeof(float), typeof(float) });
            count += Patch(harmony, enemyAgent, "Setup", postfix: nameof(HostKillCapturePatches.AgentSetupPostfix));
            count += Patch(harmony, enemyAgent, "OnDead", postfix: nameof(HostKillCapturePatches.AgentDeadPostfix));
            count += Patch(harmony, typeof(GameStateManager), "DoChangeState",
                prefix: nameof(HostKillCapturePatches.StatePrefix));
            Installed = count == 10;
            if (!Installed) throw new InvalidOperationException($"expected 10 hooks, installed {count}");
            return true;
        }
        catch (Exception error)
        {
            Uninstall(harmony);
            LastInstallError = error.GetType().Name + ": " + error.Message;
            return false;
        }
    }

    // Removes only the patch methods registered by this capture; never UnpatchAll/unpatch-self
    // on the shared Harmony instance, whose Setup/InstantDead health patches stay intact.
    internal static void Uninstall(Harmony? harmony)
    {
        Installed = false;
        LastInstallError = null;
        if (harmony != null)
        {
            foreach (var entry in Patched)
            {
                try { harmony.Unpatch(entry.Target, entry.Patch); } catch { }
            }
        }
        Patched.Clear();
        Reset();
    }
}
