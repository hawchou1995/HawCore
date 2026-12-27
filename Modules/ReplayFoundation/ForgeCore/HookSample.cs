#nullable disable warnings
namespace HawReplayFoundation;

public readonly record struct HookSample(HookSection Section, long Calls, long Ticks, long MaxTicks, long Bytes, long MaxBytes);
