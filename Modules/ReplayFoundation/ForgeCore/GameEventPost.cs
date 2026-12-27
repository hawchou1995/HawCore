#nullable disable warnings
using GameEvent;
using Il2CppSystem.Collections.Generic;
using Player;

namespace HawReplayFoundation;

public readonly record struct GameEventPost(eGameEvent Event, PlayerAgent? Player, float Value, string? Text, Il2CppSystem.Collections.Generic.Dictionary<string, string>? Metadata);
