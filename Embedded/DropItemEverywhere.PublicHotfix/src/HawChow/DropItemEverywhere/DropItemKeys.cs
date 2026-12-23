using System;
using BepInEx.Core.Logging.Interpolation;
using BepInEx.Logging;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HawChow.DropItemEverywhere;

internal static class DropItemKeys
{
	internal static KeyCode Container = (KeyCode)101;

	internal static KeyCode Place = (KeyCode)103;

	private static bool _inputUnavailable;

	internal static bool IsHeld(KeyCode key)
	{
		//IL_0028: Unknown result type (might be due to invalid IL or missing references)
		//IL_002e: Expected O, but got Unknown
		//IL_000a: Unknown result type (might be due to invalid IL or missing references)
		//IL_003e: Unknown result type (might be due to invalid IL or missing references)
		if (_inputUnavailable)
		{
			return false;
		}
		try
		{
			return Input.GetKey(key);
		}
		catch (Exception ex)
		{
			_inputUnavailable = true;
			ManualLogSource logger = Plugin.Logger;
			if (logger != null)
			{
				bool flag = default(bool);
				BepInExErrorLogInterpolatedStringHandler val = new BepInExErrorLogInterpolatedStringHandler(84, 2, out flag);
				if (flag)
				{
					((BepInExLogInterpolatedStringHandler)val).AppendLiteral("UnityEngine.Input.GetKey(");
					((BepInExLogInterpolatedStringHandler)val).AppendFormatted<KeyCode>(key);
					((BepInExLogInterpolatedStringHandler)val).AppendLiteral(") is unavailable; drop keys are disabled for this session: ");
					((BepInExLogInterpolatedStringHandler)val).AppendFormatted<Exception>(ex);
				}
				logger.LogError(val);
			}
			return false;
		}
	}

	internal static bool Probe()
	{
		try
		{
			Input.GetKey((KeyCode)0);
			return true;
		}
		catch (Exception ex)
		{
			_inputUnavailable = true;
			ManualLogSource logger = Plugin.Logger;
			if (logger != null)
			{
				logger.LogError((object)("UnityEngine.Input is not reachable in this build; drop keys are disabled: " + ex));
			}
			return false;
		}
	}
}
