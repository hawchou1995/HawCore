#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(4514)]
public struct HTML_JSAlert_t
{
	public const int k_iCallback = 4514;

	public HHTMLBrowser unBrowserHandle;

	public string pchMessage;
}
