using System;
using CellMenu;
using HarmonyLib;

namespace HawCore.SettingsUI;

/// <summary>HawPatches.PatchNamespace 的命名空间锚点；本类不带补丁，只负责让扫描限定在 HawCore.SettingsUI。</summary>
internal sealed class HawSettingsUiPatchAnchor
{
}

[HarmonyPatch(typeof(CM_PageSettings), nameof(CM_PageSettings.Setup), new[] { typeof(MainMenuGuiLayer) })]
internal static class SettingsPageSetupPatch
{
    private static void Postfix(CM_PageSettings __instance)
    {
        try { SettingsUiRuntime.Instance?.OnPageSetup(__instance); }
        catch (System.Exception) { }
    }
}

[HarmonyPatch(typeof(CM_PageSettings), nameof(CM_PageSettings.SetPageActive), new[] { typeof(bool) })]
internal static class SettingsPageActivePatch
{
    private static void Postfix(CM_PageSettings __instance, bool __0)
    {
        try { SettingsUiRuntime.Instance?.OnPageActive(__instance, __0); }
        catch (System.Exception) { }
    }
}

[HarmonyPatch(typeof(CM_PageBase), nameof(CM_PageBase.SetPageActive), new[] { typeof(bool) })]
internal static class SettingsPageBaseActivePatch
{
    private static void Postfix(CM_PageBase __instance, bool __0)
    {
        try
        {
            var settings = __instance == null ? null : __instance.TryCast<CM_PageSettings>();
            if (settings != null) SettingsUiRuntime.Instance?.OnPageActive(settings, __0);
        }
        catch (System.Exception) { }
    }
}

[HarmonyPatch(typeof(CM_PageSettings), nameof(CM_PageSettings.ShowSettingsWindow), new[] { typeof(CM_ScrollWindow) })]
internal static class SettingsWindowShownPatch
{
    private static void Postfix(CM_PageSettings __instance, CM_ScrollWindow __0)
    {
        try { SettingsUiRuntime.Instance?.OnShowSettingsWindow(__instance); }
        catch (System.Exception) { }
    }
}
[HarmonyPatch(typeof(CM_PageBase), nameof(CM_PageBase.UpdateButtonPress), new Type[0])]
internal static class SettingsUiNativePressPatch
{
    private static bool Prefix(CM_PageBase __instance)
    {
        try
        {
            var runtime = SettingsUiRuntime.Instance;
            if (runtime == null) return true;
            return runtime.FilterNativePress(__instance);
        }
        catch (System.Exception)
        {
            return true;   // 判定出错就不拦原生按压
        }
    }
}
/// <summary>
/// 原生 CM_PageBase.UpdateCursorPosition 调用期间隔离键盘/手柄方向系数 m_gamepadSens (+0xe4)：
/// 仅在设置页模态打开、实际可编辑文本或搜索框聚焦且实体左/右方向键按下/长按时生效；
/// 不改全局 Input、不锁鼠标、不碰真实鼠标使用的 m_mouseSens (+0xe0)，字段由 Finalizer 可靠还原。
/// </summary>
[HarmonyPatch(typeof(CM_PageBase), nameof(CM_PageBase.UpdateCursorPosition), new Type[0])]
internal static class SettingsUiCursorPositionGuardPatch
{
    [HarmonyPrefix]
    private static void Prefix(CM_PageBase __instance, out SettingsUiNativeCursorGuardState __state)
    {
        __state = default;
        try
        {
            var runtime = SettingsUiRuntime.Instance;
            if (runtime != null) runtime.BeginNativeCursorGuard(__instance, out __state);
        }
        catch (Exception) { __state = default; }
    }

    [HarmonyFinalizer]
    private static Exception? Finalizer(Exception __exception, CM_PageBase __instance,
        SettingsUiNativeCursorGuardState __state)
    {
        try
        {
            var runtime = SettingsUiRuntime.Instance;
            if (runtime != null) runtime.EndNativeCursorGuard(__instance, __state);
        }
        catch (Exception) { }
        return __exception;
    }
}
