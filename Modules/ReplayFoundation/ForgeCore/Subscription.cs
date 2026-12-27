#nullable disable warnings
using System;

namespace HawReplayFoundation;

internal sealed class Subscription : IDisposable
{
	private Action? _end;

	internal Subscription(Action end)
	{
		_end = end;
	}

	public void Dispose()
	{
		Action? end = _end;
		_end = null;
		end?.Invoke();
	}
}
