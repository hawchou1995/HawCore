using System;

namespace RandomLevel.Core
{
    /// <summary>A short caption shown instead of the button's label, and when it ends.</summary>
    public readonly struct FeedbackState
    {
        /// <summary>Reason text, or null when the configured label is shown.</summary>
        public readonly string Text;

        /// <summary><c>Time.unscaledTime</c> deadline of <see cref="Text"/>; 0 when there is none.</summary>
        public readonly float Until;

        public FeedbackState(string text, float until)
        {
            Text = text;
            Until = until;
        }

        public bool Active => !string.IsNullOrEmpty(Text);

        public override string ToString()
        {
            return Active ? "'" + Text + "' until " + Until.ToString("0.##") : "<label>";
        }
    }

    /// <summary>
    /// The feedback/label state of one injected button, kept pure so the two defects that produced "the button says
    /// 已随机 forever" are regression-tested:
    ///
    /// <list type="bullet">
    /// <item>the short reason has to <b>expire</b> - the caption returns to the configured label, not to whatever the
    /// flash replaced;</item>
    /// <item>the caption that is written back is the <b>currently configured</b> label, so a label edited (hot reload)
    /// while a reason is showing still wins when the reason expires;</item>
    /// <item>a write only happens when the text actually differs, so the main-thread tick does not rewrite the same
    /// TMP text 2x/s (and cannot fight a clone swap that already applied it).</item>
    /// </list>
    /// </summary>
    public static class EntryFeedback
    {
        /// <summary>How long a reason stays on the button.</summary>
        public const float DefaultSeconds = 3f;

        /// <summary>Shortest accepted flash (a caller passing 0 still gets a readable caption).</summary>
        public const float MinimumSeconds = 0.5f;

        public static FeedbackState Start(string text, float now, float seconds = DefaultSeconds)
        {
            if (string.IsNullOrEmpty(text)) return default;
            return new FeedbackState(text, now + Math.Max(MinimumSeconds, seconds));
        }

        /// <summary>True when this state has run out at <paramref name="now"/>.</summary>
        public static bool Expired(FeedbackState state, float now)
        {
            return state.Active && now >= state.Until;
        }

        /// <summary>
        /// What the button should read at <paramref name="now"/>: the reason while it is live, otherwise the label
        /// the config currently says (never a stale copy taken when the flash started).
        /// </summary>
        public static string Resolve(FeedbackState state, float now, string configured)
        {
            if (state.Active && now < state.Until) return state.Text;
            return configured ?? string.Empty;
        }

        /// <summary>
        /// True when <paramref name="wanted"/> still has to be written: the last text we wrote differs, or nothing was
        /// written yet. Ordinal, because the caption is what the player reads.
        /// </summary>
        public static bool NeedsWrite(string applied, string wanted)
        {
            if (wanted == null) wanted = string.Empty;
            if (applied == null) return wanted.Length > 0;
            return !string.Equals(applied, wanted, StringComparison.Ordinal);
        }

        /// <summary>
        /// How many write attempts one caption text gets at the normal spacing. A live flash writes on every state
        /// change, so an unreachable caption must not turn into a per-frame setter storm - but it must never stop
        /// retrying either (a temporarily unreadable button would otherwise stay stuck for good).
        /// </summary>
        public const int MaxCaptionAttempts = 4;

        /// <summary>After the normal attempts the entry keeps retrying at this low frequency, indefinitely.</summary>
        public const float IdleRetrySeconds = 2f;

        /// <summary>
        /// The text this entry may now consider written. <b>Only</b> a verified read-back advances it. A write that
        /// failed, or a button whose texts cannot be read at all, leaves <paramref name="applied"/> alone: the caption
        /// stays dirty, so the next tick still sees a difference and retries it. Advancing on an unverified write is
        /// exactly the mechanism that left the button stuck on the old text for good.
        /// </summary>
        public static string AdvanceApplied(string applied, string wanted, bool verified)
        {
            return verified ? (wanted ?? string.Empty) : applied;
        }

        /// <summary>
        /// When the next attempt is allowed: a short growing backoff (0.25 / 0.5 / 0.75 / 1 s), then a steady low
        /// frequency. Never infinite silence: a caption that only became unreadable for a while is retried.
        /// </summary>
        public static float CaptionRetryAt(int attempts, float now)
        {
            if (attempts <= 0) return now;
            if (attempts <= MaxCaptionAttempts) return now + 0.25f * attempts;
            return now + IdleRetrySeconds;
        }

    }
}
