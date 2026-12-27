#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
[CallbackIdentity(3417)]
public struct DeleteItemResult_t
{
	public const int k_iCallback = 3417;

	public EResult m_eResult;

	public PublishedFileId_t m_nPublishedFileId;
}
