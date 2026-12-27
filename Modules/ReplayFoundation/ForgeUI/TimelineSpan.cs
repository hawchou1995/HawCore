#nullable disable warnings
using UnityEngine;

namespace HawReplayUI;

public readonly record struct TimelineSpan(uint FromMs, uint ToMs, Color Colour);
