using System;
using BepInEx.Logging;
using CustomLobbyCode.Core;
using UnityEngine;

namespace CustomLobbyCode
{
    /// <summary>
    /// One click on the native copy button: read the game, format, decide, and write at most once.
    /// The decision itself lives in <see cref="PressPolicy"/> so it is regression tested without the game.
    /// </summary>
    internal sealed class CopyService
    {
        private readonly LobbyCodeSettingsStore _store;
        private readonly RundownIndexCache _index;
        private readonly ManualLogSource _log;
        private string _lastState = string.Empty;
        private bool _indexWarned;

        public CopyService(string configPath, ManualLogSource log)
        {
            _store = new LobbyCodeSettingsStore(configPath);
            _log = log;
            _index = new RundownIndexCache(
                () => RundownIndex.Scan(new[] { BepInEx.Paths.PluginPath }),
                TimeSpan.FromSeconds(60));
        }

        public LobbyCodeSettingsStore Store => _store;

        /// <summary>
        /// Runs the pipeline for one press that <see cref="CopyButtonLocator"/> already recognised as the game's
        /// copy button: read the game, format, decide, and write at most once. The decision itself lives in
        /// <see cref="PressPolicy"/> so the wiring rules are regression tested without the game.
        /// </summary>
        public CopyAttempt Execute()
        {
            // Re-resolved on every press so an edited template file applies to the very next press.
            LobbyCodeResolution resolution = _store.Resolve();
            _index.MaxAge = TimeSpan.FromSeconds(Math.Max(1.0, resolution.Settings.RundownIndexCacheSeconds));
            RundownIndex index = _index.Get();
            if (!_indexWarned && index.Warnings.Count > 0)
            {
                _indexWarned = true;
                _log?.LogWarning("Rundown index warnings: " + string.Join(" | ", index.Warnings));
            }

            LobbySnapshot snapshot = GameProbe.ReadSnapshot();
            RundownAttribution attribution = RundownAttributionPolicy.Attribute(snapshot, index.Declarations);
            LobbyFormatResult formatted = LobbyFormatter.Format(
                resolution.Template, snapshot, attribution, resolution.Settings.ResolveRundownToken);

            string clipboard = null;
            try { clipboard = GUIUtility.systemCopyBuffer; }
            catch (Exception) { }

            // Identity was established before this call, so the click belongs to the plugin; everything after this
            // point only decides whether the clipboard is written or left alone.
            CopyAttempt attempt = PressPolicy.Decide(true, formatted, clipboard);
            if (attempt.ShouldWrite)
            {
                try
                {
                    GUIUtility.systemCopyBuffer = attempt.Text;
                }
                catch (Exception ex)
                {
                    _log?.LogWarning("Clipboard write failed (" + ex.GetType().Name
                                     + "); the game's own copy is left untouched.");
                    // Not consumed: the press falls through to the vanilla callback, so the user still gets a code.
                    return new CopyAttempt(CopyAttemptKind.ClipboardFailed, string.Empty);
                }
            }

            LogOutcome(attempt, attribution, resolution, formatted);
            return attempt;
        }

        /// <summary>
        /// The Shift path: write the bare lobby code instead of the template, so the game's own clipboard join
        /// button can use it. Nothing else is read — no template file, no rundown index, no attribution — so a
        /// broken template or an unattributable map package still yields a usable code.
        /// <para>The id comes from the same place the formatted path takes it from
        /// (<c>SNet.Lobby.Identifier.ID</c>, gated on <c>SNet.IsInLobby</c>), and is written in its canonical
        /// invariant decimal form. An identical clipboard is still consumed, exactly like the formatted path.</para>
        /// </summary>
        public CopyAttempt ExecuteRawLobbyId()
        {
            string lobbyId = null;
            try { lobbyId = GameProbe.ReadLobbyIdText(); }
            catch (Exception) { lobbyId = null; }

            // No usable id: not consumed, so the game's own copy runs and the press is never lost.
            if (!RawLobbyIdCopy.TryNormalize(lobbyId, out string bare))
                return new CopyAttempt(CopyAttemptKind.NoLobbyId, string.Empty);

            string clipboard = null;
            try { clipboard = GUIUtility.systemCopyBuffer; }
            catch (Exception) { }

            bool identical = string.Equals(clipboard, bare, StringComparison.Ordinal);
            CopyAttempt attempt = identical
                ? new CopyAttempt(CopyAttemptKind.IdenticalClipboard, bare)
                : new CopyAttempt(CopyAttemptKind.Wrote, bare);

            if (attempt.ShouldWrite)
            {
                try { GUIUtility.systemCopyBuffer = bare; }
                catch (Exception ex)
                {
                    _log?.LogWarning("Clipboard write failed (" + ex.GetType().Name
                                     + "); the game's own copy is left untouched.");
                    return new CopyAttempt(CopyAttemptKind.ClipboardFailed, string.Empty);
                }
            }

            LogRawOutcome(attempt);
            return attempt;
        }

        /// <summary>Content free logging: no template text, no clipboard content, no lobby id.</summary>
        private void LogOutcome(CopyAttempt attempt, RundownAttribution attribution, LobbyCodeResolution resolution, LobbyFormatResult formatted)
        {
            if (_log == null) return;
            if (!resolution.Settings.LogCopyResult) return;
            if (attempt.Consumed)
            {
                bool nativePaste = NativePasteCheck.Recognises(attempt.Text);
                string state = attempt.Kind + "|" + attempt.Text.Length + "|" + attribution.Kind + "|" + resolution.Status
                               + "|" + (resolution.IsOwnConfig ? "own cfg" : "built-in default")
                               + "|" + formatted.UnresolvedTokens.Count + "|" + resolution.Detail + "|" + nativePaste;
                if (string.Equals(state, _lastState, StringComparison.Ordinal)) return;
                _lastState = state;
                _log.LogInfo("Copy button consumed: " + attempt.Kind
                             + ", " + attempt.Text.Length + " chars"
                             + ", rundown=" + attribution.Kind
                             + ", template=" + resolution.Status
                             + ", source=" + (resolution.IsOwnConfig ? "own cfg" : "built-in default")
                             + ", unresolved=" + formatted.UnresolvedTokens.Count
                             + ", nativePaste=" + (nativePaste ? "recognised" : "not a bare lobby id")
                             + ", detail=" + resolution.Detail);
                return;
            }

            string passthrough = attempt.Kind.ToString();
            if (string.Equals(passthrough, _lastState, StringComparison.Ordinal)) return;
            _lastState = passthrough;
            _log.LogInfo("Copy button not consumed (" + attempt.Kind + "); the game's own copy runs unchanged."
                         + (resolution.Detail.Length == 0 ? string.Empty : " detail=" + resolution.Detail));
        }

        /// <summary>
        /// Content free on purpose: the bare path writes one number, and this line carries no code, no template and
        /// no clipboard content — only the outcome, the length and whether the game's own check would accept it.
        /// </summary>
        private void LogRawOutcome(CopyAttempt attempt)
        {
            if (_log == null) return;
            bool recognised = NativePasteCheck.Recognises(attempt.Text);
            string state = "raw|" + attempt.Kind + "|" + attempt.Text.Length + "|" + recognised;
            if (string.Equals(state, _lastState, StringComparison.Ordinal)) return;
            _lastState = state;
            _log.LogInfo("Copy button consumed (bare lobby id): " + attempt.Kind
                         + ", " + attempt.Text.Length + " chars"
                         + ", nativePaste=" + (recognised ? "recognised" : "not a bare lobby id"));
        }
    }
}
