namespace HawChow.DropItemEverywhere;

internal sealed class PromptOwnership
{
	internal const int MaxClearAttempts = 8;

	private bool _holding;

	private int _writtenFrame = -1;

	private int _lastAttemptFrame = int.MinValue;

	private int _clearAttempts;

	private string _ownedText;

	private bool _timerOwned;

	internal bool Holding => _holding;

	internal int ClearAttempts => _clearAttempts;

	internal string OwnedText => _ownedText;

	internal bool TimerOwned => _timerOwned;

	internal void Claim(string ownedText)
	{
		_holding = true;
		_clearAttempts = 0;
		_lastAttemptFrame = int.MinValue;
		_ownedText = ownedText;
		_writtenFrame = -1;
		_timerOwned = false;
	}

	internal void MarkWritten(int frame)
	{
		_writtenFrame = frame;
	}

	internal void MarkTimerWritten()
	{
		_timerOwned = true;
	}

	internal bool ShouldPump(int frame)
	{
		if (_holding)
		{
			return _writtenFrame != frame;
		}
		return false;
	}

	internal PromptCleanupAction Decide(string currentBuffer, string currentHeader, int frame, out bool relaxedOwnWrite, out bool relaxedOwnReveal)
	{
		relaxedOwnWrite = false;
		relaxedOwnReveal = false;
		if (!_holding)
		{
			return PromptCleanupAction.None;
		}
		if (DropPolicy.DecidePromptCleanup(_ownedText, currentBuffer, currentHeader) == DropPolicy.PromptCleanup.Clear)
		{
			return PromptCleanupAction.Clear;
		}
		if (DropPolicy.IsPromptBufferReadable(currentBuffer))
		{
			if (DropPolicy.IsOwnPromptReveal(_ownedText, currentBuffer))
			{
				relaxedOwnReveal = true;
				return PromptCleanupAction.Clear;
			}
			return PromptCleanupAction.Relinquish;
		}
		if (DropPolicy.IsOwnPromptReveal(_ownedText, currentBuffer) || DropPolicy.IsOwnPromptReveal(_ownedText, currentHeader))
		{
			relaxedOwnReveal = true;
			return PromptCleanupAction.Clear;
		}
		// A different text is another writer (vanilla or another mod), including one that wrote later in
		// the same frame; never clobber it just because this mod also wrote earlier in that frame.
		return PromptCleanupAction.Relinquish;
	}

	internal void Release()
	{
		_holding = false;
		_clearAttempts = 0;
		_lastAttemptFrame = int.MinValue;
		_ownedText = null;
		_writtenFrame = -1;
		_timerOwned = false;
	}

	internal bool OnCleanupFailed(int frame)
	{
		if (frame == _lastAttemptFrame)
		{
			return false;
		}
		_lastAttemptFrame = frame;
		_clearAttempts++;
		if (!DropPolicy.ShouldAbandonPromptCleanup(_clearAttempts, 8))
		{
			return false;
		}
		Release();
		return true;
	}
}
