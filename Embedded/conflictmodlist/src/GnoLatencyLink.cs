using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;

namespace TeamModVersions;

// Optional read-only soft link to GTFONetOverhaul 1.2.0 (no compile-time reference, no network access).
// Metadata is resolved once from already loaded assemblies and cached as compiled getters/delegates.
// Every read validates the live current lobby, local Steam identity, teammate id, IsModded, RttMs and LastSeenMs.
internal static class GnoLatencyLink
{
    private const string RouterTypeName = "GTFONetOverhaul.Transport.TransportRouter";
    private const int MaxRttMs = 10000;
    private const long FreshMs = 10000; // same threshold GTFONetOverhaul uses for LastSeenMs
    internal const long NegativeRetryMs = 2000; // finite retry for the unbound branch; lobby switch/Reset clears it
    private static Binding? binding;
    private static long negativeUntil;
    private static ulong negativeLobby;
    private static int resolveAttempts;

    private sealed class Binding
    {
        private readonly Func<object?> instance;
        private readonly Func<object, object?> peers;
        private readonly Func<object, ulong> lobbyId, localId;
        private readonly Func<object, ulong, object?> tryGet;
        private readonly Func<object, bool> isModded;
        private readonly Func<object, int> rtt;
        private readonly Func<object, long> lastSeen;

        internal Binding(Func<object?> instance, Func<object, object?> peers, Func<object, ulong> lobbyId, Func<object, ulong> localId,
            Func<object, ulong, object?> tryGet, Func<object, bool> isModded, Func<object, int> rtt, Func<object, long> lastSeen)
        {
            this.instance = instance; this.peers = peers; this.lobbyId = lobbyId; this.localId = localId;
            this.tryGet = tryGet; this.isModded = isModded; this.rtt = rtt; this.lastSeen = lastSeen;
        }

        internal int Read(ulong lobby, ulong self, ulong peer, long nowMs)
        {
            object? router = instance();
            if (router == null) return -1;
            object? registry = peers(router);
            if (registry == null) return -1;
            if (lobbyId(registry) != lobby || localId(registry) != self) return -1;
            object? info = tryGet(registry, peer);
            if (info == null || !isModded(info)) return -1;
            long seen = lastSeen(info);
            if (seen <= 0 || seen > nowMs || nowMs - seen >= FreshMs) return -1;
            int ms = rtt(info);
            return ms is > 0 and <= MaxRttMs ? ms : -1;
        }
    }

    internal static int Read(ulong lobby, ulong self, ulong peer, IEnumerable<Assembly>? assemblies = null)
    {
        try
        {
            if (lobby == 0 || self == 0 || peer == 0 || peer == self) return -1;
            Binding? b = binding;
            if (b == null)
            {
                long nowTick = Environment.TickCount64;
                if (negativeLobby != lobby) { negativeLobby = lobby; negativeUntil = 0; }
                if (nowTick >= negativeUntil)
                {
                    resolveAttempts++;
                    b = Resolve(assemblies ?? AppDomain.CurrentDomain.GetAssemblies());
                    if (b != null) { binding = b; negativeUntil = 0; }
                    else negativeUntil = nowTick + NegativeRetryMs;
                }
            }
            return b == null ? -1 : b.Read(lobby, self, peer, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
        catch { return -1; }
    }

    internal static int ResolveAttempts => resolveAttempts;
    internal static void Reset() { binding = null; negativeUntil = 0; negativeLobby = 0; resolveAttempts = 0; }

    private static Binding? Resolve(IEnumerable<Assembly> assemblies)
    {
        try
        {
            Type? router = null;
            foreach (var assembly in assemblies)
            {
                try { router = assembly.GetType(RouterTypeName, false); } catch { router = null; }
                if (router != null) break;
            }
            if (router == null) return null;

            var instanceGet = router.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetGetMethod(false);
            var peersField = router.GetField("Peers", BindingFlags.Public | BindingFlags.Instance);
            if (instanceGet == null || instanceGet.ReturnType != router || peersField == null) return null;

            Type registry = peersField.FieldType;
            var lobbyGet = registry.GetProperty("CurrentLobbyId", BindingFlags.Public | BindingFlags.Instance)?.GetGetMethod(false);
            var localGet = registry.GetProperty("LocalSteamId", BindingFlags.Public | BindingFlags.Instance)?.GetGetMethod(false);
            if (lobbyGet == null || lobbyGet.ReturnType != typeof(ulong) || localGet == null || localGet.ReturnType != typeof(ulong)) return null;

            MethodInfo? tryGet = null;
            foreach (var method in registry.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                if (method.Name != "TryGet" || method.ReturnType != typeof(bool) || method.IsStatic) continue;
                var ps = method.GetParameters();
                if (ps.Length == 2 && ps[0].ParameterType == typeof(ulong) && ps[1].ParameterType.IsByRef) { tryGet = method; break; }
            }
            if (tryGet == null) return null;

            Type peerType = tryGet.GetParameters()[1].ParameterType.GetElementType()!;
            if (peerType.IsValueType) return null;
            var isModdedField = peerType.GetField("IsModded", BindingFlags.Public | BindingFlags.Instance);
            var rttField = peerType.GetField("RttMs", BindingFlags.Public | BindingFlags.Instance);
            var lastSeenField = peerType.GetField("LastSeenMs", BindingFlags.Public | BindingFlags.Instance);
            if (isModdedField == null || isModdedField.FieldType != typeof(bool) ||
                rttField == null || rttField.FieldType != typeof(int) ||
                lastSeenField == null || lastSeenField.FieldType != typeof(long)) return null;

            Func<object?> instance = Expression.Lambda<Func<object?>>(
                Expression.Convert(Expression.Call(instanceGet), typeof(object))).Compile();

            var obj = Expression.Parameter(typeof(object), "o");
            Func<object, object?> peers = Expression.Lambda<Func<object, object?>>(
                Expression.Convert(Expression.Field(Expression.Convert(obj, router), peersField), typeof(object)), obj).Compile();

            var reg = Expression.Parameter(typeof(object), "registry");
            Func<object, ulong> lobbyId = Expression.Lambda<Func<object, ulong>>(
                Expression.Call(Expression.Convert(reg, registry), lobbyGet), reg).Compile();
            var reg2 = Expression.Parameter(typeof(object), "registry");
            Func<object, ulong> localId = Expression.Lambda<Func<object, ulong>>(
                Expression.Call(Expression.Convert(reg2, registry), localGet), reg2).Compile();

            var reg3 = Expression.Parameter(typeof(object), "registry");
            var id = Expression.Parameter(typeof(ulong), "id");
            var info = Expression.Variable(peerType, "info");
            var found = Expression.Condition(
                Expression.Call(Expression.Convert(reg3, registry), tryGet, id, info),
                Expression.Convert(info, typeof(object)),
                Expression.Constant(null, typeof(object)));
            Func<object, ulong, object?> getPeer = Expression.Lambda<Func<object, ulong, object?>>(
                Expression.Block(new[] { info }, found), reg3, id).Compile();

            Func<object, bool> isModded = FieldGetter<bool>(peerType, isModdedField);
            Func<object, int> rtt = FieldGetter<int>(peerType, rttField);
            Func<object, long> lastSeen = FieldGetter<long>(peerType, lastSeenField);
            return new Binding(instance, peers, lobbyId, localId, getPeer, isModded, rtt, lastSeen);
        }
        catch { return null; }
    }

    private static Func<object, T> FieldGetter<T>(Type type, FieldInfo field)
    {
        var p = Expression.Parameter(typeof(object), "peer");
        return Expression.Lambda<Func<object, T>>(Expression.Field(Expression.Convert(p, type), field), p).Compile();
    }
}
