#nullable disable warnings
using System;

namespace HawReplayUI;

public readonly struct PopupScope : IDisposable
{
	private readonly bool _open;

	internal PopupScope(bool open)
	{
		_open = open;
	}

	public void Dispose()
	{
		if (_open)
		{
			HudPointer.LeavePopup();
		}
	}
}
