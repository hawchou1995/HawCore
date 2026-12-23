using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace CyberpunkScoutTendrils.Runtime
{
    /// <summary>
    /// Opt-in, rate-limited anchor diagnostic for one tendril.
    ///
    /// It answers exactly the question a "the tendril does not come out of the neck" report asks:
    /// where does the game say this tendril starts, where is its current tip, where is it going, and
    /// which renderer/shader did the plugin bind (or why it bound nothing). It is bounded in both
    /// directions: at most <see cref="MaxEntries"/> tendrils are tracked and each of them produces at
    /// most one line per <see cref="CooldownSeconds"/>, so it can never flood the log or run per frame
    /// on the hot path.
    /// </summary>
    internal sealed class AnchorDiagnostics
    {
        private const int MaxEntries = 64;
        private const double CooldownSeconds = 10.0;

        private readonly Dictionary<long, double> _lastEmitAt = new();

        internal int TrackedCount => _lastEmitAt.Count;

        internal void Clear() => _lastEmitAt.Clear();

        /// <summary>
        /// Records one diagnostic line for <paramref name="tendril"/> when its cooldown elapsed.
        /// Returns false when nothing should be logged (cooldown still running or budget exhausted).
        /// </summary>
        internal bool TryBuild(
            object? tendril,
            in TendrilPose pose,
            object? renderer,
            RendererState? binding,
            double now,
            out string line)
        {
            line = string.Empty;

            if (tendril == null)
            {
                return false;
            }

            long key = ReflectionAccess.Identity(tendril);
            if (_lastEmitAt.TryGetValue(key, out double last))
            {
                if (now - last < CooldownSeconds)
                {
                    return false;
                }
            }
            else if (_lastEmitAt.Count >= MaxEntries)
            {
                return false;
            }

            _lastEmitAt[key] = now;

            string rendererName = ReadName(renderer);
            string route = binding == null ? "none" : binding.Route.ToString();
            string shader = binding == null || binding.ShaderName.Length == 0 ? "?" : binding.ShaderName;
            string reason = binding == null || binding.UnavailableReason.Length == 0 ? "-" : binding.UnavailableReason;

            line = string.Format(
                CultureInfo.InvariantCulture,
                "diag: tendril id=0x{0:X} {1} renderer='{2}' shader='{3}' route={4} reason='{5}'",
                key,
                pose.Describe(),
                rendererName,
                shader,
                route,
                reason);

            return true;
        }

        private static string ReadName(object? instance)
        {
            if (instance == null)
            {
                return "<none>";
            }

            object? name = ReflectionAccess.GetValue(
                ReflectionAccess.FindMember(instance.GetType(), "name"),
                instance);

            return name as string ?? instance.GetType().Name;
        }
    }
}
