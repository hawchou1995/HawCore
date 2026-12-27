#nullable disable warnings
namespace HawReplayFoundation;

public readonly record struct OwnHitPrediction(float Damage, bool Kill, uint EnemyType, bool Confirmable);
