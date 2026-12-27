#nullable disable warnings
namespace HawReplayFoundation;

public readonly record struct GenerationAttemptTiming(int Generation, long StartedAt, long Frequency, bool Active, bool FactoryDone, bool Ready, bool Entered);
