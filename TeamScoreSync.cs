using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;

namespace HawCore;

// Independent bounded HAWC message carrying cumulative per-player score rows for one round.
// Layout: [version:1][count:u16][roundKey:i64] + count * [lookup:u64][minor:i32][elite:i32][boss:i32]
//         [hitPoints:i32][killBonus:i32][total:i32][version:i64] (11 bytes + 40 bytes/row, max 32 rows).
// Envelope Seq is the host score-snapshot sequence, Ack is the host session token, Round is the round id.
public static class TeamScoreWire
{
    public const string SnapshotType = "score.snapshot";
    public const byte FormatVersion = 1;
    public const int MaxRows = 32;
    public const int HeaderBytes = 11;
    public const int RowBytes = 40;

    public static byte[] Encode(long roundKey, IReadOnlyList<TeamScoreRow>? rows)
    {
        int count = rows?.Count ?? 0;
        var payload = new byte[HeaderBytes + count * RowBytes];
        payload[0] = FormatVersion;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(1, 2), (ushort)count);
        BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(3, 8), roundKey);
        for (int i = 0; i < count; i++)
        {
            var row = rows![i];
            int offset = HeaderBytes + i * RowBytes;
            BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(offset, 8), row.Lookup);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(offset + 8, 4), row.MinorKills);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(offset + 12, 4), row.EliteKills);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(offset + 16, 4), row.BossKills);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(offset + 20, 4), row.HitPoints);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(offset + 24, 4), row.KillBonus);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(offset + 28, 4), row.Total);
            BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(offset + 32, 8), row.Version);
        }
        return payload;
    }

    public static bool TryDecode(byte[]? payload, out long roundKey, out TeamScoreRow[] rows)
    {
        roundKey = 0L;
        rows = Array.Empty<TeamScoreRow>();
        if (payload == null || payload.Length < HeaderBytes || payload[0] != FormatVersion) return false;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(1, 2));
        if (count > MaxRows || payload.Length != HeaderBytes + count * RowBytes) return false;
        long key = BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(3, 8));
        if (key == 0L) return false;
        var result = new TeamScoreRow[count];
        HashSet<ulong>? seen = count > 1 ? new HashSet<ulong>() : null;
        for (int i = 0; i < count; i++)
        {
            int offset = HeaderBytes + i * RowBytes;
            ulong lookup = BinaryPrimitives.ReadUInt64LittleEndian(payload.AsSpan(offset, 8));
            int minor = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(offset + 8, 4));
            int elite = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(offset + 12, 4));
            int boss = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(offset + 16, 4));
            int hit = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(offset + 20, 4));
            int bonus = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(offset + 24, 4));
            int total = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(offset + 28, 4));
            long version = BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(offset + 32, 8));
            if (lookup == 0UL || version < 0L || minor < 0 || elite < 0 || boss < 0
                || hit < 0 || bonus < 0 || total < 0) return false;
            // Version 0 is reserved for an explicit authoritative zero row (all values must be zero).
            if (version == 0L && (minor != 0 || elite != 0 || boss != 0 || hit != 0 || bonus != 0 || total != 0)) return false;
            if (total != TeamScoreLedger.SaturateAdd(hit, bonus)) return false;
            if (seen != null && !seen.Add(lookup)) return false;
            result[i] = new TeamScoreRow(lookup, minor, elite, boss, hit, bonus, total, version);
        }
        roundKey = key;
        rows = result;
        return true;
    }
}

// Public value contract for consumers: cumulative row values only; local immediate hints stay outside TryGetPlayer.
public enum CombatScoreTrust
{
    Unavailable = 0,
    LocalEstimate = 1,
    Synced = 2
}

// Production integration point for the core shared combat statistics (no panel DLL dependency, no damage patch):
// call RecordEffectiveDamage once for each already-deduplicated, confirmed effective player health loss value.
// The host ledger converts it to hit points with the shared TeamScoreLedger.RecordEffectiveDamage rule; clients ignore it.
public static class TeamScoreSync
{
    public const double MinSendIntervalSeconds = 0.1;
    public const double HeartbeatSeconds = 1.0;

    // Production integration entry for the core shared stats: one call per confirmed, deduplicated effective loss.
    // Host roster integration: report a team member lookup so an unscored player gets an authoritative zero row.
    public static void RegisterPlayer(ulong playerLookup)
    {
        var service = CombatScoreSync.Active;
        if (service == null) return;
        service.EnsureKnownScorePlayer(playerLookup);
    }
    public static void RecordEffectiveDamage(ulong playerLookup, double effectiveLoss)
    {
        var service = CombatScoreSync.Active;
        if (service == null) return;
        service.RecordEffectiveDamage(playerLookup, effectiveLoss);
    }

    public static bool IsConnected => CombatScoreSync.Trust == CombatScoreTrust.Synced;
}

// Stable consumer-facing static entry. Cumulative values are host-authoritative:
// the host reads its own ledger, clients read only the latest full rows of the current host/round/session.
// Trust separates an unavailable service from a live session whose UI must fall back to its local estimate.
public static class CombatScoreSync
{
    private static HawCoreService? active;

    internal static void Activate(HawCoreService service) => Volatile.Write(ref active, service);

    internal static void Deactivate(HawCoreService service)
    {
        if (ReferenceEquals(Volatile.Read(ref active), service)) Volatile.Write(ref active, null);
    }

    internal static HawCoreService? Active => Volatile.Read(ref active);

    private static HawCoreService? Resolve()
    {
        var current = Volatile.Read(ref active);
        if (current != null) return current;
        try { return HawCorePlugin.Current?.Service; } catch { return null; }
    }

    public static CombatScoreTrust Trust => Resolve()?.ScoreTrust ?? CombatScoreTrust.Unavailable;

    public static bool TryGetPlayer(ulong lookup, out int minor, out int elite, out int boss,
        out int totalPoints, out int hitPoints, out int killPoints, out long revision)
    {
        minor = elite = boss = totalPoints = hitPoints = killPoints = 0;
        revision = 0L;
        var service = Resolve();
        if (service == null) return false;
        return service.TryGetCombatScore(lookup, out minor, out elite, out boss, out totalPoints, out hitPoints, out killPoints, out revision);
    }

    // Shared combo window (ms) for the UI's local kill-streak hint fade/expiry: max(3000, slowest full reload + 500).
    public static int ComboWindowMs => CombatComboTiming.WindowMs;

    // Local immediate hint helper only; never add this to the cumulative TryGetPlayer total.
    public static int ComboBonusForStreak(int streak) => TeamScoreLedger.BonusForStreak(streak);
}

internal static class TeamScoreDiagnostics
{
    public static int Sent;
    public static int Received;
    public static int Accepted;
    public static int Rejected;
    public static int Duplicate;

    public static int Count(ref int counter) => Volatile.Read(ref counter);
    public static void Increment(ref int counter) => Interlocked.Increment(ref counter);

    internal static void ResetForTest()
    {
        Sent = Received = Accepted = Rejected = Duplicate = 0;
    }
}
