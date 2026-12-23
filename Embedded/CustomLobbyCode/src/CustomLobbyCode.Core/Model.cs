using System;

namespace CustomLobbyCode.Core
{
    /// Token literals that the copy pipeline formats itself.
    /// The copy pipeline never registers a new PresenceFormatProvider, so the built-in Discord / Steam
    /// presence output keeps using the upstream providers untouched.
    public static class LobbyTokens
    {
        /// <summary>Token resolved to the current map package and version, or 原版 for an official rundown.</summary>
        public const string Rundown = "%Rundown%";

        /// <summary>Extra token added by this plugin, resolved to the name of the loaded rundown block.</summary>
        public const string RundownBlock = "%RundownBlock%";

        /// <summary>Fixed label used for a confirmed official rundown.</summary>
        public const string VanillaLabel = "原版";
    }

    public enum AttributionKind
    {
        /// <summary>No trustworthy source for the loaded block; callers must keep the upstream value.</summary>
        Unknown = 0,
        /// <summary>Confirmed official GTFO rundown data.</summary>
        Vanilla = 1,
        /// <summary>The loaded block is declared by exactly one versioned mod package.</summary>
        Package = 2,
    }

    public sealed class RundownAttribution
    {
        private RundownAttribution(AttributionKind kind, string blockName, string packageName, string packageVersion, int rundownNumber, string officialTitle, string reason)
        {
            Kind = kind;
            BlockName = blockName;
            PackageName = packageName;
            PackageVersion = packageVersion;
            RundownNumber = rundownNumber;
            OfficialTitle = officialTitle;
            Reason = reason;
            if (kind == AttributionKind.Vanilla)
            {
                Display = LobbyTokens.VanillaLabel;
            }
            else if (kind == AttributionKind.Package)
            {
                Display = packageVersion.Length == 0 ? packageName : packageName + " v" + packageVersion;
            }
            else
            {
                Display = string.Empty;
            }
        }

        public AttributionKind Kind { get; }
        public string BlockName { get; }
        public string PackageName { get; }
        public string PackageVersion { get; }
        public int RundownNumber { get; }
        public string OfficialTitle { get; }

        /// <summary>Text substituted for %Rundown%. Empty string for <see cref="AttributionKind.Unknown"/>.</summary>
        public string Display { get; }

        /// <summary>Diagnostic explanation, never shown in the copied text.</summary>
        public string Reason { get; }

        public bool IsResolved => Kind != AttributionKind.Unknown;

        public static RundownAttribution Unknown(string reason)
            => new RundownAttribution(AttributionKind.Unknown, null, null, null, 0, null, reason ?? string.Empty);

        public static RundownAttribution Vanilla(string blockName, int rundownNumber, string officialTitle, string reason)
            => new RundownAttribution(AttributionKind.Vanilla, blockName, null, null, rundownNumber, officialTitle, reason ?? string.Empty);

        public static RundownAttribution Package(string packageName, string packageVersion, string blockName, string reason)
            => new RundownAttribution(AttributionKind.Package, blockName, packageName ?? string.Empty, packageVersion ?? string.Empty, 0, null, reason ?? string.Empty);

        public override string ToString()
            => Kind + (IsResolved ? ":" + Display : string.Empty) + " (" + Reason + ")";
    }

    /// <summary>Where a rundown block definition was found on disk, and whether it is a claim this plugin trusts.</summary>
    public enum DeclarationSource
    {
        /// <summary>Partial data / custom data file a package actively ships (strongest evidence).</summary>
        Explicit = 0,
        /// <summary>A <c>GameData_*DataBlock_bin.json</c> that lives inside the package's own data folder, so the
        /// package really provides those blocks. Counts as a claim, but only a unique owner is accepted.</summary>
        PackageFull = 1,
        /// <summary>A full data copy in an export/reference/backup folder or outside any package. Never a claim.</summary>
        ExportCopy = 2,
    }

    public sealed class RundownDeclaration
    {
        public uint Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Datablock { get; set; }
        public string FilePath { get; set; } = string.Empty;
        public string PackageDirectory { get; set; } = string.Empty;
        public string PackageName { get; set; } = string.Empty;
        public string PackageVersion { get; set; } = string.Empty;
        public bool HasManifest { get; set; }
        public DeclarationSource Source { get; set; }

        public bool HasVersion => !string.IsNullOrWhiteSpace(PackageVersion);

        /// <summary>
        /// True for every entry that may claim a rundown block: an explicit partial/custom declaration or a full
        /// data file that lives inside the package itself. Export/reference copies are never claims.
        /// </summary>
        public bool IsClaim => Source == DeclarationSource.Explicit || Source == DeclarationSource.PackageFull;

        /// <summary>Name based match (whitespace/ASCII-case insensitive) against a block name from the game.</summary>
        public bool MatchesName(string gameBlockName)
            => !string.IsNullOrWhiteSpace(gameBlockName) &&
               string.Equals(RundownAttributionPolicy.Normalize(Name), RundownAttributionPolicy.Normalize(gameBlockName), StringComparison.Ordinal);

        /// <summary>Distinct owner identity. An unattributable claim keeps its own key so it can never be absorbed.</summary>
        public string OwnerKey
            => HasManifest && !string.IsNullOrWhiteSpace(PackageName)
                ? PackageName.Trim() + "\u0000" + (PackageVersion ?? string.Empty).Trim()
                : "<no-manifest>\u0000" + (PackageDirectory ?? string.Empty) + "\u0000" + FilePath;

        public override string ToString()
            => Id + " \"" + Name + "\" [" + Source + "] " + PackageName + " v" + PackageVersion + " <- " + FilePath;
    }
}
