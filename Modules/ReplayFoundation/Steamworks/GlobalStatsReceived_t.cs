#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(1112)]
public struct GlobalStatsReceived_t
{
	public const int k_iCallback = 1112;

	public ulong m_nGameID;

	public EResult m_eResult;
}
