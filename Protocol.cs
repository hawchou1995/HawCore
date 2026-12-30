using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HawCore
{
    public readonly record struct MessageEnvelope(int Haw, string Ns, string Type, string Round, string Sender, long Seq, long Ack, byte[] Payload)
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString
        };

        public byte[] Encode()
        {
            var value = Payload is null ? this with { Payload = Array.Empty<byte>() } : this;
            return JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        }

        public static MessageEnvelope Decode(byte[] bytes)
        {
            if (bytes is null)
            {
                throw new ArgumentNullException(nameof(bytes));
            }

            var value = JsonSerializer.Deserialize<MessageEnvelope>(bytes, JsonOptions);
            return value.Payload is null ? value with { Payload = Array.Empty<byte>() } : value;
        }
    }

    public readonly record struct HandshakeHello(IReadOnlyList<int> Majors, IReadOnlyList<int> Minors, string Sender);

    public readonly record struct HandshakeAck(bool Accepted, int Major, int Minor, string Round, string Sender);

    public readonly record struct HandshakeReady(string Round, string Sender);

    public readonly record struct HandshakeResult(bool Accepted, HawVersion Version);

    public readonly record struct MonsterHealthSnapshot(float Health, float MaxHealth, HealthSource Source, long Sequence, bool Stale);

    public static class Protocol
    {
        public const int Version = 1;
        public const int Minor = 1;
        // Optional kill-sync capability advertised in HELLO minors without changing the 1/1 baseline.
        public const int KillOptionalMinor = 2;
        // Optional cumulative team-score snapshot capability; only Ready peers that negotiated it receive rows.
        public const int ScoreOptionalMinor = 3;
        public const string HawCoreNamespace = "hawcore";
        public const string CombatPanelNamespace = "combatpanel";
        public static bool SupportsHostKills(int negotiatedMinor) => negotiatedMinor >= KillOptionalMinor;
        public static bool SupportsTeamScore(int negotiatedMinor) => negotiatedMinor >= ScoreOptionalMinor;

        public static bool IsKnownNamespace(string? ns) =>
            string.Equals(ns, HawCoreNamespace, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ns, CombatPanelNamespace, StringComparison.OrdinalIgnoreCase);
    }
}
