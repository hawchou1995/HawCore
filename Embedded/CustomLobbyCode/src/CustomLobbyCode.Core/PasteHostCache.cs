using System;

namespace CustomLobbyCode.Core
{
    /// <summary>
    /// Everything the host cache needs from the game, so the caching rules can be regression tested off the game.
    /// </summary>
    public interface IPasteHostSource
    {
        /// <summary>
        /// The verified flag and lobby id of the page that owns this very button. False when there is no such page,
        /// no such button, or the pointer is no longer that button's.
        /// </summary>
        bool TryReadPage(long buttonPointer, out bool verified, out ulong lobbyId);

        /// <summary>
        /// Localization text 10, with its single <c>{0}</c>, or null when the table cannot be read right now.
        /// Called every time the cache decides the text has to be looked at again — never cached by the source.
        /// </summary>
        string ReadSentence();

        /// <summary>The game's own word for "a lobby" (text 11), or null when it cannot be read right now.</summary>
        string ReadGenericWord();
    }

    /// <summary>
    /// Decides when the two localized texts have to be read again, and what name to show right now.
    ///
    /// <para>Why a cache at all: the reconcile pass runs on every frame for every located button, so reading the
    /// localization table every time would be a permanent per-frame interop cost. Why so careful: text 10 (the
    /// sentence the game formats) and text 11 (its word for "a lobby") come from one table and change together with
    /// the language, so a cached pair can go stale at any moment — and a stale pair means showing the previous
    /// language's word on a button the player is about to press.</para>
    ///
    /// <para>Rules: a result is reused only while the button pointer, the caption, the verified flag and the lobby id
    /// are unchanged, both texts are in hand, and nothing is left to probe. A caption that stops fitting the cached
    /// sentence is the signal that the language changed: both texts are dropped and read again <b>inside the same
    /// pass</b>, so the previous language is never shown for a frame. A read that produced nothing is retried — at
    /// once the first time, then on a bounded back-off — and never remembered as a permanent no.</para>
    /// </summary>
    public sealed class PasteHostCache
    {
        /// <summary>Back-off after repeated failed table reads.</summary>
        private static readonly long RetryTicks = TimeSpan.TicksPerSecond * 2;

        /// <summary>How many passes in a row a caption that fits no sentence is re-checked before backing off.</summary>
        private const int ProbeStreak = 2;

        private readonly IPasteHostSource _source;
        private readonly Func<long> _clock;

        private string _sentence;
        private string _generic;

        private bool _hasLast;
        private long _lastPointer;
        private string _lastCaption;
        private bool _lastVerified;
        private ulong _lastId;
        private PasteHost _last = PasteHost.Missing;

        /// <summary>Caption and lobby id of the last successful carve, i.e. which lobby that text was written for.</summary>
        private string _carvedCaption;
        private ulong _carvedId;

        /// <summary>Consecutive passes whose text reads produced nothing.</summary>
        private int _missStreak;

        /// <summary>Consecutive passes whose caption fits no freshly read sentence.</summary>
        private int _mismatchStreak;

        /// <summary>True while the table is being looked at again on every pass.</summary>
        private bool _probe;

        /// <summary>Earliest tick another table read is allowed.</summary>
        private long _retryAt;

        public PasteHostCache(IPasteHostSource source, Func<long> clock = null)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _clock = clock ?? (() => DateTime.UtcNow.Ticks);
        }

        /// <summary>
        /// The name to show right now. Unverified, unreadable or stale answers use the game's own generic word so a
        /// configured prefix still reads correctly — never the previous owner's name.
        /// </summary>
        /// <param name="buttonPointer">Native identity of the button being reconciled; must be non-zero.</param>
        /// <param name="nativeCaption">The caption the game itself wrote there (never this plugin's own text).</param>
        public PasteHost Read(long buttonPointer, string nativeCaption)
        {
            if (!_source.TryReadPage(buttonPointer, out bool verified, out ulong lobbyId))
            {
                // No page, no button or a button that is no longer this page's: nothing to compare against, and a
                // stale binding must never keep claiming a name.
                _hasLast = false;
                _probe = false;
                _missStreak = 0;
                _mismatchStreak = 0;
                return _last = PasteHost.Missing;
            }

            long now = _clock();
            bool sameInputs = _hasLast
                              && buttonPointer == _lastPointer
                              && verified == _lastVerified
                              && lobbyId == _lastId
                              && string.Equals(nativeCaption, _lastCaption, StringComparison.Ordinal);

            // Same button, same caption, same verification. Two reasons to answer from memory, and exactly one reason
            // not to: a recheck is owed whenever the back-off has not run out yet, and once it has run out the table
            // must be looked at again — otherwise a caption the game wrote before the table switched would keep the
            // fallback word for that button forever.
            if (sameInputs && now < _retryAt) return _last;
            // Stable state: both texts in hand, nothing left to probe, no recheck owed. This is the path that must not
            // touch the localization table at all.
            if (sameInputs && _retryAt == 0 && _sentence != null && _generic != null && !_probe) return _last;

            _hasLast = true;
            _lastPointer = buttonPointer;
            _lastCaption = nativeCaption;
            _lastVerified = verified;
            _lastId = lobbyId;
            _retryAt = 0;
            _probe = false;

            // Every pass that gets this far reads both texts again: either the inputs changed (a new caption, a new
            // verification, a new lobby, another button — the language can only have changed together with them, and
            // nothing waits for a back-off earned on the previous inputs), or a recheck came due because the last
            // answer was built on a sentence that did not fit. Both texts are two dictionary lookups, so the cost is
            // paid only on frames where something can actually have changed.
            _sentence = null;
            _generic = null;

            PasteHost decided = Decide(verified, lobbyId, nativeCaption, out PasteHostOutcome outcome);

            if (outcome == PasteHostOutcome.SentenceMismatch)
            {
                // The cached sentence no longer fits the caption the game wrote: the language changed on the game's
                // side, and both texts come from the same table. Re-read them inside this very pass — answering with
                // the previously read generic word here is exactly the defect this guards against.
                _sentence = null;
                _generic = null;
                _mismatchStreak++;
                _probe = _mismatchStreak <= ProbeStreak;
                decided = Decide(verified, lobbyId, nativeCaption, out outcome);
                if (outcome != PasteHostOutcome.SentenceMismatch) _mismatchStreak = 0;
            }
            else
            {
                _mismatchStreak = 0;
            }

            if (outcome == PasteHostOutcome.Carved)
            {
                _carvedCaption = nativeCaption;
                _carvedId = lobbyId;
            }

            // A read that produced nothing, or a caption that fits no sentence even after a fresh read: retry on a
            // bounded, rate-limited schedule instead of every frame or never.
            bool missingText = _sentence == null || _generic == null;
            _missStreak = missingText ? _missStreak + 1 : 0;
            if (missingText)
            {
                if (_missStreak > 1) _retryAt = now + RetryTicks;
            }
            else if (outcome == PasteHostOutcome.SentenceMismatch && !_probe)
            {
                _retryAt = now + RetryTicks;
            }

            return _last = decided;
        }

        /// <summary>One decision pass over the texts currently in hand.</summary>
        private PasteHost Decide(bool verified, ulong lobbyId, string caption, out PasteHostOutcome outcome)
            => PasteHostDecision.Decide(
                new PasteHostInputs(verified, lobbyId, Sentence(), caption, GenericWord(), _carvedCaption, _carvedId),
                out outcome);

        /// <summary>The sentence, read from the source only when the cache does not hold a usable one.</summary>
        private string Sentence()
        {
            if (_sentence != null) return _sentence;
            string value = _source.ReadSentence();
            if (!string.IsNullOrEmpty(value) && value.IndexOf(PasteHostToken.Slot, StringComparison.Ordinal) >= 0)
                _sentence = value;
            return _sentence;
        }

        /// <summary>The game's own word for "a lobby", read under the same rule.</summary>
        private string GenericWord()
        {
            if (_generic != null) return _generic;
            string value = _source.ReadGenericWord();
            if (!string.IsNullOrEmpty(value)) _generic = value;
            return _generic;
        }
    }
}
