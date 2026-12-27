#nullable disable warnings
namespace HawReplayFoundation;

public sealed class ExpeditionSuccessResult
{
	internal static readonly ExpeditionSuccessResult Shared = new ExpeditionSuccessResult();

	public bool Result { get; internal set; }
}
