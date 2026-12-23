using System;

namespace CustomLobbyCode.Core
{
    /// <summary>Outcome of one click on the game's "copy lobby id" button.</summary>
    public enum CopyAttemptKind
    {
        /// <summary>The clicked item is not the copy button of the current page: leave the game alone.</summary>
        NotCopyButton = 0,
        /// <summary>Copy button, but the game exposes no lobby id (not in a lobby / unavailable): pass through.</summary>
        NoLobbyId = 1,
        /// <summary>Copy button, but the template is unusable: pass through.</summary>
        NoTemplate = 2,
        /// <summary>Copy button, formatted text equals what the clipboard already holds: consume without writing.</summary>
        IdenticalClipboard = 3,
        /// <summary>Copy button, formatted text written to the clipboard once.</summary>
        Wrote = 4,
        /// <summary>
        /// Copy button, template and lobby id were usable but the clipboard write threw: not consumed, so the
        /// game's own copy runs and the press is never silently lost. Reported as its own kind because it is a
        /// different fault from an unusable template.
        /// </summary>
        ClipboardFailed = 5,
    }

    public sealed class CopyAttempt
    {
        public CopyAttempt(CopyAttemptKind kind, string text)
        {
            Kind = kind;
            Text = text ?? string.Empty;
        }

        public CopyAttemptKind Kind { get; }
        public string Text { get; }

        /// <summary>
        /// True when this press belongs to the plugin: the click must not reach the vanilla callback or another
        /// mod's callback, so exactly one writer runs. An identical clipboard still counts as consumed, otherwise a
        /// stale callback would write the bare code back over the formatted text.
        /// </summary>
        public bool Consumed => Kind == CopyAttemptKind.Wrote || Kind == CopyAttemptKind.IdenticalClipboard;

        /// <summary>True only when the clipboard must be written (identical content is left untouched).</summary>
        public bool ShouldWrite => Kind == CopyAttemptKind.Wrote;

        public override string ToString() => Kind + (Text.Length == 0 ? string.Empty : " (" + Text.Length + " chars)");
    }

    /// <summary>
    /// Decides, without touching the game, whether a press on the native copy button is consumed by the plugin.
    /// Kept pure so the wiring rules (other buttons, missing lobby, unusable template, identical clipboard) are
    /// regression tested outside the game.
    /// </summary>
    public static class PressPolicy
    {
        public static CopyAttempt Decide(bool isCopyButton, LobbyFormatResult formatted, string currentClipboard)
        {
            if (!isCopyButton) return new CopyAttempt(CopyAttemptKind.NotCopyButton, string.Empty);
            if (formatted == null) return new CopyAttempt(CopyAttemptKind.NoTemplate, string.Empty);

            switch (formatted.Outcome)
            {
                case CopyOutcome.Ready:
                    bool identical = string.Equals(currentClipboard, formatted.Text, StringComparison.Ordinal);
                    return new CopyAttempt(identical ? CopyAttemptKind.IdenticalClipboard : CopyAttemptKind.Wrote, formatted.Text);
                case CopyOutcome.NoLobbyId:
                    return new CopyAttempt(CopyAttemptKind.NoLobbyId, string.Empty);
                default:
                    return new CopyAttempt(CopyAttemptKind.NoTemplate, string.Empty);
            }
        }
    }

    /// <summary>
    /// Identity rule for the press hook: only the game's own "copy lobby id" button of the page that is live
    /// right now may be claimed. Pointers are native object identities (0 = unresolved), so a stale page, a
    /// destroyed object or any other CellMenu button can never be mistaken for the copy button.
    /// </summary>
    public static class CopyButtonGate
    {
        public static bool IsCopyButton(long pressed, long loadoutCopyButton, long settingsCopyButton)
            => pressed != 0 && (pressed == loadoutCopyButton || pressed == settingsCopyButton);

        /// <summary>
        /// Same rule plus the button's own enabled state. <paramref name="buttonEnabled"/> is the state the game
        /// itself gates the press on (a disabled CM_Item has its click collider switched off); <c>null</c> means
        /// "cannot be read" and stays permissive on purpose, so an unknown signal never blocks a normal page or
        /// gamepad click. Only a positive "this button is disabled" reading refuses the takeover, and then the
        /// native body decides on its own.
        /// </summary>
        public static bool IsCopyButton(long pressed, long loadoutCopyButton, long settingsCopyButton, bool? buttonEnabled)
            => buttonEnabled != false && IsCopyButton(pressed, loadoutCopyButton, settingsCopyButton);
    }
}
