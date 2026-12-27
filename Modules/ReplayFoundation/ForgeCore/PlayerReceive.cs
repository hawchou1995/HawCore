#nullable disable warnings
using Agents;

namespace HawReplayFoundation;

public readonly record struct PlayerReceive(PlayerReceiveKind Kind, Dam_PlayerDamageBase Receiver, float Amount, pAgent Source);
