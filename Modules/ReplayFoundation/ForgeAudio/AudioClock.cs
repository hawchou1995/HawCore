#nullable disable warnings
using System.Diagnostics;

namespace HawReplayAudio;

internal static class AudioClock
{
	internal static double Now => (double)Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
}
