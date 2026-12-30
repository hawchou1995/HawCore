using System;
using System.Buffers.Binary;
using System.Threading;
using System.Collections.Generic;
using Enemies;
using HarmonyLib;
using SNetwork;
using UnityEngine;

namespace HawCore;

// Binary batch wire format for host monster health over the existing 0xFFFD/HAWC envelope.
// Layout: [version:1][count:u16] + count * [monsterId:i64][health:f32][maxHealth:f32] (19 bytes + 16/entry).
// Envelope Seq is the snapshot sequence; CombatPanel v8 (0xFFFE/CMPL) is untouched.
public static class HawHealthWire
{
    public const string BatchType = "health.batch";
    public const byte FormatVersion = 1;
    public const int MaxEntriesPerBatch = 48;
    private const int HeaderBytes = 3;
    private const int EntryBytes = 16;

    public static byte[] EncodeBatch(IReadOnlyList<KeyValuePair<long, MonsterHealthSnapshot>> entries)
    {
        int count = Math.Min(entries.Count, MaxEntriesPerBatch);
        var payload = new byte[HeaderBytes + count * EntryBytes];
        payload[0] = FormatVersion;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(1, 2), (ushort)count);
        for (int i = 0; i < count; i++)
        {
            int offset = HeaderBytes + i * EntryBytes;
            var value = entries[i].Value;
            BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(offset, 8), entries[i].Key);
            BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(offset + 8, 4), value.Health);
            BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(offset + 12, 4), value.MaxHealth);
        }
        return payload;
    }

    public static bool TryDecodeBatch(byte[]? payload, long sequence, out List<KeyValuePair<long, MonsterHealthSnapshot>> entries)
    {
        entries = new List<KeyValuePair<long, MonsterHealthSnapshot>>();
        if (payload == null || payload.Length < HeaderBytes || payload[0] != FormatVersion) return false;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(1, 2));
        if (count > MaxEntriesPerBatch || payload.Length != HeaderBytes + count * EntryBytes) return false;
        for (int i = 0; i < count; i++)
        {
            int offset = HeaderBytes + i * EntryBytes;
            long id = BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(offset, 8));
            float health = BinaryPrimitives.ReadSingleLittleEndian(payload.AsSpan(offset + 8, 4));
            float maxHealth = BinaryPrimitives.ReadSingleLittleEndian(payload.AsSpan(offset + 12, 4));
            if (id <= 0L || !float.IsFinite(health) || !float.IsFinite(maxHealth) || maxHealth <= 0f) return false;
            entries.Add(new KeyValuePair<long, MonsterHealthSnapshot>(
                id, new MonsterHealthSnapshot(Math.Max(0f, health), maxHealth, HealthSource.Host, sequence, false)));
        }
        return true;
    }
}

// Merges frequent health changes into rate-limited batches with a periodic heartbeat so idle
// snapshots stay fresh and tracked entries eventually age out of host memory.
public sealed class HostHealthAggregator
{
    public const double MinSendIntervalSeconds = 0.1;
    public const double HeartbeatSeconds = 1.0;
    public const double IdlePruneSeconds = 30.0;

    private sealed class Entry
    {
        public float Health;
        public float MaxHealth;
        public double LastSeen;
        public double LastSent = double.NegativeInfinity;
        public bool Dirty;
    }

    private readonly Dictionary<long, Entry> entries = new();
    private double lastSend = double.NegativeInfinity;

    public int Count => entries.Count;

    public void Clear()
    {
        entries.Clear();
        lastSend = double.NegativeInfinity;
    }

    public void SyncAlive(IReadOnlyList<KeyValuePair<long, MonsterHealthSnapshot>> alive, double now)
    {
        if (alive == null) return;
        if (alive.Count == 0)
        {
            entries.Clear();
            return;
        }
        var aliveIds = new HashSet<long>();
        for (int i = 0; i < alive.Count; i++)
        {
            var item = alive[i];
            aliveIds.Add(item.Key);
            Track(item.Key, item.Value.Health, item.Value.MaxHealth, now);
        }
        var gone = new List<long>();
        foreach (var pair in entries)
            if (!aliveIds.Contains(pair.Key)) gone.Add(pair.Key);
        foreach (var key in gone) entries.Remove(key);
    }

    public void MarkAllDirty()
    {
        foreach (var entry in entries.Values) entry.Dirty = true;
    }

    public void Track(long monsterId, float health, float maxHealth, double now)
    {
        if (monsterId <= 0L || !float.IsFinite(health) || !float.IsFinite(maxHealth) || maxHealth <= 0f) return;
        health = Math.Max(0f, health);
        if (!entries.TryGetValue(monsterId, out var entry))
        {
            entries[monsterId] = new Entry { Health = health, MaxHealth = maxHealth, LastSeen = now, Dirty = true };
            return;
        }
        if (entry.Health != health || entry.MaxHealth != maxHealth) entry.Dirty = true;
        entry.Health = health;
        entry.MaxHealth = maxHealth;
        entry.LastSeen = now;
    }

    public bool Collect(double now, List<KeyValuePair<long, MonsterHealthSnapshot>> output)
        => Collect(now, output, false);

    public bool Collect(double now, List<KeyValuePair<long, MonsterHealthSnapshot>> output, bool allowEmptyHeartbeat)
    {
        output.Clear();
        var expired = new List<long>();
        foreach (var pair in entries)
            if (now - pair.Value.LastSeen > IdlePruneSeconds) expired.Add(pair.Key);
        foreach (var key in expired) entries.Remove(key);

        if (now - lastSend < MinSendIntervalSeconds) return false;
        foreach (var pair in entries)
        {
            var entry = pair.Value;
            if (!entry.Dirty && now - entry.LastSent < HeartbeatSeconds) continue;
            if (output.Count >= HawHealthWire.MaxEntriesPerBatch) break;
            output.Add(new KeyValuePair<long, MonsterHealthSnapshot>(
                pair.Key, new MonsterHealthSnapshot(entry.Health, entry.MaxHealth, HealthSource.Host, 0L, false)));
        }
        if (output.Count == 0)
        {
            if (!allowEmptyHeartbeat || now - lastSend < HeartbeatSeconds) return false;
            lastSend = now;
            return true;
        }

        foreach (var item in output)
        {
            var entry = entries[item.Key];
            entry.Dirty = false;
            entry.LastSent = now;
        }
        lastSend = now;
        return true;
    }
}

public readonly record struct HawNetworkContextSnapshot(
    bool Online, bool IsMaster, string LocalSender, string HostSender, string Round)
{
    public static readonly HawNetworkContextSnapshot Offline = new(false, false, "", "", "");
}

public static class GameHawNetworkContext
{
    public static bool IsMasterNow()
    {
        try { return SNet.IsMaster; } catch { return false; }
    }

    public static HawNetworkContextSnapshot Capture()
    {
        bool online = false;
        bool isMaster = false;
        string local = "";
        string host = "";
        string round = "";
        try { online = SNet.IsOnline && SNet.HasLocalPlayer; } catch { }
        if (!online) return HawNetworkContextSnapshot.Offline;
        try { isMaster = SNet.IsMaster; } catch { return HawNetworkContextSnapshot.Offline; }
        try { var localPlayer = SNet.LocalPlayer; if (localPlayer != null) local = localPlayer.Lookup.ToString(); } catch { }
        if (isMaster) host = local;
        else { try { var master = SNet.Master; if (master != null) host = master.Lookup.ToString(); } catch { } }
        try { round = RundownManager.SessionGUID ?? ""; } catch { }
        return new HawNetworkContextSnapshot(true, isMaster, local, host, round);
    }
}

public static class GameHawEnemyProbe
{
    // Main thread only (Unity Update -> HawNetPoller -> Tick). Returns null when the game API is
    // unavailable so the caller keeps its last snapshot instead of pruning every entry.
    public static List<KeyValuePair<long, MonsterHealthSnapshot>>? Capture()
    {
        // Agent.Awake/OnDestroy maintain the game's existing live registry. Enumerating
        // its values is proportional to registered agents, not all Unity scene objects.
        // Never fall back to Object.FindObjectsOfType: that global search stalls TOA
        // for ~135ms twice a second on the host, even outside a level.
        try
        {
            var registry = Agents.Agent.m_agentRegistry;
            if (registry == null) return null;
            var result = new List<KeyValuePair<long, MonsterHealthSnapshot>>();
            foreach (var agent in registry.Values)
            {
                if (agent == null) continue;
                try
                {
                    var enemy = agent.TryCast<EnemyAgent>();
                    if (enemy == null || !enemy.m_alive) continue;
                    ushort globalId = enemy.GlobalID;
                    if (globalId == 0) continue;
                    var damage = enemy.Damage;
                    if (damage == null) continue;
                    float health = damage.Health;
                    float maxHealth = damage.HealthMax;
                    if (!float.IsFinite(health) || !float.IsFinite(maxHealth) || maxHealth <= 0f) continue;
                    result.Add(new KeyValuePair<long, MonsterHealthSnapshot>(globalId,
                        new MonsterHealthSnapshot(Math.Max(0f, health), maxHealth, HealthSource.Host, 0L, false)));
                }
                catch { }
            }
            return result;
        }
        catch
        {
            // Unavailable or interrupted enumeration: never replace a complete
            // snapshot with a partial or synthetic empty snapshot.
            return null;
        }
    }
}

public static class HawHealthCaptureBridge
{
    // Non-null only on the active session host. Takes (networkMonsterId, health, maxHealth, now).
    public static Action<long, float, float, double>? HostSink;

    internal static void Emit(Dam_EnemyDamageBase damage)
    {
        var sink = HostSink;
        if (sink == null || damage == null) return;
        try
        {
            var owner = damage.Owner;
            if (owner == null) return;
            ushort globalId = owner.GlobalID;
            if (globalId == 0) return;
            sink(globalId, damage.Health, damage.HealthMax, Time.unscaledTime);
        }
        catch { }
    }
}

[HarmonyPatch(typeof(Dam_EnemyDamageBase), nameof(Dam_EnemyDamageBase.ProcessReceivedDamage))]
internal static class HawHealthProcessDamagePatch
{
    private static void Postfix(Dam_EnemyDamageBase __instance) => HawHealthCaptureBridge.Emit(__instance);
}

[HarmonyPatch(typeof(Dam_EnemyDamageBase), nameof(Dam_EnemyDamageBase.InstantDead))]
internal static class HawHealthInstantDeadPatch
{
    private static void Postfix(Dam_EnemyDamageBase __instance) => HawHealthCaptureBridge.Emit(__instance);
}

[HarmonyPatch(typeof(Dam_EnemyDamageBase), "Setup", new Type[] { typeof(EnemyAgent), typeof(float), typeof(float) })]
internal static class HawHealthSetupPatch
{
    private static void Postfix(Dam_EnemyDamageBase __instance) => HawHealthCaptureBridge.Emit(__instance);
}

public sealed class HawNetworkCoordinator : IDisposable
{
    public const double TickIntervalSeconds = 0.05;
    public const double HandshakeRetrySeconds = 4.0;
    private const double MaximumHandshakeRetrySeconds = 60.0;
    public const double HostProbeIntervalSeconds = 0.5;
    public const double HostSilenceRehandshakeSeconds = 5.0;

    private readonly HawCoreService service;
    private readonly HawConsumerApi consumer;
    private readonly IHawTransport transport;
    private readonly Func<HawNetworkContextSnapshot> contextProvider;
    private readonly Action<string>? log;
    private readonly HostHealthAggregator aggregator = new();
    private readonly List<KeyValuePair<long, MonsterHealthSnapshot>> collected = new();
    private readonly List<KeyValuePair<long, MonsterHealthSnapshot>> batch = new();
    private readonly Action<long, float, float, double> hostSink;
    private readonly Func<List<KeyValuePair<long, MonsterHealthSnapshot>>>? aliveProbe;

    private HandshakeTransport? handshake;
    private bool hasSession;
    private bool activeIsHost;
    private string activeLocal = "";
    private string activeHost = "";
    private string activeRound = "";
    private long healthSeq;
    private double lastTickAt = double.NegativeInfinity;
    // A deadline is created only after a terminal result; never count time spent awaiting ACK as backoff.
    private double nextHandshakeRetryAt = double.NaN;
    private double handshakeRetryDelay = HandshakeRetrySeconds;
    private double lastPruneAt = double.NegativeInfinity;
    private bool disposed;
    private long sessionToken;
    private double lastHostFrameAt = double.NegativeInfinity;
    private double lastProbeAt = double.NegativeInfinity;
    private long scoreSeq;
    private double lastScoreSentAt = double.NegativeInfinity;
    private readonly Dictionary<ulong, long> lastSentScoreVersions = new();
    private readonly HashSet<string> lastReadyPeers = new(StringComparer.Ordinal);
    private long lastReadyRevision;
    private HandshakeTransportState lastHandshakeState;
    private bool scoreForceSend;

    public HawNetworkCoordinator(HawCoreService service, HawConsumerApi consumer, IHawTransport transport,
        Func<HawNetworkContextSnapshot> contextProvider, Action<string>? log = null)
        : this(service, consumer, transport, contextProvider, log, null)
    {
    }

    public HawNetworkCoordinator(HawCoreService service, HawConsumerApi consumer, IHawTransport transport,
        Func<HawNetworkContextSnapshot> contextProvider, Action<string>? log,
        Func<List<KeyValuePair<long, MonsterHealthSnapshot>>>? aliveProbe)
    {
        this.service = service ?? throw new ArgumentNullException(nameof(service));
        this.consumer = consumer ?? throw new ArgumentNullException(nameof(consumer));
        this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
        this.contextProvider = contextProvider ?? throw new ArgumentNullException(nameof(contextProvider));
        this.log = log;
        this.aliveProbe = aliveProbe;
        hostSink = ObserveHealth;
        this.transport.Received += OnTransportReceived;
    }

    public void ObserveHealth(long monsterId, float health, float maxHealth, double now)
    {
        if (!hasSession || !activeIsHost) return;
        aggregator.Track(monsterId, health, maxHealth, now);
    }

    public void Tick(double now)
    {
        if (disposed) return;
        if (hasSession) CombatScoreSync.Activate(service);
        if (transport is SnetTransport snet) snet.Pump();
        if (now - lastTickAt < TickIntervalSeconds) return;
        lastTickAt = now;

        HawNetworkContextSnapshot ctx;
        try { ctx = contextProvider(); } catch { ctx = HawNetworkContextSnapshot.Offline; }
        string hostSender = ctx.IsMaster ? ctx.LocalSender : ctx.HostSender;
        bool valid = ctx.Online && !string.IsNullOrWhiteSpace(ctx.LocalSender)
            && !string.IsNullOrWhiteSpace(hostSender) && !string.IsNullOrEmpty(ctx.Round);
        if (!valid)
        {
            if (hasSession) TeardownSession();
            return;
        }

        if (!hasSession || activeIsHost != ctx.IsMaster || activeLocal != ctx.LocalSender
            || activeHost != hostSender || activeRound != ctx.Round)
        {
            StartSession(now, ctx, hostSender);
        }

        if (activeIsHost)
        {
            if (now - lastProbeAt >= HostProbeIntervalSeconds)
            {
                lastProbeAt = now;
                ProbeAlive(now);
            }
            if (now - lastPruneAt >= 0.5)
            {
                service.PruneExpiredHealth();
                lastPruneAt = now;
            }
            RefreshReadyTracking();
            FlushHost(now, ctx.Round);
            FlushScores(now, ctx.Round);
        }
        else if (handshake != null)
        {
            handshake.Tick(now);
            var state = handshake.State;
            if (state == HandshakeTransportState.Ready)
            {
                ResetRetrySchedule();
                if (lastHandshakeState != HandshakeTransportState.Ready) lastHostFrameAt = now;
                if (now - lastHostFrameAt > HostSilenceRehandshakeSeconds)
                {
                    Rehandshake(now, ctx.Round);
                    lastHandshakeState = handshake.State;
                    return;
                }
            }
            lastHandshakeState = state;
            if (state == HandshakeTransportState.TimedOut || state == HandshakeTransportState.Rejected)
            {
                if (double.IsNaN(nextHandshakeRetryAt))
                {
                    nextHandshakeRetryAt = now + handshakeRetryDelay;
                    handshakeRetryDelay = Math.Min(handshakeRetryDelay * 2, MaximumHandshakeRetrySeconds);
                }
                else if (now >= nextHandshakeRetryAt)
                {
                    // Reset before sending: the transport can synchronously receive a reply, including rejection.
                    nextHandshakeRetryAt = double.NaN;
                    handshake.Reset(ctx.Round, false);
                    handshake.StartClient(now);
                    lastHandshakeState = handshake.State;
                    if (lastHandshakeState == HandshakeTransportState.Ready) ResetRetrySchedule();
                }
            }
        }
    }

    private void ProbeAlive(double now)
    {
        if (aliveProbe == null) return;
        List<KeyValuePair<long, MonsterHealthSnapshot>> alive;
        try { alive = aliveProbe(); } catch { return; }
        if (alive == null) return;
        aggregator.SyncAlive(alive, now);
    }

    private void ResetRetrySchedule()
    {
        nextHandshakeRetryAt = double.NaN;
        handshakeRetryDelay = HandshakeRetrySeconds;
    }

    private void Rehandshake(double now, string round)
    {
        ResetRetrySchedule();
        // Same-round silent rehandshake: preserve the verified token and sequence watermark.
        consumer.ResetHandshakeForRehandshake();
        handshake?.Reset(round, false);
        handshake?.StartClient(now);
        lastHostFrameAt = now;
    }

    private static long tokenSeed = DateTime.UtcNow.Ticks;

    private static long NewSessionToken()
    {
        long value = Interlocked.Increment(ref tokenSeed);
        return value == 0L ? 1L : value;
    }

    private void StartSession(double now, HawNetworkContextSnapshot ctx, string hostSender)
    {
        TeardownSession();
        activeIsHost = ctx.IsMaster;
        activeLocal = ctx.LocalSender;
        activeHost = hostSender;
        activeRound = ctx.Round;
        hasSession = true;

        service.SetHostRole(ctx.IsMaster);
        service.StartNewRound(new RoundId(ctx.Round));
        service.ScoreSessionActive = true;
        consumer.ResetHandshake();
        lastReadyPeers.Clear();
        lastReadyRevision = 0;
        scoreForceSend = false;
        scoreSeq = 0;
        lastScoreSentAt = double.NegativeInfinity;
        lastSentScoreVersions.Clear();
        CombatScoreSync.Activate(service);

        var advertised = new HawVersion(Protocol.Version, Protocol.ScoreOptionalMinor);
        if (activeIsHost)
        {
            sessionToken = NewSessionToken();
            healthSeq = 0;
            // StartSession seeds once below; do not immediately recapture in Tick.
            lastProbeAt = now;
            handshake = new HandshakeTransport(transport, advertised, true,
                ctx.LocalSender, ctx.Round, log, null, null, () => sessionToken);
            HawHealthCaptureBridge.HostSink = hostSink;
            service.Kills.BeginSession(sessionToken, ctx.Round, ctx.LocalSender, SendKillToCapablePeers, log);
            service.HostKillSessionActive = true;
            if (ulong.TryParse(ctx.LocalSender, out ulong localLookup)) service.EnsureKnownScorePlayer(localLookup);
            if (HostKillCapture.Installed) HostKillCapture.Sink = service.Kills.CaptureSink;
            aggregator.Clear();
            ProbeAlive(now);
        }
        else
        {
            handshake = new HandshakeTransport(transport, advertised, false,
                ctx.LocalSender, ctx.Round, log, new HandshakeBinding(consumer), sender => SameSender(sender, activeHost))
            {
                SendTarget = hostSender
            };
            lastHostFrameAt = now;
            lastHandshakeState = HandshakeTransportState.Idle;
            handshake.StartClient(now);
            service.Kills.BeginClientSession(ctx.Round, hostSender, log);
        }
    }
    private bool SendKillToCapablePeers(MessageEnvelope envelope)
    {
        var peers = handshake?.KillReadyPeers;
        if (peers == null || peers.Count == 0) return false;
        if (transport is SnetTransport snet)
        {
            snet.SendTo(envelope, peers);
            return true;
        }
        transport.Send(envelope);
        return true;
    }

    private void FlushHost(double now, string round)
    {
        var peers = handshake?.ReadyPeers;
        int peerCount = peers?.Count ?? 0;
        if (!aggregator.Collect(now, collected, peerCount > 0)) return;
        long envelopeSeq = ++healthSeq;
        batch.Clear();
        for (int i = 0; i < collected.Count; i++)
        {
            var value = collected[i].Value;
            batch.Add(new KeyValuePair<long, MonsterHealthSnapshot>(
                collected[i].Key, new MonsterHealthSnapshot(value.Health, value.MaxHealth, HealthSource.Host, envelopeSeq, false)));
        }
        try
        {
            foreach (var item in batch) service.PublishHealth(new MonsterKey(item.Key), item.Value);
            if (peerCount == 0) return;
            var envelope = new MessageEnvelope(Protocol.Version, Protocol.HawCoreNamespace, HawHealthWire.BatchType,
                round, activeLocal, envelopeSeq, sessionToken, HawHealthWire.EncodeBatch(batch));
            if (transport is SnetTransport snet) snet.SendTo(envelope, peers!);
            else transport.Send(envelope);
        }
        catch (Exception error)
        {
            log?.Invoke("[HawCore] host health send failed: " + error.GetType().Name);
        }
    }

    // Tracks Ready changes by revision and peer identity (not only by count): a same-count reconnect or
    // swap marks live monsters dirty and forces a score resend so newly Ready peers get current state.
    private void RefreshReadyTracking()
    {
        var peers = handshake?.ReadyPeers;
        long revision = handshake?.ReadyRevision ?? 0L;
        int count = peers?.Count ?? 0;
        bool changed = revision != lastReadyRevision;
        if (!changed)
        {
            int matches = 0;
            if (peers != null)
                foreach (var peer in peers)
                    if (lastReadyPeers.Contains(peer)) matches++;
            changed = matches != count || lastReadyPeers.Count != count;
        }
        if (!changed) return;
        lastReadyRevision = revision;
        lastReadyPeers.Clear();
        if (peers != null)
            foreach (var peer in peers)
            {
                lastReadyPeers.Add(peer);
                if (ulong.TryParse(peer, out ulong lookup)) service.EnsureKnownScorePlayer(lookup);
            }
        if (count == 0) return;
        aggregator.MarkAllDirty();
        scoreForceSend = true;
    }

    // Cumulative score snapshots are independent of health: they are sent on row change, periodic
    // heartbeat, and every Ready (re)join, even when no health entries exist.
    private void FlushScores(double now, string round)
    {
        var peers = handshake?.ScoreReadyPeers;
        if (peers == null || peers.Count == 0) return;
        TeamScoreRow[] rows = service.SnapshotScoreRows();
        bool changed = rows.Length != lastSentScoreVersions.Count;
        if (!changed)
        {
            for (int i = 0; i < rows.Length; i++)
            {
                if (!lastSentScoreVersions.TryGetValue(rows[i].Lookup, out long version) || version != rows[i].Version)
                {
                    changed = true;
                    break;
                }
            }
        }
        if (!scoreForceSend)
        {
            if (changed)
            {
                if (now - lastScoreSentAt < TeamScoreSync.MinSendIntervalSeconds) return;
            }
            else if (now - lastScoreSentAt < TeamScoreSync.HeartbeatSeconds)
            {
                return;
            }
        }
        long seq = ++scoreSeq;
        var envelope = new MessageEnvelope(Protocol.Version, Protocol.HawCoreNamespace, TeamScoreWire.SnapshotType,
            round, activeLocal, seq, sessionToken, TeamScoreWire.Encode(service.ScoreRoundKey, rows));
        try
        {
            if (transport is SnetTransport snet) snet.SendTo(envelope, peers);
            else transport.Send(envelope);
        }
        catch (Exception error)
        {
            log?.Invoke("[HawCore] host score send failed: " + error.GetType().Name);
            return;
        }
        lastScoreSentAt = now;
        scoreForceSend = false;
        lastSentScoreVersions.Clear();
        for (int i = 0; i < rows.Length; i++) lastSentScoreVersions[rows[i].Lookup] = rows[i].Version;
        TeamScoreDiagnostics.Increment(ref TeamScoreDiagnostics.Sent);
    }

    private void OnTransportReceived(MessageEnvelope envelope)
    {
        if (!hasSession || activeIsHost) return;
        if (!string.Equals(envelope.Round, activeRound, StringComparison.Ordinal)) return;
        if (!SameSender(envelope.Sender, activeHost)) return;
        bool isHealth = string.Equals(envelope.Type, HawHealthWire.BatchType, StringComparison.Ordinal);
        bool isKill = string.Equals(envelope.Type, HostKillWire.EventType, StringComparison.Ordinal);
        bool isScore = string.Equals(envelope.Type, TeamScoreWire.SnapshotType, StringComparison.Ordinal);
        if (!isHealth && !isKill && !isScore) return;
        try
        {
            if (isHealth)
            {
                HawNetDiagnostics.Increment(ref HawNetDiagnostics.HealthReceived);
                if (service.AcceptMessage(envelope, true, out _))
                {
                    // Only health batches refresh the host liveness timer and verified health session.
                    lastHostFrameAt = lastTickAt;
                }
                else
                {
                    HawNetDiagnostics.Increment(ref HawNetDiagnostics.HealthRejected);
                    HawNetDiagnostics.Log("health.batch rejected", log);
                }
            }
            else if (isKill)
            {
                if (!service.Kills.TryDispatchRemote(envelope, service))
                {
                    HawNetDiagnostics.Log("kill.event rejected", log);
                }
            }
            else
            {
                TeamScoreDiagnostics.Increment(ref TeamScoreDiagnostics.Received);
                if (!service.AcceptMessage(envelope, true, out _))
                {
                    TeamScoreDiagnostics.Increment(ref TeamScoreDiagnostics.Rejected);
                    HawNetDiagnostics.Log("score.snapshot rejected", log);
                }
            }
        }
        catch { }
    }

    private void TeardownSession()
    {
        bool wasHost = activeIsHost;
        handshake?.Dispose();
        handshake = null;
        hasSession = false;
        ResetRetrySchedule();
        lastHandshakeState = HandshakeTransportState.Idle;
        lastReadyPeers.Clear();
        lastReadyRevision = 0;
        scoreForceSend = false;
        lastSentScoreVersions.Clear();
        if (ReferenceEquals(HawHealthCaptureBridge.HostSink, hostSink)) HawHealthCaptureBridge.HostSink = null;
        service.HostKillSessionActive = false;
        service.ScoreSessionActive = false;
        service.Kills.EndSession();
        CombatScoreSync.Deactivate(service);
        if (wasHost)
        {
            if (ReferenceEquals(HostKillCapture.Sink, service.Kills.CaptureSink)) HostKillCapture.Sink = null;
            if (HostKillCapture.Installed) HostKillCapture.Reset();
        }
        aggregator.Clear();
        consumer.ResetHandshake();
        if (transport is SnetTransport) SnetTransport.ResetPending();
    }

    internal static bool SameSender(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal)) return true;
        return ulong.TryParse(a, out var ua) && ulong.TryParse(b, out var ub) && ua == ub;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        transport.Received -= OnTransportReceived;
        TeardownSession();
    }
}

public sealed class HawNetPoller : MonoBehaviour
{
    public HawNetPoller(IntPtr pointer) : base(pointer)
    {
    }

    private void Update()
    {
        try
        {
            float now = Time.unscaledTime;
            try { HawCorePlugin.Current?.TickNetwork(now); } catch { }
            HUDFix.HealthDisplayRuntime.Tick(now);
        }
        catch { }
    }
}
