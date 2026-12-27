#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(4523)]
public struct HTML_StatusText_t
{
	public const int k_iCallback = 4523;

	public HHTMLBrowser unBrowserHandle;

	public string pchMsg;
}
