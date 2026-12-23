using System;
using System.Collections.Generic;
using System.Text;

namespace CustomLobbyCode.Core
{
    /// <summary>One <c>Key = Value</c> pair of a <c>.cfg</c> file.</summary>
    public sealed class CfgEntry
    {
        public CfgEntry(string section, string key, string value, int lineNumber)
        {
            Section = section ?? string.Empty;
            Key = key ?? string.Empty;
            Value = value ?? string.Empty;
            LineNumber = lineNumber;
        }

        /// <summary>Section the key was written under; empty before the first header.</summary>
        public string Section { get; }

        public string Key { get; }

        /// <summary>The value as the user wrote it. Continuation lines are already joined.</summary>
        public string Value { get; }

        /// <summary>1-based line number of the key, for diagnostics.</summary>
        public int LineNumber { get; }

        public override string ToString() => "[" + Section + "] " + Key + " = " + Value;
    }

    /// <summary>
    /// Reader for the plugin's own <c>.cfg</c> file: a plain INI document.
    ///
    /// <para>Recognised syntax: <c>[Section]</c> headers, <c>Key = Value</c> pairs, <c>#</c> and <c>;</c> comment
    /// lines, blank lines, and <b>indented continuation lines</b>. A line that starts with a space or a tab
    /// continues the value of the key above it and is joined with the file's own line break, so a multi line
    /// template is written as real line breaks in the file — no <c>\n</c> escape sequence. The common leading
    /// indentation of the continuation lines is removed, which keeps the file readable without eating the text
    /// the user actually wanted.</para>
    ///
    /// <para>The parser never rewrites the file, never normalises the user's whitespace inside a value, and
    /// reports what it could not use instead of guessing.</para>
    /// </summary>
    public sealed class CfgDocument
    {
        private readonly List<CfgEntry> _entries = new List<CfgEntry>();
        private readonly List<string> _sections = new List<string>();
        private readonly List<string> _errors = new List<string>();

        private CfgDocument(string newLine)
        {
            NewLine = string.IsNullOrEmpty(newLine) ? Environment.NewLine : newLine;
        }

        /// <summary>The line break style found in the file (CRLF or LF), used when joining continuation lines.</summary>
        public string NewLine { get; }
        /// <summary>
        /// Section names declared in the file, in order of first appearance. Used to tell "the user wrote a section and
        /// deliberately left it empty" apart from "the file says nothing at all".
        /// </summary>
        public IReadOnlyList<string> Sections => _sections;

        /// <summary>True when the file declares this section header (ASCII case insensitive).</summary>
        public bool HasSection(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            for (int i = 0; i < _sections.Count; i++)
            {
                if (string.Equals(_sections[i], name.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }


        public IReadOnlyList<CfgEntry> Entries => _entries;

        /// <summary>Human readable problems. A document with errors is still usable: the valid keys are kept.</summary>
        public IReadOnlyList<string> Errors => _errors;

        public static CfgDocument Parse(string text)
        {
            string source = text ?? string.Empty;
            var document = new CfgDocument(DetectNewLine(source));

            string[] lines = source.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            string section = string.Empty;
            CfgEntry pending = null;          // the key that indented lines may continue
            var continuation = new List<string>();
            int pendingLine = 0;
            string pendingKey = null;

            void Flush()
            {
                if (pendingKey == null) return;
                string head = pending?.Value ?? string.Empty;
                string joined = JoinValue(head, continuation, document.NewLine);
                document._entries.Add(new CfgEntry(section, pendingKey, joined, pendingLine));
                pendingKey = null;
                pending = null;
                continuation.Clear();
            }

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                int number = i + 1;

                if (line.Length == 0)
                {
                    // A blank line only belongs to the value when the value continues after it.
                    if (pendingKey != null && NextLineContinues(lines, i + 1)) continuation.Add(string.Empty);
                    else Flush();
                    continue;
                }

                char first = line[0];
                if (first == ' ' || first == '\t')
                {
                    if (pendingKey == null)
                    {
                        document._errors.Add("line " + number + ": indented text without a key above it is ignored");
                        continue;
                    }
                    continuation.Add(line);
                    continue;
                }

                Flush();

                if (first == '#' || first == ';') continue;

                if (first == '[')
                {
                    int close = line.IndexOf(']');
                    if (close < 0)
                    {
                        document._errors.Add("line " + number + ": section header is not closed with ']'");
                        continue;
                    }
                    section = line.Substring(1, close - 1).Trim();
                    if (section.Length > 0 && !document.HasSection(section)) document._sections.Add(section);
                    continue;
                }

                int equals = line.IndexOf('=');
                if (equals <= 0)
                {
                    document._errors.Add("line " + number + ": expected 'Key = Value'");
                    continue;
                }

                string key = line.Substring(0, equals).Trim();
                string value = line.Substring(equals + 1).Trim(' ', '\t');
                if (key.Length == 0)
                {
                    document._errors.Add("line " + number + ": the key before '=' is empty");
                    continue;
                }

                pendingKey = key;
                pendingLine = number;
                pending = new CfgEntry(section, key, value, number);
            }

            Flush();
            return document;
        }

        /// <summary>Case insensitive lookup of the last occurrence, so a later edit wins over an earlier one.</summary>
        public bool TryGet(string key, out CfgEntry entry)
        {
            entry = null;
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (!string.Equals(_entries[i].Key, key, StringComparison.OrdinalIgnoreCase)) continue;
                entry = _entries[i];
                return true;
            }
            return false;
        }

        private static bool NextLineContinues(string[] lines, int index)
        {
            for (int i = index; i < lines.Length; i++)
            {
                if (lines[i].Length == 0) continue;
                return lines[i][0] == ' ' || lines[i][0] == '\t';
            }
            return false;
        }

        private static string JoinValue(string head, List<string> continuation, string newLine)
        {
            if (continuation.Count == 0) return head;

            // Exactly one level of indentation is formatting: the level the first non-blank continuation line uses.
            // Anything deeper is spacing the user wants copied, so it survives the round trip.
            string indent = FirstIndent(continuation);
            var sb = new StringBuilder(head);
            for (int i = 0; i < continuation.Count; i++)
            {
                string line = continuation[i];
                string body;
                if (line.Trim(' ', '\t').Length == 0) body = string.Empty;
                else if (indent.Length > 0 && line.StartsWith(indent, StringComparison.Ordinal)) body = line.Substring(indent.Length);
                else body = line.TrimStart(' ', '\t');

                // Unconditional: a template whose first line is empty keeps that leading line break.
                sb.Append(newLine);
                sb.Append(body);
            }

            // Indented blank lines at the very end are formatting, not content.
            while (sb.Length > 0 && (sb[sb.Length - 1] == '\n' || sb[sb.Length - 1] == '\r')) sb.Length--;
            return sb.ToString();
        }

        /// <summary>Indentation of the first continuation line that carries text.</summary>
        private static string FirstIndent(List<string> lines)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];
                if (line.Trim(' ', '\t').Length == 0) continue;
                int width = 0;
                while (width < line.Length && (line[width] == ' ' || line[width] == '\t')) width++;
                return line.Substring(0, width);
            }
            return string.Empty;
        }

        private static string DetectNewLine(string text)
        {
            if (text == null) return Environment.NewLine;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] != '\n') continue;
                return i > 0 && text[i - 1] == '\r' ? "\r\n" : "\n";
            }
            return text.IndexOf('\r') >= 0 ? "\r\n" : Environment.NewLine;
        }
    }
}
