#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(3411)]
public struct StopPlaytimeTrackingResult_t
{
	public const int k_iCallback = 3411;

	public EResult m_eResult;
}
