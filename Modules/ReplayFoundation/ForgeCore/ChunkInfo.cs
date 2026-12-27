#nullable disable warnings
namespace HawReplayFoundation;

public readonly record struct ChunkInfo(ushort Type, uint StartMs, uint EndMs, long Offset, int RawLength);
