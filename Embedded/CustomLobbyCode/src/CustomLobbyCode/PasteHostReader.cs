using System;
using CellMenu;
using CustomLobbyCode.Core;
using Localization;

namespace CustomLobbyCode
{
    /// <summary>
    /// Reads the name the game itself put on its own clipboard join button, and hands the caching rules to
    /// <see cref="PasteHostCache"/> (pure, regression tested without the game).
    ///
    /// The game's <c>CheckClipboard</c> verifies the clipboard lobby and then writes
    /// <c>Localization.Text.Format(10, …)</c> onto that button; when the verification is dropped it clears its own
    /// flags and only touches visibility, leaving whatever caption was there. So the caption alone is never proof of
    /// a name: the page's own verified state and lobby id are read first, straight through the typed interop members
    /// (no reflection), and only then is the caption consulted.
    ///
    /// This class only supplies the three reads; it caches nothing itself, so every retry the cache asks for is a
    /// real read of the game and no second cache can hide a language change.
    ///
    /// Read-only, main thread only, and it asks Steam, the clipboard and the player list for nothing.
    /// </summary>
    internal sealed class PasteHostReader : IPasteHostSource
    {
        /// <summary>Localization text id of the sentence the native button formats: "…{0}…".</summary>
        private const uint JoinSentenceTextId = 10;

        /// <summary>Localization text id of the game's own word for "a lobby".</summary>
        private const uint GenericLobbyTextId = 11;

        private readonly PasteHostCache _cache;

        public PasteHostReader()
        {
            _cache = new PasteHostCache(this);
        }

        /// <summary>
        /// The name to show right now. Unverified, unreadable or stale answers use the game's own generic word so a
        /// configured prefix still reads correctly — never the previous owner's name.
        /// </summary>
        /// <param name="buttonPointer">Native identity of the button being reconciled; must be non-zero.</param>
        /// <param name="nativeCaption">The caption the game itself wrote there (never this plugin's own text).</param>
        public PasteHost Read(long buttonPointer, string nativeCaption) => _cache.Read(buttonPointer, nativeCaption);

        /// <summary>
        /// The verified flag and lobby id of the page that owns this very button. A pointer that is zero or no longer
        /// the page's own button answers false, so a stale binding can never claim a name.
        /// </summary>
        bool IPasteHostSource.TryReadPage(long buttonPointer, out bool verified, out ulong lobbyId)
        {
            verified = false;
            lobbyId = 0;
            if (buttonPointer == 0) return false;
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                CM_PageRundown_New page = layer == null ? null : layer.PageRundownNew;
                if (page == null) return false;

                CM_Item button = page.m_pasteServerIdButton;
                if (button == null || button.WasCollected) return false;
                if (button.Pointer.ToInt64() != buttonPointer) return false;

                lobbyId = page.m_verifiedPastedLobbyId;
                verified = page.m_hasVerifiedPastedLobby && lobbyId != 0;
                return true;
            }
            catch (Exception) { return false; }
        }

        /// <summary>Localization text 10 with its single <c>{0}</c>, or null when it is not usable right now.</summary>
        string IPasteHostSource.ReadSentence()
        {
            try
            {
                return Text.Get(JoinSentenceTextId);
            }
            catch (Exception) { return null; }
        }

        /// <summary>The game's own word for "a lobby" (text 11), or null when it is not usable right now.</summary>
        string IPasteHostSource.ReadGenericWord()
        {
            try
            {
                return Text.Get(GenericLobbyTextId);
            }
            catch (Exception) { return null; }
        }
    }
}
