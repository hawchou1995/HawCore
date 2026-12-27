#nullable disable warnings
using HarmonyLib;

namespace HawReplayFoundation;

public sealed record HookPart(HarmonyMethod? Prefix = null, HarmonyMethod? Postfix = null, HarmonyMethod? Finalizer = null);
