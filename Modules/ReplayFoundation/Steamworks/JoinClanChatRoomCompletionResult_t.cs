#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 4)]
[CallbackIdentity(342)]
public struct JoinClanChatRoomCompletionResult_t
{
	public const int k_iCallback = 342;

	public CSteamID m_steamIDClanChat;

	public EChatRoomEnterResponse m_eChatRoomEnterResponse;
}
