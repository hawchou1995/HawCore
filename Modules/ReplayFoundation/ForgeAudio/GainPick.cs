#nullable disable warnings
using System;

namespace HawReplayAudio;

internal static class GainPick
{
	internal static float At(float min, float max, double unit)
	{
		if (min >= max)
		{
			return max;
		}
		float num = (float)Math.Clamp(unit, 0.0, 1.0);
		if (!(min <= 0f))
		{
			return min * MathF.Pow(max / min, num);
		}
		return min + (max - min) * num;
	}
}
