#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 4)]
[CallbackIdentity(143)]
public struct ValidateAuthTicketResponse_t
{
	public const int k_iCallback = 143;

	public CSteamID m_SteamID;

	public EAuthSessionResponse m_eAuthSessionResponse;

	public CSteamID m_OwnerSteamID;
}
