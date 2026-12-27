#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Size = 1)]
[CallbackIdentity(5001)]
public struct SteamParentalSettingsChanged_t
{
	public const int k_iCallback = 5001;
}
