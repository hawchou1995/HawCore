using System;
using BepInEx.Core.Logging.Interpolation;
using BepInEx.Logging;
using Localization;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HawChow.DropItemEverywhere;

internal static class InteractionPrompt
{
	private const uint DropItemTextId = 864u;

	private const uint ButtonPromptTextId = 827u;

	private const float RetrySeconds = 30f;

	private const int MaxClearedReports = 2;

	private const int MaxRelinquishReports = 5;

	private static readonly PromptOwnership Ownership = new PromptOwnership();

	private static float _retryAt;

	private static bool _reportedWriteFailure;

	private static bool _reportedUnreadableText;

	private static bool _reportedAbandonedCleanup;

	private static int _clearedReports;

	private static int _relinquishReports;

	internal static void Show(string itemName, string buttonName, float fraction)
	{
		if ((Plugin.ShowProgressBar != null && !Plugin.ShowProgressBar.Value) || Time.realtimeSinceStartup < _retryAt)
		{
			return;
		}
		try
		{
			InteractionGuiLayer interactionLayer = GuiManager.InteractionLayer;
			string text = BuildMessage(itemName);
			string text2 = BuildButton(buttonName);
			Ownership.Claim(text);
			interactionLayer.SetInteractPrompt(text, text2, (ePUIMessageStyle)0);
			Ownership.MarkWritten(Time.frameCount);
			ReadPromptText(interactionLayer, out var charBuffer, out var headerText);
			if (charBuffer == null && headerText == null)
			{
				ReportUnreadableText();
			}
			interactionLayer.SetTimer(Mathf.Clamp01(fraction));
			interactionLayer.InteractPromptVisible = true;
		}
		catch (Exception exception)
		{
			Hide();
			Report(exception);
		}
	}

	internal static void Pump()
	{
		if (Ownership.ShouldPump(Time.frameCount))
		{
			Hide();
		}
	}

	internal static void Hide()
	{
		if (!Ownership.Holding)
		{
			return;
		}
		try
		{
			InteractionGuiLayer layer = GuiManager.InteractionLayer;
			if (layer == null)
			{
				RetryCleanup("the interaction layer is not available");
				return;
			}
			ReadPromptText(layer, out var charBuffer, out var headerText);
			bool relaxedOwnWrite;
			bool relaxedOwnReveal;
			switch (Ownership.Decide(charBuffer, headerText, Time.frameCount, out relaxedOwnWrite, out relaxedOwnReveal))
			{
			case PromptCleanupAction.None:
				return;
			case PromptCleanupAction.Relinquish:
				ReportRelinquish(charBuffer, headerText);
				Ownership.Release();
				return;
			}
			string ownedText = Ownership.OwnedText;
			string promptVisibleBefore = ReadFlag(() => layer.InteractPromptVisible);
			string timerVisibleBefore = ReadFlag(() => layer.TimerVisible);
			layer.InteractPromptVisible = false;
			layer.SetInteractPrompt(string.Empty, string.Empty, (ePUIMessageStyle)0);
			ReportCleared(layer, ownedText, relaxedOwnWrite, relaxedOwnReveal, promptVisibleBefore, timerVisibleBefore);
			Ownership.Release();
		}
		catch (Exception ex)
		{
			RetryCleanup(ex.Message);
		}
	}

	private static void RetryCleanup(string reason)
	{
		//IL_002e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0034: Expected O, but got Unknown
		if (!Ownership.OnCleanupFailed(Time.frameCount) || _reportedAbandonedCleanup)
		{
			return;
		}
		_reportedAbandonedCleanup = true;
		ManualLogSource logger = Plugin.Logger;
		if (logger != null)
		{
			bool flag = default(bool);
			BepInExWarningLogInterpolatedStringHandler val = new BepInExWarningLogInterpolatedStringHandler(104, 2, out flag);
			if (flag)
			{
				((BepInExLogInterpolatedStringHandler)val).AppendLiteral("Gave up clearing the interaction prompt after ");
				((BepInExLogInterpolatedStringHandler)val).AppendFormatted<int>(8);
				((BepInExLogInterpolatedStringHandler)val).AppendLiteral(" frames");
				((BepInExLogInterpolatedStringHandler)val).AppendLiteral(" (");
				((BepInExLogInterpolatedStringHandler)val).AppendFormatted<string>(reason);
				((BepInExLogInterpolatedStringHandler)val).AppendLiteral("); the shared HUD is left to vanilla from now on.");
			}
			logger.LogWarning(val);
		}
	}

	private static void ReportRelinquish(string currentBuffer, string currentHeader)
	{
		if (_relinquishReports < 5)
		{
			_relinquishReports++;
			Plugin.Diag($"prompt cleanup: decision={1} owned='{Ownership.OwnedText}' current='{currentBuffer}' header='{currentHeader}' -> the prompt belongs to another writer, left untouched.");
		}
	}

	private static void ReportCleared(InteractionGuiLayer layer, string ownedText, bool relaxedOwnWrite, bool relaxedOwnReveal, string promptVisibleBefore, string timerVisibleBefore)
	{
		if (_clearedReports < 2)
		{
			_clearedReports++;
			Plugin.Diag($"prompt cleanup: decision={2} owned='{ownedText}' relaxedOwnWrite={relaxedOwnWrite} relaxedOwnReveal={relaxedOwnReveal} promptVisibleBefore={promptVisibleBefore} timerVisibleBefore={timerVisibleBefore} promptVisible={ReadFlag(() => layer.InteractPromptVisible)} timerVisible={ReadFlag(() => layer.TimerVisible)} timerAlpha={ReadTimerAlpha(layer)}");
		}
	}

	private static string ReadTimerAlpha(InteractionGuiLayer layer)
	{
		try
		{
			return layer.m_timerAlpha.ToString("F2");
		}
		catch (Exception ex)
		{
			return "<" + ex.GetType().Name + ">";
		}
	}

	private static string ReadFlag(Func<bool> read)
	{
		try
		{
			return read() ? "true" : "false";
		}
		catch (Exception ex)
		{
			return "<" + ex.GetType().Name + ">";
		}
	}

	private static void ReadPromptText(InteractionGuiLayer layer, out string charBuffer, out string headerText)
	{
		charBuffer = null;
		headerText = null;
		if (layer != null && !((Object)(object)layer.m_interactPrompt == (Object)null))
		{
			PUI_InteractionPrompt interactPrompt = layer.m_interactPrompt;
			charBuffer = ((interactPrompt.m_charBuffer == null) ? null : ((object)interactPrompt.m_charBuffer).ToString());
			headerText = (((Object)(object)interactPrompt.m_headerText == (Object)null) ? null : ((TMP_Text)interactPrompt.m_headerText).text);
		}
	}

	private static string BuildMessage(string itemName)
	{
		string text = TextOrFallback(864u);
		try
		{
			return string.Format(text, itemName);
		}
		catch (FormatException)
		{
			return (text + " " + itemName).Trim();
		}
	}

	private static string BuildButton(string buttonName)
	{
		string text = TextOrFallback(827u);
		try
		{
			return string.Format(text, buttonName);
		}
		catch (FormatException)
		{
			return (buttonName + " " + text).Trim();
		}
	}

	private static string TextOrFallback(uint textId)
	{
		try
		{
			string text = Text.Get(textId);
			if (!string.IsNullOrEmpty(text))
			{
				return text;
			}
		}
		catch (Exception exception)
		{
			Report(exception);
		}
		if (textId != 864)
		{
			return "[{0}]";
		}
		return "{0}";
	}

	private static void ReportUnreadableText()
	{
		if (!_reportedUnreadableText)
		{
			_reportedUnreadableText = true;
			ManualLogSource logger = Plugin.Logger;
			if (logger != null)
			{
				logger.LogWarning((object)"The interaction prompt text could not be read back after writing it; the prompt stays owned and is still cleared when the hold ends.");
			}
		}
	}

	private static void Report(Exception exception)
	{
		_retryAt = Time.realtimeSinceStartup + 30f;
		if (!_reportedWriteFailure)
		{
			_reportedWriteFailure = true;
			ManualLogSource logger = Plugin.Logger;
			if (logger != null)
			{
				logger.LogError((object)("The vanilla interaction prompt is unavailable; the drop actions keep working without a progress bar: " + exception));
			}
		}
	}
}
