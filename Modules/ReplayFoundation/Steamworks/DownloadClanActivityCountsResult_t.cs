#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(341)]
public struct DownloadClanActivityCountsResult_t
{
	public const int k_iCallback = 341;

	[MarshalAs(UnmanagedType.I1)]
	public bool m_bSuccess;
}
