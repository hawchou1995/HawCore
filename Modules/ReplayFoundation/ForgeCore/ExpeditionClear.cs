#nullable disable warnings
namespace HawReplayFoundation;

public readonly record struct ExpeditionClear(uint RundownId, int Tier, int Index, bool Main, bool Secondary, bool Third, bool AllClear, bool NoBooster);
