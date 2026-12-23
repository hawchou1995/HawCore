using System;
using CellMenu;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace HawChow.RandomLevel
{
    /// <summary>
    /// The page's own cursor table (<c>CM_PageBase.m_allItems</c>) as the game uses it for mouse/keyboard
    /// targeting. An injected entry is added while it is shown and removed again (by native pointer) before it is
    /// hidden or destroyed, so a destroyed or rebuilt button can never survive in the table as a stale target.
    /// </summary>
    internal static class CursorRegistry
    {
        /// <summary>Adds the entry once (deduplicated by native pointer) and rebuilds the page's targets.</summary>
        internal static void EnsureRegistered(CM_PageBase page, NativeEntry entry)
        {
            if (page == null || entry == null || entry.Item == null) return;
            try
            {
                if (Contains(page, entry.Item.Pointer)) return;
                var cursor = entry.Item.TryCast<iCellMenuCursorItem>();
                if (cursor == null)
                {
                    Plugin.WarnOnce("cursor-cast",
                        new InvalidOperationException("injected entry is not a cursor item"));
                    return;
                }
                var items = page.m_allItems;
                int count = items == null ? 0 : items.Length;
                if (count >= 10000)
                {
                    Plugin.WarnOnce("cursor-cap", new InvalidOperationException("cursor table too large"));
                    return;
                }
                var next = new Il2CppReferenceArray<iCellMenuCursorItem>(count + 1);
                for (int i = 0; i < count; i++) next[i] = items[i];
                next[count] = cursor;
                page.m_allItems = next;
                page.UpdateCellMenuCursorItems();
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("cursor-register", error);
            }
        }

        /// <summary>Removes every slot that points at the clone while preserving other cursor items and their IDs.</summary>
        internal static void Unregister(CM_PageBase page, IntPtr pointer)
        {
            if (page == null || pointer == IntPtr.Zero) return;
            try
            {
                var items = page.m_allItems;
                if (items == null || items.Length == 0) return;

                int kept = 0;
                for (int i = 0; i < items.Length; i++)
                {
                    if (items[i] != null && items[i].Pointer != pointer) kept++;
                }
                if (kept == items.Length) return;

                var next = new Il2CppReferenceArray<iCellMenuCursorItem>(kept);
                int at = 0;
                for (int i = 0; i < items.Length; i++)
                {
                    if (items[i] == null || items[i].Pointer == pointer) continue;
                    next[at++] = items[i];
                }
                // The native refresh scans child components including inactive ones and overwrites m_allItems.
                // Calling it here would add a hidden or deferred-destroy clone straight back.
                page.m_allItems = next;
                Plugin.LogInfo("cursor entry released: ptr=0x" + pointer.ToInt64().ToString("X") + " kept=" + kept);
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("cursor-unregister", error);
            }
        }

        private static bool Contains(CM_PageBase page, IntPtr pointer)
        {
            try
            {
                var items = page.m_allItems;
                if (items == null) return false;
                for (int i = 0; i < items.Length; i++)
                {
                    if (items[i] != null && items[i].Pointer == pointer) return true;
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("cursor-contains", error);
            }
            return false;
        }
    }
}
