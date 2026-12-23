using System;
using System.Collections.Generic;
using System.Text;

namespace RandomLevel.Core
{
    /// <summary>
    /// Applied-level history, most recent first. Only a level the game actually confirmed is recorded, so a
    /// refused or failed press never changes the bag's behaviour.
    /// </summary>
    public sealed class LevelHistory
    {
        private readonly List<string> _entries = new List<string>();
        private int _capacity;

        public LevelHistory(int capacity)
        {
            _capacity = Math.Max(1, capacity);
        }

        public int Count => _entries.Count;

        public IReadOnlyList<string> Entries => _entries;

        /// <summary>
        /// Re-applies a changed capacity while the game is running (config hot reload): the newest entries are
        /// kept and the tail is dropped, so a smaller cap takes effect without a restart.
        /// </summary>
        public void SetCapacity(int capacity)
        {
            _capacity = Math.Max(1, capacity);
            while (_entries.Count > _capacity) _entries.RemoveAt(_entries.Count - 1);
        }

        public void Record(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            _entries.RemoveAll(existing => string.Equals(existing, id, StringComparison.Ordinal));
            _entries.Insert(0, id);
            while (_entries.Count > _capacity) _entries.RemoveAt(_entries.Count - 1);
        }

        public bool Contains(string id) => _entries.Contains(id);

        public string MostRecent => _entries.Count == 0 ? null : _entries[0];

        public string ToText()
        {
            var builder = new StringBuilder();
            builder.AppendLine("# RandomLevel history (most recent first). Written only after the game confirmed a change.");
            for (int i = 0; i < _entries.Count; i++) builder.AppendLine(_entries[i]);
            return builder.ToString();
        }

        /// <summary>Parses <see cref="ToText"/> output; unknown/blank lines are ignored, never invented.</summary>
        public static LevelHistory FromText(string text, int capacity)
        {
            var history = new LevelHistory(capacity);
            if (string.IsNullOrEmpty(text)) return history;
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var parsed = new List<string>();
            foreach (string line in lines)
            {
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed[0] == '#') continue;
                parsed.Add(trimmed);
            }
            // Record() prepends, so replay the file from the oldest line to keep the stored order.
            for (int i = parsed.Count - 1; i >= 0; i--) history.Record(parsed[i]);
            return history;
        }
    }
}
