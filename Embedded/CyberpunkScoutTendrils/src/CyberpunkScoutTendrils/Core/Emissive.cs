using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using CyberpunkScoutTendrils.Config;

namespace CyberpunkScoutTendrils.Runtime
{
    /// <summary>Which emissive strategy the plugin is allowed to use.</summary>
    public enum EmissivePathMode
    {
        /// <summary>Property block first, then shader swap, otherwise report why it is unavailable.</summary>
        Auto = 0,

        /// <summary>Only write emission through renderer property blocks (0.1.0 behaviour).</summary>
        PropertyBlock = 1,

        /// <summary>Only use an emissive shader swap.</summary>
        ShaderSwap = 2,

        /// <summary>Do not touch renderers at all.</summary>
        Off = 3
    }

    /// <summary>How a specific renderer currently produces emissive output.</summary>
    public enum EmissiveRoute
    {
        None = 0,
        PropertyBlock = 1,
        ShaderSwap = 2,
        Unavailable = 3
    }

    /// <summary>Injected lookup of emissive-capable shaders; the shipping implementation uses UnityEngine.Shader.Find.</summary>
    public interface IEmissiveShaderCatalog
    {
        object? FindShader(string shaderName);

        string? DescribeShader(object? shader);
    }

    /// <summary>Reflection-only implementation of <see cref="IEmissiveShaderCatalog"/>.</summary>
    internal sealed class UnityShaderCatalog : IEmissiveShaderCatalog
    {
        private readonly ConcurrentDictionary<string, object?> _cache = new(StringComparer.Ordinal);

        public object? FindShader(string shaderName)
        {
            if (string.IsNullOrEmpty(shaderName))
            {
                return null;
            }

            if (_cache.TryGetValue(shaderName, out object? cached))
            {
                return cached;
            }

            object? found = null;
            try
            {
                Type? shaderType = ReflectionAccess.FindLoadedType("UnityEngine.Shader");
                MethodInfo? find = shaderType?.GetMethod(
                    "Find",
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    new[] { typeof(string) },
                    null);

                if (find != null)
                {
                    found = find.Invoke(null, new object[] { shaderName });
                }
            }
            catch
            {
                found = null;
            }

            // Never cache a miss: a shader may become resolvable later in the session (asset
            // bundle finished loading, another mod registered shaders, scene change). Caching the
            // null would make the shader permanently invisible to this plugin.
            if (found != null)
            {
                _cache[shaderName] = found;
            }

            return found;
        }

        /// <summary>Dropped on plugin unload / explicit cache invalidation.</summary>
        internal void ClearCache() => _cache.Clear();

        public string? DescribeShader(object? shader)
        {
            if (shader == null)
            {
                return null;
            }

            object? name = ReflectionAccess.GetValue(ReflectionAccess.FindMember(shader.GetType(), "name"), shader);
            return name as string ?? shader.ToString();
        }
    }

    /// <summary>
    /// Everything the renderer pass needs that is not part of the on-disk config schema.
    /// Built by Plugin from config entries so that the config keys stay in one place.
    /// </summary>
    public sealed class EmissiveOptions
    {
        public EmissivePathMode Path { get; set; } = EmissivePathMode.Auto;
        public string ShaderName { get; set; } = string.Empty;
        public int MaxMaterialSwaps { get; set; } = 64;
        public float WriteEpsilon { get; set; } = 0.002f;

        /// <summary>Candidate shaders probed in order when <see cref="ShaderName"/> is empty.</summary>
        public static readonly string[] CandidateShaders = { "HDRP/Lit", "HDRP/Unlit", "Standard" };

        internal string Signature => string.Concat(
            (int)Path,
            "|",
            ShaderName ?? string.Empty,
            "|",
            MaxMaterialSwaps.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Per-renderer emissive bookkeeping. Replaces the 0.1.0 nested RendererState.</summary>
    internal sealed class RendererState
    {
        public object? Renderer;
        public object? OriginalBlock;
        public object? WorkingBlock;
        public MethodInfo? GetBlock;
        public MethodInfo? SetBlock;
        public MethodInfo? SetColor;
        public string PropertyName = string.Empty;
        public string ShaderName = string.Empty;

        public EmissiveRoute Route;
        public bool RouteResolved;
        public string RouteSignature = string.Empty;
        public string UnavailableReason = string.Empty;

        public object? OriginalShader;
        public object? SwappedMaterial;
        public bool Swapped;

        /// <summary>
        /// <c>Renderer.sharedMaterial</c> as it was before this binding instanced a material. Unity's
        /// <c>renderer.material</c> clones the shared material on first read; keeping the reference is
        /// what makes the clone reversible (write it back on failure, Off, disable, stale cleanup and
        /// unload). Null means this binding never instanced anything.
        /// </summary>
        public object? OriginalSharedMaterial;

        /// <summary>True once <c>renderer.material</c> was read for this binding.</summary>
        public bool InstancedMaterial;

        /// <summary>
        /// The material instance this binding created. Restore only writes the shared material back when
        /// the renderer still points at exactly this instance; if another mod replaced it in the
        /// meantime, that change is left alone.
        /// </summary>
        public object? InstancedMaterialRef;

        /// <summary>
        /// Set once the runtime proved it cannot copy the game's property block. The route is then
        /// skipped without allocating another block or touching the renderer.
        /// </summary>
        public bool BlockCopyUnsupported;

        /// <summary>
        /// True when the renderer no longer pointed at our instance during restore, i.e. something else
        /// replaced the material and the plugin intentionally left it alone.
        /// </summary>
        public bool OverwrittenElsewhere;

        public ColorSample LastColor;
        public bool HasWritten;
    }

    /// <summary>
    /// Emissive writer with two genuinely different routes:
    ///
    /// 1. PropertyBlock - the renderer material already declares _EmissiveColor or _EmissionColor,
    ///    so per-renderer MaterialPropertyBlock overrides produce emission.
    /// 2. ShaderSwap - the renderer material has no emission channel at all (this is the case for
    ///    GTFO's Cell/Enemy/ScoutTendril shader, whose only property is Diffuse). In that case the
    ///    instance material's shader is replaced with a shader that really does declare an emission
    ///    property, the emission colour is written, and the original shader is restored on disable,
    ///    stale cleanup and unload.
    ///
    /// Success is only reported when the resulting material actually answers HasProperty for an
    /// emission name; otherwise the swap is rolled back and a diagnostic string explains why.
    /// </summary>
    internal sealed class EmissiveApplier
    {
        internal static readonly string[] EmissionPropertyNames = { "_EmissiveColor", "_EmissionColor" };

        /// <summary>
        /// Shader-name tokens of the game's own Scout tendril shader family. A material in this family
        /// is never shader-swapped and never instanced by the glow path: its tendril path (root, length,
        /// bend) is produced in the vertex stage, so replacing the shader can visibly detach a tendril
        /// from the head.
        /// </summary>
        internal static readonly string[] NativeTendrilShaderTokens = { "ScoutTendril", "ScoutAntenna" };

        private static readonly string[] s_baseColorPropertyNames =
        {
            "_BaseColor", "_Color", "_UnlitColor", "Diffuse"
        };

        private static readonly ConcurrentDictionary<Type, MethodInfo?> s_hasPropertyCache = new();
        private static readonly ConcurrentDictionary<Type, MethodInfo?> s_destroyMethodCache = new();
        private static readonly ConcurrentDictionary<string, MethodInfo?> s_setColorCache = new(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<Type, MemberInfo?> s_shaderMemberCache = new();
        private static readonly ConcurrentDictionary<Type, MethodInfo?> s_enableKeywordCache = new();

        private readonly IEmissiveShaderCatalog _catalog;
        private readonly object?[] _arg1 = new object?[2];
        private int _swapCount;

        internal EmissiveApplier(IEmissiveShaderCatalog catalog)
        {
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        internal int MaterialSwapCount => _swapCount;

        internal static void ClearCaches()
        {
            s_hasPropertyCache.Clear();
            s_destroyMethodCache.Clear();
            s_setColorCache.Clear();
            s_shaderMemberCache.Clear();
        }

        /// <summary>
        /// Restores whatever the active route changed and drops every handle for it, so the next
        /// ResolveRoute starts from a clean binding.
        /// </summary>
        private void ReleaseRoute(object? renderer, RendererState state)
        {
            Restore(renderer, state);
            ResetBinding(state);
        }

        internal static void ResetBinding(RendererState state)
        {
            state.Route = EmissiveRoute.None;
            state.RouteResolved = false;
            state.RouteSignature = string.Empty;
            state.UnavailableReason = string.Empty;
            state.PropertyName = string.Empty;
            state.ShaderName = string.Empty;
            state.OriginalBlock = null;
            state.WorkingBlock = null;
            state.GetBlock = null;
            state.SetBlock = null;
            state.SetColor = null;
            state.OriginalShader = null;
            state.SwappedMaterial = null;
            state.Swapped = false;
            state.OriginalSharedMaterial = null;
            state.InstancedMaterial = false;
            state.InstancedMaterialRef = null;
            state.BlockCopyUnsupported = false;
            state.OverwrittenElsewhere = false;
            state.HasWritten = false;
            state.LastColor = default;
        }

        /// <summary>Clears the shared reflection caches and this applier's shader catalog cache.</summary>
        internal void InvalidateCaches()
        {
            ClearCaches();
            (_catalog as UnityShaderCatalog)?.ClearCache();
        }

        internal bool TryApply(
            object renderer,
            Type colorType,
            ColorSample color,
            RendererState state,
            EmissiveOptions options,
            out string error)
        {
            error = string.Empty;

            if (options.Path == EmissivePathMode.Off)
            {
                // Leaving the glow path must undo whatever the previous route did, otherwise the
                // swapped shader or the property block would stay applied with no owner left.
                ReleaseRoute(renderer, state);
                return false;
            }

            try
            {
                if (state.RouteResolved && !string.Equals(state.RouteSignature, options.Signature, StringComparison.Ordinal))
                {
                    // Options changed: undo the previous route *before* re-resolving, otherwise the
                    // old property block or swapped shader leaks into the newly selected mode.
                    ReleaseRoute(renderer, state);
                }

                object? material = ReflectionAccess.GetValue(
                    ReflectionAccess.FindMember(renderer.GetType(), "sharedMaterial"),
                    renderer);

                if (material == null)
                {
                    return false;
                }

                string shaderName = ReadShaderName(material) ?? string.Empty;

                if (!state.RouteResolved || state.Route == EmissiveRoute.None)
                {
                    ResolveRoute(material, shaderName, renderer, state, options, ref error);
                    state.RouteResolved = true;
                    state.RouteSignature = options.Signature;
                }

                if (state.Route == EmissiveRoute.Unavailable)
                {
                    error = state.UnavailableReason;
                    return false;
                }

                if (state.Route == EmissiveRoute.ShaderSwap)
                {
                    return WriteSwap(state, colorType, color, options, out error);
                }

                return WritePropertyBlock(renderer, material, colorType, color, state, options, out error);
            }
            catch (TargetInvocationException ex)
            {
                error = "Emissive property-block call failed: " + (ex.InnerException?.GetType().Name ?? ex.GetType().Name);
                return false;
            }
            catch (Exception ex)
            {
                error = "Emissive renderer update failed: " + ex.GetType().Name;
                return false;
            }
        }

        private void ResolveRoute(
            object material,
            string shaderName,
            object renderer,
            RendererState state,
            EmissiveOptions options,
            ref string error)
        {
            state.ShaderName = shaderName;

            if (options.Path != EmissivePathMode.ShaderSwap)
            {
                string property = FindEmissionProperty(material);
                if (property.Length > 0)
                {
                    state.Route = EmissiveRoute.PropertyBlock;
                    state.PropertyName = property;
                    return;
                }
            }

            if (options.Path == EmissivePathMode.PropertyBlock)
            {
                state.Route = EmissiveRoute.Unavailable;
                state.UnavailableReason = string.Format(
                    CultureInfo.InvariantCulture,
                    "material shader '{0}' declares no emissive property (checked {1}); property-block glow is a no-op on this shader.",
                    shaderName,
                    string.Join("/", EmissionPropertyNames));
                return;
            }

            // The vanilla Scout tendril shader family is never replaced, in any mode. The tendril's
            // visible origin, length and bend are produced in the vertex stage from _PosNoise,
            // _AntennaLength and _scoutHeadPos; replacing this shader is what can drop the root and
            // the native path, and it is the mechanism that ran in the 0.1.2 session (the probe
            // instanced the material and never gave the clone back).
            if (IsNativeTendrilShader(shaderName))
            {
                state.Route = EmissiveRoute.Unavailable;
                state.UnavailableReason = string.Format(
                    CultureInfo.InvariantCulture,
                    "native Scout tendril shader '{0}' is never shader-swapped: it has no emissive channel (_EmissiveColor/_EmissionColor absent; _Color/_SSSColor are surface colours), and _PosNoise/_AntennaLength/_scoutHeadPos must stay untouched; Auto may only apply the explicit brightness-only tendril colour fallback (not true emission or bloom).",
                    shaderName);
                return;
            }

            // The swap cap must be enforced *before* touching renderer.material: reading that
            // property makes Unity clone the shared material for this renderer, so checking the cap
            // afterwards would leak one material instance per renderer past the cap.
            if (_swapCount >= options.MaxMaterialSwaps)
            {
                state.Route = EmissiveRoute.Unavailable;
                state.UnavailableReason = string.Format(
                    CultureInfo.InvariantCulture,
                    "material swap cap reached ({0}); emissive shader swap skipped.",
                    options.MaxMaterialSwaps);
                return;
            }

            // Probe the candidate shader on a throwaway material first: a candidate that exposes no
            // emissive property is rejected without instancing anything on the renderer, which is
            // exactly the leak that made the failed 0.1.2 swap permanent.
            if (!TryProbeCandidateShader(material, shaderName, options, out object? chosenShader, out string chosenName, out string probeError))
            {
                state.Route = EmissiveRoute.Unavailable;
                state.UnavailableReason = probeError;
                return;
            }

            object? instanceMaterial = ReflectionAccess.GetValue(
                ReflectionAccess.FindMember(renderer.GetType(), "material"),
                renderer);

            if (instanceMaterial == null)
            {
                state.Route = EmissiveRoute.Unavailable;
                state.UnavailableReason = "renderer.material is unavailable; cannot replace the renderer shader.";
                return;
            }

            // Remember the shared material *before* reading renderer.material replaced it, so every
            // restore path (failure, Off, config switch, disable, stale cleanup, unload) can put the
            // exact original reference back instead of leaving a private clone behind.
            state.OriginalSharedMaterial = material;
            state.InstancedMaterial = true;
            state.InstancedMaterialRef = instanceMaterial;

            if (!TrySwapShader(instanceMaterial, shaderName, chosenShader, chosenName, state, out string swapError))
            {
                RestoreSharedMaterial(renderer, state);
                state.Route = EmissiveRoute.Unavailable;
                state.UnavailableReason = swapError;
                return;
            }

            state.Route = EmissiveRoute.ShaderSwap;
            state.RouteResolved = true;
        }

        /// <summary>
        /// True for the shader family the game itself uses for Scout tendrils. Both the shader asset
        /// name and the tendril family tokens are checked, so a renamed but still native material is
        /// protected as well.
        /// </summary>
        internal static bool IsNativeTendrilShader(string? shaderName)
        {
            if (string.IsNullOrEmpty(shaderName))
            {
                return false;
            }

            for (int i = 0; i < NativeTendrilShaderTokens.Length; i++)
            {
                if (shaderName!.IndexOf(NativeTendrilShaderTokens[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// True when the renderer's current shared material uses the native Scout tendril shader family.
        /// Reading <c>sharedMaterial</c> never instances a material, so this stays allocation-free.
        /// </summary>
        internal bool IsNativeTendrilRenderer(object? renderer)
        {
            if (renderer == null)
            {
                return false;
            }

            object? material = ReflectionAccess.GetValue(
                ReflectionAccess.FindMember(renderer.GetType(), "sharedMaterial"),
                renderer);
            if (material == null)
            {
                return false;
            }

            return IsNativeTendrilShader(ReadShaderName(material));
        }

        /// <summary>
        /// Resolves the first candidate shader that really exposes an emission property, verified on a
        /// temporary material so the renderer is never touched. Candidates that resolve but declare no
        /// emission property are reported as "no emissive shader resolved".
        /// </summary>
        private bool TryProbeCandidateShader(
            object sharedMaterial,
            string originalShaderName,
            EmissiveOptions options,
            out object? shader,
            out string shaderName,
            out string error)
        {
            shader = null;
            shaderName = string.Empty;
            error = string.Empty;

            var candidates = new List<string>(4);
            if (!string.IsNullOrWhiteSpace(options.ShaderName))
            {
                candidates.Add(options.ShaderName.Trim());
            }
            else
            {
                candidates.AddRange(EmissiveOptions.CandidateShaders);
            }

            bool anyResolved = false;
            Type materialType = sharedMaterial.GetType();

            for (int i = 0; i < candidates.Count; i++)
            {
                object? candidate = _catalog.FindShader(candidates[i]);
                if (candidate == null)
                {
                    continue;
                }

                anyResolved = true;

                object? probeMaterial = null;
                try
                {
                    probeMaterial = Activator.CreateInstance(materialType, new[] { candidate });
                }
                catch
                {
                    probeMaterial = null;
                }

                if (probeMaterial == null)
                {
                    continue;
                }

                string property = FindEmissionProperty(probeMaterial);
                DestroyTemporary(probeMaterial);

                if (property.Length == 0)
                {
                    continue;
                }

                shader = candidate;
                shaderName = candidates[i];
                return true;
            }

            error = anyResolved
                ? string.Format(
                    CultureInfo.InvariantCulture,
                    "shader '{0}' exposes no emissive property (probed on a temporary material); the renderer material and the shared material were left untouched.",
                    string.Join(", ", candidates))
                : string.Format(
                    CultureInfo.InvariantCulture,
                    "no emissive shader resolved (tried {0}); shader '{1}' has no emission channel, so no bloom halo can be produced.",
                    string.Join(", ", candidates),
                    originalShaderName);
            return false;
        }

        private bool TrySwapShader(
            object instanceMaterial,
            string originalShaderName,
            object? chosenShader,
            string chosenName,
            RendererState state,
            out string error)
        {
            error = string.Empty;

            if (chosenShader == null)
            {
                error = string.Format(
                    CultureInfo.InvariantCulture,
                    "no emissive shader resolved; shader '{0}' has no emission channel, so no bloom halo can be produced.",
                    originalShaderName);
                return false;
            }

            Type materialType = instanceMaterial.GetType();
            if (!s_shaderMemberCache.TryGetValue(materialType, out MemberInfo? shaderMember))
            {
                shaderMember = ReflectionAccess.FindMember(materialType, "shader");
                s_shaderMemberCache[materialType] = shaderMember;
            }

            if (shaderMember == null)
            {
                error = "Material.shader is not writable; emissive shader swap is unavailable.";
                return false;
            }

            object? previousShader = ReflectionAccess.GetValue(shaderMember, instanceMaterial);
            if (!ReflectionAccess.TrySetValue(shaderMember, instanceMaterial, chosenShader))
            {
                error = "Assigning Material.shader failed; emissive shader swap is unavailable.";
                return false;
            }

            string property = FindEmissionProperty(instanceMaterial);
            if (property.Length == 0)
            {
                // Cannot happen after the probe passed, but never leave a swapped shader behind.
                ReflectionAccess.TrySetValue(shaderMember, instanceMaterial, previousShader);
                error = string.Format(
                    CultureInfo.InvariantCulture,
                    "shader '{0}' resolved but exposes no emissive property on the instance material; swap rolled back.",
                    chosenName);
                return false;
            }

            state.OriginalShader = previousShader;
            state.SwappedMaterial = instanceMaterial;
            state.Swapped = true;
            state.PropertyName = property;
            state.ShaderName = chosenName;
            state.HasWritten = false;
            _swapCount++;
            return true;
        }

        /// <summary>
        /// Puts the exact shared material reference back on the renderer, undoing the private clone that
        /// reading <c>renderer.material</c> created. Safe to call when nothing was instanced, and safe to
        /// call twice (the flags are cleared on the first successful write-back). The orphaned clone is
        /// simply unreferenced; it is bounded by <see cref="EmissiveOptions.MaxMaterialSwaps"/> and is
        /// reclaimed by Unity's unused-asset cleanup.
        /// </summary>
        private static void RestoreSharedMaterial(object? renderer, RendererState state)
        {
            if (renderer == null || !state.InstancedMaterial || state.OriginalSharedMaterial == null)
            {
                return;
            }

            MemberInfo? sharedMember = ReflectionAccess.FindMember(renderer.GetType(), "sharedMaterial");
            if (sharedMember == null)
            {
                state.InstancedMaterial = false;
                state.OriginalSharedMaterial = null;
                state.InstancedMaterialRef = null;
                return;
            }

            object? current = ReflectionAccess.GetValue(sharedMember, renderer);
            object? ours = state.InstancedMaterialRef;

            // Only undo our own instance. If another mod (or the game) assigned a different material
            // while this binding was active, writing the old reference back would destroy their change,
            // so the binding is dropped without touching the renderer.
            if (ours != null && !ReferenceEquals(current, ours))
            {
                state.InstancedMaterial = false;
                state.OriginalSharedMaterial = null;
                state.InstancedMaterialRef = null;
                state.OverwrittenElsewhere = true;
                return;
            }

            ReflectionAccess.TrySetValue(sharedMember, renderer, state.OriginalSharedMaterial);
            state.InstancedMaterial = false;
            state.OriginalSharedMaterial = null;
            state.InstancedMaterialRef = null;
        }

        private bool WriteSwap(
            RendererState state,
            Type colorType,
            ColorSample color,
            EmissiveOptions options,
            out string error)
        {
            error = string.Empty;

            if (state.SwappedMaterial == null)
            {
                error = "emissive material handle was lost; glow disabled for this renderer.";
                return false;
            }

            if (state.HasWritten && color.NearlyEquals(state.LastColor, options.WriteEpsilon))
            {
                return true;
            }

            object? unityColor = CreateUnityColor(colorType, color);
            if (unityColor == null)
            {
                return false;
            }

            SetColorBestEffort(state.SwappedMaterial, state.PropertyName, colorType, unityColor);
            for (int i = 0; i < s_baseColorPropertyNames.Length; i++)
            {
                SetColorBestEffort(state.SwappedMaterial, s_baseColorPropertyNames[i], colorType, unityColor);
            }

            EnableKeyword(state.SwappedMaterial, "_EMISSION");

            state.LastColor = color;
            state.HasWritten = true;
            return true;
        }

        private bool WritePropertyBlock(
            object renderer,
            object material,
            Type colorType,
            ColorSample color,
            RendererState state,
            EmissiveOptions options,
            out string error)
        {
            error = string.Empty;

            if (!EnsurePropertyBlock(renderer, colorType, state, out error))
            {
                return false;
            }

            if (state.HasWritten && color.NearlyEquals(state.LastColor, options.WriteEpsilon))
            {
                return true;
            }

            object? unityColor = CreateUnityColor(colorType, color);
            if (unityColor == null)
            {
                return false;
            }

            _arg1[0] = state.PropertyName;
            _arg1[1] = unityColor;
            state.SetColor!.Invoke(state.WorkingBlock, _arg1);

            state.SetBlock!.Invoke(renderer, new[] { state.WorkingBlock });

            state.LastColor = color;
            state.HasWritten = true;
            return true;
        }

        private bool EnsurePropertyBlock(object renderer, Type colorType, RendererState state, out string error)
        {
            error = string.Empty;

            if (state.WorkingBlock != null && state.SetColor != null && state.SetBlock != null && state.GetBlock != null)
            {
                return true;
            }

            Type? blockType = ReflectionAccess.FindLoadedType("UnityEngine.MaterialPropertyBlock");
            if (blockType == null)
            {
                error = "UnityEngine.MaterialPropertyBlock type is unavailable.";
                return false;
            }

            MethodInfo? getBlock = FindPropertyBlockMethod(renderer.GetType(), "GetPropertyBlock", blockType);
            MethodInfo? setBlock = FindPropertyBlockMethod(renderer.GetType(), "SetPropertyBlock", blockType);
            MethodInfo? setColor = blockType.GetMethod("SetColor", new[] { typeof(string), colorType });

            if (getBlock == null || setBlock == null || setColor == null)
            {
                error = "Renderer emissive property-block API is unavailable.";
                return false;
            }

            if (state.BlockCopyUnsupported)
            {
                error = BlockCopyUnsupportedMessage;
                return false;
            }

            var originalBlock = Activator.CreateInstance(blockType);
            if (originalBlock == null)
            {
                error = "MaterialPropertyBlock construction failed.";
                return false;
            }

            // Capture the game's own per-renderer block values before anything is written.
            getBlock.Invoke(renderer, new[] { originalBlock });

            var workingBlock = Activator.CreateInstance(blockType);
            if (workingBlock == null)
            {
                error = "MaterialPropertyBlock construction failed.";
                return false;
            }

            if (!TryPrepareWorkingBlock(originalBlock, workingBlock, blockType))
            {
                // Recorded once per renderer: the next Apply returns before allocating anything.
                state.BlockCopyUnsupported = true;
                error = BlockCopyUnsupportedMessage;
                return false;
            }

            state.OriginalBlock = originalBlock;
            state.WorkingBlock = workingBlock;
            state.GetBlock = getBlock;
            state.SetBlock = setBlock;
            state.SetColor = setColor;
            state.HasWritten = false;
            return true;
        }

        /// <summary>
        /// Message used whenever the game's property block cannot be reproduced faithfully.
        /// </summary>
        internal const string BlockCopyUnsupportedMessage =
            "renderer carries a non-empty MaterialPropertyBlock and this Unity build exposes no whole-block copy, "
            + "so the emissive write was refused instead of shadowing the game's per-renderer values";

        /// <summary>
        /// Makes <paramref name="destination"/> a faithful copy of <paramref name="source"/>.
        ///
        /// <c>UnityEngine.MaterialPropertyBlock</c> cannot be enumerated: the public API has per-property
        /// setters, <c>isEmpty</c> (Unity 2018.1+) and - on some versions - SH/probe array copies, but no
        /// generic clone. Therefore:
        ///   * an empty source has nothing to lose, so the fresh (also empty) block is already correct;
        ///   * a non-empty source is copied only when the runtime exposes a whole-block copy method;
        ///   * anything else returns false, and the caller refuses to write rather than silently dropping
        ///     the game's <c>_AntennaLength</c>/<c>_PosNoise</c> values.
        /// </summary>
        private static bool TryPrepareWorkingBlock(object source, object destination, Type blockType)
        {
            bool? empty = ReadBlockIsEmpty(source, blockType);
            if (empty == true)
            {
                return true;
            }

            MethodInfo? copy = FindWholeBlockCopy(blockType);
            if (copy == null)
            {
                return false;
            }

            try
            {
                copy.Invoke(destination, new[] { source });
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Reads <c>MaterialPropertyBlock.isEmpty</c>. Null means this Unity build does not expose it, in
        /// which case the caller must assume the block may carry values.
        /// </summary>
        private static bool? ReadBlockIsEmpty(object block, Type blockType)
        {
            PropertyInfo? isEmpty;
            try
            {
                isEmpty = blockType.GetProperty("isEmpty", BindingFlags.Instance | BindingFlags.Public);
            }
            catch
            {
                return null;
            }

            if (isEmpty == null || isEmpty.PropertyType != typeof(bool) || isEmpty.GetMethod == null)
            {
                return null;
            }

            try
            {
                object? value = isEmpty.GetValue(block);
                return value is bool flag ? flag : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// A whole-block copy method, if this runtime has one. Unity 2019.4 does not; the lookup is kept
        /// so a newer runtime that adds one is used automatically instead of being refused.
        /// </summary>
        private static MethodInfo? FindWholeBlockCopy(Type blockType)
        {
            string[] names = { "CopyFrom", "Copy" };
            for (int i = 0; i < names.Length; i++)
            {
                MethodInfo? copy = FindSingleBlockMethod(blockType, names[i], blockType);
                if (copy != null)
                {
                    return copy;
                }
            }

            return null;
        }

        /// <summary>
        /// Releases the temporary probe material through <c>UnityEngine.Object.Destroy(Object)</c>.
        /// The one-parameter overload is resolved explicitly (the two-parameter delay overload is not
        /// used); when it cannot be resolved the probe simply stays unreferenced.
        /// </summary>
        private static void DestroyTemporary(object? material)
        {
            if (material == null)
            {
                return;
            }

            try
            {
                Type materialType = material.GetType();
                if (!s_destroyMethodCache.TryGetValue(materialType, out MethodInfo? destroy))
                {
                    destroy = ResolveDestroy(materialType);
                    s_destroyMethodCache[materialType] = destroy;
                }

                destroy?.Invoke(null, new[] { material });
            }
            catch
            {
                // Optional: nothing else depends on the probe being collected immediately.
            }
        }

        private static MethodInfo? ResolveDestroy(Type materialType)
        {
            Type? objectType = ReflectionAccess.FindLoadedType("UnityEngine.Object");
            if (objectType == null)
            {
                return null;
            }

            MethodInfo[] methods;
            try
            {
                methods = objectType.GetMethods(BindingFlags.Static | BindingFlags.Public);
            }
            catch
            {
                return null;
            }

            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo method = methods[i];
                if (!string.Equals(method.Name, "Destroy", StringComparison.Ordinal))
                {
                    continue;
                }

                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length != 1)
                {
                    continue;
                }

                if (!parameters[0].ParameterType.IsAssignableFrom(materialType))
                {
                    continue;
                }

                return method;
            }

            return null;
        }

        private static MethodInfo? FindSingleBlockMethod(Type type, string name, Type parameterType)
        {
            MethodInfo[] methods;
            try
            {
                methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Public);
            }
            catch
            {
                return null;
            }

            for (int i = 0; i < methods.Length; i++)
            {
                if (!string.Equals(methods[i].Name, name, StringComparison.Ordinal))
                {
                    continue;
                }

                ParameterInfo[] parameters = methods[i].GetParameters();
                if (parameters.Length == 1 && parameterType.IsAssignableFrom(parameters[0].ParameterType))
                {
                    return methods[i];
                }
            }

            return null;
        }

        /// <summary>
        /// Restores whatever this binding changed: the shader that was swapped in, the property block
        /// that was overridden, and the shared-material reference that an instance clone replaced.
        /// </summary>
        internal void Restore(object? renderer, RendererState state)
        {
            if (state.Swapped && state.SwappedMaterial != null)
            {
                try
                {
                    Type materialType = state.SwappedMaterial.GetType();
                    if (s_shaderMemberCache.TryGetValue(materialType, out MemberInfo? shaderMember) && shaderMember != null)
                    {
                        ReflectionAccess.TrySetValue(shaderMember, state.SwappedMaterial, state.OriginalShader);
                    }
                }
                catch
                {
                    // Best effort, same contract as the original restore paths.
                }

                state.Swapped = false;
                state.SwappedMaterial = null;
                state.OriginalShader = null;
                state.HasWritten = false;
            }

            if (state.SetBlock != null && state.OriginalBlock != null && renderer != null)
            {
                try
                {
                    state.SetBlock.Invoke(renderer, new[] { state.OriginalBlock });
                }
                catch
                {
                    // Best effort.
                }
            }

            // Undo the private material clone that reading renderer.material created, so the renderer
            // points at the game's shared material again instead of a frozen snapshot of it.
            RestoreSharedMaterial(renderer, state);
        }

        internal string FindEmissionProperty(object material)
        {
            MethodInfo? hasProperty = ResolveHasProperty(material.GetType());
            if (hasProperty is null)
            {
                return string.Empty;
            }

            MethodInfo method = hasProperty;

            for (int i = 0; i < EmissionPropertyNames.Length; i++)
            {
                try
                {
                    object? result = method.Invoke(material, new object?[] { EmissionPropertyNames[i] });

                    if (result is bool present && present)
                    {
                        return EmissionPropertyNames[i];
                    }
                }
                catch
                {
                    return string.Empty;
                }
            }

            return string.Empty;
        }

        internal string? ReadShaderName(object material)
        {
            object? shader = ReflectionAccess.GetValue(
                ReflectionAccess.FindMember(material.GetType(), "shader"),
                material);

            return _catalog.DescribeShader(shader);
        }

        private static void SetColorBestEffort(object material, string propertyName, Type colorType, object unityColor)
        {
            try
            {
                MethodInfo? probe = ResolveHasProperty(material.GetType());
                if (probe != null)
                {
                    object? present = probe.Invoke(material, new object?[] { propertyName });
                    if (present is not bool has || !has)
                    {
                        return;
                    }
                }

                MethodInfo? setter = ResolveSetColor(material.GetType(), colorType);
                if (setter == null)
                {
                    return;
                }

                setter.Invoke(material, new[] { propertyName, unityColor });
            }
            catch
            {
                // Property is optional; ignore.
            }
        }

        private static MethodInfo? ResolveHasProperty(Type materialType)
        {
            if (s_hasPropertyCache.TryGetValue(materialType, out MethodInfo? cached))
            {
                return cached;
            }

            MethodInfo? method = ReflectionAccess.FindMethod(materialType, "HasProperty", 1);
            if (method != null)
            {
                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length != 1 || parameters[0].ParameterType != typeof(string))
                {
                    method = null;
                }
            }

            s_hasPropertyCache[materialType] = method;
            return method;
        }

        private static MethodInfo? ResolveSetColor(Type materialType, Type colorType)
        {
            string key = string.Concat(materialType.FullName ?? materialType.Name, "|", colorType.FullName ?? colorType.Name);
            if (s_setColorCache.TryGetValue(key, out MethodInfo? cached))
            {
                return cached;
            }

            MethodInfo? method = ReflectionAccess.FindMethod(materialType, "SetColor", 2, colorType);
            s_setColorCache[key] = method;
            return method;
        }

        private static void EnableKeyword(object material, string keyword)
        {
            try
            {
                Type materialType = material.GetType();
                if (!s_enableKeywordCache.TryGetValue(materialType, out MethodInfo? method))
                {
                    method = ReflectionAccess.FindMethod(materialType, "EnableKeyword", 1);
                    s_enableKeywordCache[materialType] = method;
                }

                if (method != null)
                {
                    method.Invoke(material, new object[] { keyword });
                }
            }
            catch
            {
                // Keyword is optional (HDRP does not use _EMISSION).
            }
        }

        internal static object? CreateUnityColor(Type colorType, ColorSample color)
        {
            try
            {
                return Activator.CreateInstance(colorType, new object?[] { color.R, color.G, color.B, color.A });
            }
            catch
            {
                try
                {
                    object? instance = Activator.CreateInstance(colorType);
                    if (instance == null)
                    {
                        return null;
                    }

                    SetFloatMember(instance, "r", color.R);
                    SetFloatMember(instance, "g", color.G);
                    SetFloatMember(instance, "b", color.B);
                    SetFloatMember(instance, "a", color.A);
                    return instance;
                }
                catch
                {
                    return null;
                }
            }
        }

        private static void SetFloatMember(object instance, string name, float value)
        {
            MemberInfo? member = ReflectionAccess.FindMember(instance.GetType(), name);
            if (member is FieldInfo field)
            {
                field.SetValue(instance, value);
                return;
            }

            if (member is PropertyInfo property && property.SetMethod != null)
            {
                property.SetValue(instance, value);
            }
        }

        private static MethodInfo? FindPropertyBlockMethod(Type rendererType, string methodName, Type blockType)
        {
            for (Type? current = rendererType; current != null; current = current.BaseType)
            {
                MethodInfo[] methods;
                try
                {
                    methods = current.GetMethods(BindingFlags.Instance | BindingFlags.Public);
                }
                catch
                {
                    continue;
                }

                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo candidate = methods[i];
                    if (!string.Equals(candidate.Name, methodName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    ParameterInfo[] parameters = candidate.GetParameters();
                    if (parameters.Length == 1 && blockType.IsAssignableFrom(parameters[0].ParameterType))
                    {
                        return candidate;
                    }
                }
            }

            return null;
        }
    }

    /// <summary>
    /// One-shot, bounded shader diagnostics. The 0.1.0 build silently skipped glow when the
    /// material had no emission property, which made the failure invisible in the log. This
    /// records (once per distinct signature) the material shader name and, when the Unity build
    /// exposes it, the material property list.
    /// </summary>
    internal sealed class ShaderDiagnostics
    {
        private readonly HashSet<string> _reported = new(StringComparer.Ordinal);

        internal int ReportedCount => _reported.Count;

        internal static bool TryDescribe(object? material, out string description)
        {
            description = string.Empty;
            if (material == null)
            {
                return false;
            }

            try
            {
                object? shader = ReflectionAccess.GetValue(
                    ReflectionAccess.FindMember(material.GetType(), "shader"),
                    material);

                string shaderName = "?";
                if (shader != null)
                {
                    object? name = ReflectionAccess.GetValue(
                        ReflectionAccess.FindMember(shader.GetType(), "name"),
                        shader);
                    shaderName = name as string ?? shader.ToString() ?? "?";
                }

                description = string.Concat("diag: tendril material shader='", shaderName, "' ", DescribeProperties(material, shader));
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string DescribeProperties(object material, object? shader)
        {
            object? target = material;
            MethodInfo? countMethod = ReflectionAccess.FindMethod(material.GetType(), "GetPropertyCount", 0);
            MethodInfo? nameMethod = ReflectionAccess.FindMethod(material.GetType(), "GetPropertyName", 1);

            if (countMethod == null || nameMethod == null)
            {
                target = shader;
                countMethod = shader == null ? null : ReflectionAccess.FindMethod(shader.GetType(), "GetPropertyCount", 0);
                nameMethod = shader == null ? null : ReflectionAccess.FindMethod(shader.GetType(), "GetPropertyName", 1);
            }

            if (countMethod == null || nameMethod == null || target == null)
            {
                return "props=<not exposed by this Unity build>";
            }

            try
            {
                object? countResult = countMethod.GetParameters().Length == 0
                    ? countMethod.Invoke(target, null)
                    : null;

                if (countResult is not int count || count <= 0 || count > 256)
                {
                    return "props=<not exposed by this Unity build>";
                }

                var names = new List<string>(count);
                for (int i = 0; i < count; i++)
                {
                    object? propertyName = nameMethod.Invoke(target, new object[] { i });
                    if (propertyName is string text && text.Length > 0)
                    {
                        names.Add(text);
                    }
                }

                return names.Count == 0
                    ? "props=[]"
                    : string.Concat("props=[", string.Join(", ", names), "]");
            }
            catch
            {
                return "props=<read failed>";
            }
        }

        /// <summary>Returns true the first time a given key is recorded.</summary>
        internal bool TryReport(string key, out string line, object? material)
        {
            line = string.Empty;
            if (!TryDescribe(material, out line))
            {
                return false;
            }

            line = string.Concat(line, " (", key, ")");
            return _reported.Add(key);
        }

        internal bool AlreadyReported(string key) => _reported.Contains(key);
    }
}
