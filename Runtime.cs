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
    }

    public bool IsHost { get; private set; }

    public void SetHostRole(bool isHost) => IsHost = isHost;

    internal void SetHostSessionPolicy(int negotiatedMinor)
    {
        requireSessionToken = negotiatedMinor >= 1;
        KillCapable = Protocol.SupportsHostKills(negotiatedMinor);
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
        seq.Clear();
        health.Clear();
        healthReceivedAt.Clear();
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
        health.Clear();
        healthReceivedAt.Clear();
        if (State == ConnectionState.Ready)
        {
            State = ConnectionState.Disconnected;
        }
    }

    // Kill packets are validated against the active verified session token; they never retire or
    // replace a health-verified token. A kill arriving before the first health batch may seed it.
    internal bool ValidateKillToken(long token)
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

        var key = (m.Sender, m.Ns, m.Type);
        if (seq.TryGetValue(key, out var last))
        {
            if (m.Seq <= last)
            {
                if (healthEntries != null) HawNetDiagnostics.Increment(ref HawNetDiagnostics.HealthDuplicate);
                else if (string.Equals(m.Type, HostKillWire.EventType, StringComparison.Ordinal))
                    HawNetDiagnostics.Increment(ref HawNetDiagnostics.KillDuplicate);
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
    }

    public void NewRound(RoundId round) => StartNewRound(round);

    public bool RegisterParam(string key, object value) => parameters.Register(key, value);

    public bool Register(string key, object value) => parameters.Register(key, value);

    public bool TryGet(string key, out object value) => parameters.TryGet(key, out value);

    private static int Priority(HealthSource source) => source switch
    {
        HealthSource.Host => 2,
        HealthSource.DamageSyncCompat => 1,
        HealthSource.LocalFallback => 0,
        _ => -1
    };
}
