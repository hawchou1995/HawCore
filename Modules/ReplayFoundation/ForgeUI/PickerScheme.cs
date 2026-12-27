#nullable disable warnings
using System;
using System.Collections.Generic;
using UnityEngine;

namespace HawReplayUI;

public sealed class PickerScheme
{
	public string Name = "";

	public IReadOnlyList<Color> Colours = Array.Empty<Color>();

	public bool Chosen;
}
