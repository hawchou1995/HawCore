#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(5701)]
public struct SteamRemotePlaySessionConnected_t
{
	public const int k_iCallback = 5701;

	public RemotePlaySessionID_t m_unSessionID;
}
