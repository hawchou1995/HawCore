using System;
using CellMenu;
using HarmonyLib;
using UnityEngine;
using CustomLobbyCode.Core;

namespace CustomLobbyCode
{
    /// <summary>
    /// Tells the plugin's own copy button apart from every other CellMenu button, using only the game's pages.
    ///
    /// Both copy buttons are the game's existing <c>m_copyLobbyIdButton</c> objects:
    /// <c>CM_PageLoadout.Current.m_copyLobbyIdButton</c> (the page keeps a static <c>Current</c>) and
    /// <c>MainMenuGuiLayer.Current.PageSettings.m_copyLobbyIdButton</c> (no static on the page itself, so the
    /// instance is read from the menu layer that owns it, with the <c>Setup</c> postfix below as a fallback for
    /// the case where the layer property is not populated yet). Nothing is cloned, created or re-parented, and
    /// no <c>OnBtnPressCallback</c> is touched: another mod that rebinds the callback cannot change what this
    /// plugin identifies or what it writes.
    /// </summary>
    internal static class CopyButtonLocator
    {
        /// <summary>Last settings page the game set up; destroyed pages resolve to null on their own.</summary>
        private static CM_PageSettings _settingsPage;

        public static void RememberSettingsPage(CM_PageSettings page)
        {
            if (page != null) _settingsPage = page;
        }

        /// <summary>True only for the live copy-lobby-id button of the loadout or settings page.</summary>
        public static bool IsCopyButton(CM_Item pressed)
        {
            long target = Pointer(pressed);
            if (target == 0) return false;

            long loadoutButton = 0;
            try
            {
                CM_PageLoadout loadout = CM_PageLoadout.Current;
                if (loadout != null) loadoutButton = Pointer(loadout.m_copyLobbyIdButton);
            }
            catch (Exception) { }

            long settingsButton = 0;
            try
            {
                CM_PageSettings settings = LiveSettingsPage();
                if (settings != null) settingsButton = Pointer(settings.m_copyLobbyIdButton);
            }
            catch (Exception) { }

            return CopyButtonGate.IsCopyButton(target, loadoutButton, settingsButton, Clickable(pressed));
        }

        /// <summary>
        /// The button's own enabled state (<c>true</c>/<c>false</c>), or <c>null</c> when it cannot be read.
        /// A disabled CellMenu button has its click collider switched off — that is the state that decides whether
        /// the press is dispatchable at all (the game and other mods disable a <c>CM_Item</c> this way); the
        /// MonoBehaviour's own <c>enabled</c> flag is deliberately not used, it does not follow the button state.
        /// </summary>
        private static bool? Clickable(CM_Item item)
        {
            try
            {
                BoxCollider2D collider = item.m_collider;
                if (collider == null) return null;
                return collider.enabled;
            }
            catch (Exception) { return null; }
        }

        private static CM_PageSettings LiveSettingsPage()
        {
            // Fresh lookup first: a recreated settings page is picked up without any cached state.
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                if (layer != null && layer.PageSettings != null) return layer.PageSettings;
            }
            catch (Exception) { }
            return _settingsPage;
        }

        /// <summary>Drops the cached page (called when the plugin unloads so no stale object is kept).</summary>
        public static void Reset()
        {
            _settingsPage = null;
        }

        /// <summary>Native identity of an interop object; 0 for null, collected or unresolved objects.</summary>
        private static long Pointer(CM_Item item)
        {
            if (item == null) return 0;
            try
            {
                if (item.WasCollected) return 0;
                return item.Pointer.ToInt64();
            }
            catch (Exception) { return 0; }
        }
    }

    /// <summary>
    /// Whether the player is holding Shift at the instant the copy button is pressed.
    /// <para>Read once per press — never polled — and it only chooses which text this single press writes: the
    /// configured template, or the bare lobby code the game's own join button can read. If the input API is
    /// unavailable or throws, the answer is "not held", so an ordinary click behaves exactly as before.</para>
    /// </summary>
    internal static class ShiftCopyKey
    {
        public static bool IsHeld()
        {
            try
            {
                return Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            }
            catch (Exception) { return false; }
        }
    }

    /// <summary>
    /// Entry point of the feature: the press itself, not the button's callback.
    ///
    /// The click arrives from the game's own dispatch (<c>CM_PageBase.UpdateButtonPress</c> →
    /// <c>CM_Item.OnBtnPress</c>), so a prefix here runs before anything the button happens to be bound to.
    /// When the press belongs to the copy button and the plugin owns it, the native body is skipped, which means
    /// exactly one writer runs: this plugin. That holds even if vanilla code or another mod has replaced
    /// <c>OnBtnPressCallback</c> before or after this plugin loaded. Anything else (not the copy button, no lobby
    /// id, no usable template, clipboard write failure) returns true and the game behaves exactly as before.
    /// </summary>
    [HarmonyPatch(typeof(CM_Item), "OnBtnPress", new[] { typeof(iCellMenuInputHandler) })]
    internal static class CopyLobbyIdButtonPressPatch
    {
        // Runs before any other prefix on the same method so the decision cannot be pre-empted.
        [HarmonyPriority(Priority.First)]
        [HarmonyPrefix]
        private static bool Prefix(CM_Item __instance)
        {
            try
            {
                if (!CopyButtonLocator.IsCopyButton(__instance)) return true;
                CopyService service = Plugin.CopyService;
                if (service == null) return true;
                // Shift held: this one press writes the bare lobby code instead of the template, so the game's own
                // clipboard join button can use it. The modifier is read here, at the press — there is no polling.
                CopyAttempt attempt = ShiftCopyKey.IsHeld() ? service.ExecuteRawLobbyId() : service.Execute();
                return attempt == null || !attempt.Consumed;
            }
            catch (Exception)
            {
                // A press must never be swallowed by a plugin failure: fall back to the game's own behaviour.
                return true;
            }
        }
    }

    /// <summary>Keeps a handle on the settings page for the fallback lookup in <see cref="CopyButtonLocator"/>.</summary>
    [HarmonyPatch(typeof(CM_PageSettings), "Setup", new[] { typeof(MainMenuGuiLayer) })]
    internal static class SettingsPageSetupPatch
    {
        [HarmonyPostfix]
        private static void Postfix(CM_PageSettings __instance)
        {
            try { CopyButtonLocator.RememberSettingsPage(__instance); }
            catch (Exception) { }
        }
    }
}
