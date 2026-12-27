#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(4701)]
public struct SteamInventoryFullUpdate_t
{
	public const int k_iCallback = 4701;

	public SteamInventoryResult_t m_handle;
}
