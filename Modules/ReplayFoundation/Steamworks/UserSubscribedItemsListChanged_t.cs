#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(3418)]
public struct UserSubscribedItemsListChanged_t
{
	public const int k_iCallback = 3418;

	public AppId_t m_nAppID;
}
