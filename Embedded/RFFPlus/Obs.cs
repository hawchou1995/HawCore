using System;
using System.Threading;
using Agents;
using HarmonyLib;
using Player;
using SNetwork;

namespace RFFPlus
{
    /// <summary>
    /// 观察层（T5-OBS2 能力并入 T6-FFM1）。
    ///
    /// 两条互不影响的通道：
    ///   1. <b>完整观察</b>（<see cref="FullOn"/> = 「输出诊断日志」开）：与 OBS2 完全一致 ——
    ///      Base/Local 的 ReceiveBulletDamage / ReceiveSetHealth / ReceiveSetDead 各有 Prefix+Postfix，
    ///      同一次调用共享 <c>id=</c>，Postfix 带 <c>ran=</c> 与 <c>hp-before/hp-after/delta</c>。
    ///   2. <b>限量采样</b>（<see cref="SampleOn"/> = 诊断关闭时仍开的观察）：只为"本机到底掉没掉血"取证，
    ///      只覆盖 Local 的 SetHealth / SetDead，每一类独立配额（<see cref="PerKindLimit"/>）。
    /// 两条通道都<b>只读</b>：void、不改 ref 参数、不写 HP、不写配置；配额用尽后<b>立刻返回</b>，不再读 HP。
    /// 不做任何跨包关联（不按时间/距离/伤害值把不同调用串起来）。
    /// </summary>
    internal static class Obs
    {
        internal const string Tag = "OBS-CANDIDATE";
        internal const string Ver = "v3";
        internal const string SampleTag = "obs-smp";
        internal const int PerKindLimit = 8;

        /// <summary>完整观察：只有诊断开启时才工作（与 OBS2 一致）。</summary>
        internal static bool FullOn
        {
            get
            {
                try { return Diag.Enabled; }
                catch { return false; }
            }
        }

        /// <summary>限量采样：诊断关闭时也开（但仍受每类配额约束）。</summary>
        internal static bool SampleOn
        {
            get
            {
                try { return !Diag.Enabled; }
                catch { return true; }
            }
        }

        internal static void Line(string body)
        {
            try
            {
                if (Plugin.Logger != null) Plugin.Logger.LogInfo("[" + Tag + "][" + Ver + "] " + body);
            }
            catch { }
        }

        /// <summary>限量采样行（与完整观察共用 <c>[RFFPlus][diag]</c> 前缀，便于同一个脚本统计）。</summary>
        internal static void SampleLine(string body)
        {
            try
            {
                if (Plugin.Logger != null) Plugin.Logger.LogInfo("[RFFPlus][diag] " + SampleTag + " " + body);
            }
            catch { }
        }

        /// <summary>读 HP；读失败返回 false（不用 NaN 当失败信号）。只在观察开启时被调用。</summary>
        internal static bool TryHp(Dam_SyncedDamageBase d, out float hp)
        {
            hp = 0f;
            try
            {
                if (d == null) return false;
                hp = d.Health;
                return !float.IsNaN(hp);
            }
            catch { return false; }
        }

        internal static bool TryMaxHp(Dam_SyncedDamageBase d, out float max)
        {
            max = 0f;
            try
            {
                if (d == null) return false;
                max = d.HealthMax;
                return !float.IsNaN(max);
            }
            catch { return false; }
        }

        internal static string Master()
        {
            try { return SNet.IsMaster ? "True" : "False"; }
            catch { return "?"; }
        }

        /// <summary>原生对象指针（多目标区分用）；读不出给 <c>?</c>，不抛。</summary>
        internal static string Obj(Dam_SyncedDamageBase d)
        {
            try { return "0x" + d.Pointer.ToInt64().ToString("X"); }
            catch { return "?"; }
        }

        /// <summary>生产 HP 作用域深度（只读快照）。只是上下文，不代表免伤已应用。</summary>
        internal static int ProdDepth()
        {
            try { return HpRewriteScope.Depth; }
            catch { return -1; }
        }

        /// <summary>只报解析出的大类，不推断归属。</summary>
        internal static string SourceClass(in pAgent agent)
        {
            try
            {
                Agent a = null;
                if (!agent.TryGet(out a) || a == null) return "unresolved";
                if (a.TryCast<PlayerAgent>() != null) return "player";
                return "non-player";
            }
            catch { return "error"; }
        }

        /// <summary>
        /// 炮台放置者相对本机的三态（<b>只在能读到 <c>m_core.Owner</c> 时才给 own</b>）：
        ///   <c>own</c>     = 放置者就是本机玩家；
        ///   <c>remote</c>  = 放置者能读出来、但不是本机玩家；
        ///   <c>unknown</c> = 读不到 / 无 owner（关卡生成炮台等）—— 不猜。
        /// </summary>
        internal static string OwnerKind(PlayerAgent owner)
        {
            if (owner == null) return "unknown";
            try
            {
                if (owner.IsLocallyOwned) return "own";
            }
            catch { return "unknown"; }

            try
            {
                var netOwner = owner.Owner;
                if (netOwner != null && netOwner.IsLocal) return "own";
            }
            catch { }

            return "remote";
        }

        internal static string DamagePacket(in pBulletDamageData data, Dam_SyncedDamageBase owner)
        {
            float max;
            TryMaxHp(owner, out max);
            try
            {
                return "packet.damage.bits=" + ObsCore.Bits(data.damage.internalValue)
                    + " packet.damage=" + ObsCore.F(data.damage.Get(max));
            }
            catch { return "packet.damage.bits=? packet.damage=error"; }
        }

        internal static string HealthPacket(in pSetHealthData data, Dam_SyncedDamageBase owner)
        {
            float max;
            TryMaxHp(owner, out max);
            try
            {
                return "packet.health.bits=" + ObsCore.Bits(data.health.internalValue)
                    + " packet.health=" + ObsCore.F(data.health.Get(max));
            }
            catch { return "packet.health.bits=? packet.health=error"; }
        }

        internal static string Head(string kind, string point, in ObsCore.St st, Dam_SyncedDamageBase instance)
        {
            return "id=" + st.Id
                + " stage=prefix kind=" + kind + " point=" + point
                + " obj=" + Obj(instance)
                + " thread=" + Thread.CurrentThread.ManagedThreadId
                + " hp-before=" + ObsCore.HpText(st);
        }

        internal static string Tail(string kind, string point, in ObsCore.St st, Dam_SyncedDamageBase instance,
            bool ran, bool afterOk, float after)
        {
            string delta = ObsCore.DeltaText(st, afterOk, after);
            return "id=" + st.Id
                + " stage=return kind=" + kind + " point=" + point
                + " obj=" + Obj(instance)
                + " ran=" + (ran ? "True" : "False")
                + " prod-depth=" + ProdDepth()
                + " hp-after=" + (afterOk ? ObsCore.F(after) : "readfail")
                + " delta=" + (delta ?? "na");
        }

        // ---- 诊断关闭时的限量采样行（只记录"这一次调用前后本机 HP"） ------------------------------

        /// <summary>采样 Prefix：先抢配额，抢到才读 HP（配额耗尽后热路径不再读任何东西）。</summary>
        internal static bool BeginSample(string kind, Dam_SyncedDamageBase instance, out ObsCore.St st)
        {
            st = default;
            try
            {
                if (!ObsCore.Claim(kind, PerKindLimit)) return false;
                st.Armed = true;
                st.Sample = true;
                st.Id = ObsCore.NextId();
                st.ReadFailed = !TryHp(instance, out st.Before);
                return true;
            }
            catch
            {
                st = default;
                return false;
            }
        }

        /// <summary>采样 Postfix：只输出本机 HP 的前后值与差值；<c>ran=False</c> 时明确不把它当"扣血"。</summary>
        internal static void EndSample(string kind, string point, in ObsCore.St st, Dam_SyncedDamageBase instance,
            bool ran)
        {
            try
            {
                if (!st.Armed) return;
                float after;
                bool ok = TryHp(instance, out after);
                string delta = ObsCore.DeltaText(st, ok, after);
                SampleLine("id=" + st.Id
                    + " kind=" + kind + " point=" + point
                    + " obj=" + Obj(instance)
                    + " ran=" + (ran ? "True" : "False")
                    + " hp-before=" + ObsCore.HpText(st)
                    + " hp-after=" + (ok ? ObsCore.F(after) : "readfail")
                    + " delta=" + (delta ?? "na")
                    + " master=" + Master());
            }
            catch { }
        }
    }

    // ---- 投递层：ReceiveBulletDamage（Base / Local 各自一个入口） ----------------------------

    [HarmonyPatch(typeof(Dam_PlayerDamageBase), nameof(Dam_PlayerDamageBase.ReceiveBulletDamage))]
    internal static class Obs_RecvBulletDamage_Base
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Dam_PlayerDamageBase __instance, ref pBulletDamageData data, out ObsCore.St __state)
        {
            __state = default;
            if (!Obs.FullOn) return;
            try
            {
                __state.Armed = true;
                __state.Id = ObsCore.NextId();
                __state.ReadFailed = !Obs.TryHp(__instance, out __state.Before);

                Obs.Line(Obs.Head("recv-bullet", "base", in __state, __instance)
                    + " " + Obs.DamagePacket(in data, __instance)
                    + " source.class=" + Obs.SourceClass(in data.source)
                    + " master=" + Obs.Master());
            }
            catch { __state = default; }
        }

        private static void Postfix(Dam_PlayerDamageBase __instance, ObsCore.St __state, bool __runOriginal)
        {
            if (!__state.Armed) return;
            try
            {
                float after;
                bool ok = Obs.TryHp(__instance, out after);
                Obs.Line(Obs.Tail("recv-bullet", "base", in __state, __instance, __runOriginal, ok, after));
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(Dam_PlayerDamageLocal), nameof(Dam_PlayerDamageLocal.ReceiveBulletDamage))]
    internal static class Obs_RecvBulletDamage_Local
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Dam_PlayerDamageLocal __instance, ref pBulletDamageData data, out ObsCore.St __state)
        {
            __state = default;
            if (Obs.FullOn)
            {
                try
                {
                    __state.Armed = true;
                    __state.Id = ObsCore.NextId();
                    __state.ReadFailed = !Obs.TryHp(__instance, out __state.Before);
                    Obs.Line(Obs.Head("recv-bullet", "local", in __state, __instance)
                        + " " + Obs.DamagePacket(in data, __instance)
                        + " source.class=" + Obs.SourceClass(in data.source)
                        + " master=" + Obs.Master());
                }
                catch { __state = default; }
                return;
            }

            // 诊断关闭：客机收到子弹的参数是实测关键（限量、独立配额）。
            if (!Obs.SampleOn) return;
            if (!Obs.BeginSample("client-recv", __instance, out __state)) return;
            try
            {
                Obs.SampleLine("id=" + __state.Id + " kind=client-recv point=local"
                    + " obj=" + Obs.Obj(__instance)
                    + " hp-before=" + ObsCore.HpText(__state)
                    + " " + Obs.DamagePacket(in data, __instance)
                    + " source.class=" + Obs.SourceClass(in data.source)
                    + " master=" + Obs.Master());
            }
            catch { __state = default; }
        }

        private static void Postfix(Dam_PlayerDamageLocal __instance, ObsCore.St __state, bool __runOriginal)
        {
            if (!__state.Armed) return;
            try
            {
                if (__state.Sample)
                {
                    Obs.EndSample("client-recv", "local", in __state, __instance, __runOriginal);
                    return;
                }
                float after;
                bool ok = Obs.TryHp(__instance, out after);
                Obs.Line(Obs.Tail("recv-bullet", "local", in __state, __instance, __runOriginal, ok, after));
            }
            catch { }
        }
    }

    // ---- 权威血量同步：ReceiveSetHealth（Base / Local，两者之间无嵌套） ----------------------

    [HarmonyPatch(typeof(Dam_PlayerDamageBase), nameof(Dam_PlayerDamageBase.ReceiveSetHealth))]
    internal static class Obs_RecvSetHealth_Base
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Dam_PlayerDamageBase __instance, ref pSetHealthData data, out ObsCore.St __state)
        {
            __state = default;
            if (!Obs.FullOn) return;
            try
            {
                __state.Armed = true;
                __state.Id = ObsCore.NextId();
                __state.ReadFailed = !Obs.TryHp(__instance, out __state.Before);

                Obs.Line(Obs.Head("recv-sethealth", "base", in __state, __instance)
                    + " " + Obs.HealthPacket(in data, __instance)
                    + " master=" + Obs.Master());
            }
            catch { __state = default; }
        }

        private static void Postfix(Dam_PlayerDamageBase __instance, ObsCore.St __state, bool __runOriginal)
        {
            if (!__state.Armed) return;
            try
            {
                float after;
                bool ok = Obs.TryHp(__instance, out after);
                Obs.Line(Obs.Tail("recv-sethealth", "base", in __state, __instance, __runOriginal, ok, after));
            }
            catch { }
        }
    }

    /// <summary>
    /// 本机玩家的血量同步 —— <b>这是"客机到底掉没掉血"的唯一直接证据</b>。
    /// 诊断开：完整 OBS2 行；诊断关：限量采样行（同样带 before/after/delta/ran）。
    /// </summary>
    [HarmonyPatch(typeof(Dam_PlayerDamageLocal), nameof(Dam_PlayerDamageLocal.ReceiveSetHealth))]
    internal static class Obs_RecvSetHealth_Local
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Dam_PlayerDamageLocal __instance, ref pSetHealthData data, out ObsCore.St __state)
        {
            __state = default;
            if (Obs.FullOn)
            {
                try
                {
                    __state.Armed = true;
                    __state.Id = ObsCore.NextId();
                    __state.ReadFailed = !Obs.TryHp(__instance, out __state.Before);
                    Obs.Line(Obs.Head("recv-sethealth", "local", in __state, __instance)
                        + " " + Obs.HealthPacket(in data, __instance)
                        + " master=" + Obs.Master());
                }
                catch { __state = default; }
                return;
            }

            if (!Obs.SampleOn) return;
            if (!Obs.BeginSample("local-hp", __instance, out __state)) return;
            try
            {
                Obs.SampleLine("id=" + __state.Id + " kind=local-hp point=local-sethealth"
                    + " obj=" + Obs.Obj(__instance)
                    + " hp-before=" + ObsCore.HpText(__state)
                    + " " + Obs.HealthPacket(in data, __instance)
                    + " master=" + Obs.Master());
            }
            catch { __state = default; }
        }

        private static void Postfix(Dam_PlayerDamageLocal __instance, ObsCore.St __state, bool __runOriginal)
        {
            if (!__state.Armed) return;
            try
            {
                if (__state.Sample)
                {
                    Obs.EndSample("local-hp", "local-sethealth", in __state, __instance, __runOriginal);
                    return;
                }
                float after;
                bool ok = Obs.TryHp(__instance, out after);
                Obs.Line(Obs.Tail("recv-sethealth", "local", in __state, __instance, __runOriginal, ok, after));
            }
            catch { }
        }
    }

    // ---- 倒地：ReceiveSetDead（Local 覆写的第一条指令就同步进 Base：两个原生入口都观察。
    //      同一次倒地会看到 local → base 一对调用 —— 按 obj=/thread=/id 解释，**不要**当成两次倒地。 ) ----

    [HarmonyPatch(typeof(Dam_PlayerDamageBase), nameof(Dam_PlayerDamageBase.ReceiveSetDead))]
    internal static class Obs_RecvSetDead_Base
    {
        private static void Prefix(Dam_PlayerDamageBase __instance, out ObsCore.St __state)
        {
            __state = default;
            if (!Obs.FullOn) return;
            try
            {
                __state.Armed = true;
                __state.Id = ObsCore.NextId();

                __state.ReadFailed = !Obs.TryHp(__instance, out __state.Before);

                Obs.Line(Obs.Head("recv-setdead", "base", in __state, __instance)
                    + " master=" + Obs.Master());
            }
            catch { __state = default; }
        }

        private static void Postfix(Dam_PlayerDamageBase __instance, ObsCore.St __state, bool __runOriginal)
        {
            if (!__state.Armed) return;
            try
            {
                float after;
                bool ok = Obs.TryHp(__instance, out after);
                Obs.Line(Obs.Tail("recv-setdead", "base", in __state, __instance, __runOriginal, ok, after));
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(Dam_PlayerDamageLocal), nameof(Dam_PlayerDamageLocal.ReceiveSetDead))]
    internal static class Obs_RecvSetDead_Local
    {
        private static void Prefix(Dam_PlayerDamageLocal __instance, out ObsCore.St __state)
        {
            __state = default;
            if (Obs.FullOn)
            {
                try
                {
                    __state.Armed = true;
                    __state.Id = ObsCore.NextId();
                    __state.ReadFailed = !Obs.TryHp(__instance, out __state.Before);
                    Obs.Line(Obs.Head("recv-setdead", "local", in __state, __instance)
                        + " master=" + Obs.Master());
                }
                catch { __state = default; }
                return;
            }

            if (!Obs.SampleOn) return;
            if (!Obs.BeginSample("local-dead", __instance, out __state)) return;
            try
            {
                Obs.SampleLine("id=" + __state.Id + " kind=local-dead point=local-setdead"
                    + " obj=" + Obs.Obj(__instance)
                    + " hp-before=" + ObsCore.HpText(__state)
                    + " master=" + Obs.Master());
            }
            catch { __state = default; }
        }

        private static void Postfix(Dam_PlayerDamageLocal __instance, ObsCore.St __state, bool __runOriginal)
        {
            if (!__state.Armed) return;
            try
            {
                if (__state.Sample)
                {
                    Obs.EndSample("local-dead", "local-setdead", in __state, __instance, __runOriginal);
                    return;
                }
                float after;
                bool ok = Obs.TryHp(__instance, out after);
                Obs.Line(Obs.Tail("recv-setdead", "local", in __state, __instance, __runOriginal, ok, after));
            }
            catch { }
        }
    }

    /// <summary>
    /// 阶段观测（T6-FFM1）：只描述"这一端在这一次调用里看到了什么"，
    /// 不推断另一端结算、不按时间/距离/伤害值把不同调用串起来。
    /// </summary>
    internal static class ObsStage
    {
        /// <summary>
        /// 炮台开火窗口：只报"这一次开火属于谁的炮台"（own / remote / unknown）。
        /// <b>开火 ≠ 命中</b>：本行不能当"某次伤害来自炮台"的证据，只能证明这一端确实在跑该炮台的开火函数。
        /// 热路径顺序（审查 P3-1）：<b>先判开关、先抢配额</b>，拿到了才去读 <c>m_core.Owner</c>、才拼字符串；
        /// 配额耗尽后这里不再读任何原生成员。
        /// </summary>
        internal static void SentryFire(SentryGunInstance_Firing_Bullets gun, string path)
        {
            try
            {
                bool full;
                try { full = Obs.FullOn; } catch { return; }

                if (!full)
                {
                    bool sample;
                    try { sample = Obs.SampleOn; } catch { return; }
                    if (!sample) return;
                    if (!ObsCore.Claim("sentry-fire", Obs.PerKindLimit)) return;
                    Obs.SampleLine("id=" + ObsCore.NextId() + " kind=sentry-fire path=" + path
                        + " own=" + OwnerKindOf(gun) + " master=" + Obs.Master());
                    return;
                }

                Obs.Line("stage=sentry-fire path=" + path + " own=" + OwnerKindOf(gun) + " master=" + Obs.Master());
            }
            catch { }
        }

        private static string OwnerKindOf(SentryGunInstance_Firing_Bullets gun)
        {
            PlayerAgent owner = null;
            try
            {
                if (gun != null && gun.m_core != null) owner = gun.m_core.Owner;
            }
            catch { owner = null; }
            return Obs.OwnerKind(owner);
        }

        /// <summary>
        /// 本端在命中解析点实际执行 <c>Dam_PlayerDamageLimb.BulletDamage</c> 时的入参与**最终写回值**。
        /// 只报"本端真的跑了这一跳"以及 dam 有没有被本端改写；<b>不</b>推断主机结算，也不代表主机会免伤。
        /// 热路径顺序（审查 P3-1）：先判开关、先抢配额，拿到了才读两个只读系数并拼行。
        /// </summary>
        internal static void ClientLimb(bool sentry, float before, float after, Dam_PlayerDamageBase victim,
            Dam_PlayerDamageLimb limb, string verdict)
        {
            try
            {
                bool full;
                try { full = Obs.FullOn; } catch { return; }

                if (!full)
                {
                    bool sample;
                    try { sample = Obs.SampleOn; } catch { return; }
                    if (!sample) return;
                    if (!ObsCore.Claim("client-limb", Obs.PerKindLimit)) return;
                    Obs.SampleLine("id=" + ObsCore.NextId() + " " + Body(sentry, before, after, victim, limb, verdict));
                    return;
                }

                Obs.Line("stage=client-limb " + Body(sentry, before, after, victim, limb, verdict));
            }
            catch { }
        }

        private static string Body(bool sentry, float before, float after, Dam_PlayerDamageBase victim,
            Dam_PlayerDamageLimb limb, string verdict)
        {
            float ffm = float.NaN, part = float.NaN;
            try
            {
                var pd = victim != null ? victim.m_playerData : null;
                if (pd != null) ffm = pd.friendlyFireMulti;
            }
            catch { }
            try
            {
                if (limb != null) part = limb.m_damageMultiplier;
            }
            catch { }

            return "kind=client-limb sentry=" + (sentry ? "True" : "False")
                + " before=" + ObsCore.F(before)
                + " after=" + ObsCore.F(after)
                + " rewrote=" + (before != after ? "yes" : "no")
                + " ffm=" + (float.IsNaN(ffm) ? "na" : ObsCore.F(ffm))
                + " part=" + (float.IsNaN(part) ? "na" : ObsCore.F(part))
                + " verdict=" + (string.IsNullOrEmpty(verdict) ? "na" : verdict)
                + " master=" + Obs.Master();
        }
    }
}
