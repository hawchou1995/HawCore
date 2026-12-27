using System;
using CellMenu;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;
using UnityEngine.Events;

namespace HawCore.SettingsUI;

/// <summary>
/// 在 GTFO 原生设置页左侧栏追加一个可点击的「模组设置」入口（CM_PageSettings.m_subMenuButtonPrefab）。
/// 入口完全沿用原生 CellMenu 控件与命中表；模态 IMGUI 面板打开期间不修改系统光标、不改写 m_allItems、
/// 不隐藏原生 m_cursor —— 只记录面板状态，由模态面板用自己的指针采样（SettingsUiPointer）与原生
/// UpdateButtonPress 前缀的按压归属协作拦截，避免强改 Cursor 锁定破坏原生更新。
/// 页面失活或模块卸载时释放全部自有对象。
/// </summary>
internal static class SettingsUiEntry
{
    private const float Step = 80f;
    private const string EntryObjectName = "HawCore.ModSettingsEntry";

    private static CM_PageSettings? observed;
    private static CM_PageSettings? page;
    private static CM_Item? button;
    private static Il2CppSystem.Action<int>? press;
    private static Action<CM_PageSettings>? open;
    private static float reservedOffset = float.NaN;
    private static double nextAttemptAt;
    private static double nextCursorCheckAt;
    private static bool nativeBlocked;

    internal static CM_PageSettings? Page => page;
    internal static bool HasButton => button != null && !button.WasCollected;
    internal static bool NativeBlocked => nativeBlocked;

    internal static void Observe(CM_PageSettings? settingsPage)
    {
        if (settingsPage == null || settingsPage.WasCollected) return;
        if (observed == null || observed.WasCollected || observed.Pointer != settingsPage.Pointer)
        {
            observed = settingsPage;
            nextAttemptAt = 0;
        }
    }

    internal static void OnPageActive(CM_PageSettings? settingsPage, bool active)
    {
        if (settingsPage == null || settingsPage.WasCollected) return;
        if (!active)
        {
            if (page != null && !page.WasCollected && page.Pointer == settingsPage.Pointer)
            {
                ReleaseBlock();
            }
            return;
        }

        observed = settingsPage;
        nextAttemptAt = 0;
        if (page != null && !page.WasCollected && page.Pointer == settingsPage.Pointer && button != null && !button.WasCollected)
        {
            if (!nativeBlocked) RegisterCursor(settingsPage);
        }
    }

    internal static void EnsureAttached(Action<CM_PageSettings> onOpen)
    {
        open = onOpen;
        var current = observed;
        if (current == null || current.WasCollected)
        {
            Detach();
            return;
        }

        if (!current.m_isActive || !current.gameObject.activeInHierarchy) return;

        if (page != null && !page.WasCollected && page.Pointer != current.Pointer)
        {
            Detach();
        }

        if (page != null && !page.WasCollected && page.Pointer == current.Pointer &&
            button != null && !button.WasCollected)
        {
            try
            {
                if (current.m_movingContentHolder != null && button.transform.IsChildOf(current.m_movingContentHolder))
                {
                    if (!button.gameObject.activeSelf) button.gameObject.SetActive(true);
                    // The native page activation path registers immediately. Periodic fallback
                    // verifies native list rebuilds without walking m_allItems on every frame.
                    if (!nativeBlocked && Time.unscaledTime >= nextCursorCheckAt)
                    {
                        RegisterCursor(current);
                        nextCursorCheckAt = Time.unscaledTime + 0.25;
                    }
                    return;
                }
            }
            catch (Exception) { }
            Detach();
        }

        double now = Time.unscaledTime;
        if (now < nextAttemptAt) return;
        try
        {
            Attach(current);
            nextAttemptAt = 0;
        }
        catch (Exception)
        {
            Detach();
            nextAttemptAt = now + 1.0; // 侧栏尚未构建完成时退避重试
        }
    }

    private static void Attach(CM_PageSettings current)
    {
        var gui = current.m_guiLayer;
        var holder = current.m_movingContentHolder;
        if (gui == null || current.m_subMenuButtonPrefab == null || holder == null)
        {
            throw new InvalidOperationException("settings sidebar is not ready");
        }

        // Native settings-page recreation can orphan the previous clone. Remove only our own
        // exact named child before allocating a new one; no third-party buttons are touched.
        foreach (var orphan in holder.GetComponentsInChildren<CM_Item>(true))
        {
            if (orphan == null || orphan.gameObject.name != EntryObjectName) continue;
            orphan.gameObject.SetActive(false);
            orphan.OnBtnPressCallback = null;
            orphan.OnBtnHoverChanged = null;
            UnityEngine.Object.Destroy(orphan.gameObject);
        }
        float offset = current.m_subMenuItemOffset;
        var added = gui.AddRectComp(current.m_subMenuButtonPrefab, GuiAnchor.TopLeft, new Vector2(70f, offset), holder);
        if (added == null) throw new InvalidOperationException("settings sidebar prefab produced no rect component");
        var item = added.TryCast<CM_Item>();
        if (item == null)
        {
            try { UnityEngine.Object.Destroy(added.gameObject); } catch (Exception) { }
            throw new InvalidOperationException("settings sidebar prefab has no CM_Item");
        }

        try
        {
            item.gameObject.name = EntryObjectName;
            item.SetScaleFactor(0.85f);
            item.UpdateColliderOffset();
            item.SetupCMItem();
            item.ID = CM_PageBase.NextCellItemID();
            item.m_onBtnPress = new UnityEvent();
            item.OnBtnPressCallback = null;
            item.OnBtnHoverChanged = null;
            item.SetText(SettingsUiStrings.Title);
            item.SetButtonEnabled(true);
            if (item.m_collider != null) item.m_collider.enabled = true;
            ApplyFont(item, current);

            var target = current;
            press = (System.Action<int>)(_ =>
            {
                try { open?.Invoke(target); } catch (Exception) { }
            });
            item.SetOnBtnPressCallback(press);

            current.m_subMenuItemOffset = offset - Step;
            reservedOffset = offset - Step;
            button = item;
            page = current;
            RegisterCursor(current);
        }
        catch
        {
            try { item.gameObject.SetActive(false); UnityEngine.Object.Destroy(item.gameObject); } catch (Exception) { }
            throw;
        }
    }

    private static void ApplyFont(CM_Item item, CM_PageSettings current)
    {
        try
        {
            TMP_FontAsset? font = null;
            var holder = current.m_movingContentHolder;
            if (holder != null)
            {
                foreach (var text in holder.GetComponentsInChildren<TextMeshPro>(true))
                {
                    if (text == null) continue;
                    var candidate = text.font;
                    if (candidate != null && candidate.HasCharacter('模', true, true))
                    {
                        font = candidate;
                        break;
                    }
                }
            }
            if (font == null) return;
            foreach (var text in item.GetComponentsInChildren<TextMeshPro>(true))
            {
                if (text != null) text.font = font;
            }
        }
        catch (Exception)
        {
            // 取不到可覆盖汉字的原生字体时保留入口默认字体，不影响点击。
        }
    }

    private static void RegisterCursor(CM_PageSettings current)
    {
        if (nativeBlocked || button == null || button.WasCollected || current == null || current.WasCollected) return;
        try
        {
            var items = current.m_allItems;
            if (items != null)
            {
                // 入口通常追加在末尾，倒序查找更快命中。
                for (int i = items.Length - 1; i >= 0; --i)
                {
                    var item = items[i];
                    if (item != null && item.Pointer == button.Pointer) return;
                }
            }
            var cursor = button.TryCast<iCellMenuCursorItem>();
            if (cursor == null) return;
            int count = items == null ? 0 : items.Length;
            if (count >= 10000) return;
            var next = new Il2CppReferenceArray<iCellMenuCursorItem>(count + 1);
            for (int i = 0; i < count; i++) next[i] = items![i];
            next[count] = cursor;
            current.m_allItems = next;
        }
        catch (Exception)
        {
            // 登记失败不抛出，入口仍在页面内；下次重建时会再次尝试。
        }
    }

    /// <summary>
    /// 面板打开：只记录“面板占用输入”。不再强设 Cursor.visible / Cursor.lockState（那会破坏原生每帧的锁定更新，
    /// 开面板后鼠标锁死居中），也不再清空 m_allItems 或隐藏原生 m_cursor；输入拦截交给面板的指针判定与
    /// 原生 UpdateButtonPress 前缀（见 SettingsUiPatches）。
    /// </summary>
    internal static void BlockNativeInput(CM_PageSettings current)
    {
        nativeBlocked = true;
    }

    internal static void RestoreNativeInput()
    {
        bool wasBlocked = nativeBlocked;
        nativeBlocked = false;
        if (!wasBlocked) return;
        var current = page;
        if (current == null || current.WasCollected) return;
        try
        {
            if (current.m_isActive && current.gameObject.activeInHierarchy)
            {
                RegisterCursor(current);
            }
        }
        catch (Exception) { }
    }

    private static void ReleaseBlock() => RestoreNativeInput();

    internal static void Detach()
    {
        var b = button;
        var p = page;
        float reserved = reservedOffset;
        button = null;
        press = null;
        page = null;
        reservedOffset = float.NaN;
        nextCursorCheckAt = 0;

        try
        {
            if (b != null && !b.WasCollected)
            {
                b.gameObject.SetActive(false);
                b.OnBtnPressCallback = null;
                b.OnBtnHoverChanged = null;
                UnityEngine.Object.Destroy(b.gameObject);
            }
        }
        catch (Exception) { }

        try
        {
            if (p != null && !p.WasCollected)
            {
                if (!float.IsNaN(reserved) && Math.Abs(p.m_subMenuItemOffset - reserved) < 0.01f)
                {
                    p.m_subMenuItemOffset += Step;
                }
                if (!nativeBlocked && p.m_isActive) p.UpdateCellMenuCursorItems();
            }
        }
        catch (Exception) { }
    }

    internal static void Shutdown()
    {
        ReleaseBlock();
        Detach();
        observed = null;
        open = null;
        nativeBlocked = false;
    }
}
