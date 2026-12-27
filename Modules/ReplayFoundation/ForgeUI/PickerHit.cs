#nullable disable warnings
using UnityEngine;

namespace HawReplayUI;

internal readonly struct PickerHit
{
	internal Rect Box { get; }

	internal Rect Active { get; }

	internal PickerHitKind Kind { get; }

	internal int Index { get; }

	internal PickerHit(Rect box, Rect active, PickerHitKind kind, int index)
	{
		Box = box;
		Active = active;
		Kind = kind;
		Index = index;
	}
}
