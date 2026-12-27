using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;

namespace HawCore.SettingsUI
{
    /// <summary>
    /// 当前档位（Paths.ConfigPath）模组配置局内编辑后端。
    /// - 支持 configRoot 顶层及任意子目录的 *.cfg 与独立 *.json 普通文件；FileName 为根相对路径（正斜杠分隔）。
    /// - 拒绝根外路径、路径穿越、任意路径段符号链接/目录联接（ReparsePoint）、备份目录 HawCoreBackups 与非配置资产。
    /// - 独立 .json 整文档映射为单个 IsJsonDocument 条目，原样保留换行/格式/长度写入，不做 CFG 转义或重排。
    /// - 已加载 ConfigFile 按规范化路径去重且优先；根外已加载 ConfigFile（如用户目录共享 cfg）一律忽略。
    /// - 落盘采用原文行级补丁，保留 BOM/换行风格/注释/空行/Section 顺序/未知键值，不调用会重排并丢手写注释的 ConfigFile.Save()。
    /// - 保存需携带模型 Version（文件字节 SHA256）；外部变化冲突拒写。写盘前备份到 configRoot/HawCoreBackups/...。
    /// - 已加载且绑定的条目先冻结 SaveOnConfigSet 再写内存并触发 SettingChanged；随后原子写盘并回读校验；
    ///   任何失败（含监听器同步拒绝回滚、写盘异常、回读不符）都会回滚内存值与磁盘原始字节并恢复 SaveOnConfigSet。
    /// </summary>
    public sealed class SettingsUiProfileStore
    {
        private const string BackupRootFolderName = "HawCoreBackups";
        private readonly object _gate = new();
        private readonly string _rootFull;
        private readonly List<ConfigFile> _explicitConfigs;
        private readonly List<ConfigFile> _registeredConfigs = new();
        private readonly Func<IEnumerable<ConfigFile>>? _provider;
        private readonly bool _useDefaultDiscovery;

        public SettingsUiProfileStore(string? configRoot = null, IEnumerable<ConfigFile>? loadedConfigs = null, Func<IEnumerable<ConfigFile>>? loadedConfigProvider = null)
        {
            string root = configRoot ?? string.Empty;
            if (string.IsNullOrWhiteSpace(root))
            {
                root = Paths.ConfigPath;
            }
            _rootFull = TrimTrailingSeparators(Path.GetFullPath(root));
            _explicitConfigs = loadedConfigs?.Where(c => c != null).ToList() ?? new List<ConfigFile>();
            _provider = loadedConfigProvider;
            _useDefaultDiscovery = loadedConfigs == null && loadedConfigProvider == null;
        }

        public string ConfigRoot => _rootFull;

        public void RegisterLoadedConfig(ConfigFile config)
        {
            if (config == null) return;
            lock (_gate) _registeredConfigs.Add(config);
        }

        public IReadOnlyList<SettingsUiProfileFileModel> ListFiles()
        {
            lock (_gate)
            {
                var loadedMap = GetLoadedMap();
                var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (Directory.Exists(_rootFull) && !IsReparsePoint(_rootFull))
                    CollectConfigFiles(_rootFull, paths);

                foreach (var path in loadedMap.Keys) paths.Add(path);

                var result = new List<SettingsUiProfileFileModel>();
                foreach (var fullPath in paths.OrderBy(GetRelativeFileName, StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        loadedMap.TryGetValue(fullPath, out var cfs);
                        if (!File.Exists(fullPath) && (cfs == null || cfs.Count == 0)) continue;
                        result.Add(BuildFileModel(fullPath, cfs));
                    }
                    catch
                    {
                        // 单个文件读取异常不影响其余配置列出。
                    }
                }
                return result;
            }
        }

        private void CollectConfigFiles(string dir, HashSet<string> output)
        {
            if (IsReparsePoint(dir)) return;
            string[] files;
            try { files = Directory.GetFiles(dir, "*", SearchOption.TopDirectoryOnly); }
            catch { return; }
            foreach (var file in files)
            {
                if (IsSupportedFileName(Path.GetFileName(file)) && IsSafeFullPath(file))
                    output.Add(Path.GetFullPath(file));
            }

            string[] subdirs;
            try { subdirs = Directory.GetDirectories(dir, "*", SearchOption.TopDirectoryOnly); }
            catch { return; }
            foreach (var sub in subdirs)
            {
                string subName = Path.GetFileName(TrimTrailingSeparators(sub));
                if (string.Equals(subName, BackupRootFolderName, StringComparison.OrdinalIgnoreCase)) continue;
                if (subName.StartsWith(".", StringComparison.Ordinal)) continue;
                if (IsReparsePoint(sub)) continue;
                CollectConfigFiles(sub, output);
            }
        }

        public SettingsUiProfileFileModel? LoadFile(string fileName)
        {
            lock (_gate)
            {
                if (!TryGetSafeFullPath(fileName, out var fullPath)) return null;
                var loadedMap = GetLoadedMap();
                loadedMap.TryGetValue(fullPath, out var cfs);
                if (!File.Exists(fullPath) && (cfs == null || cfs.Count == 0)) return null;
                try { return BuildFileModel(fullPath, cfs); }
                catch { return null; }
            }
        }

        public IReadOnlyList<SettingsUiProfileEntryModel> Search(string query, string? fileName = null, SettingsUiProfileSearchScope scope = SettingsUiProfileSearchScope.All)
        {
            lock (_gate)
            {
                string[] terms = (query ?? string.Empty)
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Select(t => t.Trim())
                    .Where(t => t.Length > 0)
                    .ToArray();

                string? normalizedFilter = null;
                if (!string.IsNullOrWhiteSpace(fileName))
                {
                    if (!TryGetSafeFullPath(fileName, out var filterPath)) return Array.Empty<SettingsUiProfileEntryModel>();
                    normalizedFilter = filterPath;
                }

                var results = new List<SettingsUiProfileEntryModel>();
                foreach (var file in ListFiles())
                {
                    if (normalizedFilter != null && !string.Equals(file.FullPath, normalizedFilter, StringComparison.OrdinalIgnoreCase))
                        continue;

                    foreach (var item in file.AllEntries)
                    {
                        bool matches = terms.Length == 0 || terms.All(term => MatchesScope(file, item, term, scope));
                        if (matches) results.Add(item);
                    }
                }
                return results;
            }
        }

        private static bool MatchesScope(SettingsUiProfileFileModel file, SettingsUiProfileEntryModel item, string term, SettingsUiProfileSearchScope scope)
        {
            if ((scope & SettingsUiProfileSearchScope.Plugin) != 0 && Contains(file.PluginName, term)) return true;
            if ((scope & SettingsUiProfileSearchScope.File) != 0 && Contains(file.FileName, term)) return true;
            if ((scope & SettingsUiProfileSearchScope.Section) != 0 && Contains(item.Section, term)) return true;
            if ((scope & SettingsUiProfileSearchScope.Key) != 0 && Contains(item.Key, term)) return true;
            if ((scope & SettingsUiProfileSearchScope.Value) != 0 && (Contains(item.DisplayValue, term) || Contains(item.RawValue, term))) return true;
            if ((scope & SettingsUiProfileSearchScope.Description) != 0 && Contains(item.Description, term)) return true;
            return false;
        }

        private static bool Contains(string? haystack, string needle) =>
            !string.IsNullOrEmpty(haystack) && haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;

        public SettingsUiProfileValidationResult ValidateEdit(SettingsUiProfileFileModel file, SettingsUiProfileEntryKey key, string newText, bool forceJson = false)
        {
            if (file == null) throw new ArgumentNullException(nameof(file));
            lock (_gate)
            {
                if (!TryGetSafeFullPath(file.FileName, out var fullPath))
                    return Invalid("非法或根外配置文件路径。");
                var loadedMap = GetLoadedMap();
                loadedMap.TryGetValue(fullPath, out var cfs);
                var modelItem = file.Find(key.Section, key.Key);
                if (IsJsonFileName(Path.GetFileName(fullPath)) && (cfs == null || cfs.Count == 0))
                {
                    if (modelItem == null || !modelItem.IsJsonDocument)
                        return Invalid("独立 JSON 文件仅接受模型文档条目的 EntryKey 进行整文档编辑。");
                    return ValidateValue(modelItem, null, key.Section, key.Key, newText ?? string.Empty, true);
                }
                ConfigEntryBase? bound = FindBoundEntry(cfs, key.Section, key.Key);
                return ValidateValue(modelItem, bound, key.Section, key.Key, newText ?? string.Empty, forceJson);
            }
        }

        public SettingsUiProfileValidationResult ValidateEdit(string fileName, string section, string settingKey, string newText, bool forceJson = false)
        {
            var file = LoadFile(fileName);
            if (file == null) return Invalid("找不到或不允许访问配置文件：" + fileName);
            return ValidateEdit(file, new SettingsUiProfileEntryKey(section, settingKey), newText, forceJson);
        }

        public static bool TryValidateJson(string text, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                error = "JSON 文本为空。";
                return false;
            }
            try
            {
                using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
                return true;
            }
            catch (JsonException ex)
            {
                error = $"第 {ex.LineNumber + 1} 行附近：{ex.Message}";
                return false;
            }
        }

        public SettingsUiProfileSaveResult SaveEdits(SettingsUiProfileFileModel file, IReadOnlyDictionary<SettingsUiProfileEntryKey, string> edits, bool forceJson = false)
        {
            if (file == null) throw new ArgumentNullException(nameof(file));
            return SaveEditsInternal(file.FileName, file.FullPath, file.Version, edits, forceJson);
        }

        public SettingsUiProfileSaveResult SaveEdits(string fileName, string expectedVersion, IReadOnlyDictionary<SettingsUiProfileEntryKey, string> edits, bool forceJson = false) =>
            SaveEditsInternal(fileName, null, expectedVersion, edits, forceJson);

        private SettingsUiProfileSaveResult SaveEditsInternal(string fileName, string? expectedFullPath, string? expectedVersion, IReadOnlyDictionary<SettingsUiProfileEntryKey, string>? edits, bool forceJson)
        {
            lock (_gate)
            {
                if (!TryGetSafeFullPath(fileName, out var fullPath))
                    return Fail(SettingsUiProfileSaveStatus.UnsafePath, "路径不安全（仅允许当前配置根目录下非链接、非备份目录的 .cfg/.json 文件）。");
                if (expectedFullPath != null &&
                    (!Path.GetFullPath(expectedFullPath).Equals(fullPath, StringComparison.OrdinalIgnoreCase) || !IsSafeFullPath(expectedFullPath)))
                    return Fail(SettingsUiProfileSaveStatus.UnsafePath, "模型路径与目标配置根目录不匹配。");

                if (edits == null || edits.Count == 0)
                    return new SettingsUiProfileSaveResult { Status = SettingsUiProfileSaveStatus.NoChanges, Message = "没有需要保存的修改。" };

                var loadedMap = GetLoadedMap();
                loadedMap.TryGetValue(fullPath, out var loadedList);
                var cfList = loadedList ?? new List<ConfigFile>();
                bool existsOnDisk = File.Exists(fullPath);
                if (!existsOnDisk && cfList.Count == 0)
                    return Fail(SettingsUiProfileSaveStatus.Failed, "目标配置文件不存在且非运行中已加载配置，拒绝新建陌生文件。");

                byte[] originalBytes;
                try { originalBytes = existsOnDisk ? ReadAllBytesShared(fullPath) : Array.Empty<byte>(); }
                catch (Exception ex) { return Fail(SettingsUiProfileSaveStatus.Failed, "读取当前配置失败：" + ex.Message); }

                string currentHash = existsOnDisk ? Sha256Hex(originalBytes) : string.Empty;
                string expected = expectedVersion ?? string.Empty;
                if (!string.Equals(expected, currentHash, StringComparison.OrdinalIgnoreCase))
                    return Fail(SettingsUiProfileSaveStatus.Conflict, "文件已被外部修改或删除，已拒绝覆盖保存；请刷新模型后重试。");

                // 1. 全部在内存中解析与校验，任何一项失败都不写盘、不改运行时内存。
                bool isJsonDoc = IsJsonFileName(Path.GetFileName(fullPath)) && cfList.Count == 0;
                var diskModel = BuildFileModel(fullPath, cfList);
                var validations = new List<(SettingsUiProfileEntryKey Key, ConfigEntryBase? Bound, SettingsUiProfileValidationResult Value)>();
                var errors = new List<string>();
                if (isJsonDoc && edits.Count != 1)
                    errors.Add("独立 JSON 文件为单条整文档编辑，一次只能提交模型文档条目的修改。");

                foreach (var pair in edits)
                {
                    var modelItem = diskModel.Find(pair.Key.Section, pair.Key.Key);
                    if (isJsonDoc && (modelItem == null || !modelItem.IsJsonDocument))
                    {
                        errors.Add("独立 JSON 文件仅接受模型文档条目的 EntryKey 进行整文档编辑。");
                        continue;
                    }
                    var bound = isJsonDoc ? null : FindBoundEntry(cfList, pair.Key.Section, pair.Key.Key);
                    var value = ValidateValue(modelItem, bound, pair.Key.Section, pair.Key.Key, pair.Value ?? string.Empty, isJsonDoc || forceJson);
                    if (!value.IsValid)
                        errors.Add($"[{pair.Key.Section}] {pair.Key.Key}：{value.Error}");
                    else if (!isJsonDoc && modelItem != null && string.Equals(modelItem.DisplayValue, value.DisplayValue, StringComparison.Ordinal))
                        continue; // 同值不重写，保留原文注释/引号/多行格式
                    validations.Add((pair.Key, bound, value));
                }
                if (errors.Count > 0)
                    return new SettingsUiProfileSaveResult { Status = SettingsUiProfileSaveStatus.ValidationFailed, Message = "部分配置项校验未通过，未写入任何修改。", ValidationErrors = errors };
                if (validations.Count == 0)
                    return new SettingsUiProfileSaveResult { Status = SettingsUiProfileSaveStatus.NoChanges, Message = "没有需要保存的修改。" };

                byte[] newBytes;
                if (isJsonDoc)
                    newBytes = EncodeUtf8(validations[0].Value.DisplayValue, HasUtf8Bom(originalBytes));
                else
                {
                    string newText = ApplyTextPatch(DecodeUtf8(originalBytes, out _), validations.Select(v => new TextChange(v.Key.Section, v.Key.Key, v.Value.CanonicalToml)).ToList());
                    newBytes = EncodeUtf8(newText, HasUtf8Bom(originalBytes));
                }
                if (newBytes.SequenceEqual(originalBytes))
                    return new SettingsUiProfileSaveResult { Status = SettingsUiProfileSaveStatus.NoChanges, Message = "修改值与原值相同，无需写入。" };

                // 2. 备份原始字节（写入根内 HawCoreBackups 子目录；备份目录或任意段为链接/重解析点时拒写）。
                string? backupPath = null;
                if (existsOnDisk)
                {
                    try
                    {
                        string backupRoot = Path.Combine(_rootFull, BackupRootFolderName);
                        if (!IsSafeBackupChain(backupRoot))
                            throw new IOException("备份目录不安全（HawCoreBackups 为链接/重解析点或位于根外），已拒绝写入。");
                        string backupDir = Path.Combine(backupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                        backupPath = Path.Combine(backupDir, Path.GetRelativePath(_rootFull, fullPath));
                        string? backupParent = Path.GetDirectoryName(backupPath);
                        if (!string.IsNullOrEmpty(backupParent))
                        {
                            if (!IsSafeBackupChain(backupParent))
                                throw new IOException("备份路径含链接/重解析点，已拒绝写入。");
                            Directory.CreateDirectory(backupParent);
                            if (!IsSafeBackupChain(backupParent))
                                throw new IOException("创建备份目录后检测到链接/重解析点，已拒绝写入。");
                        }
                        if (!IsSafeBackupChain(backupPath) || (File.Exists(backupPath) && IsReparsePoint(backupPath)))
                            throw new IOException("备份文件路径不安全，已拒绝写入。");
                        using (var bfs = new FileStream(backupPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            bfs.Write(originalBytes, 0, originalBytes.Length);
                    }
                    catch (Exception ex)
                    {
                        return Fail(SettingsUiProfileSaveStatus.Failed, "创建备份失败，已拒绝写入：" + ex.Message);
                    }
                }

                // 3. 先写目标同目录临时文件，随后同目录原子替换，避免非原子覆盖。
                string targetDir = Path.GetDirectoryName(fullPath) ?? _rootFull;
                string tmpPath = Path.Combine(targetDir, ".hawcore-tmp-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using var tfs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    tfs.Write(newBytes, 0, newBytes.Length);
                }
                catch (Exception ex)
                {
                    TryDeleteQuietly(tmpPath);
                    return Fail(SettingsUiProfileSaveStatus.Failed, "写入临时文件失败，未修改目标配置：" + ex.Message);
                }

                var oldValues = new List<(ConfigEntryBase Entry, object? Value)>();
                var oldSaveOnSetMap = new Dictionary<ConfigFile, bool>();
                bool conflictDuringWrite = false;
                try
                {
                    if (cfList.Count > 0)
                    {
                        foreach (var c in cfList)
                        {
                            oldSaveOnSetMap[c] = c.SaveOnConfigSet;
                            c.SaveOnConfigSet = false;
                        }

                        var desiredByEntry = new Dictionary<ConfigEntryBase, object?>();
                        foreach (var v in validations)
                        {
                            foreach (var targetEntry in FindAllBoundEntries(cfList, v.Key.Section, v.Key.Key))
                            {
                                if (!desiredByEntry.ContainsKey(targetEntry))
                                {
                                    oldValues.Add((targetEntry, targetEntry.BoxedValue));
                                    desiredByEntry[targetEntry] = v.Value.ConvertedValue;
                                }
                            }
                        }
                        foreach (var pair in desiredByEntry)
                        {
                            pair.Key.BoxedValue = pair.Value!;
                            if (!Equals(pair.Key.BoxedValue, pair.Value))
                                throw new InvalidOperationException($"模组监听器拒绝了值并回滚：{pair.Key.Definition.Section}.{pair.Key.Definition.Key}");
                        }
                    }

                    // 覆盖前二次校验路径与磁盘未变，防止写临时文件期间的外部写入被静默吞掉。
                    if (!IsSafeFullPath(fullPath))
                    {
                        conflictDuringWrite = true;
                        throw new IOException("覆盖前检测到路径或链接状态发生变化。");
                    }
                    if (existsOnDisk)
                    {
                        string latestHash = File.Exists(fullPath) ? Sha256Hex(ReadAllBytesShared(fullPath)) : string.Empty;
                        if (!string.Equals(latestHash, currentHash, StringComparison.OrdinalIgnoreCase))
                        {
                            conflictDuringWrite = true;
                            throw new IOException("覆盖前检测到外部并发修改。");
                        }
                    }

                    if (existsOnDisk)
                    {
                        File.Move(tmpPath, fullPath, overwrite: true);
                    }
                    else
                    {
                        File.Move(tmpPath, fullPath);
                    }

                    string writtenHash = Sha256Hex(ReadAllBytesShared(fullPath));
                    if (!string.Equals(writtenHash, Sha256Hex(newBytes), StringComparison.OrdinalIgnoreCase))
                        throw new IOException("写入后回读校验不一致。");

                    TryDeleteQuietly(tmpPath);
                    string hotSummary = BuildSaveHotSummary(cfList.Count > 0, validations.Count(v => v.Bound != null));
                    return new SettingsUiProfileSaveResult
                    {
                        Status = SettingsUiProfileSaveStatus.Saved,
                        Message = $"已保存 {validations.Count} 项修改。",
                        BackupPath = backupPath,
                        NewVersion = writtenHash,
                        HotApplySummary = hotSummary,
                    };
                }
                catch (Exception ex)
                {
                    // 逐项校验内存回滚，任何一项失败都如实记录，不误报“已回滚”。
                    var memoryErrors = new List<string>();
                    foreach (var (entry, oldVal) in oldValues)
                    {
                        string label = entry.Definition.Section + "." + entry.Definition.Key;
                        try
                        {
                            if (!Equals(entry.BoxedValue, oldVal)) entry.BoxedValue = oldVal;
                            if (!Equals(entry.BoxedValue, oldVal))
                                memoryErrors.Add("内存回滚失败：" + label + " 回滚后值不匹配（期望 " + FormatDisplayValue(oldVal) + "，实际 " + FormatDisplayValue(entry.BoxedValue) + "）");
                        }
                        catch (Exception me)
                        {
                            memoryErrors.Add("内存回滚异常：" + label + "：" + me.Message);
                        }
                    }
                    bool memoryRestored = memoryErrors.Count == 0;

                    // 回滚磁盘：只恢复我们写入的新内容；第三方并发修改或路径不安全时保留现状并如实报告。
                    var diskOutcome = RollbackDisk(fullPath, originalBytes, currentHash, newBytes, existsOnDisk, backupPath);
                    bool thirdPartyChangedDisk = diskOutcome.ThirdParty;
                    bool unsafeSkipped = diskOutcome.UnsafeSkipped;
                    bool diskRestored = diskOutcome.Restored;
                    var rollbackErrors = new List<string>(memoryErrors);
                    if (!diskRestored && !string.IsNullOrEmpty(diskOutcome.Note)) rollbackErrors.Add(diskOutcome.Note);

                    string memoryNote = memoryRestored
                        ? "内存已逐项校验回滚（" + oldValues.Count + " 项）。"
                        : "内存回滚失败：" + string.Join("；", memoryErrors) + "。";
                    string diskNote = diskOutcome.Note ?? (diskRestored ? "磁盘已回读校验为保存前状态。" : "磁盘未恢复。");
                    var validationErrors = new List<string> { ex.Message };
                    validationErrors.AddRange(rollbackErrors);
                    return new SettingsUiProfileSaveResult
                    {
                        Status = (conflictDuringWrite || thirdPartyChangedDisk || unsafeSkipped) ? SettingsUiProfileSaveStatus.Conflict : SettingsUiProfileSaveStatus.Failed,
                        Message = (conflictDuringWrite ? "检测到外部并发修改，已中止保存。" : "保存失败：" + ex.Message) + memoryNote + diskNote,
                        BackupPath = backupPath,
                        ValidationErrors = validationErrors,
                    };
                }
                finally
                {
                    foreach (var kv in oldSaveOnSetMap) kv.Key.SaveOnConfigSet = kv.Value;
                    TryDeleteQuietly(tmpPath);
                }
            }
        }

        private static string BuildSaveHotSummary(bool isLoaded, int boundCount)
        {
            if (!isLoaded) return "未加载配置：本次仅写入当前档位磁盘文件，不热生效；需重启游戏或由模组自行重读配置后生效。";
            var parts = new List<string>();
            if (boundCount > 0) parts.Add($"{boundCount} 个已绑定项已更新内存并触发 SettingChanged（监听该事件的模组立即生效；仅在启动时读取的模组仍需重启）");
            parts.Add("未绑定键仅写入文件，需重载配置或重启游戏后生效");
            return string.Join("；", parts) + "。";
        }

        // ---------------- 模型构建 ----------------

        private SettingsUiProfileFileModel BuildFileModel(string fullPath, List<ConfigFile>? loadedConfigs)
        {
            byte[] bytes = File.Exists(fullPath) ? ReadAllBytesShared(fullPath) : Array.Empty<byte>();
            string version = bytes.Length > 0 || File.Exists(fullPath) ? Sha256Hex(bytes) : string.Empty;
            string text = DecodeUtf8(bytes, out _);
            string relName = GetRelativeFileName(fullPath);
            bool fileLoaded = loadedConfigs != null && loadedConfigs.Count > 0;
            if (!fileLoaded && IsJsonFileName(Path.GetFileName(fullPath)))
            {
                bool roJson = File.Exists(fullPath) && (File.GetAttributes(fullPath) & FileAttributes.ReadOnly) != 0;
                var jsonItem = new SettingsUiProfileEntryModel
                {
                    FileName = relName,
                    Section = string.Empty,
                    Key = relName,
                    ValueKind = SettingsUiProfileValueKind.Json,
                    DisplayValue = text,
                    RawValue = text,
                    Description = "独立 JSON 文件（整文档编辑，原样保留换行与文本格式，不做配置转义）",
                    TypeName = "JSON",
                    IsLoaded = false,
                    IsBound = false,
                    IsJson = true,
                    IsJsonDocument = true,
                    IsReadOnly = roJson,
                    HotApply = SettingsUiProfileHotApply.UnloadedDiskOnly,
                    HotApplyHint = "独立 JSON 文件：仅写入磁盘文件，不触发热生效；需重启游戏或由模组自行重读文件后生效。",
                };
                return new SettingsUiProfileFileModel
                {
                    FileName = relName,
                    PluginName = Path.GetFileNameWithoutExtension(fullPath),
                    FullPath = fullPath,
                    Version = version,
                    IsLoaded = false,
                    IsJsonDocument = true,
                    IsReadOnly = roJson,
                    HotApplySummary = BuildSaveHotSummary(false, 0),
                    Sections = new List<SettingsUiProfileSectionModel>
                    {
                        new() { Name = string.Empty, Entries = new List<SettingsUiProfileEntryModel> { jsonItem } }
                    },
                };
            }
            var doc = ParseDocument(text);

            ConfigFile? primaryCf = fileLoaded ? loadedConfigs![0] : null;
            var boundByKey = new Dictionary<SettingsUiProfileEntryKey, ConfigEntryBase>();
            if (loadedConfigs != null)
            {
                foreach (var cfItem in loadedConfigs)
                {
                    foreach (var kv in cfItem)
                    {
                        var k = new SettingsUiProfileEntryKey(kv.Key.Section, kv.Key.Key);
                        if (kv.Value != null && !boundByKey.ContainsKey(k)) boundByKey[k] = kv.Value;
                    }
                }
            }

            // 合并磁盘行与已绑定条目（保持磁盘 Section/键出现顺序，新增绑定项追加到对应 Section 末尾）
            var orderedKeys = new List<SettingsUiProfileEntryKey>();
            var lineInfoByKey = new Dictionary<SettingsUiProfileEntryKey, ParsedEntry>();
            var sectionOrder = new List<string>();
            foreach (var pe in doc.Entries)
            {
                var k = new SettingsUiProfileEntryKey(pe.Section, pe.Key);
                if (!lineInfoByKey.ContainsKey(k)) orderedKeys.Add(k);
                lineInfoByKey[k] = pe; // 同键重复行以最后出现为准（与 BepInEx Reload 一致）
            }
            foreach (var key in orderedKeys)
                if (!sectionOrder.Contains(key.Section, StringComparer.Ordinal)) sectionOrder.Add(key.Section);

            foreach (var key in boundByKey.Keys)
            {
                if (!lineInfoByKey.ContainsKey(key))
                {
                    orderedKeys.Add(key);
                    if (!sectionOrder.Contains(key.Section, StringComparer.Ordinal)) sectionOrder.Add(key.Section);
                }
            }

            var itemsByKey = new Dictionary<SettingsUiProfileEntryKey, SettingsUiProfileEntryModel>();
            foreach (var key in orderedKeys)
            {
                lineInfoByKey.TryGetValue(key, out var lineInfo);
                boundByKey.TryGetValue(key, out var bound);
                string rawValue = lineInfo?.RawValue ?? (bound != null ? TomlTypeConverter.ConvertToString(bound.BoxedValue, bound.SettingType) : string.Empty);
                string display = bound != null && lineInfo == null
                    ? FormatDisplayValue(bound.BoxedValue)
                    : FormatRawDisplay(rawValue, bound);
                itemsByKey[key] = BuildEntryModel(fullPath, relName, fileLoaded, key, rawValue, display, bound, lineInfo);
            }

            var sections = new List<SettingsUiProfileSectionModel>();
            foreach (var secName in sectionOrder)
            {
                var secItems = orderedKeys.Where(k => string.Equals(k.Section, secName, StringComparison.Ordinal)).Select(k => itemsByKey[k]).ToList();
                if (secItems.Count > 0)
                    sections.Add(new SettingsUiProfileSectionModel { Name = secName, Entries = secItems });
            }

            return new SettingsUiProfileFileModel
            {
                FileName = relName,
                PluginName = ResolvePluginName(fullPath, primaryCf),
                FullPath = fullPath,
                Version = version,
                IsLoaded = fileLoaded,
                IsReadOnly = File.Exists(fullPath) && (File.GetAttributes(fullPath) & FileAttributes.ReadOnly) != 0,
                HotApplySummary = BuildSaveHotSummary(fileLoaded, boundByKey.Count),
                Sections = sections,
            };
        }

        private static SettingsUiProfileEntryModel BuildEntryModel(string fullPath, string fileName, bool fileLoaded, SettingsUiProfileEntryKey key, string rawValue, string display, ConfigEntryBase? bound, ParsedEntry? lineInfo)
        {
            bool isJson = (bound?.SettingType == typeof(string) || (bound == null && rawValue.TrimStart().StartsWith("\"")))
                && LooksLikeJsonStart(display) && TryValidateJson(display, out _);
            var kind = bound != null ? MapTypeKind(bound.SettingType, isJson) : InferLiteralKind(rawValue, isJson);
            var options = bound != null ? ResolveOptions(bound) : lineInfo?.Options ?? Array.Empty<string>();
            if (bound == null && options.Count > 0 && kind == SettingsUiProfileValueKind.String)
                kind = SettingsUiProfileValueKind.Enum;

            SettingsUiProfileHotApply hotApply;
            string hotHint;
            if (!fileLoaded)
            {
                hotApply = SettingsUiProfileHotApply.UnloadedDiskOnly;
                hotHint = "未加载配置：仅写入磁盘文件，不热生效；需重启游戏或由模组自行重读配置后生效。";
            }
            else if (bound == null)
            {
                hotApply = SettingsUiProfileHotApply.UnboundDiskOnly;
                hotHint = "该键未在运行中的模组配置里绑定：仅写入磁盘文件，需模组重载配置或重启游戏后生效。";
            }
            else
            {
                hotApply = SettingsUiProfileHotApply.ImmediateEvent;
                hotHint = "已加载绑定项：保存后立即更新内存并触发 SettingChanged 通知；监听该通知的模组即时生效，仅在启动时读取的模组仍需重启。";
            }

            return new SettingsUiProfileEntryModel
            {
                FileName = fileName,
                Section = key.Section,
                Key = key.Key,
                ValueKind = kind,
                DisplayValue = display,
                RawValue = rawValue,
                DefaultDisplay = bound != null ? FormatDisplayValue(bound.DefaultValue) : lineInfo?.DefaultValue ?? string.Empty,
                Description = bound?.Description?.Description ?? lineInfo?.Description ?? string.Empty,
                TypeName = bound?.SettingType.Name ?? (string.IsNullOrEmpty(lineInfo?.TypeName) ? kind.ToString() : lineInfo.TypeName),
                Options = options,
                IsLoaded = fileLoaded,
                IsBound = bound != null,
                IsJson = isJson,
                IsReadOnly = File.Exists(fullPath) && (File.GetAttributes(fullPath) & FileAttributes.ReadOnly) != 0,
                HotApply = hotApply,
                HotApplyHint = hotHint,
            };
        }

        // ---------------- 值校验与序列化 ----------------

        private static SettingsUiProfileValidationResult ValidateValue(SettingsUiProfileEntryModel? modelItem, ConfigEntryBase? bound, string section, string key, string newText, bool forceJson)
        {
            try
            {
                if (modelItem != null && modelItem.IsJsonDocument)
                {
                    if (!TryValidateJson(newText, out var docJsonErr)) return Invalid("JSON 文本校验失败（" + docJsonErr + "）。");
                    return Valid(newText, newText, newText);
                }
                if (bound != null)
                {
                    if (bound.SettingType == typeof(string))
                    {
                        string plain = newText;
                        bool isJsonField = forceJson || (modelItem?.IsJson ?? LooksLikeJsonStart(plain) && TryValidateJson(plain, out _));
                        if (isJsonField && !TryValidateJson(plain, out var jsonErr))
                            return Invalid("JSON 文本校验失败（" + jsonErr + "）。");
                        var acceptStr = bound.Description?.AcceptableValues;
                        if (acceptStr != null && !acceptStr.IsValid(plain))
                            return Invalid("值不在允许范围内：" + acceptStr.ToDescriptionString());

                        string canon = TomlTypeConverter.ConvertToString(plain, typeof(string));
                        return Valid(canon, plain, plain);
                    }

                    string trim = newText.Trim();
                    if (trim.Length == 0) return Invalid("值不能为空。");
                    object converted = TomlTypeConverter.ConvertToValue(trim, bound.SettingType);
                    var accept = bound.Description?.AcceptableValues;
                    if (accept != null && !accept.IsValid(converted))
                        return Invalid("值超出允许范围（" + accept.ToDescriptionString() + "），已拒绝（不做静默截断）。");

                    string canonical = TomlTypeConverter.ConvertToString(converted, bound.SettingType);
                    return Valid(canonical, FormatDisplayValue(converted), converted);
                }

                // 未绑定/未加载：按原 TOML 字面量类型或新键字面量校验
                if (modelItem != null)
                {
                    if (modelItem.Options.Count > 0 && !modelItem.Options.Contains(newText.Trim(), StringComparer.Ordinal))
                        return Invalid("请选择配置文件声明的候选值。");
                    switch (modelItem.ValueKind)
                    {
                        case SettingsUiProfileValueKind.Enum:
                            string selected = newText.Trim();
                            return Valid(selected, selected, selected);
                        case SettingsUiProfileValueKind.Boolean:
                            if (!TryParseBoolStrict(newText, out bool b)) return Invalid("布尔值只能填写 true 或 false。");
                            return Valid(b ? "true" : "false", b ? "true" : "false", b);
                        case SettingsUiProfileValueKind.Integer:
                            if (!long.TryParse(newText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long num))
                                return Invalid("请输入有效的整数。");
                            string numCanon = num.ToString(CultureInfo.InvariantCulture);
                            return Valid(numCanon, numCanon, num);
                        case SettingsUiProfileValueKind.Float:
                            if (!double.TryParse(newText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double dbl) || double.IsNaN(dbl) || double.IsInfinity(dbl))
                                return Invalid("请输入有效的浮点数（使用小数点 .）。");
                            string dCanon = dbl.ToString("R", CultureInfo.InvariantCulture);
                            return Valid(dCanon, dCanon, dbl);
                        case SettingsUiProfileValueKind.Array:
                            string arr = newText.Trim();
                            if (!arr.StartsWith("[") || !arr.EndsWith("]")) return Invalid("数组值需使用 [ ... ] 格式。");
                            return Valid(arr, arr, arr);
                        case SettingsUiProfileValueKind.Json:
                        case SettingsUiProfileValueKind.String:
                        default:
                            string plain = newText;
                            bool mustJson = forceJson || modelItem.ValueKind == SettingsUiProfileValueKind.Json || modelItem.IsJson;
                            if (mustJson && !TryValidateJson(plain, out var jerr)) return Invalid("JSON 文本校验失败（" + jerr + "）。");
                            string sCanon = TomlTypeConverter.ConvertToString(plain, typeof(string));
                            return Valid(sCanon, plain, plain);
                    }
                }

                // 全新键：按输入推断字面量（布尔/整数/数组/引号字符串/普通文本）
                string inputTrim = newText.Trim();
                if (TryParseBoolStrict(inputTrim, out bool newBool))
                    return Valid(newBool ? "true" : "false", newBool ? "true" : "false", newBool);
                if (Regex.IsMatch(inputTrim, @"^[+-]?\d+$") && long.TryParse(inputTrim, NumberStyles.Integer, CultureInfo.InvariantCulture, out long newInt))
                    return Valid(newInt.ToString(CultureInfo.InvariantCulture), newInt.ToString(CultureInfo.InvariantCulture), newInt);
                if (inputTrim.StartsWith("[") && inputTrim.EndsWith("]"))
                    return Valid(inputTrim, inputTrim, inputTrim);

                string newPlain = newText;
                if (forceJson && !TryValidateJson(newPlain, out var newJsonErr)) return Invalid("JSON 文本校验失败（" + newJsonErr + "）。");
                string newCanon = TomlTypeConverter.ConvertToString(newPlain, typeof(string));
                return Valid(newCanon, newPlain, newPlain);
            }
            catch (Exception ex)
            {
                return Invalid("值类型不匹配或格式错误：" + ex.Message);
            }
        }

        private static bool TryParseBoolStrict(string text, out bool value)
        {
            string t = text.Trim();
            if (t.Equals("true", StringComparison.OrdinalIgnoreCase)) { value = true; return true; }
            if (t.Equals("false", StringComparison.OrdinalIgnoreCase)) { value = false; return true; }
            value = false; return false;
        }

        private static SettingsUiProfileValidationResult Valid(string canonical, string display, object? converted) =>
            new() { IsValid = true, CanonicalToml = canonical, DisplayValue = display, ConvertedValue = converted };

        private static SettingsUiProfileValidationResult Invalid(string error) =>
            new() { IsValid = false, Error = error };

        private static SettingsUiProfileSaveResult Fail(SettingsUiProfileSaveStatus status, string message) =>
            new() { Status = status, Message = message };

        private static bool LooksLikeJsonStart(string text)
        {
            string t = text.TrimStart();
            return t.StartsWith("{") || t.StartsWith("[");
        }

        private static SettingsUiProfileValueKind MapTypeKind(Type type, bool isJson)
        {
            if (type == typeof(string)) return isJson ? SettingsUiProfileValueKind.Json : SettingsUiProfileValueKind.String;
            if (type == typeof(bool)) return SettingsUiProfileValueKind.Boolean;
            if (type.IsEnum) return SettingsUiProfileValueKind.Enum;
            if (type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) ||
                type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong)) return SettingsUiProfileValueKind.Integer;
            if (type == typeof(float) || type == typeof(double) || type == typeof(decimal)) return SettingsUiProfileValueKind.Float;
            if (type.IsArray || (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(List<>) || type.GetGenericTypeDefinition() == typeof(IList<>))))
                return SettingsUiProfileValueKind.Array;
            return SettingsUiProfileValueKind.Other;
        }

        private static SettingsUiProfileValueKind InferLiteralKind(string rawValue, bool isJson)
        {
            string t = rawValue.Trim();
            if (t == "true" || t == "false") return SettingsUiProfileValueKind.Boolean;
            if (Regex.IsMatch(t, @"^[+-]?\d+$")) return SettingsUiProfileValueKind.Integer;
            if (Regex.IsMatch(t, @"^[+-]?(\d+\.\d*|\d*\.\d+|\d+)[eE][+-]?\d+$|^[+-]?(\d+\.\d*|\d*\.\d+)$")) return SettingsUiProfileValueKind.Float;
            if (t.StartsWith("[") && t.EndsWith("]")) return SettingsUiProfileValueKind.Array;
            return SettingsUiProfileValueKind.String;
        }

        private static string FormatDisplayValue(object? value)
        {
            if (value == null) return string.Empty;
            if (value is string s) return s;
            if (value is bool b) return b ? "true" : "false";
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        private static string FormatRawDisplay(string rawValue, ConfigEntryBase? bound)
        {
            string t = rawValue.Trim();
            bool isStringLike = bound == null || bound.SettingType == typeof(string) || InferLiteralKind(t, false) == SettingsUiProfileValueKind.String;
            if (isStringLike)
            {
                try { return TomlTypeConverter.ConvertToValue(rawValue, typeof(string)) as string ?? rawValue; }
                catch { return rawValue; }
            }
            return t;
        }

        private static IReadOnlyList<string> ResolveOptions(ConfigEntryBase? bound)
        {
            if (bound == null) return Array.Empty<string>();
            var list = ReadAcceptableOptions(bound.Description?.AcceptableValues);
            if (list.Count > 0) return list;
            if (bound.SettingType.IsEnum && !bound.SettingType.IsDefined(typeof(FlagsAttribute), false)) return Enum.GetNames(bound.SettingType);
            return list;
        }

        private static IReadOnlyList<string> ReadAcceptableOptions(AcceptableValueBase? acceptable)
        {
            if (acceptable == null) return Array.Empty<string>();
            try
            {
                var prop = acceptable.GetType().GetProperty("AcceptableValues", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    ?? acceptable.GetType().GetProperty("Values", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (prop?.GetValue(acceptable) is IEnumerable seq)
                    return seq.Cast<object?>().Select(v => FormatDisplayValue(v)).Where(s => s.Length > 0).ToList();
            }
            catch { }
            return Array.Empty<string>();
        }

        // ---------------- 原文行级补丁（保留注释/空行/Section 顺序/未知键） ----------------

        private sealed record ParsedEntry(int LineIndex, string Section, string Key, string RawValue, string TypeName, string DefaultValue, string Description, IReadOnlyList<string> Options);
        private sealed class ParsedDocument
        {
            public List<string> Lines = new();
            public string Newline = "\r\n";
            public bool EndsWithNewline = true;
            public List<string> Sections = new();
            public List<ParsedEntry> Entries = new();
        }

        private sealed record TextChange(string Section, string Key, string CanonicalToml);

        private static ParsedDocument ParseDocument(string text)
        {
            var doc = new ParsedDocument();
            int crlf = text.IndexOf("\r\n", StringComparison.Ordinal);
            int lf = text.IndexOf('\n');
            doc.Newline = crlf >= 0 && (lf < 0 || crlf <= lf) ? "\r\n" : (lf >= 0 ? "\n" : (Environment.NewLine ?? "\r\n"));

            string normalized = text.Replace("\r\n", "\n");
            doc.EndsWithNewline = normalized.Length == 0 || normalized.EndsWith("\n");
            string[] split = normalized.Split('\n');
            int count = split.Length - (normalized.EndsWith("\n") ? 1 : 0);
            for (int i = 0; i < count; i++) doc.Lines.Add(split[i]);

            string currentSection = string.Empty;
            string type = "", defaultValue = "";
            var description = new List<string>();
            IReadOnlyList<string> options = Array.Empty<string>();
            bool flags = false;
            void ClearMetadata() { type = defaultValue = ""; description.Clear(); options = Array.Empty<string>(); flags = false; }
            for (int i = 0; i < doc.Lines.Count; i++)
            {
                string trimmed = doc.Lines[i].Trim();
                if (trimmed.Length == 0) { ClearMetadata(); continue; }
                if (trimmed.StartsWith("##")) { description.Add(trimmed.Substring(2).Trim()); continue; }
                if (trimmed.StartsWith("#"))
                {
                    string comment = trimmed.Substring(1).Trim();
                    const string st = "Setting type:", dv = "Default value:", av = "Acceptable values:";
                    if (comment.StartsWith(st, StringComparison.OrdinalIgnoreCase)) type = comment.Substring(st.Length).Trim();
                    else if (comment.StartsWith(dv, StringComparison.OrdinalIgnoreCase)) defaultValue = comment.Substring(dv.Length).Trim();
                    else if (comment.StartsWith(av, StringComparison.OrdinalIgnoreCase))
                        options = comment.Substring(av.Length).Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
                    else if (comment.Contains("multiple values", StringComparison.OrdinalIgnoreCase)) flags = true;
                    continue;
                }
                if (trimmed.StartsWith(";")) { ClearMetadata(); continue; }
                if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
                {
                    ClearMetadata();
                    currentSection = UnquoteName(trimmed.Substring(1, trimmed.Length - 2).Trim());
                    if (!doc.Sections.Contains(currentSection, StringComparer.Ordinal)) doc.Sections.Add(currentSection);
                    continue;
                }
                int eq = trimmed.IndexOf('=');
                if (eq <= 0) { ClearMetadata(); continue; }
                string key = UnquoteName(trimmed.Substring(0, eq).Trim());
                if (key.Length == 0) { ClearMetadata(); continue; }
                string rawVal = trimmed.Substring(eq + 1).Trim();
                doc.Entries.Add(new ParsedEntry(i, currentSection, key, rawVal, type, defaultValue, string.Join("\n", description), flags ? Array.Empty<string>() : options));
                ClearMetadata();
            }
            return doc;
        }

        private static string UnquoteName(string name) =>
            name.Length >= 2 && name[0] == '"' && name[name.Length - 1] == '"' ? name.Substring(1, name.Length - 2) : name;

        private static string ApplyTextPatch(string originalText, List<TextChange> changes)
        {
            var doc = ParseDocument(originalText);
            var lines = new List<string>(doc.Lines);
            var byPair = new Dictionary<SettingsUiProfileEntryKey, TextChange>();
            foreach (var c in changes) byPair[new SettingsUiProfileEntryKey(c.Section, c.Key)] = c;

            // 第一遍：替换所有已存在的匹配行（保留原缩进与原键名拼写）
            string currentSection = string.Empty;
            var replaced = new HashSet<SettingsUiProfileEntryKey>();
            for (int i = 0; i < lines.Count; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("#") || trimmed.StartsWith(";")) continue;
                if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
                {
                    currentSection = UnquoteName(trimmed.Substring(1, trimmed.Length - 2).Trim());
                    continue;
                }
                int eq = trimmed.IndexOf('=');
                if (eq <= 0) continue;
                string rawKeyPart = trimmed.Substring(0, eq).Trim();
                string key = UnquoteName(rawKeyPart);
                var mapKey = new SettingsUiProfileEntryKey(currentSection, key);
                if (!byPair.TryGetValue(mapKey, out var change)) continue;

                string indent = lines[i].Substring(0, lines[i].Length - lines[i].TrimStart().Length);
                lines[i] = indent + rawKeyPart + " = " + change.CanonicalToml;
                replaced.Add(mapKey);
            }

            // 第二遍：追加未在原文件中出现的键到对应 Section 末尾（倒序插入避免索引偏移）
            var additions = changes.Where(c => !replaced.Contains(new SettingsUiProfileEntryKey(c.Section, c.Key))).ToList();
            foreach (var group in additions.GroupBy(c => c.Section).OrderByDescending(g => FindSectionHeaderIndex(lines, g.Key) is int idx && idx >= 0 ? idx : int.MaxValue))
            {
                var newLines = group.Select(c => c.Key + " = " + c.CanonicalToml).ToList();
                int headerIdx = FindSectionHeaderIndex(lines, group.Key);
                if (headerIdx < 0)
                {
                    if (string.IsNullOrEmpty(group.Key))
                    {
                        // 空节（顶部无节键 / 被 BepInEx 忽略的 [S] # note 之后的键）插到第一个真正节头之前，不新增节头。
                        int insertAt = lines.Count;
                        for (int i = 0; i < lines.Count; i++)
                        {
                            string t = lines[i].Trim();
                            if (t.StartsWith("[") && t.EndsWith("]")) { insertAt = i; break; }
                        }
                        while (insertAt > 0 && string.IsNullOrWhiteSpace(lines[insertAt - 1])) insertAt--;
                        lines.InsertRange(insertAt, newLines);
                    }
                    else
                    {
                        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[lines.Count - 1])) lines.RemoveAt(lines.Count - 1);
                        if (lines.Count > 0) lines.Add(string.Empty);
                        lines.Add("[" + group.Key + "]");
                        lines.AddRange(newLines);
                    }
                }
                else
                {
                    int insertAt = lines.Count;
                    for (int i = headerIdx + 1; i < lines.Count; i++)
                    {
                        string t = lines[i].Trim();
                        if (t.StartsWith("[") && t.EndsWith("]")) { insertAt = i; break; }
                    }
                    while (insertAt - 1 > headerIdx && string.IsNullOrWhiteSpace(lines[insertAt - 1])) insertAt--;
                    lines.InsertRange(insertAt, newLines);
                }
            }

            return lines.Count == 0 ? string.Empty : string.Join(doc.Newline, lines) + (doc.EndsWithNewline ? doc.Newline : string.Empty);
        }

        private static int FindSectionHeaderIndex(List<string> lines, string section)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                string t = lines[i].Trim();
                if (t.StartsWith("[") && t.EndsWith("]") &&
                    string.Equals(UnquoteName(t.Substring(1, t.Length - 2).Trim()), section, StringComparison.Ordinal))
                    return i;
            }
            return -1;
        }

        // ---------------- 路径与链接安全 ----------------

        private static bool IsCfgName(string fileName) =>
            !string.IsNullOrWhiteSpace(fileName) && fileName.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase) && fileName.Length > 4;

        private static bool IsJsonFileName(string fileName) =>
            !string.IsNullOrWhiteSpace(fileName) && fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && fileName.Length > 5;

        private static bool IsSupportedFileName(string fileName) => IsCfgName(fileName) || IsJsonFileName(fileName);

        private string GetRelativeFileName(string fullPath) =>
            Path.GetRelativePath(_rootFull, Path.GetFullPath(fullPath)).Replace('\\', '/');

        private static bool HasUtf8Bom(byte[] bytes) =>
            bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

        private bool IsSafeFullPath(string fullPath)
        {
            try
            {
                if (string.IsNullOrEmpty(fullPath) || fullPath.IndexOf('\0') >= 0) return false;
                string norm = Path.GetFullPath(fullPath);
                if (!norm.StartsWith(_rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
                if (IsReparsePoint(_rootFull)) return false;
                string rel = Path.GetRelativePath(_rootFull, norm);
                string[] parts = rel.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) return false;
                string current = _rootFull;
                for (int i = 0; i < parts.Length; i++)
                {
                    if (parts[i] == "." || parts[i] == "..") return false;
                    if (string.Equals(parts[i], BackupRootFolderName, StringComparison.OrdinalIgnoreCase)) return false;
                    current = Path.Combine(current, parts[i]);
                    if (i < parts.Length - 1 && Directory.Exists(current) && IsReparsePoint(current)) return false;
                }
                if (!IsSupportedFileName(parts[parts.Length - 1])) return false;
                return !(File.Exists(norm) && IsReparsePoint(norm));
            }
            catch { return false; }
        }

        private bool TryGetSafeFullPath(string fileNameOrPath, out string fullPath)
        {
            fullPath = string.Empty;
            try
            {
                if (string.IsNullOrWhiteSpace(fileNameOrPath) || fileNameOrPath.IndexOf('\0') >= 0) return false;
                string candidate = Path.IsPathRooted(fileNameOrPath)
                    ? Path.GetFullPath(fileNameOrPath)
                    : Path.GetFullPath(Path.Combine(_rootFull, fileNameOrPath));
                if (!IsSafeFullPath(candidate)) return false;
                fullPath = candidate;
                return true;
            }
            catch { return false; }
        }

        private static bool IsReparsePoint(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return false;
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }

        /// <summary>备份路径安全链：必须位于根内，已存在的任意路径段（含 HawCoreBackups 本身）都不得是链接/重解析点；允许末段尚不存在。</summary>
        private bool IsSafeBackupChain(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || path.IndexOf('\0') >= 0) return false;
                string norm = Path.GetFullPath(path);
                if (!norm.StartsWith(_rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
                if (IsReparsePoint(_rootFull)) return false;
                string rel = Path.GetRelativePath(_rootFull, norm);
                string[] parts = rel.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) return false;
                string current = _rootFull;
                foreach (var part in parts)
                {
                    if (part == "." || part == "..") return false;
                    current = Path.Combine(current, part);
                    if (Directory.Exists(current) && IsReparsePoint(current)) return false;
                    if (File.Exists(current) && IsReparsePoint(current)) return false;
                }
                return true;
            }
            catch { return false; }
        }

        private sealed class DiskRollbackOutcome
        {
            public bool Restored { get; set; }
            public bool ThirdParty { get; set; }
            public bool UnsafeSkipped { get; set; }
            public string? Note { get; set; }
        }

        /// <summary>失败回滚磁盘：仅当磁盘等于我们刚写入的新内容时才恢复原始字节并回读校验；第三方修改或路径不安全时保留现状并如实报告。</summary>
        private DiskRollbackOutcome RollbackDisk(string fullPath, byte[] originalBytes, string currentHash, byte[] newBytes, bool existsOnDisk, string? backupPath)
        {
            var outcome = new DiskRollbackOutcome();
            string newContentHash = Sha256Hex(newBytes);
            try
            {
                if (existsOnDisk)
                {
                    if (!File.Exists(fullPath))
                    {
                        outcome.ThirdParty = true;
                        outcome.Note = $"目标文件已被第三方删除，未重建或覆盖；原内容备份位于：{backupPath}。";
                        return outcome;
                    }
                    string diskNowHash = Sha256Hex(ReadAllBytesShared(fullPath));
                    if (string.Equals(diskNowHash, currentHash, StringComparison.OrdinalIgnoreCase))
                    {
                        outcome.Restored = true;
                        return outcome;
                    }
                    if (!string.Equals(diskNowHash, newContentHash, StringComparison.OrdinalIgnoreCase))
                    {
                        outcome.ThirdParty = true;
                        outcome.Note = $"磁盘已被第三方再次修改，已保留第三方当前内容未覆盖；原内容备份位于：{backupPath}。";
                        return outcome;
                    }
                    if (!IsSafeFullPath(fullPath))
                    {
                        outcome.UnsafeSkipped = true;
                        outcome.Note = "路径或链接状态不安全，未回滚磁盘（保留当前内容）。";
                        return outcome;
                    }
                    if ((File.GetAttributes(fullPath) & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(fullPath, FileAttributes.Normal);
                    File.WriteAllBytes(fullPath, originalBytes);
                    string restoredHash = File.Exists(fullPath) ? Sha256Hex(ReadAllBytesShared(fullPath)) : string.Empty;
                    if (!string.Equals(restoredHash, currentHash, StringComparison.OrdinalIgnoreCase))
                    {
                        outcome.Note = $"磁盘回滚后回读校验不一致（可从备份手动恢复：{backupPath}）。";
                        return outcome;
                    }
                    outcome.Restored = true;
                    return outcome;
                }
                if (File.Exists(fullPath))
                {
                    if (!IsSafeFullPath(fullPath))
                    {
                        outcome.UnsafeSkipped = true;
                        outcome.Note = "路径或链接状态不安全，未删除新建文件（保留当前内容）。";
                        return outcome;
                    }
                    string diskNowHash = Sha256Hex(ReadAllBytesShared(fullPath));
                    if (!string.Equals(diskNowHash, newContentHash, StringComparison.OrdinalIgnoreCase))
                    {
                        outcome.ThirdParty = true;
                        outcome.Note = "磁盘已被第三方修改，未删除或覆盖该文件。";
                        return outcome;
                    }
                    File.Delete(fullPath);
                    if (File.Exists(fullPath))
                    {
                        outcome.Note = "回滚删除新建文件后文件仍存在。";
                        return outcome;
                    }
                }
                outcome.Restored = true;
                return outcome;
            }
            catch (Exception rbEx)
            {
                outcome.Note = $"磁盘回滚失败，可从备份手动恢复：{backupPath}（{rbEx.Message}）";
                return outcome;
            }
        }

        private static string TrimTrailingSeparators(string path) =>
            path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // ---------------- 已加载 ConfigFile 收集与元数据 ----------------

        private Dictionary<string, List<ConfigFile>> GetLoadedMap()
        {
            var map = new Dictionary<string, List<ConfigFile>>(StringComparer.OrdinalIgnoreCase);
            var sources = new List<ConfigFile>(_explicitConfigs);
            sources.AddRange(_registeredConfigs);
            if (_provider != null)
            {
                try { foreach (var c in _provider() ?? Array.Empty<ConfigFile>()) if (c != null) sources.Add(c); }
                catch { }
            }
            else if (_useDefaultDiscovery)
            {
                sources.AddRange(DiscoverFromChainloader());
            }

            foreach (var cf in sources)
            {
                try
                {
                    string full = Path.GetFullPath(cf.ConfigFilePath);
                    if (!IsSafeFullPath(full)) continue; // 根外、任意路径段链接、备份目录、非配置资产一律排除
                    if (!map.TryGetValue(full, out var list)) map[full] = list = new List<ConfigFile>();
                    if (!list.Contains(cf)) list.Add(cf);
                }
                catch { }
            }
            return map;
        }

        private static List<ConfigFile> DiscoverFromChainloader()
        {
            var result = new List<ConfigFile>();
            try { if (ConfigFile.CoreConfig != null) result.Add(ConfigFile.CoreConfig); } catch { }
            try
            {
                var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "BepInEx.Unity.IL2CPP");
                var loaderType = asm?.GetType("BepInEx.Unity.IL2CPP.IL2CPPChainloader") ?? Type.GetType("BepInEx.Bootstrap.Chainloader, BepInEx.Core");
                if (loaderType == null) return result;
                object? instance = GetMemberInHierarchy(loaderType, "Instance", BindingFlags.Public | BindingFlags.Static, null) ?? loaderType;
                var infos = GetMemberInHierarchy(loaderType, "Plugins", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, instance) as IEnumerable
                            ?? GetMemberInHierarchy(loaderType, "PluginInfos", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, instance) as IEnumerable;
                if (infos is not IEnumerable seq) return result;

                foreach (var item in seq)
                {
                    var info = item.GetType().GetProperty("Value")?.GetValue(item) ?? item;
                    var pluginObj = info?.GetType().GetProperty("Instance")?.GetValue(info);
                    if (pluginObj == null) continue;
                    for (var t = pluginObj.GetType(); t != null; t = t.BaseType)
                    {
                        foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                        {
                            try { if (f.GetValue(f.IsStatic ? null : pluginObj) is ConfigFile cf) result.Add(cf); } catch { }
                        }
                    }
                    foreach (var p in pluginObj.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                    {
                        try { if (p.CanRead && p.GetIndexParameters().Length == 0 && typeof(ConfigFile).IsAssignableFrom(p.PropertyType) && p.GetValue(p.GetMethod?.IsStatic == true ? null : pluginObj) is ConfigFile cf) result.Add(cf); } catch { }
                    }
                }
            }
            catch { }
            return result;
        }

        private static object? GetMemberInHierarchy(Type type, string name, BindingFlags flags, object? target)
        {
            for (var t = type; t != null; t = t.BaseType)
            {
                try
                {
                    var p = t.GetProperty(name, flags | BindingFlags.DeclaredOnly);
                    if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(flags.HasFlag(BindingFlags.Static) ? null : target);
                    var f = t.GetField(name, flags | BindingFlags.DeclaredOnly);
                    if (f != null) return f.GetValue(flags.HasFlag(BindingFlags.Static) ? null : target);
                }
                catch { }
            }
            return null;
        }

        private static ConfigEntryBase? FindBoundEntry(List<ConfigFile>? cfs, string section, string key) =>
            FindAllBoundEntries(cfs, section, key).FirstOrDefault();

        private static List<ConfigEntryBase> FindAllBoundEntries(List<ConfigFile>? cfs, string section, string key)
        {
            var result = new List<ConfigEntryBase>();
            if (cfs == null) return result;
            foreach (var cf in cfs)
            {
                try
                {
                    foreach (var kv in cf)
                    {
                        if (kv.Value != null && !result.Contains(kv.Value) &&
                            string.Equals(kv.Key.Section, section, StringComparison.Ordinal) &&
                            string.Equals(kv.Key.Key, key, StringComparison.Ordinal))
                            result.Add(kv.Value);
                    }
                }
                catch { }
            }
            return result;
        }

        private static string ResolvePluginName(string fullPath, ConfigFile? cf)
        {
            if (cf != null)
            {
                try
                {
                    var field = typeof(ConfigFile).GetField("_ownerMetadata", BindingFlags.Instance | BindingFlags.NonPublic);
                    if (field?.GetValue(cf) is BepInPlugin meta && !string.IsNullOrWhiteSpace(meta.Name))
                        return meta.Name;
                }
                catch { }
            }
            string stem = Path.GetFileNameWithoutExtension(fullPath);
            return string.IsNullOrWhiteSpace(stem) ? Path.GetFileName(fullPath) : stem;
        }

        // ---------------- IO 与哈希辅助 ----------------

        private static byte[] ReadAllBytesShared(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            return ms.ToArray();
        }

        private static string Sha256Hex(byte[] bytes)
        {
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(bytes)).ToLowerInvariant();
        }

        private static string DecodeUtf8(byte[] bytes, out bool hasBom)
        {
            hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            int offset = hasBom ? 3 : 0;
            return Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
        }

        private static byte[] EncodeUtf8(string text, bool withBom)
        {
            byte[] body = Encoding.UTF8.GetBytes(text);
            if (!withBom) return body;
            var result = new byte[body.Length + 3];
            result[0] = 0xEF; result[1] = 0xBB; result[2] = 0xBF;
            Buffer.BlockCopy(body, 0, result, 3, body.Length);
            return result;
        }

        private static void TryDeleteQuietly(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
