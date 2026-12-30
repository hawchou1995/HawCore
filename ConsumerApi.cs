using System;
using System.Threading;

namespace HawCore;

// Stable consumer-facing API: handshake state, Host health snapshot with round metadata, parameters
// and the event channel. Health is exposed ONLY when the handshake is Ready and the cached snapshot
// is Host-authored, non-stale and has a usable MaxHealth; nothing else is reported as online success.
public enum HawConsumerHandshake
{
    None,
    Ready,
    Degraded
}

public readonly struct HawHostHealth
{
    public readonly float Health;
    public readonly float MaxHealth;
    public readonly string Round;
    public readonly long Sequence;

    public HawHostHealth(float health, float maxHealth, string round, long sequence)
    {
        Health = health;
        MaxHealth = maxHealth;
        Round = round ?? string.Empty;
        Sequence = sequence;
    }
}

public sealed class HawConsumerApi
{
    private readonly HawCoreService service;
    private readonly Action<string>? log;
    private int handshake;

    public HawConsumerApi(HawCoreService service, Action<string>? log = null)
    {
        this.service = service ?? throw new ArgumentNullException(nameof(service));
        this.log = log;
    }

    public HawConsumerHandshake HandshakeState
    {
        get
        {
            var value = Volatile.Read(ref handshake);
            return value == 1 ? HawConsumerHandshake.Ready : value == 2 ? HawConsumerHandshake.Degraded : HawConsumerHandshake.None;
        }
    }

    public bool IsReady => Volatile.Read(ref handshake) == 1;

    public string Version => service.Version.Major + "." + service.Version.Minor;

    // Shared hit-pulse / kill-chain window (ms), refreshed from the active rundown's weapon pool.
    public int CombatComboWindowMs => CombatComboTiming.WindowMs;

    public string Round => service.CurrentRound.Value;

    public bool RegisterParam(string key, object value) => service.RegisterParam(key, value);

    public bool TryGetParam(string key, out object value) => service.TryGet(key, out value);

    public void SubscribeEvent(string topic, Action<object> handler)
    {
        if (handler != null)
        {
            service.Events.Subscribe<object>(topic, handler);
        }
    }

    public void PublishEvent(string topic, object payload) => service.Events.Publish<object>(topic, payload);

    public bool AcceptEnvelope(MessageEnvelope message, bool reliable, out bool gap) => service.AcceptMessage(message, reliable, out gap);

    public bool TryGetHostHealth(long monsterId, out HawHostHealth health)
    {
        health = default;
        if (!IsReady)
        {
            return false;
        }
        if (!service.TryGetHealth(new MonsterKey(monsterId), out var snapshot))
        {
            return false;
        }
        if (snapshot.Source != HealthSource.Host || snapshot.Stale || snapshot.MaxHealth <= 0f)
        {
            return false;
        }
        health = new HawHostHealth(snapshot.Health, snapshot.MaxHealth, Round, snapshot.Sequence);
        return true;
    }

    // True only on the local active host with capture hooks installed and our sink bound.
    public bool HostKillCaptureActive =>
        service.IsHost && service.HostKillSessionActive && HostKillCapture.Installed
        && ReferenceEquals(HostKillCapture.Sink, service.Kills.CaptureSink);

    // Local-host-only supplementary attribution hint; never forwarded over the network.
    public void HintHostKill(IntPtr enemy, ulong attacker, byte cause, sbyte sleeping)
    {
        if (!HostKillCaptureActive) return;
        try { HostKillCapture.Hint(enemy, attacker, cause, sleeping); } catch { }
    }

    public IDisposable SubscribeHostKills(Action<long, long, ushort, ulong, float, byte, bool, sbyte, bool> callback)
        => service.Kills.Subscribe(callback);

    internal void ResetHandshakeForRehandshake()
    {
        Volatile.Write(ref handshake, 0);
        service.ClearRemoteSenderForRehandshake();
    }
    public void MarkHandshakeReady(string round, string remoteSender)
        => MarkHandshakeReady(round, remoteSender, 0);

    public void MarkHandshakeReady(string round, string remoteSender, int negotiatedMinor)
    {
        if (!string.Equals(service.CurrentRound.Value, round ?? string.Empty, StringComparison.Ordinal))
        {
            service.StartNewRound(new RoundId(round ?? string.Empty));
        }
        service.SetHostSessionPolicy(negotiatedMinor);
        if (!string.IsNullOrWhiteSpace(remoteSender))
        {
            service.SetRemoteSender(remoteSender);
        }
        Volatile.Write(ref handshake, 1);
        log?.Invoke($"[HawCore] handshake Ready; round={round}; Host health exposure enabled (Host/non-stale only)");
    }

    public void MarkHandshakeFailed(string reason) => MarkHandshakeFailed(reason, true);

    internal void MarkHandshakeFailed(string reason, bool retireSessionToken)
    {
        Volatile.Write(ref handshake, 2);
        if (retireSessionToken) service.ClearRemoteSender();
        else service.ClearRemoteSenderForRehandshake();
        log?.Invoke("[HawCore] handshake failed/degraded: " + (reason ?? "unknown"));
    }

    public void ResetHandshake()
    {
        Volatile.Write(ref handshake, 0);
        service.ClearRemoteSender();
        log?.Invoke("[HawCore] handshake state reset to None; Host health exposure disabled");
    }

    // Only called from the verified handshake ACK path after sender/round/capability checks.
    internal bool BindVerifiedHostSessionToken(long token) => service.AcceptHostSessionToken(token);
    internal string? VerifiedSender => service.VerifiedSender;
}


// Connects a HandshakeTransport outcome to the consumer API: Ready exposes the round and Host
// health; Rejected/TimedOut degrades the consumer so cached data is not reported as online success.
public sealed class HandshakeBinding
{
    private readonly HawConsumerApi consumer;

    public HandshakeBinding(HawConsumerApi consumer)
    {
        this.consumer = consumer ?? throw new ArgumentNullException(nameof(consumer));
    }

    public void Apply(HandshakeTransportState state, string round, string remoteSender)
        => Apply(state, round, remoteSender, null);

    internal void ApplyHostSessionToken(string round, string sender, long token)
    {
        if (token == 0L || string.IsNullOrWhiteSpace(sender)) return;
        if (!string.Equals(consumer.Round, round ?? string.Empty, StringComparison.Ordinal)) return;
        if (consumer.VerifiedSender != null
            && !HawNetworkCoordinator.SameSender(consumer.VerifiedSender, sender)) return;
        consumer.BindVerifiedHostSessionToken(token);
    }
    public void Apply(HandshakeTransportState state, string round, string remoteSender, HawVersion? negotiated)
    {
        if (state == HandshakeTransportState.Ready)
        {
            consumer.MarkHandshakeReady(round, remoteSender, negotiated?.Minor ?? 0);
        }
        else if (state == HandshakeTransportState.Rejected || state == HandshakeTransportState.TimedOut)
        {
            // Same host / same round retry failure only disables reads and clears stale health;
            // host migration, round change or a different verified sender still retires the token.
            bool sameSession = string.Equals(consumer.Round, round ?? string.Empty, StringComparison.Ordinal)
                && (string.IsNullOrWhiteSpace(remoteSender)
                    || string.Equals(consumer.VerifiedSender, remoteSender, StringComparison.Ordinal)
                    || (consumer.VerifiedSender != null
                        && HawNetworkCoordinator.SameSender(consumer.VerifiedSender, remoteSender)));
            consumer.MarkHandshakeFailed(state.ToString(), !sameSession);
        }
    }

    public void Reset(bool retireSessionToken = true)
    {
        if (retireSessionToken) consumer.ResetHandshake();
        else consumer.ResetHandshakeForRehandshake();
    }
}
