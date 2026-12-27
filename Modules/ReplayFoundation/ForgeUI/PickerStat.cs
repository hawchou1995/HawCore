#nullable disable warnings
using System;

namespace HawReplayUI;

public readonly struct PickerStat
{
	public string Label { get; }

	public int Value { get; }

	public int Max { get; }

	public PickerStat(string label, int value, int max = 5)
	{
		Label = label ?? "";
		Max = Math.Clamp(max, 1, 10);
		Value = Math.Clamp(value, 0, Max);
	}
}
