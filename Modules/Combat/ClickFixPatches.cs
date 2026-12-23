using System;
using System.Collections.Generic;
using CellMenu;
using ClickFix.Safe;
using HarmonyLib;
using UnityEngine;

namespace ClickFix.Patches;

// 临时覆盖状态通过 Harmony __state 在同一次调用内传递，postfix/finalizer 立即还原原始字段。
// 控件被复用时不会残留任何注入；关闭模块或切回“原版”也不会留下修改。
internal struct TimedButtonOverrideState
{
    internal bool Changed;
    internal eTimedButtonClickType OriginalClickType;
    internal float OriginalHoldDuration;
}

internal struct SkipTextOverrideState
{
    internal bool Changed;
    internal float OriginalHoldDuration;
}

internal static class TimedButtonPolicyBridge
{
    internal static void Apply(CM_TimedButton? instance, out TimedButtonOverrideState state)
    {
        state = default;
        if (object.ReferenceEquals(instance, null))
        {
            return;
        }

        ClickFixMenuMode mode = ClickFixPolicy.CurrentMenuMode;
        if (mode == ClickFixMenuMode.Original)
        {
            return;
        }

        int currentType = (int)instance.m_clickType;
        float currentDuration = instance.m_holdButtonDuration;
        TimedButtonSettings settings = ClickFixPolicy.ApplyTimedButtonSettings(
            currentType,
            currentDuration,
            ClickTarget.CellMenuTimedButton,
            mode);
        if (settings.ClickType == currentType && settings.HoldDuration == currentDuration)
        {
            return;
        }

        state.Changed = true;
        state.OriginalClickType = instance.m_clickType;
        state.OriginalHoldDuration = currentDuration;
        instance.m_clickType = (eTimedButtonClickType)settings.ClickType;
        instance.m_holdButtonDuration = settings.HoldDuration;
    }

    internal static void Restore(CM_TimedButton? instance, TimedButtonOverrideState state)
    {
        if (!state.Changed || object.ReferenceEquals(instance, null))
        {
            return;
        }

        instance.m_clickType = state.OriginalClickType;
        instance.m_holdButtonDuration = state.OriginalHoldDuration;
    }
}

[HarmonyPatch(typeof(CM_TimedButton), nameof(CM_TimedButton.SetupCMItem), new Type[] { })]
internal static class TimedButtonSetupPatch
{
    [HarmonyPrefix]
    private static void Prefix(CM_TimedButton __instance, out TimedButtonOverrideState __state)
    {
        TimedButtonPolicyBridge.Apply(__instance, out __state);
    }

    [HarmonyPostfix]
    private static void Postfix(CM_TimedButton __instance, TimedButtonOverrideState __state)
    {
        TimedButtonPolicyBridge.Restore(__instance, __state);
    }

    [HarmonyFinalizer]
    private static Exception? Finalizer(Exception __exception, CM_TimedButton __instance, TimedButtonOverrideState __state)
    {
        TimedButtonPolicyBridge.Restore(__instance, __state);
        return __exception;
    }
}

[HarmonyPatch(typeof(CM_TimedButton), nameof(CM_TimedButton.OnBtnPress), new Type[] { typeof(iCellMenuInputHandler) })]
internal static class TimedButtonPressPatch
{
    [HarmonyPrefix]
    private static void Prefix(CM_TimedButton __instance, out TimedButtonOverrideState __state)
    {
        TimedButtonPolicyBridge.Apply(__instance, out __state);
    }

    [HarmonyPostfix]
    private static void Postfix(CM_TimedButton __instance, TimedButtonOverrideState __state)
    {
        TimedButtonPolicyBridge.Restore(__instance, __state);
    }

    [HarmonyFinalizer]
    private static Exception? Finalizer(Exception __exception, CM_TimedButton __instance, TimedButtonOverrideState __state)
    {
        TimedButtonPolicyBridge.Restore(__instance, __state);
        return __exception;
    }
}

[HarmonyPatch(typeof(PUI_SkipText), nameof(PUI_SkipText.Setup), new Type[] { typeof(Transform) })]
internal static class SkipTextSetupPatch
{
    [HarmonyPrefix]
    private static void Prefix(PUI_SkipText __instance)
    {
        SkipTextPatch.Reset(__instance);
    }

    [HarmonyPostfix]
    private static void Postfix(PUI_SkipText __instance)
    {
        SkipTextPatch.Reset(__instance);
    }
}

[HarmonyPatch(typeof(PUI_SkipText), nameof(PUI_SkipText.UpdateSkipTimer), new Type[] { typeof(Il2CppSystem.Action) })]
internal static class SkipTextPatch
{
    private sealed class CallbackCache
    {
        internal CallbackCache(IntPtr sourcePointer, Il2CppSystem.Action wrapped, ClickFixSkipMode mode)
        {
            SourcePointer = sourcePointer;
            Wrapped = wrapped;
            Mode = mode;
        }

        internal IntPtr SourcePointer { get; }
        internal Il2CppSystem.Action Wrapped { get; }
        internal ClickFixSkipMode Mode { get; }
    }

    private static readonly object Sync = new object();
    private static readonly Dictionary<IntPtr, CallbackCache> Callbacks = new Dictionary<IntPtr, CallbackCache>();
    private static readonly SkipOnceGate Gate = new SkipOnceGate();

    [HarmonyPrefix]
    private static void Prefix(
        PUI_SkipText __instance,
        ref Il2CppSystem.Action onSkip,
        out SkipTextOverrideState __state)
    {
        __state = default;
        if (object.ReferenceEquals(__instance, null))
        {
            return;
        }

        ClickFixSkipMode mode = ClickFixPolicy.CurrentSkipMode;
        if (mode == ClickFixSkipMode.Original)
        {
            // 切回原版时清掉本实例的包装委托与一次性门，之后重新切回单击可再次触发。
            Reset(__instance);
            return;
        }

        float currentDuration = __instance.m_holdDuration;
        float applied = ClickFixPolicy.ApplySkipHoldDuration(currentDuration, mode);
        if (applied != currentDuration)
        {
            __state.Changed = true;
            __state.OriginalHoldDuration = currentDuration;
            __instance.m_holdDuration = applied;
        }

        if (onSkip == null)
        {
            return;
        }

        IntPtr instancePointer = __instance.Pointer;
        if (instancePointer == IntPtr.Zero)
        {
            return;
        }

        IntPtr sourcePointer = onSkip.Pointer;
        if (sourcePointer == IntPtr.Zero)
        {
            return;
        }

        // Keep the wrapped delegate attached: native UpdateSkipTimer still reads/calls the
        // argument after the one-shot callback has fired; SkipOnceGate suppresses repeats.
        lock (Sync)
        {
            if (!Callbacks.TryGetValue(instancePointer, out CallbackCache? cached)
                || !ShouldReuseCache(cached, sourcePointer, mode))
            {
                Gate.Reset(instancePointer);
                Il2CppSystem.Action original = onSkip;
                Action oneShot = () => Gate.TryInvoke(instancePointer, original.Invoke);
                Il2CppSystem.Action wrapped = (Action)oneShot;
                cached = new CallbackCache(sourcePointer, wrapped, mode);
                Callbacks[instancePointer] = cached;
            }

            onSkip = cached!.Wrapped;
        }
    }

    // 缓存命中条件：同一调用源且同一模式；模式热切必须重新武装一次性门。
    private static bool ShouldReuseCache(CallbackCache? cached, IntPtr sourcePointer, ClickFixSkipMode mode)
    {
        return cached != null && cached.SourcePointer == sourcePointer && cached.Mode == mode;
    }

    [HarmonyPostfix]
    private static void Postfix(PUI_SkipText __instance, SkipTextOverrideState __state)
    {
        Restore(__instance, __state);
    }

    [HarmonyFinalizer]
    private static Exception? Finalizer(
        Exception __exception,
        PUI_SkipText __instance,
        SkipTextOverrideState __state)
    {
        Restore(__instance, __state);
        return __exception;
    }

    private static void Restore(PUI_SkipText? instance, SkipTextOverrideState state)
    {
        if (!state.Changed || object.ReferenceEquals(instance, null))
        {
            return;
        }

        instance.m_holdDuration = state.OriginalHoldDuration;
    }

    internal static void Reset(PUI_SkipText? instance)
    {
        if (object.ReferenceEquals(instance, null))
        {
            return;
        }

        IntPtr pointer = instance.Pointer;
        Gate.Reset(pointer);
        lock (Sync)
        {
            Callbacks.Remove(pointer);
        }
    }

    internal static void Clear()
    {
        Gate.Clear();
        lock (Sync)
        {
            Callbacks.Clear();
        }
    }
}
