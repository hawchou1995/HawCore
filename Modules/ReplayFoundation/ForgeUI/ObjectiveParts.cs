#nullable disable warnings
using System;

namespace HawReplayUI;

[Flags]
public enum ObjectiveParts : byte
{
	List = 1,
	Timer = 2,
	Intel = 4,
	All = 7
}
