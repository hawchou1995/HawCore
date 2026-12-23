using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CustomLobbyCode.Core
{
    /// <summary>What the one-time configuration upgrade did.</summary>
    public enum ConfigUpgradeStatus
    {
        /// <summary>The file already carries everything this build reads; nothing was written.</summary>
        NotNeeded = 0,
        /// <summary>Missing keys were appended. Existing lines may also have received original-text comments.</summary>
        Appended = 1,
        /// <summary>The file is not valid UTF-8 (an ANSI/GBK or UTF-16 save), so it was left untouched.</summary>
        SkippedUnreadable = 2,
        /// <summary>The file already has unusable lines, so nothing was appended to it.</summary>
        SkippedMalformed = 3,
        /// <summary>Another process (an editor, a second game instance) holds the file, so nothing was written.</summary>
        SkippedLocked = 4,
        /// <summary>Any other failure. The file is expected to be untouched.</summary>
        Failed = 5,
        /// <summary>Only original-text comments were inserted next to existing keys.</summary>
        Annotated = 6,
    }

    public sealed class ConfigUpgradeResult
    {
        public ConfigUpgradeResult(ConfigUpgradeStatus status, string detail, IReadOnlyList<string> addedKeys)
        {
            Status = status;
            Detail = detail ?? string.Empty;
            AddedKeys = addedKeys ?? Array.Empty<string>();
        }

        public ConfigUpgradeStatus Status { get; }

        /// <summary>Diagnostic text. Never contains a configured value, only counts and reasons.</summary>
        public string Detail { get; }

        /// <summary>Keys that this call added, in file order. Empty when nothing was written.</summary>
        public IReadOnlyList<string> AddedKeys { get; }
    }

    /// <summary>
    /// One time upgrade of a configuration file an earlier version wrote.
    ///
    /// <para>0.2.0 created <c>HawChow.CustomLobbyCode.cfg</c> with only <c>[Template]</c> and <c>[Options]</c>. 0.3.0
    /// added the <c>[Menu]</c> section, but only to files it created itself, so on an upgraded install the native
    /// button texts could not be configured at all — the keys were simply not in the file. This class appends what is
    /// missing.</para>
    ///
    /// <para>Existing lines retain their bytes and order. Missing keys are appended and original-text comments are
    /// inserted beside existing menu keys. Unreadable, malformed or locked files are left unchanged.</para>
    /// </summary>
    public static class ConfigUpgrade
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly UTF8Encoding WritingUtf8 = new UTF8Encoding(false);

        private const string EnableKey = "EnableMenuText";
        private const int Utf8BomLength = 3;

        /// <summary>Adds missing menu keys and original-text comments to an existing UTF-8 configuration.</summary>
        public static ConfigUpgradeResult EnsureMenuSection(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return new ConfigUpgradeResult(ConfigUpgradeStatus.Failed, "no configuration path", null);
            }

            if (!File.Exists(path))
            {
                // A file that does not exist yet is created by EnsureCreated with the section already in it.
                return new ConfigUpgradeResult(ConfigUpgradeStatus.NotNeeded, "the file does not exist, a new file carries the section", null);
            }

            byte[] bytes;
            try { bytes = ReadAllBytesShared(path); }
            catch (IOException ex)
            {
                return new ConfigUpgradeResult(ConfigUpgradeStatus.SkippedLocked, "the file is held by another process (" + ex.GetType().Name + ")", null);
            }
            catch (Exception ex)
            {
                return new ConfigUpgradeResult(ConfigUpgradeStatus.Failed, "the file could not be read (" + ex.GetType().Name + ")", null);
            }

            if (!TryDecode(bytes, out string text, out string decodeReason))
            {
                return new ConfigUpgradeResult(ConfigUpgradeStatus.SkippedUnreadable, decodeReason, null);
            }

            ConfigUpgradeResult precheck = Inspect(text);
            return NeedsWrite(precheck) ? UpgradeUnderLock(path) : precheck;
        }

        private static bool NeedsWrite(ConfigUpgradeResult result)
            => result.Status == ConfigUpgradeStatus.Appended || result.Status == ConfigUpgradeStatus.Annotated;

        /// <summary>Denies in-place writers while preparing an atomic replacement on the same volume.</summary>
        private static ConfigUpgradeResult UpgradeUnderLock(string path)
        {
            FileStream stream;
            try
            {
                stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
            }
            catch (IOException ex)
            {
                return new ConfigUpgradeResult(ConfigUpgradeStatus.SkippedLocked,
                    "the file is held by another process (" + ex.GetType().Name + ")", null);
            }
            catch (UnauthorizedAccessException ex)
            {
                return new ConfigUpgradeResult(ConfigUpgradeStatus.Failed,
                    "the file is read only or not writable (" + ex.GetType().Name + ")", null);
            }
            catch (Exception ex)
            {
                return new ConfigUpgradeResult(ConfigUpgradeStatus.Failed,
                    "the file could not be opened for upgrade (" + ex.GetType().Name + ")", null);
            }

            using (stream)
            {
                byte[] original;
                string text;
                try
                {
                    original = ReadAll(stream);
                    if (!TryDecode(original, out text, out string decodeReason))
                    {
                        return new ConfigUpgradeResult(ConfigUpgradeStatus.SkippedUnreadable, decodeReason, null);
                    }
                }
                catch (Exception ex)
                {
                    return new ConfigUpgradeResult(ConfigUpgradeStatus.Failed,
                        "the file could not be read back (" + ex.GetType().Name + ")", null);
                }

                ConfigUpgradeResult check = Inspect(text, out string updated);
                if (!NeedsWrite(check)) return check;

                string staged = path + ".menu-" + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    int bom = BomLength(original);
                    byte[] payload = WritingUtf8.GetBytes(updated);
                    using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        output.Write(original, 0, bom);
                        output.Write(payload, 0, payload.Length);
                        output.Flush(true);
                    }

                    // An editor may save via a rename. Verify the path still names the snapshot just before replacing it.
                    if (!original.AsSpan().SequenceEqual(ReadAllBytesShared(path)))
                        return new ConfigUpgradeResult(ConfigUpgradeStatus.SkippedLocked, "the file changed during the upgrade", null);
                    File.Replace(staged, path, null);
                    return check;
                }
                catch (Exception ex)
                {
                    return new ConfigUpgradeResult(ConfigUpgradeStatus.Failed,
                        "could not replace the configuration (" + ex.GetType().Name + ")", null);
                }
                finally
                {
                    try { File.Delete(staged); }
                    catch (Exception) { }
                }
            }
        }

        internal static ConfigUpgradeResult Inspect(string text) => Inspect(text, out _);

        private static ConfigUpgradeResult Inspect(string text, out string updated)
        {
            string body = text ?? string.Empty;
            updated = body;
            CfgDocument document = CfgDocument.Parse(body);
            try
            {
                LobbyCodeSettingsStore.ParseSettings(body, out _);
            }
            catch (Exception ex)
            {
                return new ConfigUpgradeResult(ConfigUpgradeStatus.SkippedMalformed,
                    "the configuration reader rejects this file (" + ex.GetType().Name + ")", null);
            }

            List<string> missing = MissingMenuKeys(document);
            string annotated = InsertOriginalComments(body, document);
            if (missing.Count != 0)
            {
                updated = annotated + BuildMenuBlock(document, missing, annotated);
                return new ConfigUpgradeResult(ConfigUpgradeStatus.Appended, "added " + missing.Count + " key(s) and original-text comments", missing);
            }
            if (annotated != body)
            {
                updated = annotated;
                return new ConfigUpgradeResult(ConfigUpgradeStatus.Annotated, "added original-text comments", null);
            }
            return new ConfigUpgradeResult(ConfigUpgradeStatus.NotNeeded, "all menu keys and original-text comments are present", null);
        }

        private static string InsertOriginalComments(string text, CfgDocument document)
        {
            var comments = new Dictionary<int, string>();
            foreach (CfgEntry entry in document.Entries)
            {
                if (MenuTextSettings.TrySplitState(entry.Key, out string stateSlotKey, out MenuTextChannel stateChannel,
                        out string stateName))
                {
                    MenuTextSlot stateSlot = MenuTextCatalog.Find(stateSlotKey);
                    MenuTextState state = stateSlot?.FindState(stateName);
                    if (state != null) comments.Add(entry.LineNumber, stateSlot.OriginalStateComment(state, stateChannel));
                    continue;
                }

                if (!MenuTextSettings.TrySplitChannel(entry.Key, out string key, out MenuTextChannel channel)) continue;
                MenuTextSlot slot = MenuTextCatalog.Find(key);
                if (slot != null) comments.Add(entry.LineNumber, slot.OriginalComment(channel));
            }
            if (comments.Count == 0) return text;

            var lineEnds = new[] { '\r', '\n' };
            var output = new StringBuilder(text.Length);
            string previous = null;
            int start = 0;
            for (int number = 1; start < text.Length; number++)
            {
                int end = text.IndexOfAny(lineEnds, start);
                int next = end < 0 ? text.Length : end + 1;
                if (end < 0) end = next;
                else if (text[end] == '\r' && next < text.Length && text[next] == '\n') next++;
                if (comments.TryGetValue(number, out string comment) && previous != comment)
                    output.Append(comment).Append(end == next ? document.NewLine : text.Substring(end, next - end));
                output.Append(text, start, next - start);
                previous = text.Substring(start, end - start);
                start = next;
            }
            return output.ToString();
        }

        /// <summary>
        /// Every key of the section that the file does not carry yet. A key written anywhere in the file counts:
        /// appending it again with an empty value would shadow the user's own value, because the reader keeps the
        /// last occurrence.
        /// </summary>
        internal static List<string> MissingMenuKeys(CfgDocument document)
        {
            var missing = new List<string>();
            if (document == null) return missing;

            if (!document.TryGet(EnableKey, out _)) missing.Add(EnableKey);

            IReadOnlyList<MenuTextSlot> slots = MenuTextCatalog.All;
            for (int i = 0; i < slots.Count; i++)
            {
                MenuTextSlot slot = slots[i];
                string label = slot.Key + MenuTextCatalog.LabelSuffix;
                if (!document.TryGet(label, out _)) missing.Add(label);
                string hint = slot.Key + MenuTextCatalog.HintSuffix;
                if (!document.TryGet(hint, out _)) missing.Add(hint);
                // A state is a caption state: the hold hint or tooltip of the same button does not change with it,
                // so only the Label channel is generated. A Hint state line that a player writes himself still parses.
                for (int s = 0; s < slot.States.Count; s++)
                {
                    string stateLabel = slot.StateKey(slot.States[s], MenuTextChannel.Label);
                    if (!document.TryGet(stateLabel, out _)) missing.Add(stateLabel);
                }
            }
            return missing;
        }

        /// <summary>
        /// The block to append. The appended keys always land inside a <c>[Menu]</c> header whenever the file's last
        /// section is not already <c>[Menu]</c> — otherwise they would parse as part of whichever section happens to be
        /// last — and no byte that is already in the file is touched. Line breaks follow the file's own style.
        /// </summary>
        internal static string BuildMenuBlock(CfgDocument document, IReadOnlyList<string> missing, string existingText)
        {
            string newLine = document?.NewLine ?? "\r\n";
            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; missing != null && i < missing.Count; i++) wanted.Add(missing[i]);

            var sb = new StringBuilder();
            // The last line of the file may be unterminated; the block always starts on a line of its own.
            if (!string.IsNullOrEmpty(existingText) && !existingText.EndsWith("\n", StringComparison.Ordinal))
            {
                sb.Append(newLine);
            }

            bool lastSectionIsMenu = string.Equals(LastSectionName(existingText), LobbyCodeSettingsStore.SectionMenu,
                StringComparison.OrdinalIgnoreCase);
            bool sectionExists = document != null && document.HasSection(LobbyCodeSettingsStore.SectionMenu);

            if (lastSectionIsMenu)
            {
                sb.Append(newLine);
                sb.Append("# 以下键是本次启动补齐的：[Menu] 里缺的条目（原有内容、已设值与顺序一律不动）。").Append(newLine);
            }
            else if (sectionExists)
            {
                sb.Append("# 以后是本次启动补齐的 [Menu] 条目：文件里那一节后面还有别的节，这里重开 [Menu]，")
                  .Append("保证这些键属于该节；原有内容、已设值与顺序一律不动。").Append(newLine);
            }

            LobbyCodeSettingsStore.AppendMenuSection(sb, new MenuTextSettings(), newLine, key => wanted.Contains(key), !lastSectionIsMenu);
            return sb.ToString();
        }

        /// <summary>
        /// Name of the last section header in the text: the section a line appended at the very end would belong to.
        /// Empty when the file declares no section at all.
        /// </summary>
        internal static string LastSectionName(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                string line = lines[i];
                if (line.Length == 0 || line[0] != '[') continue;
                int close = line.IndexOf(']');
                if (close < 0) return string.Empty;
                return line.Substring(1, close - 1).Trim();
            }
            return string.Empty;
        }

        internal static bool TryDecode(byte[] bytes, out string text, out string reason)
        {
            text = null;
            reason = string.Empty;
            if (bytes == null)
            {
                reason = "the file could not be read";
                return false;
            }

            // UTF-16 would be corrupted by appending ASCII/UTF-8 bytes, and this plugin only ever writes UTF-8.
            if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
            {
                reason = "the file is UTF-16, so the UTF-8 menu upgrade was skipped";
                return false;
            }

            int start = BomLength(bytes);
            try
            {
                // Strict: a GBK/ANSI save must be reported, not silently replaced by U+FFFD and then extended.
                text = StrictUtf8.GetString(bytes, start, bytes.Length - start);
                return true;
            }
            catch (DecoderFallbackException)
            {
                reason = "the file is not valid UTF-8 (an ANSI/GBK save), so it was left untouched";
                return false;
            }
        }

        private static int BomLength(byte[] bytes)
            => bytes.Length >= Utf8BomLength && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? Utf8BomLength : 0;

        private static byte[] ReadAllBytesShared(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                return ReadAll(stream);
            }
        }

        private static byte[] ReadAll(FileStream stream)
        {
            long length = stream.Length;
            stream.Seek(0, SeekOrigin.Begin);
            if (length == 0) return Array.Empty<byte>();
            if (length > int.MaxValue) throw new InvalidDataException("the file is larger than 2 GB");
            var buffer = new byte[(int)length];
            int read = 0;
            while (read < buffer.Length)
            {
                int chunk = stream.Read(buffer, read, buffer.Length - read);
                if (chunk <= 0) break;
                read += chunk;
            }
            if (read == buffer.Length) return buffer;
            var trimmed = new byte[read];
            Array.Copy(buffer, trimmed, read);
            return trimmed;
        }
    }
}
