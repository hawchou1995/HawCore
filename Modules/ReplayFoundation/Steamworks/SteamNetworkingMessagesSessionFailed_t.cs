#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(1252)]
public struct SteamNetworkingMessagesSessionFailed_t
{
	public const int k_iCallback = 1252;

	public SteamNetConnectionInfo_t m_info;
}
