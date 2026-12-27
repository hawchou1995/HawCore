using System;
using System.Reflection;
namespace HawCore;
internal static class ReplaySupportOwnership
{
    private static Assembly? business;
    internal static void Bind(Assembly assembly)
    {
        if (assembly.GetName().Name != "NativeSpectator" || business != null)
            throw new InvalidOperationException("Unexpected or duplicate replay consumer assembly");
        business = assembly;
    }
    internal static bool IsOwn(Type? type)
    {
        if (type == null) return false;
        if (type.Assembly == business) return true;
        if (type.Assembly != typeof(ReplaySupportOwnership).Assembly) return false;
        string ns = type.Namespace ?? "";
        return ns is "HawReplayFoundation" or "HawReplayAudio" or "HawReplayUI" or "HawReplayVisual" or "HawReplaySteamworks"
            || ns.StartsWith("HawReplayFoundation.",StringComparison.Ordinal)
            || ns.StartsWith("HawReplayAudio.",StringComparison.Ordinal)
            || ns.StartsWith("HawReplayUI.",StringComparison.Ordinal)
            || ns.StartsWith("HawReplayVisual.",StringComparison.Ordinal)
            || ns.StartsWith("HawReplaySteamworks.",StringComparison.Ordinal);
    }
}
internal static class HawReplayEvents
{
    internal static void OnBuildDone(Action callback) => GTFO.API.LevelAPI.OnBuildDone += () => callback();
    internal static void OnLevelCleanup(Action callback) => GTFO.API.LevelAPI.OnLevelCleanup += () => callback();
    internal static void OnEnterLevel(Action callback) => GTFO.API.LevelAPI.OnEnterLevel += () => callback();
    internal static void OnGameStateChanged(Action<eGameStateName,eGameStateName> callback) =>
        GTFO.API.EventAPI.OnGameStateChanged += (from,to) => callback(from,to);
}
