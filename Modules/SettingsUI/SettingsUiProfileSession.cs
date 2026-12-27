using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace HawCore.SettingsUI;

/// <summary>当前档位配置编辑器的数据后端契约（真实实现为 SettingsUiProfileStoreBackend，测试可替换）。</summary>
public interface ISettingsUiProfileBackend
{
    IReadOnlyList<SettingsUiProfileFileModel> ListFiles();
    SettingsUiProfileFileModel? LoadFile(string fileName);
    SettingsUiProfileValidationResult ValidateEdit(SettingsUiProfileFileModel file, SettingsUiProfileEntryKey key, string newText, bool forceJson = false);
    SettingsUiProfileSaveResult SaveEdits(SettingsUiProfileFileModel file, IReadOnlyDictionary<SettingsUiProfileEntryKey, string> edits, bool forceJson = false);
}

/// <summary>把真实 SettingsUiProfileStore 适配为 UI 会话后端（只读列表/加载、保存走原校验/冲突/热更新链路）。</summary>
public sealed class SettingsUiProfileStoreBackend : ISettingsUiProfileBackend
{
    private readonly SettingsUiProfileStore store;
    public SettingsUiProfileStoreBackend(SettingsUiProfileStore store)
        => this.store = store ?? throw new ArgumentNullException(nameof(store));

    public IReadOnlyList<SettingsUiProfileFileModel> ListFiles() => store.ListFiles();
    public SettingsUiProfileFileModel? LoadFile(string fileName) => store.LoadFile(fileName);
    public SettingsUiProfileValidationResult ValidateEdit(SettingsUiProfileFileModel file, SettingsUiProfileEntryKey key, string newText, bool forceJson = false)
        => store.ValidateEdit(file, key, newText, forceJson);
    public SettingsUiProfileSaveResult SaveEdits(SettingsUiProfileFileModel file, IReadOnlyDictionary<SettingsUiProfileEntryKey, string> edits, bool forceJson = false)
        => store.SaveEdits(file, edits, forceJson);
}

public enum SettingsUiProfileLevel { Closed, Plugins, Files, Entries }

/// <summary>配置项在 UI 中使用的控件类型。</summary>
public enum SettingsUiProfileControlKind { Toggle, Choice, Text, MultilineJson, ReadOnly }

public sealed class SettingsUiProfilePluginSummary
{
    public string PluginName { get; set; } = "";
    public int FileCount { get; set; }
    public int EntryCount { get; set; }
    public string Summary => FileCount + " 个配置文件 · " + EntryCount + " 个设置项";
}

public sealed class SettingsUiProfileSearchHit
{
    public string FileName { get; set; } = "";
    public string PluginName { get; set; } = "";
    public string Section { get; set; } = "";
    public string Key { get; set; } = "";
    public string DisplayValue { get; set; } = "";
    public SettingsUiProfileEntryModel? Entry { get; set; }
}

/// <summary>配置项编辑缓冲（纯逻辑，不依赖 Unity）：长文本/多行 JSON 不设 512 上限、不截断、保留 CRLF。</summary>
public sealed class SettingsUiProfileInputState
{
    private int cursor;
    private int anchor;
    public string Buffer { get; private set; } = "";
    public int Cursor { get => cursor; set { cursor = SettingsTextSelection.Boundary(Buffer, value); anchor = cursor; } }
    public int SelectionStart => Math.Min(anchor, cursor);
    public int SelectionEnd => Math.Max(anchor, cursor);
    public string SelectedText => Buffer.Substring(SelectionStart, SelectionEnd - SelectionStart);
    public bool HasSelection => anchor != cursor;
    public int SelectionAnchor => anchor;
    public string Error { get; private set; } = "";
    public void SelectAll() => SelectRange(0, Buffer.Length);
    public void SelectRange(int start, int end)
    {
        anchor = SettingsTextSelection.Boundary(Buffer, start);
        cursor = SettingsTextSelection.Boundary(Buffer, end);
    }
    public void SetBuffer(string? text) { Buffer = text ?? ""; Cursor = Buffer.Length; Error = ""; }
    public void ClearError() => Error = "";
    private bool DeleteSelection()
    {
        if (!HasSelection) return false;
        int at = SelectionStart;
        Buffer = Buffer.Remove(at, SelectionEnd - at);
        Cursor = at; Error = ""; return true;
    }
    public void InsertText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        DeleteSelection();
        Buffer = Buffer.Insert(cursor, text!); Cursor = cursor + text!.Length; Error = "";
    }
    public void Insert(char c)
    {
        if (c != '\r' && c != '\n' && c != '\t' && char.IsControl(c)) return;
        InsertText(c.ToString());
    }
    public void Backspace()
    {
        if (DeleteSelection() || cursor <= 0) return;
        int at = SettingsTextSelection.Previous(Buffer, cursor);
        Buffer = Buffer.Remove(at, cursor - at); Cursor = at; Error = "";
    }
    public void Delete()
    {
        if (DeleteSelection() || cursor >= Buffer.Length) return;
        Buffer = Buffer.Remove(cursor, SettingsTextSelection.Next(Buffer, cursor) - cursor); Cursor = cursor; Error = "";
    }
    public void MoveLeft() => Cursor = HasSelection ? SelectionStart : SettingsTextSelection.Previous(Buffer, cursor);
    public void MoveRight() => Cursor = HasSelection ? SelectionEnd : SettingsTextSelection.Next(Buffer, cursor);
    public void Home() => Cursor = 0;
    public void End() => Cursor = Buffer.Length;
    internal void SetError(string error) => Error = error ?? "";
    internal void Reset() { Buffer = ""; Cursor = 0; Error = ""; }
}

/// <summary>
/// 当前档位配置编辑器会话（纯逻辑，不触碰 Unity）：按模组/文件/节浏览（一次加载后纯内存）、统一搜索定位、
/// 类型控件映射、编辑保存/冲突保留草稿/重新加载/生效提示。磁盘访问全部经后端，浏览与搜索不重复读盘。
/// </summary>
public sealed class SettingsUiProfileSession
{
    private readonly ISettingsUiProfileBackend backend;
    private readonly Dictionary<string, SettingsUiProfileFileModel> cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> fileOrder = new();
    private bool listLoaded;
    private string pendingScrollTarget = "";

    public SettingsUiProfileSession(ISettingsUiProfileBackend backend)
        => this.backend = backend ?? throw new ArgumentNullException(nameof(backend));

    public SettingsUiProfileLevel Level { get; private set; } = SettingsUiProfileLevel.Closed;
    public string CurrentPluginName { get; private set; } = "";
    public string CurrentFileName { get; private set; } = "";
    public SettingsUiProfileEntryModel? EditingEntry { get; private set; }
    public SettingsUiProfileInputState Input { get; } = new();
    public string StatusMessage { get; private set; } = "";
    public bool StatusIsError { get; private set; }
    public string HotApplyMessage { get; private set; } = "";
    public SettingsUiProfileSaveStatus LastStatus { get; private set; } = SettingsUiProfileSaveStatus.NoChanges;
    public bool HasConflict { get; private set; }
    public bool IsEditing => EditingEntry != null;
    public bool IsTextInputActive => EditingEntry != null;

    private void EnsureListLoaded()
    {
        if (listLoaded) return;
        listLoaded = true;
        cache.Clear();
        fileOrder.Clear();
        IReadOnlyList<SettingsUiProfileFileModel> files;
        try { files = backend.ListFiles() ?? Array.Empty<SettingsUiProfileFileModel>(); }
        catch (Exception ex) { SetStatus("读取当前档位配置列表失败：" + ex.Message, true); return; }
        foreach (var file in files)
        {
            if (file == null || string.IsNullOrEmpty(file.FileName)) continue;
            if (!cache.ContainsKey(file.FileName)) fileOrder.Add(file.FileName);
            cache[file.FileName] = file;
        }
    }

    private void SetStatus(string message, bool error)
    {
        StatusMessage = message ?? "";
        StatusIsError = error;
    }

    private void ResetEditing()
    {
        EditingEntry = null;
        Input.Reset();
    }

    public void Close()
    {
        Level = SettingsUiProfileLevel.Closed;
        CurrentPluginName = "";
        CurrentFileName = "";
        ResetEditing();
        HasConflict = false;
        pendingScrollTarget = "";
    }

    public void OpenHome()
    {
        EnsureListLoaded();
        Level = SettingsUiProfileLevel.Plugins;
        CurrentPluginName = "";
        CurrentFileName = "";
        ResetEditing();
        HasConflict = false;
        pendingScrollTarget = "";
    }

    public List<SettingsUiProfilePluginSummary> GetPluginSummaries()
    {
        EnsureListLoaded();
        var map = new Dictionary<string, SettingsUiProfilePluginSummary>(StringComparer.Ordinal);
        foreach (var fileName in fileOrder)
        {
            var file = cache[fileName];
            string plugin = EffectivePluginName(file);
            if (!map.TryGetValue(plugin, out var summary))
            {
                summary = new SettingsUiProfilePluginSummary { PluginName = plugin };
                map[plugin] = summary;
            }
            summary.FileCount++;
            foreach (var entry in file.AllEntries) { if (entry != null) summary.EntryCount++; }
        }
        return map.Values.OrderBy(s => s.PluginName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public bool EnterPlugin(string pluginName)
    {
        EnsureListLoaded();
        pluginName ??= "";
        string matched = "";
        foreach (var fileName in fileOrder)
        {
            string effective = EffectivePluginName(cache[fileName]);
            if (string.Equals(effective, pluginName, StringComparison.OrdinalIgnoreCase)) { matched = effective; break; }
        }
        if (matched.Length == 0) return false;
        Level = SettingsUiProfileLevel.Files;
        CurrentPluginName = matched;
        CurrentFileName = "";
        ResetEditing();
        HasConflict = false;
        return true;
    }

    public List<SettingsUiProfileFileModel> GetFilesForCurrentPlugin()
    {
        EnsureListLoaded();
        return fileOrder.Select(f => cache[f])
            .Where(f => string.Equals(EffectivePluginName(f), CurrentPluginName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public bool EnterFile(string fileName)
    {
        EnsureListLoaded();
        if (string.IsNullOrEmpty(fileName) || !cache.TryGetValue(fileName, out var file)) return false;
        Level = SettingsUiProfileLevel.Entries;
        CurrentFileName = file.FileName;
        CurrentPluginName = EffectivePluginName(file);
        ResetEditing();
        HasConflict = false;
        if (file.IsJsonDocument)
        {
            var doc = file.AllEntries.FirstOrDefault();
            if (doc != null) BeginEdit(doc);
        }
        return true;
    }

    public SettingsUiProfileFileModel? GetCachedFile(string fileName)
    {
        EnsureListLoaded();
        if (string.IsNullOrEmpty(fileName)) return null;
        return cache.TryGetValue(fileName, out var file) ? file : null;
    }

    public IReadOnlyList<SettingsUiProfileSectionModel> GetSectionsForCurrentFile()
    {
        var file = GetCachedFile(CurrentFileName);
        return file != null ? file.Sections : Array.Empty<SettingsUiProfileSectionModel>();
    }

    // Back reports whether the state changed, not whether a profile page remains visible.
    // The panel uses this wrapper to avoid rendering the Closed state as a blank intermediate page.
    internal bool BackWithinProfile()
    {
        Back();
        return Level != SettingsUiProfileLevel.Closed;
    }

    public bool Back()
    {
        pendingScrollTarget = "";
        switch (Level)
        {
            case SettingsUiProfileLevel.Entries:
                Level = SettingsUiProfileLevel.Files;
                CurrentFileName = "";
                ResetEditing();
                HasConflict = false;
                return true;
            case SettingsUiProfileLevel.Files:
                Level = SettingsUiProfileLevel.Plugins;
                CurrentPluginName = "";
                ResetEditing();
                HasConflict = false;
                return true;
            case SettingsUiProfileLevel.Plugins:
                Close();
                return true;
            default:
                return false;
        }
    }

    public bool BeginEdit(SettingsUiProfileEntryModel? entry)
    {
        if (entry == null) return false;
        if (entry.IsReadOnly)
        {
            SetStatus("该配置项为只读，无法编辑。", true);
            return false;
        }
        var file = GetCachedFile(entry.FileName);
        if (file != null)
        {
            CurrentFileName = file.FileName;
            CurrentPluginName = EffectivePluginName(file);
        }
        Level = SettingsUiProfileLevel.Entries;
        EditingEntry = entry;
        HasConflict = false;
        Input.SetBuffer(entry.DisplayValue);
        SetStatus("", false);
        return true;
    }

    public void CancelEdit()
    {
        ResetEditing();
        HasConflict = false;
        SetStatus("", false);
    }

    private void UpdateCachedEntry(string fileName, string section, string key, string newDisplay, string? newVersion)
    {
        if (!cache.TryGetValue(fileName, out var file)) return;
        var entry = file.Find(section, key);
        if (entry != null)
        {
            entry.DisplayValue = newDisplay;
            entry.RawValue = newDisplay;
        }
        if (!string.IsNullOrEmpty(newVersion)) file.Version = newVersion!;
    }

    public bool SaveCurrentEdit()
    {
        var entry = EditingEntry;
        if (entry == null) return false;
        var file = GetCachedFile(entry.FileName);
        if (file == null) { SetStatus("找不到所属配置文件，无法保存。", true); return false; }

        var edits = new Dictionary<SettingsUiProfileEntryKey, string> { [entry.EntryKey] = Input.Buffer };
        SettingsUiProfileSaveResult result;
        try { result = backend.SaveEdits(file, edits, entry.IsJson); }
        catch (Exception ex) { SetStatus("保存失败：" + ex.Message, true); return false; }

        LastStatus = result.Status;
        if (result.Success)
        {
            StatusIsError = false;
            HasConflict = false;
            StatusMessage = string.IsNullOrEmpty(result.Message) ? "已保存。" : result.Message;
            HotApplyMessage = string.IsNullOrEmpty(result.HotApplySummary) ? (file.HotApplySummary ?? "") : result.HotApplySummary;
            UpdateCachedEntry(entry.FileName, entry.Section, entry.Key, Input.Buffer, result.NewVersion);
            ResetEditing();
            Level = SettingsUiProfileLevel.Entries;
            return true;
        }

        StatusIsError = true;
        HasConflict = result.Status == SettingsUiProfileSaveStatus.Conflict;
        StatusMessage = string.IsNullOrEmpty(result.Message) ? "保存失败。" : result.Message;
        if (result.ValidationErrors != null && result.ValidationErrors.Count > 0)
        {
            StatusMessage = StatusMessage + " " + string.Join("；", result.ValidationErrors);
        }
        Input.SetError(StatusMessage);
        return false;
    }

    public bool SaveDraft(SettingsUiProfileEntryModel? entry, string value)
    {
        if (entry == null) return false;
        if (entry.IsReadOnly) { SetStatus("该配置项为只读，无法修改。", true); return false; }
        var file = GetCachedFile(entry.FileName);
        if (file == null) { SetStatus("找不到所属配置文件，无法保存。", true); return false; }

        var edits = new Dictionary<SettingsUiProfileEntryKey, string> { [entry.EntryKey] = value ?? "" };
        SettingsUiProfileSaveResult result;
        try { result = backend.SaveEdits(file, edits, entry.IsJson); }
        catch (Exception ex) { SetStatus("保存失败：" + ex.Message, true); return false; }

        LastStatus = result.Status;
        if (!result.Success)
        {
            StatusIsError = true;
            HasConflict = result.Status == SettingsUiProfileSaveStatus.Conflict;
            StatusMessage = string.IsNullOrEmpty(result.Message) ? "保存失败。" : result.Message;
            return false;
        }
        StatusIsError = false;
        HasConflict = false;
        StatusMessage = string.IsNullOrEmpty(result.Message) ? "已保存。" : result.Message;
        HotApplyMessage = string.IsNullOrEmpty(result.HotApplySummary) ? (file.HotApplySummary ?? "") : result.HotApplySummary;
        UpdateCachedEntry(entry.FileName, entry.Section, entry.Key, value ?? "", result.NewVersion);
        ResetEditing();
        Level = SettingsUiProfileLevel.Entries;
        return true;
    }

    public bool ReloadCurrentFile()
    {
        string fileName = EditingEntry?.FileName ?? CurrentFileName;
        if (string.IsNullOrEmpty(fileName)) return false;
        SettingsUiProfileFileModel? latest;
        try { latest = backend.LoadFile(fileName); }
        catch (Exception ex) { SetStatus("重新加载失败：" + ex.Message, true); return false; }
        if (latest == null) { SetStatus("重新加载失败：文件不存在或不允许访问。", true); return false; }

        if (!cache.ContainsKey(latest.FileName)) fileOrder.Add(latest.FileName);
        cache[latest.FileName] = latest;
        HasConflict = false;
        StatusIsError = false;
        SetStatus("已重新加载最新内容。", false);
        if (EditingEntry != null)
        {
            var original = EditingEntry;
            var refreshed = latest.Find(original.Section, original.Key);
            if (refreshed == null)
            {
                ResetEditing();
                HasConflict = false;
                SetStatus("原配置项在重新加载后的文件中已不存在，已退出编辑，未写入任何内容。", true);
                return true;
            }
            EditingEntry = refreshed;
            Input.SetBuffer(refreshed.DisplayValue);
        }
        return true;
    }

    public List<SettingsUiProfileSearchHit> Search(string? query, bool byModule, bool byTitle, bool byDescription, bool byKey)
    {
        EnsureListLoaded();
        var hits = new List<SettingsUiProfileSearchHit>();
        if (string.IsNullOrWhiteSpace(query) || !(byModule || byTitle || byDescription || byKey)) return hits;
        string[] terms = query!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).Where(t => t.Length > 0).ToArray();
        if (terms.Length == 0) return hits;

        foreach (var fileName in fileOrder)
        {
            var file = cache[fileName];
            foreach (var entry in file.AllEntries)
            {
                if (entry == null) continue;
                bool all = true;
                foreach (var term in terms)
                {
                    if (!Matches(file, entry, term, byModule, byTitle, byDescription, byKey)) { all = false; break; }
                }
                if (!all) continue;
                hits.Add(new SettingsUiProfileSearchHit
                {
                    FileName = file.FileName,
                    PluginName = file.PluginName,
                    Section = entry.Section,
                    Key = entry.Key,
                    DisplayValue = entry.DisplayValue,
                    Entry = entry,
                });
            }
        }
        return hits;
    }

    private static bool Matches(SettingsUiProfileFileModel file, SettingsUiProfileEntryModel entry, string term,
        bool byModule, bool byTitle, bool byDescription, bool byKey)
    {
        if (byModule && (Contains(EffectivePluginName(file), term) || Contains(file.FileName, term) || Contains(entry.Section, term))) return true;
        if (byTitle && (Contains(entry.DisplayValue, term) || Contains(entry.RawValue, term))) return true;
        if (byDescription && Contains(entry.Description, term)) return true;
        if (byKey && Contains(entry.Key, term)) return true;
        return false;
    }

    private static bool Contains(string? haystack, string needle)
        => !string.IsNullOrEmpty(haystack) && haystack!.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;

    private static string EffectivePluginName(SettingsUiProfileFileModel file)
        => string.IsNullOrWhiteSpace(file.PluginName) ? file.FileName : file.PluginName;

    public bool OpenSearchHit(SettingsUiProfileSearchHit? hit)
    {
        if (hit == null) return false;
        if (IsEditing) return false;
        var file = GetCachedFile(hit.FileName);
        if (file == null) return false;
        // A cached search hit may have outlived a reload; never open its detached model.
        var entry = file.Find(hit.Section, hit.Key);
        if (entry == null) return false;
        CurrentFileName = file.FileName;
        CurrentPluginName = EffectivePluginName(file);
        Level = SettingsUiProfileLevel.Entries;
        pendingScrollTarget = file.FileName + "|" + entry.Section + "|" + entry.Key;
        // Read-only hits still locate their real containing file instead of fabricating an editor.
        return BeginEdit(entry) || entry.IsReadOnly;
    }

    public string? ConsumeScrollTarget()
    {
        if (pendingScrollTarget.Length == 0) return null;
        string target = pendingScrollTarget;
        pendingScrollTarget = "";
        return target;
    }

    public static SettingsUiProfileControlKind ControlKindFor(SettingsUiProfileEntryModel? entry)
    {
        if (entry == null) return SettingsUiProfileControlKind.Text;
        if (entry.IsReadOnly) return SettingsUiProfileControlKind.ReadOnly;
        if (entry.IsJson || entry.IsJsonDocument || entry.ValueKind == SettingsUiProfileValueKind.Json) return SettingsUiProfileControlKind.MultilineJson;
        if (entry.ValueKind == SettingsUiProfileValueKind.Boolean) return SettingsUiProfileControlKind.Toggle;
        if (entry.Options != null && entry.Options.Count > 0) return SettingsUiProfileControlKind.Choice;
        return SettingsUiProfileControlKind.Text;
    }
}

/// <summary>多行文本全文高度缓存：仅当内容引用、宽度或字号变化时重算换行行数，避免每帧全文测量。</summary>
internal sealed class SettingsUiProfileTextHeightCache
{
    private string? cachedText;
    private float cachedWidth = float.NaN;
    private int cachedFontSize = -1;
    private float cachedHeight;

    internal int MeasureCount { get; private set; }

    internal float GetHeight(string? text, float width, int fontSize)
    {
        text ??= string.Empty;
        if (ReferenceEquals(cachedText, text) && cachedWidth == width && cachedFontSize == fontSize)
        {
            return cachedHeight;
        }
        cachedText = text;
        cachedWidth = width;
        cachedFontSize = fontSize;
        MeasureCount++;
        cachedHeight = ComputeFullHeight(text, width, fontSize);
        return cachedHeight;
    }

    internal static float ComputeFullHeight(string text, float width, int fontSize)
    {
        float perChar = Math.Max(6f, fontSize * 0.92f);
        int perLine = Math.Max(8, (int)(Math.Max(1f, width) / perChar));
        int lines = 0;
        int lineStart = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c != '\r' && c != '\n') continue;
            int len = i - lineStart;
            lines += Math.Max(1, (len + perLine - 1) / perLine);
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            lineStart = i + 1;
        }
        int tail = text.Length - lineStart;
        lines += Math.Max(1, (tail + perLine - 1) / perLine);
        if (lines < 1) lines = 1;
        return lines * (fontSize + 7f) + 12f;
    }
}
