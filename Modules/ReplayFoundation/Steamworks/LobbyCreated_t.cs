#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(513)]
public struct LobbyCreated_t
{
	public const int k_iCallback = 513;

	public EResult m_eResult;

	public ulong m_ulSteamIDLobby;
}
