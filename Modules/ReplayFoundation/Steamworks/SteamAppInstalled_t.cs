#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(3901)]
public struct SteamAppInstalled_t
{
	public const int k_iCallback = 3901;

	public AppId_t m_nAppID;

	public int m_iInstallFolderIndex;
}
