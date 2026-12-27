#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(331)]
public struct GameOverlayActivated_t
{
	public const int k_iCallback = 331;

	public byte m_bActive;
}
