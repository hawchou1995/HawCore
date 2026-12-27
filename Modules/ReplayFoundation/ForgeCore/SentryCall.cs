#nullable disable warnings
using Player;

namespace HawReplayFoundation;

public readonly record struct SentryCall(SentryGunInstance Sentry, SentryStep Step, PlayerAgent? Actor);
