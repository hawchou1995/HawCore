#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(1311)]
public struct RemoteStorageDeletePublishedFileResult_t
{
	public const int k_iCallback = 1311;

	public EResult m_eResult;

	public PublishedFileId_t m_nPublishedFileId;
}
