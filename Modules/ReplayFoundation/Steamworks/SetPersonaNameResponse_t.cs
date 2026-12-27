#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(347)]
public struct SetPersonaNameResponse_t
{
	public const int k_iCallback = 347;

	[MarshalAs(UnmanagedType.I1)]
	public bool m_bSuccess;

	[MarshalAs(UnmanagedType.I1)]
	public bool m_bLocalSuccess;

	public EResult m_result;
}
