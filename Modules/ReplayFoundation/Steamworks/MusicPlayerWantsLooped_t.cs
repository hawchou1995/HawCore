#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(4110)]
public struct MusicPlayerWantsLooped_t
{
	public const int k_iCallback = 4110;

	[MarshalAs(UnmanagedType.I1)]
	public bool m_bLooped;
}
