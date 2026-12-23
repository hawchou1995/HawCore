using System;
using System.Collections.Generic;

namespace CustomLobbyCode.Core
{
    /// <summary>Which text of a native menu button a value replaces.</summary>
    public enum MenuTextChannel
    {
        /// <summary>The button's own caption.</summary>
        Label = 0,
        /// <summary>
        /// The prompt that belongs to the same button: the hold hint of a <c>CM_TimedButton</c>
        /// (<c>m_holdPressInfoText</c>) or the body of the native tooltip of a plain <c>CM_Item</c>
        /// (<c>TooltipInfo.TooltipText</c>).
        /// </summary>
        Hint = 1,
    }

    /// <summary>
    /// One real native menu button, described by the page field that points at it.
    /// <para>Every entry below was read out of the installed interop (<c>Modules-ASM.dll</c>) of revision
    /// 34873; <c>tests/CustomLobbyCode.Contract</c> re-checks each member against the interop that is installed
    /// right now, so a renamed field fails the gate instead of failing in game.</para>
    /// </summary>
    /// <summary>One state a native caption can be in, with the text the game itself shows in that state.</summary>
    public sealed class MenuTextState
    {
        public MenuTextState(string name, string note, string native)
        {
            Name = name;
            Note = note;
            Native = native;
        }

        /// <summary>ASCII suffix of the configuration key, e.g. <c>Restarting</c>.</summary>
        public string Name { get; }

        /// <summary>Chinese name of the state, used in the generated comment.</summary>
        public string Note { get; }

        /// <summary>The caption the game itself shows in this state (Simplified Chinese, revision 34873).</summary>
        public string Native { get; }
    }

    /// <summary>One configured state rule: a replacement that applies only while the game shows <see cref="Native"/>.</summary>
    public sealed class MenuTextStateRule
    {
        public MenuTextStateRule(string slotKey, MenuTextChannel channel, string stateName, string native, string text)
        {
            SlotKey = slotKey;
            Channel = channel;
            StateName = stateName;
            Native = native ?? string.Empty;
            Text = text ?? string.Empty;
        }

        public string SlotKey { get; }
        public MenuTextChannel Channel { get; }
        public string StateName { get; }

        /// <summary>The native caption this rule answers. Always non-empty for an active rule.</summary>
        public string Native { get; }

        /// <summary>The replacement; may contain <c>%Native%</c>.</summary>
        public string Text { get; }

        /// <summary>True when the game is showing this state's own text right now.</summary>
        public bool Matches(string nativeText)
            => Native.Length > 0 && nativeText != null
               && string.Equals(Native, nativeText.Trim(), StringComparison.Ordinal);
    }

    public sealed class MenuTextSlot
    {
        public MenuTextSlot(string key, string page, string member, string buttonType, MenuTextChannel hintChannel,
            string description, string originalLabel, string originalHint = null, MenuTextState[] states = null,
            bool supportsHostToken = false)
        {
            Key = key;
            Page = page;
            Member = member;
            ButtonType = buttonType;
            HintChannel = hintChannel;
            Description = description;
            OriginalLabel = originalLabel;
            OriginalHint = originalHint;
            States = states ?? Array.Empty<MenuTextState>();
            SupportsHostToken = supportsHostToken;
        }

        /// <summary>Configuration key without the channel suffix, e.g. <c>Loadout.Ready</c>.</summary>
        public string Key { get; }

        /// <summary>Native page type that owns the field (documentation and contract check).</summary>
        public string Page { get; }

        /// <summary>Native field name on that page.</summary>
        public string Member { get; }

        /// <summary>Declared interop type of the field: <c>CM_Item</c> or <c>CM_TimedButton</c>.</summary>
        public string ButtonType { get; }

        /// <summary>
        /// What the <see cref="MenuTextChannel.Hint"/> channel of this button really is. Not a preference:
        /// it is what the native type actually exposes.
        /// </summary>
        public MenuTextChannel HintChannel { get; }

        /// <summary>True when the native button is a hold-to-confirm button.</summary>
        public bool IsTimed => string.Equals(ButtonType, "CM_TimedButton", StringComparison.Ordinal);

        /// <summary>
        /// True for the one button whose value may also use <c>%Host%</c> / <c>{0}</c>: the clipboard join button,
        /// where the game itself already shows the name it read from the clipboard lobby. Every other button keeps
        /// the literal braces, so a player's own <c>{0}</c> is never reinterpreted somewhere else.
        /// </summary>
        public bool SupportsHostToken { get; }

        /// <summary>One line of Chinese help used by the generated configuration file.</summary>
        public string Description { get; }

        public string OriginalLabel { get; }
        public string OriginalHint { get; }

        /// <summary>Caption states this button is known to switch between, in configuration order.</summary>
        public IReadOnlyList<MenuTextState> States { get; }

        /// <summary>Configuration key of one state of one channel, e.g. <c>Fail.RestartCheckpoint.Label.Restarting</c>.</summary>
        public string StateKey(MenuTextState state, MenuTextChannel channel) => Key + "." + channel + "." + state.Name;

        /// <summary>Declared state by ASCII name (case insensitive), or null.</summary>
        public MenuTextState FindState(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            string trimmed = name.Trim();
            for (int i = 0; i < States.Count; i++)
            {
                if (string.Equals(States[i].Name, trimmed, StringComparison.OrdinalIgnoreCase)) return States[i];
            }
            return null;
        }

        /// <summary>
        /// The value a generated file carries for a state line: the game's own text on the left of the arrow and
        /// nothing on the right, so the line documents itself and stays inactive until the player fills it in.
        /// </summary>
        public string DefaultStateValue(MenuTextState state) => (state?.Native ?? string.Empty) + " => ";

        /// <summary>One line of Chinese help written directly above a state key.</summary>
        public string OriginalStateComment(MenuTextState state, MenuTextChannel channel)
        {
            string kind = channel == MenuTextChannel.Label ? "按钮文字" : (IsTimed ? "长按提示" : "悬停提示");
            string keep = channel == MenuTextChannel.Label ? ".Label" : ".Hint";
            return OriginalCommentPrefix + kind + "·" + state.Note + "）：「" + state.Native
                   + "」；等号右边换成你的文字，留空沿用上面的 " + keep;
        }

        internal const string OriginalCommentPrefix = "# 原版简体中文（";

        internal string OriginalComment(MenuTextChannel channel)
        {
            if (channel == MenuTextChannel.Label) return OriginalCommentPrefix + "按钮文字）：" + OriginalLabel;
            string type = IsTimed ? "长按提示" : "悬停提示";
            return OriginalCommentPrefix + type + "）：" + (OriginalHint ?? "预制体无提示正文，运行时提示尚未核实。");
        }

        /// <summary>Config key for a channel, e.g. <c>Loadout.Ready.Label</c>.</summary>
        public string KeyFor(MenuTextChannel channel) => Key + "." + channel;

        public override string ToString() => Key + " -> " + Page + "." + Member + " (" + ButtonType + ")";
    }

    /// <summary>
    /// The menu buttons this plugin may relabel, and nothing else.
    /// <para>Scope rule: a button is listed only when a page the game itself owns holds a direct reference to it
    /// (a <c>m_*Button</c> field on a <c>CM_PageBase</c> derived page or on <c>CM_ExpeditionWindow</c>). Text that
    /// is not addressed that way — HUD, terminal, chat, subtitles, anything outside the cell menu — is never
    /// touched, so no value of this plugin can leak into the rest of the game.</para>
    /// </summary>
    public static class MenuTextCatalog
    {
        /// <summary>
        /// Replaced with the text the game put there, so a hint that carries a key glyph or a formatted number
        /// keeps it while the surrounding words are translated.
        /// </summary>
        public const string NativeToken = "%Native%";

        public const string LabelSuffix = ".Label";
        public const string HintSuffix = ".Hint";

        private static readonly MenuTextSlot[] Slots =
        {
            // ---- 大厅进出：rundown 页（建房 / 加入） ----
            new MenuTextSlot("Rundown.Connect", "CM_PageRundown_New", "m_buttonConnect", "CM_Item", MenuTextChannel.Hint,
                "rundown 页：连接/建房入口按钮", "「连接行动」"),
            new MenuTextSlot("Rundown.Join", "CM_PageRundown_New", "m_buttonJoin", "CM_Item", MenuTextChannel.Hint,
                "rundown 页：加入大厅按钮", "预制体为「JOIN EXPEDITION」，未发现该控件的简中绑定。"),
            new MenuTextSlot("Rundown.Matchmake", "CM_PageRundown_New", "m_matchmakeAllButton", "CM_Item", MenuTextChannel.Hint,
                "rundown 页：公开匹配按钮", "「匹配」"),
            new MenuTextSlot("Rundown.JoinServerId", "CM_PageRundown_New", "m_joinServerIdButton", "CM_Item", MenuTextChannel.Hint,
                "rundown 页：按 ID 加入按钮", "预制体为「JOIN」，未发现该控件的简中绑定。"),
            new MenuTextSlot("Rundown.PasteServerId", "CM_PageRundown_New", "m_pasteServerIdButton", "CM_Item", MenuTextChannel.Hint,
                "rundown 页：粘贴大厅 ID 按钮（.Label 支持 %Host%，与 {0} 等价：填游戏自己写在这个按钮上的房主名，"
                + "没有有效名字时显示游戏自己的「大厅」；写法如 从剪贴板加入%Host%）",
                "动态「从剪贴板加入{0}」，其中 {0} 为「大厅」时显示「从剪贴板加入大厅」。", null, null, true),
            new MenuTextSlot("Rundown.SelectRundown", "CM_PageRundown_New", "m_selectRundownButton", "CM_Item", MenuTextChannel.Hint,
                "rundown 页：切换 rundown 按钮", "「选择行动」"),

            // ---- 大厅进出：任务窗口（开任务 / 换任务） ----
            new MenuTextSlot("ExpeditionWindow.Host", "CM_ExpeditionWindow", "m_hostButton", "CM_TimedButton", MenuTextChannel.Hint,
                "任务窗口：开房/开始任务按钮（长按）", "「创建大厅」，单人初始化时为「初始化」。",
                "「长按」", new[]
                {
                    new MenuTextState("Normal", "常规", "创建大厅"),
                    new MenuTextState("Singleplayer", "单人初始化", "初始化"),
                }),
            new MenuTextSlot("ExpeditionWindow.ChangeExpedition", "CM_ExpeditionWindow", "m_changeExpeditionButton", "CM_TimedButton", MenuTextChannel.Hint,
                "任务窗口：换任务按钮（长按）", "「更改任务」", "「长按」"),

            // ---- 准备 / 配装 / 下放 ----
            new MenuTextSlot("Loadout.Ready", "CM_PageLoadout", "m_readyButton", "CM_TimedButton", MenuTextChannel.Hint,
                "装备页：准备按钮（长按）", "「准备好笼梯投放」。匹配中断时可显示「中断匹配」或「正在中断……」。",
                "预制体为「press and hold」，运行时简中文案尚未核实。", new[]
                {
                    new MenuTextState("Normal", "常态", "准备好笼梯投放"),
                    new MenuTextState("Abort", "匹配中可中断", "中断匹配"),
                    new MenuTextState("Aborting", "中断中", "正在中断……"),
                }),
            new MenuTextSlot("Loadout.Drop", "CM_PageLoadout", "m_dropButton", "CM_TimedButton", MenuTextChannel.Hint,
                "装备页：下放/出发按钮（长按）", "随状态变化，如「初始化笼梯投放」「正在等待囚犯」「正在等待厅主」。",
                "「长按」", new[]
                {
                    new MenuTextState("Normal", "常态", "初始化笼梯投放"),
                    new MenuTextState("WaitingPrisoners", "等待囚犯", "正在等待囚犯"),
                    new MenuTextState("WaitingHost", "等待厅主", "正在等待厅主"),
                }),
            new MenuTextSlot("Loadout.ChangeLoadout", "CM_PageLoadout", "m_changeLoadoutButton", "CM_Item", MenuTextChannel.Hint,
                "装备页：配装/换装按钮", "「更改配装」"),
            new MenuTextSlot("Loadout.CopyLobbyId", "CM_PageLoadout", "m_copyLobbyIdButton", "CM_Item", MenuTextChannel.Hint,
                "装备页：复制大厅 ID 按钮（只改文字，不改复制内容）", "「将大厅ID复制到剪贴板」"),
            new MenuTextSlot("Loadout.Discord", "CM_PageLoadout", "m_discordButton", "CM_Item", MenuTextChannel.Hint,
                "装备页：Discord 按钮", "本地化表的 Discord 按钮条目无简中译文，英文为「GTFO DISCORD」和「(external link)」。"),

            // ---- 失败 / 检查点 ----
            new MenuTextSlot("Fail.RestartCheckpoint", "CM_PageExpeditionFail", "m_btnRestartCheckpoint", "CM_Item", MenuTextChannel.Hint,
                "任务失败页：从检查点重开按钮", "失败页文本表为「从最近的重生点重新开始」，重开时为「从重生点重新开始」。",
                null, new[]
                {
                    new MenuTextState("Normal", "常态", "从最近的重生点重新开始"),
                    new MenuTextState("Restarting", "重开中", "从重生点重新开始"),
                }),
            new MenuTextSlot("Fail.GoToLobby", "CM_PageExpeditionFail", "m_btnGoToLobby", "CM_Item", MenuTextChannel.Hint,
                "任务失败页：返回大厅按钮", "失败页文本表为「送所有囚犯回大厅」，等待状态为「正在等待厅主做出决定……」。",
                null, new[]
                {
                    new MenuTextState("Normal", "常态", "送所有囚犯回大厅"),
                    new MenuTextState("WaitingHost", "等待厅主", "正在等待厅主做出决定……"),
                }),

            // ---- 任务退出 ----
            new MenuTextSlot("Success.LeaveExpedition", "CM_PageExpeditionSuccess", "m_btnLeaveExpedition", "CM_Item", MenuTextChannel.Hint,
                "任务成功页：离开任务按钮", "成功页文本表为「送所有囚犯回大厅」，等待状态为「正在等待厅主送回大厅……」。",
                null, new[]
                {
                    new MenuTextState("Normal", "常态", "送所有囚犯回大厅"),
                    new MenuTextState("WaitingHost", "等待厅主", "正在等待厅主送回大厅……"),
                }),
            // ---- 设置页：与会话相关的原生按钮（语言、画面等无关设置一概不碰） ----
            new MenuTextSlot("Settings.CopyLobbyId", "CM_PageSettings", "m_copyLobbyIdButton", "CM_Item", MenuTextChannel.Hint,
                "设置页：复制大厅 ID 按钮（只改文字，复制内容与复制行为不变）", "「将大厅ID复制到剪贴板」"),
        };

        public static IReadOnlyList<MenuTextSlot> All => Slots;

        /// <summary>Slot by configuration key (ASCII case insensitive), or null.</summary>
        public static MenuTextSlot Find(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            string trimmed = key.Trim();
            for (int i = 0; i < Slots.Length; i++)
            {
                if (string.Equals(Slots[i].Key, trimmed, StringComparison.OrdinalIgnoreCase)) return Slots[i];
            }
            return null;
        }

        /// <summary>Distinct native page types referenced by the catalog, in catalog order.</summary>
        public static IReadOnlyList<string> Pages()
        {
            var pages = new List<string>();
            for (int i = 0; i < Slots.Length; i++)
            {
                if (!pages.Contains(Slots[i].Page)) pages.Add(Slots[i].Page);
            }
            return pages;
        }
    }

    /// <summary>
    /// The <c>[Menu]</c> section: which native menu button shows which text. Empty means "the game's own text",
    /// which is why an untouched file keeps the vanilla menu exactly as it is.
    /// </summary>
    public sealed class MenuTextSettings
    {
        private static readonly IReadOnlyDictionary<string, string> None =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public bool Enabled { get; set; } = true;

        /// <summary>Slot key -> replacement caption. Empty values are dropped while parsing.</summary>
        public IReadOnlyDictionary<string, string> Labels { get; set; } = None;

        /// <summary>Slot key -> replacement prompt (hold hint or tooltip body).</summary>
        public IReadOnlyDictionary<string, string> Hints { get; set; } = None;

        /// <summary>
        /// State rules in file order: a replacement that applies only while the game shows that state's own text,
        /// so one button can carry different custom text per state. Only lines with a replacement are kept.
        /// </summary>
        public IReadOnlyList<MenuTextStateRule> StateRules { get; set; } = Array.Empty<MenuTextStateRule>();

        public bool IsEmpty => Labels.Count == 0 && Hints.Count == 0 && StateRules.Count == 0;

        /// <summary>The text that applies right now: the matching state rule first, then the slot's own channel value.</summary>
        public string OverrideFor(string slotKey, MenuTextChannel channel, string nativeText)
        {
            for (int i = 0; i < StateRules.Count; i++)
            {
                MenuTextStateRule rule = StateRules[i];
                if (rule.Channel != channel) continue;
                if (!string.Equals(rule.SlotKey, slotKey, StringComparison.OrdinalIgnoreCase)) continue;
                if (rule.Matches(nativeText)) return rule.Text;
            }
            return channel == MenuTextChannel.Label ? LabelFor(slotKey) : HintFor(slotKey);
        }

        /// <summary>True when this channel has anything to apply at all (a base value or at least one state rule).</summary>
        public bool HasRules(string slotKey, MenuTextChannel channel)
        {
            if ((channel == MenuTextChannel.Label ? LabelFor(slotKey) : HintFor(slotKey)) != null) return true;
            for (int i = 0; i < StateRules.Count; i++)
            {
                MenuTextStateRule rule = StateRules[i];
                if (rule.Channel == channel && string.Equals(rule.SlotKey, slotKey, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// The rule written for one declared state of one channel, or null. Used when a document is written back so a
        /// state replacement survives the round trip instead of being reset to the empty placeholder.
        /// </summary>
        public MenuTextStateRule FindStateRule(string slotKey, MenuTextChannel channel, string stateName)
        {
            if (slotKey == null || stateName == null) return null;
            for (int i = 0; i < StateRules.Count; i++)
            {
                MenuTextStateRule rule = StateRules[i];
                if (rule.Channel == channel
                    && string.Equals(rule.SlotKey, slotKey, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(rule.StateName, stateName, StringComparison.OrdinalIgnoreCase)) return rule;
            }
            return null;
        }

        public string LabelFor(string slotKey)
            => slotKey != null && Labels.TryGetValue(slotKey, out string value) ? value : null;

        public string HintFor(string slotKey)
            => slotKey != null && Hints.TryGetValue(slotKey, out string value) ? value : null;

        /// <summary>
        /// Reads every <c>&lt;Slot&gt;.Label</c> / <c>&lt;Slot&gt;.Hint</c> key of the document. Unknown slots,
        /// unknown channels and channels a button does not have are reported through <paramref name="notes"/>
        /// and ignored, never guessed and never fatal.
        /// </summary>
        public static MenuTextSettings Parse(CfgDocument document, List<string> notes)
        {
            var settings = new MenuTextSettings();
            if (document == null) return settings;

            if (document.TryGet("EnableMenuText", out CfgEntry enable))
            {
                string value = enable.Value.Trim();
                if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) settings.Enabled = true;
                else if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) settings.Enabled = false;
                else notes.Add("line " + enable.LineNumber + ": EnableMenuText 不是 true/false，保持 true");
            }

            var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var hints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var lines = new List<StateLine>();
            var lastByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var claimed = new Dictionary<string, TextSet>(StringComparer.OrdinalIgnoreCase);

            foreach (CfgEntry entry in document.Entries)
            {
                MenuTextChannel channel;
                string slotKey;
                if (TrySplitState(entry.Key, out slotKey, out channel, out string stateName))
                {
                    MenuTextSlot slot = MenuTextCatalog.Find(slotKey);
                    if (slot == null)
                    {
                        notes.Add("line " + entry.LineNumber + ": " + slotKey + " 不是本插件支持的菜单按钮，已忽略");
                        continue;
                    }
                    MenuTextState state = slot.FindState(stateName);
                    if (state == null)
                    {
                        notes.Add("line " + entry.LineNumber + ": " + slot.Key + " 没有名为 " + stateName + " 的状态，已忽略");
                        continue;
                    }
                    if (!TryReadStateLine(entry, slot, channel, state, out string left, out string text, notes)) continue;

                    // Every left side the file claims the game can show counts as a possible game text, whether or not
                    // the line ends up active: that set is what the ambiguity pass reasons about below. The order they
                    // were written in is kept, so the same file always resolves the same way.
                    string claimKey = slot.Key + "|" + channel;
                    if (!claimed.TryGetValue(claimKey, out TextSet sides))
                    {
                        sides = new TextSet();
                        claimed.Add(claimKey, sides);
                    }
                    sides.Add(left);

                    // The same key written twice: the later line wins, exactly like a plain .Label / .Hint value.
                    string key = slot.StateKey(state, channel);
                    if (lastByKey.TryGetValue(key, out int earlier)) lines[earlier] = null;
                    lines.Add(new StateLine(key, entry.LineNumber, slot, channel, state, left, text));
                    lastByKey[key] = lines.Count - 1;
                    continue;
                }

                if (TrySplitChannel(entry.Key, out slotKey, out channel))
                {
                    MenuTextSlot slot = MenuTextCatalog.Find(slotKey);
                    if (slot == null)
                    {
                        notes.Add("line " + entry.LineNumber + ": " + slotKey + " 不是本插件支持的菜单按钮，已忽略");
                        continue;
                    }
                    Dictionary<string, string> values = channel == MenuTextChannel.Label ? labels : hints;
                    if (entry.Value.Trim().Length == 0) values.Remove(slot.Key);
                    else values[slot.Key] = entry.Value;
                }

                // A key that looks like "<something>.Label"/".Hint" but names no slot is reported once above;
                // everything else is an unrelated key (Template, Options, a user's own note) and stays silent.
            }

            DropShadowedStateRules(lines, notes);
            DropAmbiguousStateRules(labels, hints, lines, claimed, notes);

            var states = new List<MenuTextStateRule>();
            for (int i = 0; i < lines.Count; i++)
            {
                StateLine line = lines[i];
                if (line == null || line.Dropped || !line.Active) continue;
                states.Add(line.ToRule());
            }

            settings.Labels = labels;
            settings.Hints = hints;
            settings.StateRules = states;
            return settings;
        }

        internal static bool TrySplitChannel(string key, out string slotKey, out MenuTextChannel channel)
        {
            slotKey = null;
            channel = MenuTextChannel.Label;
            if (string.IsNullOrEmpty(key)) return false;
            string trimmed = key.Trim();

            if (trimmed.EndsWith(MenuTextCatalog.LabelSuffix, StringComparison.OrdinalIgnoreCase))
            {
                slotKey = trimmed.Substring(0, trimmed.Length - MenuTextCatalog.LabelSuffix.Length);
                channel = MenuTextChannel.Label;
                return slotKey.Length > 0;
            }
            if (trimmed.EndsWith(MenuTextCatalog.HintSuffix, StringComparison.OrdinalIgnoreCase))
            {
                slotKey = trimmed.Substring(0, trimmed.Length - MenuTextCatalog.HintSuffix.Length);
                channel = MenuTextChannel.Hint;
                return slotKey.Length > 0;
            }
            return false;
        }

        /// <summary>
        /// Splits <c>&lt;slot&gt;.&lt;Label|Hint&gt;.&lt;StateName&gt;</c>, e.g. <c>Fail.RestartCheckpoint.Label.Restarting</c>.
        /// A plain channel key has two parts, so it never matches here.
        /// </summary>
        internal static bool TrySplitState(string key, out string slotKey, out MenuTextChannel channel, out string stateName)
        {
            slotKey = null;
            channel = MenuTextChannel.Label;
            stateName = null;
            if (string.IsNullOrEmpty(key)) return false;

            string[] parts = key.Trim().Split('.');
            if (parts.Length < 3) return false;

            string channelPart = parts[parts.Length - 2];
            if (string.Equals(channelPart, "Label", StringComparison.OrdinalIgnoreCase)) channel = MenuTextChannel.Label;
            else if (string.Equals(channelPart, "Hint", StringComparison.OrdinalIgnoreCase)) channel = MenuTextChannel.Hint;
            else return false;

            stateName = parts[parts.Length - 1].Trim();
            slotKey = string.Join(".", parts, 0, parts.Length - 2).Trim();
            return slotKey.Length > 0 && stateName.Length > 0;
        }

        /// <summary>
        /// Reads one state line: <c>原文 =&gt; 你的文字</c>. The left side is the game's own caption for that state and
        /// may be left empty to use the catalog's text; the right side empty keeps the line documented but inactive.
        /// The <b>first</b> arrow splits the line: the left side is game text and never contains one, so a replacement
        /// that writes an arrow of its own survives whole instead of being cut in half.
        /// </summary>
        /// <param name="entry">The line as written.</param>
        /// <param name="slot">The button the key belongs to.</param>
        /// <param name="channel">The channel the key belongs to.</param>
        /// <param name="state">The declared state the key names.</param>
        /// <param name="left">The game text this line answers; the catalog's own text when the line left it empty.</param>
        /// <param name="text">The replacement, or empty when the line is documented but inactive.</param>
        /// <param name="notes">Receives the reason when the line cannot be used.</param>
        /// <returns>False when the line has no arrow and was ignored.</returns>
        private static bool TryReadStateLine(CfgEntry entry, MenuTextSlot slot, MenuTextChannel channel,
            MenuTextState state, out string left, out string text, List<string> notes)
        {
            left = string.Empty;
            text = string.Empty;
            string value = entry.Value ?? string.Empty;
            int arrow = value.IndexOf("=>", StringComparison.Ordinal);
            if (arrow < 0)
            {
                notes.Add("line " + entry.LineNumber + ": " + slot.StateKey(state, channel)
                          + " 需要写成「原文 => 你的文字」，这一行已忽略");
                return false;
            }

            left = value.Substring(0, arrow).Trim();
            text = value.Substring(arrow + 2).Trim();
            if (left.Length == 0) left = state.Native ?? string.Empty;
            return true;
        }

        /// <summary>
        /// Two active lines of one channel that answer the same game text: the first one in the file wins, exactly
        /// like <see cref="OverrideFor"/> does at run time. The later one can never fire, so it is dropped and
        /// reported instead of sitting in the file looking like it works.
        /// </summary>
        private static void DropShadowedStateRules(List<StateLine> lines, List<string> notes)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < lines.Count; i++)
            {
                StateLine line = lines[i];
                if (line == null || !line.Active || line.Left.Length == 0) continue;
                string identity = line.Slot.Key + "|" + line.Channel + "|" + line.Left;
                if (seen.Add(identity)) continue;
                line.Dropped = true;
                notes.Add("line " + line.Line + ": " + line.Key + " 的左边原文与同一按钮另一行相同，"
                          + "只有先写的那一行会生效，这一行已忽略");
            }
        }

        /// <summary>
        /// Drops the state lines that cannot be honoured from the text alone, and says why.
        /// <para>The plugin decides which state a button is in by reading the text the game shows. If the text it
        /// writes for one state is itself text the game shows in another state, then after that write a read of the
        /// same string means both "our text is still up" and "the game switched state" — and the two cannot be told
        /// apart, because they produce the identical read. Any rule that would then want a different text in that
        /// other state can never fire, so the colliding line is dropped and reported. A collision is harmless when
        /// the other state wants the very same text anyway (making two states look alike is a legitimate wish) and
        /// is kept.</para>
        /// <para>Repeated to a fixed point: dropping one line changes what the other states want.</para>
        /// </summary>
        private static void DropAmbiguousStateRules(Dictionary<string, string> labels, Dictionary<string, string> hints,
            List<StateLine> lines, Dictionary<string, TextSet> claimed, List<string> notes)
        {
            bool dropped = true;
            while (dropped)
            {
                dropped = false;
                for (int i = 0; i < MenuTextCatalog.All.Count && !dropped; i++)
                {
                    MenuTextSlot slot = MenuTextCatalog.All[i];
                    foreach (MenuTextChannel channel in BothChannels)
                    {
                        if (!DropAmbiguous(slot, channel, labels, hints, lines, claimed, notes)) continue;
                        dropped = true;
                        break;
                    }
                }
            }
        }

        private static readonly MenuTextChannel[] BothChannels = { MenuTextChannel.Label, MenuTextChannel.Hint };

        private static bool DropAmbiguous(MenuTextSlot slot, MenuTextChannel channel,
            Dictionary<string, string> labels, Dictionary<string, string> hints,
            List<StateLine> lines, Dictionary<string, TextSet> claimed, List<string> notes)
        {
            var rules = new List<StateLine>();
            for (int i = 0; i < lines.Count; i++)
            {
                StateLine line = lines[i];
                if (line != null && !line.Dropped && line.Active && line.Slot == slot && line.Channel == channel) rules.Add(line);
            }
            if (rules.Count == 0) return false;

            // Every text the game may show here, in a fixed order: the left sides the file claims first (in file
            // order), then the natives this build knows (in catalog order). The first harmful collision decides which
            // line goes, so the same file always resolves the same way.
            var possible = new TextSet();
            if (claimed.TryGetValue(slot.Key + "|" + channel, out TextSet sides)) possible.AddAll(sides);
            if (channel == MenuTextChannel.Label)
            {
                for (int s = 0; s < slot.States.Count; s++) possible.Add(slot.States[s].Native);
            }

            Dictionary<string, string> values = channel == MenuTextChannel.Label ? labels : hints;
            string baseValue = values.TryGetValue(slot.Key, out string configured) ? configured : null;

            string Desired(string observed)
            {
                for (int i = 0; i < rules.Count; i++)
                {
                    if (rules[i].Answers(observed)) return MenuTextPolicy.Resolve(true, rules[i].Text, observed);
                }
                return baseValue == null ? null : MenuTextPolicy.Resolve(true, baseValue, observed);
            }

            foreach (string observed in possible.InOrder)
            {
                string written = Desired(observed);
                if (written == null || string.Equals(written, observed, StringComparison.Ordinal)) continue;
                if (!possible.Contains(written)) continue;
                string afterwards = Desired(written);
                if (afterwards == null || string.Equals(afterwards, written, StringComparison.Ordinal)) continue;

                StateLine producer = null;
                for (int i = 0; i < rules.Count && producer == null; i++)
                {
                    if (rules[i].Answers(observed)) producer = rules[i];
                }

                if (producer != null)
                {
                    producer.Dropped = true;
                    notes.Add("line " + producer.Line + ": " + producer.Key
                              + " 的文字与同一按钮另一状态的游戏原文相同，写上去之后读回的值分不清是游戏切了状态还是这一行还在，"
                              + "这一行已忽略");
                    return true;
                }

                bool any = false;
                for (int i = 0; i < rules.Count; i++)
                {
                    if (!rules[i].Answers(written)) continue;
                    rules[i].Dropped = true;
                    any = true;
                    notes.Add("line " + rules[i].Line + ": " + rules[i].Key + " 无法生效：" + slot.KeyFor(channel)
                              + " 的通用值与这一状态的游戏原文相同，写上去之后分不清状态切换，这一行已忽略");
                }
                if (!any)
                {
                    notes.Add(slot.KeyFor(channel) + " 的通用值与同一按钮另一状态的游戏原文相同，状态切换无法分辨；"
                              + "这一状态没有可以忽略的规则，文字保持游戏原版");
                }
                return any;
            }
            return false;
        }

        /// <summary>
        /// A set of texts that remembers the order they were added in. The ambiguity pass needs both: membership to
        /// ask "can the game show this?", and a stable order so the same file always resolves the same way.
        /// </summary>
        private sealed class TextSet
        {
            private readonly List<string> _order = new List<string>();
            private readonly HashSet<string> _set = new HashSet<string>(StringComparer.Ordinal);

            public IReadOnlyList<string> InOrder => _order;

            public void Add(string text)
            {
                if (string.IsNullOrEmpty(text)) return;
                if (_set.Add(text)) _order.Add(text);
            }

            public void AddAll(TextSet other)
            {
                if (other == null) return;
                for (int i = 0; i < other._order.Count; i++) Add(other._order[i]);
            }

            public bool Contains(string text) => text != null && _set.Contains(text);
        }

        /// <summary>One state line as written, before the shadowing and ambiguity passes have had their say.</summary>
        private sealed class StateLine
        {
            public StateLine(string key, int line, MenuTextSlot slot, MenuTextChannel channel, MenuTextState state,
                string left, string text)
            {
                Key = key;
                Line = line;
                Slot = slot;
                Channel = channel;
                State = state;
                Left = left;
                Text = text;
            }

            public string Key { get; }
            public int Line { get; }
            public MenuTextSlot Slot { get; }
            public MenuTextChannel Channel { get; }
            public MenuTextState State { get; }

            /// <summary>The game text this line answers; never empty for a declared state.</summary>
            public string Left { get; }

            /// <summary>The replacement; empty keeps the line documented but inactive.</summary>
            public string Text { get; }

            public bool Dropped { get; set; }

            public bool Active => Text.Length > 0;

            public bool Answers(string observed)
                => Left.Length > 0 && observed != null && string.Equals(Left, observed.Trim(), StringComparison.Ordinal);

            public MenuTextStateRule ToRule() => new MenuTextStateRule(Slot.Key, Channel, State.Name, Left, Text);
        }
    }

    /// <summary>
    /// Pure text decision for one channel of one button. Kept free of the game so the rules ("empty keeps the
    /// vanilla text", "%Native%" substitution, disabled switch) are regression tested without the game.
    /// </summary>
    public static class MenuTextPolicy
    {
        /// <summary>
        /// The text to put on the button, or null when the game's own text must stay.
        /// <para>Empty/whitespace-only values and the disabled switch always mean "keep vanilla". A value that
        /// contains <see cref="MenuTextCatalog.NativeToken"/> keeps the native text where the token stands; when
        /// the native text cannot be read yet the whole channel is skipped instead of writing a half text.</para>
        /// </summary>
        public static string Resolve(bool enabled, string overrideText, string nativeText)
        {
            if (!enabled) return null;
            if (string.IsNullOrEmpty(overrideText)) return null;
            if (overrideText.Trim().Length == 0) return null;
            if (overrideText.IndexOf(MenuTextCatalog.NativeToken, StringComparison.Ordinal) < 0) return overrideText;
            if (nativeText == null) return null;
            return overrideText.Replace(MenuTextCatalog.NativeToken, nativeText);
        }

        /// <summary>
        /// The same decision for the one channel that also understands <see cref="PasteHostToken"/>.
        /// <para>A channel that does not apply the host token keeps the literal braces: only the clipboard join
        /// button opts in, so no other button silently reinterprets <c>{0}</c> the player typed for their own
        /// reasons.</para>
        /// </summary>
        public static string Resolve(bool enabled, string overrideText, string nativeText, PasteHost host)
            => host.Applies
                ? MenuTextHostExpansion.Resolve(enabled, overrideText, nativeText, host.Text)
                : Resolve(enabled, overrideText, nativeText);

        /// <summary>True when writing would actually change the button (an identical string is left alone).</summary>
        public static bool ShouldWrite(string resolved, string nativeText)
            => resolved != null && !string.Equals(resolved, nativeText, StringComparison.Ordinal);

        /// <summary>True when the configured value still refers to the native text (used for diagnostics only).</summary>
        public static bool UsesNativeToken(string overrideText)
            => overrideText != null && overrideText.IndexOf(MenuTextCatalog.NativeToken, StringComparison.Ordinal) >= 0;
    }

    /// <summary>The next thing to do with one channel of one button.</summary>
    public readonly struct MenuTextWrite
    {
        private MenuTextWrite(bool write, string text)
        {
            Write = write;
            Text = text ?? string.Empty;
        }

        /// <summary>True when the channel must be written; false means "leave what the game shows".</summary>
        public bool Write { get; }

        /// <summary>The text to write. Only meaningful when <see cref="Write"/> is true.</summary>
        public string Text { get; }

        public static MenuTextWrite None => new MenuTextWrite(false, string.Empty);

        public static MenuTextWrite To(string text) => new MenuTextWrite(true, text);

        public override string ToString() => Write ? "write(" + Text.Length + " chars)" : "none";
    }

    /// <summary>
    /// Per-channel memory of one native button: what the game itself put there (<see cref="Native"/>) and what this
    /// plugin last wrote (<see cref="Written"/>).
    /// <para>Keeping the two apart is what makes <c>%Native%</c> safe to re-apply: the token always expands from the
    /// game's own text, never from the text this plugin wrote, so repeated application cannot nest. It is also what
    /// allows the channel to be given back: when the value is cleared or the switch is turned off, the last written
    /// text is replaced with the game's own text again instead of staying frozen.</para>
    /// <para>Pure on purpose: the whole decision is regression tested without the game.</para>
    /// </summary>
    public sealed class MenuTextChannelState
    {
        /// <summary>The text the game itself put on the channel, or null before it was ever readable.</summary>
        public string Native { get; private set; }

        /// <summary>The text this plugin last wrote, or null when the channel is not currently overridden.</summary>
        public string Written { get; private set; }

        public bool IsOverridden => Written != null;

        // Evaluation cache: Plan runs on every frame for every located button, so the single-pass expansion (which
        // allocates a builder and a string) must not run again while nothing that feeds it has changed. The version
        // is bumped by every real state change, so a restore, a cleared value or a caption the game rewrote itself is
        // re-evaluated on the spot instead of being answered from a stale copy.
        private int _version;
        private bool _planValid;
        private int _planVersion;
        private bool _planEnabled;
        private string _planConfigured;
        private bool _planHostApplies;
        private string _planHostText;
        private MenuTextWrite _plan;

        /// <summary>
        /// Records the text read from the control. A value that is still the one this plugin wrote is ignored,
        /// so a language switch or a game-driven state change can supply a new baseline without nesting %Native%.
        /// </summary>
        public void Observe(string current)
        {
            if (current == null) return;
            if (Written != null && string.Equals(current, Written, StringComparison.Ordinal)) return;
            // Exactly the baseline already held: nothing changed, so the cached plan stays valid.
            if (Written == null && string.Equals(current, Native, StringComparison.Ordinal)) return;
            Native = current;
            Written = null;
            _version++;
        }

        /// <summary>
        /// What has to happen next: apply the configured text, put the game's own text back (value cleared or switch
        /// off), or nothing at all.
        /// <para>Repeated calls with the same inputs answer from the previous evaluation, so a stable frame costs a
        /// few comparisons and no allocation.</para>
        /// </summary>
        public MenuTextWrite Plan(bool enabled, string configured, PasteHost host = default)
        {
            if (_planValid
                && _planVersion == _version
                && _planEnabled == enabled
                && _planHostApplies == host.Applies
                && string.Equals(_planConfigured, configured, StringComparison.Ordinal)
                && string.Equals(_planHostText, host.Text, StringComparison.Ordinal))
                return _plan;

            MenuTextWrite plan = Evaluate(enabled, configured, host);
            _plan = plan;
            _planValid = true;
            _planVersion = _version;
            _planEnabled = enabled;
            _planConfigured = configured;
            _planHostApplies = host.Applies;
            _planHostText = host.Text;
            return plan;
        }

        private MenuTextWrite Evaluate(bool enabled, string configured, PasteHost host)
        {
            // Nothing readable yet: never write blind. A literal value would otherwise replace a caption this plugin
            // cannot read, and a %Native% value would be written half expanded. The channel is applied on a later
            // pass, once the game exposes its own text.
            if (Native == null) return MenuTextWrite.None;

            string desired = MenuTextPolicy.Resolve(enabled, configured, Native, host);
            if (desired == null)
            {
                // No override any more: give the channel back instead of leaving our text on screen.
                return IsOverridden ? MenuTextWrite.To(Native) : MenuTextWrite.None;
            }
            if (string.Equals(desired, Written ?? Native, StringComparison.Ordinal)) return MenuTextWrite.None;
            return MenuTextWrite.To(desired);
        }

        /// <summary>Records a write. Writing the game's own text back ends the override.</summary>
        public void Commit(string written)
        {
            string next = written == null || string.Equals(written, Native, StringComparison.Ordinal) ? null : written;
            if (string.Equals(next, Written, StringComparison.Ordinal)) return;
            Written = next;
            _version++;
        }

        /// <summary>Forgets everything (used when the page object behind the button was replaced).</summary>
        public void Reset()
        {
            Native = null;
            Written = null;
            _version++;
        }

    }

    /// <summary>
    /// Bounds how often the main thread refreshes live buttons between configuration changes.
    /// </summary>
    public static class MenuTextScanPolicy
    {
        /// <summary>Minimum time between scheduled scans.</summary>
        public const long MinIntervalTicks = TimeSpan.TicksPerMillisecond * 200;

        public static bool ShouldRescan(long nowTicks, long lastScanTicks)
        {
            if (lastScanTicks == 0) return true;
            if (nowTicks < lastScanTicks) return true; // clock moved backwards: prefer a refresh over staleness
            return nowTicks - lastScanTicks >= MinIntervalTicks;
        }
    }

    /// <summary>
    /// Everything the plugin remembers about one native button: the two channels, each with its own native value and
    /// its own last written value, plus the native identity they belong to. Created once per slot and reused across
    /// applies, which is what makes a second apply a no-op and a cleared value a restore instead of a freeze.
    /// </summary>
    public sealed class MenuTextBinding
    {
        public MenuTextBinding(string slotKey)
        {
            SlotKey = slotKey ?? string.Empty;
        }

        public string SlotKey { get; }

        public MenuTextChannelState Label { get; } = new MenuTextChannelState();

        public MenuTextChannelState Hint { get; } = new MenuTextChannelState();

        /// <summary>True when neither channel currently carries text written by this plugin.</summary>
        public bool IsClean => !Label.IsOverridden && !Hint.IsOverridden;

        public void Reset()
        {
            Label.Reset();
            Hint.Reset();
        }

        public override string ToString()
            => SlotKey + (IsClean ? " (vanilla)" : " (overridden)");
    }

    /// <summary>
    /// Retains separate caption state for each native button a slot has pointed at.
    /// </summary>
    public sealed class MenuTextBindingSet
    {
        private readonly Dictionary<(string Slot, long Pointer), MenuTextBinding> _bindings =
            new Dictionary<(string, long), MenuTextBinding>();

        public int Count => _bindings.Count;

        public MenuTextBinding Acquire(string slotKey, long pointer)
        {
            var identity = (slotKey, pointer);
            if (!_bindings.TryGetValue(identity, out MenuTextBinding binding))
            {
                binding = new MenuTextBinding(slotKey);
                _bindings.Add(identity, binding);
            }
            return binding;
        }

        public void Release(string slotKey, long pointer)
            => _bindings.Remove((slotKey, pointer));

        public void Clear() => _bindings.Clear();
    }

    /// <summary>
    /// How a transient read failure of the configuration file is handled: a few bounded retries, never a loop.
    /// <para>An editor that holds the file open for a moment makes one read fail; retrying a couple of times after a
    /// short delay lets that save land. A malformed file is not retried — the store keeps the last good values and the
    /// next real edit will notify again.</para>
    /// </summary>
    public static class MenuTextRetryPolicy
    {
        /// <summary>How many extra reads a single change may trigger after an unreadable file.</summary>
        public const int MaxAttempts = 3;

        /// <summary>Delay before the next attempt.</summary>
        public const long RetryDelayTicks = TimeSpan.TicksPerMillisecond * 150;

        /// <summary>True for the one status that is worth another read (a file that could not be opened).</summary>
        public static bool IsTransient(TemplateStatus status) => status == TemplateStatus.Unreadable;
    }
}
