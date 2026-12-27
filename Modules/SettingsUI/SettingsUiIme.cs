using System;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;
namespace HawCore.SettingsUI
{
    /// <summary>与 KeyCode 解耦的按键分类，便于纯逻辑测试；候选数字键单独归类以便在组词刚结束时吞掉触发键。</summary>
    internal enum SettingsUiImeKey
    {
        None, Other, Digit, Backspace, Delete, Left, Right, Up, Down, Home, End,
        PageUp, PageDown, Return, KeypadEnter, Escape, Tab, Space
    }

    internal enum SettingsUiImeDecision { PassThrough, Consume, InsertChar }

    /// <summary>
    /// 基于 Unity 2019.4 真实 interop 的 IME 组词会话状态机。
    /// 纯逻辑部分不触碰 IL2CPP native 方法；compositionString 只作组词内联覆盖，绝不直接写入文本 buffer，
    /// 确认上屏仅消费 character != 0 的 KeyDown 一次，避免 IME 组词上屏与 KeyDown.character 重复插入。
    /// </summary>
    internal sealed class SettingsUiIme
    {
        internal bool SessionActive { get; private set; }
        internal string Composition { get; private set; } = string.Empty;
        internal bool HardwareActive { get; private set; }

        private bool hadComposition;
        // 组词非空->空转换的待消费标记：只允许紧接着的下一次 KeyDown（HandleKey）消费一次，不跨按键、不按时间泛吞。
        private bool transitionPending;
        private bool editorTarget;
        private IMECompositionMode imeModeBefore = IMECompositionMode.Auto;
        private bool textFieldInputBefore;

        internal static bool ShouldEnable(bool modalOpen, bool pageActive, bool windowFocused, bool editorTextEditing, bool searchFocused)
            => modalOpen && pageActive && windowFocused && (editorTextEditing || searchFocused);

        internal bool SyncSession(bool enable) => SyncSession(enable, false);

        internal bool SyncSession(bool enable, bool editorTarget)
        {
            if (SessionActive == enable)
            {
                // 会话保持开启但输入目标在编辑器与搜索间切换：丢弃旧目标组词与待消费结束标记，不打断硬件 IME 模式。
                if (enable && this.editorTarget != editorTarget) ResetTracking();
                this.editorTarget = editorTarget;
                return false;
            }
            SessionActive = enable;
            this.editorTarget = enable && editorTarget;
            ResetTracking();
            return true;
        }

        // 焦点输入目标切换时只清本地组词/结束跟踪，不重写硬件 IME 模式以免打断系统输入法。
        internal void ResetTracking()
        {
            Composition = string.Empty;
            hadComposition = false;
            transitionPending = false;
        }

        // 非 KeyDown 事件（如 Repaint）观察到组词清空时只更新覆盖层，不把结束标记留给后续无关按键。
        internal void ClearPendingTransition() => transitionPending = false;

        internal void ObserveComposition(string? composition, double now)
        {
            string current = SessionActive ? (composition ?? string.Empty) : string.Empty;
            if (current.Length > 0)
            {
                Composition = current;
                hadComposition = true;
                transitionPending = false;
            }
            else
            {
                if (hadComposition)
                {
                    transitionPending = true;
                    hadComposition = false;
                }
                Composition = string.Empty;
            }
        }

        internal SettingsUiImeDecision HandleKey(SettingsUiImeKey key, char ch, bool control, bool command, bool alt,
            string? composition, double now)
        {
            // 若外层 ObserveImeFrame 已先观察到清空，这里幂等保留其 transitionPending，由本次 HandleKey 取走后立即清零。
            ObserveComposition(composition, now);
            if (!SessionActive)
            {
                transitionPending = false;
                return SettingsUiImeDecision.PassThrough;
            }
            bool justEnded = transitionPending;
            transitionPending = false;

            bool printable = ch != '\0' && !char.IsControl(ch);
            bool clean = !control && !command && !alt;
            // 已提交结果字符：非 ASCII 可打印、无修饰键、不在当前组词串内（覆盖组合串尚未清空先收到上屏字符的情况）。
            bool resultChar = clean && printable && ch > 127 && Composition.IndexOf(ch) < 0;

            if (Composition.Length > 0)
                return resultChar ? SettingsUiImeDecision.InsertChar : SettingsUiImeDecision.Consume;

            // 仅消费组词刚结束的那一次事件（触发键本身或空 character 同步事件）；后续任何新按键一律恢复正常路径。
            if (justEnded)
                return resultChar ? SettingsUiImeDecision.InsertChar : SettingsUiImeDecision.Consume;

            return clean && printable && (key == SettingsUiImeKey.None || ch > 127)
                ? SettingsUiImeDecision.InsertChar
                : SettingsUiImeDecision.PassThrough;
        }

        internal static bool ApplyImeDecision(SettingsUiImeDecision decision, char ch,
            SettingsUiEditor? editor, SettingsUiSearchState? search)
        {
            if (decision == SettingsUiImeDecision.Consume) return true;
            if (decision != SettingsUiImeDecision.InsertChar) return false;
            if (editor != null) editor.Insert(ch);
            else if (search != null) search.Insert(ch);
            return true;
        }

        // ------------------------------------------------------------ Unity 2019.4 interop 适配（仅在实机执行）

        internal string ReadComposition()
        {
            try { return GUIUtility.compositionString ?? string.Empty; }
            catch (Exception) { return string.Empty; }
        }

        internal void SyncHardware(bool enable)
        {
            try
            {
                if (enable)
                {
                    if (!HardwareActive)
                    {
                        try { imeModeBefore = Input.imeCompositionMode; } catch (Exception) { }
                        try { textFieldInputBefore = GUIUtility.textFieldInput; } catch (Exception) { }
                        HardwareActive = true;
                    }
                    GUIUtility.textFieldInput = true;
                    // 只在需要时写一次 imeCompositionMode：重复写会打断进行中的系统 IME 组词。
                    if (Input.imeCompositionMode != IMECompositionMode.On) Input.imeCompositionMode = IMECompositionMode.On;
                }
                else if (HardwareActive)
                {
                    HardwareActive = false;
                    try { GUIUtility.textFieldInput = textFieldInputBefore; } catch (Exception) { }
                    try { if (Input.imeCompositionMode != imeModeBefore) Input.imeCompositionMode = imeModeBefore; } catch (Exception) { }
                }
            }
            catch (Exception) { }
        }

        internal void SetCandidatePosition(Vector2 guiPosition)
        {
            try { GUIUtility.compositionCursorPos = guiPosition; } catch (Exception) { }
        }
    }

    /// <summary>SettingsUiBehaviour 的 IME 接线：不抢 GUIUtility.keyboardControl，不影响原生 IMGUI 控件焦点。</summary>
    public sealed partial class SettingsUiBehaviour
    {
        private readonly SettingsUiIme ime = new();
        private Vector2? imeCandidateGuiPos;

        [HideFromIl2Cpp]
        private bool HandleImeKey(Event e)
        {
            if (e == null || e.type != EventType.KeyDown || !ime.SessionActive || editor.CapturingKey) return false;
            char ch = e.character;
            var decision = ime.HandleKey(MapImeKey(e.keyCode), ch, e.control, e.command, e.alt,
                ime.ReadComposition(), Time.realtimeSinceStartup);
            if (decision == SettingsUiImeDecision.PassThrough) return false;

            var targetEditor = editor.Active && !editor.CapturingKey ? editor : null;
            var targetSearch = targetEditor == null && search.Focused ? search : null;
            var profileInput = targetEditor == null && targetSearch == null && profileOpen && profileSession != null && profileSession.IsEditing
                ? profileSession.Input : null;
            if (decision == SettingsUiImeDecision.InsertChar && targetEditor == null && targetSearch == null && profileInput == null) return false;
            if (decision == SettingsUiImeDecision.InsertChar && profileInput != null) profileInput.Insert(ch);
            else SettingsUiIme.ApplyImeDecision(decision, ch, targetEditor, targetSearch);
            e.Use();
            return true;
        }

        [HideFromIl2Cpp]
        private void SyncImeSession()
        {
            bool profileEditing = profileOpen && profileSession != null && profileSession.IsEditing;
            if (profileEditing && search.Focused) search.Blur();
            bool textEditing = (editor.Active && !editor.CapturingKey &&
                               editor.Field != null && editor.Field.Kind != SettingsUiKind.KeyBinding) || profileEditing;
            bool searchFocus = search.Focused && !editor.Active && !profileEditing;
            bool want = open && (textEditing || searchFocus);
            if (want)
            {
                var page = SettingsUiEntry.Page ?? pendingPage;
                want = page != null && !page.WasCollected && PageActive(page) && Focused();
            }
            // 编辑器与搜索之间切换输入目标时由 SyncSession 内部丢弃旧目标跟踪，避免串入新框或误吞按键。
            if (ime.SyncSession(want, textEditing))
            {
                if (want) ime.SyncHardware(true);
                else { imeCandidateGuiPos = null; ime.SyncHardware(false); }
            }
            else if (!want && ime.HardwareActive)
            {
                ime.SyncHardware(false);
            }
        }

        [HideFromIl2Cpp]
        private void EndImeSession()
        {
            ime.SyncSession(false);
            imeCandidateGuiPos = null;
            ime.SyncHardware(false);
        }

        [HideFromIl2Cpp]
        private void ObserveImeFrame(bool keyDown)
        {
            if (!ime.SessionActive) return;
            ime.ObserveComposition(ime.ReadComposition(), Time.realtimeSinceStartup);
            if (!keyDown) ime.ClearPendingTransition();
            ime.SyncHardware(true);
        }

        [HideFromIl2Cpp]
        private void ApplyImeCandidatePosition()
        {
            if (imeCandidateGuiPos is Vector2 pos && ime.SessionActive && ime.Composition.Length > 0)
                ime.SetCandidatePosition(pos);
        }

        private static SettingsUiImeKey MapImeKey(KeyCode key)
        {
            switch (key)
            {
                case KeyCode.None: return SettingsUiImeKey.None;
                case KeyCode.Backspace: return SettingsUiImeKey.Backspace;
                case KeyCode.Delete: return SettingsUiImeKey.Delete;
                case KeyCode.LeftArrow: return SettingsUiImeKey.Left;
                case KeyCode.RightArrow: return SettingsUiImeKey.Right;
                case KeyCode.UpArrow: return SettingsUiImeKey.Up;
                case KeyCode.DownArrow: return SettingsUiImeKey.Down;
                case KeyCode.Home: return SettingsUiImeKey.Home;
                case KeyCode.End: return SettingsUiImeKey.End;
                case KeyCode.PageUp: return SettingsUiImeKey.PageUp;
                case KeyCode.PageDown: return SettingsUiImeKey.PageDown;
                case KeyCode.Return: return SettingsUiImeKey.Return;
                case KeyCode.KeypadEnter: return SettingsUiImeKey.KeypadEnter;
                case KeyCode.Escape: return SettingsUiImeKey.Escape;
                case KeyCode.Tab: return SettingsUiImeKey.Tab;
                case KeyCode.Space: return SettingsUiImeKey.Space;
                default:
                    int code = (int)key;
                    if ((code >= (int)KeyCode.Alpha0 && code <= (int)KeyCode.Alpha9) ||
                        (code >= (int)KeyCode.Keypad0 && code <= (int)KeyCode.Keypad9)) return SettingsUiImeKey.Digit;
                    return SettingsUiImeKey.Other;
            }
        }
    }
}
