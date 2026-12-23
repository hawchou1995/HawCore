using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using HawCore;

namespace RFFPlus
{
    /// <summary>
    /// HawCore 整合版 RFFPlus 入口适配（替代原独立 BepInPlugin 入口 <c>RFFPlus/Plugin.cs</c>，
    /// 原工程文件保持只读不改）。链接进来的生产源码（Patches/Diagnostics/Obs/DamageResolver）只依赖
    /// 本类保留的同名静态字段与方法：<c>Cfg_*</c>、<c>Logger</c>、<c>Reload</c>、<c>EnsureConfigFresh</c>。
    ///
    /// 与独立版的差异（均为整合契约要求）：
    ///   * 配置绑定到 HawModule.Config（全局 %USERPROFILE%/AppData/LocalLow/GTFO_HawCore/RFFPlus.cfg），
    ///     不再使用档位 BepInEx 配置；子设置节名/键名/默认值保持原样，仅「启用友伤反伤」默认值为 false
    ///     （任务 14：模块默认开、反伤默认关，友伤免疫与命中反馈独立保留默认开）。
    ///   * 不再创建 FileSystemWatcher / System.Threading.Timer，也不再在后台线程调用 Config.Reload()：
    ///     热重载由核心的 HawConfigPoller 在主线程统一执行（ConfigEntry 值原地更新，下一次决策即可读到）。
    ///     <c>Reload</c> 保持为 null，<see cref="Patches"/> 里的 Snapshot() 于是直接走 BuildSnapshot()，
    ///     与主线程的 Config.Reload() 不会并发（Unity 伤害决策与轮询都在主线程）。
    ///   * 补丁只通过 <see cref="HawPatches.PatchNamespace"/> 安装到 RFFPlus 命名空间，绝不 PatchAll；
    ///     Harmony 实例使用独立标识 <see cref="HarmonyId"/>，卸载只撤销本模块补丁。
    /// </summary>
    public static class Plugin
    {
        /// <summary>构建标识（沿用原生产值，只出现在加载行，不新增配置项）。</summary>
        internal const string BuildTag = "T6-FFM1";

        /// <summary>本模块独立 Harmony 标识；与 ClickFix 等其它模块互不干扰。</summary>
        internal const string HarmonyId = "HawChow.HawCore.RFFPlus";

        internal static ConfigEntry<bool> Cfg_IgnoreFriendlyBullets = null!;
        internal static ConfigEntry<bool> Cfg_IgnoreGunBullets = null!;
        internal static ConfigEntry<bool> Cfg_IgnoreSentryBullets = null!;
        internal static ConfigEntry<bool> Cfg_GunFeedback = null!;
        internal static ConfigEntry<bool> Cfg_SentryFeedback = null!;
        internal static ConfigEntry<bool> Cfg_ReflectEnabled = null!;
        internal static ConfigEntry<float> Cfg_FFMulti = null!;
        internal static ConfigEntry<float> Cfg_ReflectMulti = null!;
        internal static ConfigEntry<bool> Cfg_ReflectToDeath = null!;
        internal static ConfigEntry<bool> Cfg_Verbose = null!;
        internal static ConfigEntry<bool> Cfg_ClientSelfSuppress = null!;

        /// <summary>静态日志句柄（诊断与补丁类为静态，无法直接访问实例属性 Log）。</summary>
        internal static ManualLogSource? Logger;

        /// <summary>生产源码引用的热重载协调器；整合版恒为 null，见类注释（热重载归 HawConfigPoller）。</summary>
        internal static HotReloadCoordinator? Reload;

        /// <summary>测试接缝：记录/替换命名空间补丁安装动作；生产值为 <see cref="HawPatches.PatchNamespace"/>。</summary>
        internal static Action<Harmony, Type> PatchInstaller = HawPatches.PatchNamespace;

        private static Harmony? _harmony;
        private static float _warnedMultiplier = float.NaN;
        private static float? _warnedReflectInvalid;

        internal static bool Installed => _harmony != null;

        /// <summary>
        /// 绑定本模块的子设置（保留原节名、键名、描述与取值范围）。只绑定到 HawModule.Config，
        /// 禁用时也在注册阶段调用，保证配置仍可编辑；不创建 Harmony、不安装补丁。
        /// </summary>
        internal static void BindConfig(ConfigFile config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));

            // 1.0.14：旧键名「启用玩家子弹免伤」原样保留，语义为总闸：免伤 = 总闸 && 分类开关。
            Cfg_IgnoreFriendlyBullets = config.Bind("免伤模式 (任何端生效)", "启用玩家子弹免伤", true,
                "【总开关】玩家子弹免伤生效的总闸（兼容旧配置：关掉 = 枪械与炮台都不免伤）。实际是否免伤还要看下面两个分类开关。"
                + "免伤只在生命值扣减点压制，数据包与受击语音保持真实值；以主机结算为准（主机安装即对全队生效，客机只本地预演）。"
                + "来源/类别无法证明时（受害端只看得到放置者或空来源）：两类开关**相同**才按该值生效，**分歧则不免伤**（保守放行）；"
                + "而来源读成空（连\"友方\"都证明不了）时，这一枪会整段绕过本插件 —— 即使两类开关同设也一样。");

            Cfg_IgnoreGunBullets = config.Bind("免伤模式 (任何端生效)", "枪械子弹免伤", true,
                "枪械（队友和自己武器的子弹）是否免伤。生效条件 = 上面的总开关 也 开着。关掉它只让枪械恢复原版承伤，炮台仍按下面那一项。"
                + "类别由发送端/命中解析点证明；受害端只会把\"原生来源就是炮台单位\"认成炮台，其余一律按未证明处理（绝不猜成枪械）。");

            Cfg_IgnoreSentryBullets = config.Bind("免伤模式 (任何端生效)", "炮台子弹免伤", true,
                "哨戒炮（炮台）子弹是否免伤。生效条件 = 上面的总开关 也 开着。关掉它只让炮台恢复原版承伤，枪械仍按上面那一项。"
                + "主机是权威端：主机对**已确认远端**的玩家会把出站伤害按类别归零（日志标记为权威端归零），"
                + "本机受害、反伤与自伤仍走原生链路，不受这个归零影响。");

            Cfg_GunFeedback = config.Bind("免伤模式 (任何端生效)", "枪械友伤反馈", true,
                "免伤命中时是否**保留**枪械友伤的受击反馈：开 = 该次命中一定有一次可见反馈"
                + "（原生幅度可见就原样放行，被压成 0 就在受击端补一次纯表现调用，补的幅度是有界常量、不进血量也不进数据包）；"
                + "关 = **抑制**该次原生受击表现（不改血量、不改数据包、不发网络）。只作用一次，之后同一受害者与本次无关的反馈照常。"
                + "注意：默认开启是新行为 —— 旧版本被免伤的命中没有受击反馈，这里等于\"默认补一次\"。");

            Cfg_SentryFeedback = config.Bind("免伤模式 (任何端生效)", "炮台友伤反馈", true,
                "同上，但作用于**炮台**友伤。类别无法证明时（受害端只看得到放置者或空来源）：两类反馈开关**相同**才按该值生效，"
                + "**分歧则保留**（开启）—— 绝不凭猜测把原生表现掐掉或补出来；来源读成空时整段不动原生反馈。");

            // 任务 14：整合版默认关闭反伤（独立版默认开），其余反伤子设置原样保留。
            Cfg_ReflectEnabled = config.Bind("反伤模式 (主机生效)", "启用友伤反伤", false,
                "主机权威：友方子弹伤害先按友伤倍率缩放，再按反伤倍率反噬开枪者。");

            Cfg_FFMulti = config.Bind("反伤模式 (主机生效)", "友伤倍率", 1f,
                new ConfigDescription("被队友打到的实际承伤倍率（1 = 原版伤害）。0 或负数按 1 处理 —— 要“不掉血”请用「启用玩家子弹免伤」，不要用 0 当开关。", new AcceptableValueRange<float>(0f, 10f)));

            Cfg_ReflectMulti = config.Bind("反伤模式 (主机生效)", "反伤倍率", 1f,
                new ConfigDescription("按原始伤害值反噬开枪者的倍率", new AcceptableValueRange<float>(0f, 10f)));

            Cfg_ReflectToDeath = config.Bind("反伤模式 (主机生效)", "反伤致死", true,
                "反伤足以耗尽开枪者血量时，直接将其击杀");

            Cfg_Verbose = config.Bind("诊断 (排查用)", "输出诊断日志", false,
                "输出直通明细与逐帧细节。命中判决（非放行）、任何一次生命值改写与改写被拒始终输出，不受此开关影响。");

            Cfg_ClientSelfSuppress = config.Bind("免伤模式 (任何端生效)", "客户端自救压包", true,
                "客机是否在本机自己拦：开 = 客机在**本机自己结算并转发**的命中（自己开枪打出去的那一发）上，"
                + "把出站伤害压成 0（主机没装插件时这一段仍然有效）；"
                + "关 = 客机本机不再改写任何数值，免疫交给主机端压制（主机必须装本插件）。"
                + "边界：**主机结算**的命中（别人或你自己放的炮台在主机那边结算）客机改不了主机的血量，"
                + "本项对它无效——本机只改自己的入参/本地反馈，扣血与否由主机决定。"
                + "口径：\"关\"只保证**这台机器自己不再压包/压生命值**，不保证这一枪一定按原版伤害到达（上游发伤端归零 / 主机压制仍可能已经把这次命中压成 0），"
                + "也不保证受击画面与语音回到原版 —— 那两件事由发方权威和上游是否拦截决定，本项不承诺。");

            // 热重载由核心 HawConfigPoller 在主线程驱动（Config.Reload 原地更新这些 ConfigEntry）。
            Reload = null;
        }

        /// <summary>每次伤害决策前的探针：整合版热重载归核心轮询，协调器为空时直接返回。</summary>
        internal static void EnsureConfigFresh()
        {
            var coordinator = Reload;
            if (coordinator == null) return;
            try { coordinator.BeforeDecision(); }
            catch (Exception error) { Diag.Fault("reload-probe", error); }
        }

        /// <summary>完整生效值（成功日志与加载日志共用）。</summary>
        internal static string DescribeEffectiveValues()
        {
            try
            {
                float ff = Cfg_FFMulti.Value;
                float effective = DamageResolver.EffectiveFriendlyFireMultiplier(ff);
                string ffText = effective.ToString("0.###");
                if (DamageResolver.NeedsMultiplierWarning(ff)) ffText += "(配置 " + ff.ToString("0.###") + " → 按 1 处理)";
                return "免伤=" + Cfg_IgnoreFriendlyBullets.Value
                    + " 枪械免伤=" + Flag(Cfg_IgnoreGunBullets)
                    + " 炮台免伤=" + Flag(Cfg_IgnoreSentryBullets)
                    + " 枪械反馈=" + Flag(Cfg_GunFeedback)
                    + " 炮台反馈=" + Flag(Cfg_SentryFeedback)
                    + " 反伤=" + Cfg_ReflectEnabled.Value
                    + " 友伤倍率=" + ffText
                    + " 反伤倍率=" + Cfg_ReflectMulti.Value.ToString("0.###")
                    + " 反伤致死=" + Cfg_ReflectToDeath.Value
                    + " 客机自救=" + Cfg_ClientSelfSuppress.Value
                    + " 诊断=" + Cfg_Verbose.Value;
            }
            catch (Exception error)
            {
                return "describe-failed:" + error.GetType().Name;
            }
        }

        private static string Flag(ConfigEntry<bool>? entry)
        {
            try { return entry == null ? "?" : entry.Value.ToString(); }
            catch { return "?"; }
        }

        /// <summary>倍率非法值告警（友伤倍率 ≤0 按 1；反伤倍率 NaN/∞ 按 0）。同一值只告警一次，换值重新告警。</summary>
        internal static void WarnMultiplierIfNeeded()
        {
            try
            {
                float ff = Cfg_FFMulti.Value;
                if (DamageResolver.NeedsMultiplierWarning(ff)
                    && (float.IsNaN(_warnedMultiplier) || Math.Abs(_warnedMultiplier - ff) >= 0.0001f))
                {
                    _warnedMultiplier = ff;
                    string line = "[RFFPlus] 友伤倍率配置为 " + ff.ToString("0.###")
                        + "，按 1.0 处理（否则“关免伤”会等于打不出伤害）。要关闭友伤请用「启用玩家子弹免伤」开关。";
                    try { Logger?.LogWarning(line); } catch { }
                    Diag.Reload("multiplier", 0, true, "ff-multiplier-normalized", DescribeEffectiveValues());
                }
                else if (!DamageResolver.NeedsMultiplierWarning(ff))
                {
                    _warnedMultiplier = ff;
                }

                float rm = Cfg_ReflectMulti.Value;
                bool alreadyWarned = _warnedReflectInvalid.HasValue && SameWarnedValue(_warnedReflectInvalid.Value, rm);
                if (DamageResolver.NeedsReflectMultiplierWarning(rm) && !alreadyWarned)
                {
                    _warnedReflectInvalid = rm;
                    try
                    {
                        Logger?.LogWarning("[RFFPlus] 反伤倍率配置为非法值（" + rm.ToString("0.###")
                            + "，非数值或无穷大），按 0 处理：不会再反噬开枪者。");
                    }
                    catch { }
                    Diag.Reload("multiplier", 0, true, "reflect-multiplier-normalized", DescribeEffectiveValues());
                }
            }
            catch { }
        }

        private static bool SameWarnedValue(float a, float b)
        {
            bool aNaN = float.IsNaN(a);
            bool bNaN = float.IsNaN(b);
            if (aNaN || bNaN) return aNaN && bNaN;
            return a.Equals(b);
        }

        /// <summary>
        /// 启用本模块：记录日志句柄、检查倍率告警、用独立 Harmony 实例只补丁 RFFPlus 命名空间。
        /// 幂等；失败时撤销已装补丁并返回 false（异常不向模块注册流程外抛）。
        /// </summary>
        internal static bool Install(ConfigFile config, ManualLogSource log)
        {
            if (_harmony != null) return true;
            Logger = log;
            try { WarnMultiplierIfNeeded(); } catch { }

            Harmony harmony;
            try
            {
                harmony = new Harmony(HarmonyId);
            }
            catch (Exception ex)
            {
                SafeError(log, "[RFFPlus] Harmony 实例创建失败: " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }

            try
            {
                PatchInstaller(harmony, typeof(Plugin));
            }
            catch (Exception ex)
            {
                try { harmony.UnpatchSelf(); } catch { }
                SafeError(log, "[RFFPlus] 补丁安装失败: " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }

            _harmony = harmony;
            SafeInfo(log, "[RFFPlus] 加载完成 v1.0.14 build=" + BuildTag + "：" + DescribeEffectiveValues());
            return true;
        }

        /// <summary>停用本模块：只撤销本模块 Harmony 实例的补丁并清空运行期静态句柄；配置绑定保留。</summary>
        internal static void Uninstall()
        {
            var harmony = _harmony;
            _harmony = null;
            Logger = null;
            if (harmony != null)
            {
                try { harmony.UnpatchSelf(); } catch { }
            }
            try { ReflectPatches.ResetSentryBurstWindow(); } catch { }
        }

        private static void SafeInfo(ManualLogSource? log, string line)
        {
            try { log?.LogInfo(line); } catch { }
        }

        private static void SafeError(ManualLogSource? log, string line)
        {
            try { log?.LogError(line); } catch { }
        }
    }
}
