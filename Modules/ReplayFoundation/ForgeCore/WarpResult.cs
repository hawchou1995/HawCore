#nullable disable warnings
namespace HawReplayFoundation;

public readonly record struct WarpResult(bool Accepted, bool Landed, float Distance, WarpRefusal Refusal);
