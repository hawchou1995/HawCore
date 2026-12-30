using System;
using System.Collections.Generic;

namespace HawCore;

public interface IMonsterHealthCache
{
    bool TryGet(MonsterKey key, out MonsterHealthSnapshot value);
}

public interface IParamRegistry
{
    bool Register(string key, object value);

    bool TryGet(string key, out object value);
}

public interface IHawCore
{
    bool PublishHealth(MonsterKey key, MonsterHealthSnapshot value);

    bool TryGetHealth(MonsterKey key, out MonsterHealthSnapshot value);

    bool AcceptMessage(MessageEnvelope message, bool reliable, out bool gap);
}

public interface IHawTransport
{
    void Send(MessageEnvelope envelope);

    event Action<MessageEnvelope>? Received;
}

public sealed class ParamRegistry : IParamRegistry
{
    private readonly Dictionary<string, object> values = new(StringComparer.Ordinal);

    public bool Register(string key, object value)
    {
        if (string.IsNullOrWhiteSpace(key) || value is null)
        {
            return false;
        }

        if (values.ContainsKey(key))
        {
            return false;
        }

        values[key] = value;
        return true;
    }

    public bool TryGet(string key, out object value)
    {
        if (key is not null && values.TryGetValue(key, out var found))
        {
            value = found;
            return true;
        }

        value = null!;
        return false;
    }
}

public sealed class EventBus
{
    private readonly object gate = new();
    private readonly Dictionary<string, List<Delegate>> handlers = new(StringComparer.Ordinal);

    public void Subscribe<T>(string topic, Action<T> handler)
    {
        if (string.IsNullOrWhiteSpace(topic))
        {
            throw new ArgumentException("Topic is required.", nameof(topic));
        }

        if (handler is null)
        {
            throw new ArgumentNullException(nameof(handler));
        }

        lock (gate)
        {
            if (!handlers.TryGetValue(topic, out var list))
            {
                list = new List<Delegate>();
                handlers[topic] = list;
            }

            list.Add(handler);
        }
    }

    public void Publish<T>(string topic, T payload)
    {
        if (string.IsNullOrWhiteSpace(topic))
        {
            return;
        }

        Delegate[] snapshot;
        lock (gate)
        {
            if (!handlers.TryGetValue(topic, out var list) || list.Count == 0)
            {
                return;
            }

            snapshot = list.ToArray();
        }

        foreach (var handler in snapshot)
        {
            try
            {
                if (handler is Action<T> typed)
                {
                    typed(payload);
                }
            }
            catch
            {
                // One faulty handler must not prevent later subscribers from running.
            }
        }
    }
}

public sealed class HawCoreService : IHawCore, IMonsterHealthCache, IParamRegistry
{
    private readonly Dictionary<MonsterKey, MonsterHealthSnapshot> health = new();
    private readonly Dictionary<(string Sender, string Ns, string Type), long> seq = new();
    private readonly ParamRegistry parameters = new();
    private readonly EventBus events = new();
    private string? remoteSender;
    private bool resyncRequested;
    private string? verifiedSender;
    private const int RetiredTokenLimit = 16;
    private readonly HashSet<long> retiredTokens = new();
    private readonly Queue<long> retiredOrder = new();
    private long hostSessionToken;
    private bool requireSessionToken;
    internal bool KillCapable { get; private set; }
    internal string? VerifiedSender => verifiedSender;
    internal HostKillDispatcher Kills { get; } = new();
    internal bool HostKillSessionActive { get; set; }
    public const double HealthFreshSeconds = 3.0;
    public const double HealthRetainSeconds = 10.0;

    private readonly Dictionary<MonsterKey, double> healthReceivedAt = new();
    private readonly Func<double> clock;
    private bool scoreTrusted;
    private double scoreReceivedAt;
    private bool scoreSessionActive;
    internal const double ScoreFreshSeconds = 3.0;
    internal TeamScoreLedger Scores { get; private set; } = new();
    private readonly HashSet<ulong> knownScorePlayers = new();
    internal long ScoreRoundKey { get; private set; }
    internal bool ScoreCapable { get; private set; }
    internal bool ScoreSessionActive { get => scoreSessionActive; set => scoreSessionActive = value; }
    internal long NowMs => (long)Math.Floor(clock() * 1000.0);

    public HawCoreService(bool host, HawVersion version, RoundId round)
        : this(host, version, round, null)
    {
    }

    public HawCoreService(bool host, HawVersion version, RoundId round, Func<double>? clock)
    {
        IsHost = host;
        Version = version;
        CurrentRound = round;
        this.clock = clock ?? (() => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency);
        ScoreRoundKey = RoundKeyOf(round.Value);
        Scores.BeginRound(ScoreRoundKey);
        Kills.Subscribe(OnValidHostKill);
    }

    public bool IsHost { get; private set; }

    public void SetHostRole(bool isHost) => IsHost = isHost;

    internal void SetHostSessionPolicy(int negotiatedMinor)
    {
        requireSessionToken = negotiatedMinor >= 1;
        KillCapable = Protocol.SupportsHostKills(negotiatedMinor);
        ScoreCapable = Protocol.SupportsTeamScore(negotiatedMinor);
    }

    private void RetireCurrentToken()
    {
        if (hostSessionToken == 0L) return;
        if (retiredTokens.Add(hostSessionToken))
        {
            retiredOrder.Enqueue(hostSessionToken);
            while (retiredOrder.Count > RetiredTokenLimit) retiredTokens.Remove(retiredOrder.Dequeue());
        }
        hostSessionToken = 0L;
    }

    internal bool AcceptHostSessionToken(long token)
    {
        if (token != 0L && retiredTokens.Contains(token)) return false;
        if (requireSessionToken && token == 0L) return false;
        if (token == 0L) return true;
        if (token != hostSessionToken)
        {
            RetireCurrentToken();
            hostSessionToken = token;
            seq.Clear();
            health.Clear();
            healthReceivedAt.Clear();
            Scores.BeginRound(ScoreRoundKey);
            knownScorePlayers.Clear();
            ResetScoreTrust();
        }
        return true;
    }

    public HawVersion Version { get; }

    public RoundId CurrentRound { get; private set; }

    public ConnectionState State { get; private set; } = ConnectionState.Disconnected;

    public EventBus Events => events;

    public IParamRegistry Params => parameters;

    public bool ResyncRequested => resyncRequested;

    public void ClearResyncRequest() => resyncRequested = false;

    public void SetRemoteSender(string sender)
    {
        if (string.IsNullOrWhiteSpace(sender))
        {
            throw new ArgumentException("Sender is required.", nameof(sender));
        }

        if (remoteSender != null && !string.Equals(remoteSender, sender, StringComparison.Ordinal))
        {
            RetireCurrentToken();
            seq.Clear();
            Scores.BeginRound(ScoreRoundKey);
            knownScorePlayers.Clear();
            ResetScoreTrust();
        }
        remoteSender = sender;
        verifiedSender = sender;
        if (State == ConnectionState.Disconnected)
        {
            State = ConnectionState.Ready;
        }
    }

    internal void ClearRemoteSender()
    {
        RetireCurrentToken();
        remoteSender = null;
        verifiedSender = null;
        KillCapable = false;
        ScoreCapable = false;
        seq.Clear();
        health.Clear();
        healthReceivedAt.Clear();
        Scores.BeginRound(ScoreRoundKey);
        knownScorePlayers.Clear();
        ResetScoreTrust();
        if (State == ConnectionState.Ready)
        {
            State = ConnectionState.Disconnected;
        }
    }

    // Same-round silent rehandshake: drop stale health and sender binding, but keep the verified
    // session token and sequence watermark so the same host can continue without replaying old batches.
    internal void ClearRemoteSenderForRehandshake()
    {
        remoteSender = null;
        KillCapable = false;
        ScoreCapable = false;
        health.Clear();
        healthReceivedAt.Clear();
        ResetScoreTrust();
        if (State == ConnectionState.Ready)
        {
            State = ConnectionState.Disconnected;
        }
    }

    // Kill and score packets are validated against the active verified session token; they never retire or
    // replace a health-verified token. An event arriving before the first health batch may seed it.
    internal bool ValidateKillToken(long token) => ValidateEventToken(token);

    internal bool ValidateEventToken(long token)
    {
        if (token == 0L || retiredTokens.Contains(token)) return false;
        if (hostSessionToken == 0L)
        {
            hostSessionToken = token;
            return true;
        }
        return token == hostSessionToken;
    }

    public bool PublishHealth(MonsterKey key, MonsterHealthSnapshot value)
    {
        if (!IsHost)
        {
            return false;
        }

        if (health.TryGetValue(key, out var current))
        {
            var incomingPriority = Priority(value.Source);
            var currentPriority = Priority(current.Source);
            if (incomingPriority < currentPriority)
            {
                return false;
            }

            if (incomingPriority == currentPriority && value.Sequence <= current.Sequence)
            {
                return false;
            }
        }

        health[key] = value;
        healthReceivedAt[key] = clock();
        return true;
    }

    public bool TryGetHealth(MonsterKey key, out MonsterHealthSnapshot value)
    {
        if (!health.TryGetValue(key, out value)) return false;
        if (value.Source == HealthSource.Host && healthReceivedAt.TryGetValue(key, out var at))
        {
            var age = clock() - at;
            if (age > HealthRetainSeconds)
            {
                health.Remove(key);
                healthReceivedAt.Remove(key);
                value = default;
                return false;
            }
            if (age > HealthFreshSeconds) value = value with { Stale = true };
        }
        return true;
    }

    public void PruneExpiredHealth()
    {
        var now = clock();
        var staleKeys = new List<MonsterKey>();
        foreach (var pair in healthReceivedAt)
            if (now - pair.Value > HealthRetainSeconds) staleKeys.Add(pair.Key);
        foreach (var key in staleKeys) { health.Remove(key); healthReceivedAt.Remove(key); }
    }

    bool IMonsterHealthCache.TryGet(MonsterKey key, out MonsterHealthSnapshot value) => TryGetHealth(key, out value);

    public bool AcceptMessage(MessageEnvelope m, bool reliable, out bool gap)
    {
        gap = false;
        if (!Protocol.IsKnownNamespace(m.Ns))
        {
            return false;
        }

        if (m.Round != CurrentRound.Value)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(m.Sender))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(remoteSender) || !string.Equals(m.Sender, remoteSender, StringComparison.Ordinal))
        {
            return false;
        }

        if (m.Seq <= 0)
        {
            return false;
        }

        List<KeyValuePair<long, MonsterHealthSnapshot>>? healthEntries = null;
        if (!IsHost && string.Equals(m.Ns, Protocol.HawCoreNamespace, StringComparison.Ordinal)
            && string.Equals(m.Type, HawHealthWire.BatchType, StringComparison.Ordinal))
        {
            if (!HawHealthWire.TryDecodeBatch(m.Payload, m.Seq, out healthEntries)) return false;
            if (!AcceptHostSessionToken(m.Ack)) return false;
        }

        bool isScore = string.Equals(m.Type, TeamScoreWire.SnapshotType, StringComparison.Ordinal);
        TeamScoreRow[]? scoreRows = null;
        long scoreRoundKey = 0L;
        if (isScore)
        {
            // Client-only receiver: the host never accepts cumulative rows from a client (echo/role guard).
            if (IsHost || State != ConnectionState.Ready || !ScoreCapable) return false;
            if (m.Haw != Protocol.Version
                || !string.Equals(m.Ns, Protocol.HawCoreNamespace, StringComparison.Ordinal)) return false;
            if (!TeamScoreWire.TryDecode(m.Payload, out scoreRoundKey, out scoreRows)
                || scoreRoundKey != ScoreRoundKey) return false;
            if (!ValidateEventToken(m.Ack)) return false;
        }

        var key = (m.Sender, m.Ns, m.Type);
        if (seq.TryGetValue(key, out var last))
        {
            if (m.Seq <= last)
            {
                if (healthEntries != null) HawNetDiagnostics.Increment(ref HawNetDiagnostics.HealthDuplicate);
                else if (string.Equals(m.Type, HostKillWire.EventType, StringComparison.Ordinal))
                    HawNetDiagnostics.Increment(ref HawNetDiagnostics.KillDuplicate);
                else if (isScore) TeamScoreDiagnostics.Increment(ref TeamScoreDiagnostics.Duplicate);
                return false;
            }

            if (reliable && m.Seq > last + 1)
            {
                gap = true;
                resyncRequested = true;
            }
        }

        seq[key] = m.Seq;
        if (healthEntries != null)
        {
            var now = clock();
            foreach (var entry in healthEntries)
            {
                var monsterKey = new MonsterKey(entry.Key);
                if (health.TryGetValue(monsterKey, out var current) && current.Source == HealthSource.Host
                    && current.Sequence > m.Seq)
                {
                    continue;
                }
                health[monsterKey] = entry.Value;
                healthReceivedAt[monsterKey] = now;
            }
            HawNetDiagnostics.Increment(ref HawNetDiagnostics.HealthAccepted);
        }
        if (isScore && scoreRows != null)
        {
            // Whole-row replacement only: MergeRow rejects stale versions and never adds to local values.
            // Version 0 is reserved for an explicit authoritative zero row (unscored known team member).
            for (int i = 0; i < scoreRows.Length; i++)
            {
                var row = scoreRows[i];
                if (row.Version == 0L)
                {
                    if (!Scores.TryGetRow(row.Lookup, out _)) knownScorePlayers.Add(row.Lookup);
                    continue;
                }
                Scores.MergeRow(ScoreRoundKey, row);
                if (Scores.TryGetRow(row.Lookup, out _)) knownScorePlayers.Remove(row.Lookup);
            }
            NoteScoreSnapshotReceived();
            TeamScoreDiagnostics.Increment(ref TeamScoreDiagnostics.Accepted);
        }
        return true;
    }

    public void StartNewRound(RoundId round)
    {
        // Retire the previous token so delayed packets from an earlier host session are still
        // rejected, while keeping the bounded retired set across host reloads / round changes.
        RetireCurrentToken();
        CurrentRound = round;
        seq.Clear();
        health.Clear();
        healthReceivedAt.Clear();
        resyncRequested = false;
        requireSessionToken = false;
        verifiedSender = null;
        KillCapable = false;
        ScoreCapable = false;
        ScoreRoundKey = RoundKeyOf(round.Value);
        Scores.BeginRound(ScoreRoundKey);
        knownScorePlayers.Clear();
        ResetScoreTrust();
        scoreSessionActive = false;
    }

    public void NewRound(RoundId round) => StartNewRound(round);

    public bool RegisterParam(string key, object value) => parameters.Register(key, value);

    public bool Register(string key, object value) => parameters.Register(key, value);

    public bool TryGet(string key, out object value) => parameters.TryGet(key, out value);

    // Host-only integration ingress shared by TeamScoreSync.RecordEffectiveDamage (already-deduped effective loss).
    internal void RecordEffectiveDamage(ulong playerLookup, double effectiveLoss)
    {
        if (!IsHost || !HostKillSessionActive || !scoreSessionActive) return;
        Scores.RecordEffectiveDamage(playerLookup, effectiveLoss);
    }

    // Host roster integration: a known team member with no score yet is exposed as an authoritative zero row.
    internal void EnsureKnownScorePlayer(ulong lookup)
    {
        if (lookup == 0UL || !IsHost || !scoreSessionActive) return;
        knownScorePlayers.Add(lookup);
    }

    internal TeamScoreRow[] SnapshotScoreRows()
    {
        TeamScoreRow[] rows = Scores.SnapshotRows();
        if (!IsHost || knownScorePlayers.Count == 0) return rows;
        var present = new HashSet<ulong>();
        for (int i = 0; i < rows.Length; i++) present.Add(rows[i].Lookup);
        List<TeamScoreRow>? all = null;
        foreach (ulong lookup in knownScorePlayers)
        {
            if (present.Contains(lookup)) continue;
            all ??= new List<TeamScoreRow>(rows);
            all.Add(new TeamScoreRow(lookup, 0, 0, 0, 0, 0, 0, 0L));
        }
        if (all == null) return rows;
        all.Sort(static (left, right) => left.Lookup.CompareTo(right.Lookup));
        return all.ToArray();
    }

    internal bool TryGetCombatScore(ulong lookup, out int minor, out int elite, out int boss,
        out int totalPoints, out int hitPoints, out int killPoints, out long revision)
    {
        minor = elite = boss = totalPoints = hitPoints = killPoints = 0;
        revision = 0L;
        if (lookup == 0UL || ScoreTrust != CombatScoreTrust.Synced) return false;
        if (Scores.TryGetRow(lookup, out var row) && row.Version > 0L)
        {
            minor = row.MinorKills;
            elite = row.EliteKills;
            boss = row.BossKills;
            hitPoints = row.HitPoints;
            killPoints = row.KillBonus;
            totalPoints = row.Total;
            revision = row.Version;
            return true;
        }
        // Explicit authoritative zero row for an unscored known player; unknown players remain false.
        return knownScorePlayers.Contains(lookup);
    }

    internal CombatScoreTrust ScoreTrust
    {
        get
        {
            if (!scoreSessionActive) return CombatScoreTrust.Unavailable;
            if (IsHost) return HostKillSessionActive ? CombatScoreTrust.Synced : CombatScoreTrust.LocalEstimate;
            if (State != ConnectionState.Ready || !ScoreCapable || !scoreTrusted) return CombatScoreTrust.LocalEstimate;
            if (clock() - scoreReceivedAt > ScoreFreshSeconds) return CombatScoreTrust.LocalEstimate;
            return CombatScoreTrust.Synced;
        }
    }

    // Valid kills delivered by HostKillDispatcher feed the host's per-player ledger; clients use host snapshots.
    private void OnValidHostKill(long token, long seq, ushort globalId, ulong killerLookup,
        float maxHealth, byte cause, bool isScout, sbyte sleeping, bool remote)
    {
        if (!IsHost || remote || !HostKillSessionActive || !scoreSessionActive) return;
        Scores.RecordHostKill(ScoreRoundKey, token, seq, killerLookup, maxHealth, NowMs);
    }

    private void NoteScoreSnapshotReceived()
    {
        scoreTrusted = true;
        scoreReceivedAt = clock();
    }

    private void ResetScoreTrust()
    {
        scoreTrusted = false;
        scoreReceivedAt = 0.0;
    }

    private static long RoundKeyOf(string? value)
    {
        ulong hash = 14695981039346656037UL;
        if (value != null)
        {
            for (int i = 0; i < value.Length; i++)
            {
                hash ^= value[i];
                hash *= 1099511628211UL;
            }
        }
        long key = unchecked((long)hash);
        return key == 0L ? 1L : key;
    }

    private static int Priority(HealthSource source) => source switch
    {
        HealthSource.Host => 2,
        HealthSource.DamageSyncCompat => 1,
        HealthSource.LocalFallback => 0,
        _ => -1
    };
}
