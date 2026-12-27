#nullable disable warnings
namespace HawReplayFoundation;

public readonly record struct SessionPlayer(ulong Lookup, bool IsBot, bool IsLocal);
