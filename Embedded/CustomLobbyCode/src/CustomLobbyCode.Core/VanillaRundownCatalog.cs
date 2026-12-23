using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace CustomLobbyCode.Core
{
    /// <summary>
    /// Cross-checks the two pieces of game-authored evidence that identify an official rundown block:
    /// <list type="number">
    /// <item>the block <b>name</b> has the vanilla shape, i.e. <c>Rundown 8.0</c> or <c>ALT Rundown 1.0</c>;</item>
    /// <item>the localised storytelling <b>title</b> carries the same rundown number as <c>#n.m</c>, after any
    /// localised prefix and TextMeshPro rich text, e.g. <c>行动#8.0</c> or
    /// <c>&lt;color=orange&gt;ALT://&lt;/color&gt;行动#1.0</c>.</item>
    /// </list>
    /// Neither piece is accepted on its own: a title that merely contains "#8.0" (a mod block named
    /// <c>Fake#8.0</c>) or a name without the matching title marker (<c>Geomorph Tester</c>) is not official.
    /// The official tutorial holder is the one block confirmed by the probe combination id 39 + its exact name +
    /// a localised title. Mod claims are evaluated before this class, so a mod that ships the same id/name/title
    /// still wins.
    /// </summary>
    public static class VanillaRundownCatalog
    {
        /// <summary>The tutorial holder's persistent id on this game build (probe value).</summary>
        public const uint TutorialBlockId = 39;

        /// <summary>The tutorial holder's block name (language independent, game authored).</summary>
        public const string TutorialBlockName = "Tutorial Holder";

        // "Rundown 8.0", "Rundown 7.0", "ALT Rundown 1.0" ... "ALT Rundown 5.0".
        private static readonly Regex OfficialBlockName = new Regex(
            @"^(?:ALT\s+)?Rundown\s+(?<n>[1-8])\s*\.\s*\d+$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Localised titles keep the rundown number as "#n.m" behind an arbitrary prefix: "行动#8.0",
        // "<color=orange>ALT://</color>行动#1.0", "<color=orange>替代://</color>行动#2.0".
        private static readonly Regex TitleRundownNumber = new Regex(
            @"#\s*(?<n>[1-8])\s*\.\s*\d+",
            RegexOptions.CultureInvariant);

        // "Rundown8", "Rundown7_1", "Rundown8_2" - the game's own vanilla rundown keys.
        private static readonly Regex OfficialRundownKey = new Regex(
            @"^Rundown(?<n>[1-8])(_\d+)?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex RichTextTag = new Regex(@"</?[a-zA-Z0-9=#\s""\.\-]+>", RegexOptions.CultureInvariant);

        private static readonly Regex MultipleSpaces = new Regex(@"\s+", RegexOptions.CultureInvariant);

        /// <summary>Rundown number encoded in a vanilla block name, e.g. "Rundown 8.0" or "ALT Rundown 1.0".</summary>
        public static bool TryParseBlockNameNumber(string blockName, out int rundownNumber)
        {
            rundownNumber = 0;
            string name = Clean(blockName);
            if (name.Length == 0) return false;
            Match match = OfficialBlockName.Match(name);
            if (!match.Success) return false;
            return int.TryParse(match.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out rundownNumber);
        }

        /// <summary>Rundown number encoded as "#n.m" inside a localised title (prefix/TMP tags allowed).</summary>
        public static bool TryParseTitleNumber(string blockTitle, out int rundownNumber)
        {
            rundownNumber = 0;
            string title = Clean(blockTitle);
            if (title.Length == 0) return false;
            Match match = TitleRundownNumber.Match(title);
            if (!match.Success) return false;
            return int.TryParse(match.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out rundownNumber);
        }

        /// <summary>Official tutorial holder: id 39 + its exact block name + a localised title.</summary>
        public static bool IsTutorialBlock(uint id, string blockName, string blockTitle)
        {
            if (id != TutorialBlockId) return false;
            if (!string.Equals(Clean(blockName), TutorialBlockName, StringComparison.OrdinalIgnoreCase)) return false;
            return Clean(blockTitle).Length != 0;
        }

        /// <summary>
        /// True only when the block name and the title agree on the same rundown number, or when the block is the
        /// official tutorial holder.
        /// </summary>
        public static bool IsOfficialBlock(uint id, string blockName, string blockTitle, out int rundownNumber, out string reason)
        {
            rundownNumber = 0;
            reason = string.Empty;

            string name = Clean(blockName);
            string title = Clean(blockTitle);
            if (name.Length == 0)
            {
                reason = "the game exposes no block name";
                return false;
            }

            if (IsTutorialBlock(id, name, title))
            {
                reason = "official tutorial block (id " + TutorialBlockId + " + \"" + TutorialBlockName + "\" + localised title)";
                return true;
            }

            if (!TryParseBlockNameNumber(name, out int nameNumber))
            {
                reason = "block name \"" + name + "\" is not the vanilla \"Rundown n.m\" / \"ALT Rundown n.m\" shape";
                return false;
            }

            if (!TryParseTitleNumber(title, out int titleNumber))
            {
                reason = "the block title carries no \"#n.m\" rundown marker";
                return false;
            }

            if (nameNumber != titleNumber)
            {
                reason = "block name says rundown " + nameNumber + " but the title marker says " + titleNumber;
                return false;
            }

            rundownNumber = nameNumber;
            reason = "vanilla block name \"" + name + "\" matches the title marker #" + titleNumber;
            return true;
        }

        /// <summary>
        /// True when the active rundown key is one of the game's own vanilla rundown keys, and yields the
        /// rundown number it belongs to. Keys such as <c>Local_31</c> do not encode a rundown number.
        /// </summary>
        public static bool TryParseOfficialRundownKeyNumber(string rundownKey, out int rundownNumber)
        {
            rundownNumber = 0;
            string key = (rundownKey ?? string.Empty).Trim();
            if (key.Length == 0) return false;
            Match match = OfficialRundownKey.Match(key);
            if (!match.Success) return false;
            return int.TryParse(match.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out rundownNumber);
        }

        /// <summary>Strips TMP rich text and collapses whitespace so localisation never affects the checks.</summary>
        private static string Clean(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            string text = RichTextTag.Replace(value, string.Empty);
            text = MultipleSpaces.Replace(text, " ");
            return text.Trim();
        }
    }
}
