using System;
using System.Text;

namespace CustomLobbyCode.Core
{
    /// <summary>
    /// Whether one native button supports the host token at all, and the name to use on this pass.
    /// <para>Three states, because "the button supports a name" and "a name is known right now" are different
    /// facts: a button that does not support the token must keep the literal braces in the player's text, while a
    /// supporting button with no name must not be written at all.</para>
    /// </summary>
    public readonly struct PasteHost
    {
        private PasteHost(bool applies, string text)
        {
            Applies = applies;
            Text = string.IsNullOrWhiteSpace(text) ? null : text;
        }

        /// <summary>True for the one slot that shows the name the game itself read from the clipboard lobby.</summary>
        public bool Applies { get; }

        /// <summary>The name to insert, or null when it must not be shown on this pass.</summary>
        public string Text { get; }

        /// <summary>This button never interprets <c>%Host%</c> or <c>{0}</c>.</summary>
        public static PasteHost NotApplicable => default;

        /// <summary>This button interprets them, but no trustworthy name is known right now.</summary>
        public static PasteHost Missing => new PasteHost(true, null);

        /// <summary>This button interprets them and the name is known.</summary>
        public static PasteHost Of(string text) => new PasteHost(true, text);
    }

    /// <summary>
    /// The host token: the name the game itself already displays on its own clipboard join button.
    /// <para>The game's own <c>CheckClipboard</c> reads the clipboard, verifies the lobby and then writes
    /// <c>Localization.Text.Format(10, …)</c> to that button — so the button's own caption is the one place where a
    /// trustworthy name exists before joining. This carves that name back out of the caption the game produced,
    /// using the same localized sentence (text id 10, e.g. <c>JOIN {0} FROM CLIPBOARD</c>) as the ruler, instead of
    /// guessing which characters are the name.</para>
    /// <para>Nothing here reads Steam, the clipboard or a player list; it only inspects text the game already wrote.
    /// </para>
    /// </summary>
    public static class PasteHostToken
    {
        /// <summary>Token the player writes in the configuration.</summary>
        public const string Token = "%Host%";

        /// <summary>The game's own placeholder inside localization text 10.</summary>
        public const string Slot = "{0}";

        /// <summary>True when the configured text asks for the name (either spelling).</summary>
        public static bool Uses(string configured)
            => configured != null
               && (configured.IndexOf(Token, StringComparison.Ordinal) >= 0
                   || configured.IndexOf(Slot, StringComparison.Ordinal) >= 0);

        /// <summary>
        /// Splits the caption at the sentence's single slot, without judging what the slot holds.
        /// <para>This answers exactly one question: does the cached sentence still describe this caption — i.e. is the
        /// language the sentence was read in still the language on the button? What the slot holds is a different
        /// question, because the game may well have written the sentence with nothing in the slot.</para>
        /// </summary>
        /// <param name="sentenceTemplate">Text 10, with its single <c>{0}</c> still in place.</param>
        /// <param name="nativeCaption">The caption the game wrote on the button right now.</param>
        /// <param name="carved">Whatever stands in the slot; empty when the game wrote no name.</param>
        /// <returns>False when the template has no unique slot, or the caption is not that sentence in any shape.</returns>
        public static bool TrySplit(string sentenceTemplate, string nativeCaption, out string carved)
        {
            carved = null;
            if (string.IsNullOrEmpty(sentenceTemplate) || string.IsNullOrEmpty(nativeCaption)) return false;

            int slot = sentenceTemplate.IndexOf(Slot, StringComparison.Ordinal);
            if (slot < 0) return false;
            // A second placeholder means the split point is ambiguous: refuse rather than guess.
            if (sentenceTemplate.IndexOf(Slot, slot + Slot.Length, StringComparison.Ordinal) >= 0) return false;

            string prefix = sentenceTemplate.Substring(0, slot);
            string suffix = sentenceTemplate.Substring(slot + Slot.Length);

            if (nativeCaption.Length < prefix.Length + suffix.Length) return false;
            if (!nativeCaption.StartsWith(prefix, StringComparison.Ordinal)) return false;
            if (!nativeCaption.EndsWith(suffix, StringComparison.Ordinal)) return false;

            carved = nativeCaption.Substring(prefix.Length, nativeCaption.Length - prefix.Length - suffix.Length);
            return true;
        }

        /// <summary>
        /// True when what stands in the slot can be shown as a name: not blank, and not the placeholder itself (the
        /// unexpanded sentence in another shape).
        /// </summary>
        public static bool IsName(string carved)
            => !string.IsNullOrWhiteSpace(carved) && !string.Equals(carved, Slot, StringComparison.Ordinal);

        /// <summary>
        /// Carves the dynamic part out of the caption the game produced.
        /// </summary>
        /// <param name="sentenceTemplate">Text 10, with its single <c>{0}</c> still in place.</param>
        /// <param name="nativeCaption">The caption the game itself wrote on the button right now.</param>
        /// <param name="host">The carved name, including any wrapper the game put around it.</param>
        /// <returns>
        /// False when the sentence does not describe the caption at all, or when its slot holds no name — in which
        /// case the caller must not show a name.
        /// </returns>
        public static bool TryCarve(string sentenceTemplate, string nativeCaption, out string host)
        {
            host = null;
            // The button still shows the sentence itself: nothing was expanded yet, so its slot is not a name.
            if (string.Equals(sentenceTemplate, nativeCaption, StringComparison.Ordinal)) return false;
            if (!TrySplit(sentenceTemplate, nativeCaption, out string carved)) return false;
            if (!IsName(carved)) return false;
            host = carved;
            return true;
        }
    }

    /// <summary>What one decision pass concluded, so the caller knows which cache to drop.</summary>
    public enum PasteHostOutcome
    {
        /// <summary>No trustworthy name on this pass (unverified, empty caption, unreadable sentence).</summary>
        NoName = 0,
        /// <summary>The name came out of the caption and belongs to this lobby id.</summary>
        Carved = 1,
        /// <summary>
        /// The caption is the one that was carved for a <b>different</b> lobby id: the game has not written the new
        /// caption yet, so the old name must not be claimed again.
        /// </summary>
        StaleCaption = 2,
        /// <summary>
        /// The cached localized sentence no longer fits the caption: the language probably changed, so the sentence
        /// (and the generic word that came with it) has to be re-read.
        /// </summary>
        SentenceMismatch = 3,
    }

    /// <summary>Everything the host decision may look at, gathered by the caller.</summary>
    public readonly struct PasteHostInputs
    {
        public PasteHostInputs(bool verified, ulong lobbyId, string sentence, string caption, string genericWord,
            string lastCarvedCaption, ulong lastCarvedId)
        {
            Verified = verified;
            LobbyId = lobbyId;
            Sentence = sentence;
            Caption = caption;
            GenericWord = genericWord;
            LastCarvedCaption = lastCarvedCaption;
            LastCarvedId = lastCarvedId;
        }

        /// <summary>The page itself reports a verified clipboard lobby for this very button.</summary>
        public bool Verified { get; }

        /// <summary>The lobby id the page verified, or 0.</summary>
        public ulong LobbyId { get; }

        /// <summary>Localization text 10 with its single <c>{0}</c>, or null when unreadable right now.</summary>
        public string Sentence { get; }

        /// <summary>The caption the game itself wrote on the button, or null.</summary>
        public string Caption { get; }

        /// <summary>The game's own word for "a lobby" (text 11), or null.</summary>
        public string GenericWord { get; }

        /// <summary>The caption the previous successful carve used, or null.</summary>
        public string LastCarvedCaption { get; }

        /// <summary>The lobby id that previous carve belonged to, or 0.</summary>
        public ulong LastCarvedId { get; }
    }

    /// <summary>
    /// The whole host decision, kept free of the game so every state change is regression tested.
    /// <para>Order matters: verification first, then the caption, then the sentence. A page that dropped its
    /// verified lobby can never keep showing the previous owner's name, and a caption that was carved for another
    /// lobby id is never re-claimed just because the game has not rewritten it yet.</para>
    /// </summary>
    public static class PasteHostDecision
    {
        /// <summary>Convenience overload without the stale-caption memory.</summary>
        public static PasteHost Decide(bool verified, string sentence, string caption, string genericWord)
            => Decide(verified, sentence, caption, genericWord, out _);

        /// <summary>Convenience overload without the stale-caption memory.</summary>
        public static PasteHost Decide(bool verified, string sentence, string caption, string genericWord, out bool carved)
        {
            PasteHost host = Decide(new PasteHostInputs(verified, 0, sentence, caption, genericWord, null, 0), out PasteHostOutcome outcome);
            carved = outcome == PasteHostOutcome.Carved;
            return host;
        }

        /// <summary>The full decision, reporting why it ended the way it did.</summary>
        public static PasteHost Decide(PasteHostInputs inputs, out PasteHostOutcome outcome)
        {
            outcome = PasteHostOutcome.NoName;
            string fallback = string.IsNullOrWhiteSpace(inputs.GenericWord) ? null : inputs.GenericWord;
            PasteHost Generic() => fallback == null ? PasteHost.Missing : PasteHost.Of(fallback);

            if (!inputs.Verified) return Generic();
            if (string.IsNullOrEmpty(inputs.Caption)) return PasteHost.Missing;

            if (inputs.Sentence == null)
            {
                // The ruler is not readable right now: keep the prefix and the game's own generic word.
                return Generic();
            }

            // The caption is still the unexpanded sentence: the ruler fits, there is simply no name in it yet, so
            // this is not a sign that the sentence itself went stale.
            if (string.Equals(inputs.Sentence, inputs.Caption, StringComparison.Ordinal))
            {
                outcome = PasteHostOutcome.NoName;
                return Generic();
            }

            if (!PasteHostToken.TrySplit(inputs.Sentence, inputs.Caption, out string carved))
            {
                // The sentence no longer describes this caption in any shape: the language changed on the game's
                // side, so the caller has to read the sentence (and the word that came with it) again instead of
                // showing a stale one.
                outcome = PasteHostOutcome.SentenceMismatch;
                return Generic();
            }
            // The sentence fits and its slot holds nothing: the game has written the sentence without a name into it.
            // That is not a language change, and reading the table again cannot change the answer.
            if (!PasteHostToken.IsName(carved)) return Generic();

            // The same caption that was already carved for another lobby id: the game has not written the new one
            // yet, so this text still belongs to the previous lobby and must not be shown as the new host.
            if (inputs.LastCarvedCaption != null
                && string.Equals(inputs.LastCarvedCaption, inputs.Caption, StringComparison.Ordinal)
                && inputs.LastCarvedId != 0
                && inputs.LobbyId != inputs.LastCarvedId)
            {
                outcome = PasteHostOutcome.StaleCaption;
                return Generic();
            }

            outcome = PasteHostOutcome.Carved;
            return PasteHost.Of(carved);
        }
    }

    /// <summary>
    /// Expands <c>%Native%</c>, <c>%Host%</c> and <c>{0}</c> in one left-to-right pass.
    /// <para>Single pass is the whole point: a name or a native caption that happens to contain a token or a brace
    /// is inserted verbatim and never interpreted again. No <c>string.Format</c> touches the player's text either,
    /// so braces they typed for their own reasons survive untouched.</para>
    /// </summary>
    public static class MenuTextHostExpansion
    {
        /// <summary>
        /// The text to write, or null when the game's own caption must stay.
        /// </summary>
        /// <param name="enabled">The menu section switch.</param>
        /// <param name="configured">The player's value for this channel.</param>
        /// <param name="nativeText">The caption the game currently shows, or null when it cannot be read.</param>
        /// <param name="hostText">The name to insert, or null when it is not available on this pass.</param>
        public static string Resolve(bool enabled, string configured, string nativeText, string hostText)
        {
            if (!enabled) return null;
            if (string.IsNullOrEmpty(configured)) return null;
            if (configured.Trim().Length == 0) return null;

            bool usesHost = PasteHostToken.Uses(configured);
            bool usesNative = configured.IndexOf(MenuTextCatalog.NativeToken, StringComparison.Ordinal) >= 0;
            if (!usesHost && !usesNative) return configured;

            // Never write half a text: a token that cannot be expanded leaves the game's own caption in place.
            if (usesNative && nativeText == null) return null;
            if (usesHost && hostText == null) return null;

            var text = new StringBuilder(configured.Length + 32);
            int i = 0;
            while (i < configured.Length)
            {
                if (At(configured, i, MenuTextCatalog.NativeToken))
                {
                    text.Append(nativeText);
                    i += MenuTextCatalog.NativeToken.Length;
                    continue;
                }
                if (At(configured, i, PasteHostToken.Token))
                {
                    text.Append(hostText);
                    i += PasteHostToken.Token.Length;
                    continue;
                }
                if (At(configured, i, PasteHostToken.Slot))
                {
                    text.Append(hostText);
                    i += PasteHostToken.Slot.Length;
                    continue;
                }
                text.Append(configured[i]);
                i++;
            }
            return text.ToString();
        }

        private static bool At(string text, int index, string token)
            => index + token.Length <= text.Length
               && string.CompareOrdinal(text, index, token, 0, token.Length) == 0;
    }
}
