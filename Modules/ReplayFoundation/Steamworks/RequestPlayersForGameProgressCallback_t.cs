#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(5211)]
public struct RequestPlayersForGameProgressCallback_t
{
	public const int k_iCallback = 5211;

	public EResult m_eResult;

	public ulong m_ullSearchID;
}
