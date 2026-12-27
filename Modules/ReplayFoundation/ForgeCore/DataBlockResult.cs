#nullable disable warnings
namespace HawReplayFoundation;

public enum DataBlockResult
{
	Free,
	Added,
	AlreadyAdded,
	Conflict,
	ReadbackFailed,
	AuditFailed
}
