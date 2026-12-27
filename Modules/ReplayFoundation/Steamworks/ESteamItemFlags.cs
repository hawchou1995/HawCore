#nullable disable warnings
using System;

namespace HawReplaySteamworks;

[Flags]
public enum ESteamItemFlags
{
	k_ESteamItemNoTrade = 1,
	k_ESteamItemRemoved = 0x100,
	k_ESteamItemConsumed = 0x200
}
