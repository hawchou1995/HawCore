#nullable disable warnings
namespace HawReplayFoundation;

internal struct PredictionClosure
{
	public float AmountDelta;

	public int KillDelta;

	public bool ShowKill;

	public int Unmatched;

	public readonly bool Changed
	{
		get
		{
			if (AmountDelta == 0f)
			{
				return KillDelta != 0;
			}
			return true;
		}
	}
}
