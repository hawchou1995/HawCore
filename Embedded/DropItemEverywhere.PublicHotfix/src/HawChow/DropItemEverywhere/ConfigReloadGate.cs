namespace HawChow.DropItemEverywhere;

internal sealed class ConfigReloadGate
{
	internal const float PollIntervalSeconds = 0.5f;

	private bool _hasAcceptedStamp;

	private long _length;

	private long _writeTicks;

	private float _nextPollAt = float.NegativeInfinity;

	private bool _failureReported;

	internal void Prime(bool fileExists, long length, long writeTicks)
	{
		Accept(fileExists, length, writeTicks);
	}

	internal bool IsPollDue(float now)
	{
		if (now < _nextPollAt)
		{
			return false;
		}
		_nextPollAt = now + 0.5f;
		return true;
	}

	internal bool ShouldReload(bool fileExists, long length, long writeTicks)
	{
		if (!fileExists)
		{
			return false;
		}
		if (!_hasAcceptedStamp)
		{
			return true;
		}
		if (length == _length)
		{
			return writeTicks != _writeTicks;
		}
		return true;
	}

	internal void OnReloadSucceeded(bool fileExists, long length, long writeTicks)
	{
		Accept(fileExists, length, writeTicks);
		_failureReported = false;
	}

	internal bool OnReloadFailed()
	{
		if (_failureReported)
		{
			return false;
		}
		_failureReported = true;
		return true;
	}

	private void Accept(bool fileExists, long length, long writeTicks)
	{
		_hasAcceptedStamp = fileExists;
		_length = length;
		_writeTicks = writeTicks;
	}
}
