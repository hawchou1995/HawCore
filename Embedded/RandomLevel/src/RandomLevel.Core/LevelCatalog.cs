using System;
using System.Collections.Generic;

namespace RandomLevel.Core
{
    /// <summary>
    /// Builds the playable list from raw game rows. Pure: no Unity, no IL2CPP, no file IO, so the same
    /// rules are exercised by the regression tests.
    /// </summary>
    public static class LevelCatalog
    {
        public sealed class Options
        {
            /// <summary>Which tiers may be drawn, e.g. "ABCDE". Empty means all five.</summary>
            public string Tiers = "ABCDE";

            public bool IncludeLocked;
            public bool IncludeSinglePlayer;

            /// <summary>True when the local player is hosting/inside a multiplayer lobby.</summary>
            public bool InLobby;
        }

        public static List<PlayableLevel> Build(IEnumerable<RawLevel> raw, Options options, CatalogReport report)
        {
            options = options ?? new Options();
            report = report ?? new CatalogReport();
            var result = new List<PlayableLevel>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (raw == null) return result;

            foreach (RawLevel level in raw)
            {
                if (level == null) continue;
                report.Raw++;
                string id = level.Id ?? ComposeId(level.RundownKey, level.Tier, level.Index);

                if (level.Index < 0)
                {
                    report.Drop(DropReason.InvalidIndex, id);
                    continue;
                }
                if (!seen.Add(id))
                {
                    report.Drop(DropReason.Duplicate, id);
                    continue;
                }
                if (!level.Enabled)
                {
                    report.Drop(DropReason.Disabled, id);
                    continue;
                }
                if (level.LevelLayoutData == 0)
                {
                    report.Drop(DropReason.NoLayout, id);
                    continue;
                }
                // Hidden beats every "include locked" switch: the game itself refuses to paint it.
                if (level.HideOnLocked && !level.Unlocked)
                {
                    report.Drop(DropReason.Hidden, id);
                    continue;
                }
                if (!level.Unlocked && !options.IncludeLocked)
                {
                    report.Drop(DropReason.Locked, id);
                    continue;
                }
                if (options.InLobby && level.IsSinglePlayer && !options.IncludeSinglePlayer)
                {
                    report.Drop(DropReason.SinglePlayer, id);
                    continue;
                }
                // Matching metadata is not a playability criterion: an expedition the matchmaker hides is
                // still a level the host may pick, so it is not filtered here.
                if (!level.NativeIndexConfirmed)
                {
                    report.Drop(DropReason.IndexMismatch, id);
                    continue;
                }
                if (!TierAllowed(options.Tiers, level.Tier))
                {
                    report.Drop(DropReason.TierFiltered, id);
                    continue;
                }

                result.Add(new PlayableLevel
                {
                    Id = id,
                    RundownKey = level.RundownKey,
                    Tier = level.Tier,
                    Index = level.Index,
                    LevelLayoutData = level.LevelLayoutData,
                    DisplayName = DisplayName(level),
                });
            }

            result.Sort(Compare);
            return result;
        }

        /// <summary>Sorts an already merged list with the same order <see cref="Build"/> uses (tier, index, id).</summary>
        public static void Sort(List<PlayableLevel> levels)
        {
            if (levels != null) levels.Sort(Compare);
        }

        public static string ComposeId(string rundownKey, int tier, int index)
        {
            return (rundownKey ?? "?") + "|" + tier + "|" + index;
        }

        /// <summary>The game's own caption rule: prefix + (index+1) unless the block skips the number.</summary>
        public static string DisplayName(RawLevel level)
        {
            if (level == null) return string.Empty;
            string prefix = level.Prefix ?? string.Empty;
            string number = level.SkipNumberInName ? string.Empty : (level.Index + 1).ToString();
            string head = (prefix + number).Trim();
            string name = level.PublicName ?? string.Empty;
            if (head.Length == 0) return name;
            if (name.Length == 0) return head;
            return head + " " + name;
        }

        public static bool TierAllowed(string tiers, int tier)
        {
            if (tier < 1 || tier > 5) return false;
            if (string.IsNullOrEmpty(tiers)) return true;
            char letter = (char)('A' + tier - 1);
            foreach (char c in tiers)
            {
                if (char.ToUpperInvariant(c) == letter) return true;
            }
            return false;
        }

        private static int Compare(PlayableLevel a, PlayableLevel b)
        {
            int byTier = a.Tier.CompareTo(b.Tier);
            if (byTier != 0) return byTier;
            int byIndex = a.Index.CompareTo(b.Index);
            if (byIndex != 0) return byIndex;
            return string.CompareOrdinal(a.Id, b.Id);
        }
    }
}
