using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace CustomLobbyCode.Core
{
    /// <summary>Everything the token resolver is allowed to read from the running game.</summary>
    public sealed class LobbySnapshot
    {
        public string LobbyId { get; set; }
        public bool? IsInLobby { get; set; }
        public int? MaxPlayerSlots { get; set; }
        public int? PlayerCount { get; set; }
        public string ExpeditionName { get; set; }
        public string ExpeditionPrefix { get; set; }
        public int? ExpeditionNumber { get; set; }
        public bool? SkipExpeditionNumber { get; set; }
        public string RundownKey { get; set; }
        public uint? BlockId { get; set; }
        public string BlockName { get; set; }
        public string BlockTitle { get; set; }

        public bool HasLobbyId => !string.IsNullOrWhiteSpace(LobbyId);
    }

    /// <summary>
    /// Decides what %Rundown% may say.
    /// <para>Package: the loaded block is claimed by exactly one package that has a manifest name + version.</para>
    /// <para>Vanilla (原版): no package claims this rundown id at all and the loaded block carries the game's own
    /// official title envelope (language independent: the <c>#n.m.</c> prefix of the storytelling title).</para>
    /// <para>Unknown: any conflict (including a claim without a manifest, which is never absorbed into a named
    /// package), a claimed id whose block name differs, or no official evidence. Unknown never prints 原版.</para>
    /// </summary>
    public static class RundownAttributionPolicy
    {
        public static RundownAttribution Attribute(LobbySnapshot snapshot, IReadOnlyList<RundownDeclaration> declarations)
        {
            if (snapshot == null) return RundownAttribution.Unknown("no lobby snapshot");
            if (!snapshot.BlockId.HasValue) return RundownAttribution.Unknown("the game exposes no rundown block id");

            uint id = snapshot.BlockId.Value;
            string blockName = Normalize(snapshot.BlockName);

            var explicitMatches = new List<RundownDeclaration>();
            var explicitOtherNames = new List<RundownDeclaration>();
            var fullClaims = new List<RundownDeclaration>();

            if (declarations != null)
            {
                for (int i = 0; i < declarations.Count; i++)
                {
                    RundownDeclaration declaration = declarations[i];
                    if (declaration.Id != id || !declaration.IsClaim) continue;
                    if (declaration.Source == DeclarationSource.Explicit)
                    {
                        // A partial/custom file only claims a block when it declares that very block name.
                        if (blockName.Length == 0 || declaration.MatchesName(snapshot.BlockName)) explicitMatches.Add(declaration);
                        else explicitOtherNames.Add(declaration);
                    }
                    else
                    {
                        fullClaims.Add(declaration);
                    }
                }
            }

            if (explicitMatches.Count > 0)
            {
                if (TrySingleOwner(explicitMatches, blockName, out RundownDeclaration owner, out string explicitReason))
                {
                    return RundownAttribution.Package(owner.PackageName, owner.PackageVersion, snapshot.BlockName,
                        "declared by " + owner.PackageName + " (" + owner.FilePath + ")");
                }
                return RundownAttribution.Unknown(explicitReason);
            }

            if (explicitOtherNames.Count > 0)
            {
                return RundownAttribution.Unknown(
                    "a mod's partial data claims rundown id " + id + " with a different block name, so the loaded block cannot be attributed");
            }

            if (fullClaims.Count > 0)
            {
                if (TrySingleOwner(fullClaims, blockName, out RundownDeclaration owner, out string fullReason))
                {
                    return RundownAttribution.Package(owner.PackageName, owner.PackageVersion, snapshot.BlockName,
                        "provided by " + owner.PackageName + " full data (" + owner.FilePath + ")");
                }
                return RundownAttribution.Unknown(fullReason);
            }

            if (blockName.Length == 0)
            {
                return RundownAttribution.Unknown("the game exposes no block name for rundown id " + id);
            }

            if (VanillaRundownCatalog.IsOfficialBlock(id, snapshot.BlockName, snapshot.BlockTitle, out int number, out string officialReason))
            {
                return RundownAttribution.Vanilla(snapshot.BlockName, number, string.Empty,
                    "no package claims rundown id " + id + " and " + officialReason);
            }

            return RundownAttribution.Unknown(
                "no package claims rundown id " + id + " but the block is not confirmed official (" + officialReason + ")");
        }

        /// <summary>
        /// Accepts a claim list only when every claim agrees on one package with a manifest name and version and
        /// every claim carries the loaded block name. Unattributable claims count as their own owner, so they can
        /// never be swallowed by a named package.
        /// </summary>
        private static bool TrySingleOwner(List<RundownDeclaration> claims, string normalizedBlockName, out RundownDeclaration owner, out string reason)
        {
            owner = null;
            reason = string.Empty;
            var keys = new List<string>();
            var representatives = new List<RundownDeclaration>();
            var unattributable = new List<string>();
            int nameMismatch = 0;

            for (int i = 0; i < claims.Count; i++)
            {
                RundownDeclaration claim = claims[i];
                if (normalizedBlockName.Length != 0 && Normalize(claim.Name) != normalizedBlockName) nameMismatch++;

                bool usable = claim.HasManifest && claim.HasVersion && !string.IsNullOrWhiteSpace(claim.PackageName);
                string key = usable ? claim.OwnerKey : "<unattributable>";
                if (!usable) unattributable.Add(claim.FilePath);
                if (keys.Contains(key)) continue;
                keys.Add(key);
                representatives.Add(claim);
            }

            if (nameMismatch > 0)
            {
                reason = "the loaded block name differs from the block name declared for rundown id " + claims[0].Id;
                return false;
            }

            if (unattributable.Count > 0)
            {
                reason = "a package without a usable manifest name/version claims this rundown block (" + unattributable[0] + "); it cannot be named and it is not official data";
                return false;
            }

            if (keys.Count > 1)
            {
                reason = "conflicting packages claim this rundown block";
                return false;
            }

            owner = representatives[0];
            return true;
        }

        internal static string Normalize(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            var sb = new StringBuilder(value.Length);
            bool space = false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (char.IsWhiteSpace(c))
                {
                    space = sb.Length != 0;
                    continue;
                }
                if (space)
                {
                    sb.Append(' ');
                    space = false;
                }
                sb.Append(char.ToUpperInvariant(c));
            }
            return sb.ToString();
        }
    }

    public enum CopyOutcome
    {
        /// <summary>The formatted text is ready and should be put on the clipboard.</summary>
        Ready = 0,
        /// <summary>The lobby id is unknown, so nothing may be copied (no fabricated ids).</summary>
        NoLobbyId = 1,
        /// <summary>The template produced the same text that is already on the clipboard.</summary>
        Unchanged = 2,
        /// <summary>The configuration produced no usable template.</summary>
        NoTemplate = 3,
    }

    public sealed class LobbyFormatResult
    {
        public LobbyFormatResult(CopyOutcome outcome, string text, string reason, IReadOnlyList<string> unresolvedTokens)
        {
            Outcome = outcome;
            Text = text ?? string.Empty;
            Reason = reason ?? string.Empty;
            UnresolvedTokens = unresolvedTokens ?? Array.Empty<string>();
        }

        public CopyOutcome Outcome { get; }
        public string Text { get; }
        public string Reason { get; }
        public IReadOnlyList<string> UnresolvedTokens { get; }
        public bool ShouldCopy => Outcome == CopyOutcome.Ready;
    }

    /// <summary>
    /// Expands the template with values read from the game. Tokens that this plugin does not understand are
    /// left in the text and reported, so nothing is invented.
    /// </summary>
    public static class LobbyFormatter
    {
        private static readonly Regex TokenPattern = new Regex(@"%[A-Za-z][A-Za-z0-9_]*%", RegexOptions.CultureInvariant);

        // Strip Unity rich-text markup from game-provided labels, not from the user's template.
        private const string TagTail = @"(?:[^<>""']|""[^""<]*""|'[^'<]*')*>";
        private static readonly Regex ExpeditionStyle = new Regex(
            @"(?<separator>(?<![ \t])(?:[ \t]*</?(?:br|cr|space)(?=[\s=/>])" + TagTail + @"[ \t]*)+)"
            + @"|</?(?:a|align|allcaps|alpha|b|color|cspace|font|font-weight|gradient|i|indent|line-height|line-indent|link|lowercase|margin|margin-left|margin-right|mark|material|mspace|nobr|noparse|page|pos|quad|rotate|s|size|smallcaps|sprite|strikethrough|style|sub|sup|u|uppercase|voffset|width)(?=[\s=/>])"
            + TagTail + @"|<#(?:[0-9a-f]{3,4}|[0-9a-f]{6}|[0-9a-f]{8})>",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static string PlainExpeditionText(string value) => string.IsNullOrEmpty(value)
            ? null
            : ExpeditionStyle.Replace(value, tag => tag.Groups["separator"].Success ? " " : string.Empty).Trim();

        public static LobbyFormatResult Format(string template, LobbySnapshot snapshot, RundownAttribution attribution, bool overrideRundownToken)
        {
            if (string.IsNullOrWhiteSpace(template)) return new LobbyFormatResult(CopyOutcome.NoTemplate, string.Empty, "template is empty", Array.Empty<string>());
            if (snapshot == null || !snapshot.HasLobbyId) return new LobbyFormatResult(CopyOutcome.NoLobbyId, string.Empty, "the game exposes no lobby id", Array.Empty<string>());

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void Add(string token, string value)
            {
                if (!string.IsNullOrEmpty(value)) values.Add(token, value);
            }

            Add("%LobbyID%", snapshot.LobbyId);
            if (snapshot.MaxPlayerSlots.HasValue && snapshot.PlayerCount.HasValue)
            {
                Add("%OpenSlots%", Math.Max(0, snapshot.MaxPlayerSlots.Value - snapshot.PlayerCount.Value).ToString());
            }
            if (snapshot.MaxPlayerSlots.HasValue) Add("%MaxPlayerSlots%", snapshot.MaxPlayerSlots.Value.ToString());
            if (snapshot.PlayerCount.HasValue) Add("%PlayerCount%", snapshot.PlayerCount.Value.ToString());
            Add("%ExpeditionName%", PlainExpeditionText(snapshot.ExpeditionName));
            Add("%RundownBlock%", snapshot.BlockName);

            // Use the game's visible expedition designation, including its skip-number flag.
            string prefix = PlainExpeditionText(snapshot.ExpeditionPrefix);
            string number = snapshot.ExpeditionNumber.HasValue ? snapshot.ExpeditionNumber.Value.ToString() : null;
            Add("%ExpeditionTier%", prefix);
            Add("%ExpeditionPrefix%", prefix);
            Add("%ExpeditionNumber%", number);
            if (!string.IsNullOrEmpty(prefix))
            {
                // WithNumber is the legacy variant that appends even when the game hides the index.
                string withNumber = prefix + number;
                string level = snapshot.SkipExpeditionNumber == true ? prefix : withNumber;
                Add("%ExpeditionWithNumber%", withNumber);
                Add("%Expedition%", level);
                Add("%Level%", level);
            }

            string rundownValue = null;
            if (overrideRundownToken && attribution != null && attribution.IsResolved) rundownValue = attribution.Display;
            else if (!string.IsNullOrWhiteSpace(snapshot.BlockName)) rundownValue = snapshot.BlockName;
            Add("%Rundown%", rundownValue);

            var unresolved = new List<string>();
            string text = TokenPattern.Replace(template, match =>
            {
                if (values.TryGetValue(match.Value, out string value)) return value;
                if (!unresolved.Contains(match.Value)) unresolved.Add(match.Value);
                return match.Value;
            }).Trim();

            return new LobbyFormatResult(CopyOutcome.Ready, text, "formatted", unresolved);
        }
    }

    /// <summary>
    /// What the game's own clipboard join button does with a text.
    /// <para><c>CM_PageRundown_New.CheckClipboard</c> (RVA 0x1262610) reads
    /// <c>GUIUtility.systemCopyBuffer</c> and calls <c>UInt64.TryParse</c> on it; only a text that parses to a
    /// non-zero lobby id continues to the verification and the caption. The game's own copy button writes
    /// <c>Identifier.ID.ToString()</c>, so a formatted template — however readable — is never recognised there and
    /// the button falls back to its generic word.</para>
    /// <para>Pure and testable on purpose: this is the only property of the copied text that decides whether the
    /// native join path can be used at all.</para>
    /// </summary>
    public static class NativePasteCheck
    {
        /// <summary>True when the game's own join button would accept this clipboard text as a lobby id.</summary>
        public static bool Recognises(string clipboard) => ulong.TryParse(clipboard, out ulong id) && id != 0;
    }

    /// <summary>
    /// The bare lobby code the game's own clipboard join button can read.
    /// <para>That button parses the clipboard with <c>UInt64.TryParse</c>, so the only text it accepts is one
    /// unsigned decimal number. This turns the id the game itself reports into exactly that text, or refuses.</para>
    /// </summary>
    public static class RawLobbyIdCopy
    {
        /// <summary>
        /// Normalises a lobby id read from the game into its canonical decimal form.
        /// </summary>
        /// <param name="lobbyIdText">The id as the game exposes it (already gated on InLobby by the caller).</param>
        /// <param name="bare">The canonical text: digits only, no padding, invariant culture.</param>
        /// <returns>False for an empty, non numeric, padded-to-zero or out-of-range value.</returns>
        public static bool TryNormalize(string lobbyIdText, out string bare)
        {
            bare = null;
            if (string.IsNullOrWhiteSpace(lobbyIdText)) return false;
            if (!ulong.TryParse(lobbyIdText.Trim(), System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out ulong id)) return false;
            if (id == 0) return false;
            bare = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }
    }
}
