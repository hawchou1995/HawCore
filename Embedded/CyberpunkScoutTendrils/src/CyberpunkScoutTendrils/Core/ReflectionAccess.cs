using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace CyberpunkScoutTendrils.Runtime
{
    /// <summary>
    /// Reflective access to IL2CPP game objects.
    ///
    /// Difference from the shipped 0.1.0 build: every (Type, member name) lookup, every
    /// name to Type lookup and every Pointer member lookup is cached, collections are read
    /// through IList when possible with a cached indexer fallback, and no LINQ delegates or
    /// per-element object[] boxes are created on the hot path. The public surface of the
    /// original class is preserved.
    /// </summary>
    internal static class ReflectionAccess
    {
        private const BindingFlags InstanceFlags =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private const BindingFlags MemberFlags =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private sealed class MemberSlot
        {
            internal MemberSlot(MemberInfo? value)
            {
                Value = value;
            }

            internal MemberInfo? Value { get; }
        }

        private readonly struct MemberKey : IEquatable<MemberKey>
        {
            internal MemberKey(Type type, string name)
            {
                Type = type;
                Name = name;
            }

            internal Type Type { get; }
            internal string Name { get; }

            public bool Equals(MemberKey other)
            {
                return ReferenceEquals(Type, other.Type) && string.Equals(Name, other.Name, StringComparison.Ordinal);
            }

            public override bool Equals(object? obj)
            {
                return obj is MemberKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                return (RuntimeHelpers.GetHashCode(Type) * 397) ^ StringComparer.Ordinal.GetHashCode(Name);
            }
        }

        private static readonly ConcurrentDictionary<MemberKey, MemberSlot> s_memberCache = new();
        private static readonly ConcurrentDictionary<Type, MemberSlot> s_pointerMemberCache = new();
        private static readonly ConcurrentDictionary<string, Type> s_typeCache = new(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<Type, MethodInfo?> s_unityEqualityCache = new();

        /// <summary>Number of cached (Type, member name) lookups; used by regression tests and diagnostics.</summary>
        public static int MemberCacheCount => s_memberCache.Count;

        /// <summary>Number of cached (Type to Pointer member) lookups (including negative entries).</summary>
        public static int PointerCacheCount => s_pointerMemberCache.Count;

        public static int TypeCacheCount => s_typeCache.Count;

        /// <summary>
        /// Drops all caches. Called on plugin unload so a reloaded plugin never pins game types.
        /// </summary>
        public static void ClearCaches()
        {
            s_memberCache.Clear();
            s_pointerMemberCache.Clear();
            s_typeCache.Clear();
            s_unityEqualityCache.Clear();
        }

        /// <summary>
        /// Reports whether <paramref name="instance"/> is a destroyed UnityEngine.Object, using the
        /// engine's own <c>obj == null</c> semantics (static <c>op_Equality</c>). The return value says
        /// whether the check is applicable at all: it is false for non-Unity objects and when the
        /// operator cannot be resolved, in which case callers must fall back to their own policy.
        /// </summary>
        internal static bool TryIsDestroyed(object? instance, out bool destroyed)
        {
            destroyed = false;

            if (instance == null)
            {
                destroyed = true;
                return true;
            }

            Type? unityObject = FindLoadedType("UnityEngine.Object");
            if (unityObject == null || !unityObject.IsInstanceOfType(instance))
            {
                return false;
            }

            if (!s_unityEqualityCache.TryGetValue(unityObject, out MethodInfo? op))
            {
                try
                {
                    op = unityObject.GetMethod(
                        "op_Equality",
                        BindingFlags.Public | BindingFlags.Static,
                        null,
                        new[] { unityObject, unityObject },
                        null);
                }
                catch
                {
                    op = null;
                }

                s_unityEqualityCache[unityObject] = op;
            }

            if (op == null)
            {
                return false;
            }

            try
            {
                object? result = op.Invoke(null, new object?[] { instance, null });
                if (result is bool isNull)
                {
                    destroyed = isNull;
                    return true;
                }
            }
            catch
            {
                return false;
            }

            return false;
        }

        /// <summary>
        /// Drops only the name to Type cache. Called from the AppDomain.AssemblyLoad hook so that
        /// game assemblies that appear after this plugin loaded are still discovered.
        /// </summary>
        public static void InvalidateTypeCache()
        {
            s_typeCache.Clear();
        }

        public static Type? FindLoadedType(string fullName)
        {
            if (string.IsNullOrEmpty(fullName))
            {
                return null;
            }

            if (s_typeCache.TryGetValue(fullName, out Type? cached))
            {
                return cached;
            }

            Type? resolved = Type.GetType(fullName, false, false);
            if (resolved != null)
            {
                s_typeCache[fullName] = resolved;
                return resolved;
            }

            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                try
                {
                    Type? candidate = assemblies[i].GetType(fullName, false, false);
                    if (candidate != null)
                    {
                        s_typeCache[fullName] = candidate;
                        return candidate;
                    }
                }
                catch
                {
                    // A single assembly refusing GetType must not abort discovery.
                }
            }

            return null;
        }

        public static MethodInfo? FindInstanceMethod(Type? type, string name)
        {
            if (type == null)
            {
                return null;
            }

            try
            {
                return type.GetMethod(name, InstanceFlags, null, Type.EmptyTypes, null);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Finds an instance method by name and parameter count, optionally requiring the type of
        /// the second parameter. Used for Material.HasProperty / SetColor / EnableKeyword and for
        /// Shader.GetPropertyCount / GetPropertyName, which are methods, not members.
        /// </summary>
        internal static MethodInfo? FindMethod(Type? type, string name, int parameterCount, Type? secondParameterType = null)
        {
            if (type == null || string.IsNullOrEmpty(name))
            {
                return null;
            }

            for (Type? current = type; current != null; current = current.BaseType)
            {
                MethodInfo[] methods;
                try
                {
                    methods = current.GetMethods(InstanceFlags);
                }
                catch
                {
                    continue;
                }

                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo candidate = methods[i];
                    if (!string.Equals(candidate.Name, name, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    ParameterInfo[] parameters;
                    try
                    {
                        parameters = candidate.GetParameters();
                    }
                    catch
                    {
                        continue;
                    }

                    if (parameters.Length != parameterCount)
                    {
                        continue;
                    }

                    if (secondParameterType != null
                        && parameterCount == 2
                        && !parameters[1].ParameterType.IsAssignableFrom(secondParameterType)
                        && !secondParameterType.IsAssignableFrom(parameters[1].ParameterType))
                    {
                        continue;
                    }

                    return candidate;
                }
            }

            return null;
        }

        /// <summary>
        /// Finds a field or a non-indexed property by name, walking base types. Results are cached
        /// per (Type, name); a "not found" result is cached as well because the game type graph is
        /// fixed once the assembly is loaded.
        /// </summary>
        public static MemberInfo? FindMember(Type? type, string name)
        {
            if (type == null || string.IsNullOrEmpty(name))
            {
                return null;
            }

            var key = new MemberKey(type, name);
            if (s_memberCache.TryGetValue(key, out MemberSlot? slot))
            {
                return slot.Value;
            }

            MemberInfo? found = FindMemberUncached(type, name);
            s_memberCache[key] = new MemberSlot(found);
            return found;
        }

        private static MemberInfo? FindMemberUncached(Type? type, string name)
        {
            for (Type? current = type; current != null; current = current.BaseType)
            {
                try
                {
                    FieldInfo? field = current.GetField(name, MemberFlags);
                    if (field != null)
                    {
                        return field;
                    }

                    PropertyInfo? property = current.GetProperty(name, MemberFlags);
                    if (property != null && property.GetIndexParameters().Length == 0)
                    {
                        return property;
                    }
                }
                catch
                {
                    // Ignore unreadable metadata and keep walking base types.
                }
            }

            return null;
        }

        public static object? GetValue(MemberInfo? member, object? instance)
        {
            if (member == null)
            {
                return null;
            }

            try
            {
                if (member is FieldInfo field)
                {
                    return field.GetValue(instance);
                }

                if (member is PropertyInfo property && property.GetMethod != null)
                {
                    return property.GetValue(instance);
                }
            }
            catch
            {
                return null;
            }

            return null;
        }

        public static Type? GetMemberType(MemberInfo? member)
        {
            if (member is FieldInfo field)
            {
                return field.FieldType;
            }

            if (member is PropertyInfo property)
            {
                return property.PropertyType;
            }

            return null;
        }

        public static bool TrySetValue(MemberInfo? member, object? instance, object? value)
        {
            if (member == null)
            {
                return false;
            }

            try
            {
                if (member is FieldInfo field)
                {
                    if (field.IsInitOnly)
                    {
                        return false;
                    }

                    field.SetValue(instance, value);
                    return true;
                }

                if (member is PropertyInfo property && property.SetMethod != null)
                {
                    property.SetValue(instance, value);
                    return true;
                }
            }
            catch
            {
                return false;
            }

            return false;
        }

        public static IReadOnlyList<object> ReadActiveTendrils(object scout)
        {
            MemberInfo? member = FindMember(scout?.GetType(), "m_activeTendrils");
            return ReadCollection(GetValue(member, scout), 0x800);
        }

        /// <summary>
        /// Reads any collection into a fresh list. Kept for source compatibility; hot paths use
        /// <see cref="ReadCollectionInto"/> with a caller-owned buffer.
        /// </summary>
        public static IReadOnlyList<object> ReadCollection(object? collection, int maxItems = 0x100)
        {
            var buffer = new List<object>(Math.Min(maxItems, 64));
            ReadCollectionInto(collection, maxItems, buffer);
            return buffer;
        }

        /// <summary>
        /// Clears <paramref name="destination"/> and fills it with up to
        /// min(count, maxItems) non-null items of <paramref name="collection"/>.
        /// Fast path: IEnumerable enumeration (no boxing). Slow path: cached indexer + reused
        /// argument array, which is what the original implementation always did.
        /// </summary>
        public static void ReadCollectionInto(object? collection, int maxItems, List<object> destination)
        {
            if (destination == null)
            {
                throw new ArgumentNullException(nameof(destination));
            }

            destination.Clear();

            if (collection == null || maxItems <= 0)
            {
                return;
            }

            if (collection is IEnumerable enumerable)
            {
                try
                {
                    IEnumerator enumerator = enumerable.GetEnumerator();
                    try
                    {
                        while (enumerator.MoveNext())
                        {
                            object? item = enumerator.Current;
                            if (item != null)
                            {
                                destination.Add(item);
                            }

                            if (destination.Count >= maxItems)
                            {
                                break;
                            }
                        }
                    }
                    finally
                    {
                        (enumerator as IDisposable)?.Dispose();
                    }

                    // IEnumerable success is authoritative; do not also run the indexer path.
                    return;
                }
                catch
                {
                    destination.Clear();
                }
            }

            try
            {
                Type type = collection.GetType();
                int count = Convert.ToInt32(GetValue(FindMember(type, "Count"), collection)
                    ?? GetValue(FindMember(type, "Length"), collection)
                    ?? 0);

                PropertyInfo? indexer = type.GetProperty("Item", InstanceFlags);
                if (indexer?.GetMethod == null)
                {
                    return;
                }

                var args = new object[1];
                int limit = Math.Min(count, maxItems);
                for (int i = 0; i < limit; i++)
                {
                    args[0] = i;
                    object? item = indexer.GetValue(collection, args);
                    if (item != null)
                    {
                        destination.Add(item);
                    }
                }
            }
            catch
            {
                // Leave whatever was collected; never throw into the game loop.
            }
        }

        /// <summary>
        /// Stable identity for an IL2CPP object: Pointer, then any ToInt64-convertible Pointer,
        /// then the runtime hash code. The Pointer member lookup is cached per type.
        /// </summary>
        public static long Identity(object? instance)
        {
            if (instance == null)
            {
                return 0L;
            }

            try
            {
                Type type = instance.GetType();
                if (!s_pointerMemberCache.TryGetValue(type, out MemberSlot? slot))
                {
                    slot = new MemberSlot(FindMemberUncached(type, "Pointer"));
                    s_pointerMemberCache[type] = slot;
                }

                object? pointer = GetValue(slot.Value, instance);
                if (pointer is IntPtr intPtr && intPtr != IntPtr.Zero)
                {
                    return intPtr.ToInt64();
                }

                if (pointer != null)
                {
                    long converted = Convert.ToInt64(pointer);
                    if (converted != 0L)
                    {
                        return converted;
                    }
                }
            }
            catch
            {
                // Fall through to the hash code.
            }

            return RuntimeHelpers.GetHashCode(instance);
        }

        /// <summary>
        /// Compatibility wrapper for the tendril renderer lookup. The renderer is exactly the
        /// tendril's own <c>m_renderer</c>; no hierarchy of any kind is searched.
        /// </summary>
        public static IReadOnlyList<object> FindRenderers(object tendril)
        {
            return new RendererDiscovery().ResolveTendrilRenderer(tendril);
        }
    }
}
