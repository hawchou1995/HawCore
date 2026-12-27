#nullable disable warnings
using Player;

namespace HawReplayFoundation;

public readonly record struct SupplyGift(PlayerAgent Receiver, PlayerAgent? Giver, SupplyKind Kind, float Standard, float Special, float Class);
