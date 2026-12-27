#nullable disable warnings
namespace HawReplayAudio;

internal enum ListenerDecision
{
	Unavailable,
	ReuseExternal,
	KeepOwned,
	CreateOwned
}
