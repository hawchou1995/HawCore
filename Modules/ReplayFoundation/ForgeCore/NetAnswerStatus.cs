#nullable disable warnings
namespace HawReplayFoundation;

public enum NetAnswerStatus : byte
{
	Answered,
	AlreadyRan,
	TimedOut,
	Left,
	WorldChanged
}
