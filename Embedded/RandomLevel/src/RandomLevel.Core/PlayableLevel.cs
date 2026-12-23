using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RandomLevel.Core
{
    /// <summary>
    /// One expedition as read from the game, before any filtering. Every field is copied from the game's
    /// own data block / unlock record; nothing here is inferred.
    /// </summary>
    public sealed class RawLevel
    {
        /// <summary>Stable identity: rundown key + tier + zero-based expedition index.</summary>
        public string Id;

        public string RundownKey;

        /// <summary>1..5 for the game's A..E tiers.</summary>
        public int Tier;

        /// <summary>Zero-based expedition index inside the tier, exactly as the game stores it.</summary>
        public int Index;

        /// <summary>The expedition's own layout block id; 0 means there is nothing to load.</summary>
        public uint LevelLayoutData;

        public string PublicName;
        public string Prefix;
        public bool SkipNumberInName;

        public bool Enabled = true;
        public bool Unlocked;
        public bool HideOnLocked;
        public bool IsSinglePlayer;

        /// <summary>
        /// True when the game's own block lookup for (tier, index) returned this row's layout. A row whose
        /// index the native rundown does not resolve to the same layout is dropped instead of being forced.
        /// </summary>
        public bool NativeIndexConfirmed = true;

        public uint ExpeditionBlockId;
    }

    /// <summary>A level that survived the playable filters, with the label this mod shows for it.</summary>
    public sealed class PlayableLevel
    {
        public string Id;
        public string RundownKey;
        public int Tier;
        public int Index;
        public uint LevelLayoutData;
        public string DisplayName;

        public string TierLetter
        {
            get
            {
                if (Tier >= 1 && Tier <= 5) return ((char)('A' + Tier - 1)).ToString();
                return "?";
            }
        }

        /// <summary>In-game style short label, e.g. <c>B3 · Resurrect</c>.</summary>
        public string ShortLabel
        {
            get
            {
                string number = (Index + 1).ToString(CultureInfo.InvariantCulture);
                return TierLetter + number + (string.IsNullOrEmpty(DisplayName) ? string.Empty : " · " + DisplayName);
            }
        }

        public override string ToString() => Id + " (" + ShortLabel + ")";
    }

    public enum DropReason
    {
        None,
        Duplicate,
        Disabled,
        NoLayout,
        Locked,
        Hidden,
        SinglePlayer,
        IndexMismatch,
        TierFiltered,
        InvalidIndex,
    }

    /// <summary>What the catalog did, so the plugin log can state the real reason a level is missing.</summary>
    public sealed class CatalogReport
    {
        public readonly List<string> Notes = new List<string>();
        public int Raw;
        public int Dropped;

        public void Drop(DropReason reason, string id)
        {
            Dropped++;
            if (Notes.Count < 64) Notes.Add("drop " + reason + ": " + id);
        }

        public string Summary()
        {
            if (Notes.Count == 0) return "raw=" + Raw + " dropped=0";
            var builder = new StringBuilder("raw=" + Raw + " dropped=" + Dropped + " [");
            builder.Append(string.Join("; ", Notes));
            builder.Append(']');
            return builder.ToString();
        }
    }
}
