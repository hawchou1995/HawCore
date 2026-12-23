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

    public HawCoreService(bool host, HawVersion version, RoundId round)
    {
        IsHost = host;
        Version = version;
        CurrentRound = round;
    }

    public bool IsHost { get; }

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

        if (!string.Equals(remoteSender, sender, StringComparison.Ordinal))
        {
            seq.Clear();
            remoteSender = sender;
        }

        if (State == ConnectionState.Disconnected)
        {
            State = ConnectionState.Ready;
        }
    }

    internal void ClearRemoteSender()
    {
        remoteSender = null;
        seq.Clear();
        if (State == ConnectionState.Ready)
        {
            State = ConnectionState.Disconnected;
        }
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
        return true;
    }

    public bool TryGetHealth(MonsterKey key, out MonsterHealthSnapshot value) => health.TryGetValue(key, out value);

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

        var key = (m.Sender, m.Ns, m.Type);
        if (seq.TryGetValue(key, out var last))
        {
            if (m.Seq <= last)
            {
                return false;
            }

            if (reliable && m.Seq > last + 1)
            {
                gap = true;
                resyncRequested = true;
            }
        }

        seq[key] = m.Seq;
        return true;
    }

    public void StartNewRound(RoundId round)
    {
        CurrentRound = round;
        seq.Clear();
        health.Clear();
        resyncRequested = false;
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
