using System;
using System.Collections.Generic;

namespace HawCore;

/// <summary>
/// Shared combo window (milliseconds) for hit pulse, kill chain, fade handoff and the shared round ledger.
/// Formula: max(3000, ceil(slowest effective primary/secondary full reload seconds * 1000) + 500).
/// MinimumWindowMs stays the fallback when no reload data is available or the computed value is shorter.
/// </summary>
public static partial class CombatComboTiming
{
    public const int MinimumWindowMs = 3000;
    public const int ReloadMarginMs = 500;
    private static int _windowMs = MinimumWindowMs;

    /// <summary>Window currently used by every ledger decision (runtime injectable for same-round changes).</summary>
    public static int WindowMs => System.Threading.Volatile.Read(ref _windowMs);

    /// <summary>True when the candidate window is the fixed baseline fallback (computed <= baseline).</summary>
    public static bool IsFallback(int windowMs) => windowMs <= MinimumWindowMs;

    /// <summary>max(MinimumWindowMs, ceil(maxFullReloadSeconds * 1000) + ReloadMarginMs); invalid input -> baseline.</summary>
    public static int Resolve(double maxFullReloadSeconds)
    {
        if (double.IsNaN(maxFullReloadSeconds) || double.IsInfinity(maxFullReloadSeconds) || maxFullReloadSeconds <= 0d)
            return MinimumWindowMs;
        // Keep the decimal conversion inside a safe range; beyond it the result is the int ceiling anyway.
        if (maxFullReloadSeconds >= (int.MaxValue - ReloadMarginMs) / 1000d) return int.MaxValue;
        decimal milliseconds;
        try { milliseconds = decimal.Ceiling((decimal)maxFullReloadSeconds * 1000m) + ReloadMarginMs; }
        catch (OverflowException) { return int.MaxValue; }
        if (milliseconds <= MinimumWindowMs) return MinimumWindowMs;
        return milliseconds >= int.MaxValue ? int.MaxValue : (int)milliseconds;
    }

    /// <summary>Inject any positive millisecond window; non-positive values restore the baseline.</summary>
    public static int SetWindowMs(int windowMs)
    {
        int value = windowMs > 0 ? windowMs : MinimumWindowMs;
        System.Threading.Volatile.Write(ref _windowMs, value);
        return value;
    }

    public static void Reset()
    {
        System.Threading.Volatile.Write(ref _windowMs, MinimumWindowMs);
        ResetTimingState();
    }

    static partial void ResetTimingState();
}

public enum TeamScoreTier
{
    Minor = 0,
    Elite = 1,
    Boss = 2,
}

/// <summary>
/// Kill-tier health lines, resolved with the same rules as the original KillPolicy.ResolveTierBoundaries:
/// Minor defaults to 120 (invalid/non-positive -> 120, clamped to [1, 1e9]); Boss defaults to 1000
/// (non-finite -> 1000, clamped to [1, 1e9]); Boss is tested first and never moves for the Minor line.
/// </summary>
public readonly struct TeamScoreThresholds
{
    public const float DefaultMinorHealth = 120f;
    public const float DefaultBossHealth = 1000f;
    public const float MinHealthThreshold = 1f;
    public const float MaxHealthThreshold = 1000000000f;

    public TeamScoreThresholds(float minor, float boss)
    {
        Minor = minor;
        Boss = boss;
    }

    public float Minor { get; }
    public float Boss { get; }

    public static TeamScoreThresholds Default => new TeamScoreThresholds(DefaultMinorHealth, DefaultBossHealth);

    public bool EliteBandEmpty => Boss <= Minor;

    public static TeamScoreThresholds Resolve(float minorThreshold, float bossThreshold)
    {
        float minor = float.IsFinite(minorThreshold) && minorThreshold > 0f
            ? Math.Min(Math.Max(minorThreshold, MinHealthThreshold), MaxHealthThreshold)
            : DefaultMinorHealth;
        float boss = float.IsFinite(bossThreshold)
            ? Math.Min(Math.Max(bossThreshold, MinHealthThreshold), MaxHealthThreshold)
            : DefaultBossHealth;
        return new TeamScoreThresholds(minor, boss);
    }

    public TeamScoreTier Classify(float maxHealth)
    {
        if (!float.IsFinite(maxHealth) || maxHealth < 0f) return TeamScoreTier.Minor;
        if (maxHealth >= Boss) return TeamScoreTier.Boss;
        if (maxHealth < Minor) return TeamScoreTier.Minor;
        return TeamScoreTier.Elite;
    }
}

/// <summary>
/// Immutable cumulative row snapshot for one player in one round. Basic numeric values only:
/// no streak, pulse, fade or estimate flags from the old HUD are carried here.
/// </summary>
public readonly record struct TeamScoreRow(
    ulong Lookup,
    int MinorKills,
    int EliteKills,
    int BossKills,
    int HitPoints,
    int KillBonus,
    int Total,
    long Version);

public readonly record struct TeamScoreKillResult(
    bool Counted,
    TeamScoreTier Tier,
    int Bonus,
    TeamScoreRow Row);

/// <summary>
/// Per-round, per-player cumulative kill and score ledger. Pure computation: no Unity, game, KillFeed or
/// panel types. Rules mirror KillFeed RoundScore.cs / KillCounterPolicy.cs (valid health loss, overage
/// deducted, predicted/authoritative deduped, fraction accumulated then floored, per-player kill chain
/// window with 10..50 bonus cap, saturating addition).
/// </summary>
public sealed class TeamScoreLedger
{
    private const int StreakBonusStep = 10;
    private const int StreakBonusCap = 50;

    private struct HitBudget
    {
        internal long Damage;
        internal float Before;
        internal float Remaining;
    }

    private sealed class PlayerState
    {
        internal ulong Lookup;
        internal int MinorKills, EliteKills, BossKills;
        internal int HitPoints, KillBonus, Total;
        internal long Version;
        internal double Fraction;
        internal int Chain;
        internal long LastKillAt = -1;
        internal readonly Dictionary<long, HitBudget> Health = new();
    }

    private readonly object _gate = new();
    private readonly Dictionary<ulong, PlayerState> _players = new();
    private readonly HashSet<long> _retiredGenerations = new();
    private readonly TeamScoreThresholds _thresholds;
    private long _hostGeneration;
    private long _lastHostSeq;

    public TeamScoreLedger(long roundId = 0, TeamScoreThresholds? thresholds = null)
    {
        RoundId = roundId;
        _thresholds = thresholds ?? TeamScoreThresholds.Default;
    }

    public long RoundId { get; private set; }

    public TeamScoreThresholds Thresholds => _thresholds;

    internal static int SaturateAdd(int value, int delta)
        => (int)Math.Min(int.MaxValue, (long)value + (long)delta);

    internal static int BonusForStreak(int streak)
        => Math.Min(streak, StreakBonusCap / StreakBonusStep) * StreakBonusStep;

    /// <summary>Starts a fresh round: clears rows, hit budgets, kill chains and host sequence/generation state.</summary>
    public void BeginRound(long roundId)
    {
        lock (_gate)
        {
            RoundId = roundId;
            _players.Clear();
            _retiredGenerations.Clear();
            _hostGeneration = 0L;
            _lastHostSeq = 0L;
        }
    }

    /// <summary>
    /// Adds one health-loss observation for a player. Returns the integer hit points credited this call (0 if none).
    /// Same rules as the original RoundScore.Hit: invalid input rejected; a predicted and its authoritative
    /// follow-up share one per-(target, damage) budget so only the new portion is counted; overage is clamped
    /// to the target's remaining health; fractions accumulate per player and are credited with floor().
    /// </summary>
    public int RecordHit(ulong playerLookup, long targetId, long damageId, float healthBefore, float healthAfter,
        float hit, long nowMs, bool predicted = false)
    {
        if (playerLookup == 0UL || targetId == 0L || damageId == 0L || !float.IsFinite(healthBefore) || healthBefore <= 0f
            || !float.IsFinite(healthAfter) || !float.IsFinite(hit) || hit <= 0f
            || healthAfter > healthBefore || (!predicted && healthAfter == healthBefore)) return 0;
        lock (_gate)
        {
            if (!_players.TryGetValue(playerLookup, out PlayerState? player))
            {
                player = new PlayerState { Lookup = playerLookup };
                _players.Add(playerLookup, player);
            }
            if (!player.Health.TryGetValue(targetId, out HitBudget balance) || balance.Damage != damageId
                || healthBefore > balance.Before)
                balance = new HitBudget { Damage = damageId, Remaining = healthBefore };
            balance.Before = healthBefore;
            float remaining = Math.Min(healthBefore, balance.Remaining);
            float lower = healthAfter < healthBefore ? Math.Max(0f, healthAfter) : Math.Max(0f, remaining - hit);
            float earned = Math.Max(0f, Math.Min(hit, remaining - lower));
            balance.Remaining = Math.Min(remaining, lower);
            player.Health[targetId] = balance;
            return Credit(player, earned);
        }
    }

    /// <summary>
    /// Adds one already-deduped effective health loss for a player. Validation requires a non-zero
    /// player lookup and a finite positive loss; the credited points share RecordHit's fractional
    /// accumulation, saturating totals and version increment, and never touch kill time or the chain.
    /// </summary>
    public int RecordEffectiveDamage(ulong playerLookup, double effectiveLoss)
    {
        if (playerLookup == 0UL || !double.IsFinite(effectiveLoss) || effectiveLoss <= 0d) return 0;
        lock (_gate)
        {
            if (!_players.TryGetValue(playerLookup, out PlayerState? player))
            {
                player = new PlayerState { Lookup = playerLookup };
                _players.Add(playerLookup, player);
            }
            return Credit(player, effectiveLoss);
        }
    }

    private static int Credit(PlayerState player, double amount)
    {
        player.Fraction += amount;
        int points = (int)Math.Min(int.MaxValue, Math.Floor(player.Fraction));
        if (points == 0) return 0;
        player.Fraction -= points;
        player.HitPoints = SaturateAdd(player.HitPoints, points);
        player.Total = SaturateAdd(player.Total, points);
        player.Version++;
        return points;
    }

    /// <summary>
    /// Applies one host-authoritative kill. Events are isolated by round id and host generation: a stale
    /// round, a retired generation or a non-increasing sequence number is ignored without touching the row.
    /// The kill chain is per player and uses CombatComboTiming.WindowMs; hit observations never extend it.
    /// </summary>
    public TeamScoreKillResult RecordHostKill(long roundId, long generation, long seq, ulong killerLookup,
        float maxHealth, long nowMs)
    {
        if (roundId != RoundId || generation <= 0L || seq <= 0L || killerLookup == 0UL
            || !float.IsFinite(maxHealth) || maxHealth <= 0f) return default;
        lock (_gate)
        {
            if (roundId != RoundId) return default;
            if (generation != _hostGeneration)
            {
                if (_retiredGenerations.Contains(generation)) return default;
                if (_hostGeneration != 0L) _retiredGenerations.Add(_hostGeneration);
                _hostGeneration = generation;
                _lastHostSeq = 0L;
            }
            if (seq <= _lastHostSeq) return default;
            _lastHostSeq = seq;

            TeamScoreTier tier = _thresholds.Classify(maxHealth);
            if (!_players.TryGetValue(killerLookup, out PlayerState? player))
            {
                player = new PlayerState { Lookup = killerLookup };
                _players.Add(killerLookup, player);
            }
            int window = CombatComboTiming.WindowMs;
            if (player.LastKillAt < 0L || nowMs < player.LastKillAt || nowMs - player.LastKillAt >= window)
                player.Chain = 0;
            player.LastKillAt = nowMs;
            player.Chain = SaturateAdd(player.Chain, 1);
            int bonus = BonusForStreak(player.Chain);
            switch (tier)
            {
                case TeamScoreTier.Elite: player.EliteKills = SaturateAdd(player.EliteKills, 1); break;
                case TeamScoreTier.Boss: player.BossKills = SaturateAdd(player.BossKills, 1); break;
                default: player.MinorKills = SaturateAdd(player.MinorKills, 1); break;
            }
            player.KillBonus = SaturateAdd(player.KillBonus, bonus);
            player.Total = SaturateAdd(player.Total, bonus);
            player.Version++;
            return new TeamScoreKillResult(true, tier, bonus, ToRow(player));
        }
    }

    /// <summary>Releases one player's per-target hit budget (mirrors RoundScore.Forget on despawn).</summary>
    public void ForgetTarget(ulong playerLookup, long targetId)
    {
        lock (_gate)
        {
            if (_players.TryGetValue(playerLookup, out PlayerState? player)) player.Health.Remove(targetId);
        }
    }

    public bool TryGetRow(ulong playerLookup, out TeamScoreRow row)
    {
        lock (_gate)
        {
            if (_players.TryGetValue(playerLookup, out PlayerState? player) && player.Version > 0L)
            {
                row = ToRow(player);
                return true;
            }
        }
        row = default;
        return false;
    }

    /// <summary>Immutable cumulative row snapshots sorted by player lookup (only rows with Version &gt; 0).</summary>
    public TeamScoreRow[] SnapshotRows()
    {
        lock (_gate)
        {
            var rows = new List<TeamScoreRow>(_players.Count);
            foreach (KeyValuePair<ulong, PlayerState> pair in _players)
                if (pair.Value.Version > 0L) rows.Add(ToRow(pair.Value));
            rows.Sort(static (left, right) => left.Lookup.CompareTo(right.Lookup));
            return rows.ToArray();
        }
    }

    /// <summary>
    /// Restores or merges one authoritative row snapshot. Rows from another round, malformed rows and rows
    /// whose Version is not newer than the local row are rejected. A newer row replaces the whole local row
    /// (never added to local values) and clears that player's local transient accumulators.
    /// </summary>
    public bool MergeRow(long roundId, in TeamScoreRow row)
    {
        if (row.Lookup == 0UL || row.Version <= 0L || row.MinorKills < 0 || row.EliteKills < 0 || row.BossKills < 0
            || row.HitPoints < 0 || row.KillBonus < 0 || row.Total < 0) return false;
        if (row.Total != SaturateAdd(row.HitPoints, row.KillBonus)) return false;
        lock (_gate)
        {
            if (roundId != RoundId) return false;
            long localVersion = _players.TryGetValue(row.Lookup, out PlayerState? existing) && existing.Version > 0L
                ? existing.Version : 0L;
            if (row.Version <= localVersion) return false;
            _players[row.Lookup] = new PlayerState
            {
                Lookup = row.Lookup,
                MinorKills = row.MinorKills,
                EliteKills = row.EliteKills,
                BossKills = row.BossKills,
                HitPoints = row.HitPoints,
                KillBonus = row.KillBonus,
                Total = row.Total,
                Version = row.Version,
            };
            return true;
        }
    }

    public int MergeRows(long roundId, TeamScoreRow[]? rows)
    {
        if (rows == null) return 0;
        int applied = 0;
        for (int i = 0; i < rows.Length; i++)
            if (MergeRow(roundId, rows[i])) applied++;
        return applied;
    }

    private static TeamScoreRow ToRow(PlayerState player)
        => new TeamScoreRow(player.Lookup, player.MinorKills, player.EliteKills, player.BossKills,
            player.HitPoints, player.KillBonus, player.Total, player.Version);
}
