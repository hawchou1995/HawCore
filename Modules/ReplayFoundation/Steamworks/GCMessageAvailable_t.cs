#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(1701)]
public struct GCMessageAvailable_t
{
	public const int k_iCallback = 1701;

	public uint m_nMessageSize;
}
