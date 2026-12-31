using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using CellMenu;
using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace HawCore.SettingsUI;

internal static class SettingsUiRuntime
{
    internal static SettingsUiBehaviour? Instance { get; set; }
}

internal enum SettingsUiItemKind
{
    Heading,
    Hint,
    Category,
    Module,
    ModuleToggle,
    Group,
    Field,
    EditorHeader,
    EditorMeta,
    EditorInput,
    EditorError,
    EditorButton,
    EditorOption,
    KeyPrompt,
    CustomEntry,
    ProfileRoot,
    ProfileRow,
    ProfileInput,
    ProfileButton,
    ProfileChoice,
    ProfileSearchHit,
}

internal sealed class SettingsUiItem
{
    internal SettingsUiRect Rect;
    internal SettingsUiItemKind Kind;
    internal string Text = string.Empty;
    internal string SubText = string.Empty;
    internal string Key = string.Empty;
    internal string Badge = string.Empty;
    internal int Index = -1;
    internal SettingsUiField? Field;
    internal SettingsUiCustomEntry? CustomEntry;
    internal SettingsUiProfileEntryModel? ProfileEntry;
    internal SettingsUiProfileRowLayout ProfileRowLayout;
    internal string ProfileValue = string.Empty;
    internal SettingsUiProfileSearchHit? ProfileHit;
    internal SettingsUiTone Tone = SettingsUiTone.Neutral;
    internal bool Highlight;
    internal bool Primary;
    internal bool Button;
    internal bool Disabled;
    internal float RightReserve;
}

/// <summary>
/// 模组设置模态面板：OnGUI 绘制 + 原生设置页入口联动。所有绘制与命中都基于同一份 BuildItems 布局，
/// 不依赖 GUILayout，打开时以全屏遮罩和空的 m_allItems 阻断底层设置页输入。关闭/失活/卸载时归还光标与原生输入。
/// </summary>
public sealed partial class SettingsUiBehaviour : MonoBehaviour
{
    private const float Gutter = 16f;
    private const float EditorInputPadX = 10f;

    private readonly SettingsUiNavigator nav = new();
    private readonly SettingsUiEditor editor = new();
    private readonly List<SettingsUiItem> items = new();
    private List<SettingsUiModuleView> modules = new();
    private List<SettingsUiCategory> categories = new();
    private SettingsUiChildWindowHost childWindow = new();

    // 仅供托管代码使用的内部子窗口状态；方法级 [HideFromIl2Cpp] 使其不进入 il2cpp 组件注册面。
    private SettingsUiChildWindowHost ChildWindow
    {
        [HideFromIl2Cpp]
        get => childWindow ??= new SettingsUiChildWindowHost();
    }

    private bool initialized;
    private bool open;
    private bool openRequested;
    private CM_PageSettings? pendingPage;
    private double nextRefreshAt;
    private double toastUntil;
    private string toast = string.Empty;
    private bool toastError;

    private bool stylesReady;
    private bool fontTried;
    private Font? readableFont;
    private string fontSource = "none";
    private double fontAcquireMs;
    private GUIStyle styleTitle = null!;
    private GUIStyle styleHeading = null!;
    private GUIStyle styleBody = null!;
    private GUIStyle styleBodyWrap = null!;
    private GUIStyle styleBold = null!;
    private GUIStyle styleGroup = null!;
    private GUIStyle styleSmall = null!;
    private GUIStyle styleSmallWrap = null!;
    private GUIStyle styleTiny = null!;
    private GUIStyle styleRight = null!;
    private GUIStyle styleCenter = null!;
    private GUIStyle styleInput = null!;

    private Rect panelRect;
    private Rect headerRect;
    private Rect crumbRect;
    private Rect contentRect;
    private Rect footerRect;
    private Rect closeRect;
    private Rect backRect;
    private Rect scrollTrackRect;
    private Rect scrollThumbRect;
    private bool showBack;

    private bool draggingScroll;
    private float dragOffset;
    private float totalContentHeight;
    private string lastContext = string.Empty;

    public SettingsUiBehaviour(IntPtr pointer) : base(pointer)
    {
    }

    [HideFromIl2Cpp]
    internal void Initialize()
    {
        initialized = true;
        SettingsUiRuntime.Instance = this;
    }

    [HideFromIl2Cpp]
    internal void Shutdown()
    {
        try { CloseModal(true); } catch (Exception) { }
        try { ChildWindow.Reset(); } catch (Exception) { }
        try { SettingsUiEntry.Shutdown(); } catch (Exception) { }
        if (ReferenceEquals(SettingsUiRuntime.Instance, this)) SettingsUiRuntime.Instance = null;
        initialized = false;
    }

    [HideFromIl2Cpp]
    internal void OnPageSetup(CM_PageSettings page)
    {
        SettingsUiEntry.Observe(page);
        ResetNativeInput(true);
        if (open) CloseModal(true);
    }
    [HideFromIl2Cpp]
    internal void OnPageActive(CM_PageSettings page, bool active)
    {
        if (!active && open) CloseModal(false);
        SettingsUiEntry.OnPageActive(page, active);
    }

    [HideFromIl2Cpp]
    internal void OnShowSettingsWindow(CM_PageSettings page)
    {
        if (open) CloseModal(true);
    }

    [HideFromIl2Cpp]
    private void RequestOpen(CM_PageSettings page)
    {
        if (page == null || page.WasCollected) return;
        pendingPage = page;
        openRequested = true;
    }

    private void Update()
    {
        try
        {
            Tick();
        }
        catch (Exception)
        {
            try { CloseModal(true); } catch (Exception) { }
        }
    }

    [HideFromIl2Cpp]
    private void Tick()
    {
        if (!initialized) return;
        SyncImeSession();

        var page = SettingsUiEntry.Page ?? pendingPage;
        if (page == null || page.WasCollected)
        {
            var live = MainMenuGuiLayer.Current;
            if (live != null && !live.WasCollected)
            {
                var livePage = live.PageSettings;
                if (livePage != null && !livePage.WasCollected) SettingsUiEntry.Observe(livePage);
            }
        }

        if (openRequested)
        {
            openRequested = false;
            var target = pendingPage;
            pendingPage = null;
            if (target != null && !target.WasCollected && target.m_isActive && target.gameObject.activeInHierarchy)
            {
                OpenModal(target);
            }
        }

        if (open)
        {
            var current = SettingsUiEntry.Page ?? pendingPage;
            if (current == null || current.WasCollected || !current.m_isActive || !current.gameObject.activeInHierarchy)
            {
                CloseModal(false);
                return;
            }
            SettingsUiEntry.BlockNativeInput(current);
            if (SyncChildWindow()) return;
            if (ChildWindow.BlocksParentInput(Time.frameCount)) return;
            DriveNativeInput(current);
            if (Time.unscaledTime >= nextRefreshAt)
            {
                nextRefreshAt = Time.unscaledTime + 1.0;
                RefreshCatalog();
            }
            if (toast.Length > 0 && Time.unscaledTime >= toastUntil) toast = string.Empty;
            return;
        }

        if (editor.Active) editor.Cancel();
        SettingsUiEntry.EnsureAttached(RequestOpen);
    }

    [HideFromIl2Cpp]
    private void OpenModal(CM_PageSettings page)
    {
        if (open) return;
        ChildWindow.Reset();
        nav.Open();
        editor.Cancel();
        CloseDropdown();
        ResetSearch();
        ResetProfile();
        toast = string.Empty;
        toastError = false;
        draggingScroll = false;

        ResetNativeInput(true);
        open = true;
        nextRefreshAt = Time.unscaledTime + 1.0;
        RefreshCatalog();
        SettingsUiEntry.BlockNativeInput(page);
        DriveNativeInput(page);
    }

    [HideFromIl2Cpp]
    private void CloseModal(bool restoreInput)
    {
        EndImeSession();
        try { ChildWindow.CloseChild(); } catch (Exception) { }
        if (!open) return;
        open = false;
        openRequested = false;
        pendingPage = null;
        editor.Cancel();
        CloseDropdown();
        ResetSearch();
        ResetProfile();
        nav.Close();
        toast = string.Empty;
        draggingScroll = false;
        ResetNativeInput(false);
        nativeOwner.Arm(Time.realtimeSinceStartup);   // 关闭这一下按压在松开前仍归面板，防穿透（与 DriveNativeInput 共用同一时钟）
        try { SettingsUiEntry.RestoreNativeInput(); } catch (Exception) { }
    }

    [HideFromIl2Cpp]
    private void RefreshCatalog()
    {
        catalogRevision++;
        try
        {
            modules = SettingsUiCatalog.BuildModules();
            categories = SettingsUiCatalog.BuildCategories(modules);
        }
        catch (Exception)
        {
            modules = new List<SettingsUiModuleView>();
            categories = new List<SettingsUiCategory>();
        }

        if (nav.Level == SettingsUiLevel.Module && FindModule(nav.ModuleId) == null)
        {
            if (editor.Active) editor.Cancel();
            nav.Back();
        }
        if (nav.Level == SettingsUiLevel.Category && !CategoryExists(nav.CategoryKey))
        {
            if (editor.Active) editor.Cancel();
            nav.GoRoot();
        }
    }

    [HideFromIl2Cpp]
    private bool CategoryExists(string key)
    {
        foreach (var category in categories)
        {
            if (string.Equals(category.Key, key, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    [HideFromIl2Cpp]
    private SettingsUiModuleView? FindModule(string id)
    {
        foreach (var module in modules)
        {
            if (string.Equals(module.Id, id, StringComparison.Ordinal)) return module;
        }
        return null;
    }

    [HideFromIl2Cpp]
    private SettingsUiCategory? FindCategory(string key)
    {
        foreach (var category in categories)
        {
            if (string.Equals(category.Key, key, StringComparison.Ordinal)) return category;
        }
        return null;
    }

    [HideFromIl2Cpp]
    private void ShowToast(string text, bool error)
    {
        toast = SettingsUiText.Clean(text ?? string.Empty);
        toastError = error;
        toastUntil = Time.unscaledTime + 2.8;
    }

    [HideFromIl2Cpp]
    private void GoBack()
    {
        toast = string.Empty;
        if (editor.Active)
        {
            editor.Cancel();
            return;
        }
        CloseDropdown();
        if (profileOpen && !search.IsActive)
        {
            ProfileBack();
            return;
        }
        if (search.IsActive)
        {
            ClearSearch();
            search.Blur();
            return;
        }
        search.Blur();
        if (!nav.Back()) CloseModal(true);
    }

    // ------------------------------------------------------------------ OnGUI / 输入

    private void OnGUI()
    {
        if (!open) return;
        try
        {
            // 前台子窗口打开期间或刚关闭的这一帧，父页既不绘制也不处理事件：不盖住子窗口、避免 Esc/点击穿透。
            if (SyncChildWindow()) return;
            if (ChildWindow.BlocksParentInput(Time.frameCount)) return;
            int oldDepth = GUI.depth;
            GUI.depth = -100;
            HandleEvent();
            GUI.depth = oldDepth;
        }
        catch (Exception)
        {
            try { CloseModal(true); } catch (Exception) { }
        }
    }

    // 每帧核对可选前台子窗口状态；由打开变关闭的那一帧复位父页输入并保留按压归属，防止关闭点击/Esc 穿透。
    [HideFromIl2Cpp]
    private bool SyncChildWindow()
    {
        var result = ChildWindow.Sync(Time.frameCount);
        if (result == SettingsUiChildWindowHost.SyncResult.JustClosed) ApplyChildWindowClosed(Time.realtimeSinceStartup);
        return ChildWindow.Foreground;
    }

    // 子窗口关闭当帧：清掉父页待结算点击与按压边沿，并沿用原关闭归属让同一按压在松开前仍被吞掉。
    [HideFromIl2Cpp]
    private void ApplyChildWindowClosed(double now)
    {
        ResetNativeInput(false);
        nativeOwner.Arm(now);
    }

    [HideFromIl2Cpp]
    private void HandleEvent()
    {
        var e = Event.current;
        if (e == null) return;
        if (ime.SessionActive) SyncImeSession();
        bool keyDown = e.type == EventType.KeyDown;
        ObserveImeFrame(keyDown);
        // 只处理真正有语义的 IMGUI 事件：按键、绘制，以及有待结算的点击（BuildFrame 命中依赖最新布局）。
        // 其余事件（Layout/鼠标移动/滚轮等）不更新面板布局，避免每帧重复 BuildFrame。
        bool repaint = e.type == EventType.Repaint;
        if (!repaint && !keyDown && !pendingClick) return;

        // 首次绘制一次性分段计时：区分字体/样式初始化、布局与绘制各自的耗时；只在这一次记录，不逐帧打印。
        bool firstPaint = repaint && !stylesReady;
        long stylesStart = firstPaint ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        if (repaint) EnsureStyles();
        long stylesEnd = firstPaint ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        BuildFrame();
        ApplyPendingClick();
        long layoutEnd = firstPaint ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;

        // 鼠标不再读取 IMGUI 的 e.mousePosition：命中、hover、绘制统一用 DriveNativeInput 采样的原生光标。
        switch (e.type)
        {
            case EventType.KeyDown:
                HandleKeyDown(e);
                SyncImeSession();
                return;
            case EventType.Repaint:
                Draw(e, NativePointer());
                if (firstPaint) LogFirstPaint(stylesStart, stylesEnd, layoutEnd, System.Diagnostics.Stopwatch.GetTimestamp());
                return;
        }
    }

    [HideFromIl2Cpp]
    private void LogFirstPaint(long stylesStart, long stylesEnd, long layoutEnd, long drawEnd)
    {
        try
        {
            double freq = System.Diagnostics.Stopwatch.Frequency;
            double stylesMs = (stylesEnd - stylesStart) * 1000.0 / freq;
            double layoutMs = (layoutEnd - stylesEnd) * 1000.0 / freq;
            double drawMs = (drawEnd - layoutEnd) * 1000.0 / freq;
            HawCorePlugin.Current?.Log.LogInfo(string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "[SettingsUI] 首次绘制分段：样式 {0:0.0}ms（字体 {1:0.0}ms，来源 {2}），布局与点击结算 {3:0.0}ms，绘制 {4:0.0}ms，合计 {5:0.0}ms，条目 {6}",
                stylesMs, fontAcquireMs, fontSource, layoutMs, drawMs, stylesMs + layoutMs + drawMs, items.Count));
        }
        catch (Exception) { }
    }

    [HideFromIl2Cpp]
    private void HandleKeyDown(Event e)
    {
        ResetCaretBlink();
        var key = e.keyCode;
        var ch = e.character;
        if (HandleImeKey(e)) return;
        if (profileOpen && HandleProfileKey(e)) return;
        if (HandleDropdownKey(e)) return;
        if (editor.Active)
        {
            if (key == KeyCode.Escape)
            {
                editor.Cancel();
                toast = string.Empty;
                e.Use();
                return;
            }

            if (editor.CapturingKey)
            {
                if (key == KeyCode.None) return;
                var keyName = key.ToString();
                if (editor.CaptureKey(keyName, out bool changed, out string error))
                {
                    ShowToast(changed ? SettingsUiStrings.Saved : SettingsUiStrings.NoChange, false);
                    RefreshCatalog();
                }
                else
                {
                    ShowToast(string.IsNullOrEmpty(error) ? SettingsUiStrings.ErrorKey : error, true);
                }
                e.Use();
                return;
            }

            if (key == KeyCode.Return || key == KeyCode.KeypadEnter)
            {
                CommitEditor();
                e.Use();
                return;
            }
            if (TextShortcut(e, editor.SelectAll, () => editor.SelectedText, editor.Backspace)) return;
            if (key == KeyCode.Backspace) { editor.Backspace(); e.Use(); return; }
            if (key == KeyCode.Delete) { editor.Delete(); e.Use(); return; }
            if (key == KeyCode.LeftArrow) { editor.MoveLeft(); e.Use(); return; }
            if (key == KeyCode.RightArrow) { editor.MoveRight(); e.Use(); return; }
            if (key == KeyCode.Home) { editor.Home(); e.Use(); return; }
            if (key == KeyCode.End) { editor.End(); e.Use(); return; }
            if (key == KeyCode.V && (e.control || e.command))
            {
                try { editor.InsertText(GUIUtility.systemCopyBuffer); } catch (Exception) { }
                e.Use();
                return;
            }
            if (key == KeyCode.Tab)
            {
                e.Use();
                return;
            }
            if (!e.control && !e.command && !e.alt && ch != '\0' && !char.IsControl(ch))
            {
                editor.Insert(ch);
                e.Use();
                return;
            }
            return;
        }

        if (HandleSearchKey(e)) return;
        if (key == KeyCode.Escape)
        {
            GoBack();
            e.Use();
            return;
        }
        if (key == KeyCode.PageUp) { nav.PageBy(-1); e.Use(); return; }
        if (key == KeyCode.PageDown) { nav.PageBy(1); e.Use(); return; }
        if (key == KeyCode.Home) { nav.Home(); e.Use(); return; }
        if (key == KeyCode.End) { nav.End(); e.Use(); return; }
        if (key == KeyCode.UpArrow) { nav.ScrollBy(-SettingsUiTheme.RowHeight); e.Use(); return; }
        if (key == KeyCode.DownArrow) { nav.ScrollBy(SettingsUiTheme.RowHeight); e.Use(); return; }
    }

    [HideFromIl2Cpp]
    private void CommitEditor()
    {
        if (!editor.Active) return;
        if (editor.Commit(out bool changed, out string error))
        {
            ShowToast(changed ? SettingsUiStrings.Saved : SettingsUiStrings.NoChange, false);
            RefreshCatalog();
        }
        else
        {
            ShowToast(string.IsNullOrEmpty(error) ? SettingsUiStrings.SaveFailed : error, true);
        }
    }

    [HideFromIl2Cpp]
    private void HandleMouseDown(Vector2 mouse)
    {
        ResetTextDrag();
        if (HandleDropdownClick(mouse)) return;
        if (closeRect.Contains(mouse))
        {
            CloseModal(true);
            return;
        }
        if (showBack && backRect.Contains(mouse))
        {
            GoBack();
            return;
        }
        if (HandleSearchBarMouse(mouse)) return;
        if (!contentRect.Contains(mouse))
        {
            search.Blur();
            return;
        }

        if (nav.MaxScroll > 0f && mouse.x >= contentRect.xMax - 12f)
        {
            search.Blur();
            BeginScrollDrag(mouse);
            return;
        }

        var local = new Vector2(mouse.x - contentRect.x, mouse.y - contentRect.y + nav.Scroll);
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var item = items[i];
            if (!IsInteractive(item.Kind)) continue;
            if (item.Rect.Contains(local))
            {
                search.Blur();
                switch (item.Kind)
                {
                    case SettingsUiItemKind.EditorInput:
                    {
                        if (!editor.Active || editor.CapturingKey) return;
                        BeginTextDrag(TextTarget.Editor, new Rect(contentRect.x + item.Rect.x + EditorInputPadX, contentRect.y + item.Rect.y - nav.Scroll, Math.Max(1f,item.Rect.width-EditorInputPadX*2f), item.Rect.height), mouse);
                        return;
                    }
                    case SettingsUiItemKind.ProfileInput:
                    {
                        BeginTextDrag(TextTarget.Profile, new Rect(contentRect.x+item.Rect.x+10f,contentRect.y+item.Rect.y-nav.Scroll+6f,Math.Max(1,item.Rect.width-20f),Math.Max(1,item.Rect.height-12f)),mouse,item.Highlight);
                        return;
                    }
                    default:
                        Activate(item);
                        return;
                }
            }
        }
        search.Blur();
    }

    [HideFromIl2Cpp]
    private static bool IsInteractive(SettingsUiItemKind kind)
    {
        return kind == SettingsUiItemKind.Category ||
               kind == SettingsUiItemKind.Module ||
               kind == SettingsUiItemKind.ModuleToggle ||
               kind == SettingsUiItemKind.Field ||
               kind == SettingsUiItemKind.EditorInput ||
               kind == SettingsUiItemKind.EditorButton ||
               kind == SettingsUiItemKind.EditorOption ||
               kind == SettingsUiItemKind.CustomEntry ||
               kind == SettingsUiItemKind.KeyPrompt ||
               kind == SettingsUiItemKind.ProfileRoot ||
               kind == SettingsUiItemKind.ProfileRow ||
               kind == SettingsUiItemKind.ProfileInput ||
               kind == SettingsUiItemKind.ProfileButton ||
               kind == SettingsUiItemKind.ProfileChoice ||
               kind == SettingsUiItemKind.ProfileSearchHit;
    }

    // 绘制、横向跟随和点击定位共用同一个已加载中文字体的 GUIStyle 测宽。
    [HideFromIl2Cpp]
    private float MeasureEditorText(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        try
        {
            if (styleInput != null) return styleInput.CalcSize(new GUIContent(text)).x;
        }
        catch (Exception) { }
        return text.Length * 10f;
    }

    [HideFromIl2Cpp]
    private void Activate(SettingsUiItem item)
    {
        if (item.Kind != SettingsUiItemKind.ProfileRoot && item.Kind != SettingsUiItemKind.ProfileRow &&
            item.Kind != SettingsUiItemKind.ProfileInput && item.Kind != SettingsUiItemKind.ProfileButton &&
            item.Kind != SettingsUiItemKind.ProfileChoice && item.Kind != SettingsUiItemKind.ProfileSearchHit)
        {
            profileOpen = false;
        }
        switch (item.Kind)
        {
            case SettingsUiItemKind.Category:
            {
                var category = FindCategory(item.Key);
                CloseDropdown();
                nav.EnterCategory(item.Key, category?.Label ?? SettingsUiCatalog.CategoryLabel(item.Key));
                editor.Cancel();
                toast = string.Empty;
                return;
            }
            case SettingsUiItemKind.Module:
                CloseDropdown();
                nav.EnterModule(item.Key);
                editor.Cancel();
                toast = string.Empty;
                return;
            case SettingsUiItemKind.ModuleToggle:
            {
                var view = FindModule(item.Key);
                if (view == null) return;
                if (view.Toggle(out string error))
                {
                    ShowToast(SettingsUiStrings.Saved, false);
                    RefreshCatalog();
                }
                else ShowToast(error, true);
                return;
            }
            case SettingsUiItemKind.Field:
            {
                var field = item.Field;
                if (field == null) return;
                if (field.Kind == SettingsUiKind.Toggle)
                {
                    if (field.TryToggle(out string error))
                    {
                        ShowToast(SettingsUiStrings.Saved, false);
                        RefreshCatalog();
                    }
                    else ShowToast(error, true);
                }
                else if (field.Kind == SettingsUiKind.Unsupported)
                {
                    ShowToast(SettingsUiStrings.UnsupportedSetting, true);
                }
                else if (TryOpenDropdown(item))
                {
                    return;
                }
                else
                {
                    CloseDropdown();
                    editor.Begin(field);
                    toast = string.Empty;
                }
                return;
            }
            case SettingsUiItemKind.EditorButton:
            {
                switch (item.Key)
                {
                    case "save":
                        CommitEditor();
                        return;
                    case "cancel":
                        editor.Cancel();
                        toast = string.Empty;
                        return;
                    case "reset":
                        if (editor.Active)
                        {
                            if (editor.ResetToDefault(out bool changed, out string error))
                            {
                                ShowToast(changed ? SettingsUiStrings.ResetDone : SettingsUiStrings.NoChange, false);
                                RefreshCatalog();
                            }
                            else ShowToast(error, true);
                        }
                        return;
                    case "key":
                        editor.StartKeyCapture();
                        return;
                }
                return;
            }
            case SettingsUiItemKind.EditorOption:
            {
                var field = editor.Field;
                if (field == null || item.Index < 0 || item.Index >= field.Options.Count) return;
                if (editor.CommitOption(field.Options[item.Index], out bool changed, out string error))
                {
                    ShowToast(changed ? SettingsUiStrings.Saved : SettingsUiStrings.NoChange, false);
                    RefreshCatalog();
                }
                else ShowToast(error, true);
                return;
            }
            case SettingsUiItemKind.KeyPrompt:
                editor.StartKeyCapture();
                return;
            case SettingsUiItemKind.CustomEntry:
            {
                if (SettingsUiChildWindowHost.Supports(item.CustomEntry))
                {
                    InvokeChildWindowEntry(item.CustomEntry!);
                    return;
                }
                InvokeCustomEntry(item.CustomEntry, () => CloseModal(true));
                return;
            }
            case SettingsUiItemKind.ProfileRoot:
            case SettingsUiItemKind.ProfileRow:
            case SettingsUiItemKind.ProfileInput:
            case SettingsUiItemKind.ProfileButton:
            case SettingsUiItemKind.ProfileChoice:
            case SettingsUiItemKind.ProfileSearchHit:
                ProfileActivate(item);
                return;
        }
    }

    // 带可选前台子窗口的入口：不关闭设置面板；回调成功后只有子窗口实际报告在前台才暂停父页输入/绘制。
    [HideFromIl2Cpp]
    private void InvokeChildWindowEntry(SettingsUiCustomEntry entry)
    {
        if (!ChildWindow.Launch(entry)) return;
        pendingClick = false;
        draggingScroll = false;
        ResetTextDrag();
        nativePress.Reset();
        nativeDown = false;
    }

    // 入口回调：先执行面板关闭（恢复原生输入与光标），再执行外部回调；异常隔离并记入 HawSettings.Errors。
    [HideFromIl2Cpp]
    internal static void InvokeCustomEntry(SettingsUiCustomEntry? entry, Action? closePanel)
    {
        if (entry == null) return;
        try { closePanel?.Invoke(); } catch (Exception) { }
        try
        {
            entry.OnActivate();
        }
        catch (Exception ex)
        {
            HawSettings.ReportError($"[HawCore] settings entry '{entry.Id}' activate failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    [HideFromIl2Cpp]
    private void BeginScrollDrag(Vector2 mouse)
    {
        if (nav.MaxScroll <= 0f) return;
        draggingScroll = true;
        if (scrollThumbRect.Contains(mouse))
        {
            dragOffset = mouse.y - scrollThumbRect.y;
            return;
        }
        dragOffset = scrollThumbRect.height * 0.5f;
        float span = Math.Max(1f, contentRect.height - scrollThumbRect.height);
        float ratio = (mouse.y - contentRect.y - dragOffset) / span;
        nav.ScrollToRatio(ratio);
    }

    [HideFromIl2Cpp]
    private void UpdateScrollDrag(Vector2 mouse)
    {
        if (nav.MaxScroll <= 0f) return;
        float span = Math.Max(1f, contentRect.height - scrollThumbRect.height);
        float ratio = (mouse.y - contentRect.y - dragOffset) / span;
        nav.ScrollToRatio(ratio);
    }

    // ------------------------------------------------------------------ 布局（事件与绘制共用）

    [HideFromIl2Cpp]
    private void BuildFrame()
    {
        SyncSearchEditing();
        // Repair any stale panel flag before choosing the page to draw. A closed session has no profile page.
        if (profileOpen && (profileSession == null || profileSession.Level == SettingsUiProfileLevel.Closed))
        {
            ResetProfile();
            nav.GoRoot();
        }
        float screenWidth = Mathf.Max(1, Screen.width);
        float screenHeight = Mathf.Max(1, Screen.height);
        float margin = screenWidth < 720f || screenHeight < 480f ? 10f : 32f;
        float width = Mathf.Min(screenWidth - margin * 2f, SettingsUiTheme.MaxPanelWidth);
        width = Mathf.Max(Mathf.Min(SettingsUiTheme.MinPanelWidth, screenWidth - 8f), width);
        float height = Mathf.Min(screenHeight - margin * 2f, SettingsUiTheme.MaxPanelHeight);
        height = Mathf.Max(Mathf.Min(SettingsUiTheme.MinPanelHeight, screenHeight - 8f), height);
        width = Mathf.Min(width, screenWidth - 8f);
        height = Mathf.Min(height, screenHeight - 8f);

        panelRect = new Rect(Mathf.Round((screenWidth - width) * 0.5f), Mathf.Round((screenHeight - height) * 0.5f), width, height);
        headerRect = new Rect(panelRect.x, panelRect.y, width, SettingsUiTheme.HeaderHeight);
        crumbRect = new Rect(panelRect.x, headerRect.yMax, width, SettingsUiTheme.CrumbHeight);
        footerRect = new Rect(panelRect.x, panelRect.yMax - SettingsUiTheme.FooterHeight, width, SettingsUiTheme.FooterHeight);
        float contentTop = crumbRect.yMax + SettingsUiTheme.PadSm;
        float contentBottom = footerRect.y - SettingsUiTheme.PadSm;
        float contentHeight = contentBottom - contentTop;
        contentRect = new Rect(panelRect.x + SettingsUiTheme.Pad, contentTop, width - SettingsUiTheme.Pad * 2f, Mathf.Max(16f, contentHeight));

        // 搜索框固定在面包屑与滚动内容区之间、不随内容滚动；编辑器（含按键捕获）打开时让出位置与焦点。
        showSearchBar = !editor.Active && !ProfileEditing && contentBottom - contentTop >= SearchBarHeight + SearchBarGap + 16f;
        if (showSearchBar)
        {
            LayoutSearchBar(contentRect.x, contentTop, contentRect.width);
            float shiftedTop = contentTop + SearchBarHeight + SearchBarGap;
            contentRect = new Rect(contentRect.x, shiftedTop, contentRect.width, Mathf.Max(16f, contentBottom - shiftedTop));
        }
        else
        {
            ClearSearchBarRects();
        }
        closeRect = new Rect(panelRect.xMax - 82f, panelRect.y + 13f, 66f, 30f);
        backRect = new Rect(panelRect.x + SettingsUiTheme.Pad, crumbRect.y + 2f, 62f, crumbRect.height - 4f);
        showBack = editor.Active || nav.Level != SettingsUiLevel.Root || profileOpen;

        nav.SetViewport(contentRect.height);
        BuildItems();
        nav.SetContentHeight(totalContentHeight);
        ApplyPendingProfileScroll();
        ApplyPendingSearchScroll();
        SyncSearchMode();

        if (nav.MaxScroll > 0f)
        {
            scrollTrackRect = new Rect(contentRect.xMax - 8f, contentRect.y, 8f, contentRect.height);
            float thumbHeight = Mathf.Max(28f, contentRect.height * (contentRect.height / Mathf.Max(1f, totalContentHeight)));
            thumbHeight = Mathf.Min(thumbHeight, contentRect.height);
            float thumbY = contentRect.y + (contentRect.height - thumbHeight) * nav.ScrollRatio;
            scrollThumbRect = new Rect(scrollTrackRect.x, thumbY, scrollTrackRect.width, thumbHeight);
        }
        else
        {
            scrollTrackRect = new Rect(0f, 0f, 0f, 0f);
            scrollThumbRect = new Rect(0f, 0f, 0f, 0f);
        }
    }

    [HideFromIl2Cpp]
    private void BuildItems()
    {
        items.Clear();
        float width = Mathf.Max(80f, contentRect.width - Gutter);
        float y = 0f;

        if (editor.Active)
        {
            BuildEditorItems(width, ref y);
        }
        else if (search.IsActive)
        {
            BuildSearchItems(width, ref y);
        }
        else if (profileOpen)
        {
            BuildProfileItems(width, ref y);
        }
        else
        {
            switch (nav.Level)
            {
                case SettingsUiLevel.Root:
                    BuildRootItems(width, ref y);
                    break;
                case SettingsUiLevel.Category:
                    BuildCategoryItems(width, ref y);
                    break;
                case SettingsUiLevel.Module:
                    BuildModuleItems(width, ref y);
                    break;
            }
        }

        totalContentHeight = y + SettingsUiTheme.PadLg;
        if (totalContentHeight < 1f) totalContentHeight = 1f;
    }

    [HideFromIl2Cpp]
    private void AddItem(SettingsUiItemKind kind, float x, ref float y, float width, float height, string text = "", string subText = "")
    {
        items.Add(new SettingsUiItem
        {
            Kind = kind,
            Rect = new SettingsUiRect(x, y, width, height),
            Text = text,
            SubText = subText,
        });
        y += height;
    }

    [HideFromIl2Cpp]
    private void BuildRootItems(float width, ref float y)
    {
        AddItem(SettingsUiItemKind.Heading, 0f, ref y, width, 34f, SettingsUiStrings.RootHeading);
        y += 4f;
        float hintHeight = WrapHeight(SettingsUiStrings.RootHint, width, SettingsUiTheme.FontSmall);
        AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, hintHeight, SettingsUiStrings.RootHint);
        y += 10f;
        BuildProfileRootEntry(width, ref y);

        if (categories.Count == 0)
        {
            AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, 64f, SettingsUiStrings.EmptyRoot);
            return;
        }

        foreach (var category in categories)
        {
            var item = new SettingsUiItem
            {
                Kind = SettingsUiItemKind.Category,
                Rect = new SettingsUiRect(0f, y, width, 58f),
                Text = category.Label,
                SubText = category.Summary,
                Key = category.Key,
            };
            items.Add(item);
            y += 66f;
        }
    }

    [HideFromIl2Cpp]
    private void BuildCategoryItems(float width, ref float y)
    {
        var category = FindCategory(nav.CategoryKey);
        string heading = category?.Label ?? SettingsUiCatalog.CategoryLabel(nav.CategoryKey);
        AddItem(SettingsUiItemKind.Heading, 0f, ref y, width, 34f, heading);
        y += 4f;
        float hintHeight = WrapHeight(SettingsUiStrings.QuickToggleHint, width, SettingsUiTheme.FontSmall);
        AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, hintHeight, SettingsUiStrings.QuickToggleHint);
        y += 10f;

        bool any = false;
        var customEntries = SettingsUiCatalog.BuildCategoryEntries(nav.CategoryKey);
        var boundEntries = new HashSet<string>(StringComparer.Ordinal);
        foreach (var view in modules)
        {
            if (!string.Equals(view.CategoryKey, nav.CategoryKey, StringComparison.Ordinal)) continue;
            var editorEntry = SettingsUiCatalog.FindModuleEditorEntry(view, customEntries);
            if (editorEntry != null) boundEntries.Add(editorEntry.Id);
        }
        foreach (var customEntry in customEntries)
        {
            if (customEntry == null || boundEntries.Contains(customEntry.Id)) continue;
            any = true;
            AddCustomEntryRow(customEntry, width, ref y);
        }
        foreach (var view in modules)
        {
            if (!string.Equals(view.CategoryKey, nav.CategoryKey, StringComparison.Ordinal)) continue;
            any = true;
            var editorEntry = SettingsUiCatalog.FindModuleEditorEntry(view, customEntries);
            var row = SettingsUiModuleRowLayout.Create(view, editorEntry, width, y);
            items.Add(row.Module);
            items.Add(row.Toggle);
            if (row.Editor != null) items.Add(row.Editor);
            y = row.NextY;
        }

        if (!any)
        {
            AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, 56f, SettingsUiStrings.EmptyCategory);
        }
    }

    [HideFromIl2Cpp]
    private void AddCustomEntryRow(SettingsUiCustomEntry entry, float width, ref float y)
    {
        items.Add(SettingsUiCatalog.CreateEntryItem(entry, width, y));
        y += 74f;
    }

    [HideFromIl2Cpp]
    private void BuildModuleItems(float width, ref float y)
    {
        var view = FindModule(nav.ModuleId);
        if (view == null)
        {
            AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, 56f, SettingsUiStrings.EmptyCategory);
            return;
        }

        AddItem(SettingsUiItemKind.Heading, 0f, ref y, width, 34f, view.Name);
        y += 4f;
        var moduleHeader = SettingsUiModuleHeader.Create(view, width, y, SettingsUiCatalog.FindModuleEditorEntry(view));
        items.Add(moduleHeader.Status);
        items.Add(moduleHeader.Toggle);
        if (moduleHeader.Editor != null) items.Add(moduleHeader.Editor);
        y = moduleHeader.NextY;

        if (view.Description.Length > 0)
        {
            float descHeight = WrapHeight(view.Description, width, SettingsUiTheme.FontSmall);
            AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, descHeight, view.Description);
            y += 4f;
        }

        string meta = SettingsUiStrings.TechnicalId + "：" + view.Id + "　" + SettingsUiStrings.ConfigPath + "：" + view.ConfigPath;
        float metaHeight = WrapHeight(meta, width, SettingsUiTheme.FontTiny);
        AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, metaHeight, meta);
        y += 8f;

        if (view.Groups.Count == 0)
        {
            AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, 48f, SettingsUiStrings.EmptySettings);
            return;
        }

        foreach (var group in view.Groups)
        {
            AddGroup(group.Label, width, ref y);
            foreach (var field in group.Fields)
            {
                AddCompactSetting(field, width, ref y);
            }
        }
    }

    [HideFromIl2Cpp]
    private void BuildEditorItems(float width, ref float y)
    {
        var field = editor.Field;
        if (field == null) return;

        AddItem(SettingsUiItemKind.Heading, 0f, ref y, width, 34f, field.Label);
        y += 4f;

        string meta = SettingsUiStrings.KindLabel(field.Kind) + "  ·  " + SettingsUiStrings.DefaultLabel + "：" + field.DefaultDisplay;
        if (field.Kind == SettingsUiKind.Number && field.RangeText.Length > 0)
        {
            meta += "  ·  " + SettingsUiStrings.RangeLabel + "：" + field.RangeText;
        }
        AddItem(SettingsUiItemKind.EditorMeta, 0f, ref y, width, 24f, meta);
        y += 4f;

        if (field.Help.Length > 0)
        {
            float helpHeight = WrapHeight(field.Help, width, SettingsUiTheme.FontSmall);
            AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, helpHeight, field.Help);
            y += 8f;
        }

        if (field.Kind == SettingsUiKind.KeyBinding)
        {
            float hintHeight = WrapHeight(SettingsUiStrings.KeyHint, width, SettingsUiTheme.FontSmall);
            AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, hintHeight, SettingsUiStrings.KeyHint);
            y += 8f;
            AddItem(SettingsUiItemKind.EditorMeta, 0f, ref y, width, 26f, SettingsUiStrings.CurrentKeyLabel + "：" + field.DisplayValue);
            y += 6f;
            var prompt = new SettingsUiItem
            {
                Kind = SettingsUiItemKind.KeyPrompt,
                Rect = new Rect(0f, y, Mathf.Min(280f, width), 48f),
                Text = editor.CapturingKey ? SettingsUiStrings.KeyCaptureWaiting : SettingsUiStrings.KeyCaptureButton,
                Highlight = editor.CapturingKey,
            };
            items.Add(prompt);
            y += 58f;
        }
        else
        {
            string hint = field.Kind == SettingsUiKind.Choice ? SettingsUiStrings.ChoiceHint : SettingsUiStrings.EditHint;
            float hintHeight = WrapHeight(hint, width, SettingsUiTheme.FontSmall);
            AddItem(SettingsUiItemKind.Hint, 0f, ref y, width, hintHeight, hint);
            y += 8f;
            AddItem(SettingsUiItemKind.EditorInput, 0f, ref y, width, 42f, editor.Buffer);
            y += 8f;
            if (editor.Error.Length > 0)
            {
                float errorHeight = WrapHeight(editor.Error, width, SettingsUiTheme.FontSmall);
                AddItem(SettingsUiItemKind.EditorError, 0f, ref y, width, errorHeight, editor.Error);
                y += 6f;
            }
            if (field.Kind == SettingsUiKind.Choice)
            {
                for (int i = 0; i < field.Options.Count; i++)
                {
                    var option = field.Options[i];
                    bool current = string.Equals(option.Label, field.DisplayValue, StringComparison.OrdinalIgnoreCase);
                    items.Add(new SettingsUiItem
                    {
                        Kind = SettingsUiItemKind.EditorOption,
                        Rect = new Rect(0f, y, width, 38f),
                        Text = option.Label,
                        Index = i,
                        Highlight = current,
                    });
                    y += 44f;
                }
                y += 6f;
            }
        }

        // 底部操作按钮
        float buttonY = y;
        float buttonWidth = 112f;
        float x = 0f;
        if (field.Kind == SettingsUiKind.KeyBinding)
        {
            AddButton(ref x, buttonY, buttonWidth, SettingsUiStrings.ActionReset, "reset", false);
            AddButton(ref x, buttonY, buttonWidth, SettingsUiStrings.ActionCancel, "cancel", false);
        }
        else
        {
            AddButton(ref x, buttonY, buttonWidth, SettingsUiStrings.ActionSave, "save", true);
            AddButton(ref x, buttonY, buttonWidth, SettingsUiStrings.ActionReset, "reset", false);
            AddButton(ref x, buttonY, buttonWidth, SettingsUiStrings.ActionCancel, "cancel", false);
        }
        y += 46f;

        if (field.Kind == SettingsUiKind.Choice || field.Kind == SettingsUiKind.Text || field.Kind == SettingsUiKind.Number)
        {
            float footerHint = WrapHeight(SettingsUiStrings.CursorHint, width, SettingsUiTheme.FontTiny);
            AddItem(SettingsUiItemKind.EditorMeta, 0f, ref y, width, footerHint, SettingsUiStrings.CursorHint);
        }
    }

    [HideFromIl2Cpp]
    private void AddButton(ref float x, float y, float width, string text, string key, bool primary)
    {
        items.Add(new SettingsUiItem
        {
            Kind = SettingsUiItemKind.EditorButton,
            Rect = new Rect(x, y, width, 38f),
            Text = text,
            Key = key,
            Primary = primary,
        });
        x += width + 10f;
    }

    [HideFromIl2Cpp]
    private static float WrapHeight(string text, float width, int fontSize)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        float perChar = Math.Max(6f, fontSize * 0.92f);
        int perLine = Math.Max(8, (int)(width / perChar));
        int lines = (text.Length + perLine - 1) / perLine;
        if (lines < 1) lines = 1;
        if (lines > 10) lines = 10;
        return lines * (fontSize + 7f) + 4f;
    }

    // ------------------------------------------------------------------ 绘制

    [HideFromIl2Cpp]
    private void EnsureStyles()
    {
        if (stylesReady) return;
        if (!fontTried)
        {
            fontTried = true;
            long fontStart = System.Diagnostics.Stopwatch.GetTimestamp();
            try { readableFont = AcquireReadableFont(out string source); fontSource = source; }
            catch (Exception)
            {
                readableFont = null;
                fontSource = "exception";
            }
            fontAcquireMs = (System.Diagnostics.Stopwatch.GetTimestamp() - fontStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }
        var baseStyle = GUI.skin != null ? GUI.skin.label : new GUIStyle();
        styleTitle = MakeStyle(baseStyle, SettingsUiTheme.FontTitle, TextAnchor.MiddleLeft, FontStyle.Normal, false);
        styleHeading = MakeStyle(baseStyle, SettingsUiTheme.FontHeading, TextAnchor.MiddleLeft, FontStyle.Normal, false);
        styleBody = MakeStyle(baseStyle, SettingsUiTheme.FontBody, TextAnchor.MiddleLeft, FontStyle.Normal, false);
        styleBodyWrap = MakeStyle(baseStyle, SettingsUiTheme.FontBody, TextAnchor.UpperLeft, FontStyle.Normal, true);
        styleBold = MakeStyle(baseStyle, SettingsUiTheme.FontBody, TextAnchor.MiddleLeft, FontStyle.Bold, false);
        styleGroup = MakeStyle(baseStyle, SettingsUiTheme.FontHeading, TextAnchor.MiddleLeft, FontStyle.Normal, false);
        styleSmall = MakeStyle(baseStyle, SettingsUiTheme.FontSmall, TextAnchor.MiddleLeft, FontStyle.Normal, false);
        styleSmallWrap = MakeStyle(baseStyle, SettingsUiTheme.FontSmall, TextAnchor.UpperLeft, FontStyle.Normal, true);
        styleTiny = MakeStyle(baseStyle, SettingsUiTheme.FontTiny, TextAnchor.MiddleLeft, FontStyle.Normal, false);
        styleRight = MakeStyle(baseStyle, SettingsUiTheme.FontBody, TextAnchor.MiddleRight, FontStyle.Normal, false);
        styleCenter = MakeStyle(baseStyle, SettingsUiTheme.FontBody, TextAnchor.MiddleCenter, FontStyle.Normal, false);
        styleInput = MakeStyle(baseStyle, SettingsUiTheme.FontBody + 1, TextAnchor.MiddleLeft, FontStyle.Normal, false);
        stylesReady = true;
    }

    // A skin such as Arial can pass HasCharacter through OS fallback. Prefer a CJK family directly.
    private bool ownsReadableFont;

    [HideFromIl2Cpp]
    private Font? AcquireReadableFont(out string source)
    {
        try
        {
            var created = CreateReadableFont();
            if (created != null)
            {
                ownsReadableFont = true;
                source = "system CJK '" + FontNameOf(created) + "'";
                return created;
            }
        }
        catch (Exception) { }
        if (TryReuseSkinFont(GUI.skin, out Font? reused, out string reusedLabel))
        {
            source = reusedLabel;
            return reused;
        }
        source = "skin default";
        return null;
    }

    private void OnDestroy()
    {
        try { ChildWindow.CloseChild(); } catch (Exception) { }
        EndImeSession();
        if (ownsReadableFont && readableFont != null) Destroy(readableFont);
        readableFont = null;
        ownsReadableFont = false;
    }

    // 只检查 GUI.skin.label.font 与 GUI.skin.font，不做全场景扫描；返回的字体归原 skin 所有，调用方不得销毁。
    [HideFromIl2Cpp]
    private static bool TryReuseSkinFont(GUISkin? skin, out Font? candidate, out string source)
    {
        candidate = null;
        source = "none";
        if (skin == null) return false;
        Font? labelFont = null;
        try
        {
            var label = skin.label;
            if (label != null) labelFont = label.font;
        }
        catch (Exception) { labelFont = null; }
        if (ReusableFont(labelFont))
        {
            candidate = labelFont;
            source = "reuse skin.label.font '" + FontNameOf(labelFont) + "'";
            return true;
        }
        Font? skinFont = null;
        try { skinFont = skin.font; } catch (Exception) { skinFont = null; }
        if (skinFont != null && (labelFont == null || skinFont.Pointer != labelFont.Pointer) && ReusableFont(skinFont))
        {
            candidate = skinFont;
            source = "reuse skin.font '" + FontNameOf(skinFont) + "'";
            return true;
        }
        return false;
    }

    [HideFromIl2Cpp]
    private static bool ReusableFont(Font? font)
    {
        if (font == null) return false;
        try
        {
            if (font.Pointer == IntPtr.Zero || font.WasCollected) return false;
            if (!font.dynamic) return false;
            for (int i = 0; i < ReadableProbe.Length; i++)
            {
                if (!font.HasCharacter(ReadableProbe[i])) return false;
            }
            return true;
        }
        catch (Exception) { return false; }
    }

    [HideFromIl2Cpp]
    private static string FontNameOf(Font? font)
    {
        try { return font != null ? (font.name ?? string.Empty) : string.Empty; }
        catch (Exception) { return string.Empty; }
    }

    // 界面实际会出现的中文与符号抽样：复用前必须全部命中，避免缺字。
    private const string ReadableProbe = "模组设置按用途选择分类搜索全部项待重启将启用关闭返回保存取消确认恢复默认说明范围值个已未·“…▼✓。（），：；";

    [HideFromIl2Cpp]
    private GUIStyle MakeStyle(GUIStyle baseStyle, int fontSize, TextAnchor alignment, FontStyle fontStyle, bool wrap)
    {
        var style = new GUIStyle(baseStyle)
        {
            fontSize = fontSize,
            alignment = alignment,
            fontStyle = fontStyle,
            wordWrap = wrap,
            richText = false,
            clipping = TextClipping.Clip,
            padding = new RectOffset(0, 0, 0, 0),
        };
        if (readableFont != null) style.font = readableFont;
        style.normal.textColor = ToColor(SettingsUiTheme.Ink);
        return style;
    }

    // 与 conflictmodlist/TeamVersionsDriver 相同：绕开 CreateDynamicFontFromOSFont 的 IL2CPP 桩约束，
    // 单独 NoInlining 使类型加载/JIT 失败只落在本方法内，由调用方兜成默认字体。
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Font? CreateReadableFont()
    {
        var created = new Font();
        try
        {
            Font.Internal_CreateDynamicFont(created, new Il2CppStringArray(ReadableFonts), SettingsUiTheme.FontBody);
            if (!created.HasCharacter('模') || !created.HasCharacter('组') || !created.HasCharacter('置'))
            {
                Destroy(created);
                return null;
            }
            return created;
        }
        catch
        {
            try { Destroy(created); } catch (Exception) { }
            throw;
        }
    }

    private static readonly string[] ReadableFonts =
    {
        "Microsoft YaHei UI", "Microsoft YaHei", "Source Han Sans SC", "Noto Sans CJK SC", "DengXian", "SimHei",
    };

    [HideFromIl2Cpp]
    private static Color ToColor(int rgb, float alpha = 1f)
    {
        return new Color(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, alpha);
    }

    [HideFromIl2Cpp]
    private static void Fill(Rect rect, Color color)
    {
        if (rect.width <= 0f || rect.height <= 0f) return;
        var previous = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        GUI.color = previous;
    }

    [HideFromIl2Cpp]
    private static void Border(Rect rect, Color color, float thickness = 1f)
    {
        Fill(new Rect(rect.x, rect.y, rect.width, thickness), color);
        Fill(new Rect(rect.x, rect.yMax - thickness, rect.width, thickness), color);
        Fill(new Rect(rect.x, rect.y, thickness, rect.height), color);
        Fill(new Rect(rect.xMax - thickness, rect.y, thickness, rect.height), color);
    }

    [HideFromIl2Cpp]
    private static void Text(Rect rect, string text, GUIStyle style, Color color)
    {
        if (string.IsNullOrEmpty(text)) return;
        style.normal.textColor = color;
        GUI.Label(rect, text, style);
    }

    [HideFromIl2Cpp]
    private SettingsUiItem? HoveredItem(Vector2 mouse)
    {
        if (!contentRect.Contains(mouse)) return null;
        var local = new Vector2(mouse.x - contentRect.x, mouse.y - contentRect.y + nav.Scroll);
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var item = items[i];
            if (IsInteractive(item.Kind) && item.Rect.Contains(local)) return item;
        }
        return null;
    }

    [HideFromIl2Cpp]
    private void Draw(Event e, Vector2 mouse)
    {
        var ink = ToColor(SettingsUiTheme.Ink);
        var quiet = ToColor(SettingsUiTheme.Quiet);
        var muted = ToColor(SettingsUiTheme.Muted);
        var accent = ToColor(SettingsUiTheme.Accent);
        var border = ToColor(SettingsUiTheme.Border);
        var surface = ToColor(SettingsUiTheme.Surface);
        var surfaceHover = ToColor(SettingsUiTheme.SurfaceHover);
        var selected = ToColor(SettingsUiTheme.SurfaceSelected);
        var baseColor = ToColor(SettingsUiTheme.Base, SettingsUiTheme.PanelAlpha);

        // 全屏遮罩：视觉压暗并拦截面板外事件。
        Fill(new Rect(0f, 0f, Screen.width, Screen.height), ToColor(SettingsUiTheme.Scrim, SettingsUiTheme.ScrimAlpha));

        Fill(panelRect, baseColor);
        Fill(headerRect, surface);
        Fill(new Rect(panelRect.x, headerRect.yMax - SettingsUiTheme.RuleHeight, panelRect.width, SettingsUiTheme.RuleHeight), accent);
        Fill(footerRect, surface);
        Fill(new Rect(panelRect.x, footerRect.y, panelRect.width, 1f), border);
        Border(panelRect, border);

        Text(new Rect(panelRect.x + SettingsUiTheme.PadLg, panelRect.y + 4f, panelRect.width - 120f, headerRect.height - 8f),
            SettingsUiStrings.Title, styleTitle, ink);

        bool closeHover = closeRect.Contains(mouse);
        Fill(closeRect, closeHover ? surfaceHover : surface);
        Border(closeRect, closeHover ? accent : border);
        Text(closeRect, SettingsUiStrings.Close, styleCenter, closeHover ? accent : ink);

        if (showBack)
        {
            bool backHover = backRect.Contains(mouse);
            Fill(backRect, backHover ? surfaceHover : surface);
            Border(backRect, backHover ? accent : border);
            Text(backRect, SettingsUiStrings.Back, styleCenter, backHover ? accent : ink);
        }

        float crumbX = panelRect.x + SettingsUiTheme.Pad + (showBack ? 70f : 0f);
        var crumbs = nav.Breadcrumb(SettingsUiStrings.Title, FindModule(nav.ModuleId)?.Name ?? string.Empty);
        string crumbText = string.Join("  /  ", crumbs);
        if (profileOpen) crumbText += ProfileCrumbSuffix();
        if (editor.Active) crumbText += "  /  " + SettingsUiStrings.EditCrumb;
        Text(new Rect(crumbX, crumbRect.y, panelRect.xMax - crumbX - SettingsUiTheme.Pad, crumbRect.height),
            crumbText, styleSmall, muted);

        DrawSearchBar(mouse);

        var hovered = HoveredItem(mouse);
        GUI.BeginGroup(contentRect);
        float scroll = nav.Scroll;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var rect = new Rect(item.Rect.x, item.Rect.y - scroll, item.Rect.width, item.Rect.height);
            if (rect.yMax < 0f || rect.y > contentRect.height) continue;
            bool hover = ReferenceEquals(item, hovered);
            DrawItem(item, rect, hover, ink, quiet, muted, accent, border, surface, surfaceHover, selected);
        }
        GUI.EndGroup();
        ApplyImeCandidatePosition();

        if (nav.MaxScroll > 0f)
        {
            Fill(scrollTrackRect, ToColor(SettingsUiTheme.Base, 1f));
            bool dragHover = draggingScroll || scrollThumbRect.Contains(mouse);
            Fill(scrollThumbRect, dragHover ? accent : ToColor(SettingsUiTheme.Muted));
        }

        string footerHint = editor.Active
            ? (editor.CapturingKey ? SettingsUiStrings.KeyFooterHint : SettingsUiStrings.EditFooterHint)
            : search.IsActive ? SearchFooterHint
            : profileOpen ? ProfileFooterHint : SettingsUiStrings.BrowseFooterHint;
        Text(new Rect(footerRect.x + SettingsUiTheme.PadLg, footerRect.y, footerRect.width - 220f, footerRect.height),
            footerHint, styleTiny, muted);

        if (toast.Length > 0)
        {
            Text(new Rect(footerRect.xMax - 320f, footerRect.y, 304f, footerRect.height),
                toast, styleSmall, toastError ? ToColor(SettingsUiTheme.Danger) : ToColor(SettingsUiTheme.Success));
        }

        // 不透明面板会遮挡底层原生光标：只在面板打开、已聚焦、坐标有效、在面板内且系统光标不可见时，
        // 用与 hover/命中同一个 NativePointer 在所有面板元素之后（最上层）画自绘指针，避免双指针或错位。
        if (DropdownOpen) { profileTooltip.Clear(); DrawDropdown(mouse); }
        else DrawSettingTooltip(mouse);
        DrawCursor(mouse);
    }

    [HideFromIl2Cpp]
    private void DrawCursor(Vector2 mouse)
    {
        if (!SettingsCursorPaint.ShouldDraw(nativeCursor.Valid, open, Focused(), SystemCursorVisible(),
                mouse.x, mouse.y, panelRect.x, panelRect.y, panelRect.width, panelRect.height)) return;
        float x = mouse.x - panelRect.x;
        float y = mouse.y - panelRect.y;
        var hovered = HoveredItem(mouse);
        bool iBeam = SettingsUiEditor.ShouldUseIBeam(hovered != null && (hovered.Kind == SettingsUiItemKind.EditorInput || hovered.Kind == SettingsUiItemKind.ProfileInput),
            editor.Active || (profileOpen && profileSession != null && profileSession.IsEditing), editor.CapturingKey);
        Color accent = ToColor(SettingsUiTheme.Accent);
        GUI.BeginGroup(panelRect);
        try
        {
            if (iBeam)
            {
                // I 形文本光标：黑色描边 + 亮芯，与面板同一原生鼠标坐标。
                float top = y - 9f;
                float bottom = y + 9f;
                Fill(new Rect(x - 2f, top, 4f, bottom - top), Color.black);
                Fill(new Rect(x - 5f, top, 10f, 4f), Color.black);
                Fill(new Rect(x - 5f, bottom - 4f, 10f, 4f), Color.black);
                Fill(new Rect(x, top + 1f, 2f, bottom - top - 2f), accent);
                Fill(new Rect(x - 4f, top + 1f, 8f, 2f), accent);
                Fill(new Rect(x - 4f, bottom - 3f, 8f, 2f), accent);
            }
            else
            {
                // 黑色描边 + 亮芯（Accent），与 Conflict 面板 DrawPanelCursor 同形；不隐藏、不移动、不锁定系统 Cursor。
                Fill(new Rect(x, y, 4f, 15f), Color.black);
                Fill(new Rect(x, y, 13f, 4f), Color.black);
                Fill(new Rect(x, y, 2f, 13f), accent);
                Fill(new Rect(x, y, 11f, 2f), accent);
            }
        }
        finally { GUI.EndGroup(); }
    }

    [HideFromIl2Cpp]
    private static bool SystemCursorVisible()
    {
        try { return Cursor.visible; }
        catch (Exception) { return false; }
    }

    [HideFromIl2Cpp]
    private void DrawItem(SettingsUiItem item, Rect rect, bool hover, Color ink, Color quiet, Color muted, Color accent,
        Color border, Color surface, Color surfaceHover, Color selected)
    {
        switch (item.Kind)
        {
            case SettingsUiItemKind.Heading:
                Text(new Rect(rect.x, rect.y, rect.width, rect.height), item.Text, styleHeading, accent);
                break;
            case SettingsUiItemKind.Hint:
            {
                Color color = item.Highlight
                    ? ToColor(SettingsUiTheme.Danger)
                    : item.Tone == SettingsUiTone.Pending
                        ? ToColor(SettingsUiTheme.Warning)
                        : item.Tone == SettingsUiTone.On
                            ? ToColor(SettingsUiTheme.Accent)
                            : muted;
                Text(new Rect(rect.x, rect.y, rect.width, rect.height), item.Text, styleSmallWrap, color);
                break;
            }
            case SettingsUiItemKind.Category:
            {
                Fill(rect, hover ? surfaceHover : surface);
                Border(rect, hover ? accent : border);
                Text(new Rect(rect.x + 14f, rect.y + 2f, rect.width - 130f, 29f), item.Text, styleBold, ink);
                Text(new Rect(rect.x + 14f, rect.y + 31f, rect.width - 130f, 25f), item.SubText, styleSmall, muted);
                Text(new Rect(rect.xMax - 110f, rect.y, 96f, rect.height), SettingsUiStrings.EnterCategory, styleRight, accent);
                break;
            }
            case SettingsUiItemKind.Module:
            {
                Fill(rect, hover ? surfaceHover : surface);
                Border(rect, item.Tone == SettingsUiTone.Pending ? ToColor(SettingsUiTheme.Warning) : hover ? accent : border);
                float textWidth = Math.Max(0f, rect.width - (item.RightReserve > 0f ? item.RightReserve : 120f));
                Text(new Rect(rect.x + 14f, rect.y + 4f, textWidth, 29f), item.Text, styleBold, ink);
                Color statusColor = item.Tone == SettingsUiTone.On
                    ? ToColor(SettingsUiTheme.Success)
                    : item.Tone == SettingsUiTone.Pending
                        ? ToColor(SettingsUiTheme.Warning)
                        : muted;
                Text(new Rect(rect.x + 14f, rect.y + 33f, textWidth, 27f), item.SubText, styleSmall, statusColor);
                break;
            }
            case SettingsUiItemKind.ModuleToggle:
            {
                Fill(rect, hover ? selected : surfaceHover);
                Border(rect, item.Highlight ? accent : border);
                Text(rect, item.Text, styleCenter, item.Highlight ? accent : ink);
                break;
            }
            case SettingsUiItemKind.Group:
                Text(SettingsUiCompactLayout.GroupTextRect(rect), item.Text, styleGroup, accent);
                break;
            case SettingsUiItemKind.Field:
                DrawCompactSetting(item, rect, hover);
                break;
            case SettingsUiItemKind.CustomEntry:
            {
                if (item.Button)
                {
                    Fill(rect, hover ? selected : surfaceHover);
                    Border(rect, hover ? accent : border);
                    Text(rect, item.Text, styleCenter, hover ? accent : ink);
                    break;
                }
                Fill(rect, hover ? surfaceHover : surface);
                Border(rect, hover ? accent : border);
                Text(new Rect(rect.x + 14f, rect.y + 4f, Math.Max(0f, rect.width - 150f), 29f), item.Text, styleBold, ink);
                Text(new Rect(rect.x + 14f, rect.y + 33f, Math.Max(0f, rect.width - 150f), 27f), item.SubText, styleSmall, muted);
                string actionLabel = item.CustomEntry?.ActionLabel ?? string.Empty;
                Text(new Rect(rect.xMax - 126f, rect.y, 112f, rect.height), actionLabel, styleRight, accent);
                break;
            }
            case SettingsUiItemKind.EditorHeader:
                Text(rect, item.Text, styleHeading, ink);
                break;
            case SettingsUiItemKind.EditorMeta:
                Text(rect, item.Text, styleTiny, muted);
                break;
            case SettingsUiItemKind.EditorInput:
            {
                Fill(rect, ToColor(SettingsUiTheme.Base, 1f));
                Border(rect, accent, 2f);
                float innerWidth = Math.Max(1f, rect.width - EditorInputPadX * 2f);
                var clip = new Rect(rect.x + EditorInputPadX, rect.y, innerWidth, rect.height);
                GUI.BeginGroup(clip);
                try
                {
                    float offset = editor.HorizontalOffset();
                    float caretX = -1f;
                    string comp = editor.Active && !editor.CapturingKey ? ime.Composition : string.Empty;
                    string text = item.Text;
                    if (editor.Active && !editor.CapturingKey)
                    {
                        caretX = editor.EnsureCaretVisible(innerWidth, MeasureEditorText);
                        offset = editor.HorizontalOffset();
                        if (comp.Length > 0)
                        {
                            int cursor = Mathf.Clamp(editor.Cursor, 0, text.Length);
                            string before = text.Substring(0, cursor) + comp;
                            text = before + text.Substring(cursor);
                            float compPrefix = MeasureEditorText(before);
                            offset = Mathf.Max(0f, compPrefix - Math.Max(1f, innerWidth - 4f));
                            caretX = compPrefix - offset;
                            imeCandidateGuiPos = new Vector2(contentRect.x + clip.x + Mathf.Clamp(caretX, 0f, Math.Max(0f, innerWidth - 2f)),
                                contentRect.y + clip.y + rect.height - 2f);
                        }
                    }
                    float textWidth = Math.Max(innerWidth, MeasureEditorText(text) + 4f);
                    if (editor.HasSelection && comp.Length == 0) DrawSelection(editor.Buffer,editor.SelectionStart,editor.SelectionEnd,offset,innerWidth,rect.height,MeasureEditorText,accent);
                    Text(new Rect(-offset, 0f, textWidth, rect.height), text, styleInput, ink);
                    if (caretX >= 0f && CaretVisible())
                    {
                        float x = Mathf.Clamp(caretX, 0f, Math.Max(0f, innerWidth - 2f));
                        Fill(new Rect(x, 9f, 2f, rect.height - 18f), accent);
                    }
                }
                catch (Exception) { }
                finally { GUI.EndGroup(); }
                break;
            }
            case SettingsUiItemKind.EditorError:
                Text(rect, item.Text, styleSmallWrap, ToColor(SettingsUiTheme.Danger));
                break;
            case SettingsUiItemKind.EditorButton:
            {
                bool primary = item.Primary;
                Fill(rect, primary ? (hover ? accent : ToColor(SettingsUiTheme.Accent, 0.9f)) : hover ? surfaceHover : surface);
                Border(rect, primary ? accent : hover ? accent : border);
                Text(rect, item.Text, styleCenter, primary ? ToColor(SettingsUiTheme.Base, 1f) : ink);
                break;
            }
            case SettingsUiItemKind.EditorOption:
            {
                Fill(rect, item.Highlight ? selected : hover ? surfaceHover : surface);
                Border(rect, item.Highlight ? accent : hover ? accent : border);
                Text(new Rect(rect.x + 12f, rect.y, rect.width - 24f, rect.height), item.Text, styleSmall, item.Highlight ? accent : ink);
                break;
            }
            case SettingsUiItemKind.KeyPrompt:
            {
                Fill(rect, item.Highlight ? selected : hover ? surfaceHover : surface);
                Border(rect, item.Highlight ? accent : hover ? accent : border);
                Text(rect, item.Text, styleCenter, item.Highlight ? accent : ink);
                break;
            }
            case SettingsUiItemKind.ProfileRoot:
            {
                Fill(rect, hover ? surfaceHover : surface);
                Border(rect, hover ? accent : border);
                Text(new Rect(rect.x + 14f, rect.y + 2f, rect.width - 130f, 29f), item.Text, styleBold, ink);
                Text(new Rect(rect.x + 14f, rect.y + 31f, rect.width - 130f, 25f), item.SubText, styleSmall, muted);
                Text(new Rect(rect.xMax - 110f, rect.y, 96f, rect.height), "进入", styleRight, accent);
                break;
            }
            case SettingsUiItemKind.ProfileRow:
            {
                Fill(rect, item.Highlight ? selected : hover ? surfaceHover : surface);
                Border(rect, item.Tone == SettingsUiTone.On ? accent : hover ? accent : border);
                DrawProfileRowText(item, rect, ink, muted, accent);
                break;
            }
            case SettingsUiItemKind.ProfileInput:
            {
                Fill(rect, ToColor(SettingsUiTheme.Base, 1f));
                Border(rect, accent, 2f);
                var inputRect = new Rect(rect.x + 10f, rect.y + 6f, Math.Max(0f, rect.width - 20f), Math.Max(0f, rect.height - 12f));
                DrawProfileText(inputRect,item.Highlight,ink,accent);
                break;
            }
            case SettingsUiItemKind.ProfileButton:
            {
                bool primary = item.Primary;
                Fill(rect, primary ? (hover ? accent : ToColor(SettingsUiTheme.Accent, 0.9f)) : hover ? surfaceHover : surface);
                Border(rect, primary ? accent : hover ? accent : border);
                Text(rect, item.Text, styleCenter, primary ? ToColor(SettingsUiTheme.Base, 1f) : ink);
                break;
            }
            case SettingsUiItemKind.ProfileChoice:
            {
                Fill(rect, item.Highlight ? selected : hover ? surfaceHover : surface);
                Border(rect, item.Highlight ? accent : hover ? accent : border);
                Text(new Rect(rect.x + 12f, rect.y, rect.width - 24f, rect.height), item.Text, styleSmall, item.Highlight ? accent : ink);
                break;
            }
            case SettingsUiItemKind.ProfileSearchHit:
            {
                Fill(rect, hover ? surfaceHover : surface);
                Border(rect, hover ? accent : border);
                DrawProfileRowText(item, rect, ink, muted, accent);
                break;
            }
        }
    }
}
