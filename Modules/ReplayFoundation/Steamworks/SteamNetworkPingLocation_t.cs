#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct SteamNetworkPingLocation_t
{
	[MarshalAs(UnmanagedType.ByValArray, SizeConst = 512)]
	public byte[] m_data;
}
