#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(4012)]
public struct MusicPlayerSelectsQueueEntry_t
{
	public const int k_iCallback = 4012;

	public int nID;
}
