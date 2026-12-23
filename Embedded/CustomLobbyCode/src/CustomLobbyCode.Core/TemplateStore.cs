using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CustomLobbyCode.Core
{
    /// <summary>
    /// This plugin's own configuration. Nothing else is consulted: the plugin never reads, writes, patches or
    /// calls another mod, so installing this one mod is enough to customise the copied lobby code.
    /// </summary>
    public sealed class LobbyCodeSettings
    {
        /// <summary>Default template. Written into a fresh <c>.cfg</c> as one single line.</summary>
        public const string DefaultTemplate = "LF%OpenSlots% %Rundown% %Level% \"%ExpeditionName%\": `%LobbyID%`";

        public string Template { get; set; } = DefaultTemplate;

        /// <summary>When false, %Rundown% is only replaced by the loaded block name.</summary>
        public bool ResolveRundownToken { get; set; } = true;

        /// <summary>How long the on-disk package index is reused before it is rebuilt.</summary>
        public double RundownIndexCacheSeconds { get; set; } = 60;

        public bool LogCopyResult { get; set; } = true;

        /// <summary>The <c>[Menu]</c> section: native menu button texts. Empty by default (vanilla menus).</summary>
        public MenuTextSettings MenuText { get; set; } = new MenuTextSettings();
    }

    public enum TemplateStatus
    {
        /// <summary>Read from disk and parsed.</summary>
        Ok = 0,
        /// <summary>The file does not exist; defaults (or the last good value) are used.</summary>
        Missing = 1,
        /// <summary>The file exists but could not be parsed; the last good value is used.</summary>
        Malformed = 2,
        /// <summary>The file could not be read; the last good value is used.</summary>
        Unreadable = 3,
    }

    public sealed class LobbyCodeResolution
    {
        public LobbyCodeResolution(LobbyCodeSettings settings, string template, TemplateStatus status, string detail, string sourceKey)
        {
            Settings = settings ?? new LobbyCodeSettings();
            Template = template ?? string.Empty;
            Status = status;
            Detail = detail ?? string.Empty;
            SourceKey = sourceKey ?? string.Empty;
        }

        public LobbyCodeSettings Settings { get; }
        public string Template { get; }
        public TemplateStatus Status { get; }

        /// <summary>Diagnostic text. Never contains the template itself.</summary>
        public string Detail { get; }

        /// <summary>Identity of the template source ("cfg:&lt;path&gt;" or "default") so callers can log safely.</summary>
        public string SourceKey { get; }

        public bool IsOwnConfig => SourceKey.StartsWith("cfg:", StringComparison.Ordinal);
    }

    /// <summary>
    /// Hot-reloading reader for the plugin's own <c>.cfg</c> file.
    ///
    /// Every read re-opens the file, so an in-place save and an atomic replace (even one that keeps the same size
    /// and timestamp) are both picked up on the next copy. A half-written or missing file keeps the last value
    /// that parsed successfully.
    /// </summary>
    public sealed class LobbyCodeSettingsStore
    {
        public const string SectionTemplate = "Template";
        public const string SectionOptions = "Options";

        /// <summary>Native menu button texts. Section names stay English; only the help text is Chinese.</summary>
        public const string SectionMenu = "Menu";

        private readonly string _configPath;
        private readonly object _gate = new object();
        private LobbyCodeSettings _lastGoodSettings;
        private TemplateStatus _lastStatus = TemplateStatus.Missing;
        private string _lastCreateError;

        public LobbyCodeSettingsStore(string configPath)
        {
            _configPath = configPath ?? throw new ArgumentNullException(nameof(configPath));
        }

        public string ConfigPath => _configPath;

        public TemplateStatus LastStatus { get { lock (_gate) return _lastStatus; } }

        /// <summary>
        /// Why the last <see cref="EnsureCreated"/> failed to write the file, or null when it did not fail.
        /// "The file already exists" is not an error and leaves this null.
        /// </summary>
        public string LastCreateError { get { lock (_gate) return _lastCreateError; } }

        /// <summary>
        /// Creates the config file with defaults when it does not exist. Never overwrites.
        /// When only a legacy <c>.json</c> config of an earlier version exists, its template is imported first so
        /// the user's own format survives the switch to <c>.cfg</c>.
        /// </summary>
        public bool EnsureCreated()
        {
            lock (_gate) _lastCreateError = null;
            try
            {
                if (File.Exists(_configPath)) return false;
                string directory = Path.GetDirectoryName(_configPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                LobbyCodeSettings settings = ImportLegacySettings() ?? new LobbyCodeSettings();
                WriteAtomic(_configPath, BuildDefaultDocument(settings), overwrite: false);
                return true;
            }
            catch (IOException) when (File.Exists(_configPath)) { return false; }
            catch (Exception ex)
            {
                // Distinguish "the file already exists" (normal) from "it could not be written" (a real fault the
                // caller reports instead of silently running on the built-in default for the whole session).
                lock (_gate) _lastCreateError = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Appends missing menu keys and inserts original-text comments while retaining existing lines and encoding.
        /// </summary>
        public ConfigUpgradeResult EnsureMenuSection() => ConfigUpgrade.EnsureMenuSection(_configPath);

        public LobbyCodeResolution Resolve()
        {
            lock (_gate)
            {
                LobbyCodeSettings settings = ReadSettings(out TemplateStatus status, out string detail);
                string template = settings.Template ?? string.Empty;

                // An empty template is a documented switch, not a broken file: the press is handed back to the game
                // and the real lobby code is copied. Everything else is reported through Status and Detail.
                string sourceKey = template.Length == 0 ? "default" : "cfg:" + _configPath;
                if (template.Length == 0 && status == TemplateStatus.Ok)
                {
                    detail = detail + "; Template is empty, the game's own lobby code is copied";
                }

                _lastStatus = status;
                return new LobbyCodeResolution(settings, template, status, detail, sourceKey);
            }
        }

        private LobbyCodeSettings ReadSettings(out TemplateStatus status, out string detail)
        {
            status = TemplateStatus.Missing;
            detail = "config file missing";
            if (!File.Exists(_configPath))
            {
                _lastGoodSettings ??= new LobbyCodeSettings();
                return _lastGoodSettings;
            }

            string text;
            try
            {
                // Strict decoding: a file saved as GBK/ANSI must be reported, not silently turned into U+FFFD.
                if (!ConfigUpgrade.TryDecode(File.ReadAllBytes(_configPath), out text, out string reason))
                    throw new InvalidDataException(reason);
            }
            catch (Exception ex)
            {
                status = TemplateStatus.Unreadable;
                detail = "config unreadable: " + ex.GetType().Name;
                _lastGoodSettings ??= new LobbyCodeSettings();
                return _lastGoodSettings;
            }

            try
            {
                LobbyCodeSettings parsed = ParseSettings(text, out string warnings);
                _lastGoodSettings = parsed;
                status = TemplateStatus.Ok;
                detail = warnings.Length == 0 ? "config loaded" : "config loaded; " + warnings;
                return parsed;
            }
            catch (Exception ex)
            {
                status = TemplateStatus.Malformed;
                detail = "config malformed (" + ex.GetType().Name + ": " + ex.Message + "), keeping last good settings";
                _lastGoodSettings ??= new LobbyCodeSettings();
                return _lastGoodSettings;
            }
        }

        /// <summary>
        /// Parses a <c>.cfg</c> document. Unknown keys and unknown sections are ignored on purpose (the user's
        /// file is never rewritten), and a value that cannot be used is reported instead of silently replaced.
        /// </summary>
        internal static LobbyCodeSettings ParseSettings(string text, out string warnings)
        {
            CfgDocument document = CfgDocument.Parse(text);
            var settings = new LobbyCodeSettings();
            var notes = new List<string>();

            for (int i = 0; i < document.Errors.Count; i++) notes.Add(document.Errors[i]);

            // [Menu] is read first: a file that only customises the menu buttons is a documented shape, and the
            // Template decision below needs to know whether any menu value is really there.
            MenuTextSettings menu = MenuTextSettings.Parse(document, notes);

            if (!document.TryGet("Template", out CfgEntry template))
            {
                // No Template key at all. That is accepted when the file clearly says something about the menu: either
                // an explicit [Menu] section (even one that was deliberately emptied, or that only carries the switch)
                // or menu keys written somewhere else in the file. Such a file is a valid "menu only" configuration and
                // keeps the built-in copy template — an explicit empty [Menu] is exactly how a user clears every
                // override, so it must not be mistaken for a broken file.
                // Everything else — a zero byte file, comments only, a half written file, a broken line — stays an
                // error, so the last good settings are kept instead of silently reverting to the built-in default.
                bool explicitMenu = document.HasSection(SectionMenu) || document.TryGet("EnableMenuText", out _);
                if (document.Errors.Count == 0 && (explicitMenu || !menu.IsEmpty))
                {
                    settings.Template = LobbyCodeSettings.DefaultTemplate;
                    notes.Add(explicitMenu
                        ? "没有 Template 键：文件声明了 [" + SectionMenu + "]，复制模板沿用内置默认值"
                        : "没有 Template 键：这是只改菜单的配置，复制模板沿用内置默认值");
                }
                else
                {
                    throw new InvalidDataException("no usable Template key ("
                        + (document.Errors.Count > 0 ? document.Errors[0] : document.Entries.Count + " keys, none named Template")
                        + ")");
                }
            }
            else
            {
                settings.Template = template.Value;

                // A usable Template next to broken lines means content may be missing (an unindented '#' line ends the
                // value, a stray indented block is dropped). Report it as malformed instead of copying a truncated text.
                if (document.Errors.Count > 0)
                {
                    throw new InvalidDataException("Template is present but the file has errors (" + document.Errors[0] + ")");
                }
            }

            if (document.TryGet("ResolveRundownToken", out CfgEntry resolve))
            {
                settings.ResolveRundownToken = ParseBool(resolve, settings.ResolveRundownToken, notes);
            }

            if (document.TryGet("LogCopyResult", out CfgEntry log))
            {
                settings.LogCopyResult = ParseBool(log, settings.LogCopyResult, notes);
            }

            if (document.TryGet("RundownIndexCacheSeconds", out CfgEntry cache))
            {
                // Infinity / NaN / 1e400 parse successfully but would throw later on TimeSpan.FromSeconds.
                if (double.TryParse(cache.Value.Trim(), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out double seconds)
                    && seconds > 0
                    && !double.IsNaN(seconds)
                    && !double.IsInfinity(seconds)
                    && seconds <= TimeSpan.MaxValue.TotalSeconds)
                {
                    settings.RundownIndexCacheSeconds = seconds;
                }
                else
                {
                    notes.Add("line " + cache.LineNumber + ": RundownIndexCacheSeconds is not a usable positive number, keeping "
                              + settings.RundownIndexCacheSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
            }

            // [Menu] was already parsed above (it also decides whether a Template-less file is acceptable).
            settings.MenuText = menu;

            warnings = string.Join("; ", notes);
            return settings;
        }

        /// <summary>
        /// Reads a boolean option. An unusable value keeps the current setting and is reported in
        /// <paramref name="notes"/> instead of being silently turned into <c>false</c>.
        /// </summary>
        private static bool ParseBool(CfgEntry entry, bool fallback, List<string> notes)
        {
            string value = entry.Value.Trim();
            if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) return false;
            notes.Add("line " + entry.LineNumber + ": " + entry.Key + " is not true/false, keeping "
                      + (fallback ? "true" : "false"));
            return fallback;
        }

        /// <summary>
        /// The documented default file. The template block is written as real line breaks (indented continuation
        /// lines), never as <c>\n</c> escapes, so the user edits the text exactly as it will be copied.
        /// <para>Section names, key names and the <c>%Token%</c> / <c>%Native%</c> markers stay English because they
        /// are consumed by the reader and shared with earlier versions; every explanation, hint and example line is
        /// Chinese. Only a file that does not exist yet is written, so an existing (possibly English) file keeps
        /// working untouched.</para>
        /// </summary>
        internal static string BuildDefaultDocument(LobbyCodeSettings settings)
        {
            settings ??= new LobbyCodeSettings();
            MenuTextSettings menu = settings.MenuText ?? new MenuTextSettings();
            string newLine = "\r\n";
            var sb = new StringBuilder();
            sb.Append("# CustomLobbyCode 配置文件").Append(newLine);
            sb.Append("# 首次启动会给旧配置补菜单键和原文注释，保留已有设置。").Append(newLine);
            sb.Append("# 每次按下游戏原生的“复制大厅 ID”按钮都会重新读取本文件，改完不需要重启游戏。").Append(newLine);
            sb.Append("# 节名、键名与 %占位符% 一律保持英文（由程序读取）；说明、提示与示例为中文。").Append(newLine);
            sb.Append(newLine);
            sb.Append("[").Append(SectionTemplate).Append("]").Append(newLine);
            sb.Append("# 复制到剪贴板的内容。可用占位符：").Append(newLine);
            sb.Append("#   %LobbyID% %OpenSlots% %MaxPlayerSlots% %PlayerCount%").Append(newLine);
            sb.Append("#   %Rundown%  当前地图包与版本，例如 \"Survival v1.9.6\"；官方地图显示 原版").Append(newLine);
            sb.Append("#   %Level%    关卡编号，例如 FX.2（别名：%Expedition%）").Append(newLine);
            sb.Append("#   %ExpeditionName%  关卡名（已去掉 Unity 富文本标签）").Append(newLine);
            sb.Append("#   %ExpeditionPrefix% %ExpeditionNumber% %ExpeditionTier% %ExpeditionWithNumber% %RundownBlock%").Append(newLine);
            sb.Append("#").Append(newLine);
            sb.Append("# 多行模板请写成真实换行：把后续每一行放在这个键下面，行首加空格或 Tab。").Append(newLine);
            sb.Append("# 不要写成 \\n 转义：字面的反斜杠 n 会被原样复制出去。").Append(newLine);
            sb.Append("# 示例（下面两行以 # 开头，去掉 # 即可使用）：").Append(newLine);
            sb.Append("#   Template = LF%OpenSlots% %Rundown% %Level%").Append(newLine);
            sb.Append("#       \"%ExpeditionName%\": `%LobbyID%`").Append(newLine);
            AppendTemplate(sb, settings.Template ?? LobbyCodeSettings.DefaultTemplate, newLine);
            sb.Append(newLine);
            sb.Append("[").Append(SectionOptions).Append("]").Append(newLine);
            sb.Append("# false：%Rundown% 只输出当前加载的 rundown 块名。").Append(newLine);
            sb.Append("ResolveRundownToken = ").Append(settings.ResolveRundownToken ? "true" : "false").Append(newLine);
            sb.Append("# 本地地图包索引的复用秒数。").Append(newLine);
            sb.Append("RundownIndexCacheSeconds = ")
              .Append(settings.RundownIndexCacheSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(newLine);
            sb.Append("# 每次复制结果变化时在 BepInEx 日志里写一行（不记录模板正文与房码）。").Append(newLine);
            sb.Append("LogCopyResult = ").Append(settings.LogCopyResult ? "true" : "false").Append(newLine);
            AppendMenuSection(sb, menu, newLine);
            return sb.ToString();
        }

        /// <summary>
        /// The <c>[Menu]</c> section: one empty pair of lines per real native button, so the file itself is the
        /// list of what can be customised. Empty means the game's own text, which is why a fresh file changes
        /// nothing at all.
        /// </summary>
        private static void AppendMenuSection(StringBuilder sb, MenuTextSettings menu, string newLine)
            => AppendMenuSection(sb, menu, newLine, null, true);

        /// <summary>
        /// The body of the <c>[Menu]</c> section. <paramref name="emit"/> selects the keys to write (null writes every
        /// key) and <paramref name="withHeader"/> controls whether the header and its Chinese explanation are written;
        /// the upgrade of an existing file uses both to add the missing keys with the same help as a new file.
        /// </summary>
        internal static void AppendMenuSection(StringBuilder sb, MenuTextSettings menu, string newLine, Func<string, bool> emit, bool withHeader)
        {
            if (sb == null) return;
            menu ??= new MenuTextSettings();
            bool Emit(string key) => emit == null || emit(key);

            if (withHeader)
            {
                sb.Append(newLine);
                sb.Append("[").Append(SectionMenu).Append("]").Append(newLine);
                sb.Append("# 原生菜单按钮的文字与提示自定义。全部留空 = 完全保持游戏原版（默认就是全部留空）。").Append(newLine);
                sb.Append("# 键名格式：<按钮>.Label（按钮文字）/ <按钮>.Hint（该按钮自己的提示语）。").Append(newLine);
                sb.Append("#   .Label：按钮上显示的文字。").Append(newLine);
                sb.Append("#   .Hint ：长按类按钮 → 长按提示文字；普通按钮 → 悬停提示正文。").Append(newLine);
                sb.Append("#   值里写 ").Append(MenuTextCatalog.NativeToken)
                  .Append(" 表示“游戏原本的那段文字”，提示里的按键名/图标/数字都会跟着保留。").Append(newLine);
                sb.Append("#   EnableMenuText = false 时本节整体失效，菜单全部回到原版。").Append(newLine);
                sb.Append("# 只影响下表列出的这些原生按钮；HUD、终端、聊天、字幕等其它文字一律不动。").Append(newLine);
            }

            if (Emit("EnableMenuText"))
            {
                sb.Append("EnableMenuText = ").Append(menu.Enabled ? "true" : "false").Append(newLine);
            }

            string group = null;
            foreach (MenuTextSlot slot in MenuTextCatalog.All)
            {
                bool label = Emit(slot.Key + MenuTextCatalog.LabelSuffix);
                bool hint = Emit(slot.Key + MenuTextCatalog.HintSuffix);
                bool anyState = false;
                for (int s = 0; s < slot.States.Count && !anyState; s++)
                {
                    anyState = Emit(slot.StateKey(slot.States[s], MenuTextChannel.Label));
                }
                if (!label && !hint && !anyState) continue;

                string slotGroup = GroupOf(slot);
                if (!string.Equals(slotGroup, group, StringComparison.Ordinal))
                {
                    group = slotGroup;
                    sb.Append("#").Append(newLine);
                    sb.Append("# ").Append(group).Append(newLine);
                }
                sb.Append("# ").Append(slot.Description).Append("（").Append(slot.Page).Append(".").Append(slot.Member).Append("）").Append(newLine);
                if (label)
                {
                    sb.Append(slot.OriginalComment(MenuTextChannel.Label)).Append(newLine);
                    sb.Append(slot.Key).Append(MenuTextCatalog.LabelSuffix).Append(" = ")
                      .Append(menu.LabelFor(slot.Key) ?? string.Empty).Append(newLine);
                }
                if (hint)
                {
                    sb.Append(slot.OriginalComment(MenuTextChannel.Hint)).Append(newLine);
                    sb.Append(slot.Key).Append(MenuTextCatalog.HintSuffix).Append(" = ")
                      .Append(menu.HintFor(slot.Key) ?? string.Empty).Append(newLine);
                }
                AppendStates(slot, MenuTextChannel.Label);
            }

            // One line per state this button is known to switch between: the game's own text on the left of the
            // arrow, the player's replacement on the right. Shipped empty on the right, so the file documents every
            // state without changing any of them until the player fills a state in.
            void AppendStates(MenuTextSlot stateSlot, MenuTextChannel channel)
            {
                for (int s = 0; s < stateSlot.States.Count; s++)
                {
                    MenuTextState state = stateSlot.States[s];
                    string stateKey = stateSlot.StateKey(state, channel);
                    if (!Emit(stateKey)) continue;
                    sb.Append(stateSlot.OriginalStateComment(state, channel)).Append(newLine);
                    MenuTextStateRule rule = menu.FindStateRule(stateSlot.Key, channel, state.Name);
                    // A configured state replacement is written back as it stands, so rebuilding a document from
                    // settings can never silently reset it to the empty placeholder.
                    string value = rule != null ? rule.Native + " => " + rule.Text : stateSlot.DefaultStateValue(state);
                    sb.Append(stateKey).Append(" = ").Append(value).Append(newLine);
                }
            }
        }

        /// <summary>Chinese group heading used to lay out the <c>[Menu]</c> section.</summary>
        private static string GroupOf(MenuTextSlot slot)
        {
            int dot = slot.Key.IndexOf('.');
            string head = dot > 0 ? slot.Key.Substring(0, dot) : slot.Key;
            switch (head)
            {
                case "Rundown": return "大厅进出：rundown 页";
                case "ExpeditionWindow": return "大厅进出：任务窗口";
                case "Loadout": return "准备 / 配装 / 下放";
                case "Fail": return "任务失败 / 检查点";
                case "Success": return "任务结束";
                case "Settings": return "设置页：与会话相关的按钮（其余设置不在此列）";
                default: return head;
            }
        }

        /// <summary>
        /// Writes the template so that a multi line value is a real multi line value: the first line follows the
        /// key, every following line is indented and is re-joined by the reader with the file's own line break.
        /// </summary>
        private static void AppendTemplate(StringBuilder sb, string template, string newLine)
        {
            string[] lines = (template ?? string.Empty)
                .Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            sb.Append("Template = ").Append(lines[0]).Append(newLine);
            for (int i = 1; i < lines.Length; i++)
            {
                // An empty line inside the template stays empty; the reader re-attaches it to the value because the
                // line after it is indented.
                sb.Append(lines[i].Length == 0 ? string.Empty : "    " + lines[i]).Append(newLine);
            }
        }

        /// <summary>
        /// Imports the template of an earlier version's JSON config that sat next to the <c>.cfg</c> file.
        /// Read only: the old file is left exactly as it was. Returns null when there is nothing to import.
        /// </summary>
        private LobbyCodeSettings ImportLegacySettings()
        {
            try
            {
                string directory = Path.GetDirectoryName(_configPath);
                if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return null;

                // "CustomLobbyCode.cfg" -> "CustomLobbyCode.json", plus the pre-rename name of this plugin.
                string stem = Path.GetFileNameWithoutExtension(_configPath);
                string[] candidates =
                {
                    Path.Combine(directory, stem + ".json"),
                    Path.Combine(directory, "HawChow.RundownLobbyCode.json"),
                };

                for (int i = 0; i < candidates.Length; i++)
                {
                    if (!File.Exists(candidates[i])) continue;
                    LobbyCodeSettings imported = ImportLegacyJson(File.ReadAllText(candidates[i], Encoding.UTF8));
                    if (imported != null) return imported;
                }
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>
        /// Minimal, dependency free import of the old <c>{"Template": "..."}</c> document. Only the template is
        /// taken, and its <c>\n</c> escapes become real line breaks so the new file stays escape free.
        /// </summary>
        internal static LobbyCodeSettings ImportLegacyJson(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string template = ReadJsonString(text, "Template");
            if (template == null) return null;
            return new LobbyCodeSettings { Template = Unescape(template) };
        }

        private static string ReadJsonString(string text, string key)
        {
            int at = text.IndexOf('"' + key + '"', StringComparison.OrdinalIgnoreCase);
            if (at < 0) return null;
            int colon = text.IndexOf(':', at);
            if (colon < 0) return null;
            int open = text.IndexOf('"', colon);
            if (open < 0) return null;

            var sb = new StringBuilder();
            for (int i = open + 1; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\\')
                {
                    if (i + 1 >= text.Length) return null;
                    sb.Append(c).Append(text[i + 1]);
                    i++;
                    continue;
                }
                if (c == '"') return sb.ToString();
                sb.Append(c);
            }
            return null;
        }

        private static string Unescape(string value)
        {
            if (value.IndexOf('\\') < 0) return value;
            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c != '\\' || i + 1 >= value.Length)
                {
                    sb.Append(c);
                    continue;
                }
                char next = value[++i];
                switch (next)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case '"': sb.Append('"'); break;
                    case 'u':
                        // The old file was written by a serializer that escapes '"' and '`' as \u0022 / \u0060.
                        if (i + 4 < value.Length
                            && int.TryParse(value.Substring(i + 1, 4), System.Globalization.NumberStyles.HexNumber,
                                System.Globalization.CultureInfo.InvariantCulture, out int code))
                        {
                            sb.Append((char)code);
                            i += 4;
                        }
                        else
                        {
                            sb.Append('\\').Append(next);
                        }
                        break;
                    default: sb.Append('\\').Append(next); break;
                }
            }
            return sb.ToString();
        }

        /// <summary>Writes through a temporary file in the same folder, then replaces in one step.</summary>
        public static void WriteAtomic(string path, string content) => WriteAtomic(path, content, overwrite: true);

        private static void WriteAtomic(string path, string content, bool overwrite)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temporary, content, new UTF8Encoding(false));
                if (overwrite && File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                // A failed write or replace must not leave a .tmp-* file behind in the user's config folder.
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (Exception) { }
            }
        }
    }
}
