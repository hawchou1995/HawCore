#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(4524)]
public struct HTML_ShowToolTip_t
{
	public const int k_iCallback = 4524;

	public HHTMLBrowser unBrowserHandle;

	public string pchMsg;
}
