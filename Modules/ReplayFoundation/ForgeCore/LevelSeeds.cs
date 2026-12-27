#nullable disable warnings
namespace HawReplayFoundation;

public readonly record struct LevelSeeds(int BuildSeed, int HostIdSeed, int SessionSeed);
