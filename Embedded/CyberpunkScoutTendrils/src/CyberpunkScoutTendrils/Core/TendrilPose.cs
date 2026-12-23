using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace CyberpunkScoutTendrils.Runtime
{
    /// <summary>One finite three-component sample read out of a boxed Unity vector struct.</summary>
    internal readonly struct Vec3Sample
    {
        internal Vec3Sample(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        internal float X { get; }

        internal float Y { get; }

        internal float Z { get; }

        /// <summary>False for NaN/Infinity, which would otherwise turn into a broken effect position.</summary>
        internal bool IsFinite => float.IsFinite(X) && float.IsFinite(Y) && float.IsFinite(Z);

        internal double DistanceTo(in Vec3Sample other)
        {
            double dx = (double)X - other.X;
            double dy = (double)Y - other.Y;
            double dz = (double)Z - other.Z;
            return Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        }

        /// <summary>Writes the normalized direction into <paramref name="result"/>; false when degenerate.</summary>
        internal bool TryDirectionTo(in Vec3Sample other, out Vec3Sample result)
        {
            double dx = (double)other.X - X;
            double dy = (double)other.Y - Y;
            double dz = (double)other.Z - Z;
            double length = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
            if (!(length > 1e-6) || double.IsNaN(length) || double.IsInfinity(length))
            {
                result = default;
                return false;
            }

            result = new Vec3Sample((float)(dx / length), (float)(dy / length), (float)(dz / length));
            return result.IsFinite;
        }
    }

    /// <summary>
    /// Position snapshot of one live Scout tendril, read from the tendril's own fields
    /// (<c>m_sourcePos</c> / <c>m_currentPos</c> / <c>m_targetPos</c> / <c>m_hasReachedEnd</c>),
    /// which are the values the vanilla antenna shader uses to grow the tendril out of the head.
    /// Nothing here writes to the game: this is a read-only view used for the cosmetic tracer and
    /// for the opt-in anchor diagnostic.
    /// </summary>
    internal readonly struct TendrilPose
    {
        internal TendrilPose(
            bool valid,
            Vec3Sample source,
            Vec3Sample current,
            Vec3Sample target,
            bool hasReachedEnd,
            int state,
            bool stateReadable = true)
        {
            Valid = valid;
            Source = source;
            Current = current;
            Target = target;
            HasReachedEnd = hasReachedEnd;
            State = state;
            StateReadable = stateReadable;
        }

        /// <summary>True when at least one finite position was readable.</summary>
        internal bool Valid { get; }

        /// <summary>The antenna root position reported by the game (<c>_scoutHeadPos</c> source).</summary>
        internal Vec3Sample Source { get; }

        /// <summary>The live tendril tip.</summary>
        internal Vec3Sample Current { get; }

        /// <summary>Where the tendril is growing to.</summary>
        internal Vec3Sample Target { get; }

        internal bool HasReachedEnd { get; }

        /// <summary>Raw <c>m_state</c> value when the field exists and was converted, otherwise -1.</summary>
        internal int State { get; }

        /// <summary>
        /// Whether <see cref="State"/> is a real sample. False means <c>m_state</c> was missing or not convertible,
        /// which is a different situation from "the tendril is simply not extending": the caller must report it
        /// instead of treating every tendril as idle.
        /// </summary>
        internal bool StateReadable { get; }

        /// <summary>Origin the tracer should start from: live tip, then target, then antenna root.</summary>
        internal Vec3Sample Origin => Current.IsFinite ? Current : (Target.IsFinite ? Target : Source);

        internal string Describe() => string.Format(
            CultureInfo.InvariantCulture,
            "src=({0:F2},{1:F2},{2:F2}) cur=({3:F2},{4:F2},{5:F2}) dst=({6:F2},{7:F2},{8:F2}) reachedEnd={9} state={10}",
            Source.X, Source.Y, Source.Z,
            Current.X, Current.Y, Current.Z,
            Target.X, Target.Y, Target.Z,
            HasReachedEnd ? "true" : "false",
            State);
    }

    /// <summary>
    /// Cached, allocation-free reader for <see cref="TendrilPose"/>. Every (Type, member) lookup is
    /// resolved once and stored per tendril type; the vector component members are resolved per
    /// vector type. No writes, no transforms, no parenting.
    /// </summary>
    internal sealed class TendrilPoseReader
    {
        private const int MaxTrackedTypes = 32;

        /// <summary>Placeholder for "this position could not be read"; never used as a real position.</summary>
        private static readonly Vec3Sample Unread = new Vec3Sample(float.NaN, float.NaN, float.NaN);

        private sealed class TypeMap
        {
            internal MemberInfo? Source;
            internal MemberInfo? Current;
            internal MemberInfo? Target;
            internal MemberInfo? HasReachedEnd;
            internal MemberInfo? State;
            internal Type? VectorType;
            internal MemberInfo? Vx;
            internal MemberInfo? Vy;
            internal MemberInfo? Vz;
        }

        private readonly Dictionary<Type, TypeMap> _maps = new();

        internal int TrackedTypeCount => _maps.Count;

        internal void ClearCaches() => _maps.Clear();

        internal bool TryRead(object? tendril, out TendrilPose pose)
        {
            pose = default;
            if (tendril == null)
            {
                return false;
            }

            TypeMap map;
            Type type = tendril.GetType();
            if (!_maps.TryGetValue(type, out TypeMap? existing))
            {
                if (_maps.Count >= MaxTrackedTypes)
                {
                    // Bounded: the game has one tendril type, so this only guards against a
                    // pathological session. Falling back keeps the hot path allocation free.
                    return false;
                }

                existing = BuildMap(type);
                _maps[type] = existing;
            }

            map = existing;

            if (map.Vx == null || map.Vy == null || map.Vz == null)
            {
                return false;
            }

            bool hasSource = TryReadVector(map, map.Source, tendril, out Vec3Sample source);
            bool hasCurrent = TryReadVector(map, map.Current, tendril, out Vec3Sample current);
            bool hasTarget = TryReadVector(map, map.Target, tendril, out Vec3Sample target);
            if (!hasSource && !hasCurrent && !hasTarget)
            {
                return false;
            }

            bool reachedEnd = false;
            if (map.HasReachedEnd != null)
            {
                object? value = ReflectionAccess.GetValue(map.HasReachedEnd, tendril);
                reachedEnd = value is bool flag && flag;
            }

            int state = -1;
            bool stateReadable = false;
            if (map.State != null)
            {
                object? value = ReflectionAccess.GetValue(map.State, tendril);
                if (value != null)
                {
                    try
                    {
                        state = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                        stateReadable = true;
                    }
                    catch
                    {
                        state = -1;
                    }
                }
            }

            pose = new TendrilPose(true, source, current, target, reachedEnd, state, stateReadable);
            return true;
        }

        private static TypeMap BuildMap(Type tendrilType)
        {
            var map = new TypeMap
            {
                Source = ReflectionAccess.FindMember(tendrilType, "m_sourcePos"),
                Current = ReflectionAccess.FindMember(tendrilType, "m_currentPos"),
                Target = ReflectionAccess.FindMember(tendrilType, "m_targetPos"),
                HasReachedEnd = ReflectionAccess.FindMember(tendrilType, "m_hasReachedEnd"),
                State = ReflectionAccess.FindMember(tendrilType, "m_state")
            };

            Type? vectorType = ReflectionAccess.GetMemberType(map.Current)
                ?? ReflectionAccess.GetMemberType(map.Target)
                ?? ReflectionAccess.GetMemberType(map.Source);

            if (vectorType != null)
            {
                map.VectorType = vectorType;
                map.Vx = ReflectionAccess.FindMember(vectorType, "x");
                map.Vy = ReflectionAccess.FindMember(vectorType, "y");
                map.Vz = ReflectionAccess.FindMember(vectorType, "z");

                if (map.Vx == null || map.Vy == null || map.Vz == null)
                {
                    map.Vx = null;
                    map.Vy = null;
                    map.Vz = null;
                }
            }

            return map;
        }

        private bool TryReadVector(TypeMap map, MemberInfo? member, object tendril, out Vec3Sample sample)
        {
            // A "not read" sample is NaN, not (0,0,0): zero is a perfectly valid position and would
            // otherwise be mistaken for the real tendril tip at the world origin.
            sample = Unread;
            if (member == null)
            {
                return false;
            }

            object? boxed = ReflectionAccess.GetValue(member, tendril);
            if (boxed == null)
            {
                return false;
            }

            float x = ReadComponent(map.Vx!, boxed);
            float y = ReadComponent(map.Vy!, boxed);
            float z = ReadComponent(map.Vz!, boxed);
            var candidate = new Vec3Sample(x, y, z);
            if (!candidate.IsFinite)
            {
                return false;
            }

            sample = candidate;
            return true;
        }

        private static float ReadComponent(MemberInfo member, object boxed)
        {
            object? value = ReflectionAccess.GetValue(member, boxed);
            if (value is float single)
            {
                return single;
            }

            if (value == null)
            {
                return float.NaN;
            }

            try
            {
                return Convert.ToSingle(value, CultureInfo.InvariantCulture);
            }
            catch
            {
                return float.NaN;
            }
        }
    }
}
