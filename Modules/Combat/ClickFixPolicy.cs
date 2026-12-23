using System;
using System.Collections.Generic;
using BepInEx.Configuration;

namespace ClickFix
{
    internal enum ClickTarget
    {
        CellMenuTimedButton,
        WorldTimedInteraction,
        Other
    }

    internal readonly struct TimedButtonSettings
    {
        internal TimedButtonSettings(int clickType, float holdDuration)
        {
            ClickType = clickType;
            HoldDuration = holdDuration;
        }

        internal int ClickType { get; }

        internal float HoldDuration { get; }
    }

    /// <summary>
    /// 兼容旧测试与旧调用面的策略 API；实际规则由 ClickFix.Safe.ClickFixPolicy 提供，
    /// 默认等价于“单击”模式（不依赖上游源码）。
    /// </summary>
    internal static class ClickPolicy
    {
        internal const int Instant = 0;
        internal const int ShortHold = 1;
        internal const int MediumHold = 2;
        internal const int LongHold = 3;
        internal const float ImmediateSkipSeconds = 0.001f;

        internal static bool HasSupportedMenuClickModes(int instant, int shortHold, int mediumHold, int longHold)
        {
            return Safe.ClickFixPolicy.HasSupportedMenuClickModes(instant, shortHold, mediumHold, longHold);
        }

        internal static TimedButtonSettings ApplyTimedButtonSettings(
            int currentClickType,
            float currentHoldDuration,
            ClickTarget target)
        {
            return Safe.ClickFixPolicy.ApplyTimedButtonSettings(
                currentClickType,
                currentHoldDuration,
                target,
                Safe.ClickFixMenuMode.SingleClick);
        }

        internal static float ApplySkipHoldDuration(float currentDuration)
        {
            return Safe.ClickFixPolicy.ApplySkipHoldDuration(
                currentDuration,
                Safe.ClickFixSkipMode.SingleClick);
        }
    }

    internal sealed class SkipOnceGate
    {
        private readonly object _sync = new object();
        private readonly HashSet<IntPtr> _completed = new HashSet<IntPtr>();

        internal bool HasCompleted(IntPtr instance)
        {
            lock (_sync)
            {
                return _completed.Contains(instance);
            }
        }

        internal bool TryInvoke(IntPtr instance, Action callback)
        {
            if (instance == IntPtr.Zero || callback == null)
            {
                return false;
            }

            lock (_sync)
            {
                if (!_completed.Add(instance))
                {
                    return false;
                }
            }

            callback();
            return true;
        }

        internal void Reset(IntPtr instance)
        {
            if (instance == IntPtr.Zero)
            {
                return;
            }

            lock (_sync)
            {
                _completed.Remove(instance);
            }
        }

        internal void Clear()
        {
            lock (_sync)
            {
                _completed.Clear();
            }
        }
    }
}

namespace ClickFix.Safe
{
    internal enum ClickFixMenuMode
    {
        Original,
        SingleClick,
        ShortHold
    }

    internal enum ClickFixSkipMode
    {
        Original,
        SingleClick,
        ShortHold
    }

    internal static class ClickFixModeText
    {
        internal const string OriginalText = "原版";
        internal const string SingleClickText = "单击";
        internal const string ShortHoldText = "短按";

        internal static string ToText(ClickFixMenuMode mode)
        {
            switch (mode)
            {
                case ClickFixMenuMode.Original:
                    return OriginalText;
                case ClickFixMenuMode.ShortHold:
                    return ShortHoldText;
                default:
                    return SingleClickText;
            }
        }

        internal static string ToText(ClickFixSkipMode mode)
        {
            switch (mode)
            {
                case ClickFixSkipMode.Original:
                    return OriginalText;
                case ClickFixSkipMode.ShortHold:
                    return ShortHoldText;
                default:
                    return SingleClickText;
            }
        }

        internal static ClickFixMenuMode ParseMenu(string? value)
        {
            switch ((value ?? string.Empty).Trim())
            {
                case OriginalText:
                    return ClickFixMenuMode.Original;
                case ShortHoldText:
                    return ClickFixMenuMode.ShortHold;
                case SingleClickText:
                default:
                    return ClickFixMenuMode.SingleClick;
            }
        }

        internal static ClickFixSkipMode ParseSkip(string? value)
        {
            switch ((value ?? string.Empty).Trim())
            {
                case OriginalText:
                    return ClickFixSkipMode.Original;
                case ShortHoldText:
                    return ClickFixSkipMode.ShortHold;
                case SingleClickText:
                default:
                    return ClickFixSkipMode.SingleClick;
            }
        }
    }

    internal static class ClickFixConfig
    {
        internal const string Section = "点击修复";
        internal const string MenuModeKey = "菜单确认模式";
        internal const string SkipModeKey = "文字跳过模式";

        internal static ConfigEntry<string>? MenuModeEntry { get; private set; }
        internal static ConfigEntry<string>? SkipModeEntry { get; private set; }

        internal static void Bind(ConfigFile config)
        {
            if (config == null)
            {
                throw new ArgumentNullException(nameof(config));
            }

            MenuModeEntry = config.Bind(
                Section,
                MenuModeKey,
                ClickFixModeText.SingleClickText,
                "主菜单定时按钮（CM_TimedButton）的操作方式：" + ClickFixModeText.OriginalText
                + " = 保持游戏原版；" + ClickFixModeText.SingleClickText
                + " = 单击立即确认（默认，保留快速单击体验）；" + ClickFixModeText.ShortHoldText
                + " = 改为很短但非零的短按，避免误触与双击误触发。只影响菜单按钮，不改变世界长按交互。");

            SkipModeEntry = config.Bind(
                Section,
                SkipModeKey,
                ClickFixModeText.SingleClickText,
                "文字跳过提示（PUI_SkipText）的操作方式：" + ClickFixModeText.OriginalText
                + " = 保持游戏原版；" + ClickFixModeText.SingleClickText
                + " = 缩短为极短阈值（默认，一次提示仅回调一次）；" + ClickFixModeText.ShortHoldText
                + " = 缩短为较短的非零阈值。修改后即时生效，无需重启。");
        }

        internal static ClickFixMenuMode CurrentMenuMode => ClickFixModeText.ParseMenu(MenuModeEntry?.Value);
        internal static ClickFixSkipMode CurrentSkipMode => ClickFixModeText.ParseSkip(SkipModeEntry?.Value);
    }

    internal static class ClickFixPolicy
    {
        internal const int Instant = 0;
        internal const int ShortHold = 1;
        internal const int MediumHold = 2;
        internal const int LongHold = 3;
        internal const float ImmediateSkipSeconds = 0.001f;
        internal const float ShortHoldMenuSeconds = 0.2f;
        internal const float ShortHoldSkipSeconds = 0.2f;

        internal static ClickFixMenuMode CurrentMenuMode => ClickFixConfig.CurrentMenuMode;
        internal static ClickFixSkipMode CurrentSkipMode => ClickFixConfig.CurrentSkipMode;

        internal static bool HasSupportedMenuClickModes(int instant, int shortHold, int mediumHold, int longHold)
        {
            return instant == Instant && shortHold == ShortHold && mediumHold == MediumHold && longHold == LongHold;
        }

        internal static TimedButtonSettings ApplyTimedButtonSettings(
            int currentClickType,
            float currentHoldDuration,
            ClickTarget target,
            ClickFixMenuMode mode)
        {
            if (target != ClickTarget.CellMenuTimedButton || mode == ClickFixMenuMode.Original)
            {
                return new TimedButtonSettings(currentClickType, currentHoldDuration);
            }

            if (currentClickType < Instant || currentClickType > LongHold)
            {
                return new TimedButtonSettings(currentClickType, currentHoldDuration);
            }

            if (mode == ClickFixMenuMode.ShortHold)
            {
                return new TimedButtonSettings(ShortHold, ShortHoldMenuSeconds);
            }

            if (mode == ClickFixMenuMode.SingleClick)
            {
                return new TimedButtonSettings(Instant, 0f);
            }

            return new TimedButtonSettings(currentClickType, currentHoldDuration);
        }

        internal static float ApplySkipHoldDuration(float currentDuration, ClickFixSkipMode mode)
        {
            if (mode == ClickFixSkipMode.Original)
            {
                return currentDuration;
            }

            float cap = mode == ClickFixSkipMode.ShortHold ? ShortHoldSkipSeconds : ImmediateSkipSeconds;
            if (!float.IsFinite(currentDuration) || currentDuration <= 0f)
            {
                return cap;
            }

            return Math.Min(currentDuration, cap);
        }
    }
}
