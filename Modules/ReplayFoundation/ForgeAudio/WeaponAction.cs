#nullable disable warnings
using System;

namespace HawReplayAudio;

[Flags]
public enum WeaponAction
{
	ReloadStart = 1,
	ReloadDone = 2,
	DryFire = 4
}
