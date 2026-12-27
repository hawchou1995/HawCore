#nullable disable warnings
using UnityEngine;

namespace HawReplayUI;

internal static class UIKitIcons
{
	internal static readonly IconBook<Sprite> Book = new IconBook<Sprite>(UIKit.LoadIcon, UIKit.GameSprite, delegate(string message)
	{
		Plugin.Error("ui-icon-book-problem", message);
	});
}
