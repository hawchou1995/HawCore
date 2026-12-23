using System; using System.Collections.Generic; using System.Text.Json;
namespace HawCore;
public readonly record struct HawVersion(int Major,int Minor);
public readonly record struct RoundId(string Value);
public enum ConnectionState { Disconnected, Ready, Running, Rejected }
public enum HealthSource { Host, DamageSyncCompat, LocalFallback }
public readonly record struct MonsterKey(long Id);
public sealed class HawCoreRuntime { public bool IsHost { get; } public HawVersion Version { get; } public RoundId CurrentRound { get; private set; } public ConnectionState State { get; private set; } = ConnectionState.Disconnected; public HawCoreRuntime(bool host,HawVersion version,RoundId round){IsHost=host;Version=version;CurrentRound=round;} public void NewRound(RoundId round){CurrentRound=round;} }
