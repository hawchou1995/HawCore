#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(4526)]
public struct HTML_HideToolTip_t
{
	public const int k_iCallback = 4526;

	public HHTMLBrowser unBrowserHandle;
}
