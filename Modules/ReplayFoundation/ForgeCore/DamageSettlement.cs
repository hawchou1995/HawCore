#nullable disable warnings
namespace HawReplayFoundation;

public readonly record struct DamageSettlement(float HealthBefore, float HealthAfter)
{
	public float Dealt => HealthBefore - HealthAfter;
}
