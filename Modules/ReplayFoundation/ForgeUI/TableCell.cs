#nullable disable warnings
using UnityEngine;

namespace HawReplayUI;

public readonly record struct TableCell(string Text, Color Colour, bool Bold = false);
