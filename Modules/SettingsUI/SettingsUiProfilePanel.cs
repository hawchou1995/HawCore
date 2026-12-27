using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;

namespace HawCore.SettingsUI;

/// <summary>
/// 「当前档位配置」局内编辑器（部分类）：根入口进入，按模组/文件/节浏览（一次加载后纯内存），
/// 类型控件（开关/选项/文本/多行 JSON/只读）与编辑保存、外部冲突重载、热生效提示；统一搜索定位复用同一会话。
/// 不逐帧读盘：目录仅在会话首次打开/搜索时加载一次，磁盘写入只发生在玩家保存动作。
/// </summary>
public sealed partial class SettingsUiBehaviour
{
    private const string ProfileFooterHint = "点击条目编辑 · Esc 返回 · 滚轮 / PgUp PgDn 滚动 · 顶部搜索框可统一定位当前档位配置";

    private SettingsUiProfileSession? profileSession;
    private bool profileOpen;
    private readonly SettingsUiProfileTextHeightCache profileJsonHeight = new();
    [HideFromIl2Cpp]
    private void AddProfileRow(SettingsUiItem item, float width, ref float y)
    {
        // Same fixed 44px/46px compact geometry as ordinary settings. No layout text measurement.
        item.ProfileRowLayout = SettingsUiProfileRowLayout.Create(width, item.SubText.Length > 0,
            item.ProfileValue.Length > 0, item.Badge);
        item.Rect = new SettingsUiRect(0f, y, width, SettingsUiCompactLayout.RowHeight);
        items.Add(item);
        y = SettingsUiCompactLayout.NextY(y);
    }

    [HideFromIl2Cpp]
    private void DrawProfileRowText(SettingsUiItem item, Rect row, Color ink, Color muted, Color accent)
    {
        var layout = item.ProfileRowLayout;
        Text(SettingsUiProfileRowLayout.Offset(row, layout.Title), item.Text, styleBody, ink);
        Text(SettingsUiProfileRowLayout.Offset(row, layout.Metadata), item.SubText, styleTiny, muted);
        Color valueColor = item.Tone == SettingsUiTone.On ? ToColor(SettingsUiTheme.Success) :
            item.Tone == SettingsUiTone.Off ? muted : ink;
        Text(SettingsUiProfileRowLayout.Offset(row, layout.Value), item.ProfileValue, styleRight, valueColor);
        Text(SettingsUiProfileRowLayout.Offset(row, layout.Badge), item.Badge,
            item.Badge == SettingsUiCompactLayout.ChoiceIndicator ? styleCenter : styleRight, accent);
    }

    [HideFromIl2Cpp]
    private bool ProfileEditing => profileOpen && profileSession != null && profileSession.IsEditing;

    [HideFromIl2Cpp]
    private SettingsUiProfileSession ProfileSession
        => profileSession ??= new SettingsUiProfileSession(new SettingsUiProfileStoreBackend(new SettingsUiProfileStore()));

    [HideFromIl2Cpp]
    private void ResetProfile()
    {
        profileTooltip.Clear();
        profileChoiceOpen = false;
        profileOpen = false;
        if (profileSession != null) profileSession.Close();
        profileSession = null;
    }

    [HideFromIl2Cpp]
    private void BuildProfileRootEntry(float width, ref float y)
    {
        items.Add(new SettingsUiItem
        {
            Kind = SettingsUiItemKind.ProfileRoot,
            Rect = new Rect(0f, y, width, 58f),
            Text = "当前档位配置",
            SubText = "编辑当前游戏档位（当前存档）的模组 cfg 与独立 json 配置文件",
            Key = "profile-root",
        });
        y += 66f;
    }

    [HideFromIl2Cpp]
    private void OpenProfileHome()
    {
        CloseDropdown();
        editor.Cancel();
        ResetSearch();
        profileOpen = true;
        ProfileSession.OpenHome();
        nav.ScrollTo(0f);
        toast = string.Empty;
    }

    [HideFromIl2Cpp]
    private void OpenProfileHit(SettingsUiProfileSearchHit? hit)
    {
        if (hit == null) return;
        if (ProfileEditing) return;
        var session = ProfileSession;
        if (!session.OpenSearchHit(hit))
        {
            ShowToast("该搜索结果已失效，请重新搜索。", true);
            return;
        }
        editor.Cancel();
        CloseDropdown();
        profileOpen = true;
        search.Clear();
        search.Blur();
        ResetSearch();
        nav.ScrollTo(0f);
        toast = string.Empty;
    }

    [HideFromIl2Cpp]
    private string ProfileCrumbSuffix()
    {
        var s = profileSession;
        string text = "  /  当前档位配置";
        if (s == null) return text;
        if (s.CurrentPluginName.Length > 0) text += "  /  " + s.CurrentPluginName;
        if (s.CurrentFileName.Length > 0) text += "  /  " + s.CurrentFileName;
        if (s.EditingEntry != null) text += "  /  " + s.EditingEntry.Key;
        return text;
    }

    [HideFromIl2Cpp]
    private void AddProfileHint(string text, float width, ref float y, bool error)
    {
        if (string.IsNullOrEmpty(text)) return;
        float height = WrapHeight(text, width, SettingsUiTheme.FontSmall);
        items.Add(new SettingsUiItem
        {
            Kind = SettingsUiItemKind.Hint,
            Rect = new Rect(0f, y, width, height),
            Text = text,
            Highlight = error,
        });
        y += height + 2f;
    }

    private static string ProfileKindLabel(SettingsUiProfileControlKind kind)
    {
        switch (kind)
        {
            case SettingsUiProfileControlKind.Toggle: return "开关";
            case SettingsUiProfileControlKind.Choice: return "选项";
            case SettingsUiProfileControlKind.MultilineJson: return "多行 JSON";
            case SettingsUiProfileControlKind.ReadOnly: return "只读";
            default: return "文本";
        }
    }

    private static string ProfileShortValue(string? value)
    {
        string text = SettingsUiText.SingleLine(value ?? string.Empty);
        return text.Length > 48 ? text.Substring(0, 48) + "…" : text;
    }

    [HideFromIl2Cpp]
    private void ApplyPendingProfileScroll()
    {
        if (!profileOpen || ProfileEditing || search.IsActive || profileSession == null) return;
        var target = profileSession.ConsumeScrollTarget();
        if (target == null) return;
        foreach (var item in items)
        {
            var entry = item.ProfileEntry;
            if (entry == null) continue;
            if (entry.FileName + "|" + entry.Section + "|" + entry.Key != target) continue;
            nav.ScrollTo(item.Rect.y);
            break;
        }
    }

    [HideFromIl2Cpp]
    private void BuildProfileItems(float width, ref float y)
    {
        var s = ProfileSession;
        AddItem(SettingsUiItemKind.Heading, 0f, ref y, width, 34f, "当前档位配置");
        y += 4f;
        AddProfileHint("仅列出当前游戏档位（当前存档）的模组配置文件；保存前自动备份，检测到外部修改会拒绝覆盖。", width, ref y, false);
        y += 6f;
        if (s.StatusMessage.Length > 0) AddProfileHint(s.StatusMessage, width, ref y, s.StatusIsError);
        if (s.HotApplyMessage.Length > 0) AddProfileHint("生效提示：" + s.HotApplyMessage, width, ref y, false);
        if (s.StatusMessage.Length > 0 || s.HotApplyMessage.Length > 0) y += 6f;

        if (s.IsEditing)
        {
            BuildProfileEditorItems(width, ref y, s);
            return;
        }

        switch (s.Level)
        {
            case SettingsUiProfileLevel.Plugins:
            {
                var plugins = s.GetPluginSummaries();
                if (plugins.Count == 0)
                {
                    AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, 56f, "当前档位暂无可编辑的配置文件。");
                    return;
                }
                foreach (var plugin in plugins)
                {
                    AddProfileRow(new SettingsUiItem
                    {
                        Kind = SettingsUiItemKind.ProfileRow,
                        Text = plugin.PluginName,
                        SubText = plugin.Summary,
                        Key = "plugin:" + plugin.PluginName,
                        Badge = "查看",
                    }, width, ref y);
                }
                return;
            }
            case SettingsUiProfileLevel.Files:
            {
                AddItem(SettingsUiItemKind.Heading, 0f, ref y, width, 30f, s.CurrentPluginName);
                y += 4f;
                var files = s.GetFilesForCurrentPlugin();
                if (files.Count == 0)
                {
                    AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, 48f, "该模组在当前档位没有配置文件。");
                    return;
                }
                foreach (var file in files)
                {
                    string kind = file.IsJsonDocument ? "独立 JSON 整文档" : (file.IsLoaded ? "已加载配置" : "仅磁盘文件");
                    string ro = file.IsReadOnly ? " · 只读" : string.Empty;
                    AddProfileRow(new SettingsUiItem
                    {
                        Kind = SettingsUiItemKind.ProfileRow,
                        Text = file.FileName,
                        SubText = kind + ro + " · " + file.Sections.Count + " 节",
                        Key = "file:" + file.FileName,
                        Badge = "打开",
                    }, width, ref y);
                }
                return;
            }
            case SettingsUiProfileLevel.Entries:
            {
                var file = s.GetCachedFile(s.CurrentFileName);
                AddItem(SettingsUiItemKind.Heading, 0f, ref y, width, 30f, s.CurrentFileName);
                y += 4f;
                if (file == null)
                {
                    AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, 48f, "找不到该配置文件。");
                    return;
                }
                if (file.HotApplySummary.Length > 0) AddProfileHint("保存后生效说明：" + file.HotApplySummary, width, ref y, false);
                if (file.IsReadOnly) AddProfileHint("该文件当前为只读，无法保存修改。", width, ref y, true);
                y += 4f;
                bool any = false;
                foreach (var section in file.Sections)
                {
                    if (section.Entries.Count == 0) continue;
                    AddGroup(section.Name.Length > 0 ? section.Name : "整文档", width, ref y);
                    foreach (var entry in section.Entries)
                    {
                        if (entry == null) continue;
                        any = true;
                        var kind = SettingsUiProfileSession.ControlKindFor(entry);
                        bool toggleOn = entry.DisplayValue.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
                        AddProfileRow(new SettingsUiItem
                        {
                            Kind = SettingsUiItemKind.ProfileRow,
                            Text = entry.Key,
                            ProfileValue = kind == SettingsUiProfileControlKind.Toggle ? (toggleOn ? "已启用" : "已关闭") : ProfileShortValue(entry.DisplayValue),
                            Key = "entry",
                            Badge = kind == SettingsUiProfileControlKind.Choice ? SettingsUiCompactLayout.ChoiceIndicator :
                                kind == SettingsUiProfileControlKind.ReadOnly ? "只读" : string.Empty,
                            Tone = kind == SettingsUiProfileControlKind.Toggle ? (toggleOn ? SettingsUiTone.On : SettingsUiTone.Off) : SettingsUiTone.Neutral,
                            ProfileEntry = entry,
                        }, width, ref y);
                    }
                }
                if (!any) AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, 48f, "该配置文件暂无可编辑条目。");
                return;
            }
        }
    }

    private bool profileChoiceOpen;

    [HideFromIl2Cpp]
    private void BuildProfileEditorItems(float width, ref float y, SettingsUiProfileSession s)
    {
        var entry = s.EditingEntry!;
        var kind = SettingsUiProfileSession.ControlKindFor(entry);
        AddItem(SettingsUiItemKind.Heading, 0f, ref y, width, 34f, entry.Key);
        y += 4f;
        string meta = (entry.Section.Length > 0 ? "[" + entry.Section + "]  " : string.Empty) +
                      "类型：" + ProfileKindLabel(kind) +
                      (entry.DefaultDisplay.Length > 0 ? "  ·  默认值：" + ProfileShortValue(entry.DefaultDisplay) : string.Empty);
        AddItem(SettingsUiItemKind.EditorMeta, 0f, ref y, width, 24f, meta);
        y += 4f;
        if (entry.HotApplyHint.Length > 0)
        {
            AddProfileHint("生效时机：" + entry.HotApplyHint, width, ref y, false);
            y += 4f;
        }
        if (entry.Description.Length > 0)
        {
            AddProfileHint(entry.Description, width, ref y, false);
            y += 4f;
        }

        if (kind == SettingsUiProfileControlKind.Choice)
        {
            items.Add(new SettingsUiItem { Kind = SettingsUiItemKind.ProfileChoice, Rect = new Rect(0f,y,width,38f), Text = entry.DisplayValue + (profileChoiceOpen ? " ▲" : " ▼"), Index = -1, Highlight = true });
            y += 44f;
            for (int i = 0; profileChoiceOpen && i < entry.Options.Count; i++)
            {
                string option = entry.Options[i];
                bool current = string.Equals(option, entry.DisplayValue, StringComparison.OrdinalIgnoreCase);
                items.Add(new SettingsUiItem
                {
                    Kind = SettingsUiItemKind.ProfileChoice,
                    Rect = new Rect(0f, y, width, 38f),
                    Text = option,
                    Index = i,
                    Highlight = current,
                });
                y += 44f;
            }
            y += 6f;
        }
        else
        {
            bool multiline = kind == SettingsUiProfileControlKind.MultilineJson;
            AddProfileHint(multiline
                ? "多行 JSON 原样整文档编辑（不转义、不截断）；点击下方保存按钮或 Ctrl+S 保存，Enter 换行。"
                : "输入后点击下方保存按钮或按回车确认，Esc 取消；支持 Ctrl+V 粘贴。", width, ref y, false);
            y += 4f;
            float inputHeight = multiline ? profileJsonHeight.GetHeight(s.Input.Buffer, width, SettingsUiTheme.FontSmall) : 42f;
            items.Add(new SettingsUiItem
            {
                Kind = SettingsUiItemKind.ProfileInput,
                Rect = new Rect(0f, y, width, inputHeight),
                Text = s.Input.Buffer,
                Highlight = multiline,
            });
            y += inputHeight + 8f;
        }

        if (s.Input.Error.Length > 0) AddProfileHint(s.Input.Error, width, ref y, true);
        if (s.HasConflict)
        {
            AddProfileHint("检测到文件被外部修改：已拒绝覆盖并保留你的草稿。可点击“重新加载最新内容”后再修改。", width, ref y, true);
        }
        y += 4f;

        float buttonX = 0f;
        float buttonWidth = 112f;
        AddProfileButton(ref buttonX, y, buttonWidth, "保存", "save", true);
        AddProfileButton(ref buttonX, y, buttonWidth, "取消", "cancel", false);
        if (s.HasConflict) AddProfileButton(ref buttonX, y, 168f, "重新加载最新内容", "reload", false);
        y += 46f;
    }

    [HideFromIl2Cpp]
    private void AddProfileButton(ref float x, float y, float width, string text, string key, bool primary)
    {
        items.Add(new SettingsUiItem
        {
            Kind = SettingsUiItemKind.ProfileButton,
            Rect = new Rect(x, y, width, 38f),
            Text = text,
            Key = key,
            Primary = primary,
        });
        x += width + 10f;
    }

    [HideFromIl2Cpp]
    private void ProfileActivate(SettingsUiItem item)
    {
        var s = ProfileSession;
        switch (item.Kind)
        {
            case SettingsUiItemKind.ProfileRoot:
                OpenProfileHome();
                return;
            case SettingsUiItemKind.ProfileSearchHit:
                OpenProfileHit(item.ProfileHit);
                return;
            case SettingsUiItemKind.ProfileInput:
                return;
            case SettingsUiItemKind.ProfileButton:
                switch (item.Key)
                {
                    case "save":
                        CommitProfileEdit();
                        return;
                    case "cancel":
                        profileChoiceOpen = false;
                        s.CancelEdit();
                        toast = string.Empty;
                        return;
                    case "reload":
                        if (s.ReloadCurrentFile()) ShowToast(s.StatusMessage, false);
                        else ShowToast(string.IsNullOrEmpty(s.StatusMessage) ? "重新加载失败。" : s.StatusMessage, true);
                        return;
                    case "back":
                        ProfileBack();
                        return;
                }
                return;
            case SettingsUiItemKind.ProfileChoice:
            {
                var editing = s.EditingEntry;
                if (editing == null) return;
                if (item.Index == -1) { profileChoiceOpen = !profileChoiceOpen; return; }
                if (item.Index < 0 || item.Index >= editing.Options.Count) return;
                profileChoiceOpen = false;
                bool ok = s.SaveDraft(editing, editing.Options[item.Index]);
                ShowToast(string.IsNullOrEmpty(s.StatusMessage) ? (ok ? "已保存" : "保存失败") : s.StatusMessage, !ok);
                return;
            }
            case SettingsUiItemKind.ProfileRow:
            {
                if (item.ProfileEntry == null)
                {
                    if (item.Key.StartsWith("plugin:", StringComparison.Ordinal)) s.EnterPlugin(item.Key.Substring(7));
                    else if (item.Key.StartsWith("file:", StringComparison.Ordinal)) s.EnterFile(item.Key.Substring(5));
                    nav.ScrollTo(0f);
                    return;
                }
                var entry = item.ProfileEntry;
                var kind = SettingsUiProfileSession.ControlKindFor(entry);
                if (kind == SettingsUiProfileControlKind.ReadOnly)
                {
                    s.BeginEdit(entry);
                    ShowToast(string.IsNullOrEmpty(s.StatusMessage) ? "该配置项为只读。" : s.StatusMessage, true);
                    return;
                }
                if (kind == SettingsUiProfileControlKind.Toggle)
                {
                    bool current = entry.DisplayValue.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
                    bool ok = s.SaveDraft(entry, current ? "false" : "true");
                    ShowToast(string.IsNullOrEmpty(s.StatusMessage) ? (ok ? "已保存" : "保存失败") : s.StatusMessage, !ok);
                    return;
                }
                profileChoiceOpen = false;
                if (!s.BeginEdit(entry))
                {
                    ShowToast(string.IsNullOrEmpty(s.StatusMessage) ? "无法编辑该项。" : s.StatusMessage, true);
                    return;
                }
                ResetSearch();
                nav.ScrollTo(0f);
                toast = string.Empty;
                return;
            }
        }
    }

    [HideFromIl2Cpp]
    private void CommitProfileEdit()
    {
        var s = ProfileSession;
        if (!s.SaveCurrentEdit())
        {
            ShowToast(string.IsNullOrEmpty(s.StatusMessage) ? "保存失败。" : s.StatusMessage, true);
            return;
        }
        ShowToast(string.IsNullOrEmpty(s.StatusMessage) ? "已保存" : s.StatusMessage, false);
    }

    [HideFromIl2Cpp]
    private void ProfileBack()
    {
        profileTooltip.Clear();
        var s = ProfileSession;
        profileChoiceOpen = false;
        if (s.IsEditing)
        {
            s.CancelEdit();
            nav.ScrollTo(0f);
            toast = string.Empty;
            return;
        }
        if (s.BackWithinProfile())
        {
            nav.ScrollTo(0f);
            return;
        }
        ResetProfile();
        nav.GoRoot();
        nav.ScrollTo(0f);
    }

    [HideFromIl2Cpp]
    private bool HandleProfileKey(Event e)
    {
        if (!profileOpen) return false;
        var s = ProfileSession;
        if (s.IsEditing)
        {
            if (search.Focused) search.Blur();
        }
        else if (search.Focused)
        {
            return false;
        }
        var key = e.keyCode;
        char ch = e.character;
        bool mod = e.control || e.command;

        if (s.IsEditing)
        {
            var entry = s.EditingEntry!;
            bool multiline = SettingsUiProfileSession.ControlKindFor(entry) == SettingsUiProfileControlKind.MultilineJson;
            if (key == KeyCode.Escape) { if (profileChoiceOpen) profileChoiceOpen = false; else ProfileBack(); toast = string.Empty; e.Use(); return true; }
            if (TextShortcut(e,s.Input.SelectAll,() => s.Input.SelectedText,s.Input.Backspace)) return true;
            if (key == KeyCode.Backspace) { s.Input.Backspace(); e.Use(); return true; }
            if (key == KeyCode.Delete) { s.Input.Delete(); e.Use(); return true; }
            if (key == KeyCode.LeftArrow) { s.Input.MoveLeft(); e.Use(); return true; }
            if (key == KeyCode.RightArrow) { s.Input.MoveRight(); e.Use(); return true; }
            if (key == KeyCode.Home) { s.Input.Home(); e.Use(); return true; }
            if (key == KeyCode.End) { s.Input.End(); e.Use(); return true; }
            if (key == KeyCode.V && mod)
            {
                try { s.Input.InsertText(GUIUtility.systemCopyBuffer); } catch (Exception) { }
                e.Use();
                return true;
            }
            if (key == KeyCode.S && mod) { CommitProfileEdit(); e.Use(); return true; }
            if (key == KeyCode.Tab) { e.Use(); return true; }
            if ((key == KeyCode.Return || key == KeyCode.KeypadEnter) && !multiline) { CommitProfileEdit(); e.Use(); return true; }
            if (!mod && !e.alt && ch != '\0')
            {
                if (multiline && (ch == '\r' || ch == '\n')) { s.Input.Insert('\n'); e.Use(); return true; }
                if (!char.IsControl(ch)) { s.Input.Insert(ch); e.Use(); return true; }
            }
            return true;
        }

        if (key == KeyCode.Escape)
        {
            if (search.IsActive) { ClearSearch(); search.Blur(); }
            else ProfileBack();
            e.Use();
            return true;
        }
        if (key == KeyCode.PageUp) { nav.PageBy(-1); e.Use(); return true; }
        if (key == KeyCode.PageDown) { nav.PageBy(1); e.Use(); return true; }
        if (key == KeyCode.Home) { nav.Home(); e.Use(); return true; }
        if (key == KeyCode.End) { nav.End(); e.Use(); return true; }
        if (key == KeyCode.UpArrow) { nav.ScrollBy(-SettingsUiTheme.RowHeight); e.Use(); return true; }
        if (key == KeyCode.DownArrow) { nav.ScrollBy(SettingsUiTheme.RowHeight); e.Use(); return true; }
        return false;
    }
}
