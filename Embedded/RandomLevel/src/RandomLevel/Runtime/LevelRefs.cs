using System;
using System.Collections.Generic;
using GameData;

namespace HawChow.RandomLevel
{
    /// <summary>
    /// The native <c>ExpeditionInTierData</c> object behind each playable id, captured while the playable list is
    /// built. The apply route needs the game's own object (not a copy) to hand to <c>CM_ExpeditionWindow.m_data</c>
    /// before invoking the window's own HOST / CHANGE handler; the pure core deliberately never sees IL2CPP types.
    /// </summary>
    internal static class LevelRefs
    {
        private static readonly Dictionary<string, ExpeditionInTierData> ById =
            new Dictionary<string, ExpeditionInTierData>(StringComparer.Ordinal);

        internal static void Clear() => ById.Clear();

        internal static void Remember(string id, ExpeditionInTierData data)
        {
            if (string.IsNullOrEmpty(id) || data == null) return;
            ById[id] = data;
        }

        internal static ExpeditionInTierData Get(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            return ById.TryGetValue(id, out ExpeditionInTierData data) ? data : null;
        }
    }
}
