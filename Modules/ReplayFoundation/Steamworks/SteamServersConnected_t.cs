#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8, Size = 1)]
[CallbackIdentity(101)]
public struct SteamServersConnected_t
{
	public const int k_iCallback = 101;
}
