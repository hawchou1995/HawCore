#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8, Size = 1)]
[CallbackIdentity(4103)]
public struct MusicPlayerRemoteToFront_t
{
	public const int k_iCallback = 4103;
}
