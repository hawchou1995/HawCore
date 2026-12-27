#nullable disable warnings
namespace HawReplayFoundation;

public readonly record struct NetWorld(uint Number, ushort Checkpoint, NetWorldReason Reason);
