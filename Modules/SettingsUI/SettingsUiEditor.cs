using System;
using System.Globalization;
using System.Text;

namespace HawCore.SettingsUI;

/// <summary>单个设置项的文本编辑/按键捕获状态（纯逻辑），校验与保存委托给 SettingsUiField。</summary>
internal sealed class SettingsUiEditor
{
    internal const int MaxBufferLength = 512;

    internal SettingsUiField? Field { get; private set; }
    internal string Buffer { get; private set; } = string.Empty;
    internal int Cursor { get; private set; }
    private int anchor = -1;
    internal bool HasSelection => anchor >= 0 && anchor != Cursor;
    internal int SelectionStart => HasSelection ? Math.Min(anchor, Cursor) : Cursor;
    internal int SelectionEnd => HasSelection ? Math.Max(anchor, Cursor) : Cursor;
    internal int SelectionAnchor => anchor >= 0 ? anchor : Cursor;
    internal string SelectedText => Buffer.Substring(SelectionStart, SelectionEnd - SelectionStart);
    internal void SelectAll() => SelectRange(0, Buffer.Length);
    internal void SelectRange(int start, int end) { anchor = SettingsTextSelection.Boundary(Buffer, start); Cursor = SettingsTextSelection.Boundary(Buffer, end); }
    private bool DeleteSelection() { if (!HasSelection) return false; int at = SelectionStart; Buffer = Buffer.Remove(at, SelectionEnd - at); Cursor = at; anchor = -1; Error = ""; return true; }

    private float horizontalOffset;
    internal string Error { get; private set; } = string.Empty;
    internal bool CapturingKey { get; private set; }
    internal bool Active => Field != null;

    internal bool Begin(SettingsUiField field)
    {
        if (field == null) return false;
        Field = field;
        Error = string.Empty;
        CapturingKey = field.Kind == SettingsUiKind.KeyBinding;
        Buffer = InitialBuffer(field);
        Cursor = Buffer.Length;
        horizontalOffset = 0f;
        anchor = -1;
        return true;
    }

    internal void Cancel()
    {
        Field = null;
        Buffer = string.Empty;
        Cursor = 0;
        Error = string.Empty;
        CapturingKey = false;
        horizontalOffset = 0f;
        anchor = -1;
    }

    private static string InitialBuffer(SettingsUiField field)
    {
        var value = field.CurrentValue;
        switch (field.Kind)
        {
            case SettingsUiKind.Choice:
                // 已登记标准值以中文选项标签作为初值；旧语言别名原样保留存储文本，
                // 避免未修改保存时被强制改写成标准值。
                if (field.UsesLegacyAliasValue)
                {
                    return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                }
                return field.DisplayValue;
            case SettingsUiKind.KeyBinding:
                return SettingsUiText.KeyName(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
            case SettingsUiKind.Number:
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            case SettingsUiKind.Text:
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            case SettingsUiKind.Toggle:
                return value is bool flag && flag ? "1" : "0";
            default:
                return string.Empty;
        }
    }

    internal void ClearError() => Error = string.Empty;

    internal void SetBuffer(string? text)
    {
        Buffer = Limit(text ?? string.Empty);
        Cursor = Math.Max(0, Math.Min(Buffer.Length, Cursor <= Buffer.Length ? Cursor : Buffer.Length));
        if (Cursor > Buffer.Length) Cursor = Buffer.Length;
        Error = string.Empty;
        horizontalOffset = 0f;
        anchor = -1;
    }

    internal void Insert(char c)
    {
        if (!char.IsControl(c)) InsertText(c.ToString());
    }

    internal void InsertText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var builder = new StringBuilder(Buffer);
        var cursor = SelectionStart;
        int insertionStart = cursor;
        if (HasSelection) builder.Remove(cursor, SelectionEnd - cursor);
        foreach (var c in text!)
        {
            if (c == '\r' || c == '\n') continue;
            if (char.IsControl(c)) continue;
            builder.Insert(cursor, c);
            cursor++;
        }
        // 不静默截断：粘贴超过上限时保留原内容并给出中文提示。
        if (cursor == insertionStart) return;
        if (builder.Length > MaxBufferLength)
        {
            Error = SettingsUiStrings.ErrorBufferFull;
            return;
        }
        Buffer = builder.ToString();
        Cursor = cursor;
        anchor = -1;
        Error = string.Empty;
    }

    internal void Backspace()
    {
        if (DeleteSelection() || Cursor <= 0) return;
        int at = SettingsTextSelection.Previous(Buffer, Cursor);
        Buffer = Buffer.Remove(at, Cursor - at); Cursor = at; anchor = -1; Error = "";
    }
    internal void Delete()
    {
        if (DeleteSelection() || Cursor >= Buffer.Length) return;
        Buffer = Buffer.Remove(Cursor, SettingsTextSelection.Next(Buffer, Cursor) - Cursor); anchor = -1; Error = "";
    }
    internal void MoveLeft() { Cursor = HasSelection ? SelectionStart : SettingsTextSelection.Previous(Buffer, Cursor); anchor = -1; }
    internal void MoveRight() { Cursor = HasSelection ? SelectionEnd : SettingsTextSelection.Next(Buffer, Cursor); anchor = -1; }
    internal void Home() { Cursor = 0; anchor = -1; }
    internal void End() { Cursor = Buffer.Length; anchor = -1; }

    internal float HorizontalOffset() => horizontalOffset;

    /// <summary>
    /// 点击定位光标：localX 已是文本内容坐标（调用方加过横向滚动偏移，0 为文本起点），
    /// measure 与绘制共用同一字体测宽，用前缀宽度二分查找最近插入点。
    /// viewportWidth 仅保留与绘制/横向跟随相同的视口参数，定位本身不依赖屏幕坐标。
    /// </summary>
    internal void PlaceCursorFromLocalX(float localX, Func<string, float> measure, float viewportWidth)
    {
        Cursor = SettingsTextSelection.Hit(Buffer, localX, measure); anchor = -1;
    }

    /// <summary>保证光标在可见文本区内，返回光标在文本区内的横坐标；文本绘制与点击定位共用同一偏移。</summary>
    internal float EnsureCaretVisible(float viewportWidth, Func<string, float> measure)
    {
        int cursor = Math.Max(0, Math.Min(Buffer.Length, Cursor));
        float prefixWidth = SafeMeasure(measure, Buffer.Substring(0, cursor));
        float width = float.IsFinite(viewportWidth) ? Math.Max(1f, viewportWidth) : 1f;
        float room = Math.Max(1f, width - 2f);
        float totalWidth = SafeMeasure(measure, Buffer);
        float maxOffset = Math.Max(0f, totalWidth - room);
        if (prefixWidth < horizontalOffset) horizontalOffset = prefixWidth;
        else if (prefixWidth > horizontalOffset + room) horizontalOffset = prefixWidth - room;
        if (!float.IsFinite(horizontalOffset) || horizontalOffset < 0f) horizontalOffset = 0f;
        // 删除大段或缓冲缩短后，偏移必须收回到内容可见范围，避免视口只剩空白/尾部。
        if (horizontalOffset > maxOffset) horizontalOffset = maxOffset;
        return prefixWidth - horizontalOffset;
    }
    // 输入框内的文本光标只在真正悬停可编辑文本区且未处于按键捕获时显示 I 形。
    internal static bool ShouldUseIBeam(bool hoveredInput, bool editing, bool capturingKey)
        => hoveredInput && editing && !capturingKey;

    private static float SafeMeasure(Func<string, float> measure, string text)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        try
        {
            float width = measure(text);
            return float.IsFinite(width) && width >= 0f ? width : 0f;
        }
        catch (Exception)
        {
            return text.Length * 10f;
        }
    }

    /// <summary>提交当前文本；成功时关闭编辑器并给出是否真正改变。</summary>
    internal bool Commit(out bool changed, out string error)
    {
        changed = false;
        error = string.Empty;
        if (Field == null) return false;
        if (Field.Kind == SettingsUiKind.KeyBinding)
        {
            error = SettingsUiStrings.KeyHint;
            Error = error;
            return false;
        }
        if (!Field.TryCommit(Buffer, out error, out changed))
        {
            Error = error;
            return false;
        }
        Error = string.Empty;
        Cancel();
        return true;
    }

    /// <summary>选择项点击：直接按选项原值保存。</summary>
    internal bool CommitOption(SettingsUiOption option, out bool changed, out string error)
    {
        changed = false;
        error = string.Empty;
        if (Field == null)
        {
            error = SettingsUiStrings.SaveFailed;
            return false;
        }
        if (Field.Kind == SettingsUiKind.Choice)
        {
            foreach (var item in Field.Options)
            {
                if (string.Equals(item.Value, option.Value, StringComparison.OrdinalIgnoreCase))
                {
                    if (!Field.TryCommit(item.Label, out error, out changed))
                    {
                        Error = error;
                        return false;
                    }
                    Cancel();
                    return true;
                }
            }
        }
        error = SettingsUiStrings.ErrorChoice;
        Error = error;
        return false;
    }

    /// <summary>按键捕获：keyName 为按下按键的名称，经字段校验后保存。</summary>
    internal bool CaptureKey(string keyName, out bool changed, out string error)
    {
        changed = false;
        error = string.Empty;
        if (Field == null)
        {
            error = SettingsUiStrings.ErrorKey;
            return false;
        }
        if (Field.Kind != SettingsUiKind.KeyBinding)
        {
            error = SettingsUiStrings.ErrorKey;
            Error = error;
            return false;
        }
        var previous = Field.CurrentValue;
        if (!Field.TryCommitKey(keyName, out error))
        {
            Error = error;
            return false;
        }
        changed = !Equals(previous, Field.CurrentValue);
        Error = string.Empty;
        Cancel();
        return true;
    }

    internal bool ResetToDefault(out bool changed, out string error)
    {
        changed = false;
        error = string.Empty;
        if (Field == null)
        {
            error = SettingsUiStrings.SaveFailed;
            return false;
        }
        if (!Field.ResetToDefault(out error, out changed))
        {
            Error = error;
            return false;
        }
        Error = string.Empty;
        // 成功（含本来已是默认值）仍停留在当前字段页：把缓冲刷新为默认值，避免旧草稿在后续保存时覆写默认值。
        Buffer = InitialBuffer(Field);
        Cursor = Buffer.Length;
        anchor = -1;
        horizontalOffset = 0f;
        return true;
    }

    /// <summary>开始按键捕获模式（文本编辑时不显示输入框）。</summary>
    internal void StartKeyCapture()
    {
        if (Field?.Kind != SettingsUiKind.KeyBinding) return;
        CapturingKey = true;
        Error = string.Empty;
    }

    private static string Limit(string text)
    {
        if (text.Length <= MaxBufferLength) return text;
        return text.Substring(0, SettingsTextSelection.Boundary(text, MaxBufferLength));
    }
}
