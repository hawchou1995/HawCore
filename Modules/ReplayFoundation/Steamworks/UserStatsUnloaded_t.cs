#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(1108)]
public struct UserStatsUnloaded_t
{
	public const int k_iCallback = 1108;

	public CSteamID m_steamIDUser;
}
