using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace CustomLobbyCode.Core
{
    /// <summary>
    /// Read-only index of the rundown block definitions that are present on disk.
    ///
    /// Only explicit partial/custom data files count as ownership evidence; a
    /// <c>GameData_*DataBlock_bin.json</c> dump mirrors whatever the game had loaded and is therefore
    /// recorded but never used to name a package.
    /// </summary>
    public sealed class RundownIndex
    {
        public const long MaxFileBytes = 16L * 1024 * 1024;

        private static readonly string[] IdNames = { "persistentID", "PersistentID", "PersistentId", "persistentId" };
        private static readonly string[] NameNames = { "name", "Name" };
        private static readonly string[] DatablockNames = { "datablock", "Datablock", "DataBlock" };
        private static readonly string[] BlocksNames = { "Blocks", "blocks" };

        private readonly List<RundownDeclaration> _declarations;

        private RundownIndex(List<RundownDeclaration> declarations, List<string> warnings)
        {
            _declarations = declarations;
            Warnings = warnings;
        }

        public IReadOnlyList<RundownDeclaration> Declarations => _declarations;
        public IReadOnlyList<string> Warnings { get; }

        public static readonly RundownIndex Empty = new RundownIndex(new List<RundownDeclaration>(), new List<string>());

        public IEnumerable<RundownDeclaration> ForId(uint id)
        {
            for (int i = 0; i < _declarations.Count; i++)
            {
                if (_declarations[i].Id == id) yield return _declarations[i];
            }
        }

        public static RundownIndex Scan(IEnumerable<string> roots)
        {
            var declarations = new List<RundownDeclaration>();
            var warnings = new List<string>();
            if (roots != null)
            {
                foreach (string root in roots)
                {
                    if (string.IsNullOrWhiteSpace(root)) continue;
                    try
                    {
                        if (!Directory.Exists(root)) continue;
                        ScanRoot(root, declarations, warnings);
                    }
                    catch (Exception ex)
                    {
                        warnings.Add("scan failed for " + root + ": " + ex.GetType().Name + " " + ex.Message);
                    }
                }
            }
            return new RundownIndex(declarations, warnings);
        }

        private static void ScanRoot(string root, List<RundownDeclaration> declarations, List<string> warnings)
        {
            string fullRoot;
            try { fullRoot = Path.GetFullPath(root); }
            catch (Exception) { return; }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(fullRoot, "*.json", SearchOption.AllDirectories);
            }
            catch (Exception ex)
            {
                warnings.Add("enumerate failed for " + fullRoot + ": " + ex.GetType().Name);
                return;
            }

            foreach (string file in files)
            {
                if (!IsCandidate(file)) continue;
                long length;
                try { length = new FileInfo(file).Length; }
                catch (Exception) { continue; }
                if (length <= 0 || length > MaxFileBytes) continue;

                string text;
                try { text = File.ReadAllText(file, Encoding.UTF8); }
                catch (Exception ex)
                {
                    warnings.Add("read failed " + file + ": " + ex.GetType().Name);
                    continue;
                }

                List<KeyValuePair<uint, string>> blocks;
                try { blocks = ReadBlocks(text); }
                catch (Exception ex)
                {
                    warnings.Add("parse failed " + file + ": " + ex.GetType().Name);
                    continue;
                }
                if (blocks.Count == 0) continue;

                PackageInfo package = FindPackage(fullRoot, file);
                DeclarationSource source = ClassifySource(file, package.HasManifest);
                foreach (KeyValuePair<uint, string> block in blocks)
                {
                    declarations.Add(new RundownDeclaration
                    {
                        Id = block.Key,
                        Name = block.Value,
                        FilePath = file,
                        PackageDirectory = package.Directory,
                        PackageName = package.Name,
                        PackageVersion = package.Version,
                        HasManifest = package.HasManifest,
                        Source = source,
                    });
                }
            }
        }

        /// <summary>Rundown definition files live under a "Rundown" folder or carry "rundown" in their name.</summary>
        internal static bool IsCandidate(string path)
        {
            string file = Path.GetFileName(path);
            if (file.Length == 0) return false;
            if (file.IndexOf("rundown", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            string dir = Path.GetFileName(Path.GetDirectoryName(path) ?? string.Empty);
            return string.Equals(dir, "Rundown", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// A <c>GameData_*DataBlock_bin.json</c> is only a claim when the package itself ships it as its data
        /// (inside its own folder). Copies under export/reference/backup folders, or outside any package
        /// manifest, mirror the game or another mod and are ignored.
        /// </summary>
        internal static DeclarationSource ClassifySource(string file, bool insidePackage)
        {
            if (!IsFullDump(file)) return DeclarationSource.Explicit;
            if (!insidePackage) return DeclarationSource.ExportCopy;

            string path = Path.GetDirectoryName(file) ?? string.Empty;
            string[] segments = path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < segments.Length; i++)
            {
                switch (segments[i].ToLowerInvariant())
                {
                    case "_backup":
                    case "backup":
                    case "backups":
                    case "export":
                    case "exports":
                    case "dump":
                    case "dumps":
                    case "reference":
                    case "references":
                    case "template":
                    case "templates":
                    case "example":
                    case "examples":
                        return DeclarationSource.ExportCopy;
                }
            }
            return DeclarationSource.PackageFull;
        }

        internal static bool IsFullDump(string path)
        {
            string file = Path.GetFileName(path);
            return file.StartsWith("GameData_", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Reads <c>{"Blocks":[...]}</c> dumps as well as a single MTFO style rundown block at the root.
        /// Entries whose <c>datablock</c> is present and is not "Rundown" are ignored.
        /// </summary>
        internal static List<KeyValuePair<uint, string>> ReadBlocks(string text)
        {
            var result = new List<KeyValuePair<uint, string>>();
            if (string.IsNullOrWhiteSpace(text)) return result;

            var options = new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
                MaxDepth = 64,
            };

            using JsonDocument doc = JsonDocument.Parse(text, options);
            JsonElement root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement element in root.EnumerateArray()) TryReadBlock(element, result);
                return result;
            }

            if (root.ValueKind != JsonValueKind.Object) return result;

            bool hadBlocks = false;
            foreach (string blocksName in BlocksNames)
            {
                if (!TryGet(root, blocksName, out JsonElement blocks) || blocks.ValueKind != JsonValueKind.Array) continue;
                hadBlocks = true;
                foreach (JsonElement element in blocks.EnumerateArray()) TryReadBlock(element, result);
            }
            if (!hadBlocks) TryReadBlock(root, result);
            return result;
        }

        private static void TryReadBlock(JsonElement element, List<KeyValuePair<uint, string>> result)
        {
            if (element.ValueKind != JsonValueKind.Object) return;

            if (!TryGetAny(element, DatablockNames, out JsonElement datablock) ||
                datablock.ValueKind != JsonValueKind.String ||
                !string.Equals(datablock.GetString(), "Rundown", StringComparison.OrdinalIgnoreCase))
            {
                if (datablock.ValueKind == JsonValueKind.String) return;
            }

            if (!TryGetAny(element, IdNames, out JsonElement idElement)) return;
            if (!TryReadId(idElement, out uint id)) return;

            if (!TryGetAny(element, NameNames, out JsonElement nameElement)) return;
            if (nameElement.ValueKind != JsonValueKind.String) return;
            string name = nameElement.GetString();
            if (string.IsNullOrWhiteSpace(name)) return;

            result.Add(new KeyValuePair<uint, string>(id, name.Trim()));
        }

        private static bool TryReadId(JsonElement element, out uint id)
        {
            id = 0;
            switch (element.ValueKind)
            {
                case JsonValueKind.Number:
                    if (element.TryGetUInt32(out id)) return id != 0;
                    if (element.TryGetInt64(out long signed) && signed > 0 && signed <= uint.MaxValue)
                    {
                        id = (uint)signed;
                        return id != 0;
                    }
                    return false;
                case JsonValueKind.String:
                    return uint.TryParse(element.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out id) && id != 0;
                default:
                    return false;
            }
        }

        private static bool TryGet(JsonElement element, string name, out JsonElement value)
        {
            if (element.TryGetProperty(name, out value)) return true;
            value = default;
            return false;
        }

        private static bool TryGetAny(JsonElement element, string[] names, out JsonElement value)
        {
            for (int i = 0; i < names.Length; i++)
            {
                if (element.TryGetProperty(names[i], out value)) return true;
            }
            value = default;
            return false;
        }

        private readonly struct PackageInfo
        {
            public PackageInfo(string directory, string name, string version, bool hasManifest)
            {
                Directory = directory;
                Name = name;
                Version = version;
                HasManifest = hasManifest;
            }

            public string Directory { get; }
            public string Name { get; }
            public string Version { get; }
            public bool HasManifest { get; }
        }

        /// <summary>Nearest ancestor directory that contains a manifest.json, never above the scan root.</summary>
        private static PackageInfo FindPackage(string scanRoot, string file)
        {
            string current = Path.GetDirectoryName(file);
            while (!string.IsNullOrEmpty(current))
            {
                bool atOrAboveRoot = string.Equals(Path.GetFullPath(current), scanRoot, StringComparison.OrdinalIgnoreCase);
                string manifest = Path.Combine(current, "manifest.json");
                if (File.Exists(manifest))
                {
                    string name = string.Empty;
                    string version = string.Empty;
                    try
                    {
                        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifest, Encoding.UTF8),
                            new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                        if (doc.RootElement.ValueKind == JsonValueKind.Object)
                        {
                            if (doc.RootElement.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String) name = (n.GetString() ?? string.Empty).Trim();
                            if (doc.RootElement.TryGetProperty("version_number", out JsonElement v) && v.ValueKind == JsonValueKind.String) version = (v.GetString() ?? string.Empty).Trim();
                        }
                    }
                    catch (Exception)
                    {
                        // A broken manifest keeps the declaration unattributed; it never becomes "vanilla".
                    }
                    return new PackageInfo(current, name, version, true);
                }
                if (atOrAboveRoot) break;
                current = Path.GetDirectoryName(current);
            }
            return new PackageInfo(string.Empty, string.Empty, string.Empty, false);
        }
    }

    /// <summary>Time based cache so a copy never walks every plugin folder.</summary>
    public sealed class RundownIndexCache
    {
        private readonly Func<RundownIndex> _factory;
        private readonly object _gate = new object();
        private RundownIndex _index = RundownIndex.Empty;
        private DateTime _builtUtc = DateTime.MinValue;

        public RundownIndexCache(Func<RundownIndex> factory, TimeSpan maxAge)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            MaxAge = maxAge <= TimeSpan.Zero ? TimeSpan.FromSeconds(60) : maxAge;
        }

        public TimeSpan MaxAge { get; set; }

        public RundownIndex Get()
        {
            lock (_gate)
            {
                if (_builtUtc != DateTime.MinValue && DateTime.UtcNow - _builtUtc < MaxAge) return _index;
                try { _index = _factory() ?? RundownIndex.Empty; }
                catch (Exception) { _index = RundownIndex.Empty; }
                _builtUtc = DateTime.UtcNow;
                return _index;
            }
        }

        public void Invalidate()
        {
            lock (_gate) { _builtUtc = DateTime.MinValue; }
        }
    }
}
