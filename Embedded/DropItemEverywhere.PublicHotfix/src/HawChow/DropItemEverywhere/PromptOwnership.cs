namespace HawChow.DropItemEverywhere;

internal sealed class PromptOwnership
{
	internal const int MaxClearAttempts = 8;

	private bool _holding;

	private int _writtenFrame = -1;

	private int _lastAttemptFrame = int.MinValue;

	private int _clearAttempts;

	private string _ownedText;

	internal bool Holding => _holding;

	internal int ClearAttempts => _clearAttempts;

	internal string OwnedText => _ownedText;

	internal void Claim(string ownedText)
	{
		_holding = true;
		_clearAttempts = 0;
		_lastAttemptFrame = int.MinValue;
		_ownedText = ownedText;
		_writtenFrame = -1;
	}

	internal void MarkWritten(int frame)
	{
		_writtenFrame = frame;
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
		if (DropPolicy.IsOwnPromptReveal(_ownedText, currentBuffer) || DropPolicy.IsOwnPromptReveal(_ownedText, currentHeader))
		{
			relaxedOwnReveal = true;
			return PromptCleanupAction.Clear;
		}
		if (_writtenFrame != frame)
		{
			return PromptCleanupAction.Relinquish;
		}
		relaxedOwnWrite = true;
		return PromptCleanupAction.Clear;
	}

	internal void Release()
	{
		_holding = false;
		_clearAttempts = 0;
		_lastAttemptFrame = int.MinValue;
		_ownedText = null;
		_writtenFrame = -1;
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
