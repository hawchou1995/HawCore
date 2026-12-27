#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(4624)]
public struct GetOPFSettingsResult_t
{
	public const int k_iCallback = 4624;

	public EResult m_eResult;

	public AppId_t m_unVideoAppID;
}
