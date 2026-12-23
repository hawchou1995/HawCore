using System;
using BepInEx.Logging;
using CellMenu;
using HawCore;
using HarmonyLib;

namespace ClickFix
{
    /// <summary>
    /// 任务 15 注册器：ClickFix 默认开、可实时切换。ClickFix 自身没有子配置项，模块主开关
    /// （[HawCore] Enabled）即其开关；禁用时不安装任何补丁，重新启用时再安装。
    /// </summary>
    public sealed class ClickFixRegistrar : IHawModule
    {
        public void Register()
        {
            var module = HawSettings.Register(
                "ClickFix",
                "ClickFix 点击修复",
                "修复",
                "独立实现的菜单/跳过点击优化（参考 Flowaria-Click 思路，不复制其代码）：菜单确认与文字跳过分别支持原版/单击/短按，默认快速单击；世界长按交互保持原样。",
                defaultEnabled: true,
                restartRequired: false);

            var runtime = new ClickFixRuntime(module);
            runtime.Initialize();
            HawSettings.OnUnload(runtime.Dispose);
        }
    }

    internal sealed class ClickFixRuntime
    {
        private readonly HawModule _module;
        private readonly ManualLogSource _log;
        private bool _subscribed;

        internal ClickFixRuntime(HawModule module)
        {
            _module = module ?? throw new ArgumentNullException(nameof(module));
            _log = Logger.CreateLogSource("HawCore." + module.Id);
        }

        internal void Initialize()
        {
            Safe.ClickFixConfig.Bind(_module.Config);
            _module.EnabledChanged += Apply;
            _subscribed = true;
            Apply(_module.Enabled);
        }

        private void Apply(bool enabled)
        {
            if (enabled)
            {
                ClickFixIntegration.Install(_log);
            }
            else
            {
                ClickFixIntegration.Uninstall();
            }
        }

        internal void Dispose()
        {
            if (_subscribed)
            {
                _module.EnabledChanged -= Apply;
                _subscribed = false;
            }

            ClickFixIntegration.Uninstall();
        }
    }

    /// <summary>
    /// 入口适配（替代原独立入口 Flowaria-Click/EntryPoint.cs；原工程只读）。保留原入口行为：
    /// 先核对 eTimedButtonClickType 枚举顺序（不符则失败关闭、不装补丁），再只用本模块独立 Harmony
    /// 实例通过 HawPatches.PatchNamespace 补丁 ClickFix 命名空间（含 ClickFix.Patches），绝不 PatchAll。
    /// 卸载只撤销本模块补丁并清空跳过提示的缓存/一次性门。
    /// </summary>
    internal static class ClickFixIntegration
    {
        internal const string HarmonyId = "HawChow.HawCore.ClickFix";
        internal const string Version = "1.1.0";

        /// <summary>测试接缝：记录/替换命名空间补丁安装动作；生产值为 <see cref="HawPatches.PatchNamespace"/>。</summary>
        internal static Action<Harmony, Type> PatchInstaller = HawPatches.PatchNamespace;

        private static Harmony? _harmony;

        internal static bool Installed => _harmony != null;

        internal static bool Install(ManualLogSource log)
        {
            if (_harmony != null) return true;

            bool supported;
            try
            {
                supported = Safe.ClickFixPolicy.HasSupportedMenuClickModes(
                    (int)eTimedButtonClickType.Instant,
                    (int)eTimedButtonClickType.ShortHold,
                    (int)eTimedButtonClickType.MediumHold,
                    (int)eTimedButtonClickType.LongHold);
            }
            catch (Exception ex)
            {
                SafeError(log, "[ClickFix] 已跳过补丁：无法读取点击模式枚举: " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }

            if (!supported)
            {
                SafeError(log, "[ClickFix] 已跳过补丁：当前 GTFO 构建的点击模式枚举值与预期不符。");
                return false;
            }

            Harmony harmony;
            try
            {
                harmony = new Harmony(HarmonyId);
            }
            catch (Exception ex)
            {
                SafeError(log, "[ClickFix] Harmony 实例创建失败: " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }

            try
            {
                PatchInstaller(harmony, typeof(ClickFixRegistrar));
            }
            catch (Exception ex)
            {
                try { harmony.UnpatchSelf(); } catch { }
                SafeError(log, "[ClickFix] 应用补丁失败: " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }

            _harmony = harmony;
            SafeInfo(log, "[ClickFix] " + Version + " 已加载（HawCore 独立实现，参考 Flowaria-Click 思路但未复制其代码）：菜单确认="
                + Safe.ClickFixModeText.ToText(Safe.ClickFixConfig.CurrentMenuMode)
                + "，文字跳过=" + Safe.ClickFixModeText.ToText(Safe.ClickFixConfig.CurrentSkipMode)
                + "；世界长按交互保持不变。");
            return true;
        }

        internal static void Uninstall()
        {
            var harmony = _harmony;
            _harmony = null;
            if (harmony != null)
            {
                try { harmony.UnpatchSelf(); } catch { }
            }

            try { ClickFix.Patches.SkipTextPatch.Clear(); } catch { }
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
