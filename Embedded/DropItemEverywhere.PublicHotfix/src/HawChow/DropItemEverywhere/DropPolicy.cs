using System;
using System.Text;

namespace HawChow.DropItemEverywhere;

internal static class DropPolicy
{
	internal enum PromptCleanup
	{
		Relinquish,
		Clear
	}

	internal const int ResourcePackSlot = 4;

	internal const int ConsumableSlot = 5;

	internal const int KeycardSlot = 7;

	internal const float MinHalfExtent = 0.03f;

	internal const float MaxHalfExtent = 0.35f;

	private const int KeyCodeA = 97;

	private const int KeyCodeAlpha0 = 48;

	private const int KeyCodeF1 = 282;

	private const float SurfaceFacingThreshold = -0.05f;

	internal static bool IsSupportedSlot(int slot)
	{
		if (slot != 4 && slot != 5)
		{
			return slot == 7;
		}
		return true;
	}

	internal static bool IsValidSurfaceNormal(float x, float y, float z)
	{
		return x * x + y * y + z * z > 0.0001f;
	}

	internal static bool IsSurfaceVisible(float normalX, float normalY, float normalZ, float forwardX, float forwardY, float forwardZ)
	{
		return normalX * forwardX + normalY * forwardY + normalZ * forwardZ < -0.05f;
	}

	internal static float ClampHalfExtent(float value)
	{
		if (value < 0.03f)
		{
			return 0.03f;
		}
		if (!(value > 0.35f))
		{
			return value;
		}
		return 0.35f;
	}

	internal static float ProgressFraction(float heldSeconds, float durationSeconds)
	{
		if (durationSeconds <= 0.0001f)
		{
			return 1f;
		}
		float num = heldSeconds / durationSeconds;
		if (num < 0f)
		{
			return 0f;
		}
		if (!(num > 1f))
		{
			return num;
		}
		return 1f;
	}

	internal static bool IsHoldCancelled(float releasedSeconds, float graceSeconds)
	{
		return releasedSeconds >= graceSeconds;
	}

	internal static bool CanDeposit(int itemSlot, bool slotHasMatchingAnchor, bool containerOpen, bool slotEmpty, bool itemAllowsInteraction, bool packUseActive)
	{
		if (IsSupportedSlot(itemSlot) && slotHasMatchingAnchor && containerOpen && slotEmpty && itemAllowsInteraction)
		{
			return !packUseActive;
		}
		return false;
	}

	internal static bool CanPlaceOnSurface(int itemSlot, bool hasSurfaceHit, bool surfaceFacesCamera, bool placementRayBlocked, bool itemAllowsInteraction, bool packUseActive)
	{
		if (IsSupportedSlot(itemSlot) && hasSurfaceHit && surfaceFacesCamera && !placementRayBlocked && itemAllowsInteraction)
		{
			return !packUseActive;
		}
		return false;
	}

	internal static bool ShouldBlockVanillaInteractions(bool supportedItemWielded, bool itemUsable, bool validDepositTarget)
	{
		return supportedItemWielded && itemUsable && validDepositTarget;
	}

	internal static bool ShouldHoldStoreSuppression(bool latchedStoreIntent, bool validDepositTarget, bool preserveLatchedHold)
	{
		if (latchedStoreIntent)
		{
			return validDepositTarget || preserveLatchedHold;
		}
		return false;
	}

	internal static bool ShouldSuppressDuringCooldown(bool cooldownActive, bool eligibleStoreItem, bool validDepositTarget)
	{
		return cooldownActive && eligibleStoreItem && validDepositTarget;
	}

	internal static bool IsLocalInteractionOwner(bool hasLocalController, bool localAgentIsOwned, bool hasInteractionOwner, bool ownerMatchesLocalAgent)
	{
		return hasLocalController && localAgentIsOwned && hasInteractionOwner && ownerMatchesLocalAgent;
	}

	internal static bool ShouldRunVanillaAfterUnselect(bool unselectSucceeded)
	{
		return !unselectSucceeded;
	}

	internal static PromptCleanup DecidePromptCleanup(string ownedText, string currentCharBuffer, string currentHeaderText)
	{
		if (currentCharBuffer == null && currentHeaderText == null)
		{
			return PromptCleanup.Clear;
		}
		string text = NormalizePromptText(ownedText);
		if (string.IsNullOrEmpty(text))
		{
			return PromptCleanup.Relinquish;
		}
		if (string.Equals(text, NormalizePromptText(currentCharBuffer), StringComparison.Ordinal))
		{
			return PromptCleanup.Clear;
		}
		if (!string.Equals(text, NormalizePromptText(currentHeaderText), StringComparison.Ordinal))
		{
			return PromptCleanup.Relinquish;
		}
		return PromptCleanup.Clear;
	}

	internal static string NormalizePromptText(string text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return text;
		}
		StringBuilder stringBuilder = new StringBuilder(text.Length);
		for (int i = 0; i < text.Length; i++)
		{
			char c = text[i];
			if (c == '\r' || c == '\n')
			{
				break;
			}
			if (c == '<')
			{
				int num = FindRichTextTagEnd(text, i);
				if (num > i)
				{
					i = num;
					continue;
				}
			}
			stringBuilder.Append(c);
		}
		return stringBuilder.ToString().Trim();
	}

	private static int FindRichTextTagEnd(string text, int start)
	{
		int num = start + 1;
		if (num < text.Length && text[num] == '/')
		{
			num++;
		}
		if (num >= text.Length || (!char.IsLetter(text[num]) && text[num] != '#'))
		{
			return -1;
		}
		for (int i = num + 1; i < text.Length; i++)
		{
			switch (text[i])
			{
			case '>':
				return i;
			case '\n':
			case '\r':
			case '<':
				return -1;
			}
		}
		return -1;
	}

	internal static bool ShouldAbandonPromptCleanup(int attempts, int maxAttempts)
	{
		return attempts >= maxAttempts;
	}

	internal static bool TryParseKeyCode(string text, out int keyCode)
	{
		keyCode = 0;
		if (string.IsNullOrWhiteSpace(text))
		{
			return false;
		}
		string text2 = text.Trim().ToUpperInvariant();
		if (text2.Length == 1)
		{
			char c = text2[0];
			if (c >= 'A' && c <= 'Z')
			{
				keyCode = 97 + (c - 65);
				return true;
			}
			if (c >= '0' && c <= '9')
			{
				keyCode = 48 + (c - 48);
				return true;
			}
			return false;
		}
		int length = text2.Length;
		bool flag = (uint)(length - 2) <= 1u;
		if (flag && text2[0] == 'F' && int.TryParse(text2.Substring(1), out var result) && result >= 1 && result <= 12)
		{
			keyCode = 282 + result - 1;
			return true;
		}
		switch (text2)
		{
		case "SPACE":
			keyCode = 32;
			return true;
		case "TAB":
			keyCode = 9;
			return true;
		case "ENTER":
		case "RETURN":
			keyCode = 13;
			return true;
		case "ESC":
		case "ESCAPE":
			keyCode = 27;
			return true;
		case "BACKSPACE":
			keyCode = 8;
			return true;
		case "LEFTSHIFT":
			keyCode = 304;
			return true;
		case "LEFTCONTROL":
		case "LEFTCTRL":
			keyCode = 306;
			return true;
		case "LEFTALT":
			keyCode = 308;
			return true;
		case "UP":
			keyCode = 273;
			return true;
		case "DOWN":
			keyCode = 274;
			return true;
		case "RIGHT":
			keyCode = 275;
			return true;
		case "LEFT":
			keyCode = 276;
			return true;
		case "MOUSE0":
		case "MOUSELEFT":
			keyCode = 323;
			return true;
		case "MOUSE1":
		case "MOUSERIGHT":
			keyCode = 324;
			return true;
		case "MOUSE2":
		case "MOUSEMIDDLE":
			keyCode = 325;
			return true;
		default:
			return false;
		}
	}

	internal static bool IsSurfacePlacementAllowed(bool featureEnabled, bool itemSupportedOnSurface)
	{
		return featureEnabled && itemSupportedOnSurface;
	}

	internal static bool ShouldWaitForRelease(bool armed, bool consumed, bool keyHeld)
	{
		return armed && consumed && keyHeld;
	}

	internal static bool ShouldEndFinishedPress(bool armed, bool consumed, bool keyHeld)
	{
		if (armed && consumed)
		{
			return !keyHeld;
		}
		return false;
	}

	internal static bool ShouldReportHoldCancelled(bool consumed)
	{
		return !consumed;
	}

	internal static string DescribeSurfacePlacementDisabled(bool featureEnabled, string itemName)
	{
		if (!featureEnabled)
		{
			return "G disabled: surface placement is off (Placement/EnableSurfacePlacement).";
		}
		return "G disabled: the wielded item cannot be placed on a surface (item=" + (string.IsNullOrEmpty(itemName) ? "null" : itemName) + ").";
	}

	internal static int ResolveKeyCode(string text, int currentKeyCode, out bool parsed)
	{
		if (TryParseKeyCode(text, out var keyCode))
		{
			parsed = true;
			return keyCode;
		}
		parsed = false;
		return currentKeyCode;
	}

	internal static bool IsOwnPromptReveal(string ownedText, string currentText)
	{
		string text = NormalizePromptText(ownedText);
		string text2 = NormalizePromptText(currentText);
		if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(text2))
		{
			return false;
		}
		if (text.StartsWith(text2, StringComparison.Ordinal))
		{
			return true;
		}
		if (!text2.StartsWith(text, StringComparison.Ordinal))
		{
			return false;
		}
		for (int i = text.Length; i < text2.Length; i++)
		{
			if (!char.IsWhiteSpace(text2[i]))
			{
				return false;
			}
		}
		return true;
	}
}
