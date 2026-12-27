#nullable disable warnings
using System;

namespace HawReplayAudio;

public sealed record VolumeControl(string Id, Func<float> Get, Action<float> Set)
{
	public string TextKey => "volume." + Id;
}
