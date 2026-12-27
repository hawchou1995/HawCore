#nullable disable warnings
namespace HawReplayFoundation;

public enum NetWorldReason : byte
{
	None,
	Session,
	Build,
	Cleanup,
	Host,
	Checkpoint
}
