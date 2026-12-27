#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(1251)]
public struct SteamNetworkingMessagesSessionRequest_t
{
	public const int k_iCallback = 1251;

	public SteamNetworkingIdentity m_identityRemote;
}
