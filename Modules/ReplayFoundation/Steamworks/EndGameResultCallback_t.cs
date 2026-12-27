#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(5215)]
public struct EndGameResultCallback_t
{
	public const int k_iCallback = 5215;

	public EResult m_eResult;

	public ulong ullUniqueGameID;
}
