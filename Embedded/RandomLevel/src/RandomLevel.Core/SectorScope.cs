using System;
using System.Collections.Generic;

namespace RandomLevel.Core
{
    /// <summary>Which sectors (the game's rundowns, the rings on the "选择行动" page) a draw may come from.</summary>
    public enum PoolScope
    {
        /// <summary>Draw inside one sector only: the current one, else the last trusted one, else a fresh playable one.</summary>
        Single = 0,
        /// <summary>Merge every available sector that has a playable level (explicitly enabled by the player).</summary>
        All = 1,
    }

    /// <summary>One sector as the plugin read it from the game: its native rundown key and what survived the filters.</summary>
    public sealed class SectorCandidate
    {
        /// <summary>The game's own rundown key. Never invented: it comes from the page's selection/icon/manager.</summary>
        public string Key;

        /// <summary>How many levels of this sector passed the availability/tier filters.</summary>
        public int Playable;

        /// <summary>How many rows the sector was read with (diagnostics only).</summary>
        public int Raw;

        /// <summary>How this sector became available in this frame (diagnostics only, e.g. "page icon").</summary>
        public string Source;

        public SectorCandidate(string key, int playable, int raw, string source)
        {
            Key = key;
            Playable = playable;
            Raw = raw;
            Source = source ?? string.Empty;
        }

        public bool Usable => !string.IsNullOrEmpty(Key) && Playable > 0;
    }

    /// <summary>The scope a press resolved to, with the reason, so the log states which sector was used and why.</summary>
    public readonly struct SectorResolution
    {
        public readonly PoolScope Mode;

        /// <summary>The single sector this draw is limited to; null in <see cref="PoolScope.All"/> or when nothing qualifies.</summary>
        public readonly string Key;

        /// <summary>Machine-readable reason ("current-sector", "cold-start-first-playable-sector", ...).</summary>
        public readonly string Reason;

        /// <summary>True when at least one sector with a playable level exists in this frame.</summary>
        public readonly bool Usable;

        public SectorResolution(PoolScope mode, string key, string reason, bool usable)
        {
            Mode = mode;
            Key = key;
            Reason = reason ?? string.Empty;
            Usable = usable;
        }

        public override string ToString()
        {
            return "mode=" + Mode + " sector=" + (string.IsNullOrEmpty(Key) ? "<merged>" : Key)
                   + " reason=" + Reason + " usable=" + Usable;
        }
    }

    /// <summary>
    /// Decides which sector a draw is limited to. Pure: the game facts are passed in, nothing is read here.
    ///
    /// The order is the one the user asked for and the one the game itself implies:
    /// <list type="number">
    /// <item>the <b>current</b> sector - what the page is actually showing / what the session is running. A sector the
    /// player explicitly selected is never overruled by a remembered one;</item>
    /// <item>otherwise the <b>last trusted</b> sector - the sector a previous press actually resolved and used. Trusted
    /// means it came from native evidence (page block, window key, active rundown), not from a guess;</item>
    /// <item>otherwise (cold start: the selection page has not placed a rundown yet, so nothing is selected at all) the
    /// first available sector that really has a playable level, in the page's own order. One sector is chosen and the
    /// draw happens inside it; no cross-sector merge happens by accident.</item>
    /// </list>
    /// <see cref="PoolScope.All"/> is the only case that merges: every available sector with a playable level
    /// contributes, and nothing that qualifies is dropped just because it is not the current one.
    /// </summary>
    public static class SectorScopePolicy
    {
        public const string ReasonCurrent = "current-sector";

        /// <summary>An explicitly selected sector that has no playable level (map/lobby never switch away silently).</summary>
        public const string ReasonCurrentEmpty = "current-sector-selected-but-no-playable-level";
        public const string ReasonLastTrusted = "last-trusted-sector";
        public const string ReasonColdStart = "cold-start-first-playable-sector";
        public const string ReasonAll = "all-sectors-with-a-playable-level";
        public const string ReasonNone = "no-sector-has-a-playable-level";

        /// <summary>
        /// <c>Pool/Scope = All</c>: should this press first materialise a drawn ring whose rundown is not in the catalog
        /// yet, instead of drawing from the sectors already known? Non-zero as long as such a ring exists, so "All" can
        /// never ignore an eligible sector for ever; bounded and deterministic for a given <paramref name="roll"/> in
        /// [0,1), which the caller supplies (the plugin uses the game's own RNG).
        /// </summary>
        public static bool ShouldMaterialize(int unreadRings, int knownPlayable, float roll)
        {
            if (unreadRings <= 0) return false;
            float share = (float)unreadRings / (unreadRings + Math.Max(0, knownPlayable));
            return roll < share;
        }

        /// <summary>
        /// The scope of one draw.
        ///
        /// <paramref name="explicitKey"/> is the sector the game is <b>actually showing or running</b> (the map stage
        /// the page is drawing, the window/active rundown in a lobby). When that key exists it is the answer, even
        /// when it has no playable level: a map or a lobby that is already on a sector must never be silently moved
        /// to another one, and the honest answer there is "this sector has nothing playable right now"
        /// (<see cref="ReasonCurrentEmpty"/>, usable=false).
        ///
        /// Only the chooser stage - <paramref name="explicitKey"/> empty, i.e. the page has not selected a sector at
        /// all - may fall back: the last trusted sector first (the one a previous press really resolved), then the
        /// first available sector that has a playable level, so a cold start still produces a legal draw inside one
        /// sector instead of a refusal.
        /// </summary>
        public static SectorResolution Resolve(PoolScope mode, string explicitKey, string lastTrustedKey,
            IReadOnlyList<SectorCandidate> candidates)
        {
            bool anyUsable = false;
            if (candidates != null)
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (candidates[i] != null && candidates[i].Usable) { anyUsable = true; break; }
                }
            }

            if (mode == PoolScope.All)
            {
                // Every usable sector contributes. Merging is the explicitly requested mode, never a side effect.
                return new SectorResolution(PoolScope.All, null, anyUsable ? ReasonAll : ReasonNone, anyUsable);
            }

            if (!string.IsNullOrEmpty(explicitKey))
            {
                // An explicit selection is final: no fallback, no silent sector switch, even when its pool is empty.
                return IsUsable(candidates, explicitKey)
                    ? new SectorResolution(PoolScope.Single, explicitKey, ReasonCurrent, true)
                    : new SectorResolution(PoolScope.Single, explicitKey, ReasonCurrentEmpty, false);
            }

            if (!anyUsable)
            {
                return new SectorResolution(PoolScope.Single, null, ReasonNone, false);
            }

            if (IsUsable(candidates, lastTrustedKey))
            {
                return new SectorResolution(PoolScope.Single, lastTrustedKey, ReasonLastTrusted, true);
            }

            // Cold start: pick one sector that has a legal candidate, in the order the game listed them.
            string first = null;
            for (int i = 0; i < candidates.Count; i++)
            {
                SectorCandidate candidate = candidates[i];
                if (candidate == null || !candidate.Usable) continue;
                if (first == null) first = candidate.Key;
            }
            return new SectorResolution(PoolScope.Single, first, ReasonColdStart, first != null);
        }

        /// <summary>True when <paramref name="key"/> names a sector that exists in this frame and has a playable level.</summary>
        public static bool IsUsable(IReadOnlyList<SectorCandidate> candidates, string key)
        {
            if (string.IsNullOrEmpty(key) || candidates == null) return false;
            for (int i = 0; i < candidates.Count; i++)
            {
                SectorCandidate candidate = candidates[i];
                if (candidate == null || !candidate.Usable) continue;
                if (string.Equals(candidate.Key, key, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>
        /// Applies the resolved scope to an already merged level list: one sector keeps only its own rows, the
        /// all-sectors mode keeps everything (duplicates by id removed). The input order is preserved, so the
        /// shuffle bag sees a stable pool.
        /// </summary>
        public static List<PlayableLevel> Apply(List<PlayableLevel> levels, SectorResolution scope)
        {
            var kept = new List<PlayableLevel>();
            if (levels == null) return kept;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < levels.Count; i++)
            {
                PlayableLevel level = levels[i];
                if (level == null) continue;
                if (scope.Mode == PoolScope.Single && !string.Equals(level.RundownKey, scope.Key, StringComparison.Ordinal))
                    continue;
                if (!seen.Add(level.Id)) continue;
                kept.Add(level);
            }
            return kept;
        }

        /// <summary>Short log text: which mode, which sector, why, and how the sectors looked in this frame.</summary>
        public static string Describe(SectorResolution scope, IReadOnlyList<SectorCandidate> candidates)
        {
            string sectors = string.Empty;
            if (candidates != null)
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    SectorCandidate candidate = candidates[i];
                    if (candidate == null) continue;
                    if (sectors.Length > 0) sectors += ", ";
                    sectors += (string.IsNullOrEmpty(candidate.Key) ? "<no-key>" : candidate.Key)
                               + "=" + candidate.Playable + "/" + candidate.Raw;
                }
            }
            return scope + " sectors=[" + sectors + "]";
        }
    }
}
