using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace HawReplayVisual;

// A private reserve only. No partially initialized slot or ring is published. The caller owns
// root lifetime and Unity factory, and invokes Fill solely on the game's main thread.
internal sealed class WarmParticleBuffer<T> where T : class
{
    private readonly Queue<T> _items = new();
    internal int Count => _items.Count;
    internal bool Fill(int target, int maxItems, long budgetTicks, Func<T> make, Func<long> clock)
    {
        var start = clock();
        int created = 0;
        while (_items.Count < target && created < maxItems)
        {
            // Always permit one creation; a single native Unity call is not preemptible.
            if (created > 0 && clock() - start >= budgetTicks) break;
            _items.Enqueue(make());
            created++;
        }
        return _items.Count >= target;
    }
    internal bool Take(out T? item) => _items.TryDequeue(out item);
    internal bool TryClaim<TContext>(TContext expectedOwner, Func<T, TContext, bool> owns,
        Func<T, bool> usable, Action<T, TContext> discardOwned, out T? item)
    {
        while (Take(out T? next))
        {
            if (next == null) continue;
            bool owned;
            try { owned = owns(next, expectedOwner); }
            catch { continue; } // Ownership is unknown: never reuse or destroy.
            if (!owned) continue; // E.g. another caller reparented it; leave it alone.
            bool valid;
            try { valid = usable(next); }
            catch { valid = false; }
            if (valid)
            {
                item = next;
                return true;
            }
            // Recheck ownership in the caller's discard callback before destroying an orphan.
            try { discardOwned(next, expectedOwner); } catch {}
        }
        item = null;
        return false;
    }
    internal void Clear() => _items.Clear();
}
