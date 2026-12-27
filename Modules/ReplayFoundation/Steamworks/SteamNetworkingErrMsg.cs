#nullable disable warnings
using System;
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[Serializable]
public struct SteamNetworkingErrMsg
{
	[MarshalAs(UnmanagedType.ByValArray, SizeConst = 1024)]
	public byte[] m_SteamNetworkingErrMsg;
}
