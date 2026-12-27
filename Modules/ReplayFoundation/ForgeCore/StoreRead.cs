#nullable disable warnings
namespace HawReplayFoundation;

public readonly record struct StoreRead<T>(StoreStatus Status, T? Value, string Detail);
