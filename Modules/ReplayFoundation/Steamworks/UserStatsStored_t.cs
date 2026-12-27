#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(1102)]
public struct UserStatsStored_t
{
	public const int k_iCallback = 1102;

	public ulong m_nGameID;

	public EResult m_eResult;
}
