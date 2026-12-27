#nullable disable warnings
namespace HawReplayFoundation;

public sealed class ExpeditionFailedCheck
{
	internal static readonly ExpeditionFailedCheck Shared = new ExpeditionFailedCheck();

	public bool Native { get; internal set; }

	public bool Result { get; set; }
}
