using System;
using Agents;
using Player;

namespace RFFPlus
{
    /// <summary>
    /// 诊断日志（1.0.3 新增，1.0.4 扩展，1.0.5 调整"什么时候必须输出"）。全部输出以
    /// <c>[RFFPlus][diag]</c> 开头，便于用日志证明"哪个拦截点被命中、来源是不是玩家、本机是不是主机、
    /// 免伤与反伤各自做了什么、HP 到底被改成多少"。
    ///
    /// 输出策略（1.0.5 / 1.0.6）：
    ///   * <b>命中判决行无条件输出</b>：limb / receive 的决策只要不是 PassThrough，以及任何一次 HP 改写；
    ///   * HP 扣减点分两种留痕，<b>语义互斥</b>：<c>hp-skip</c> = 这一次<b>没有</b>改写；
    ///     <c>hp-identity action=applied</c> = 改写了但身份只能判"未知"（见 <see cref="HpSkip"/>）；
    ///     <c>victim-mismatch</c> / <c>already-consumed</c> / <c>pointer-unavailable</c> 无条件输出 + 同一 reason 限流；
    ///     正常路径的 <c>nearest-unarmed</c> 只在 [诊断] 开启时输出、且每个 master 状态一次（不刷屏）；
    ///   * PassThrough 明细、哨戒炮标记、逐帧细节仍受配置项 [诊断 (排查用)] 开关控制；
    ///   * 异常与热重载结果同样无条件输出（1.0.4 的热重载失败只有 Warning、没有成功/失败结论，导致误判）。
    ///
    /// 字段名保持 1.0.3 起的既有约定（verdict= / source= / sentry= / master= / immunity= / reflect= /
    /// original= / victim= / reflected= / newHealth= / downed= / mode= / feedback=），
    /// scripts\Analyze-SessionLog.ps1 依赖它们；1.0.5 只做追加（hp= / packet= / reload phase=）。
    ///
    /// 1.0.5 起 <c>reflected=</c> / <c>newHealth=</c> 的语义明确化：<b>只有真的发起了反噬</b>（<c>applied=True</c>）
    /// 才打印数值；否则打印 <c>reflected=na newHealth=na</c>，避免"未发起反噬"与"被压到 0"混淆（OPEN-5）。
    /// </summary>
    internal static class Diag
    {
        internal static bool Enabled
        {
            get
            {
                try { return Plugin.Cfg_Verbose != null && Plugin.Cfg_Verbose.Value; }
                catch { return false; }
            }
        }

        internal static string Master
        {
            get
            {
                try { return SNetwork.SNet.IsMaster ? "True" : "False"; }
                catch { return "?"; }
            }
        }

        internal static string SourceKind(bool attackerIsPlayer)
        {
            return attackerIsPlayer ? "player" : "non-player";
        }

        /// <summary>命中判决是否必须无条件输出（一切真实改写都要能事后解释）。</summary>
        internal static bool MustLog(in DamageDecision decision)
        {
            if (decision.Action != DamageAction.PassThrough) return true;
            return Enabled;
        }

        /// <summary>
        /// 命中解析点（Dam_PlayerDamageLimb.BulletDamage）。
        /// <c>original</c> = 进入 Prefix 时的真实伤害；<c>packetAfter</c> = <b>交给原方法的最终 dam</b>
        /// （客机压包时是 0，其余情况等于 original）—— 诊断必须记后者，否则压包行会写出 packet=原值 的假记录。
        /// </summary>
        internal static void Limb(in DamageInput input, in DamageDecision decision, Agent sourceAgent,
            float original, float packetAfter)
        {
            if (!MustLog(decision)) return;

            bool isPlayer;
            try { isPlayer = sourceAgent != null && sourceAgent.TryCast<PlayerAgent>() != null; }
            catch { isPlayer = false; }

            if (input.Sentry) isPlayer = true;

            Write("[RFFPlus][diag] limb verdict=" + decision.Verdict
                + " mode=" + decision.Mode
                + " source=" + SourceKind(isPlayer)
                + " sentry=" + Bool(input.Sentry)
                + " immunity=" + Bool(input.Immunity)
                + " feedback=" + decision.Feedback
                + " hp=" + decision.HpMultiplier.ToString("0.###")
                + " original=" + original.ToString("0.###")
                + " victim=" + decision.VictimDamage.ToString("0.###")
                + " packet=" + packetAfter.ToString("0.###")
                + " master=" + Master);
        }

        /// <summary>主机权威投递路径（Dam_PlayerDamageBase/Local.ReceiveBulletDamage）——结算行。</summary>
        internal static void Receive(in DamageInput input, in DamageDecision decision, DamagePoint point,
            float original, bool victimKnown, bool victimDowned, float packetAfter, string evidence = null)
        {
            if (!MustLog(decision)) return;

            Write("[RFFPlus][diag] receive point=" + Point(point)
                + " verdict=" + decision.Verdict
                + " mode=" + decision.Mode
                + " source=" + SourceKind(input.AttackerIsPlayer)
                + " sentry=" + Bool(input.Sentry)
                + " master=" + Master
                + " downed=" + (victimKnown ? Bool(victimDowned) : "unknown")
                + " immunity=" + Bool(input.Immunity)
                + " reflect=" + Bool(input.Reflect)
                + " feedback=" + decision.Feedback
                + " hp=" + decision.HpMultiplier.ToString("0.###")
                + " original=" + original.ToString("0.###")
                + " victim=" + decision.VictimDamage.ToString("0.###")
                + " packet=" + packetAfter.ToString("0.###")
                + " reflected=" + (decision.ReflectAttacker ? decision.Reflected.ToString("0.###") : "na")
                + " newHealth=" + (decision.ReflectAttacker ? decision.NewAttackerHealth.ToString("0.###") : "na")
                + " applied=" + Bool(decision.ReflectAttacker)
                + EvidenceField(evidence));
        }

        /// <summary>
        /// 客机在命中解析点把数据包压 0 后，主机侧收到的 original=0 —— 这不是异常，
        /// 而是"上游已按配置压制过"。单独打一行说明，避免被读成数据错误。
        /// </summary>
        internal static void LocalPacketSuppressed(DamagePoint point, bool sentry)
        {
            Write("[RFFPlus][diag] packet-suppress site=limb point=" + Point(point)
                + " sentry=" + Bool(sentry)
                + " reason=client-authoritative-host"
                + " master=" + Master);
        }

        /// <summary>
        /// 主机权威投递路径——放行行（不改动任何数值）。
        ///
        /// 输出策略与 1.0.11 及以前一致：<b>只在「诊断 (排查用) → 输出诊断日志」= true 时输出</b>
        /// （<c>Plugin.Cfg_Verbose</c>，默认 false）。命中判决 / 任何一次 HP 改写 / 异常 / 热重载结果
        /// 仍然不受该开关影响（见 <see cref="MustLog"/>、<see cref="Hp"/>、<see cref="Fault"/>、<see cref="Reload"/>）。
        /// （1.0.12 第一版曾把这里改成"首条必出 + 限流"，违背配置文案与 README 契约，已撤回。）
        ///
        /// 字段：<c>evidence=</c> 给出归属依据（<c>player-source</c> / <c>sentry-window</c> / <c>sentry-agent</c> /
        /// <c>enemy-source</c> / <c>other-source</c> / <c>unattributed-source</c>）；
        /// <c>diagSentryAgeMs=</c> 是<b>非归属诊断</b>——本机距上一次炮台开火多少毫秒（-1 时不打印），
        /// 只用来事后回答"这条未知来源的包是不是紧跟在本地一次开火之后"，<b>绝不参与伤害决策</b>。
        /// </summary>
        internal static void ReceivePass(DamagePoint point, string verdict, bool sentry, bool attackerIsPlayer,
            bool victimKnown, string evidence = null, long sentryBurstAgeMs = -1)
        {
            if (!Enabled) return;

            Write("[RFFPlus][diag] receive point=" + Point(point)
                + " verdict=" + verdict
                + " mode=pass"
                + " source=" + SourceKind(attackerIsPlayer)
                + " sentry=" + Bool(sentry)
                + " master=" + Master
                + " downed=" + (victimKnown ? "known" : "unknown")
                + " immunity=" + Bool(SafeBool(Plugin.Cfg_IgnoreFriendlyBullets))
                + " reflect=" + Bool(SafeBool(Plugin.Cfg_ReflectEnabled))
                + EvidenceField(evidence)
                + (sentryBurstAgeMs >= 0 ? " diagSentryAgeMs=" + sentryBurstAgeMs : string.Empty));
        }

        /// <summary>
        /// HP 扣减点的真实改写（无条件输出：这是唯一改数值的地方）。
        /// 契约（与 <see cref="Write"/> 的字段约定一致，分析脚本依赖）：
        ///   site=on-incoming、verdict=hp-rewrite、mode=zero|write（按实际结果）、before=、after=、hp=（倍率）、
        ///   source=player|non-player、feedback=OriginalPath、master=True|False。
        /// </summary>
        internal static void Hp(float before, float after, Agent sourceAgent)
        {
            float factor = before != 0f ? after / before : 0f;
            // item 6：mode 必须反映实际结果（压 0 才是 zero，其余缩放是 write）。
            string mode = after == 0f ? "zero" : "write";

            bool player;
            try { player = sourceAgent != null && sourceAgent.TryCast<PlayerAgent>() != null; }
            catch { player = false; }

            // before/after 是**本次原方法的 damage 形参**，不是玩家的实际血量；
            // 旧的可检索相邻标记 `hp site=on-incoming verdict=hp-rewrite mode=` 保持不变，新信息一律追加在行尾。
            Write("[RFFPlus][diag] hp site=on-incoming verdict=hp-rewrite mode=" + mode
                + " before=" + before.ToString("0.###")
                + " after=" + after.ToString("0.###")
                + " hp=" + factor.ToString("0.###")
                + " source=" + SourceKind(player)
                + " feedback=OriginalPath"
                + " master=" + Master
                + " param=damage authority=" + (SNetwork.SNet.IsMaster ? "host" : "none"));
        }

        /// <summary>
        /// HP 扣减点的无帧兜底改写（1.0.10 引入；1.0.11 起只在"能证明是炮台"时触发）。
        /// 与 <see cref="Hp"/> 同样是 <c>site=on-incoming</c>，但 verdict 固定为 <c>hp-failsafe</c>，
        /// 一眼能分辨"这次是帧没到、靠来源判定兜住的"，不必再去 limb/receive 找缺席的帧。
        /// reason 只有两种：<c>on-incoming-failsafe:sentry-window</c>（炮台开火调用栈内，
        /// 来源可能是玩家/空/读不出）与 <c>on-incoming-failsafe:sentry</c>（来源自身就是 SentryGun agent）。
        /// <c>source=</c> 在这一行是<b>三值</b>：<c>player</c>（能判成 PlayerAgent）/ <c>sentry</c>（SentryGun agent）/
        /// <c>unknown</c>（空来源、读不出、或其它类型）。窗口命中只证明"这次伤害发生在炮台的同步开火栈里"，
        /// <b>不</b>证明来源 agent 身份，所以不能像 1.0.10 那样把 reason 里带 sentry 的一律记成 player
        /// （其它行仍是 player|non-player 两值，见 <see cref="SourceKind"/>；分析脚本只读 verdict=/master=/reflected=，不受影响）。
        /// </summary>
        internal static void HpFailsafe(float before, float after, Agent sourceAgent, string reason)
        {
            float factor = before != 0f ? after / before : 0f;

            Write("[RFFPlus][diag] hp site=on-incoming verdict=hp-failsafe reason=" + reason
                + " mode=" + (after == 0f ? "zero" : "write")
                + " before=" + before.ToString("0.###")
                + " after=" + after.ToString("0.###")
                + " hp=" + factor.ToString("0.###")
                + " source=" + FailsafeSourceKind(sourceAgent)
                + " feedback=OriginalPath"
                + " master=" + Master);
        }

        /// <summary>
        /// hp-failsafe 行的原始来源（三值）：<c>player</c> = 能判成 <c>PlayerAgent</c>；
        /// <c>sentry</c> = <c>AgentType.SentryGun</c>；<c>unknown</c> = 空来源 / 读不出 / 其它类型。
        /// 单独抽出来是为了让接线测试能直接断言这三种取值，而不是靠 reason 猜来源。
        /// </summary>
        internal static string FailsafeSourceKind(Agent sourceAgent)
        {
            if (sourceAgent == null) return "unknown";
            try { if (sourceAgent.TryCast<PlayerAgent>() != null) return "player"; }
            catch { }
            try { if (ReflectPatches.IsSentrySource(sourceAgent)) return "sentry"; }
            catch { }
            return "unknown";
        }

        /// <summary>
        /// 1.0.14 T2：受击反馈动作行（<c>site=local-hitreact</c>），三种 <c>action=</c>：
        ///   * <c>supplement</c>：包内伤害为 0（原生很可能不会显示），由接收路径主动补了一次；
        ///   * <c>amplify</c>：原生会调用但幅度不可见（0 / NaN / ∞ / 负）⇒ 归一成有界可见值；
        ///   * <c>suppress</c>：该类别反馈开关关闭 ⇒ 跳过这一次原生表现调用（HP / 反伤不受影响）。
        /// 只在这些动作**真的发生**时输出（无条件，不受诊断开关限制）；没发生就不打，避免刷屏。
        /// <c>requested=</c> 是原生原本的幅度，<c>visual=</c> 是最终交给游戏的幅度。
        /// </summary>
        internal static void Hitreact(float requested, float visual, string action)
        {
            Write("[RFFPlus][diag] hitreact site=local-hitreact verdict=feedback-" + action
                + " requested=" + requested.ToString("0.###")
                + " visual=" + visual.ToString("0.###")
                + " hp=untouched packet=untouched"
                + " master=" + Master);
        }

        /// <summary>
        /// hp-skip / hp-identity 限流窗口（毫秒）。生产默认 1000ms；<b>测试接缝</b>：设为 0 即完全不限流。
        /// </summary>
        internal static long HpSkipThrottleMs = 1000;

        // 行前缀保留完整字面量（C# const 会原样编成 ldstr）：Verify.ps1 与 Analyze-SessionLog.ps1
        // 都按 "hp-skip site=on-incoming" / "hp-identity site=on-incoming" 这两个 token 认行。
        private const string SkipLinePrefix = "[RFFPlus][diag] hp-skip site=on-incoming reason=";
        private const string IdentityLinePrefix = "[RFFPlus][diag] hp-identity site=on-incoming reason=";

        /// <summary>"每颗敌人子弹都会走一次"的正常路径原因 —— 只有它需要降噪（见 <see cref="EmitHpEvent"/>）。</summary>
        internal const string RoutineSkipReason = "nearest-unarmed";

        private static long _hpEventLastMs = long.MinValue / 4;
        private static string _hpEventLastReason = string.Empty;
        private static int _hpEventSuppressed;
        private static string _hpRoutineLatch;

        /// <summary>
        /// HP 扣减点"帧存在但<b>没有</b>改写"的留痕（不受 [诊断] 开关限制）。
        ///
        /// 为什么必须留痕：1.0.5 实测里整份日志 0 条 hp 行，无法区分"补丁前缀根本没跑"与
        /// "前缀跑了但帧被拒"（真实原因就是后者：托管包装身份比较）。
        ///
        /// <b>铁律：出现 hp-skip ⇔ 这一次 damage 一个字都没改。</b>改写成功但同时无法验证受击者身份
        /// （reason=pointer-unavailable）走 <see cref="HpIdentity"/>，两行永不互换 —— 否则读日志的人
        /// 会把"已改写"又当成"被拒"，重演 1.0.5 的误判。
        ///
        /// 降噪策略：
        ///   * <c>nearest-unarmed</c> 是正常路径（每颗敌人子弹都会命中一次），<b>只在</b> [诊断] 开启时输出，
        ///     且每个 <c>master</c> 状态最多一行（闩锁）—— 不受限流窗口影响，也不会刷屏；
        ///   * <c>victim-mismatch</c> / <c>already-consumed</c> / <c>pointer-unavailable</c> 无条件输出，
        ///     按 <see cref="HpSkipThrottleMs"/> 对<b>同一个 reason</b> 限流，被抑制条数在下一行以
        ///     suppressed=N 汇总，reason 变化立即输出。
        ///
        /// 字段契约：site=on-incoming reason=… depth=… victim=0x…|na instance=0x…|na
        /// bound=True|False armed=True|False action=skip suppressed=N master=True|False。
        /// 参数用值类型传递（不接受预格式化字符串）：限流判定通过后才拼字符串，避免每次 HP 扣减都分配。
        /// </summary>
        internal static void HpSkip(string reason, int depth, long victimPointer, long instancePointer, bool victimBound, bool armed)
        {
            EmitHpEvent(SkipLinePrefix, reason, depth, victimPointer, instancePointer, victimBound, armed, "skip");
        }

        /// <summary>
        /// 改写<b>成功</b>、但身份校验只能给出"未知"时的独立留痕（<c>action=applied</c>）。
        /// 与 <see cref="HpSkip"/> 互斥：这一行出现表示 damage 已经被改写（同一套限流）。
        /// </summary>
        internal static void HpIdentity(string reason, int depth, long victimPointer, long instancePointer, bool victimBound, bool armed)
        {
            EmitHpEvent(IdentityLinePrefix, reason, depth, victimPointer, instancePointer, victimBound, armed, "applied");
        }

        private static void EmitHpEvent(string prefix, string reason, int depth, long victimPointer, long instancePointer,
            bool victimBound, bool armed, string action)
        {
            string key = reason ?? "unknown";
            string master = Master;

            if (string.Equals(key, RoutineSkipReason, StringComparison.Ordinal))
            {
                // 正常路径（敌人子弹）：与诊断开关联动，且每个 master 状态只打一次。
                if (!Enabled) return;

                string latch = key + "|" + master;
                if (string.Equals(latch, _hpRoutineLatch, StringComparison.Ordinal)) return;
                _hpRoutineLatch = latch;

                Write(BuildHpEvent(prefix, key, depth, victimPointer, instancePointer, victimBound, armed, action, 0, master));
                return;
            }

            long now;
            try { now = Environment.TickCount64; } catch { now = 0; }

            long window = HpSkipThrottleMs;
            bool sameReason = string.Equals(key, _hpEventLastReason, StringComparison.Ordinal);
            if (window > 0 && sameReason && now - _hpEventLastMs < window)
            {
                _hpEventSuppressed++;
                return;
            }

            int suppressed = _hpEventSuppressed;
            _hpEventSuppressed = 0;
            _hpEventLastReason = key;
            _hpEventLastMs = now;

            Write(BuildHpEvent(prefix, key, depth, victimPointer, instancePointer, victimBound, armed, action, suppressed, master));
        }

        private static string BuildHpEvent(string prefix, string reason, int depth, long victimPointer, long instancePointer,
            bool victimBound, bool armed, string action, int suppressed, string master)
        {
            return prefix + reason
                + " depth=" + depth
                + " victim=" + PointerText(victimPointer)
                + " instance=" + PointerText(instancePointer)
                + " bound=" + Bool(victimBound)
                + " armed=" + Bool(armed)
                + " action=" + action
                + " suppressed=" + suppressed
                + " master=" + master;
        }

        private static string PointerText(long pointer)
        {
            return pointer == 0 ? "na" : "0x" + pointer.ToString("X");
        }

        /// <summary>测试接缝：清空限流与闩锁状态（生产路径不调用；测试之间必须复位，否则闩锁会串味）。</summary>
        internal static void ResetHpEventState()
        {
            _hpEventLastMs = long.MinValue / 4;
            _hpEventLastReason = string.Empty;
            _hpEventSuppressed = 0;
            _hpRoutineLatch = null;
        }

        /// <summary>
        /// 哨戒炮开火窗口置位。
        ///
        /// 输出策略与 1.0.11 及以前一致：<b>只受「诊断 (排查用) → 输出诊断日志」控制</b>（默认 false）。
        /// 1.0.12 第一版曾把它改成"诊断关闭时也每 5s 打一条"，违背配置文案与 README 契约，已撤回；
        /// 需要看窗口是否真的置位时，请临时把该配置打开再复现。
        /// </summary>
        internal static void Sentry(string phase, bool active, Agent owner)
        {
            if (!Enabled) return;
            Write("[RFFPlus][diag] sentry phase=" + phase
                + " active=" + Bool(active)
                + " owner=" + (owner == null ? "none" : "player")
                + " master=" + Master);
        }

        /// <summary>
        /// 1.0.12 R3/R4：第 7 个目标（<c>Dam_SyncedDamageBase.BulletDamage</c>）的诊断行。
        ///
        /// 输出策略与其它"放行明细"一致：**只在**「诊断 (排查用) → 输出诊断日志」= true 时输出。
        /// <c>action=</c> 八个值：前三个是"入口存在性"，<c>authoritative-zero</c> / <c>skip-local-victim</c> /
        /// <c>skip-remote-unknown</c> 是"发伤端"的三个结果，后两个是"决策"：
        ///   * <c>skip-existing-scope depth=N</c>：进入 base 时本线程已有作用域，且发伤端闸门不过 ⇒ 原样让位；
        ///     **闸门不过时不做类型转换**，因此这条行只证明"进了 base 且让位"，不假设作用域一定是 limb；
        ///   * <c>skip-non-player</c>：深度 0 且接收者不是玩家伤害组件（敌人 / 屏障 / 静态）；
        ///   * <c>enter-player-direct</c>：深度 0 且接收者确为玩家伤害组件 ⇒ 后面紧跟 <c>suppress|arm|pass</c> 决策行；
        ///   * <c>authoritative-zero</c>（<b>1.0.13</b>）：权威端把**真正打包出站的 <c>dam</c>** 压到 0
        ///     （<c>evidence=authoritative-send:sentry</c>；深度 &gt; 0 表示 limb→base 同一次命中被归零，
        ///     深度 0 表示"直达 base"的炮台命中被归零）。这一行**必须**出现在"主机 + 炮台 + **远端**玩家目标"
        ///     <c>authoritative-zero</c>；<c>arm</c> 只表示"武装了本机 HP 帧"，
        ///     <c>hp site=on-incoming param=damage</c> 只证明**该次调用的 damage 形参被改写**
        ///     （行尾 <c>authority=host|none</c> 标明有没有落血权限：客机是 <c>none</c>，改写形参不改变任何 HP）；
        ///   * <c>skip-local-victim</c>（<b>1.0.13 S2 / review F1</b>）：闸门都过，但受害者被**确认为本机玩家**
        ///     （<c>evidence=local-component|locally-owned|net-local</c>）⇒ 保留真实 <c>dam</c>，
        ///     让原生 <c>SendLocally → ReceiveBulletDamage → OnIncomingDamage</c> 照旧按 original 结算反伤；
        ///   * <c>skip-remote-unknown</c>（<b>1.0.13 S2 / review F1</b>）：受害者身份<b>读不出 / 证据矛盾</b>
        ///     （<c>evidence=owner-unreadable|owned-flag-unreadable|*-probe-failed</c>）⇒ 不冒充远端、不归零（fail-open）；
        ///   * <c>suppress</c>（客机把发包前数值压 0）/ <c>arm</c>（主机保持包值、推 HP 帧）/ <c>pass</c>（不动）。
        /// <c>depth=</c> 只在已知时打印；<c>evidence=</c> 与投递层共用 token。
        ///
        /// <b>统计限制</b>：这里**没有**做限流 —— 诊断打开时每一次进入都会打一行（含高频敌人伤害）。
        /// 因此该行适合"开关打开后的定向复现"，不适合长时间全量采样；不做限流是为了不丢失"入口存在"的证据。
        /// </summary>
        internal static void SyncedBase(string action, bool sentry, string evidence, float before, float after, int depth = -1)
        {
            if (!Enabled) return;
            Write("[RFFPlus][diag] synced-base action=" + action
                + (depth >= 0 ? " depth=" + depth : string.Empty)
                + " sentry=" + Bool(sentry)
                + " evidence=" + (string.IsNullOrEmpty(evidence) ? "none" : evidence)
                + " before=" + before.ToString("0.###")
                + " after=" + after.ToString("0.###")
                + " master=" + Master);
        }

        /// <summary>
        /// 附加字段：只在有值时才拼进日志行（不破坏既有字段契约 —— 分析脚本按 token 读）。
        /// </summary>
        private static string EvidenceField(string evidence)
        {
            return string.IsNullOrEmpty(evidence) ? string.Empty : " evidence=" + evidence;
        }

        /// <summary>热重载结果（无条件输出：成功与失败都要能事后追溯）。</summary>
        internal static void Reload(string phase, int attempt, bool ok, string detail, string effective)
        {
            string line = "[RFFPlus][diag] reload phase=" + phase
                + " attempt=" + attempt
                + " result=" + (ok ? "ok" : "failed")
                + " master=" + Master;
            if (!string.IsNullOrEmpty(detail)) line += " detail=" + detail;
            if (!string.IsNullOrEmpty(effective)) line += " effective=" + effective;
            Write(line);
        }

        /// <summary>未知/异常路径必须留痕，否则无法解释"为什么这次没拦/拦了"。</summary>
        internal static void Fault(string site, Exception error)
        {
            try
            {
                Write("[RFFPlus][diag] fault site=" + site
                    + " type=" + (error == null ? "null" : error.GetType().Name)
                    + " message=" + (error == null ? string.Empty : error.Message)
                    + " fallback=legacy-1.0.3");
            }
            catch { }
        }

        // 1.0.14 T6-FFM1：本地实测版专用观测（无条件输出、严格限量）。
        // 目的：在现有「诊断=False」的 Toa 档直接验证 limb 前移归零是否真的发生、以及原生乘算的两个系数
        // 实际是多少。只读，不改任何状态；读不到就写 na（绝不猜）。
        // 限量：全局最多 32 行、且同一 stage 最多 8 行 —— 不刷屏，不影响原逻辑。
        private static int _ffm1Total;
        private static readonly System.Collections.Generic.Dictionary<string, int> _ffm1ByStage =
            new System.Collections.Generic.Dictionary<string, int>();
        private const int Ffm1TotalLimit = 32;
        private const int Ffm1StageLimit = 8;

        /// <summary>测试专用：复位限量状态（生产运行期不调用）。</summary>
        internal static void ResetFfm1()
        {
            _ffm1Total = 0;
            _ffm1ByStage.Clear();
        }

        internal static void Ffm1(string stage, float before, float after, string identity,
            Dam_PlayerDamageBase victim, Dam_PlayerDamageLimb limb)
        {
            try
            {
                if (_ffm1Total >= Ffm1TotalLimit) return;
                int seen;
                _ffm1ByStage.TryGetValue(stage, out seen);
                if (seen >= Ffm1StageLimit) return;
                _ffm1ByStage[stage] = seen + 1;
                _ffm1Total++;

                string ffm = "na";
                try
                {
                    var pd = victim != null ? victim.m_playerData : null;
                    if (pd != null) ffm = pd.friendlyFireMulti.ToString("0.###");
                }
                catch { }

                string part = "na";
                try
                {
                    if (limb != null) part = limb.m_damageMultiplier.ToString("0.###");
                }
                catch { }

                Write("[RFFPlus][diag] ffm1 stage=" + stage
                    + " before=" + before.ToString("0.###")
                    + " after=" + after.ToString("0.###")
                    + " ffm=" + ffm
                    + " part=" + part
                    + " victim=" + (string.IsNullOrEmpty(identity) ? "na" : identity)
                    + " n=" + _ffm1Total
                    + " master=" + Master);
            }
            catch { }
        }

        private static void Write(string line)
        {
            try
            {
                if (Plugin.Logger != null) Plugin.Logger.LogInfo(line);
            }
            catch { }
        }

        private static bool SafeBool(BepInEx.Configuration.ConfigEntry<bool> entry)
        {
            try { return entry != null && entry.Value; }
            catch { return false; }
        }

        private static string Point(DamagePoint point)
        {
            switch (point)
            {
                case DamagePoint.Local: return "local";
                case DamagePoint.Hp: return "hp";
                default: return "base";
            }
        }

        private static string Bool(bool value) => value ? "True" : "False";
    }
}
