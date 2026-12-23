using System;

namespace RFFPlus
{
    /// <summary>
    /// 1.0.5 决策核心（纯逻辑，不引用 BepInEx / Unity / GTFO 任何类型）。
    ///
    /// 架构变化（1.0.5）：<b>永远不改数据包伤害</b>。数据包里的伤害保持真实值，视觉/语音/其它下游
    /// 逻辑照旧；只有 HP 扣减点 <c>Dam_PlayerDamageBase.OnIncomingDamage(damage, originalDamage, sourceAgent)</c>
    /// 的 <c>damage</c> 参数按这里的决策被改写（免伤 → ×0，免伤关 → ×友伤倍率）。
    ///
    /// 生产代码 <c>Patches.cs</c> 只做两件事：把游戏对象翻译成 <see cref="DamageInput"/>，
    /// 再把 <see cref="DamageDecision"/> 落成"HP 改写计划 + 反伤结算"。所有"打不打、打多少、反不反"
    /// 都在这里，因此 <c>tests\RFFPlus.Tests</c> 跑的是与游戏内完全相同的这份代码。
    /// </summary>
    /// <summary>
    /// 1.0.14 T2：这次友伤归属的**类别**。只有能证明的类别才进分类开关；
    /// <see cref="Unknown"/> 表示"这台机器拿不到可证明的类别"（典型：受害端只看得到
    /// <c>pBulletDamageData.source</c>，它可能是炮台放置者、也可能是空）。
    /// 未知时按**总闸**（1.0.13 语义）处理，绝不冒充枪械或炮台。
    /// </summary>
    public enum DamageCategory
    {
        /// <summary>无可用证据（不冒充任何一类）。</summary>
        Unknown = 0,

        /// <summary>玩家本人枪械（同一次本地命中解析可证明）。</summary>
        Gun = 1,

        /// <summary>哨戒炮（来源 agent 是 <c>AgentType.SentryGun</c>，或同一次同步开火调用栈）。</summary>
        Sentry = 2
    }

    /// <summary>
    /// 1.0.14 T2：受击反馈的**动作**。语义是"免伤命中时保留 / 抑制原生反馈"，不是"可选放大"：
    ///   * <see cref="Pass"/>：不动（原版自己会显示，或本次命中根本没被免伤）；
    ///   * <see cref="Amplify"/>：原生会调用 <c>Hitreact</c> 但幅度不可见（0/NaN/∞/负）⇒ 归一成有界可见值；
    ///   * <see cref="Supplement"/>：原生拿到的是 0 伤害、可能根本不调用 <c>Hitreact</c> ⇒ 由接收路径补一次，
    ///     并抑制随后可能的原生重复调用；
    ///   * <see cref="Suppress"/>：这一次的**原生反馈调用**必须被跳过（HP / 反伤不受影响）。
    /// </summary>
    public enum FeedbackAction
    {
        Pass = 0,
        Amplify = 1,
        Supplement = 2,
        Suppress = 3
    }

    public enum DamagePoint
    {
        /// <summary>命中解析点 Dam_PlayerDamageLimb.BulletDamage（开火端本地结算，只决定要不要压制 HP）。</summary>
        Limb = 0,

        /// <summary>主机权威投递层 Dam_PlayerDamageBase.ReceiveBulletDamage。</summary>
        Base = 1,

        /// <summary>主机权威投递层 Dam_PlayerDamageLocal.ReceiveBulletDamage（本地玩家的 override）。</summary>
        Local = 2,

        /// <summary>HP 扣减点 Dam_PlayerDamageBase.OnIncomingDamage（唯一允许改写 damage 的地方）。</summary>
        Hp = 3
    }

    public enum DamageAction
    {
        /// <summary>不改动任何数值，原方法按原版执行。</summary>
        PassThrough = 0,

        /// <summary>HP 乘以 0（免伤）。原方法继续执行，数据包与其它下游保持真实值。</summary>
        Suppress = 1,

        /// <summary>HP 乘以友伤倍率，并反噬开枪者。</summary>
        Reflect = 2,

        /// <summary>HP 乘以友伤倍率，但不反噬开枪者（命中前已倒地）。</summary>
        ReflectSuppressed = 3,

        /// <summary>
        /// 客机专用：在<b>命中解析点</b>做的客户端决策 —— 把<b>发包前</b>的数据包压 0，并且<b>不</b>武装 HP 帧；
        /// 投递/接收路径仍会在这台机器上落血，由 <c>ReceiveBulletDamage → OnIncomingDamage</c> 的本地 HP 钩子消费。
        /// 这是 1.0.4 的行为，1.0.5 重构时丢失，导致「主机没装插件时客机开免伤不生效」。
        /// </summary>
        SuppressPacket = 4
    }

    public enum PassReason
    {
        None = 0,

        /// <summary>命中解析点上免伤关闭（反伤开关不影响该点的放行判定）。</summary>
        ImmunityOff = 1,

        /// <summary>免伤与反伤都关。</summary>
        ImmunityAndReflectOff = 2,

        /// <summary>权威投递层非主机。</summary>
        NotMaster = 3,

        /// <summary>来源解析不出玩家（敌人伤害）。</summary>
        AttackerNotPlayer = 4,

        /// <summary>数据包伤害已是 0。</summary>
        ZeroOriginalDamage = 5,

        /// <summary>来源没有 Damage 组件。</summary>
        NoDamageComponent = 6
    }

    /// <summary>受击反馈由谁产生。1.0.5 只允许 OriginalPath：拦截绝不能把反馈/语音一起吞掉。</summary>
    public enum FeedbackMode
    {
        /// <summary>原版方法继续执行，反馈由游戏自己的代码产生。</summary>
        OriginalPath = 0,

        /// <summary>原方法被整段跳过，反馈一起消失。1.0.3 的 limb 行为，1.0.4+ 禁止再出现。</summary>
        Suppressed = 1
    }

    /// <summary>配置快照（由 Plugin 的 ConfigEntry 拷出，纯数据）。</summary>
    public readonly struct DamageConfigSnapshot
    {
        /// <summary>总闸「启用玩家子弹免伤」（1.0.14 起为兼容旧 cfg 保留的总开关）。</summary>
        public readonly bool Immunity;

        public readonly bool Reflect;
        public readonly float FriendlyFireMultiplier;
        public readonly float ReflectMultiplier;
        public readonly bool ReflectToDeath;

        /// <summary>
        /// 客机自救（1.0.10 可关）：true = 客机在本机压数据包 / 压 HP（默认，免伤优先）；
        /// false = 客机完全不拦，改由主机端压制（主机装了插件时这样同时保住本机受击语音/画面）。
        /// </summary>
        public readonly bool ClientSelfSuppress;

        /// <summary>1.0.14：枪械（玩家本人子弹）分类开关。生效值 = <see cref="Immunity"/> &amp;&amp; 本项。</summary>
        public readonly bool GunImmunity;

        /// <summary>1.0.14：炮台（哨戒炮子弹）分类开关。生效值 = <see cref="Immunity"/> &amp;&amp; 本项。</summary>
        public readonly bool SentryImmunity;

        /// <summary>1.0.14：枪械友伤被压制时，是否在受击端保留受击反馈（只补视觉幅度）。</summary>
        public readonly bool GunFeedback;

        /// <summary>1.0.14：炮台友伤被压制时，是否在受击端保留受击反馈（只补视觉幅度）。</summary>
        public readonly bool SentryFeedback;

        public DamageConfigSnapshot(bool immunity, bool reflect, float friendlyFireMultiplier, float reflectMultiplier,
            bool reflectToDeath, bool clientSelfSuppress = true,
            bool gunImmunity = true, bool sentryImmunity = true,
            bool gunFeedback = true, bool sentryFeedback = true)
        {
            Immunity = immunity;
            Reflect = reflect;
            FriendlyFireMultiplier = friendlyFireMultiplier;
            ReflectMultiplier = reflectMultiplier;
            ReflectToDeath = reflectToDeath;
            ClientSelfSuppress = clientSelfSuppress;
            GunImmunity = gunImmunity;
            SentryImmunity = sentryImmunity;
            GunFeedback = gunFeedback;
            SentryFeedback = sentryFeedback;
        }

        /// <summary>
        /// 本次命中该不该免伤（1.0.14 T4 定稿口径）：总闸 &amp;&amp; 分类开关。
        ///
        /// 类别不可证明（<see cref="DamageCategory.Unknown"/>）时：
        ///   * 两类开关**相同** ⇒ 用这个共同设置（旧用户把两类同开/同关时的体验因此完全保持）；
        ///   * 两类开关**分歧** ⇒ 不免伤（保守放行，绝不猜一个类别去压；T2 的"只看总闸"就是把
        ///     双方都允许扣血的普通枪伤重新压成 0 的根因）。
        /// 调用方必须已经确认这是**友方子弹**（敌人/环境/未归属来源到不了这里）。
        /// </summary>
        public bool ImmunityFor(DamageCategory category)
        {
            if (!Immunity) return false;
            if (category == DamageCategory.Sentry) return SentryImmunity;
            if (category == DamageCategory.Gun) return GunImmunity;
            return GunImmunity && SentryImmunity; // Unknown：两类同设才生效，分歧保守放行
        }

        /// <summary>
        /// 本次命中的受击反馈是否应当被**保留**（1.0.14 T4 定稿口径）。
        ///
        /// 类别不可证明时：两类反馈开关**相同** ⇒ 用这个共同设置；**分歧** ⇒ 保留（true）。
        /// 理由与免疫对称：同设的旧用户需要完全一致的行为；分歧又没有可信类别时，
        /// 宁可保留原生表现，也不要凭猜测把反馈掐掉或补出来。
        /// </summary>
        public bool FeedbackOn(DamageCategory category)
        {
            if (category == DamageCategory.Sentry) return SentryFeedback;
            if (category == DamageCategory.Gun) return GunFeedback;
            return GunFeedback == SentryFeedback ? GunFeedback : true;
        }
    }

    public readonly struct DamageInput
    {
        public readonly DamagePoint Point;
        public readonly bool Immunity;
        public readonly bool Reflect;
        public readonly bool IsMaster;
        public readonly float FriendlyFireMultiplier;
        public readonly float ReflectMultiplier;
        public readonly bool ReflectToDeath;

        /// <summary>1.0.14 T2：本次命中的类别（可能为 <see cref="DamageCategory.Unknown"/>）。</summary>
        public readonly DamageCategory Category;

        /// <summary>本次伤害来自哨戒炮（<see cref="Category"/> 的派生视图，保留旧字段语义）。</summary>
        public bool Sentry => Category == DamageCategory.Sentry;

        /// <summary>来源是玩家（哨戒炮取放置者）；false = 敌人 / 未知。</summary>
        public readonly bool AttackerIsPlayer;

        /// <summary>来源存在 Damage 组件（可反伤）。limb / hp 点不关心该值。</summary>
        public readonly bool AttackerDamageKnown;

        public readonly float OriginalDamage;
        public readonly float AttackerHealth;
        public readonly float AttackerHealthMax;

        /// <summary>受击者（Dam_PlayerDamageBase.Owner）是否解析成功。</summary>
        public readonly bool VictimKnown;

        /// <summary>命中之前受击者是否已处于 Downed 状态。</summary>
        public readonly bool VictimDowned;

        /// <summary>
        /// 自伤回路：反噬目标（开枪者 / 哨戒炮放置者）就是受击者本人。单人局里自家哨戒炮打中自己时为 true。
        /// 为 true 时反伤既不成立也无意义（把人打自己的血再扣一遍），必须跳过反噬与致死。
        /// </summary>
        public readonly bool AttackerIsVictim;

        /// <summary>
        /// 客机自救开关。false = 本机不压包/不压 HP（受击反馈保真，代价是主机没装插件时不生效）。
        /// </summary>
        public readonly bool ClientSelfSuppress;

        /// <summary>1.0.14：枪械分类是否免伤（已含总闸；由 <see cref="DamageConfigSnapshot.ImmunityFor"/> 算出）。</summary>
        public readonly bool GunImmunity;

        /// <summary>1.0.14：炮台分类是否免伤（已含总闸）。</summary>
        public readonly bool SentryImmunity;

        /// <summary>1.0.14：枪械友伤被压制时，受击端是否保留受击反馈。</summary>
        public readonly bool GunFeedback;

        /// <summary>1.0.14：炮台友伤被压制时，受击端是否保留受击反馈。</summary>
        public readonly bool SentryFeedback;

        public DamageInput(
            DamagePoint point,
            bool immunity,
            bool reflect,
            bool isMaster,
            float friendlyFireMultiplier,
            float reflectMultiplier,
            bool reflectToDeath,
            DamageCategory category,
            bool attackerIsPlayer,
            bool attackerDamageKnown,
            float originalDamage,
            float attackerHealth = 0f,
            float attackerHealthMax = 0f,
            bool victimKnown = false,
            bool victimDowned = false,
            bool attackerIsVictim = false,
            bool clientSelfSuppress = true,
            bool gunImmunity = true,
            bool sentryImmunity = true,
            bool gunFeedback = true,
            bool sentryFeedback = true)
        {
            Point = point;
            Immunity = immunity;
            Reflect = reflect;
            IsMaster = isMaster;
            FriendlyFireMultiplier = friendlyFireMultiplier;
            ReflectMultiplier = reflectMultiplier;
            ReflectToDeath = reflectToDeath;
            Category = category;
            AttackerIsPlayer = attackerIsPlayer;
            AttackerDamageKnown = attackerDamageKnown;
            OriginalDamage = originalDamage;
            AttackerHealth = attackerHealth;
            AttackerHealthMax = attackerHealthMax;
            VictimKnown = victimKnown;
            VictimDowned = victimDowned;
            AttackerIsVictim = attackerIsVictim;
            ClientSelfSuppress = clientSelfSuppress;
            GunImmunity = gunImmunity;
            SentryImmunity = sentryImmunity;
            GunFeedback = gunFeedback;
            SentryFeedback = sentryFeedback;
        }
    }

    public readonly struct DamageDecision
    {
        public readonly DamageAction Action;
        public readonly PassReason PassReason;

        /// <summary>HP 改写倍率：免伤 0；免伤关 = 友伤倍率（≤0 时按 1.0）。</summary>
        public readonly float HpMultiplier;

        /// <summary>预期受击者 HP 损失（只用于日志/断言，= 原始 × 倍率）。</summary>
        public readonly float VictimDamage;

        public readonly bool ReflectAttacker;
        public readonly float Reflected;
        public readonly float NewAttackerHealth;
        public readonly bool KillAttacker;
        public readonly FeedbackMode Feedback;

        /// <summary>是否跳过原方法。1.0.4+ 恒为 false（本版的验收不变式）。</summary>
        public readonly bool SkipOriginal;

        public readonly string Verdict;

        /// <summary>写回方式：zero = HP 压到 0；write = HP 按倍率缩放；pass = 完全不动。</summary>
        public readonly string Mode;

        /// <summary>
        /// 1.0.14 T2：这一次命中对**原生受击反馈**要做什么（保留 / 归一 / 补一次 / 抑制）。
        /// 只在"本机受害 + 本机判定压制这次友伤"时有意义；其它情况恒为 <see cref="FeedbackAction.Pass"/>。
        /// </summary>
        public readonly FeedbackAction FeedbackPlan;

        /// <summary>1.0.14 T2：补/归一用的视觉幅度（有界常量，不含任何 HP / 网络语义）。</summary>
        public readonly float FeedbackAmplitude;

        internal DamageDecision(
            DamageAction action,
            PassReason passReason,
            float hpMultiplier,
            float victimDamage,
            bool reflectAttacker,
            float reflected,
            float newAttackerHealth,
            bool killAttacker,
            FeedbackMode feedback,
            bool skipOriginal,
            string verdict,
            string mode,
            FeedbackAction feedbackPlan = FeedbackAction.Pass,
            float feedbackAmplitude = 0f)
        {
            Action = action;
            PassReason = passReason;
            HpMultiplier = hpMultiplier;
            VictimDamage = victimDamage;
            ReflectAttacker = reflectAttacker;
            Reflected = reflected;
            NewAttackerHealth = newAttackerHealth;
            KillAttacker = killAttacker;
            Feedback = feedback;
            SkipOriginal = skipOriginal;
            Verdict = verdict;
            Mode = mode;
            FeedbackPlan = feedbackPlan;
            FeedbackAmplitude = feedbackAmplitude;
        }

        /// <summary>
        /// 是否需要在 HP 扣减点改写 damage。PassThrough / SuppressPacket 返回 null：
        /// 前者不动；后者改的是<b>发包前</b>的数据包 —— 客机在命中解析点（limb 组件跑在开枪者机器上）
        /// 没有本地权威结算可压。注意这与"客机 HP 层没人消费"不是一回事：客机在投递层
        /// <c>ReceiveBulletDamage → OnIncomingDamage</c> 是<b>会</b>落血的，那条路径由
        /// <see cref="VerdictClientApplyBlocked"/> 单独压制。
        /// </summary>
        public float? HpWrite =>
            Action == DamageAction.PassThrough || Action == DamageAction.SuppressPacket ? (float?)null : HpMultiplier;

        /// <summary>是否需要在命中解析点把数据包伤害压 0（客机路径）。</summary>
        public bool PacketSuppress => Action == DamageAction.SuppressPacket;

        /// <summary>1.0.5 起数据包一律不写：这里恒为 null，仅保留给"数据包保持真实值"的断言用。</summary>
        public float? PacketWrite => null;
    }

    /// <summary>把"游戏侧读到的原始事实"组装成 DamageInput。与 Resolve 一起构成生产决策路径。</summary>
    public static class DamageCompose
    {
        /// <summary>命中解析点。sentryOwnerKnown 只在哨戒炮开火且放置者解析成功时为 true。</summary>
        public static DamageInput Limb(
            in DamageConfigSnapshot config,
            bool isMaster,
            DamageCategory category,
            bool sourceIsPlayerAgent,
            float damage)
        {
            bool sentry = category == DamageCategory.Sentry;
            // 1.0.2 起的既有语义：哨戒炮只要解析出放置者就当作玩家来源，不再看 sourceAgent。
            bool attackerIsPlayer = sentry || sourceIsPlayerAgent;
            return new DamageInput(
                DamagePoint.Limb, config.Immunity, config.Reflect, isMaster,
                config.FriendlyFireMultiplier, config.ReflectMultiplier, config.ReflectToDeath,
                category, attackerIsPlayer, attackerDamageKnown: true, originalDamage: damage,
                clientSelfSuppress: config.ClientSelfSuppress,
                // 1.0.14 T2：这里传**原始分类开关**，由 Resolve 按 category 组合总闸；
                // 类别未知时 Resolve 只看总闸（不冒充任何一类）。
                gunImmunity: config.GunImmunity, sentryImmunity: config.SentryImmunity,
                gunFeedback: config.GunFeedback, sentryFeedback: config.SentryFeedback);
        }

        /// <summary>主机权威投递层。</summary>
        public static DamageInput Receive(
            in DamageConfigSnapshot config,
            DamagePoint point,
            bool isMaster,
            DamageCategory category,
            bool attackerIsPlayerAgent,
            bool attackerDamageKnown,
            float originalDamage,
            float attackerHealth,
            float attackerHealthMax,
            bool victimKnown,
            bool victimDowned,
            bool attackerIsVictim = false)
        {
            bool sentry = category == DamageCategory.Sentry;
            bool attackerIsPlayer = sentry || attackerIsPlayerAgent;
            return new DamageInput(
                point, config.Immunity, config.Reflect, isMaster,
                config.FriendlyFireMultiplier, config.ReflectMultiplier, config.ReflectToDeath,
                category, attackerIsPlayer, attackerDamageKnown,
                originalDamage, attackerHealth, attackerHealthMax, victimKnown, victimDowned, attackerIsVictim,
                clientSelfSuppress: config.ClientSelfSuppress,
                gunImmunity: config.GunImmunity, sentryImmunity: config.SentryImmunity,
                gunFeedback: config.GunFeedback, sentryFeedback: config.SentryFeedback);
        }
    }

    /// <summary>子弹伤害的来源归属（1.0.12）。</summary>
    public enum AttackerOrigin
    {
        /// <summary>来源解析不出来，或解析出的 agent 既不是玩家也不是哨戒炮（且没有开火证据）。</summary>
        None = 0,

        /// <summary>玩家本人（含玩家自己的武器）。</summary>
        Player = 1,

        /// <summary>哨戒炮（来源 agent 是 <c>AgentType.SentryGun</c>，或这次伤害发生在炮台开火上下文里）。</summary>
        Sentry = 2,

        /// <summary>敌人（<c>AgentType.Enemy</c>）：<b>永不</b>被免伤/反伤逻辑改写。</summary>
        Enemy = 3
    }

    /// <summary>
    /// 一次子弹伤害的来源归属结果。<see cref="Friendly"/> 是<b>唯一</b>允许进入免伤/反伤结算的闸门。
    /// <see cref="Evidence"/> 会原样打进日志（<c>evidence=</c>），让"凭什么判成友方"事后可查。
    /// </summary>
    public readonly struct AttackerAttribution
    {
        public readonly AttackerOrigin Origin;
        public readonly bool Friendly;
        public readonly bool Sentry;
        public readonly string Evidence;

        /// <summary>
        /// 1.0.14 T2：把归属翻译成决策层类别。只在**本机可证明**的位置使用
        /// （命中解析点 / 发伤端：那里处在这一次命中的同步调用里）；受害端只用它区分
        /// "原生 agent 明确是炮台"，其余情况必须自己传 <see cref="DamageCategory.Unknown"/>。
        /// </summary>
        public DamageCategory Category
        {
            get
            {
                if (Sentry) return DamageCategory.Sentry;
                if (Origin == AttackerOrigin.Player) return DamageCategory.Gun;
                return DamageCategory.Unknown;
            }
        }

        internal AttackerAttribution(AttackerOrigin origin, string evidence)
        {
            Origin = origin;
            Friendly = origin == AttackerOrigin.Player || origin == AttackerOrigin.Sentry;
            Sentry = origin == AttackerOrigin.Sentry;
            Evidence = evidence;
        }
    }

    /// <summary>
    /// 来源归属判定（1.0.12，纯逻辑、不引用游戏类型）。
    ///
    /// 为什么需要它：1.0.11 的 <c>HandleIncomingBulletDamage</c> 只认两条来源判据（同步开火窗口 / <c>AgentType.SentryGun</c>），
    /// 判不出来就静默放行。真实链路是
    /// <c>Dam_PlayerDamageLimb.BulletDamage</c> → <c>Dam_SyncedDamageBase.BulletDamage</c>（本机反汇编：limb 在 0x1619223
    /// 直接 call 0x161DCD0）→ <c>m_bulletDamagePacket</c> → 受害本机 <c>ReceiveBulletDamage</c>：
    /// 也就是说<b>开火发生在开枪者的机器上，扣血发生在受害者的机器上</b>，中间隔着网络。
    /// 因此受害客机上"开火窗口"天然迟到，而 <c>pBulletDamageData.source</c>（<c>pAgent</c>，仅 2 字节的
    /// <c>pRep</c> 压缩表示）在客机上完全可能解析不出来（无主炮台 / 关卡炮台 / 放置者已离开）。
    ///
    /// 判定优先级（顺序本身就是安全约束）：
    ///   1. <b>敌人优先</b>：来源是 <c>AgentType.Enemy</c> ⇒ 永远不友好，即使正好处在炮台开火上下文里；
    ///   2. <b>同一同步调用栈内</b>的开火窗口 ⇒ 炮台（1.0.11 既有判据：此刻正在执行
    ///      <c>FireBullet</c> / <c>UpdateFireShotgunSemi</c> 的原生方法体，这次伤害必然由这次开火产生）；
    ///   3. 来源解析成功且是玩家 ⇒ 玩家；
    ///   4. 来源解析成功且是 <c>AgentType.SentryGun</c> ⇒ 炮台；
    ///   5. 其余（解析出其它类型 / <b>来源解析不出来且不在同步窗口内</b>）⇒ 不友好，照原版放行。
    ///
    /// <b>刻意不存在"时间窗"判据</b>（1.0.12 修订）：曾试过"开火后 150ms 内把来源读不出的包都算炮台"，
    /// 但那个时间戳只说明<b>本进程最近开过某台炮</b>，描不到具体是哪一个网络包；自动炮连续发射会把窗口
    /// 一直刷新，于是同时到达的、来源失效的敌人 / 环境 / 其它来源子弹都会被误压。所以：
    /// <b>来源未知且不在同一同步发射调用栈 ⇒ 一律放行</b>，不做概率性免伤；
    /// 本地开火时间只作为<b>非归属诊断</b>字段（<c>diagSentryAgeMs=</c>）输出，绝不参与决策。
    /// </summary>
    public static class SentryAttribution
    {
        /// <summary>来源就是玩家 agent（正常友伤）。</summary>
        public const string EvidencePlayer = "player-source";

        /// <summary>来源 agent 自身是 <c>AgentType.SentryGun</c>（不依赖开火窗口）。</summary>
        public const string EvidenceSentryAgent = "sentry-agent";

        /// <summary>处在 <c>FireBullet</c> / <c>UpdateFireShotgunSemi</c> 的同步调用栈内（唯一可用的炮台上下文证据）。</summary>
        public const string EvidenceSentryWindow = "sentry-window";

        /// <summary>敌人来源：永不改写。</summary>
        public const string EvidenceEnemy = "enemy-source";

        /// <summary>解析出了来源，但既不是玩家也不是哨戒炮（照原版放行）。</summary>
        public const string EvidenceOther = "other-source";

        /// <summary>来源解析不出来，且不在同步开火调用栈内（照原版放行，但必须留痕）。</summary>
        public const string EvidenceUnattributed = "unattributed-source";

        /// <summary>纯判定：输入全是"读到的事实"，输出唯一的 <see cref="AttackerAttribution"/>。</summary>
        public static AttackerAttribution Resolve(
            bool sentryWindowActive,
            bool sourceResolved,
            bool sourceIsPlayerAgent,
            bool sourceIsSentryAgent,
            bool sourceIsEnemyAgent)
        {
            // 1) 敌人最优先：窗口也不得把敌人伤害算成友方。
            if (sourceIsEnemyAgent)
                return new AttackerAttribution(AttackerOrigin.Enemy, EvidenceEnemy);

            // 2) 同步开火窗口（= 这次伤害正处在炮台开火的原生调用栈里）。
            if (sentryWindowActive)
                return new AttackerAttribution(AttackerOrigin.Sentry, EvidenceSentryWindow);

            if (sourceResolved)
            {
                // 3) 玩家来源：最常见的正常友伤。
                if (sourceIsPlayerAgent)
                    return new AttackerAttribution(AttackerOrigin.Player, EvidencePlayer);

                // 4) 炮台 agent 来源：不依赖开火窗口。
                if (sourceIsSentryAgent)
                    return new AttackerAttribution(AttackerOrigin.Sentry, EvidenceSentryAgent);

                // 5) 解析出来源但不是玩家/炮台：照原版放行。
                return new AttackerAttribution(AttackerOrigin.None, EvidenceOther);
            }

            // 6) 来源读不出、又不在同一同步发射调用栈：不做任何免伤（无概率猜测）。
            return new AttackerAttribution(AttackerOrigin.None, EvidenceUnattributed);
        }
    }
    /// <summary>
    /// HP 扣减点的"无帧兜底"策略（1.0.11）。
    ///
    /// 为什么要有它：炮台造成的玩家伤害不一定经过 limb / receive 两个入口，
    /// 没有帧时 1.0.5~1.0.9 一律静默放行。
    ///
    /// 为什么不能像 1.0.10 那样"来源是玩家就压 0"：<c>OnIncomingDamage</c> 是<b>所有</b>伤害类型的
    /// 唯一 HP 落点，玩家自己丢的爆炸/近战也会带着 PlayerAgent 来源走到这里，于是 1.0.10 的兜底
    /// 把"玩家子弹免伤"悄悄扩大成"玩家任何伤害免伤"，与 README 写明的范围（子弹）不一致。
    ///
    /// 现在的判据（只用炮台自己的两条证据，不再看"来源是不是玩家"）：
    ///   * <b>炮台开火窗口</b>：<c>SentryGunInstance_Firing_Bullets.FireBullet/UpdateFireShotgunSemi</c>
    ///     的同步调用栈内（本机参考实现 Mogiven-SentryNoFF 1.0.0 用的正是这条判据，且不分主客机）；
    ///   * <b>哨戒炮 agent 来源</b>：<c>AgentType.SentryGun</c>（1.0.9 起的既有判据）。
    /// 敌人来源一律不动；普通玩家 / 空来源只有在开火窗口内才被压。
    /// </summary>
    public static class HpFailsafe
    {
        /// <summary>在炮台开火调用栈里压 0（来源可能是玩家、空、或读不出的 agent）。</summary>
        public const string ReasonSentryWindow = "on-incoming-failsafe:sentry-window";

        /// <summary>来源自身就是哨戒炮 agent（不在开火窗口内也能认）。</summary>
        public const string ReasonSentryAgent = "on-incoming-failsafe:sentry";

        /// <summary>
        /// 返回压 0 的原因；null = 这一次不归兜底管（开关关 / 敌人 / 本来就是 0 / 既不在窗口内也不是炮台来源）。
        /// 纯函数：不读配置、不碰游戏对象，测试与生产走同一份判定。
        /// </summary>
        public static string Reason(bool immunityOn, bool sentryWindowActive, bool sourceIsSentryAgent,
            bool sourceIsEnemyAgent, float damage)
        {
            if (!immunityOn) return null;
            if (damage == 0f) return null;
            // 敌人伤害一律不动 —— 即使正好处在炮台开火调用栈里（保险；正常不可能发生）。
            if (sourceIsEnemyAgent) return null;
            if (sourceIsSentryAgent) return ReasonSentryAgent;
            if (sentryWindowActive) return ReasonSentryWindow;
            // 普通玩家来源 / 空来源 / 环境伤害：不在炮台开火窗口内就不动（爆炸、近战保持原版）。
            return null;
        }
    }

    /// <summary>
    /// 1.0.13：**发伤端归零**的概念（1.0.14 T5 起统一由 <see cref="SendZeroGuard"/> 承担，本段只留来历）。
    ///
    /// 为什么需要它：1.0.5 ~ 1.0.12 的免伤只在 HP 扣减点（<c>OnIncomingDamage</c>）改写 damage，
    /// 而主机侧的命中把数据包**发给受害机**，由受害机自己扣血 —— 主机上那个 HP 帧（ThreadStatic、
    /// 只活在一次同步调用栈里）永远消费不到远端那次扣血。于是"主机看到自己没掉血、客机照掉血"。
    /// 真正打包出站的数值是 <c>Dam_SyncedDamageBase.BulletDamage(float dam, …)</c> 的 <c>dam</c> 参数
    /// （同类型另有 <c>m_bulletDamagePacket</c> + <c>SendPacket()</c>/<c>SendLocally()</c>，且该方法没有
    /// 第二个伤害输入），因此**只有把 dam 归零**才能让远端收到 0。
    ///
    /// 1.0.14 T5 把它从"炮台专用"（1.0.13 的 `SentrySendGuard`）提升成"按已证明类别"，判据只剩
    /// <see cref="SendZeroGuard.ShouldZero"/> 一处 —— 旧的炮台专用副本已删除，避免两条规则漂移。
    /// </summary>
    /// <summary>
    /// 1.0.14：**受击反馈补偿**判定（纯逻辑、不引用游戏类型）。
    ///
    /// 为什么需要它：1.0.13 起的发伤端归零（把主机真正打包出站的 <c>dam</c> 压 0）让远端受害机的
    /// <c>ReceiveBulletDamage</c> 拿到 0，而该原生方法随后会用**同一个值**调用
    /// <c>Dam_PlayerDamageLocal.Hitreact(damage, …)</c>（interop 实测签名 5 参，首参即幅度）。
    /// 数据包只有一个 damage 字段（<c>pBulletDamageData.damage</c>），受害端**读不到原始幅度**，
    /// 于是"免伤生效"与"受击画面还在"在原版数据流里互斥。
    ///
    /// 本策略只解决一件事：本次命中已经由**本机**判定为免伤压制、且该分类的反馈开关开着、
    /// 且原生 Hitreact 拿到的幅度是 0 —— 这时把**该次 Hitreact 的视觉形参**换成一个有界正幅度。
    /// 三条硬约束：
    ///   1. <b>只在原始幅度 ≤ 0 时补</b>：原生已有真实幅度时绝不放大（不制造任何额外反馈）；
    ///   2. 幅度是<b>有界常量</b>（<see cref="FallbackVisualDamage"/>），不是伪造的 HP 伤害 ——
    ///      它只进 Hitreact 的视觉形参，不进 HP、不进数据包、不发 SNet；
    ///   3. 未武装（反馈开关关 / 分类不符 / 非本机受害者）⇒ 原样返回，行为与 1.0.13 完全一致。
    /// </summary>
    public static class HitFeedbackPolicy
    {
        /// <summary>
        /// 受害端读不到原始幅度时补的视觉幅度（有界常量，1.0.4 起的既有取值）。
        /// 只作 <c>Hitreact</c> 的视觉强度参数，不参与任何 HP / 网络写入。
        /// </summary>
        public const float FallbackVisualDamage = 25f;

        /// <summary>判定"这个原生幅度是不是等于没给"：≤ 该值视为 0（浮点容差）。</summary>
        public const float ZeroEpsilon = 0.0001f;

        /// <summary>
        /// 原生幅度是否是"玩家能看见的合法正数"：NaN / ∞ / 负数 / 0 一律不算。
        /// 只有它成立时，反馈 ON 才允许"原样放行"（审查 P1-1：合法正数原生 ON 原样）。
        /// </summary>
        public static bool IsVisible(float requested)
        {
            if (float.IsNaN(requested) || float.IsInfinity(requested)) return false;
            return requested > ZeroEpsilon;
        }

        /// <summary>补进来的幅度是否可用（有界正数；生产常量同样要过这道闸）。</summary>
        public static bool IsUsableAmplitude(float amplitude)
        {
            if (float.IsNaN(amplitude) || float.IsInfinity(amplitude)) return false;
            return amplitude > ZeroEpsilon && amplitude <= 1000f;
        }

        /// <summary>
        /// 交出最终要写回 <c>Hitreact</c> 的幅度。
        ///   * <see cref="FeedbackAction.Amplify"/> 且原生不可见 ⇒ 用有界幅度替换（绝不写回 NaN/∞/负）；
        ///   * 其余情况（Pass / 原生可见 / 幅度不可用）⇒ 原样返回，绝不放大真实反馈。
        /// </summary>
        public static float Resolve(FeedbackAction plan, float requested, float amplitude)
        {
            if (plan != FeedbackAction.Amplify) return requested;
            if (IsVisible(requested)) return requested;
            if (!IsUsableAmplitude(amplitude)) return requested;
            return amplitude;
        }

        /// <summary>该 action 是否要求**跳过这一次原生反馈调用**。</summary>
        public static bool SuppressNative(FeedbackAction plan) => plan == FeedbackAction.Suppress;
    }

    /// <summary>
    /// 1.0.14 T5：**发送端按已确认类别归零**（父级明确批准的 B 设计）。
    ///
    /// 与 1.0.13 的 `SentrySendGuard` 同一条安全约束，只是把"炮台"放宽成"**已确认的类别**"：
    ///   * 只有权威端（主机）做；客机在 limb 层压包，语义不变；
    ///   * 只有**该类别**的免伤开着才归零（枪械开/炮台关 ⇒ 只有枪械归零，反之亦然）；
    ///   * 类别必须已证明；`Unknown` 一律不归零（不冒充）；
    ///   * 敌人来源、非玩家组件、非"正向确认远端"的受害者、非正伤害 ⇒ 一律不动；
    ///   * 本机受害者（主机自己）保持原值：原生 SendLocally → ReceiveBulletDamage → OnIncomingDamage
    ///     按真实 original 结算反伤，压 0 会把反伤吃掉（1.0.13 S1 的真实回归）。
    /// </summary>
    public static class SendZeroGuard
    {
        public const string EvidenceGunSend = "authoritative-send:gun";
        public const string EvidenceSentrySend = "authoritative-send:sentry";

        public static string EvidenceFor(DamageCategory category)
        {
            if (category == DamageCategory.Sentry) return EvidenceSentrySend;
            if (category == DamageCategory.Gun) return EvidenceGunSend;
            return null;
        }

        public static bool ShouldZero(DamageCategory category, bool isMaster, bool categoryImmunityOn,
            bool sourceIsEnemy, bool victimIsPlayerComponent, bool victimIsConfirmedRemote, float damage)
        {
            if (!isMaster) return false;
            if (!categoryImmunityOn) return false;
            if (category == DamageCategory.Unknown) return false;
            if (sourceIsEnemy) return false;
            if (!victimIsPlayerComponent) return false;
            if (!victimIsConfirmedRemote) return false;
            return damage > 0f;
        }
    }

    public static class DamageResolver
    {
        public const string VerdictImmunityBlocked = "immunity-blocked";
        public const string VerdictImmunityBlockedSentry = "immunity-blocked:sentry";
        public const string VerdictReflectApplied = "reflect-applied";
        public const string VerdictReflectSkipDowned = "reflect-skip:downed-victim";
        /// <summary>自伤回路：反噬目标就是受击者本人（自家炮台打自己），跳过反噬与致死。</summary>
        public const string VerdictReflectSkipSelf = "reflect-skip:self-damage";
        public const string VerdictPassImmunityOff = "passthrough:immunity-off";
        public const string VerdictPassNotMaster = "skip:not-master";
        public const string VerdictPassNotPlayer = "passthrough:not-player";
        public const string VerdictPassZeroOriginal = "skip:zero-original";
        public const string VerdictPassNoDamageComp = "skip:no-damage-comp";

        /// <summary>客机在命中解析点压制数据包（本机无权威结算，只能在发包前压）。</summary>
        public const string VerdictLocalSuppressPacket = "immunity-blocked:local-packet";

        /// <summary>
        /// 客机在投递层收到"友方命中"时的判定标记。**注意**：客机上这一次的 HP 帧最终由
        /// <c>OnIncomingDamage</c> 消费，而它的 HP 写入被 <see cref="SNetwork.SNet.IsMaster"/> 门控
        /// ⇒ 本机不会因此少血；真实扣血发生在主机并把结果以 SetHealth 同步回来。
        /// 因此本标记只表示"投递层已判为友方且要求压制"，运行时还会追加
        /// <see cref="VerdictClientNoLocalAuthoritySuffix"/> 说明本机没有落血权限。
        /// </summary>
        public const string VerdictClientApplyBlocked = "immunity-blocked:client-apply";

        /// <summary>追加在客机 verdict 末尾：本机不是权威端，HP 落点不在这台机器上。</summary>
        public const string VerdictClientNoLocalAuthoritySuffix = ":no-local-hp-authority";

        /// <summary>客机自救开关关掉时的放行标记（客机不拦，等主机端压制）。</summary>
        public const string VerdictPassClientSelfOff = "skip:client-self-off";

        /// <summary>友伤倍率 ≤ 0 时的等效倍率（0 只保留给免伤开关）。</summary>
        public const float FallbackFriendlyFireMultiplier = 1f;

        /// <summary>把配置里的友伤倍率归一化：&lt;= 0 一律按 1.0（"关免伤但倍率 0"不再等于"打不出伤害"）。</summary>
        public static float EffectiveFriendlyFireMultiplier(float configured)
        {
            if (float.IsNaN(configured) || float.IsInfinity(configured)) return FallbackFriendlyFireMultiplier;
            return configured > 0f ? configured : FallbackFriendlyFireMultiplier;
        }

        /// <summary>该配置是否需要打一次"倍率按 1.0 处理"的告警（0 或负数、且不是 NaN）。</summary>
        public static bool NeedsMultiplierWarning(float configured)
        {
            if (float.IsNaN(configured)) return true;
            return configured <= 0f;
        }

        /// <summary>
        /// 反伤倍率归一：NaN/∞ → 0（无法反噬）；负数 → 0；其余原样。
        /// 与友伤倍率同法在决策层归一，避免 NaN 顺着 <c>reflected</c>/<c>newHealth</c> 污染 HP 结算。
        /// </summary>
        public static float EffectiveReflectMultiplier(float configured)
        {
            if (float.IsNaN(configured) || float.IsInfinity(configured)) return 0f;
            return configured > 0f ? configured : 0f;
        }

        /// <summary>反伤倍率是否需要告警（只有 NaN/∞ 是非法值；0/负数是有意义的"不反噬/按 0 处理"）。</summary>
        public static bool NeedsReflectMultiplierWarning(float configured)
        {
            return float.IsNaN(configured) || float.IsInfinity(configured);
        }

        public static DamageDecision Resolve(in DamageInput input)
        {
            // 1.0.14 T2：分类闸门。类别来自**可证明的证据**（同一次本地命中解析 / 原生 agent 类型），
            // 拿不到证据就是 Unknown —— 此时只受总闸约束（= 1.0.13 语义），
            // **绝不**把未知来源塞进某一类的开关里（那正是"炮台命中被按枪械配置处理"的来源）。
            // 1.0.14 T4：类别可证明 ⇒ 用该类别；不可证明 ⇒ 两类同设才生效（同设=旧体验），分歧保守放行。
            bool immunity = input.Immunity
                && (input.Category == DamageCategory.Sentry
                    ? input.SentryImmunity
                    : (input.Category == DamageCategory.Gun
                        ? input.GunImmunity
                        : (input.GunImmunity && input.SentryImmunity)));
            bool feedbackOn = input.Category == DamageCategory.Sentry
                ? input.SentryFeedback
                : (input.Category == DamageCategory.Gun
                    ? input.GunFeedback
                    : (input.GunFeedback == input.SentryFeedback ? input.GunFeedback : true));

            // 1) 两个开关都关 → 完全原版。
            if (!immunity && !input.Reflect)
                return Pass(PassReason.ImmunityAndReflectOff, VerdictPassImmunityOff);

            // 2) 投递层（ReceiveBulletDamage）：
            //    主机做完整结算；客机在这一层只能改**本地形参/本地反馈**：
            //    `OnIncomingDamage` 的 HP 写入被 `SNet.IsMaster` 门控，客机改写 damage 不会改变任何血量，
            //    真实扣血在主机发生、再用 `SendSetHealth` 同步下来。所以本分支在客机上不是"压住血"，
            //    只是"判定为友方并要求压制"，因此 verdict 会带 `:no-local-hp-authority` 后缀。
            //    反伤与倍率缩放属于主机策略，客机一概不参与。
            if (input.Point != DamagePoint.Limb && input.Point != DamagePoint.Hp && !input.IsMaster)
            {
                // 1.0.10：客机自救开关。关掉后客机一个字节都不改（受击反馈与语音保真），
                // 免疫完全依赖主机端压制（主机没装插件时则不生效，这是用户显式选择的取舍）。
                if (!input.ClientSelfSuppress)
                    return Pass(PassReason.NotMaster, VerdictPassClientSelfOff);

                if (immunity && input.AttackerIsPlayer)
                {
                    // 本机不是权威端：这次压制只改"形参/反馈"，HP 落点在主机（OnIncomingDamage 的写入被
                    // SNet.IsMaster 门控）。verdict 必须自证这一点，避免日志读成"本机已把血拦住了"。
                    string clientVerdict = (input.Sentry ? VerdictImmunityBlockedSentry : VerdictClientApplyBlocked)
                        + VerdictClientNoLocalAuthoritySuffix;
                    return Suppress(clientVerdict, feedbackOn, input);
                }

                return Pass(PassReason.NotMaster, VerdictPassNotMaster);
            }

            // 3) 来源必须是玩家或玩家的哨戒炮——敌人伤害零误伤。
            if (!input.AttackerIsPlayer)
                return Pass(PassReason.AttackerNotPlayer, VerdictPassNotPlayer);

            if (input.Point == DamagePoint.Hp)
                return Pass(PassReason.None, VerdictPassImmunityOff); // HP 点只负责落地，不重新决策

            if (input.Point == DamagePoint.Limb)
            {
                if (!immunity)
                    return Pass(PassReason.ImmunityOff, VerdictPassImmunityOff);

                // 1.0.8：客机在命中解析点没有本地权威结算（limb 组件跑在开枪者机器上，包发给主机，
                // 而主机可能没装插件）⇒ 只能在这里把数据包伤害压 0（= 1.0.4 的客机路径）。
                // 这里压的是**本机发包里的 dam**（对客机自己结算的命中真实有效）。
                // 注意：客机投递层的 "client-apply" 分支并不落血（HP 写入由 IsMaster 门控），
                // 两者方向不同 —— 一个是"改自己发出去的包"，一个是"判友方但本机无落血权限"。
                if (!input.IsMaster)
                {
                    // 1.0.10：自救开关关掉 → 数据包保持真实值（本机受击反馈照旧），拦截交给主机。
                    if (!input.ClientSelfSuppress)
                        return Pass(PassReason.NotMaster, VerdictPassClientSelfOff);

                    // 1.0.14：limb 在**开枪者**机器上，没有受击者的原生 Hitreact ⇒ 无论反馈开关如何都不武装反馈。
                    return SuppressPacket(input.Sentry ? VerdictImmunityBlockedSentry : VerdictLocalSuppressPacket);
                }

                // 主机：数据包保持真实值（受击语音/画面拿得到），只压制 HP。
                return Suppress(input.Sentry ? VerdictImmunityBlockedSentry : VerdictImmunityBlocked,
                    feedbackOn, input);
            }

            if (input.OriginalDamage <= 0f)
            {
                // 1.0.14 T2（审查 P1-1）：上游已经把这个包压成 0（发伤端归零 / 对端 limb 压包），
                // 但这**仍然是**"本机判定要免伤的友方命中"，反馈开关必须照样生效：
                //   * 反馈 ON  ⇒ 走 Suppress，把帧武装成 <see cref="FeedbackAction.Supplement"/>，
                //     由接收路径补一次可见反馈（原生拿到 0 时很可能根本不调 Hitreact，Prefix 补不了）；
                //   * 反馈 OFF ⇒ 走 Suppress + <see cref="FeedbackAction.Suppress"/>，保证这一次没有原生反馈。
                // HP 侧仍然是 0 × 0 = 0（不改变"本来就打不动"的事实）。
                if (input.Point == DamagePoint.Local && input.AttackerIsPlayer && immunity)
                    return Suppress(VerdictPassZeroOriginal, feedbackOn, input);

                return Pass(PassReason.ZeroOriginalDamage, VerdictPassZeroOriginal);
            }

            // 4) 免伤开：受击者 HP 归零（不管反伤开不开）；反伤仍只惩罚开枪者。
            //    压制本身不需要"能读到开枪者伤害"（哨戒炮来源可能读不到）；只有反噬才需要。
            if (immunity)
            {
                // 自伤回路（自家哨戒炮打中自己）同样跳过反噬：反噬目标就是受击者本人。
                bool canReflect = input.Reflect && input.AttackerDamageKnown
                    && !input.AttackerIsVictim && !(input.VictimKnown && input.VictimDowned);
                float reflected0, newHealth0;
                bool kill0;
                if (canReflect) ComputeReflect(input, out reflected0, out newHealth0, out kill0);
                else { reflected0 = 0f; newHealth0 = 0f; kill0 = false; }

                // 反噬量为 0（反伤倍率被归一成 0）时不得 SendSetHealth：那会把"读到的当前血量"
                // 原样写回网络，既无意义又可能覆盖更晚到达的真实血量。
                // 免伤仍然生效（受击者 HP 归零）；只是自伤时不反噬。
                string immunityVerdict = input.Sentry
                    ? VerdictImmunityBlockedSentry
                    : VerdictImmunityBlocked;
                // 只有当反伤本来是开的、却被自伤回路挡掉时，才标注自伤原因；
                // 反伤开关本身就是关的（canReflect 因 input.Reflect=false 而为 false）时不能误标。
                if (input.Reflect && input.AttackerIsVictim)
                    immunityVerdict = immunityVerdict + " " + VerdictReflectSkipSelf;

                return Suppress(
                    immunityVerdict,
                    feedbackOn, input,
                    canReflect && reflected0 > 0f, reflected0, newHealth0, kill0);
            }

            // 免伤关时，读不到开枪者伤害就无法结算反噬 —— 保守放行。
            if (!input.AttackerDamageKnown)
                return Pass(PassReason.NoDamageComponent, VerdictPassNoDamageComp);

            // 5) 免伤关（反伤开）：受击者按友伤倍率承伤；倍率 ≤ 0 按 1.0 处理。
            float multiplier = EffectiveFriendlyFireMultiplier(input.FriendlyFireMultiplier);
            float victimDamage = input.OriginalDamage * multiplier;

            // 1.0.4 修复点：命中前已经倒地的队友不再反噬开枪者 / 炮台放置者。
            // Prefix 读到的是"命中前"的状态，所以致倒的那一击仍按旧规则反伤；复活后自动恢复。
            if (input.VictimKnown && input.VictimDowned)
                return ReflectSkipDowned(multiplier, victimDamage);

            // 1.0.7 修复点：自伤回路（自家哨戒炮打中自己 / 自己打自己）不反噬——
            // 反噬目标与受击者是同一个人，反噬只会把自己打死，没有任何意义。
            if (input.AttackerIsVictim)
                return ReflectSkipSelf(multiplier, victimDamage);

            float reflected, newHealth;
            bool kill;
            ComputeReflect(input, out reflected, out newHealth, out kill);

            return new DamageDecision(
                DamageAction.Reflect,
                PassReason.None,
                multiplier,
                victimDamage,
                reflectAttacker: reflected > 0f,
                reflected: reflected,
                newAttackerHealth: newHealth,
                killAttacker: kill,
                feedback: FeedbackMode.OriginalPath,
                skipOriginal: false,
                verdict: VerdictReflectApplied,
                mode: "write");
        }

        private static DamageDecision Pass(PassReason reason, string verdict) =>
            new DamageDecision(DamageAction.PassThrough, reason, 1f, 0f, false, 0f, 0f, false,
                FeedbackMode.OriginalPath, false, verdict, "pass");

        /// <summary>
        /// 压制（HP 归零）+ 受击反馈计划。只有 <see cref="DamagePoint.Local"/>（本机玩家自己的伤害组件）
        /// 才有本机的原生 <c>Dam_PlayerDamageLocal.Hitreact</c>；远端玩家的组件（Base）与开枪端 limb 都没有，
        /// 因此按点位武装，绝不跨端承诺反馈。
        /// </summary>
        private static DamageDecision Suppress(string verdict, bool feedbackOn, in DamageInput input,
            bool reflect = false, float reflected = 0f, float newHealth = 0f, bool kill = false)
        {
            FeedbackAction plan;
            float amplitude;
            PlanFeedback(input, feedbackOn, out plan, out amplitude);
            return new DamageDecision(DamageAction.Suppress, PassReason.None, 0f, 0f,
                reflectAttacker: reflect, reflected: reflected, newAttackerHealth: newHealth, killAttacker: kill,
                feedback: FeedbackMode.OriginalPath, skipOriginal: false, verdict: verdict, mode: "zero",
                feedbackPlan: plan, feedbackAmplitude: amplitude);
        }

        /// <summary>
        /// 1.0.14 T2：这次免伤命中的受击反馈要做什么。
        ///
        /// 口径（审查 P1-1）：开关表达的是**保留 / 抑制**，不是"可选放大"。
        ///   * 非本机受害点（Base / Limb / Hp）⇒ <see cref="FeedbackAction.Pass"/>：那两端没有本机 Hitreact；
        ///   * 反馈关 ⇒ <see cref="FeedbackAction.Suppress"/>：该次原生反馈调用必须被跳过（HP 不受影响）；
        ///   * 反馈开 + 包内伤害 &gt; 0 ⇒ <see cref="FeedbackAction.Amplify"/>：原生会调 Hitreact，
        ///     只有它给出的幅度不可见（0/NaN/∞/负）时才归一成有界值；
        ///   * 反馈开 + 包内伤害 ≤ 0 ⇒ <see cref="FeedbackAction.Supplement"/>：原生多半不会调 Hitreact（或只拿到 0），
        ///     由接收路径补一次，并抑制随后可能的重复调用。
        /// </summary>
        private static void PlanFeedback(in DamageInput input, bool feedbackOn,
            out FeedbackAction plan, out float amplitude)
        {
            plan = FeedbackAction.Pass;
            amplitude = 0f;
            if (input.Point != DamagePoint.Local) return;

            if (!feedbackOn)
            {
                plan = FeedbackAction.Suppress;
                return;
            }

            plan = input.OriginalDamage > 0f ? FeedbackAction.Amplify : FeedbackAction.Supplement;
            amplitude = HitFeedbackPolicy.FallbackVisualDamage;
        }

        /// <summary>
        /// 客机专用：动作是压制<b>发包前</b>的数据包，且不武装 HP 帧（命中解析点没有本地权威结算）。
        /// 本机的投递/接收路径不受影响 —— 那条路径由本地 HP 钩子（OnIncomingDamage 前缀）单独压制。
        /// 注意：压制数据包后，本机受击语音/画面拿到的是 0 —— 客机上"有不掉血的反馈"做不到。
        /// 1.0.14：该点位不武装反馈（limb 在开枪者机器上，没有受击者的 Hitreact）。
        /// </summary>
        private static DamageDecision SuppressPacket(string verdict) =>
            new DamageDecision(DamageAction.SuppressPacket, PassReason.None, 0f, 0f, false, 0f, 0f, false,
                FeedbackMode.OriginalPath, false, verdict, "zero");

        /// <summary>反伤数值（免伤开/关两条路径共用）：反噬量、开枪者新血量、是否致死。</summary>
        private static void ComputeReflect(in DamageInput input, out float reflected, out float newHealth, out bool kill)
        {
            float healthMax = input.AttackerHealthMax;
            float floor = input.ReflectToDeath ? 0f : 0.001f;
            if (floor > healthMax) floor = healthMax; // Math.Clamp 要求 min <= max

            float reflectMultiplier = EffectiveReflectMultiplier(input.ReflectMultiplier);
            reflected = Clamp(input.OriginalDamage * reflectMultiplier, 0f, healthMax);
            newHealth = Clamp(input.AttackerHealth - reflected, floor, healthMax);

            // item 8：没有有效血量上限、或反噬量其实是 0 时，绝不能凭空 SendSetDead(true)。
            kill = input.ReflectToDeath && healthMax > 0f && reflected > 0f && newHealth == 0f;
        }

        private static DamageDecision ReflectSkipDowned(float multiplier, float victimDamage) =>
            new DamageDecision(DamageAction.ReflectSuppressed, PassReason.None, multiplier, victimDamage, false, 0f, 0f,
                false, FeedbackMode.OriginalPath, false, VerdictReflectSkipDowned, "write");

        /// <summary>自伤回路：受击者照常按倍率承伤，但不对（就是）自己的开枪者反噬。</summary>
        private static DamageDecision ReflectSkipSelf(float multiplier, float victimDamage) =>
            new DamageDecision(DamageAction.ReflectSuppressed, PassReason.None, multiplier, victimDamage, false, 0f, 0f,
                false, FeedbackMode.OriginalPath, false, VerdictReflectSkipSelf, "write");

        private static float Clamp(float value, float min, float max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
