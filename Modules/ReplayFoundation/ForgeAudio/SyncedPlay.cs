#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplayAudio;

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct SyncedPlay
{
	internal ulong Library;

	internal ulong Cue;

	internal float X;

	internal float Y;

	internal float Z;

	internal float Gain;

	internal float CueGain;

	internal float Pitch;

	internal float StartSeconds;

	internal int Dimension;

	internal byte Variant;

	internal byte Place;
}
