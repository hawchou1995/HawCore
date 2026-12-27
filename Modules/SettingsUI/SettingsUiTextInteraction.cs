using System;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;

namespace HawCore.SettingsUI;

public sealed partial class SettingsUiBehaviour
{
    private enum TextTarget { None, Editor, Profile, Search }
    private TextTarget dragTextTarget, lastTextTarget;
    private Rect dragTextRect;
    private bool dragTextMultiline;
    private int dragTextAnchor;
    private Vector2 dragStart, lastTextClick;
    private float lastTextClickTime = -10f, caretBlinkStart, profileTextOffset, searchTextOffset;
    [HideFromIl2Cpp] private void ResetTextDrag() { dragTextTarget = TextTarget.None; }
    [HideFromIl2Cpp] private void ResetCaretBlink() { caretBlinkStart = Time.realtimeSinceStartup; }
    [HideFromIl2Cpp] private bool CaretVisible() => (Time.realtimeSinceStartup - caretBlinkStart) % 1f < 0.55f;
    [HideFromIl2Cpp] private float MeasureSmall(string text) => styleSmall.CalcSize(new GUIContent(text)).x;
    [HideFromIl2Cpp] private int TextHit(TextTarget kind, Rect rect, Vector2 mouse, bool multiline)
    {
        try
        {
            if (kind == TextTarget.Editor) return SettingsTextSelection.Hit(editor.Buffer, mouse.x - rect.x + editor.HorizontalOffset(), MeasureEditorText);
            if (kind == TextTarget.Search) return SettingsTextSelection.Hit(search.Query, mouse.x - rect.x + searchTextOffset, MeasureSmall);
            var input = profileSession?.Input;
            if (input == null) return 0;
            if (!multiline) return SettingsTextSelection.Hit(input.Buffer, mouse.x - rect.x + profileTextOffset, MeasureSmall);
            return SettingsTextSelection.Boundary(input.Buffer, styleSmallWrap.GetCursorStringIndex(rect, new GUIContent(input.Buffer), mouse));
        }
        catch (Exception) { return 0; }
    }
    [HideFromIl2Cpp] private void SelectText(TextTarget target, int anchor, int cursor)
    {
        if (target == TextTarget.Editor) editor.SelectRange(anchor, cursor);
        else if (target == TextTarget.Search) search.SelectRange(anchor, cursor);
        else if (target == TextTarget.Profile) profileSession?.Input.SelectRange(anchor, cursor);
    }
    [HideFromIl2Cpp] private void BeginTextDrag(TextTarget target, Rect input, Vector2 mouse, bool multiline = false)
    {
        ResetCaretBlink();
        float now = Time.realtimeSinceStartup;
        bool doubleClick = target == lastTextTarget && now - lastTextClickTime <= 0.35f && (lastTextClick - mouse).sqrMagnitude <= 64f;
        lastTextTarget = target; lastTextClickTime = now; lastTextClick = mouse;
        if (doubleClick)
        {
            if (target == TextTarget.Editor) editor.SelectAll();
            else if (target == TextTarget.Search) search.SelectAll();
            else profileSession?.Input.SelectAll();
            ResetTextDrag(); return;
        }
        dragTextTarget = target; dragTextRect = input; dragTextMultiline = multiline; dragStart = mouse;
        dragTextAnchor = TextHit(target, input, mouse, multiline);
        SelectText(target, dragTextAnchor, dragTextAnchor);
    }
    [HideFromIl2Cpp] private void DriveTextDrag(Vector2 mouse)
    {
        if (dragTextTarget == TextTarget.None || (mouse - dragStart).sqrMagnitude < 1f) return;
        if ((dragTextTarget == TextTarget.Editor && !editor.Active) || (dragTextTarget == TextTarget.Search && !search.Focused) || (dragTextTarget == TextTarget.Profile && !ProfileEditing)) { ResetTextDrag(); return; }
        SelectText(dragTextTarget, dragTextAnchor, TextHit(dragTextTarget, dragTextRect, mouse, dragTextMultiline)); ResetCaretBlink();
    }
    [HideFromIl2Cpp] private bool TextShortcut(Event e, Action selectAll, Func<string> selected, Action remove)
    {
        if (!e.control && !e.command) return false;
        if (e.keyCode == KeyCode.A) { selectAll(); ResetCaretBlink(); e.Use(); return true; }
        if (e.keyCode != KeyCode.C && e.keyCode != KeyCode.X) return false;
        string text = selected();
        if (text.Length > 0) { try { GUIUtility.systemCopyBuffer = text; if (e.keyCode == KeyCode.X) remove(); } catch (Exception) { } }
        ResetCaretBlink(); e.Use(); return true;
    }
    [HideFromIl2Cpp] private void DrawSelection(string text, int start, int end, float offset, float width, float height, Func<string,float> measure, Color accent)
    {
        if (start == end) return;
        float left = Mathf.Clamp(measure(text.Substring(0, start)) - offset, 0f, width);
        float right = Mathf.Clamp(measure(text.Substring(0, end)) - offset, 0f, width);
        if (right > left) Fill(new Rect(left, 5f, right-left, Math.Max(1f,height-10f)), new Color(accent.r,accent.g,accent.b,0.28f));
    }
    [HideFromIl2Cpp] private void DrawProfileText(Rect rect, bool multiline, Color ink, Color accent)
    {
        var state = profileSession?.Input; if (state == null) return;
        string text = state.Buffer;
        if (!multiline)
        {
            float caret = MeasureSmall(text.Substring(0,state.Cursor));
            profileTextOffset = Mathf.Max(0,caret-Math.Max(1,rect.width-4));
            GUI.BeginGroup(rect);
            try
            {
                DrawSelection(text,state.SelectionStart,state.SelectionEnd,profileTextOffset,rect.width,rect.height,MeasureSmall,accent);
                Text(new Rect(-profileTextOffset,0,Math.Max(rect.width,MeasureSmall(text)+4),rect.height),text,styleSmall,ink);
                if (CaretVisible()) Fill(new Rect(Mathf.Clamp(caret-profileTextOffset,0,Math.Max(0,rect.width-2)),5,2,Math.Max(1,rect.height-10)),accent);
            } finally { GUI.EndGroup(); }
            return;
        }
        profileTextOffset = 0;
        // Use Unity's own wrapped text layout so drag and visible selection agree for JSON lines.
        try
        {
            var content = new GUIContent(text);
            var a = styleSmallWrap.GetCursorPixelPosition(rect,content,state.SelectionStart);
            var b = styleSmallWrap.GetCursorPixelPosition(rect,content,state.SelectionEnd);
            float line = Math.Max(10,styleSmallWrap.lineHeight);
            var selection = new Color(accent.r,accent.g,accent.b,0.28f);
            if (state.HasSelection)
            {
                if (Math.Abs(a.y-b.y)<line*0.5f) Fill(new Rect(a.x,a.y,Math.Max(0,b.x-a.x),line),selection);
                else { Fill(new Rect(a.x,a.y,Math.Max(0,rect.xMax-a.x),line),selection); if(b.y>a.y+line) Fill(new Rect(rect.x,a.y+line,rect.width,b.y-a.y-line),selection); Fill(new Rect(rect.x,b.y,Math.Max(0,b.x-rect.x),line),selection); }
            }
            Text(rect,text,styleSmallWrap,ink);
            if (CaretVisible()) { var caret=styleSmallWrap.GetCursorPixelPosition(rect,content,state.Cursor); Fill(new Rect(caret.x,caret.y,2,line),accent); }
        } catch (Exception) { Text(rect,text,styleSmallWrap,ink); }
    }
}
