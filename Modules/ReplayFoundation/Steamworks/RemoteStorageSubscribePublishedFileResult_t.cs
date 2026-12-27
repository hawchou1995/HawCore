#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(1313)]
public struct RemoteStorageSubscribePublishedFileResult_t
{
	public const int k_iCallback = 1313;

	public EResult m_eResult;

	public PublishedFileId_t m_nPublishedFileId;
}
