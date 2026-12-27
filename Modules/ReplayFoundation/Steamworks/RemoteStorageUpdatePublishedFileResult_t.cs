#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(1316)]
public struct RemoteStorageUpdatePublishedFileResult_t
{
	public const int k_iCallback = 1316;

	public EResult m_eResult;

	public PublishedFileId_t m_nPublishedFileId;

	[MarshalAs(UnmanagedType.I1)]
	public bool m_bUserNeedsToAcceptWorkshopLegalAgreement;
}
