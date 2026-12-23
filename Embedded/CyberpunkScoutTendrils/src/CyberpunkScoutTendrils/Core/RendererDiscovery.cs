using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;

namespace CyberpunkScoutTendrils.Runtime
{
    /// <summary>
    /// Resolves the one renderer that belongs to a single live Scout tendril.
    ///
    /// The 0.1.x build walked the object graph from the tendril with a breadth-limited search and
    /// additionally called <c>GetComponentsInChildren</c> on any <c>gameObject</c>/<c>transform</c>
    /// member it met. When a tendril exposes the shared antenna root, that search returns the base
    /// renderer, the neck-region renderers and every sibling tendril, and all of them were then
    /// bound and rewritten. Nothing in the plugin needs that: <c>Enemies.ScoutAntenna</c> carries an
    /// explicit <c>m_renderer:MeshRenderer</c> field, so the correct target is exactly that field.
    ///
    /// This implementation therefore does one thing: read <c>m_renderer</c> from the tendril, verify
    /// it is a live <c>UnityEngine.Renderer</c>, and return it. It never climbs to a parent, never
    /// collects siblings and never touches the shared antenna base. No transformation is applied -
    /// the shader keeps producing the tendril path from the game's own <c>_PosNoise</c>,
    /// <c>_AntennaLength</c> and <c>_scoutHeadPos</c> inputs.
    /// </summary>
    internal sealed class RendererDiscovery
    {
        private static readonly ConcurrentDictionary<Type, MemberSlot> s_rendererMembers = new();

        private readonly List<object> _results = new();

        private sealed class MemberSlot
        {
            internal MemberSlot(MemberInfo? value)
            {
                Value = value;
            }

            internal MemberInfo? Value { get; }
        }

        /// <summary>Number of cached per-tendril-type member lookups.</summary>
        internal static int CachedTypeCount => s_rendererMembers.Count;

        internal static void ClearCaches() => s_rendererMembers.Clear();

        /// <summary>
        /// Returns either the tendril's own <c>m_renderer</c> or an empty list. The returned list is
        /// owned by this instance and is overwritten by the next call.
        /// </summary>
        internal IReadOnlyList<object> ResolveTendrilRenderer(object? tendril)
        {
            _results.Clear();

            if (tendril == null)
            {
                return _results;
            }

            Type? rendererType = ReflectionAccess.FindLoadedType("UnityEngine.Renderer");
            if (rendererType == null)
            {
                return _results;
            }

            Type tendrilType = tendril.GetType();
            if (!s_rendererMembers.TryGetValue(tendrilType, out MemberSlot? slot))
            {
                slot = new MemberSlot(ReflectionAccess.FindMember(tendrilType, "m_renderer"));
                s_rendererMembers[tendrilType] = slot;
            }

            if (slot.Value == null)
            {
                return _results;
            }

            object? value = ReflectionAccess.GetValue(slot.Value, tendril);
            if (value == null || !rendererType.IsInstanceOfType(value))
            {
                return _results;
            }

            // A pooled tendril can outlive its renderer; binding a destroyed renderer would keep a
            // dead Unity object referenced for the rest of the session.
            if (ReflectionAccess.TryIsDestroyed(value, out bool destroyed) && destroyed)
            {
                return _results;
            }

            _results.Add(value);
            return _results;
        }
    }
}
