#nullable disable warnings
namespace HawReplayFoundation;

public enum ContentMatch : byte
{
	Unknown,
	Shared,
	Mismatched,
	OnlyHere,
	OnlyThere
}
