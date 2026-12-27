#nullable disable warnings
namespace HawReplayFoundation;

public struct InputButtonState
{
	public bool Held;

	public bool DownPending;

	public bool UpPending;

	public int PressFrame;

	public int ReleaseFrame;

	public int DownQueryFrame;

	public int UpQueryFrame;
}
