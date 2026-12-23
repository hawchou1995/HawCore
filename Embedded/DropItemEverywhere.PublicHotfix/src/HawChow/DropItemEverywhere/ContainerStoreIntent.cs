namespace HawChow.DropItemEverywhere;

internal sealed class ContainerStoreIntent
{
	private int _observedFrame = int.MinValue;

	private bool _keyHeldLastFrame;

	private bool _eligibleItemBeforePress;

	private bool _intentForCurrentHold;

	internal bool Observe(int frame, bool keyHeld, bool validDepositTarget, bool eligibleStoreItem, bool canAcceptStore = true, bool preserveLatchedHold = false, bool cooldownActive = false)
	{
		if (frame != _observedFrame)
		{
			if (frame != _observedFrame + 1)
			{
				_keyHeldLastFrame = false;
				_intentForCurrentHold = false;
				_eligibleItemBeforePress = false;
			}
			if (keyHeld && !_keyHeldLastFrame)
			{
				_intentForCurrentHold = _eligibleItemBeforePress && canAcceptStore;
			}
			else if (!keyHeld)
			{
				_intentForCurrentHold = false;
				_eligibleItemBeforePress = eligibleStoreItem;
			}
			_keyHeldLastFrame = keyHeld;
			_observedFrame = frame;
		}
		if (!keyHeld)
		{
			return false;
		}
		if (!DropPolicy.ShouldHoldStoreSuppression(_intentForCurrentHold, validDepositTarget, preserveLatchedHold))
		{
			return DropPolicy.ShouldSuppressDuringCooldown(cooldownActive, eligibleStoreItem, validDepositTarget);
		}
		return true;
	}

	internal void CancelCurrentHold()
	{
		_intentForCurrentHold = false;
	}

	internal void Reset()
	{
		_observedFrame = int.MinValue;
		_keyHeldLastFrame = false;
		_eligibleItemBeforePress = false;
		_intentForCurrentHold = false;
	}
}
