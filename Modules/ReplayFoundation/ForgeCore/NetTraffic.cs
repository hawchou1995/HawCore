#nullable disable warnings
namespace HawReplayFoundation;

public readonly record struct NetTraffic(long Messages, long Bytes, long LossyMessages, long LossyBytes);
