using System;

namespace HawChow.RandomLevel
{
    /// <summary>
    /// The sector a previous press really resolved in native evidence (page block, active rundown, or the level a
    /// confirmed change landed on). It is used for exactly one decision: when the chooser page has <b>not</b> selected
    /// a sector at all, a press falls back to this one instead of guessing.
    ///
    /// It is deliberately <b>not</b> consulted when the game reports a current sector: an explicit selection always
    /// wins, even when that sector has no playable level right now (see <see cref="RandomLevel.Core.SectorScopePolicy"/>).
    /// </summary>
    internal static class SectorMemory
    {
        private static string _key;

        /// <summary>The last sector resolved from native evidence, or null.</summary>
        internal static string Trusted => _key;

        /// <summary>
        /// Remembers a sector the game itself reported (or that a confirmed change landed on).
        ///
        /// <paramref name="known"/> must be true only when the key is backed by a catalog block or by a ring the page
        /// draws. An unknown key is refused instead of remembered: the 1.0.4 machine log shows the cost of the old
        /// behaviour - <c>Local_0</c> was published as the active rundown before the page had placed anything, it became
        /// the remembered sector, and every press was then refused with "the selected sector has no playable level"
        /// while four real sectors held 33 playable levels.
        /// </summary>
        internal static void Trust(string key, string why, bool known)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (!known)
            {
                Plugin.LogInfoOnce("sector-unbacked-" + key,
                    "sector memory: '" + key + "' (" + why + ") is not backed by a catalog block or a drawn ring:"
                    + " not remembered (an unknown key is never a sector)");
                return;
            }
            if (string.Equals(key, _key, StringComparison.Ordinal)) return;
            _key = key;
            Plugin.LogInfo("sector memory: the last trusted sector is now '" + key + "' (" + why + ")");
        }

        internal static void Forget()
        {
            _key = null;
        }
    }
}
