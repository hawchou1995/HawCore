#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(1315)]
public struct RemoteStorageUnsubscribePublishedFileResult_t
{
	public const int k_iCallback = 1315;

	public EResult m_eResult;

	public PublishedFileId_t m_nPublishedFileId;
}
