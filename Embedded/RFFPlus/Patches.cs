using System;
using Agents;
using HarmonyLib;
using Player;
using SNetwork;

namespace RFFPlus
{
    /// <summary>投递层/命中解析点算出的"HP 改写计划"（与数据包无关）。</summary>
    public readonly struct HpRewritePlan
    {
        /// <summary>本次命中是否需要在 HP 扣减点改写 damage。</summary>
        public readonly bool Armed;

        /// <summary>damage 的乘数：免伤 0；免伤关 = 友伤倍率（≤0 时已归一化为 1.0）。</summary>
        public readonly float Multiplier;

        /// <summary>
        /// 1.0.14 T2：这一次命中对**原生受击反馈**要做的事（保留 / 归一 / 补一次 / 抑制）。
        /// 只有本机受害（<see cref="DamagePoint.Local"/>）会得到非 Pass 的计划。
        /// </summary>
        public readonly FeedbackAction FeedbackPlan;

        /// <summary>1.0.14 T2：补/归一用的视觉幅度（有界常量；只在 Amplify / Supplement 时有意义）。</summary>
        public readonly float FeedbackAmplitude;

        public HpRewritePlan(bool armed, float multiplier,
            FeedbackAction feedbackPlan = FeedbackAction.Pass, float feedbackAmplitude = 0f)
        {
            Armed = armed;
            Multiplier = multiplier;
            FeedbackPlan = feedbackPlan;
            FeedbackAmplitude = feedbackAmplitude;
        }

        public static HpRewritePlan None => default;
    }

    /// <summary>哨戒炮开火标志的快照（供 Harmony <c>__state</c> 保存/恢复）。</summary>
    internal readonly struct SentryFireState
    {
        internal readonly bool WasActive;
        internal readonly PlayerAgent PreviousOwner;

        internal SentryFireState(bool wasActive, PlayerAgent previousOwner)
        {
            WasActive = wasActive;
            PreviousOwner = previousOwner;
        }
    }

    /// <summary>
    /// 免伤模式 · 命中解析点。
    ///
    /// 1.0.0x ~ 1.0.3：这里 <c>return false</c> 整段跳过 <c>Dam_PlayerDamageLimb.BulletDamage</c>。
    /// 1.0.4：改成把 <c>dam</c> 压到 0 —— 数据包因此变成 0，下游（受击语音/视觉等）全部拿不到真实伤害。
    /// 1.0.5：<b>一个字都不改 dam</b>，只决定"这一次命中要不要把 HP 压 0 / 按倍率缩放"，
    /// 并在本次同步调用内武装 <see cref="HpRewriteScope"/>，由 HP 扣减点落地。
    /// </summary>
    [HarmonyPatch(typeof(Dam_PlayerDamageLimb), nameof(Dam_PlayerDamageLimb.BulletDamage))]
    internal static class Patch_LimbBulletDamage
    {
        private static bool Prefix(Dam_PlayerDamageLimb __instance, ref float dam, Agent sourceAgent, out int __state)
        {
            // 第一句就记录进入深度：之后无论抛异常还是嵌套，Finalizer 都能精确还原（item 9）。
            __state = HpRewriteScope.Depth;
            ReflectPatches.PushHitCategory();

            float original = dam;
            bool armed = false;
            float multiplier = 0f;

            // 1.0.14 T2（审查 P2-3）：**先拿类别，再读可能抛错的配置**。
            // 这里（命中解析点）跑在开枪者机器上、处在这一次命中的同步调用里，所以类别是可证明的：
            //   * 同步开火栈内或来源是 AgentType.SentryGun ⇒ 炮台；
            //   * 否则来源是 PlayerAgent ⇒ 枪械；
            //   * 都不是 ⇒ Unknown（不冒充任何一类）。
            bool sentryFire;
            bool sourceIsPlayer;
            DamageCategory category = DamageCategory.Unknown;
            try
            {
                sentryFire = ReflectPatches.IsSentryFire;
                sourceIsPlayer = sourceAgent != null && sourceAgent.TryCast<PlayerAgent>() != null;
                bool sentrySource = sentryFire || ReflectPatches.IsSentrySource(sourceAgent);
                if (sentrySource) category = DamageCategory.Sentry;
                else if (sourceIsPlayer) category = DamageCategory.Gun;
            }
            catch (Exception probe)
            {
                Diag.Fault("limb-category", probe);
                sentryFire = false;
                sourceIsPlayer = false;
            }

            try
            {
                var config = ReflectPatches.Snapshot();

                var input = DamageCompose.Limb(config, SNet.IsMaster, category, sourceIsPlayer, original);
                var decision = DamageResolver.Resolve(input);

                // 1.0.14 T6-FFM1：把「主机已确认远端受害」的出站归零**前移到命中解析点**。
                // 原生紧接着做的是 mulss [rdi+0x20]（m_damageMultiplier，部位系数）
                // 与 mulss [m_playerData+0x54]（friendlyFireMulti），随后才 call
                // Dam_SyncedDamageBase.BulletDamage 打包/发包（0x1619189 / 0x16191A1 / 0x1619223）。
                // 本机在乘算之前把这一次的 dam 置 0，等价于「本次调用倍率 0」，
                // 不写共享 PlayerDataBlock、不改全局倍率、不碰任何裸偏移。
                //
                // 守卫**直接复用** 1.0.13 的 <see cref="SendZeroGuard.ShouldZero"/>（唯一一条发送端归零规则），
                // 不再手写一套判据 —— 手写会造成漂移（本轮的缺项正是漂移导致的）：
                //   * 配置必须**读得到**（<c>TryReadImmunity</c>）：读不到 ⇒ 一个字节都不改（F3 规则）；
                //   * 敌人来源一律不动（<c>IsEnemySource</c>，防御纵深）；
                //   * 类别必须已证明（Unknown 一律不动）、该类别免伤开关真的开着；
                //   * 受害者必须是真实玩家组件且**正向确认为远端** —— 主机自己（Local）与身份不可读（Unknown）
                //     一律保留原始值：反伤、受击反馈、本地落地都要这个 original。
                // 归零后 synced base 的 ZeroSendDamage 会因 before<=0 自然跳过（日志会标 already-zero），
                // 不会重复计数、也不会再改一次值。
                if (SNet.IsMaster && category == DamageCategory.Sentry)
                {
                    try
                    {
                        bool immunityKnown = ReflectPatches.TryReadImmunity(category, out bool immunityOn);
                        bool sourceIsEnemy = ReflectPatches.IsEnemySource(sourceAgent);
                        Dam_PlayerDamageBase boundVictim = __instance != null ? __instance.m_base : null;
                        string identity;
                        var locality = ReflectPatches.ClassifyVictim(boundVictim, out identity);
                        bool remote = locality == ReflectPatches.VictimLocality.Remote;

                        bool zero = immunityKnown && SendZeroGuard.ShouldZero(category, SNet.IsMaster, immunityOn,
                            sourceIsEnemy, boundVictim != null, remote, dam);

                        if (zero)
                        {
                            float beforeZero = dam;
                            dam = 0f;
                            Diag.Ffm1("limb-zero-remote", beforeZero, dam, identity, boundVictim, __instance);
                        }
                        else
                        {
                            string stage;
                            if (!immunityKnown || !immunityOn) stage = "limb-keep-config";
                            else if (sourceIsEnemy) stage = "limb-keep-enemy";
                            else if (locality == ReflectPatches.VictimLocality.Local) stage = "limb-keep-local";
                            else stage = "limb-keep-unknown";
                            Diag.Ffm1(stage, dam, dam, identity, boundVictim, __instance);
                        }
                    }
                    catch (Exception probeZero) { Diag.Fault("limb-ffm1", probeZero); }
                }

                // 交给原方法的最终 dam：客机在这里压包时是 0，其余情况保持真实值。
                // 诊断必须记这个最终值（复审 F2 残留：原来在压包行写 packet=original，与事实相反）。
                // 1.0.14 T6-FFM1：这里必须是**最终交给原方法的 dam**（可能已被上面的前移归零），
                // 不再固定写 original —— 否则日志会把「已归零」记成「仍为原值」。
                float packetAfter = decision.PacketSuppress ? 0f : dam;

                Diag.Limb(input, decision, sourceAgent, original, packetAfter);

                // 客机路径（1.0.8）：本机在命中解析点没有权威结算（limb 组件跑在开枪者机器上），
                // 只能在发包前压伤害。注意这不等于"客机 HP 层没有消费者"——投递层
                // ReceiveBulletDamage → OnIncomingDamage 会在这台机器上真正落血，那条路径由
                // HandleIncomingBulletDamage 的 Base/Local 分支单独压 HP（11-13 日志 230 条 hp-rewrite）。
                if (decision.PacketSuppress)
                {
                    dam = 0f;
                    Diag.LocalPacketSuppressed(DamagePoint.Limb, category == DamageCategory.Sentry);
                }
                else
                {
                    armed = decision.HpWrite.HasValue;
                    if (armed) multiplier = decision.HpWrite.Value;
                }

                // 1.0.14 T6-FFM1（审查 B1）：客机在命中解析点**实际执行这一跳**时的入参与**最终写回值**。
                // 必须在压包**之后**取 dam —— 否则 rewrote= 永远读到压包前的原值（恒 no，证据行失真）。
                // 独立 try/catch：观察异常绝不冒泡到外层 catch（那会把这次写回拖进保守兜底），
                // 也不改变已经完成的 dam 写回结果。
                if (!SNet.IsMaster)
                {
                    try
                    {
                        Dam_PlayerDamageBase seenVictim = __instance != null ? __instance.m_base : null;
                        ObsStage.ClientLimb(category == DamageCategory.Sentry, original, dam, seenVictim,
                            __instance, decision.Verdict);
                    }
                    catch { }
                }
            }
            catch (Exception error)
            {
                // 未知/异常 → 保守兜底：免伤开着就一定不要造成友伤。
                // 兜底按"本机是不是权威端"分流：主机武装 HP 帧；客机在命中解析点只能压发包前的数据包，
                // 且必须尊重「客户端自救压包」开关（关 = 一个字节都不改）。
                Diag.Fault("limb", error);
                try
                {
                    // 1.0.14 T2：分类开关在异常路径照样生效；类别已在 try 之前算好（可能是 Unknown）。
                    if (ReflectPatches.ImmunityFor(category))
                    {
                        if (SNet.IsMaster)
                        {
                            armed = true;
                            multiplier = 0f;
                        }
                        else if (ReflectPatches.ClientSelfSuppressOn())
                        {
                            // 1.0.11：异常路径也必须尊重「客户端自救压包」开关。
                            // 1.0.10 这里无条件 dam = 0，开关关掉（"一个字节都不改"）在异常路径下失效。
                            dam = 0f;
                        }
                    }
                }
                catch (Exception nested) { Diag.Fault("limb-fallback", nested); }
            }

            // 主机：dam 全程保持原值 —— 数据包、受击语音、受击视觉、其它下游逻辑都拿到真实伤害。
            // 客机（1.0.8）：本机没有权威结算，只能在发包前把 dam 压 0，否则主机没装插件时队友照掉血。
            // limb 组件拿不到受击者实例 → 该帧是"受击者未知"通配帧（签名里根本没有 victim 参数，
            // 因此不可能被误绑到某个 Damage 组件上）；真正落地时以内层 receive 帧为准（1.0.6）。
            // 1.0.14 T3：把这次命中已证明的类别留给同一次同步链上的 receive（Finalizer 按深度还原）。
            // 1.0.14 T5（父级 P1）：类别绑定到**真实受害组件** —— limb 的 `m_base` 就是这一跳的
            // Dam_PlayerDamageBase（interop 已确认该成员类型）。读不到才留在通配记录上（后续按"身份不可读"处理）。
            if (category != DamageCategory.Unknown)
            {
                Dam_PlayerDamageBase boundVictim = null;
                try { boundVictim = __instance != null ? __instance.m_base : null; }
                catch (Exception probe) { Diag.Fault("limb-m-base", probe); }
                ReflectPatches.SetHitCategory(boundVictim, category);
            }

            HpRewriteScope.EnterLimb(armed, multiplier);
            return true; // 永不跳过原方法
        }

        /// <summary>唯一出栈点（正常返回、异常、嵌套都按 <c>__state</c> 还原）。</summary>
        private static void Finalizer(int __state)
        {
            HpRewriteScope.RestoreDepth(__state);
            ReflectPatches.PopHitCategory(__state);
        }
    }

    /// <summary>
    /// 主机权威投递路径 · 非本地玩家（<c>Dam_PlayerDamageBase.ReceiveBulletDamage</c>）。
    /// 决策 + 反伤结算在这里；<b>不写 data.damage</b>，只武装 HP 改写计划（绑定受击者实例）。
    /// </summary>
    [HarmonyPatch(typeof(Dam_PlayerDamageBase), nameof(Dam_PlayerDamageBase.ReceiveBulletDamage))]
    internal static class Patch_BaseReceiveBulletDamage
    {
        private static void Prefix(Dam_PlayerDamageBase __instance, ref pBulletDamageData data, out int __state)
        {
            __state = HpRewriteScope.Depth;
            HpRewritePlan plan = ReflectPatches.HandleIncomingBulletDamage(__instance, ref data, DamagePoint.Base);
            HpRewriteScope.EnterReceive(__instance, plan.Armed, plan.Multiplier);
        }

        private static void Finalizer(int __state)
        {
            HpRewriteScope.RestoreDepth(__state);
        }
    }

    /// <summary>
    /// 主机权威投递路径 · 本地玩家（<c>Dam_PlayerDamageLocal.ReceiveBulletDamage</c>）。
    /// 与 base 版同构；本机玩家的 Hitreact/语音在同一个原生方法里，数据包保持真实值才能触发。
    /// 1.0.14：这里也是<b>受击反馈补偿</b>唯一的武装点 —— 本机玩家的伤害组件才有本机 Hitreact。
    /// </summary>
    [HarmonyPatch(typeof(Dam_PlayerDamageLocal), nameof(Dam_PlayerDamageLocal.ReceiveBulletDamage))]
    internal static class Patch_LocalReceiveBulletDamage
    {
        private static void Prefix(Dam_PlayerDamageLocal __instance, ref pBulletDamageData data, out int __state)
        {
            __state = HpRewriteScope.Depth;
            HpRewritePlan plan = ReflectPatches.HandleIncomingBulletDamage(__instance, ref data, DamagePoint.Local);
            HpRewriteScope.EnterReceive(__instance, plan.Armed, plan.Multiplier,
                plan.FeedbackPlan, plan.FeedbackAmplitude);

            // 1.0.14 T2（审查 P1-1）：包内伤害是 0 时，原生很可能**根本不调用** Hitreact（或只拿到 0），
            // 只靠 Hitreact 前缀补不了。这里在"可确认的接收路径"里主动补一次纯表现调用：
            //   * 只在决策给出 FeedbackAction.Supplement（= 本机受害 + 免伤压制 + 该类别反馈开）时；
            //   * 走的是原生自己的 Dam_PlayerDamageLocal.Hitreact（不写 HP、不发网络）；
            //   * 用重入闩放行我们这一次调用，并把该帧标记为"已补"，随后原生的重复调用会被跳过。
            if (plan.FeedbackPlan != FeedbackAction.Supplement) return;

            try
            {
                float amplitude;
                if (!HpRewriteScope.TryClaimSupplement(__instance, out amplitude)) return;

                HpRewriteScope.EnterFeedbackCall();
                try
                {
                    __instance.Hitreact(amplitude, SafeDirection(data));
                }
                finally
                {
                    HpRewriteScope.ExitFeedbackCall();
                }

                Diag.Hitreact(data.damage.Get(SafeHealthMaxOf(__instance)), amplitude, "supplement");
            }
            catch (Exception error)
            {
                Diag.Fault("hitreact-supplement", error);
            }
        }

        private static void Finalizer(int __state)
        {
            HpRewriteScope.RestoreDepth(__state);
        }

        /// <summary>包内方向（<c>LowResVector3_Normalized</c>）→ <c>Vector3</c>；读不出给零向量（纯表现，不参与伤害）。</summary>
        private static UnityEngine.Vector3 SafeDirection(in pBulletDamageData data)
        {
            try { return data.direction.Value; }
            catch (Exception error)
            {
                Diag.Fault("hitreact-direction", error);
                return default(UnityEngine.Vector3);
            }
        }

        private static float SafeHealthMaxOf(Dam_PlayerDamageBase victim) => ReflectPatches.SafeHealthMax(victim);
    }

    /// <summary>
    /// 受击反馈点（1.0.14 新增，第 8 个 Harmony 目标）：<c>Dam_PlayerDamageLocal.Hitreact</c>。
    ///
    /// 为什么挂它：interop 实测（Survival / Toa 两档 `Modules-ASM.dll`）
    /// <c>public void Hitreact(float damage, Vector3 direction, bool triggerCameraShake = true,
    /// bool triggerGenericDialog = true, bool pushPlayer = false)</c> —— 首参就是<b>受击视觉幅度</b>，
    /// 参数名来自 il2cpp global-metadata，不是反编译猜的。
    ///
    /// 1.0.14 T2 语义（审查 P1-1）：开关表达的是**保留 / 抑制**，不是"可选放大"：
    ///   * 绑定受击者组件（<c>__instance</c> 的原生指针必须与武装帧一致）；
    ///   * 反馈 OFF ⇒ 跳过这一次原生表现调用（<c>return false</c>），HP / 反伤早已在别的方法里结算；
    ///   * 反馈 ON 且原生幅度是合法正数 ⇒ <b>原样放行</b>（绝不放大真实反馈）；
    ///   * 反馈 ON 但原生幅度是 0 / NaN / ∞ / 负数 ⇒ 归一成有界可见值（Amplify）；
    ///   * 我们自己在接收路径补过（重入闩）⇒ 原样放行那一次。
    /// </summary>
    [HarmonyPatch(typeof(Dam_PlayerDamageLocal), nameof(Dam_PlayerDamageLocal.Hitreact))]
    internal static class Patch_LocalHitreact
    {
        private static bool Prefix(Dam_PlayerDamageLocal __instance, ref float damage)
        {
            // 重入：这一就是我们自己在接收前缀里补的那次调用，必须放行。
            if (HpRewriteScope.InFeedbackCall) return true;

            try
            {
                FeedbackAction plan;
                float amplitude;
                bool runOriginal;
                if (!HpRewriteScope.TryDecideNativeFeedback(__instance, out plan, out amplitude, out runOriginal))
                    return true;
                if (!runOriginal)
                {
                    Diag.Hitreact(damage, 0f, HitFeedbackPolicy.SuppressNative(plan) ? "suppress" : "supplement-dup");
                    return false;
                }
                if (plan == FeedbackAction.Pass) return true;

                float requested = damage;
                float applied = HitFeedbackPolicy.Resolve(plan, requested, amplitude);
                if (applied != requested)
                {
                    damage = applied;
                    Diag.Hitreact(requested, applied, "amplify");
                }

                return true;
            }
            catch (Exception error)
            {
                Diag.Fault("hitreact", error);
                return true; // 异常一律不阻断原生表现
            }
        }
    }

    /// <summary>
    /// HP 扣减点（1.0.5 唯一允许改写数值的地方）。
    ///
    /// 证据（本机 GameAssembly.dll，capstone 反汇编）：
    ///   * <c>Dam_SyncedDamageBase.BulletDamage</c>(0x161DCD0) 只发 <c>SendPacket</c>，或在 SendLocally 时经虚槽
    ///     [klass+0x400] <b>同步</b>分派到 <c>ReceiveBulletDamage</c>；
    ///   * <c>Dam_PlayerDamageLocal.ReceiveBulletDamage</c>(0x161A280) <b>不调用</b> base(0x1617420)，
    ///     两条投递路径各自只调一次 <c>OnIncomingDamage</c>(0x1616A00)（0x161A4A1 / 0x161A5DD），无零值早退；
    ///   * <c>OnIncomingDamage</c> 体内 0x1616CF0 <c>subss xmm6, xmm8</c> 即扣血，xmm8 在入口由 xmm1
    ///     （第一个 float 参数 damage）赋值 ⇒ 只改该参数即可改 HP，且不回传调用方，Hitreact 仍拿真实伤害。
    ///
    /// 因此"limb 只武装、OnIncomingDamage 消费"成立：一次命中不会双结算，也不需要回退成改数据包。
    /// 1.0.6：<b>受击者同一性一律比原生指针</b>（见 <see cref="HpRewriteScope.CompareNativeIdentity"/>），
    /// 并且"帧存在但被拒"必须无条件留一行，避免再次出现"日志里 0 条 hp 行、免伤其实没生效"。
    /// </summary>
    [HarmonyPatch(typeof(Dam_PlayerDamageBase), nameof(Dam_PlayerDamageBase.OnIncomingDamage))]
    internal static class Patch_PlayerOnIncomingDamage
    {
        private static void Prefix(Dam_PlayerDamageBase __instance, ref float damage, Agent sourceAgent)
        {
            try
            {
                float before = damage;
                var result = HpRewriteScope.TryApply(__instance, ref damage);

                if (result.Applied) Diag.Hp(before, damage, sourceAgent);

                // 两种留痕语义互斥（见 Diag.HpSkip / Diag.HpIdentity）：
                //   * 改写成功但身份只能判"未知" → 独立的 hp-identity action=applied 行；
                //   * 没有改写（帧被拒 / 已消费 / 未武装）→ hp-skip 行。
                // 这样"出现 hp-skip ⇒ 这一次 HP 没被改写"这条读法永远成立。
                if (result.NeedsReport)
                {
                    if (result.Applied)
                    {
                        Diag.HpIdentity(result.Reason, result.Depth, result.VictimPointer,
                            result.InstancePointer, result.VictimBound, result.Armed);
                    }
                    else
                    {
                        Diag.HpSkip(result.Reason, result.Depth, result.VictimPointer,
                            result.InstancePointer, result.VictimBound, result.Armed);
                    }
                }

                // 无帧兜底（1.0.10 引入，1.0.11 收窄 + 加门控）：没有帧时，只有"能证明是炮台"的伤害才在这里压 0。
                // 证据修正：1.0.10 依据的"客机 0 条 receive"来自 诊断=False 的会话，而放行留痕 Diag.ReceivePass
                // 受诊断开关限制 —— 那条推断不成立；11-13 客机会话（同样 诊断=False）有 230 条命中判决 receive 行，
                // 说明投递层在客机上确实在跑。因此这里只兜"帧缺席 + 炮台证据"（窗口 / SentryGun agent），
                // 不再用"来源是不是玩家"当判据（那会把玩家的爆炸/近战一起免掉），也不再覆盖玩家来源的子弹
                // —— 子弹在 limb/receive 两个入口都有帧，帧缺席的玩家伤害没有证据支持。
                // 门控：客机 + 「客户端自救压包」=false ⇒ 本机一个字节都不改（含此处），见 TryFailsafeSuppress。
                // 只在 depth==0（一个帧都没有）时生效：内层帧已裁决过的情况一律不重复处理。
                if (!result.Applied && HpRewriteScope.Depth == 0 && damage != 0f)
                {
                    string failsafe = ReflectPatches.TryFailsafeSuppress(sourceAgent, ref damage);
                    if (failsafe != null) Diag.HpFailsafe(before, damage, sourceAgent, failsafe);
                }
            }
            catch (Exception error)
            {
                Diag.Fault("hp", error);
            }
        }
    }

    /// <summary>哨戒炮开火期间标记来源（仅有主机执行），供反伤/免伤归属到放置者。</summary>
    [HarmonyPatch(typeof(SentryGunInstance_Firing_Bullets), nameof(SentryGunInstance_Firing_Bullets.FireBullet))]
    internal static class Patch_SentryFireBullet
    {
        private static void Prefix(SentryGunInstance_Firing_Bullets __instance, out SentryFireState __state)
        {
            // 第一句保存快照：Postfix/Finalizer 都用它做"绝对还原"，因此嵌套与异常都不会中途清标志。
            __state = ReflectPatches.CaptureSentryState();
            ReflectPatches.BeginSentryBurst(__instance, "burst-begin");

            // 1.0.14 T6-FFM1：开火窗口的放置者三态（own / remote / unknown）。
            // 开火 ≠ 命中 —— 本行只证明"这一端确实在跑该炮台的开火函数"，不能当伤害来源证据。
            ObsStage.SentryFire(__instance, "fire-bullet");
        }

        private static void Postfix(SentryFireState __state)
        {
            ReflectPatches.RestoreSentryState(__state);
        }

        private static void Finalizer(SentryFireState __state)
        {
            ReflectPatches.RestoreSentryState(__state);
        }
    }

    [HarmonyPatch(typeof(SentryGunInstance_Firing_Bullets), nameof(SentryGunInstance_Firing_Bullets.UpdateFireShotgunSemi))]
    internal static class Patch_SentryUpdateFireShotgunSemi
    {
        private static void Prefix(SentryGunInstance_Firing_Bullets __instance, out SentryFireState __state)
        {
            __state = ReflectPatches.CaptureSentryState();
            ReflectPatches.BeginSentryBurst(__instance, "burst-begin-shotgun");
            ObsStage.SentryFire(__instance, "fire-shotgun");
        }

        private static void Postfix(SentryFireState __state)
        {
            ReflectPatches.RestoreSentryState(__state);
        }

        private static void Finalizer(SentryFireState __state)
        {
            ReflectPatches.RestoreSentryState(__state);
        }
    }

    /// <summary>
    /// 第 7 个 Harmony 目标（1.0.12 R3/R4）：<c>Dam_SyncedDamageBase.BulletDamage</c>（9 参；与 limb 的同名方法**无继承关系**）。
    ///
    /// 为什么需要它（类型层事实，非实机推断）：
    ///   * Dam_PlayerDamageLimb 继承 MonoBehaviour、Dam_SyncedDamageBase 是伤害组件基类，**两者不相关**；
    ///     各自在自己层次里有同名虚方法。limb 持有 m_base : Dam_PlayerDamageBase，并在 0x1619223
    ///     **直接 call** 其继承来的 base 实现（0x161DCD0）—— 这不是"同一个 slot 覆盖"。
    ///   * 但存在类型层通路：Dam_PlayerDamageBase / Dam_PlayerDamageLocal 都没有 override BulletDamage，
    ///     所以当**接收者是玩家伤害组件本体**（而非 limb）时，虚派发执行 synced 基类实现、不经过 limb。
    ///     1.0.11 / R2 只挂 limb + 两个 Receive + OnIncoming，覆盖不到这类接收者。
    ///   * 炮台命中是否真的走到这条通路**仍未实机证明**；本类只补"发送侧"的方法层覆盖，不改写既有判据。
    ///
    ///   0. （<b>1.0.13 新增</b>）<b>发伤端归零</b>：只要"权威端 + 免伤开 + 正向炮台归属 + 目标确为玩家伤害组件"，
    ///      就把 <b>真正会被原方法打包出站的 dam</b> 置 0（见 <see cref="ZeroSentrySendDamage"/>）。
    ///      这是"炮台对人的伤害"唯一能传到远端的位置 —— 仅仅在主机本地改写 HP 帧，改不到远端那次扣血；
    ///      与参考实现 Mogiven-SentryNoFF 的落点同层（它 `return false` 跳过整个原方法，本实现<b>不跳过</b>，
    ///      原方法的其余流程照常执行）。深度 &gt; 0（limb→base 同一次命中）与深度 0（直达 base）都会走这条；
    ///   1. <b>先读作用域深度</b>：深度 &gt; 0 时先做上面第 0 条的发伤端归零；闸门不过 ⇒ 原样返回
    ///      （<b>不做 TryCast</b>、不改 dam、不推帧），仅在诊断打开时留 <c>action=skip-existing-scope depth=N</c>；
    ///      不假设该作用域一定是 limb（也可能来自外层 receive 帧）；
    ///   1b. 深度 0：非玩家伤害组件（敌人 / 屏障 / 静态）⇒ 返回（诊断打开时留 <c>skip-non-player</c>）；
    ///      玩家组件 ⇒ 留 <c>enter-player-direct</c> 后进入归属与决策（决策行 <c>suppress|arm|pass</c> 紧随其后）；
    ///   2. 深度 &gt; 0 时既不推帧也不额外改归属 ⇒ limb→base 只按原路径处理一次，本类不留第二帧；
    ///   3. 归属复用 <see cref="SentryAttribution"/>：敌人最优先；同步发射作用域内的炮台 / 玩家来源 / SentryGun agent
    ///      才进入结算；来源读不出且无同步上下文 ⇒ 放行（不按时间窗猜）；
    ///   4. 不跳过原方法、不改包内容以外的东西：客机压包（dam=0）/ 主机炮台归零（dam=0）时原方法仍会执行
    ///      （保留其余原版流程）；普通玩家来源的子弹主机仍保持 dam 原值、只推一帧让 <c>OnIncomingDamage</c> 压 HP；
    ///   5. 不做反伤 / 不调 <c>SendSetHealth</c>（那是投递层的事），也不乘系数（那是 limb 的事）；
    ///   6. 「客户端自救压包」=false 时一个字节都不改；免伤关 ⇒ 与 limb 一致地放行（含发伤端归零）。
    /// </summary>
    [HarmonyPatch(typeof(Dam_SyncedDamageBase), nameof(Dam_SyncedDamageBase.BulletDamage))]
    internal static class Patch_SyncedBulletDamage
    {
        private static void Prefix(Dam_SyncedDamageBase __instance, ref float dam, Agent sourceAgent, out int __state)
        {
            // 第一句固定 __state：异常/嵌套都由 Finalizer 精确还原（与 limb / receive 同一套约定）。
            __state = HpRewriteScope.Depth;

            Dam_PlayerDamageBase victim = null;
            bool armed = false;
            float multiplier = 0f;
            bool scoped = false;
            // 1.0.14：异常兜底要按分类取生效免伤 —— "这一次是不是炮台"这个便宜判定在 try 里尽力赋值，
            // 读不到就是 false（按枪械分类查），绝不因为异常把用户关掉的分类重新打开。
            bool sentryEvidenceForFallback = false;
            // 1.0.14：发伤端归零是**炮台专用**路径，所以这里读的是"炮台生效免伤"（总闸 && 炮台开关）。
            // 仍然先做"可靠读取"再兜底（F3）：读不到值就不能改出站数据。
            bool immunityKnown = false;
            bool immunityValue = false;

            try
            {
                // 1) 先读作用域深度（不碰目标对象）：让"进了 base 但让位"与"根本没进"在诊断里可区分。
                //    1.0.13：**让位 ≠ 放行**。limb → base 是同一次命中的两节，出站包由 base 打包，
                //    所以这里必须先做"发伤端归零"，再让位；只有闸门不过时才保持 R4 的"不碰目标对象"。
                int depth = HpRewriteScope.Depth;
                if (depth > 0)
                {
                    // F6：这条路径没有别的配置读取点，独立读一次即可（热重载语义与 depth 0 路径一致）。
                    // 1.0.14 T3：limb → base 是同一次命中，类别由 limb 前缀放在同一条调用链上；
                    // 没有时退回 Unknown（不免伤），绝不猜炮台。
                    DamageCategory chainCategory = ReflectPatches.CategoryFor(__instance);
                    if (ReflectPatches.TryReadImmunity(chainCategory, out immunityValue))
                    {
                        immunityKnown = true;
                        if (ZeroSendDamage(__instance, sourceAgent, depth, null, chainCategory, immunityValue, ref dam))
                        {
                            return;
                        }
                    }
                    // 1.0.14 T6-FFM1（审查 P3-2）：上游（limb 前移归零 / 更早的同类归零）已经把这次 dam 抹成 0 时，
                    // 这里会因 before<=0 早退 —— 语义是"已经是 0，不需要再改"，不是"被跳过"。分开记，避免读日志的人误判。
                    Diag.SyncedBase(dam <= 0f ? "skip-already-zero" : "skip-existing-scope",
                        ReflectPatches.IsSentryFire, dam <= 0f ? "already-zero" : "none", dam, dam, depth);
                    return;
                }

                // 2) 深度 0 才判接收者：只处理玩家伤害组件。
                victim = ReflectPatches.AsPlayerDamageComponent(__instance);
                if (victim == null)
                {
                    Diag.SyncedBase("skip-non-player", ReflectPatches.IsSentryFire, "none", dam, dam, 0);
                    return;
                }

                scoped = true;
                var config = ReflectPatches.Snapshot();
                // F6：本次决策的免伤值就是唯一一次快照的读数，归零判据复用同一份，不再二次 Snapshot。
                bool sentryFire = ReflectPatches.IsSentryFire;
                // 1.0.14：给异常兜底留一份"这一次是不是炮台"的判定（与 limb 层同一判据，不含时间窗）。
                sentryEvidenceForFallback = sentryFire || ReflectPatches.IsSentrySource(sourceAgent);
                // 存在性证据：本次确实从"玩家伤害组件本体"直连进入了 base（与让位/未进入区分）。
                Diag.SyncedBase("enter-player-direct", sentryFire, "direct", dam, dam, 0);

                bool sourceResolved = sourceAgent != null;
                bool sourceIsPlayer = false;
                bool sourceIsSentry = false;
                bool sourceIsEnemy = false;
                if (sourceResolved)
                {
                    sourceIsPlayer = sourceAgent.TryCast<PlayerAgent>() != null;
                    sourceIsSentry = !sourceIsPlayer && ReflectPatches.IsSentrySource(sourceAgent);
                    sourceIsEnemy = !sourceIsPlayer && !sourceIsSentry && ReflectPatches.IsEnemySource(sourceAgent);
                }

                AttackerAttribution attribution = SentryAttribution.Resolve(
                    sentryFire, sourceResolved, sourceIsPlayer, sourceIsSentry, sourceIsEnemy);

                float before = dam;
                if (!attribution.Friendly)
                {
                    Diag.SyncedBase("pass", attribution.Sentry, attribution.Evidence, before, dam);
                    return;
                }

                // 1.0.14 T3：类别取**归属可证明的结果**（炮台 agent / 同栈开火 ⇒ 炮台；玩家 ⇒ 枪械），
                // 归属判不出但同一条同步链已证明过类别时用链上的值；否则 Unknown（不免伤）。
                DamageCategory sendCategory = attribution.Category != DamageCategory.Unknown
                    ? attribution.Category
                    : ReflectPatches.CategoryFor(__instance);
                immunityValue = config.ImmunityFor(sendCategory);
                immunityKnown = true;

                // 与 limb 同一份决策：客机压发包前数值，主机只武装 HP 帧（不在这里反噬）。
                var input = DamageCompose.Limb(config, SNet.IsMaster, attribution.Category, sourceIsPlayer, dam);
                var decision = DamageResolver.Resolve(input);

                if (decision.PacketSuppress)
                {
                    dam = 0f;
                    Diag.SyncedBase("suppress", attribution.Sentry, attribution.Evidence, before, dam);
                }
                else
                {
                    armed = decision.HpWrite.HasValue;
                    if (armed) multiplier = decision.HpWrite.Value;

                    // 1.0.13（S2 / F1）：只有**正向确认为远端**的玩家受害者才归零。
                    // 受害者是主机自己时保持原值 ⇒ 原生 SendLocally → ReceiveBulletDamage 仍按真实 original
                    // 计算反伤（远端放置者），旧的 HP/反伤/受击语义不变。
                    // 归零发生在决策行之前，所以 after= 记录的就是最终交回原方法的值。
                    ZeroSendDamage(__instance, sourceAgent, 0, victim, sendCategory, immunityValue, ref dam);
                    Diag.SyncedBase(armed ? "arm" : "pass", attribution.Sentry, attribution.Evidence, before, dam);
                }
            }
            catch (Exception error)
            {
                // 与 limb 的异常兜底同构：免伤开着就别造成友伤；客机压包必须先尊重自救开关。
                Diag.Fault("synced-base", error);
                try
                {
                    // 1.0.14：分类开关在异常路径照样生效（按"这一次是不是炮台"取生效免伤）。
                    if (scoped && ReflectPatches.ImmunityFor(sentryEvidenceForFallback ? DamageCategory.Sentry : DamageCategory.Unknown))
                    {
                        if (SNet.IsMaster)
                        {
                            armed = true;
                            multiplier = 0f;

                            // F3（review）：异常路径也补一次发伤端归零，但**只在证据可靠时**：
                            // 接收者已确认是玩家伤害组件（scoped）+ 免伤值被可靠读到（immunityKnown）。
                            // 归零函数自己还会重新确认炮台证据与"受害者为远端"，任一读不出 ⇒ 放行（不新增拦截）。
                            if (immunityKnown)
                            {
                                try { ZeroSendDamage(__instance, sourceAgent, 0, victim, ReflectPatches.CategoryFor(victim), immunityValue, ref dam); }
                                catch (Exception zeroError) { Diag.Fault("synced-base-fallback-zero", zeroError); }
                            }
                        }
                        else if (ReflectPatches.ClientSelfSuppressOn())
                        {
                            dam = 0f;
                        }
                    }
                }
                catch (Exception nested) { Diag.Fault("synced-base-fallback", nested); }
            }

            // 只有真的要改写 HP 时才入栈：客机压包 / 放行 / 免伤关都不留帧 ——
            // 否则一个"未武装帧"会挡住内层（如 SendLocally 之后的 receive 帧）与 HP 无帧兜底，属于多余副作用。
            if (scoped && armed) HpRewriteScope.EnterReceive(victim, true, multiplier);
        }

        /// <summary>
        /// 1.0.13：**发伤端归零** —— 把"真正会被原生方法打包出站"的 <c>dam</c> 改成 0。
        ///
        /// 为什么必须在 base 这一层改：主机侧的炮台命中会把数据包发给受害机，由**受害机自己**扣血；
        /// 主机本地那个 HP 帧（ThreadStatic、只活在一次同步调用栈内）消费不到远端那次扣血。
        /// 出站数值只来自本方法的 <c>dam</c> 形参（同类型另有 <c>m_bulletDamagePacket</c> +
        /// <c>SendPacket()</c>/<c>SendLocally()</c>，本方法没有第二个伤害输入），所以改这里才等于"远端收到 0"。
        ///
        /// 只做三件事：判定 → 写 <c>dam</c> → 留痕（<c>action=authoritative-zero</c>）。
        /// <b>不</b>推帧、<b>不</b>改归属、<b>不</b>反伤、<b>不</b>跳过原方法；原方法的其它流程照常执行。
        ///
        /// 闸门（顺序即安全约束，见 <see cref="SentrySendGuard.ShouldZero"/>）：
        ///   1. 正伤害才处理（0 / 负数不动）；
        ///   2. 必须能<b>正向</b>认出炮台：同一次同步开火调用栈，或来源是 <c>AgentType.SentryGun</c>；
        ///   3. 敌人来源优先 ⇒ 不动（炮台打敌人保持原版）；
        ///   4. 免伤关 / 配置读不到 ⇒ 一个字节都不改（免伤值由调用点传入，见 F6）；
        ///   5. 只有权威端（<c>SNet.IsMaster</c>）做 —— 客机本来就在 limb 层压包，行为不变；
        ///   6. 目标必须是玩家伤害组件（敌人 / 屏障 / 静态物体一律不动）；
        ///   7. 目标必须是<b>正向确认为远端</b>的玩家（1.0.13 S2 / review F1）：本地受害者走
        ///      <c>SendLocally → ReceiveBulletDamage → OnIncomingDamage</c>，压 0 会把"远端放置者反伤"吃掉；
        ///      身份读不出 / 证据矛盾一律<b>不</b>归零（fail-open，不冒充远端）。
        /// 闸门不过时**不碰目标对象**（<c>TryCast</c> 可能抛），从而保住 R4 的
        /// <c>skip-existing-scope</c> 契约：只有便宜判据全过之后才做类型判定。
        /// </summary>
        /// <param name="victim">
        /// 已经确认过的玩家伤害组件（深度 0 分支做过一次 <c>TryCast</c> 就直接传进来）；
        /// 传 <c>null</c> 时本方法会在便宜闸门全过之后自己判一次类型（<b>闸门不过不碰目标对象</b>）。
        /// </param>
        /// <param name="immunityOn">
        /// 同一次决策已经读到的「启用玩家子弹免伤」（F6：调用点只快照一次，这里<b>不</b>再读配置）。
        /// <c>false</c>（含"配置读不出"）⇒ 一个字节都不改。
        /// </param>
        /// <returns>是否真的把 <paramref name="dam"/> 改成了 0。</returns>
        private static bool ZeroSendDamage(Dam_SyncedDamageBase instance, Agent sourceAgent, int depth,
            Dam_PlayerDamageBase victim, DamageCategory category, bool categoryImmunityOn, ref float dam)
        {
            float before = dam;
            if (before <= 0f) return false;

            // 便宜判据（不碰目标对象、不读配置）：类别必须已证明（Unknown 一律不归零）。
            if (category == DamageCategory.Unknown) return false;
            if (!SNet.IsMaster || !categoryImmunityOn) return false;

            // 敌人来源优先 ⇒ 炮台/枪械打敌人保持原版。
            bool sourceIsEnemy = ReflectPatches.IsEnemySource(sourceAgent);
            if (sourceIsEnemy) return false;

            // 闸门全过之后才做类型判定（失败/异常 ⇒ 当"不是玩家"，宁可放行也不误压）。
            if (victim == null) victim = ReflectPatches.AsPlayerDamageComponent(instance);
            if (victim == null) return false;

            // F1（review）：只压**正向确认为远端**的受害玩家。
            // 本地受害者（主机自己）必须保持原值 —— 原生走 SendLocally → ReceiveBulletDamage →
            // OnIncomingDamage，那里按真实 original 给远端放置者反伤；压 0 会把反伤吃掉（S1 的真实回归）。
            // 身份读不出 / 证据矛盾 ⇒ 同样不归零（不冒充远端），只在诊断打开时留一行原因。
            string identity;
            var locality = ReflectPatches.ClassifyVictim(victim, out identity);
            bool confirmedRemote = locality == ReflectPatches.VictimLocality.Remote;

            if (!SendZeroGuard.ShouldZero(category, SNet.IsMaster, categoryImmunityOn, sourceIsEnemy,
                    victim != null, confirmedRemote, before))
            {
                bool isSentry = category == DamageCategory.Sentry;
                if (locality == ReflectPatches.VictimLocality.Unknown)
                {
                    Diag.SyncedBase("skip-remote-unknown", isSentry, identity, before, dam, depth);
                }
                else if (locality == ReflectPatches.VictimLocality.Local)
                {
                    Diag.SyncedBase("skip-local-victim", isSentry, identity, before, dam, depth);
                }
                else
                {
                    Diag.SyncedBase("skip-category-gate", isSentry,
                        SendZeroGuard.EvidenceFor(category) ?? "none", before, dam, depth);
                }
                return false;
            }

            dam = 0f;
            Diag.SyncedBase("authoritative-zero", category == DamageCategory.Sentry,
                SendZeroGuard.EvidenceFor(category) ?? "none", before, dam, depth);
            return true;
        }

        /// <summary>唯一出栈点（正常返回、异常、嵌套都按 <c>__state</c> 还原）。</summary>
        private static void Finalizer(int __state)
        {
            HpRewriteScope.RestoreDepth(__state);
        }
    }

    /// <summary>
    /// HP 改写作用域：只在"本机一次同步的命中解析/投递调用"内部有效。
    ///
    /// 生命周期：<c>Patch_LimbBulletDamage.Prefix</c> / <c>Patch_*ReceiveBulletDamage.Prefix</c> 入栈 →
    /// 原生方法体（内部调 <c>OnIncomingDamage</c>）→ <c>Finalizer(__state)</c> 按进入深度还原。
    ///
    /// 保证：
    ///   * 线程内（[ThreadStatic]）：别的线程的 HP 扣减永远看不到这一帧；
    ///   * 同步：调用返回后 <c>Depth</c> 回到进入前的值，后续任何伤害都不受影响；
    ///   * 嵌套安全：栈式；<b>只认最近的一层帧</b>，它没武装/已消费/受击者不是同一个原生对象时直接放弃，
    ///     绝不越过它去取外层帧；
    ///   * 受击者同一性 = <b>原生指针</b>（1.0.6）：IL2CPP 对同一个原生对象会给出不同的托管包装实例，
    ///     比较托管身份（<c>ReferenceEquals</c>）会把真实命中判成"受击者不匹配"，1.0.5 实测就是因此
    ///     免伤完全没生效（日志里 0 条 hp 行）；
    ///   * limb 帧是通配帧（<see cref="EnterLimb"/> 签名里没有 victim，构造上不可能被误绑），
    ///     只有 receive 帧参与"受击者同一性"校验；
    ///   * 一次命中一次改写：命中后把栈上所有帧（含外层）一并失效，避免同一次原生调用内第二次扣血
    ///     漏改写、或外层帧去改写无关伤害；
    ///   * 异常安全：Prefix 第一句就把进入深度存进 Harmony <c>__state</c>，Finalizer 精确还原；
    ///     还原只缩不涨，重复调用是 no-op；
    ///   * 可观测：每一次"帧存在但没改写"都返回带原因的 <see cref="ApplyResult"/>，由
    ///     <c>Patch_PlayerOnIncomingDamage</c> 打成 <c>hp-skip</c>（不受诊断开关限制，同一 reason 限流）；
    ///     改写成功、但身份只能判"未知"时打独立的 <c>hp-identity action=applied</c> 行，
    ///     保证"出现 hp-skip ⇒ 这一次没改写"这条读法成立。
    /// </summary>
    internal static class HpRewriteScope
    {
        internal const int MaxDepth = 8;

        /// <summary>受击者同一性的三态结果（指针读不出来是 Unknown，<b>不能</b>当成 Different）。</summary>
        internal enum IdentityMatch
        {
            /// <summary>同一个原生对象（托管包装可以不同）。</summary>
            Same = 0,

            /// <summary>明确是另一个原生对象。</summary>
            Different = 1,

            /// <summary>读不出原生指针（包装已失效），无法证明是否同一个对象。</summary>
            Unknown = 2
        }

        /// <summary>一次 HP 改写尝试的结果：不可改写时必须说清原因，供无条件日志使用。</summary>
        internal readonly struct ApplyResult
        {
            /// <summary>damage 是否已被改写。</summary>
            internal readonly bool Applied;

            /// <summary>需要报告的原因；null = 没有可报告的（栈里根本没有帧）。</summary>
            internal readonly string Reason;

            internal readonly int Depth;
            internal readonly long VictimPointer;
            internal readonly long InstancePointer;

            /// <summary>该帧是否绑定了受击者（limb 通配帧为 false）。</summary>
            internal readonly bool VictimBound;

            /// <summary>该帧是否武装（未武装的帧同样会阻塞改写，必须能区分）。</summary>
            internal readonly bool Armed;

            internal ApplyResult(bool applied, string reason, int depth,
                long victimPointer, long instancePointer, bool victimBound, bool armed)
            {
                Applied = applied;
                Reason = reason;
                Depth = depth;
                VictimPointer = victimPointer;
                InstancePointer = instancePointer;
                VictimBound = victimBound;
                Armed = armed;
            }

            /// <summary>
            /// 是否需要打一行（栈里没有帧时不打：敌人伤害 / 无武装命中不会刷屏）。
            /// </summary>
            internal bool NeedsReport
            {
                get { return !string.IsNullOrEmpty(Reason); }
            }
        }

        private readonly struct Frame
        {
            /// <summary>受击者 Damage 组件；null = 未绑定（limb 通配帧）。</summary>
            public readonly Dam_PlayerDamageBase Victim;

            public readonly float Multiplier;

            /// <summary>入栈时是否武装（未武装的帧也会占位并阻塞改写）。</summary>
            public readonly bool Armed;

            /// <summary>1.0.14 T2：本帧对原生受击反馈的动作（只有本机受害帧会是非 Pass）。</summary>
            public readonly FeedbackAction FeedbackPlan;

            /// <summary>1.0.14 T2：补/归一用的视觉幅度（Pass 时恒为 0）。</summary>
            public readonly float FeedbackAmplitude;

            public Frame(Dam_PlayerDamageBase victim, bool armed, float multiplier,
                FeedbackAction feedbackPlan = FeedbackAction.Pass, float feedbackAmplitude = 0f)
            {
                Victim = victim;
                Armed = armed;
                Multiplier = armed ? multiplier : 0f;
                FeedbackPlan = feedbackPlan;
                FeedbackAmplitude = feedbackPlan == FeedbackAction.Pass ? 0f : feedbackAmplitude;
            }
        }

        [ThreadStatic] private static Frame[] _frames;
        [ThreadStatic] private static bool[] _consumed;
        /// <summary>每帧的反馈状态：0 = 未处理，1 = 已由接收路径补过（原生重复调用要跳过），2 = 原生已消费。</summary>
        [ThreadStatic] private static int[] _feedbackState;
        [ThreadStatic] private static int _depth;

        /// <summary>
        /// 1.0.14 T2：`Hitreact` 补调用的重入闩。我们在接收前缀里**主动**调用一次原生
        /// <c>Hitreact</c>，那次调用会再次进入我们自己的 Prefix —— 必须原样放行，不能当成"该抑制的那一次"。
        /// </summary>
        [ThreadStatic] private static bool _inFeedbackCall;

        /// <summary>当前线程是否正处在"我们自己补的那次 Hitreact 调用"里（诊断/测试可见）。</summary>
        internal static bool InFeedbackCall => _inFeedbackCall;

        /// <summary>当前线程的作用域深度（诊断/测试用）。</summary>
        internal static int Depth
        {
            get { return _depth; }
        }

        /// <summary>
        /// 进入命中解析点。受击者<b>不可知</b>（limb 组件拿不到受击者 Damage 组件），
        /// 因此入栈的是通配帧 —— 签名里没有 victim 参数，构造上不可能被误绑。
        /// 1.0.14：limb 帧永远不带反馈（Hitreact 只存在于受击端）。
        /// </summary>
        internal static void EnterLimb(bool armed, float multiplier)
        {
            Push(null, armed, multiplier);
        }

        /// <summary>
        /// 进入本机/远程投递层（绑定受击者 Damage 组件）。
        /// 1.0.14 T2：<paramref name="feedbackPlan"/> 只由本机受害（<see cref="DamagePoint.Local"/>）的决策给出。
        /// </summary>
        internal static void EnterReceive(Dam_PlayerDamageBase victim, bool armed, float multiplier,
            FeedbackAction feedbackPlan = FeedbackAction.Pass, float feedbackAmplitude = 0f)
        {
            Push(victim, armed, multiplier, feedbackPlan, feedbackAmplitude);
        }

        /// <summary>
        /// 把深度还原到 Prefix 记录的 <paramref name="depth"/>。只缩不涨：
        /// 正常路径是"弹掉本次入栈的帧"，重复调用/异常路径都是 no-op 或安全收缩。
        /// </summary>
        internal static void RestoreDepth(int depth)
        {
            if (depth < 0) return;
            if (_depth > depth) _depth = depth;
        }

        /// <summary>
        /// 比较两个受击者 Damage 组件是否指向<b>同一个原生对象</b>（绝不比较托管身份）。
        ///
        /// 依据（Survival / Test 两档 interop 均为 Il2CppInterop 1.4.1，Cecil 核对）：
        ///   <c>Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase::get_Pointer</c> → <c>System.IntPtr</c>，
        ///   继承链 <c>Dam_PlayerDamageBase → Dam_SyncedDamageBase → … → Il2CppObjectBase</c>。
        /// 原生指针相同 = 同一个游戏对象；托管包装不同很常见（Harmony 传的 <c>__instance</c>
        /// 与 Prefix 里拿到的参数对象可能各自装箱成不同实例）。
        /// </summary>
        internal static IdentityMatch CompareNativeIdentity(Dam_PlayerDamageBase a, Dam_PlayerDamageBase b,
            out long pointerA, out long pointerB)
        {
            pointerA = SafePointer(a);
            pointerB = SafePointer(b);

            if (pointerA != 0 && pointerB != 0) return pointerA == pointerB ? IdentityMatch.Same : IdentityMatch.Different;

            // 至少一边读不出指针：null 是确定的"没有受击者"，否则无法判断。
            if (a == null && b == null) return IdentityMatch.Same;
            if (a == null || b == null) return IdentityMatch.Different;
            return IdentityMatch.Unknown;
        }

        /// <summary>读原生指针；null / 包装已失效 / 取不到都返回 0（不抛，也不在这里打日志）。</summary>
        private static long SafePointer(Dam_PlayerDamageBase damage)
        {
            if (damage == null) return 0;
            try { return damage.Pointer.ToInt64(); }
            catch { return 0; }
        }

        /// <summary>
        /// 在 HP 扣减点尝试改写 damage。
        /// 最近的一层帧不存在/未武装/已消费/受击者不是同一个原生对象时返回带原因的
        /// <see cref="ApplyResult"/>，绝不越过它取外层帧；成功时把栈上所有帧一并标记为已消费。
        /// </summary>
        internal static ApplyResult TryApply(Dam_PlayerDamageBase instance, ref float damage)
        {
            int limit = Limit;
            if (limit == 0) return new ApplyResult(false, null, 0, 0, 0, false, false);

            int top = limit - 1;
            Frame frame = _frames[top];
            bool bound = frame.Victim != null;

            if (_consumed[top])
            {
                // 帧还在，但这一层已经用过一次、或本来就未武装：只认最近一层，绝不越层。
                string reason = frame.Armed ? "already-consumed" : "nearest-unarmed";
                return new ApplyResult(false, reason, limit, SafePointer(frame.Victim), SafePointer(instance), bound, frame.Armed);
            }

            if (bound)
            {
                long victimPointer;
                long instancePointer;
                IdentityMatch match = CompareNativeIdentity(frame.Victim, instance, out victimPointer, out instancePointer);

                if (match == IdentityMatch.Different)
                {
                    return new ApplyResult(false, "victim-mismatch", limit, victimPointer, instancePointer, true, true);
                }

                if (match == IdentityMatch.Unknown)
                {
                    // 读不出指针 ⇒ 无法证明是"别的受击者"。宁可保住用户的免伤开关，也不要回到
                    // 1.0.5 那种"静默不生效"；由调用方打成 hp-identity action=applied（不是 hp-skip：
                    // 这一次 damage 确实被改写了），下一次实测可一眼分辨。
                    Apply(top, frame.Multiplier, ref damage);
                    return new ApplyResult(true, "pointer-unavailable", limit, victimPointer, instancePointer, true, true);
                }

                Apply(top, frame.Multiplier, ref damage);
                return new ApplyResult(true, null, limit, victimPointer, instancePointer, true, true);
            }

            // 通配帧（limb）：不参与受击者同一性判定，任何受击者都可以被这次命中改写。
            Apply(top, frame.Multiplier, ref damage);
            return new ApplyResult(true, null, limit, 0, SafePointer(instance), false, true);
        }

        /// <summary>落地一次改写，并把栈上所有帧（含外层）标记为已消费（一次命中一次改写）。</summary>
        private static void Apply(int top, float multiplier, ref float damage)
        {
            for (int i = top; i >= 0; i--) _consumed[i] = true;
            damage *= multiplier;
        }

        private static int Limit
        {
            get { return _depth < MaxDepth ? _depth : MaxDepth; }
        }

        private static void Push(Dam_PlayerDamageBase victim, bool armed, float multiplier,
            FeedbackAction feedbackPlan = FeedbackAction.Pass, float feedbackAmplitude = 0f)
        {
            if (_depth < MaxDepth)
            {
                if (_frames == null) _frames = new Frame[MaxDepth];
                if (_consumed == null) _consumed = new bool[MaxDepth];
                if (_feedbackState == null) _feedbackState = new int[MaxDepth];
                _frames[_depth] = new Frame(victim, armed, multiplier, feedbackPlan, feedbackAmplitude);
                // 未武装的帧同样用"已消费"表示不可用，避免引入平行状态。
                _consumed[_depth] = !armed;
                _feedbackState[_depth] = 0;
            }
            // 溢出时只加深深度、不写槽位：Limit 不会扫描未写入的槽位，因此不会读到陈旧数据。
            _depth++;
        }

        /// <summary>
        /// 1.0.14 T2：找到**与给定受击者组件绑定**的最近一层帧（只认最近一层，绝不越层）。
        ///
        /// 绑定规则（审查 P2-6）：
        ///   * 帧未绑定受击者（limb 通配帧）⇒ 不是反馈帧，返回 -1；
        ///   * 原生指针相同 ⇒ 命中；明确不同 ⇒ 不命中；
        ///   * 指针读不出（Unknown）⇒ **不命中**（反馈是表现层，宁可不动原生表现，也不要错误地改写别人的受击反馈）。
        /// </summary>
        private static int NearestBoundFrame(Dam_PlayerDamageBase instance)
        {
            int limit = Limit;
            if (limit == 0 || instance == null) return -1;

            int top = limit - 1;
            Frame frame = _frames[top];
            if (frame.Victim == null) return -1;

            long victimPointer;
            long instancePointer;
            var match = CompareNativeIdentity(frame.Victim, instance, out victimPointer, out instancePointer);
            return match == IdentityMatch.Same ? top : -1;
        }

        /// <summary>
        /// 1.0.14 T5：这一次原生 <c>Hitreact</c> 调用该怎么办（**每帧只消费一次**）。
        ///
        /// 语义（父级 OPEN-2）：抑制/归一都只作用于"它该作用的那一次"，同一个受害者身上后面
        /// 与本次命中无关的原生反馈必须照常放行，不能被吞掉。
        ///   * 帧不存在 / 绑的是别的受击者 / 指针读不出 ⇒ 放行（不动原生表现）；
        ///   * 计划 <see cref="FeedbackAction.Pass"/> ⇒ 放行；
        ///   * 计划 Suppress ⇒ **跳过这一次**（并把该帧标记为已消费，后续调用放行）；
        ///   * 计划 Amplify ⇒ 放行并给归一幅度（同样只消费一次）；
        ///   * 帧已被接收路径补过（state 1）⇒ 跳过**原生那第一次**重复调用，随后放行。
        /// </summary>
        internal static bool TryDecideNativeFeedback(Dam_PlayerDamageBase instance,
            out FeedbackAction plan, out float amplitude, out bool runOriginal)
        {
            plan = FeedbackAction.Pass;
            amplitude = 0f;
            runOriginal = true;

            int top = NearestBoundFrame(instance);
            if (top < 0) return false;

            int state = _feedbackState[top];
            if (state == 1)
            {
                // 我们已经补过一次：只跳过紧随其后的那一次原生调用，之后不再干预。
                _feedbackState[top] = 3;
                runOriginal = false;
                return true;
            }
            if (state != 0) return false; // 已消费过：后续调用照常放行（不吞不相干反馈）

            var frame = _frames[top];
            if (frame.FeedbackPlan == FeedbackAction.Pass) return false;

            _feedbackState[top] = 2;
            plan = frame.FeedbackPlan;
            amplitude = frame.FeedbackAmplitude;
            runOriginal = !HitFeedbackPolicy.SuppressNative(frame.FeedbackPlan);
            return true;
        }

        /// <summary>
        /// 1.0.14 T2：接收路径主动补一次受击表现（原生拿到 0 伤害时很可能不会调用 Hitreact）。
        /// 成功即把该帧标记为"已补过"，随后若原生仍调用一次，会被
        /// <see cref="NativeFeedbackSuppressed"/> 跳过 —— 保证一次命中只有一次可见反馈。
        /// </summary>
        internal static bool TryClaimSupplement(Dam_PlayerDamageBase instance, out float amplitude)
        {
            amplitude = 0f;

            int top = NearestBoundFrame(instance);
            if (top < 0) return false;
            if (_feedbackState[top] != 0) return false;

            var frame = _frames[top];
            if (frame.FeedbackPlan != FeedbackAction.Supplement) return false;
            if (!HitFeedbackPolicy.IsUsableAmplitude(frame.FeedbackAmplitude)) return false;

            _feedbackState[top] = 1;
            amplitude = frame.FeedbackAmplitude;
            return true;
        }

        /// <summary>进入/退出"我们自己补的那次 Hitreact 调用"（重入闩，测试可见）。</summary>
        internal static void EnterFeedbackCall() { _inFeedbackCall = true; }
        internal static void ExitFeedbackCall() { _inFeedbackCall = false; }
    }

    internal static class ReflectPatches
    {
        // 1.0.12 R3：开火作用域改为**线程隔离**（[ThreadStatic]）。
        // 理由：开火前缀只在"当前线程的一次同步发射调用栈"内有意义；static 字段会让别的线程
        // （音频/网络/工作线程若回调到伤害路径）把本线程的开火误当成自己的上下文，从而误归属。
        // 语义不变：仍是 Prefix 置位 / Postfix 或 Finalizer 绝对还原（快照见 CaptureSentryState）。
        /// <summary>
        /// 1.0.14：**同一次同步命中调用栈里已证明的类别**，并**绑定到具体受击者组件**。
        ///
        /// 为什么必须绑定受击者（T4）：只按深度传递会在嵌套命中里串味 —— 外层打 A（炮台）、内层打 B（枪械）时，
        /// 内层如果只看到"最近一层"就会拿到外层类别。这里每条记录存 `(受击者原生指针, 类别)`：
        ///   * limb 帧拿不到受击者 ⇒ 存**通配**记录（指针 0）；它只对同一条链上紧跟着的那次 receive 有效；
        ///   * 查询时从内层往外走：遇到**绑定到别的受击者**的记录立即停止（不越层、不串味）；
        ///     通配记录透明通过，绑定到本受击者的记录即为答案。
        /// 这是调用栈事实（Prefix 入栈 / Finalizer 按深度还原），不是时间窗；跨线程 / 跨进程都不成立。
        /// </summary>
        internal readonly struct HitCategoryEntry
        {
            internal readonly long Victim;
            internal readonly DamageCategory Category;

            internal HitCategoryEntry(long victim, DamageCategory category)
            {
                Victim = victim;
                Category = category;
            }
        }

        [ThreadStatic] private static HitCategoryEntry[] _categoryStack;
        [ThreadStatic] private static int _categoryDepth;

        /// <summary>进入一次命中：备份当前位置（通配记录，供 limb 层使用）。</summary>
        internal static void PushHitCategory() => PushHitCategory(0L, DamageCategory.Unknown);

        /// <summary>进入一次命中并绑定受击者（供需要精确归属的调用点使用）。</summary>
        internal static void PushHitCategory(Dam_PlayerDamageBase victim, DamageCategory category)
            => PushHitCategory(SafePointerOf(victim), category);

        private static void PushHitCategory(long victim, DamageCategory category)
        {
            if (_categoryDepth < HpRewriteScope.MaxDepth)
            {
                if (_categoryStack == null) _categoryStack = new HitCategoryEntry[HpRewriteScope.MaxDepth];
                _categoryStack[_categoryDepth] = new HitCategoryEntry(victim, category);
            }
            _categoryDepth++;
        }

        /// <summary>
        /// 写入"这一次命中的类别"。<paramref name="victim"/> 为空 ⇒ 通配记录（limb 层拿不到受击者）。
        /// </summary>
        internal static void SetHitCategory(Dam_PlayerDamageBase victim, DamageCategory category)
        {
            if (_categoryDepth <= 0 || _categoryStack == null) return;
            if (_categoryDepth > HpRewriteScope.MaxDepth) return;
            _categoryStack[_categoryDepth - 1] = new HitCategoryEntry(SafePointerOf(victim), category);
        }

        /// <summary>
        /// 查这次命中对**指定受击者**已证明的类别：从内层往外，遇到绑定别的受击者的记录立即停止。
        /// 读不出受击者指针 ⇒ 只认通配记录（保守）。
        /// </summary>
        internal static DamageCategory CategoryFor(object victim)
        {
            if (_categoryDepth <= 0 || _categoryStack == null) return DamageCategory.Unknown;

            long pointer = SafePointerOf(victim);
            int limit = _categoryDepth < HpRewriteScope.MaxDepth ? _categoryDepth : HpRewriteScope.MaxDepth;
            for (int i = limit - 1; i >= 0; i--)
            {
                var entry = _categoryStack[i];
                if (entry.Victim != 0L)
                {
                    if (pointer != 0L && entry.Victim == pointer) return entry.Category;
                    if (pointer == 0L) continue;            // 读不出自己是谁 ⇒ 不认绑定记录
                    return DamageCategory.Unknown;           // 绑到别的受击者 ⇒ 立即停止，绝不越层
                }

                if (entry.Category != DamageCategory.Unknown) return entry.Category;
            }
            return DamageCategory.Unknown;
        }

        /// <summary>当前线程最内层已证明的类别（发伤端自用；不含受击者匹配）。</summary>
        internal static DamageCategory CurrentHitCategory
        {
            get
            {
                if (_categoryDepth <= 0 || _categoryStack == null) return DamageCategory.Unknown;
                int index = (_categoryDepth < HpRewriteScope.MaxDepth ? _categoryDepth : HpRewriteScope.MaxDepth) - 1;
                return index < 0 ? DamageCategory.Unknown : _categoryStack[index].Category;
            }
        }

        /// <summary>
        /// 读任意 IL2CPP 对象的原生指针（`Il2CppObjectBase.Pointer`）；读不出返回 0（不抛）。
        /// 用反射取 `Pointer` 而不是直接引用 `Il2CppObjectBase`，这样无头测试的假体（同名 `IntPtr Pointer` 属性）
        /// 与真实 interop 走同一条代码路径，测试跑的就是生产逻辑。
        /// </summary>
        private static long SafePointerOf(object instance)
        {
            if (instance == null) return 0L;
            try
            {
                var property = instance.GetType().GetProperty("Pointer");
                if (property == null) return 0L;
                object value = property.GetValue(instance);
                if (value is System.IntPtr pointer) return pointer.ToInt64();
            }
            catch { }
            return 0L;
        }

        /// <summary>出栈到进入前的深度（只缩不涨、重复调用幂等）。</summary>
        internal static void PopHitCategory(int depth)
        {
            if (depth < 0) return;
            if (_categoryDepth > depth) _categoryDepth = depth;
        }

        /// <summary>测试接缝：清空类别调用栈（生产路径不调用）。</summary>
        internal static void ResetHitCategory()
        {
            _categoryDepth = 0;
        }

        [ThreadStatic] private static bool _isSentryFire;
        [ThreadStatic] private static PlayerAgent _sentryOwner;

        /// <summary>当前线程是否处在哨戒炮开火的同步作用域内（线程隔离，跨线程互不影响）。</summary>
        internal static bool IsSentryFire
        {
            get { return _isSentryFire; }
            set { _isSentryFire = value; }
        }

        /// <summary>当前线程该次开火的放置者（线程隔离；读不到时为 null）。</summary>
        internal static PlayerAgent SentryOwner
        {
            get { return _sentryOwner; }
            set { _sentryOwner = value; }
        }

        /// <summary>最近一次哨戒炮开火的时间戳（<see cref="Environment.TickCount64"/>；0 = 本进程从未开火）。</summary>
        private static long _lastSentryBurstMs;

        /// <summary>
        /// 距上一次本地哨戒炮开火过了多少毫秒；-1 = 本进程从未开过火。
        ///
        /// <b>只用于诊断，绝不参与任何伤害决策</b>（1.0.12 修订）。原因：这个时间戳只说明"本进程最近开过某台炮"，
        /// 描不到具体哪一个<b>网络包</b>；自动炮连续发射会把它一直刷新，若拿它当归属证据，就会把同时到达的、
        /// 来源失效的敌人 / 环境 / 其它来源子弹一起误压。判定见 <see cref="SentryAttribution"/>：
        /// 来源未知且不在同一同步发射调用栈 ⇒ 一律放行。
        /// 它的唯一用途是让日志能回答"这条未知来源的包，是不是紧跟在本地一次炮台开火之后"（字段 <c>diagSentryAgeMs=</c>）。
        /// </summary>
        internal static long SentryBurstAgeMs
        {
            get
            {
                long last = _lastSentryBurstMs;
                if (last == 0) return -1;
                try { return Environment.TickCount64 - last; }
                catch { return -1; }
            }
        }

        /// <summary>测试接缝：清空开火窗口时间戳与同步标志（生产路径不调用）。</summary>
        internal static void ResetSentryBurstWindow()
        {
            _lastSentryBurstMs = 0;
            IsSentryFire = false;
            SentryOwner = null;
        }

        /// <summary>
        /// 把 ConfigEntry 读成纯数据快照（判定只在 DamageResolver 里做）。
        ///
        /// 两步都不能少：
        ///   1) <see cref="Plugin.EnsureConfigFresh"/> 只做廉价 mtime 判定并置 pending，
        ///      <b>不在游戏线程里做 Config.Reload()</b>（OPEN-1）；
        ///   2) 所有 <c>Cfg_*.Value</c> 的读取必须<b>在热重载锁内</b>完成，
        ///      否则可能与 <c>Config.Reload()</c> 交错成"免伤已是新值、友伤倍率还是旧值"的混合快照（OPEN-2）。
        ///      1.0.14 起共 9 项（新增 4 项分类/反馈开关，同样只能在锁内读）。
        /// </summary>
        internal static DamageConfigSnapshot Snapshot()
        {
            // 每次决策前做一次节流的"配置文件 mtime 变了就补读"（只置 pending，不做 I/O）。
            Plugin.EnsureConfigFresh();

            var coordinator = Plugin.Reload;
            return coordinator != null ? coordinator.ReadSnapshot(BuildSnapshot) : BuildSnapshot();
        }

        /// <summary>真正读配置（由 <see cref="Snapshot"/> 在锁内调用；测试也直接调用它验证取值）。</summary>
        private static DamageConfigSnapshot BuildSnapshot()
        {
            return new DamageConfigSnapshot(
                Plugin.Cfg_IgnoreFriendlyBullets.Value,
                Plugin.Cfg_ReflectEnabled.Value,
                Plugin.Cfg_FFMulti.Value,
                Plugin.Cfg_ReflectMulti.Value,
                Plugin.Cfg_ReflectToDeath.Value,
                // 1.0.10：客机自救开关（客机是否在本机压包/压 HP）。
                Plugin.Cfg_ClientSelfSuppress != null ? Plugin.Cfg_ClientSelfSuppress.Value : true,
                // 1.0.14：枪械 / 炮台 分类免伤开关（读不到按"开"处理，与旧总闸默认一致）。
                SafeEntry(Plugin.Cfg_IgnoreGunBullets),
                SafeEntry(Plugin.Cfg_IgnoreSentryBullets),
                // 1.0.14：两类友伤被压制时是否保留受击反馈。
                SafeEntry(Plugin.Cfg_GunFeedback),
                SafeEntry(Plugin.Cfg_SentryFeedback));
        }

        /// <summary>
        /// 布尔配置项的"读不到按开"读取：分类开关与反馈开关的默认值都是 true，
        /// 读到 null / 抛异常时保持旧体验（而不是静默把开关变成关）。
        /// </summary>
        private static bool SafeEntry(BepInEx.Configuration.ConfigEntry<bool> entry)
        {
            try { return entry == null || entry.Value; }
            catch { return true; }
        }

        /// <summary>
        /// 1.0.14：按分类取"生效免伤"（总闸 &amp;&amp; 分类开关），供<b>异常兜底</b>与
        /// 炮台专用路径（发伤端归零 / HP 无帧兜底）使用 —— 这些地方没有完整快照可用，
        /// 但必须让用户的分类开关照样生效。读不到一律按"开"（与默认值一致，免伤优先）。
        /// </summary>
        internal static bool ImmunityFor(DamageCategory category)
        {
            bool master;
            try { master = Plugin.Cfg_IgnoreFriendlyBullets == null || Plugin.Cfg_IgnoreFriendlyBullets.Value; }
            catch { master = true; }
            if (!master) return false;

            // 类别不可证明 ⇒ 只受总闸约束（= 1.0.13 语义），绝不冒充某一类。
            if (category == DamageCategory.Sentry) return SafeEntry(Plugin.Cfg_IgnoreSentryBullets);
            if (category == DamageCategory.Gun) return SafeEntry(Plugin.Cfg_IgnoreGunBullets);
            return true;
        }

        /// <summary>哨戒炮标志快照（Harmony <c>__state</c>）。</summary>
        internal static SentryFireState CaptureSentryState()
        {
            return new SentryFireState(IsSentryFire, SentryOwner);
        }

        /// <summary>绝对还原哨戒炮标志：嵌套时恢复外层值，异常时也恢复，重复调用幂等。</summary>
        internal static void RestoreSentryState(SentryFireState state)
        {
            IsSentryFire = state.WasActive;
            SentryOwner = state.PreviousOwner;
        }

        /// <summary>
        /// 进入一次哨戒炮开火（1.0.11 起<b>主客机都置位</b>）。嵌套调用不会清掉外层的标志。
        ///
        /// 1.0.10 及以前这里有一句 <c>if (!SNet.IsMaster) return;</c>，理由是"开火标志只有主机有意义"。
        /// 结果是客机少了一条判据：客机看到的一切伤害都只能靠 <c>sourceAgent</c> 的身份来认炮台，
        /// 一旦伤害的来源读不出 / 不是 SentryGun agent，就整段放行（11-13 客机日志 278 行 sentry 全为 False）。
        /// 本机参考实现 Mogiven-SentryNoFF 1.0.0（IL 反编译核对）同样在
        /// <c>FireBullet</c> / <c>UpdateFireShotgunSemi</c> 的 Prefix 里<b>无条件</b>置位，
        /// 并在命中解析之前用这个窗口拦炮台伤害 —— 这条判据本身与"谁权威"无关。
        /// </summary>
        internal static void BeginSentryBurst(SentryGunInstance_Firing_Bullets instance, string phase)
        {
            bool wasActive = IsSentryFire;
            IsSentryFire = true;

            var core = instance != null ? instance.m_core : null;
            SentryOwner = core != null ? core.Owner : null;

            // 1.0.12：只记下开火时间戳供诊断（SentryBurstAgeMs，字段 diagSentryAgeMs=）。
            // 它不参与任何判定 —— 时间戳描不到具体网络包，拿它当归属证据会误压同时到达的其它来源子弹。
            try { _lastSentryBurstMs = Environment.TickCount64; }
            catch { _lastSentryBurstMs = 0; } // 读不到时钟 ⇒ 诊断字段保持 -1，绝不影响判定

            if (!wasActive) Diag.Sentry(phase, true, SentryOwner);
        }

        /// <summary>
        /// 伤害数据包的统一处理（不写数据包）。反伤在这里结算，HP 改写只作为计划返回。
        /// </summary>
        public static HpRewritePlan HandleIncomingBulletDamage(Dam_PlayerDamageBase victimDamage, ref pBulletDamageData data, DamagePoint point)
        {
            // 1.0.14：异常兜底要按分类取生效免伤 —— "这一次是不是炮台"在 try 里按归属结果赋值，
            // 读不到就保持 false（按枪械分类查），绝不因为异常把用户关掉的分类重新打开。
            bool sentryForFallback = false;
            try
            {
                // 1.0.12：来源归属改为「多证据归一」的纯判定（SentryAttribution），不再"读不出就静默放行"。
                // 事实依据（本机 GameAssembly 反汇编 0x16190C0 / 0x1619223 / 0x161DCD0）：
                //   Dam_PlayerDamageLimb.BulletDamage → 直接调用 Dam_SyncedDamageBase.BulletDamage
                //   → SendPacket() / SendLocally()（同一个 9 参签名、sourceAgent 原样透传），
                // 也就是说 limb 与 synced-base 是同一条发送链的两节，真正扣血在受害本机的
                // ReceiveBulletDamage → OnIncomingDamage。跨机器 ⇒ 受害者机器上的开火窗口天然迟到，
                // 只剩 pAgent.source（2 字节 pRep）可用；它读不出时 1.0.11 连日志都不留（Diag.ReceivePass 受诊断门控）。
                // 1.0.12 修订：<b>不再用"本地最近开过炮"当归属证据</b>（时间戳只作 diagSentryAgeMs= 诊断）。
                // 来源未知且不在同一同步发射调用栈 ⇒ 一律放行，见 SentryAttribution。
                bool sentryFire = IsSentryFire;
                Agent sourceAgent = null;
                bool sourceResolved = data.source.TryGet(out sourceAgent) && sourceAgent != null;

                bool sourceIsPlayer = false;
                bool sourceIsSentry = false;
                bool sourceIsEnemy = false;
                if (sourceResolved)
                {
                    sourceIsPlayer = sourceAgent.TryCast<PlayerAgent>() != null;
                    sourceIsSentry = !sourceIsPlayer && IsSentrySource(sourceAgent);
                    sourceIsEnemy = !sourceIsPlayer && !sourceIsSentry && IsEnemySource(sourceAgent);
                }

                AttackerAttribution attribution = SentryAttribution.Resolve(
                    sentryFire, sourceResolved, sourceIsPlayer, sourceIsSentry, sourceIsEnemy);

                if (!attribution.Friendly)
                {
                    // 敌人 / 其它 agent / 不在同步窗口内的未知来源：数值与反馈都保持原版，但必须留痕（受诊断开关控制）。
                    Diag.ReceivePass(point, DamageResolver.VerdictPassNotPlayer,
                        attribution.Sentry, false, false, attribution.Evidence, SentryBurstAgeMs);
                    return HpRewritePlan.None;
                }

                // 归属成功：炮台取放置者（可能读不到 ⇒ 只压制、不反噬）；玩家来源取真实开枪者。
                bool sentrySource = attribution.Sentry;
                sentryForFallback = sentrySource;

                // 1.0.14 T2（审查 P1-2/P2-1）：受害端只看得到 pBulletDamageData.source，它可能是
                // 炮台放置者（一个 PlayerAgent）也可能是空 —— 因此**只有**原生 agent 类型能证明炮台；
                // 其余一律 Unknown，绝不当成枪械去查枪械配置（那会把炮台命中按枪械处理、弄反 HP）。
                // 1.0.14 T3：同一次同步命中里，开枪端/权威端已证明的类别优先（例如主机 limb → SendLocally →
                // 本机玩家 receive）。跨进程不会带过来，接收端自己判不出时仍是 Unknown ⇒ 不免伤、不动反馈。
                DamageCategory category = attribution.Sentry
                    ? DamageCategory.Sentry
                    : ReflectPatches.CategoryFor(victimDamage);
                PlayerAgent attacker = sentrySource
                    ? SentryOwner
                    : (sourceIsPlayer ? sourceAgent.TryCast<PlayerAgent>() : null);

                // 读不到开枪者血量时仍然要能"压制"：哨戒炮来源在客机上往往只有炮台 agent，
                // 没有放置者玩家。压制（HP 归零）不需要它；只有反噬才需要。
                Dam_SyncedDamageBase synced = attacker != null ? attacker.Damage as Dam_SyncedDamageBase : null;
                bool attackerDamageKnown = synced != null;

                float healthMax;
                float attackerHealth;
                if (attackerDamageKnown)
                {
                    healthMax = synced.HealthMax;
                    attackerHealth = synced.Health;
                }
                else
                {
                    // 解码只用得上一个上限；这里退回受击者的 HealthMax。
                    // 实际 HP 改写发生在 OnIncomingDamage（按真实 float 计算），不受影响。
                    healthMax = SafeHealthMax(victimDamage);
                    attackerHealth = 0f;
                }

                float original = data.damage.Get(healthMax);

                // 受击者来自 Dam_PlayerDamageBase.Owner；读不到就当作"未知"，判定退回旧路径。
                bool victimKnown = false;
                bool victimDowned = false;
                PlayerAgent victim = null;
                try
                {
                    victim = victimDamage != null ? victimDamage.Owner : null;
                    if (victim != null)
                    {
                        victimKnown = true;
                        victimDowned = IsDowned(victim);
                    }
                }
                catch (Exception lookupError)
                {
                    Diag.Fault("victim-lookup", lookupError);
                    victimKnown = false;
                    victimDowned = false;
                }

                // 1.0.7：自伤回路检测——反噬目标（开枪者 / 哨戒炮放置者）就是受击者本人。
                // 单人局里自家哨戒炮打中自己时成立；此时反噬等于自己打自己的血，必须跳过。
                //
                // 判据一（主）：要反噬的那份血（attacker.Damage）正是正在结算的这份受击者血（victimDamage）。
                // 这是最直接的证据：反噬与承伤落在同一个原生血量组件上，扣它就是扣自己。
                // 不依赖 Owner 查找是否成功，因此不会出现"读不到受击者 → 退回反伤"的老毛病。
                bool attackerIsVictim = false;
                try
                {
                    attackerIsVictim = HpRewriteScope.CompareNativeIdentity(
                        synced as Dam_PlayerDamageBase, victimDamage, out _, out _) == HpRewriteScope.IdentityMatch.Same;
                }
                catch
                {
                    attackerIsVictim = false;
                }

                // 判据二（辅）：同一玩家的网络身份相同（万一同一玩家存在两份血量组件）。
                // Lookup 唯一且稳定；两者任一成立即视为自伤。
                if (!attackerIsVictim && victimKnown)
                {
                    try
                    {
                        attackerIsVictim = SamePlayer(attacker, victim);
                    }
                    catch
                    {
                        attackerIsVictim = false;
                    }
                }

                // DamageCompose.Receive 的 sentry 参数是 (sentryFire && sentryOwnerKnown)；
                // 这里把"已确认的炮台来源"同时喂给两个形参，使 Sentry 标志在客机/迟到命中时也成立。
                var input = DamageCompose.Receive(
                    Snapshot(), point, SNet.IsMaster,
                    category: category,
                    attackerIsPlayerAgent: true, attackerDamageKnown: attackerDamageKnown,
                    originalDamage: original, attackerHealth: attackerHealth, attackerHealthMax: healthMax,
                    victimKnown: victimKnown, victimDowned: victimDowned,
                    attackerIsVictim: attackerIsVictim);

                var decision = DamageResolver.Resolve(input);

                if (decision.Action == DamageAction.PassThrough)
                {
                    Diag.ReceivePass(point, decision.Verdict, sentrySource, true, victimKnown, attribution.Evidence);
                    return HpRewritePlan.None;
                }

                // 反伤只惩罚开枪者：SendSetHealth / SendSetDead 仍在这里结算。
                // 只有"读到开枪者血量"时才会走到这里（canReflect 已含 attackerDamageKnown）。
                if (decision.ReflectAttacker && synced != null)
                {
                    synced.SendSetHealth(decision.NewAttackerHealth);
                    if (decision.KillAttacker) synced.SendSetDead(true);
                }

                Diag.Receive(input, decision, point, original, victimKnown, victimDowned,
                    data.damage.Get(healthMax), attribution.Evidence);

                // 1.0.14：反馈许可与 HP 帧一起下发（都在这一次同步命中内有效）。
                // 不变式：FeedbackAmplify 只可能来自「本机受害 + 免伤压制」，而那种决策的 HpWrite 一定存在，
                // 所以这里不会出现"只有反馈、没有帧"的组合 —— 也就不必为它新造一个未武装帧去挡 HP 兜底。
                if (!decision.HpWrite.HasValue) return HpRewritePlan.None;
                return new HpRewritePlan(true, decision.HpWrite.Value,
                    decision.FeedbackPlan, decision.FeedbackAmplitude);
            }
            catch (Exception error)
            {
                // 未知/异常 → 保守兜底（免伤开就一定不要造成友伤），并按"本机是不是权威端"分流：
                // 主机：武装 HP 帧，数据包保真；客机：本机在这一层是<b>会</b>落血的（ReceiveBulletDamage →
                // OnIncomingDamage），所以只能把数据包压掉 —— 但必须先尊重「客户端自救压包」开关
                // （关 = 一个字节都不改，免疫交给主机端）。
                Diag.Fault("receive", error);
                try
                {
                    // 1.0.14：分类开关在异常路径照样生效，按"这一次是不是炮台"取生效免伤。
                    if (ReflectPatches.ImmunityFor(sentryForFallback ? DamageCategory.Sentry : DamageCategory.Unknown))
                    {
                        if (SNet.IsMaster)
                        {
                            // 1.0.14：主机兜底也把反馈许可一起带上（本机受害 + 分类反馈开关开才武装）。
                            // 异常路径下不猜幅度：用有界常量，且原生幅度 > 0 时补丁自己会拒绝改写。
                            // 异常路径不猜类别：Unknown ⇒ 反馈按"两类里只要有一类要保留就保留"处理。
                            bool feedbackOn = ReflectPatches.FeedbackFor(
                                sentryForFallback ? DamageCategory.Sentry : DamageCategory.Unknown);
                            bool feedback = point == DamagePoint.Local && feedbackOn;
                            return new HpRewritePlan(true, 0f,
                                feedback ? FeedbackAction.Amplify : FeedbackAction.Pass,
                                feedback ? HitFeedbackPolicy.FallbackVisualDamage : 0f);
                        }

                        // 1.0.11：异常路径也必须尊重「客户端自救压包」开关（关 = 一个字节都不改）。
                        if (!ClientSelfSuppressOn()) return HpRewritePlan.None;

                        data.damage.Set(0f, SafeHealthMax(victimDamage));
                        Diag.LocalPacketSuppressed(point, sentryForFallback);
                        return HpRewritePlan.None;
                    }
                }
                catch (Exception nested) { Diag.Fault("receive-fallback", nested); }

                return HpRewritePlan.None;
            }
        }

        /// <summary>
        /// 把 <c>Dam_SyncedDamageBase</c> 判成"玩家伤害组件"并返回它（否则 null）。
        /// 依据：<c>Dam_PlayerDamageBase</c> / <c>Dam_PlayerDamageLocal</c> 都从 <c>Dam_SyncedDamageBase</c> 派生；
        /// 敌人 / 屏障 / 静态物体走各自的派生类或显式接口实现，必须<b>完全不动</b>。
        /// 任何 TryCast 异常都按"不是玩家"处理（宁可放行也不误压）。
        /// </summary>
        internal static Dam_PlayerDamageBase AsPlayerDamageComponent(Dam_SyncedDamageBase damage)
        {
            if (damage == null) return null;
            try { return damage.TryCast<Dam_PlayerDamageBase>(); }
            catch { return null; }
        }

        /// <summary>
        /// 发伤端归零用的"受击玩家在哪一端"三态（1.0.13 S2 / review F1）。
        /// <see cref="Unknown"/> 与 <see cref="Local"/> 都必须<b>保留原值</b>，只有 <see cref="Remote"/> 允许压 0。
        /// </summary>
        internal enum VictimLocality
        {
            /// <summary>正向确认为<b>远端</b>玩家（另一台机器拥有这个角色）。</summary>
            Remote = 0,

            /// <summary>正向确认为<b>本机</b>玩家（本机拥有 / 本机玩家的伤害组件）—— 绝不归零。</summary>
            Local = 1,

            /// <summary>身份读不出或证据矛盾 —— <b>不冒充远端</b>，按放行处理。</summary>
            Unknown = 2
        }

        /// <summary>
        /// 判定"这个玩家伤害组件的所有者是本机还是远端"（1.0.13 S2 / review F1 的发伤端闸门）。
        ///
        /// 依据全部来自游戏自己的成员，**不做**概率判断、**不看**时间窗，也不拿单个"默认为 false"的字段猜：
        ///   1. 组件标志：本机玩家的伤害组件是 <c>Dam_PlayerDamageLocal</c>（主机上只有本机玩家用它）；
        ///      命中即判 <see cref="VictimLocality.Local"/>；
        ///   2. 玩家 owner：<c>Dam_PlayerDamageBase.Owner</c> 必须能解析成 <c>PlayerAgent</c>，
        ///      并且 <c>Agent.IsLocallyOwned</c>（游戏自己的"本机是否拥有该 agent"标志，<c>PlayerAgent</c> 覆写）
        ///      必须**读得出来**；读到 <c>true</c> ⇒ Local，读不出 ⇒ Unknown（不猜远端）；
        ///   3. 网络身份：<c>PlayerAgent.Owner : SNet_Player</c> 可读时 <c>IsLocal == true</c> 是一票否决（⇒ Local）；
        ///      读不出时不否决（否则会被"没同步到网络身份"的瞬间误判）。
        /// 三条都过（不是本机组件 + owner 可解析 + 本机拥有标志可读且为 false + 网络身份可读时非本机）才返回
        /// <see cref="VictimLocality.Remote"/>。
        /// 任何 <c>TryCast</c>/属性读取异常都按 <see cref="VictimLocality.Unknown"/> 处理（fail-open）。
        /// </summary>
        /// <param name="evidence">诊断用依据 token（`local-component` / `locally-owned` / `net-local` /
        /// `component-base+owner-not-local` / `owner-unreadable` / `owned-flag-unreadable` / `*-probe-failed`）。</param>
        internal static VictimLocality ClassifyVictim(Dam_PlayerDamageBase victim, out string evidence)
        {
            evidence = "no-component";
            if (victim == null) return VictimLocality.Unknown;

            try
            {
                if (victim.TryCast<Dam_PlayerDamageLocal>() != null)
                {
                    evidence = "local-component";
                    return VictimLocality.Local;
                }
            }
            catch (Exception error)
            {
                Diag.Fault("victim-component-probe", error);
                evidence = "component-probe-failed";
                return VictimLocality.Unknown;
            }

            PlayerAgent owner;
            try { owner = victim.Owner; }
            catch (Exception error)
            {
                Diag.Fault("victim-owner-probe", error);
                evidence = "owner-probe-failed";
                return VictimLocality.Unknown;
            }
            if (owner == null)
            {
                evidence = "owner-unreadable";
                return VictimLocality.Unknown;
            }

            bool locallyOwned;
            try { locallyOwned = owner.IsLocallyOwned; }
            catch (Exception error)
            {
                Diag.Fault("victim-owned-probe", error);
                evidence = "owned-flag-unreadable";
                return VictimLocality.Unknown;
            }
            if (locallyOwned)
            {
                evidence = "locally-owned";
                return VictimLocality.Local;
            }

            // 网络身份只在可读时是否决票：读不出不否决（不能凭"读不到"推断远端）。
            try
            {
                var netOwner = owner.Owner;
                if (netOwner != null && netOwner.IsLocal)
                {
                    evidence = "net-local";
                    return VictimLocality.Local;
                }
            }
            catch (Exception error)
            {
                Diag.Fault("victim-net-owner-probe", error);
            }

            evidence = "component-base+owner-not-local";
            return VictimLocality.Remote;
        }

        /// <summary>来源 agent 是不是哨戒炮（游戏自己的 AgentType 分类，稳定且不分主客机）。</summary>
        internal static bool IsSentrySource(Agent agent)
        {
            if (agent == null) return false;
            try { return agent.m_type == Agents.AgentType.SentryGun; }
            catch { return false; }
        }

        /// <summary>
        /// 来源是不是敌人 agent：敌人伤害一律不压，是兜底路径唯一的硬保险。
        /// 用游戏自己的 <c>AgentType</c> 判型，不做无保护的 <c>TryCast&lt;PlayerAgent&gt;</c> 强转
        /// （原 RFF 1.2.0 对敌人子弹强转存在崩溃隐患，本项目从 1.0.2 起就不这么写）。
        /// </summary>
        internal static bool IsEnemySource(Agent agent)
        {
            if (agent == null) return false;
            try { return agent.m_type == Agents.AgentType.Enemy; }
            catch { return false; }
        }

        /// <summary>
        /// 「客户端自救压包」是否开着。读不到（ConfigEntry 尚未 Bind / 包装失效）按默认 = 开，
        /// 与配置默认值一致 —— 免伤优先，绝不因为读不到配置就悄悄放行。
        /// </summary>
        internal static bool ClientSelfSuppressOn()
        {
            try { return Plugin.Cfg_ClientSelfSuppress == null || Plugin.Cfg_ClientSelfSuppress.Value; }
            catch { return true; }
        }

        /// <summary>
        /// 无帧兜底的<b>门控</b>（1.0.11 F1）：主机恒允许；客机看「客户端自救压包」。
        /// 开关关掉 = 本机一个字节都不改（README 契约），因此这里连 HP 都不能压，
        /// 更不能留 <c>hp-failsafe</c> 行（留痕只跟随真实改写）。
        /// 读数用与 <see cref="Snapshot"/> 同源的 ConfigEntry（热重载后立即生效，不走缓存）。
        /// </summary>
        internal static bool FailsafeAllowed()
        {
            try
            {
                return SNet.IsMaster || ClientSelfSuppressOn();
            }
            catch
            {
                // 读不到主客机状态：退回"看开关"——开关开就按客机保守处理，关掉就不动。
                return ClientSelfSuppressOn();
            }
        }

        /// <summary>
        /// 可靠读取「炮台生效免伤」（总闸 &amp;&amp; 炮台分类开关；1.0.13 S2 / review F3 的发伤端归零前提，
        /// 1.0.14 起加上分类维度 —— 发伤端归零只处理炮台，所以读的是炮台那一项）。
        ///
        /// 先走 <see cref="Snapshot"/> 的**热重载锁内快照**（与所有判定同源，避免读到"半新半旧"的配置）；
        /// 快照抛异常时退化为直接读 ConfigEntry（没有撕裂风险），仍读不出才返回 <c>false</c>。
        /// 返回 <c>true</c> 表示"这个值是被可靠读到的"，调用方据此决定异常兜底里能否补一次发伤端归零
        /// （值本身仍可能是 <c>false</c> = 免伤关 / 炮台分类关）。
        ///
        /// 方向说明：发伤端归零是"改写游戏出站数值"，读不到配置时宁可不改 —— 与
        /// <see cref="ClientSelfSuppressOn"/> 的"读不到按开处理"（那条是压制本机伤害）相反。
        /// </summary>
        internal static bool TryReadImmunity(DamageCategory category, out bool value)
        {
            value = false;
            try
            {
                value = Snapshot().ImmunityFor(category);
                return true;
            }
            catch (Exception error)
            {
                Diag.Fault("immunity-probe", error);
            }

            try
            {
                // 退化为直接读 ConfigEntry（单值读取没有撕裂风险）：总闸 && 该类别开关（Unknown 只看总闸）。
                var master = Plugin.Cfg_IgnoreFriendlyBullets;
                if (master == null) return false;
                value = master.Value && ImmunityFor(category);
                return true;
            }
            catch (Exception nested)
            {
                Diag.Fault("immunity-probe-fallback", nested);
                value = false;
                return false;
            }
        }

        /// <summary>
        /// 1.0.14：按分类取"是否保留受击反馈"。读不到按开处理（与默认值一致 = 保留反馈）。
        /// 供异常兜底使用（正常路径用 <see cref="DamageConfigSnapshot.FeedbackFor(bool)"/>）。
        /// </summary>
        internal static bool FeedbackFor(DamageCategory category)
        {
            if (category == DamageCategory.Sentry) return SafeEntry(Plugin.Cfg_SentryFeedback);
            if (category == DamageCategory.Gun) return SafeEntry(Plugin.Cfg_GunFeedback);
            return SafeEntry(Plugin.Cfg_GunFeedback) || SafeEntry(Plugin.Cfg_SentryFeedback);
        }

        /// <summary>
        /// HP 扣减点的无帧兜底：炮台生效免伤开着、门控允许（见 <see cref="FailsafeAllowed"/>）、
        /// 且这一次伤害能证明是<b>炮台</b>造成的（炮台开火调用栈内 / 来源本身是 SentryGun agent）时，把伤害压 0。
        /// 返回原因字符串表示已压 0；返回 null 表示"这一次不归兜底管"，调用方据此决定是否留痕。
        /// <b>不反噬</b>：兜底路径没有开枪者血量，反噬仍在 limb / receive 层结算。
        ///
        /// 与 1.0.10 的差别：① 普通玩家来源<b>不再</b>无条件压 0 —— <c>OnIncomingDamage</c> 是所有伤害类型的
        /// 唯一 HP 落点，无条件压会把玩家自己的爆炸 / 近战也变成免伤（判定见 <see cref="HpFailsafe"/>）；
        /// ② 客机 + 自救开关关掉时整段跳过（否则开关在无帧路径上形同虚设）；
        /// ③ 1.0.14：免伤读数带分类（这条路径本身就是炮台专用 ⇒ 读炮台那一项）。
        /// </summary>
        internal static string TryFailsafeSuppress(Agent sourceAgent, ref float damage)
        {
            try
            {
                if (!FailsafeAllowed()) return null;

                // HP 无帧兜底是炮台专用路径：类别取"开火栈内 ⇒ 炮台，否则 Unknown（只受总闸约束）"。
                bool immunity = ImmunityFor(IsSentryFire ? DamageCategory.Sentry : DamageCategory.Unknown);
                string reason = HpFailsafe.Reason(
                    immunity, IsSentryFire, IsSentrySource(sourceAgent), IsEnemySource(sourceAgent), damage);
                if (reason == null) return null;

                damage = 0f;
                return reason;
            }
            catch (Exception error)
            {
                Diag.Fault("hp-failsafe", error);
                return null;
            }
        }


        /// <summary>安全读受击者血量上限（读不到返回 1，保证 UFloat16 解码不除零）。</summary>
        internal static float SafeHealthMax(Dam_PlayerDamageBase victim)
        {
            try
            {
                if (victim != null)
                {
                    float max = victim.HealthMax;
                    if (max > 0f && !float.IsInfinity(max) && !float.IsNaN(max)) return max;
                }
            }
            catch { }
            return 1f;
        }

        /// <summary>
        /// 两个 PlayerAgent 是否是同一个人：首选网络身份 <c>SNet_Player.Lookup</c>（UInt64，同一玩家在任何端都相同），
        /// 读不到时退回原生指针（IL2CPP 会为同一原生对象给出不同托管包装，托管引用比较不可靠）。
        /// </summary>
        internal static bool SamePlayer(PlayerAgent a, PlayerAgent b)
        {
            if (a == null || b == null) return false;
            if (ReferenceEquals(a, b)) return true;

            // 首选网络身份 SNet_Player.Lookup（UInt64）：同一玩家在任何端都是同一个 lookup，
            // 且不受 IL2CPP 托管包装是否复用影响。
            try
            {
                ulong la = PlayerLookup(a);
                ulong lb = PlayerLookup(b);
                if (la != 0 && lb != 0) return la == lb;
            }
            catch
            {
                // 读不到就退回原生指针。
            }

            // 兜底：原生指针（Il2CppObjectBase.Pointer）。
            try
            {
                long pa = a.Pointer.ToInt64();
                long pb = b.Pointer.ToInt64();
                if (pa != 0 && pb != 0) return pa == pb;
            }
            catch
            {
                // 包装已失效：当作不同人，绝不误判成自伤。
            }

            return false;
        }

        /// <summary>
        /// 玩家的网络身份（SNet_Player.Lookup）。读不到返回 0。
        /// 单独抽成方法是为了让接线测试能在不构造 SNet_Player 的情况下覆盖这条路径。
        /// </summary>
        internal static ulong PlayerLookup(PlayerAgent player)
        {
            if (player == null) return 0ul;
            try
            {
                var owner = player.Owner;
                if (owner == null) return 0ul;
                return owner.Lookup;
            }
            catch
            {
                return 0ul;
            }
        }

        /// <summary>命中之前是否已经倒地（只认 Locomotion 状态，不看 Health == 0）。</summary>
        internal static bool IsDowned(PlayerAgent agent)
        {
            if (agent == null) return false;

            try
            {
                var locomotion = agent.Locomotion;
                if (locomotion == null) return false;
                return locomotion.m_currentStateEnum == PlayerLocomotion.PLOC_State.Downed;
            }
            catch (Exception error)
            {
                Diag.Fault("downed-probe", error);
                return false;
            }
        }
    }
}
