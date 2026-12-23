using System;
using System.Collections.Generic;
using System.Text;

namespace RandomLevel.Core
{
    /// <summary>
    /// Shuffle bag: every level in the pool is handed out once before any level is handed out twice, and a
    /// new cycle never starts with the level that closed the previous one (when the pool has more than one
    /// entry). The bag never records anything itself - history is written only after the game confirmed
    /// the change (see <see cref="LevelHistory"/>).
    /// </summary>
    public sealed class ShuffleBag
    {
        private readonly List<string> _queue = new List<string>();
        private readonly Random _random;
        private string _poolSignature = string.Empty;
        private string _last;

        public ShuffleBag() : this(Environment.TickCount) { }

        public ShuffleBag(int seed)
        {
            _random = new Random(seed);
        }

        /// <summary>The level the bag handed out last, or null.</summary>
        public string Last => _last;

        /// <summary>How many levels are left in the current cycle.</summary>
        public int Remaining => _queue.Count;

        /// <summary>True when the bag still knows the pool it was filled from.</summary>
        public bool Matches(IReadOnlyList<string> pool) => Signature(pool) == _poolSignature;
        /// <summary>
        /// Puts a level back at the head of the current cycle. Used when the game refused the change or never
        /// confirmed it: the level is retried on the next press instead of being lost for the rest of the cycle.
        /// Nothing is recorded here - history is written only for a confirmed change.
        /// </summary>
        public void Requeue(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            _queue.RemoveAll(entry => string.Equals(entry, id, StringComparison.Ordinal));
            _queue.Insert(0, id);
            // A deliberate retry must not be skipped by the immediate-repeat guard.
            if (string.Equals(_last, id, StringComparison.Ordinal)) _last = null;
        }

        /// <summary>
        /// Puts a level that the game <b>refused</b> back at the end of the cycle instead of in front of it: the next
        /// press draws a different level first, so one unusable target cannot be re-drawn on every press for ever.
        /// The level is not lost - it comes back after the rest of the cycle - and nothing is recorded.
        /// </summary>
        public void RequeueDeferred(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            _queue.RemoveAll(entry => string.Equals(entry, id, StringComparison.Ordinal));
            _queue.Add(id);
            if (string.Equals(_last, id, StringComparison.Ordinal)) _last = null;
        }

        /// <summary>
        /// Next level for <paramref name="pool"/>. <paramref name="recent"/> is the applied history (most
        /// recent first); levels inside <paramref name="avoidWindow"/> of it are skipped while the current
        /// cycle still has an alternative, so a recycled bag does not immediately replay what the player
        /// just played.
        /// </summary>
        public string Next(IReadOnlyList<string> pool, IReadOnlyList<string> recent, int avoidWindow, bool avoidRepeats)
        {
            if (pool == null || pool.Count == 0) return null;

            string signature = Signature(pool);
            if (signature != _poolSignature)
            {
                _poolSignature = signature;
                _queue.Clear();
                _last = null;
            }
            HashSet<string> avoid = BuildAvoidSet(pool, recent, avoidWindow, avoidRepeats);

            // A fresh cycle is filled *before* the choice, so the first draw of a cycle obeys the same soft window
            // as every other draw (a cycle boundary must not be an escape hatch from it).
            if (_queue.Count == 0) Refill(pool, avoidRepeats);

            // Prefer a candidate outside the avoid window; when every level left is inside it, take the oldest
            // entry - a soft window never stalls the bag and never outranks an empty queue.
            int chosen = 0;
            for (int i = 0; i < _queue.Count; i++)
            {
                if (!avoid.Contains(_queue[i]))
                {
                    chosen = i;
                    break;
                }
            }

            string picked = _queue[chosen];
            _queue.RemoveAt(chosen);
            if (avoidRepeats && pool.Count > 1 && picked == _last && _queue.Count > 0)
            {
                // Immediate repeat is not allowed: swap with the first candidate that is not itself avoided.
                int pick = 0;
                for (int i = 0; i < _queue.Count; i++)
                {
                    if (!avoid.Contains(_queue[i]))
                    {
                        pick = i;
                        break;
                    }
                }
                string substitute = _queue[pick];
                _queue.RemoveAt(pick);
                _queue.Add(picked);
                picked = substitute;
            }
            _last = picked;
            return picked;
        }

        private void Refill(IReadOnlyList<string> pool, bool avoidRepeats)
        {
            _queue.Clear();
            for (int i = 0; i < pool.Count; i++) _queue.Add(pool[i]);

            // Fisher-Yates over the queue.
            for (int i = _queue.Count - 1; i > 0; i--)
            {
                int j = _random.Next(i + 1);
                string swap = _queue[i];
                _queue[i] = _queue[j];
                _queue[j] = swap;
            }

            if (avoidRepeats && _queue.Count > 1 && _last != null && _queue[0] == _last)
            {
                // A recycled cycle must not start with the level that closed the previous one.
                int j = 1 + _random.Next(_queue.Count - 1);
                string swap = _queue[0];
                _queue[0] = _queue[j];
                _queue[j] = swap;
            }
        }

        private static HashSet<string> BuildAvoidSet(IReadOnlyList<string> pool, IReadOnlyList<string> recent,
            int avoidWindow, bool avoidRepeats)
        {
            var avoid = new HashSet<string>(StringComparer.Ordinal);
            if (!avoidRepeats || recent == null || pool == null || avoidWindow <= 0) return avoid;

            // A single-level pool has nothing to avoid (it must always draw). Two levels can still avoid the one
            // level that was just applied: with only two entries that is exactly the immediate-repeat rule, so
            // nothing is pinned beyond what the game already guaranteed. From three levels up the window may be
            // deeper, but must always leave two levels drawable - with the 7-level pool of the reported log an
            // AvoidRecent of 8 avoided six of the seven and "the first non-avoided entry" was the same single
            // level in every cycle, which is how five identical seven-level cycles appeared in a row.
            if (pool.Count < 2) return avoid;
            int room = pool.Count >= 3 ? pool.Count - 2 : 1;
            int take = Math.Min(Math.Min(avoidWindow, recent.Count), room);
            for (int i = 0; i < take; i++)
            {
                if (recent[i] != null) avoid.Add(recent[i]);
            }
            return avoid;
        }

        private static string Signature(IReadOnlyList<string> pool)
        {
            var builder = new StringBuilder();
            builder.Append(pool.Count);
            for (int i = 0; i < pool.Count; i++)
            {
                builder.Append('|').Append(pool[i]);
            }
            return builder.ToString();
        }
    }
}
