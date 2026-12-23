using System;
using System.Collections.Generic;
using System.Text;

namespace RandomLevel.Core
{
    /// <summary>
    /// The two subtrees a page is allowed to look at when it asks "is my slot still free": the clone's own parent
    /// branch (which is also the anchor's parent, because the clone is built there) and the page's moving-content
    /// holder, which is where the page and the other mods create their own buttons. Nothing else - never the scene.
    /// </summary>
    public readonly struct ScanScope
    {
        /// <summary>Native pointer of the first subtree (the clone's / anchor's parent).</summary>
        public readonly long Primary;

        /// <summary>Native pointer of the second subtree (the page's moving-content holder), or 0.</summary>
        public readonly long Secondary;

        public ScanScope(long primary, long secondary)
        {
            Primary = primary;
            Secondary = secondary == primary ? 0 : secondary;
        }

        public bool IsEmpty => Primary == 0 && Secondary == 0;

        public bool Covers(long id)
        {
            if (id == 0) return false;
            return id == Primary || (Secondary != 0 && id == Secondary);
        }

        public bool SameAs(ScanScope other)
        {
            return Primary == other.Primary && Secondary == other.Secondary;
        }

        public override string ToString()
        {
            if (IsEmpty) return "<empty>";
            return "[" + Primary.ToString("X") + (Secondary != 0 ? "|" + Secondary.ToString("X") : string.Empty) + "]";
        }
    }

    /// <summary>
    /// One occupancy snapshot of the buttons around a slot, shared by the "do I need to re-place?" decision and by
    /// the placement itself - both read this same object, so they can never disagree about which buttons exist.
    ///
    /// A button found through both subtrees is counted once (keyed by its native pointer), and the signature is
    /// stable (sorted, rounded), so an unchanged layout produces an identical string and nothing is re-placed.
    /// </summary>
    public sealed class NeighbourSnapshot
    {
        private readonly Dictionary<long, Box> _boxes = new Dictionary<long, Box>();
        private List<Box> _list;

        public NeighbourSnapshot(ScanScope scope)
        {
            Scope = scope;
        }

        public ScanScope Scope { get; }

        public int Count => _boxes.Count;

        /// <summary>Boxes in the clone's parent space, one per distinct native button.</summary>
        public IReadOnlyList<Box> Boxes
        {
            get
            {
                if (_list == null) _list = new List<Box>(_boxes.Values);
                return _list;
            }
        }

        /// <summary>Adds one button; a pointer already seen through the other subtree is ignored. Returns true when it was new.</summary>
        public bool Add(long key, Box box)
        {
            if (key == 0 || !box.IsUsable) return false;
            if (_boxes.ContainsKey(key)) return false;
            _boxes[key] = box;
            _list = null;
            return true;
        }

        /// <summary>
        /// Stable signature: count + every (pointer, rounded box) pair, sorted. Identical layout ⇒ identical string,
        /// a button created / shown / hidden / moved in either subtree ⇒ a different string.
        /// </summary>
        public string Signature()
        {
            var parts = new List<string>(_boxes.Count);
            foreach (KeyValuePair<long, Box> pair in _boxes)
            {
                Box box = pair.Value;
                parts.Add(pair.Key.ToString("X") + "@" + Round(box.Left) + "," + Round(box.Bottom) + ","
                          + Round(box.Right) + "," + Round(box.Top));
            }
            parts.Sort(StringComparer.Ordinal);
            var text = new StringBuilder(parts.Count * 24);
            text.Append(_boxes.Count).Append(':');
            for (int i = 0; i < parts.Count; i++)
            {
                if (i > 0) text.Append(';');
                text.Append(parts[i]);
            }
            return text.ToString();
        }

        private static string Round(float value)
        {
            return Math.Round(value, 1).ToString("0.0");
        }
    }
}
