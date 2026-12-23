using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace CyberpunkScoutTendrils.Runtime
{
    /// <summary>
    /// One short-lived spark that the motes are drawn with. Plain floats on purpose: the geometry and the
    /// budget bookkeeping are testable without a Unity runtime, exactly like <see cref="FxPlacement"/>.
    /// </summary>
    internal readonly struct MoteSpark
    {
        internal MoteSpark(
            float x, float y, float z,
            float vx, float vy, float vz,
            float size, float lifetime,
            float r, float g, float b, float a)
        {
            X = x;
            Y = y;
            Z = z;
            VX = vx;
            VY = vy;
            VZ = vz;
            Size = size;
            Lifetime = lifetime;
            R = r;
            G = g;
            B = b;
            A = a;
        }

        internal float X { get; }

        internal float Y { get; }

        internal float Z { get; }

        internal float VX { get; }

        internal float VY { get; }

        internal float VZ { get; }

        internal float Size { get; }

        internal float Lifetime { get; }

        internal float R { get; }

        internal float G { get; }

        internal float B { get; }

        internal float A { get; }

        /// <summary>False for NaN/Infinity: such a spark must never reach the engine.</summary>
        internal bool IsFinite =>
            float.IsFinite(X) && float.IsFinite(Y) && float.IsFinite(Z)
            && float.IsFinite(VX) && float.IsFinite(VY) && float.IsFinite(VZ)
            && float.IsFinite(Size) && float.IsFinite(Lifetime)
            && float.IsFinite(R) && float.IsFinite(G) && float.IsFinite(B) && float.IsFinite(A);
    }

    /// <summary>Why a mote emitter could (not) be produced. Each verdict has its own diagnostic text.</summary>
    internal enum MoteStatus
    {
        Ready = 0,

        /// <summary>The Unity types this visual needs are not loaded in this build.</summary>
        ApiUnavailable = 1,

        /// <summary>No usable material could be built (no candidate shader, no engine default material).</summary>
        MaterialUnavailable = 2,

        /// <summary>The GameObject/ParticleSystem/material chain ran but did not produce an emitter.</summary>
        EmitterCreateFailed = 3
    }

    /// <summary>
    /// Everything the cosmetic motes may ask of the engine. The surface is deliberately tiny: create one
    /// bounded emitter, push single sparks into it, clear it, destroy it, and ask whether it is still alive.
    /// There is no member that could reach an agent, a projectile, a collider or replicated state.
    /// </summary>
    internal interface IMoteEmitterBus
    {
        MoteStatus Status { get; }

        /// <summary>Bounded, type-level reason for the last verdict; empty when there is nothing to add.</summary>
        string StatusDetail { get; }
        /// <summary>Short description of the visual that was actually built (shader / material / texture).</summary>
        string VisualDetail { get; }

        /// <summary>
        /// True when the visual was built from a material whose transparency and per-particle colour could not be
        /// proven (the engine-default opaque material is the only remaining option). The diagnostic line then says
        /// so instead of presenting an unknown material as a normal glow mote.
        /// </summary>
        bool Degraded { get; }

        /// <summary>
        /// Creates the single emitter a Scout draws its sparks with. No geometry is passed: the emitter is pinned at
        /// the world origin with an identity transform, which makes the engine's default local simulation space
        /// numerically identical to world space (see <see cref="UnityMoteEmitterBus"/>).
        /// </summary>
        object? CreateEmitter();

        /// <summary>Whether the emitter still exists (a level change destroys every scene object).</summary>
        bool IsAlive(object emitter);

        /// <summary>Emits exactly one spark. False when the emitter is unusable or the call failed.</summary>
        bool Emit(object emitter, in MoteSpark spark);

        /// <summary>Removes every particle of the emitter (disable / scout gone).</summary>
        bool Clear(object emitter);

        /// <summary>Destroys the emitter and its material. Idempotent: a second call does nothing.</summary>
        bool Destroy(object emitter);

        /// <summary>
        /// Engine-side state of a live emitter for the bounded visibility probe: whether the system plays, whether its
        /// renderer is enabled and considered visible, and where its bounds are. Read-only; a build that exposes none of
        /// those members reports "?" per field instead of failing.
        /// </summary>
        string DescribeRuntimeState(object emitter);
    }

    /// <summary>
    /// Axis/phase geometry of the tendril motes. Pure float math, no Unity types: the position is a point on
    /// the tendril's own <c>source -> current</c> axis, offset by a bounded radius with a per-mote phase.
    /// Everything here is deterministic for identical inputs and never produces NaN.
    /// </summary>
    internal static class MoteGeometry
    {
        /// <summary><c>Enemies.ScoutAntenna.eTendrilState.MovingOut</c>: the tendril is extending right now.</summary>
        internal const int MovingOutState = 0;

        /// <summary>Below this the axis is treated as degenerate (a zero-length tendril has no meaningful axis).</summary>
        internal const float MinAxisLength = 1e-4f;

        /// <summary>Ceiling for the orbit radius relative to the tendril length, so motes never sit inside the head.</summary>
        internal const double RadiusLengthFraction = 0.25;

        /// <summary>
        /// Reads the tendril's own axis: from <c>Source</c> (the antenna root) to the live tip (<c>Current</c>,
        /// falling back to <c>Target</c> when the tip is unreadable). Returns false for a degenerate or
        /// non-finite axis, in which case no mote may be placed.
        /// </summary>
        internal static bool TryAxis(in TendrilPose pose, out Vec3Sample origin, out Vec3Sample axis, out float length)
        {
            origin = default;
            axis = default;
            length = 0f;

            if (!pose.Source.IsFinite)
            {
                return false;
            }

            Vec3Sample tip = pose.Current.IsFinite ? pose.Current : pose.Target;
            if (!tip.IsFinite)
            {
                return false;
            }

            double distance = pose.Source.DistanceTo(tip);
            if (!(distance > MinAxisLength) || double.IsNaN(distance) || double.IsInfinity(distance))
            {
                return false;
            }

            if (!pose.Source.TryDirectionTo(tip, out axis) || !axis.IsFinite)
            {
                return false;
            }

            origin = pose.Source;
            length = (float)distance;
            return float.IsFinite(length);
        }

        /// <summary>
        /// Stable orthonormal basis perpendicular to <paramref name="axis"/>. The world up axis is used first and
        /// swapped for world right when the tendril points along it, so the basis never degenerates into zero.
        /// </summary>
        internal static bool TryBasis(in Vec3Sample axis, out Vec3Sample normal, out Vec3Sample binormal)
        {
            normal = default;
            binormal = default;

            double ax = axis.X;
            double ay = axis.Y;
            double az = axis.Z;
            if (!axis.IsFinite)
            {
                return false;
            }

            double upX = 0.0, upY = 1.0, upZ = 0.0;
            double dot = ay;
            if (Math.Abs(dot) > 0.9)
            {
                upX = 1.0;
                upY = 0.0;
                upZ = 0.0;
            }

            double nx = (ay * upZ) - (az * upY);
            double ny = (az * upX) - (ax * upZ);
            double nz = (ax * upY) - (ay * upX);
            double nLength = Math.Sqrt((nx * nx) + (ny * ny) + (nz * nz));
            if (!(nLength > 1e-6) || double.IsNaN(nLength) || double.IsInfinity(nLength))
            {
                return false;
            }

            nx /= nLength;
            ny /= nLength;
            nz /= nLength;

            double bx = (ay * nz) - (az * ny);
            double by = (az * nx) - (ax * nz);
            double bz = (ax * ny) - (ay * nx);
            double bLength = Math.Sqrt((bx * bx) + (by * by) + (bz * bz));
            if (!(bLength > 1e-6) || double.IsNaN(bLength) || double.IsInfinity(bLength))
            {
                return false;
            }

            normal = new Vec3Sample((float)nx, (float)ny, (float)nz);
            binormal = new Vec3Sample((float)(bx / bLength), (float)(by / bLength), (float)(bz / bLength));
            return normal.IsFinite && binormal.IsFinite;
        }

        /// <summary>Configured orbit radius, capped relative to the tendril length so short tendrils stay clean.</summary>
        internal static double RadiusFor(double configuredRadius, float length)
        {
            // A non-finite or negative configuration is not a radius: no orbit, never a NaN position.
            if (double.IsNaN(configuredRadius) || double.IsInfinity(configuredRadius) || configuredRadius < 0.0)
            {
                return 0.0;
            }

            double capped = length * RadiusLengthFraction;
            if (double.IsNaN(capped) || double.IsInfinity(capped) || capped < 0.0)
            {
                return 0.0;
            }

            return configuredRadius < capped ? configuredRadius : capped;
        }

        /// <summary>
        /// Position of one mote: a point <paramref name="slot"/> of the way along the tendril axis, pushed out by
        /// <paramref name="radius"/> at <paramref name="angle"/> radians. Also reports the unit radial and the
        /// unit tangential direction, so the caller can give the spark an orbital velocity.
        /// </summary>
        internal static bool TrySampleAxis(
            in TendrilPose pose,
            double slot,
            double radius,
            double angle,
            out Vec3Sample position,
            out Vec3Sample tangent)
        {
            position = default;
            tangent = default;

            if (!TryAxis(pose, out Vec3Sample origin, out Vec3Sample axis, out float length))
            {
                return false;
            }

            if (!TryBasis(axis, out Vec3Sample normal, out Vec3Sample binormal))
            {
                return false;
            }

            if (double.IsNaN(slot) || double.IsInfinity(slot))
            {
                return false;
            }

            slot = slot < 0.0 ? 0.0 : (slot > 1.0 ? 1.0 : slot);
            if (double.IsNaN(angle) || double.IsInfinity(angle) || double.IsNaN(radius) || double.IsInfinity(radius))
            {
                return false;
            }

            double cos = Math.Cos(angle);
            double sin = Math.Sin(angle);
            double along = length * slot;

            float px = (float)(origin.X + (axis.X * along) + ((normal.X * cos) + (binormal.X * sin)) * radius);
            float py = (float)(origin.Y + (axis.Y * along) + ((normal.Y * cos) + (binormal.Y * sin)) * radius);
            float pz = (float)(origin.Z + (axis.Z * along) + ((normal.Z * cos) + (binormal.Z * sin)) * radius);

            float tx = (float)(((-normal.X * sin) + (binormal.X * cos)));
            float ty = (float)(((-normal.Y * sin) + (binormal.Y * cos)));
            float tz = (float)(((-normal.Z * sin) + (binormal.Z * cos)));

            position = new Vec3Sample(px, py, pz);
            tangent = new Vec3Sample(tx, ty, tz);
            return position.IsFinite && tangent.IsFinite;
        }

        /// <summary>Deterministic phase per (tendril, slot): adjacent slots are spread around the circle.</summary>
        internal static double PhaseFor(long tendrilKey, int slot)
        {
            const double goldenAngle = 2.399963229728653;
            // Mask instead of Math.Abs: a long.MinValue identity would otherwise throw out of the game's tick.
            double jitter = ((tendrilKey & 0x7FFFFFFFFFFFFFFFL) % 628L) / 100.0;
            return (slot * goldenAngle) + jitter;
        }

        /// <summary>Axial slot of the n-th mote along the tendril; the middle of its band, never 0 or 1.</summary>
        internal static double SlotFraction(int slotIndex, int slots)
        {
            if (slots <= 1)
            {
                return 0.5;
            }

            int index = ((slotIndex % slots) + slots) % slots;
            return (index + 0.5) / slots;
        }
    }

    /// <summary>
    /// Reflection implementation of <see cref="IMoteEmitterBus"/> over the engine's own particle types.
    ///
    /// Why this shape: <c>Resources.Load("FXC_MovingTracer")</c> returns null in the shipped game (the name is
    /// a serialized GameObject, not a Resources asset), so no content prefab is used here. Instead one hidden
    /// GameObject with a <c>ParticleSystem</c> is built from the engine API and fed with single sparks through
    /// <c>ParticleSystem.Emit(Vector3 position, Vector3 velocity, float size, float lifetime, Color32 color)</c>,
    /// which carries position, velocity, size, lifetime and colour per particle.
    ///
    /// Simulation space: <c>ParticleSystem.simulationSpace</c> cannot be set in this build. Its accessors are
    /// obsolete managed forwarders to <c>MainModule.set_simulationSpace</c>, and IL2CPP's managed linker removed
    /// that member because no game code calls it, so the write throws MissingMethodException - which is why 0.1.9
    /// still reported "simulationSpace could not be set to World" and drew nothing. maxParticles, playOnAwake,
    /// enableEmission, startSpeed, startSize and startLifetime are dead the same way. None of them is needed: the
    /// system keeps its default local space, the emitter root is pinned at the world origin with an identity
    /// transform, and local coordinates are then numerically equal to world coordinates, which is exactly what
    /// <c>Emit</c> receives. Automatic emission is switched off through <c>EmissionModule.enabled</c>, which is
    /// native here, instead of through the dead <c>enableEmission</c> forwarder.
    ///
    /// Material: the shader is looked up with <c>Shader.Find</c> over a small candidate list and validated
    /// (non-null and <c>isSupported</c>); when none of them resolves, the engine's own
    /// <c>Material.GetDefaultParticleMaterial()</c>/<c>GetDefaultMaterial()</c> is cloned. If every step fails the
    /// verdict is <see cref="MoteStatus.MaterialUnavailable"/> with a reason - the plugin never reports success
    /// for a visual it could not build.
    /// </summary>
    internal sealed class UnityMoteEmitterBus : IMoteEmitterBus
    {
        internal static readonly string[] AllowedTypeNames =
        {
            "UnityEngine.GameObject",
            "UnityEngine.Transform",
            "UnityEngine.ParticleSystem",
            "UnityEngine.ParticleSystemRenderer",
            // Nested type: ParticleSystem.EmissionModule, i.e. UnityEngine.ParticleSystem+EmissionModule.
            "UnityEngine.ParticleSystem+EmissionModule",
            "UnityEngine.Material",
            "UnityEngine.Shader",
            "UnityEngine.Texture2D",
            "UnityEngine.Renderer",
            "UnityEngine.Object",
            "UnityEngine.Vector3",
            "UnityEngine.Color",
            "UnityEngine.Color32"
        };

        /// <summary>
        /// Shader search order, restricted to materials that can actually draw a transparent, per-particle coloured
        /// quad. Opaque shaders (<c>Unlit/Color</c>, <c>Hidden/Internal-Colored</c>) are deliberately absent: with
        /// them the motes render as opaque squares and the per-particle vertex colour is ignored, which is worse
        /// than no motes at all. Every candidate is additionally validated at runtime by its material render queue
        /// (must be in the transparent range); the two <c>FX*</c> names come from the game's own shader table and
        /// are tried once, never assumed.
        /// </summary>
        internal static readonly string[] ShaderCandidates =
        {
            "Particles/Standard Unlit",
            "Legacy Shaders/Particles/Additive",
            "Sprites/Default",
            "FX/ParticleAdditive",
            "FX_ParticleAdditive"
        };

        /// <summary>Unity's transparent render-queue floor; a lower queue means the material draws opaque.</summary>
        internal const int TransparentQueueFloor = 3000;

        internal const string EmitterName = "CyberpunkScoutTendrils.Motes";
        internal const string Il2CppSystemTypeName = "Il2CppSystem.Type";
        internal const string Il2CppTypeTypeName = "Il2CppInterop.Runtime.Il2CppType";
        internal const int MaxDetailLength = 140;
        internal const int TextureSize = 32;
        internal const int MaxResolveAttempts = 4;

        private const BindingFlags StaticFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private sealed class EmitterHandle
        {
            internal object? GameObject;
            internal object? ParticleSystem;
            internal object? Material;

            /// <summary>The emitter's renderer, kept only so the diagnostic probe can read its state.</summary>
            internal object? Renderer;
            internal bool Destroyed;
        }

        private readonly string[] _typeNames;
        private Type? _gameObjectType;
        private Type? _transformType;
        private Type? _particleSystemType;
        private Type? _particleSystemRendererType;
        private Type? _materialType;
        private Type? _shaderType;
        private Type? _unityObjectType;
        private Type? _vector3Type;
        private Type? _colorType;
        private Type? _color32Type;
        private Type? _texture2DType;
        private Type? _emissionModuleType;

        private ConstructorInfo? _gameObjectCtor;
        private MethodInfo? _addComponent;
        private MethodInfo? _getComponent;
        private MethodInfo? _tryCastParticleSystem;
        private MethodInfo? _tryCastParticleSystemRenderer;
        private MethodInfo? _destroy;
        private MemberInfo? _transformMember;
        private MemberInfo? _positionMember;
        private MemberInfo? _sharedMaterialMember;
        private MethodInfo? _shaderFind;
        private MemberInfo? _shaderSupported;
        private ConstructorInfo? _materialCtor;
        private ConstructorInfo? _materialCloneCtor;
        private object? _fallbackMaterial;
        private MethodInfo? _materialDefaultParticle;
        private MethodInfo? _materialDefault;
        private MemberInfo? _mainTextureMember;

        private ConstructorInfo? _textureCtor;
        private MethodInfo? _textureSetPixel;
        private MethodInfo? _textureApply;

        private MethodInfo? _emit;
        private MethodInfo? _play;
        private MethodInfo? _clear;
        private MemberInfo? _emissionMember;
        private MemberInfo? _setEmissionEnabled;
        private MemberInfo? _materialRenderQueue;
        private MemberInfo? _materialPassCountMember;

        private Type? _boundsType;
        private MemberInfo? _isPlayingMember;
        private MemberInfo? _boundsMember;
        private MemberInfo? _rendererEnabledMember;
        private MemberInfo? _rendererVisibleMember;
        private MemberInfo? _boundsCenterMember;
        private MemberInfo? _boundsSizeMember;
        private MemberInfo? _vector3XMember;
        private MemberInfo? _vector3YMember;
        private MemberInfo? _vector3ZMember;

        private object? _particleSystemTypeArgument;
        private object? _rendererTypeArgument;
        private object? _vector3Zero;

        private object? _shader;
        private object? _texture;
        private string _materialDetail = string.Empty;
        private string _resolveFailure = string.Empty;
        private bool _materialResolved;
        private bool _resolved;
        private int _resolveAttempts;

        // The radial mask is shared by every emitter's material, and every emitter owns exactly one material.
        // _liveHandles therefore decides whether the mask may still be referenced, and _textureRetireRequested
        // defers its destroy until the last holder is gone instead of dropping the only reference.
        private int _liveHandles;
        private bool _textureRetireRequested;
        private bool _degraded;

        /// <summary>
        /// The handles this bus handed out and that were not finalized yet. It is needed for the one path that cannot
        /// be seen through a single handle: a level teardown destroys the scene objects, and only a sweep over the
        /// outstanding handles can then release their plugin-owned materials and the shared mask.
        /// </summary>
        private readonly List<EmitterHandle> _handles = new();

        // Reused reflection arguments: five object slots plus the two constant float boxes. The three struct
        // wrappers (Vector3 x2, Color32) still have to be boxed per spark; reflection cannot accept anything else.
        private object?[]? _emitArguments;
        private object? _boxedSize;
        private object? _boxedLifetime;
        private float _boxedSizeValue;
        private float _boxedLifetimeValue;
        private bool _emitting;

        public UnityMoteEmitterBus()
            : this(null)
        {
        }

        /// <summary>Test seam: <paramref name="typeNames"/> is index aligned with <see cref="AllowedTypeNames"/>.</summary>
        internal UnityMoteEmitterBus(string[]? typeNames)
        {
            _typeNames = typeNames ?? AllowedTypeNames;
        }

        public MoteStatus Status { get; private set; } = MoteStatus.ApiUnavailable;

        public string StatusDetail { get; private set; } = string.Empty;

        /// <summary>
        /// What was actually built. The suffix states the two design facts of this emitter (local space pinned at the
        /// origin, module emission off) instead of inferring them from per-field state, so the log line cannot claim
        /// a configuration that was never applied.
        /// </summary>
        public string VisualDetail =>
            (_materialDetail.Length > 0 ? _materialDetail : "material=unknown")
            + " space=local(origin-pinned) emission=module-off";

        public bool Degraded => _degraded;

        /// <summary>Emitters this bus handed out and that were not finalized yet (exposed for the suite).</summary>
        internal int LiveHandleCount => _liveHandles;

        /// <summary>
        /// Handles still in the outstanding table. It must always equal <see cref="LiveHandleCount"/>; the pair exists
        /// so a test can prove that a scene teardown does not leave an untracked (or double counted) entry behind.
        /// </summary>
        internal int TrackedHandleCount => _handles.Count;

        /// <summary>Whether the shared radial mask currently exists (exposed for the suite).</summary>
        internal bool HasTexture => _texture != null;

        /// <summary>The reused reflection argument array, exposed so a test can prove it is not reallocated.</summary>
        internal object?[]? EmitArguments => _emitArguments;

        internal bool IsResolved => _resolved && _resolveAttempts > 0;

        /// <summary>
        /// Drops the resolved handles after an assembly load / unload. Handles whose scene object was already
        /// destroyed by Unity (a level teardown) are finalized first, so their plugin-owned material is released and
        /// they stop counting as users of the shared mask; handles that are still alive keep their material and the
        /// mask stays alive for them.
        /// </summary>
        internal void ResetResolution()
        {
            SweepDeadHandles();
            RetireTextureIfIdle();

            _resolved = false;
            _resolveAttempts = 0;
            _materialResolved = false;
            _shader = null;
            _fallbackMaterial = null;
            _degraded = false;
            _materialDetail = string.Empty;
            _resolveFailure = string.Empty;
            Status = MoteStatus.ApiUnavailable;
            StatusDetail = string.Empty;
        }

        /// <summary>
        /// Finalizes every outstanding handle whose scene object no longer exists. This is the path a level teardown
        /// takes: Unity destroys the GameObject, no Dispose is called on this side, so the accounting has to notice.
        /// </summary>
        internal void SweepDeadHandles()
        {
            for (int i = _handles.Count - 1; i >= 0; i--)
            {
                EmitterHandle handle = _handles[i];
                if (IsSceneObjectGone(handle))
                {
                    FinalizeDeadHandle(handle);
                }
            }
        }

        /// <summary>Whether the handle's GameObject was destroyed by the engine (or never existed).</summary>
        private static bool IsSceneObjectGone(EmitterHandle handle)
        {
            if (handle.GameObject == null)
            {
                return true;
            }

            return ReflectionAccess.TryIsDestroyed(handle.GameObject, out bool destroyed) && destroyed;
        }

        /// <summary>
        /// Idempotent finalization of a handle whose scene object is gone. It destroys only what this plugin still
        /// owns (the material it created), never calls <c>Object.Destroy</c> on the already destroyed GameObject or
        /// ParticleSystem, releases the handle's share of the live count and honours a pending mask retirement.
        /// </summary>
        private void FinalizeDeadHandle(EmitterHandle handle)
        {
            if (handle.Destroyed)
            {
                return;
            }

            handle.Destroyed = true;

            // The material is a plugin-owned object, not part of the scene graph: nobody else will destroy it.
            DestroyObject(handle.Material);

            // Drop the wrappers over native objects that are already gone; they must not be touched again.
            handle.Material = null;
            handle.ParticleSystem = null;
            handle.Renderer = null;
            handle.GameObject = null;
            _handles.Remove(handle);
            ReleaseHandleSlot();
        }

        /// <summary>Drops one handle from the live count and retires the mask if that was the last user.</summary>
        private void ReleaseHandleSlot()
        {
            if (_liveHandles > 0)
            {
                _liveHandles--;
            }

            if (_liveHandles == 0 && _textureRetireRequested)
            {
                RetireTextureIfIdle();
            }
        }

        /// <summary>Destroys the shared mask now, or defers it while at least one emitter still uses it.</summary>
        private void RetireTextureIfIdle()
        {
            if (_texture == null)
            {
                return;
            }

            if (_liveHandles > 0)
            {
                _textureRetireRequested = true;
                return;
            }

            DestroyObject(_texture);
            _texture = null;
            _textureRetireRequested = false;
        }

        /// <summary>
        /// Builds one emitter and returns its handle. The GameObject it lives on keeps the identity transform at the
        /// world origin for its whole life; see the class comment for why that is a correctness requirement and not
        /// an incidental default.
        /// </summary>
        public object? CreateEmitter()
        {
            Status = MoteStatus.ApiUnavailable;
            StatusDetail = string.Empty;

            if (!Resolve())
            {
                Status = MoteStatus.ApiUnavailable;
                StatusDetail = _resolveFailure;
                return null;
            }

            object? material = EnsureMaterial();
            if (material == null)
            {
                Status = MoteStatus.MaterialUnavailable;
                return null;
            }

            object? gameObject = null;
            bool materialTransferredToHandle = false;
            try
            {
                gameObject = _gameObjectCtor!.Invoke(new object?[] { EmitterName });
                if (gameObject == null)
                {
                    return Fail(MoteStatus.EmitterCreateFailed, "new GameObject(name) returned null");
                }

                // One transform write per emitter, and it is always zero: with the engine's default local simulation
                // space, an identity transform at the origin is exactly what makes Emit's coordinates world
                // coordinates. Writing it explicitly instead of trusting the constructor default is the invariant.
                object? transform = ReflectionAccess.GetValue(_transformMember, gameObject);
                if (transform == null
                    || !ReflectionAccess.TrySetValue(_positionMember, transform, _vector3Zero))
                {
                    return Fail(
                        MoteStatus.EmitterCreateFailed,
                        "the emitter root could not be pinned to the world origin, so world coordinates would be "
                        + "reinterpreted as local ones");
                }

                object? componentWrapper = _addComponent!.Invoke(gameObject, new[] { _particleSystemTypeArgument });
                object? particleSystem = TryCastComponent(componentWrapper, _tryCastParticleSystem);
                if (particleSystem == null)
                {
                    return Fail(
                        MoteStatus.EmitterCreateFailed,
                        componentWrapper == null
                            ? "GameObject.AddComponent(ParticleSystem) returned null"
                            : "GameObject.AddComponent(ParticleSystem) TryCast<ParticleSystem>() failed");
                }

                if (!TryConfigure(particleSystem, out string configureFailure))
                {
                    return Fail(MoteStatus.EmitterCreateFailed, configureFailure);
                }

                object? rendererWrapper = _getComponent!.Invoke(gameObject, new[] { _rendererTypeArgument });
                object? renderer = TryCastComponent(rendererWrapper, _tryCastParticleSystemRenderer);
                if (renderer == null || !ReflectionAccess.TrySetValue(_sharedMaterialMember, renderer, material))
                {
                    string reason = rendererWrapper == null
                        ? "the particle system has no ParticleSystemRenderer"
                        : (renderer == null
                            ? "GameObject.GetComponent(ParticleSystemRenderer) TryCast<ParticleSystemRenderer>() failed"
                            : "writing Renderer.sharedMaterial failed");
                    return Fail(MoteStatus.EmitterCreateFailed, reason);
                }

                _play!.Invoke(particleSystem, null);

                Status = MoteStatus.Ready;
                var handle = new EmitterHandle
                {
                    GameObject = gameObject,
                    ParticleSystem = particleSystem,
                    Material = material,
                    Renderer = renderer
                };

                _handles.Add(handle);
                _liveHandles++;
                materialTransferredToHandle = true;
                return handle;
            }
            catch (Exception ex)
            {
                return Fail(MoteStatus.EmitterCreateFailed, Describe(ex));
            }
            finally
            {
                if (!materialTransferredToHandle)
                {
                    // Until a tracked handle takes ownership, this method owns both resources on every exit path.
                    DestroyObject(gameObject);
                    DestroyObject(material);
                }
            }

        }
        /// <summary>
        /// Whether the emitter still exists. A scene teardown destroys the GameObject without telling this bus, so the
        /// handle is finalized here (once, idempotently): its plugin-owned material is destroyed, it stops counting as
        /// a user of the shared mask, and the already-dead native objects are never touched again.
        /// </summary>
        public bool IsAlive(object emitter)
        {
            if (emitter is not EmitterHandle handle || handle.Destroyed)
            {
                return false;
            }

            if (IsSceneObjectGone(handle))
            {
                FinalizeDeadHandle(handle);
                return false;
            }

            return true;
        }

        public bool Emit(object emitter, in MoteSpark spark)
        {
            if (emitter is not EmitterHandle handle || handle.Destroyed || handle.ParticleSystem == null)
            {
                return false;
            }

            if (IsSceneObjectGone(handle))
            {
                // The level took the emitter away: finalize the accounting instead of calling into a dead object.
                FinalizeDeadHandle(handle);
                return false;
            }

            if (!spark.IsFinite)
            {
                return false;
            }

            if (_emitting)
            {
                // A nested call would alias the cached argument array. The engine never re-enters this method, so
                // this only guards against a pathological callback chain.
                return false;
            }

            object? position = CreateVector3(spark.X, spark.Y, spark.Z);
            object? velocity = CreateVector3(spark.VX, spark.VY, spark.VZ);
            object? color = CreateColor32(spark.R, spark.G, spark.B, spark.A);
            if (position == null || velocity == null || color == null)
            {
                return false;
            }

            object?[] arguments = _emitArguments ??= new object?[5];
            arguments[0] = position;
            arguments[1] = velocity;
            arguments[2] = BoxedSize(spark.Size);
            arguments[3] = BoxedLifetime(spark.Lifetime);
            arguments[4] = color;

            _emitting = true;
            try
            {
                _emit!.Invoke(handle.ParticleSystem, arguments);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                _emitting = false;

                // Do not keep engine wrappers reachable between sparks.
                arguments[0] = null;
                arguments[1] = null;
                arguments[4] = null;
            }
        }

        /// <summary>
        /// Size and lifetime are constant for a whole configuration, so their boxes are created once. The two
        /// Vector3 wrappers and the Color32 wrapper still have to be boxed per spark: reflection takes an
        /// <c>object[]</c>, so a struct argument cannot avoid the allocation.
        /// </summary>
        private object BoxedSize(float value)
        {
            if (_boxedSize == null || _boxedSizeValue != value)
            {
                _boxedSize = value;
                _boxedSizeValue = value;
            }

            return _boxedSize!;
        }

        private object BoxedLifetime(float value)
        {
            if (_boxedLifetime == null || _boxedLifetimeValue != value)
            {
                _boxedLifetime = value;
                _boxedLifetimeValue = value;
            }

            return _boxedLifetime!;
        }

        /// <summary>
        /// Engine-side state of one live emitter, for the bounded visibility probe: whether the system plays, whether the
        /// renderer is enabled and considered visible by any camera, and the renderer bounds (which are computed from the
        /// live particles, so a zero-size box means nothing is being simulated at all). Every member read here is backed
        /// by native method info in this build; <c>particleCount</c> is not - it is a dead forwarder - hence bounds
        /// instead. A member that fails to resolve degrades one field to "?" and never throws.
        /// </summary>
        public string DescribeRuntimeState(object emitter)
        {
            if (emitter is not EmitterHandle handle || handle.Destroyed || handle.ParticleSystem == null)
            {
                return "emitter=gone";
            }

            var text = new System.Text.StringBuilder(96);
            text.Append("playing=").Append(DescribeBool(_isPlayingMember, handle.ParticleSystem));

            if (handle.Renderer == null)
            {
                text.Append(" renderer=gone");
                return text.ToString();
            }

            text.Append(" rendererEnabled=").Append(DescribeBool(_rendererEnabledMember, handle.Renderer));
            text.Append(" visible=").Append(DescribeBool(_rendererVisibleMember, handle.Renderer));
            text.Append(" materialPasses=").Append(DescribeInt(_materialPassCountMember, handle.Material));

            object? bounds = ReflectionAccess.GetValue(_boundsMember, handle.Renderer);
            if (bounds == null)
            {
                text.Append(" bounds=?");
                return text.ToString();
            }

            object? center = ReflectionAccess.GetValue(_boundsCenterMember, bounds);
            object? size = ReflectionAccess.GetValue(_boundsSizeMember, bounds);
            text.Append(" boundsCenter=").Append(DescribeVector(center));
            text.Append(" boundsSize=").Append(DescribeVector(size));
            return text.ToString();
        }

        private static string DescribeBool(MemberInfo? member, object instance)
        {
            object? value = ReflectionAccess.GetValue(member, instance);
            return value is bool flag ? (flag ? "true" : "false") : "?";
        }

        /// <summary>Reads an int member; "?" when it does not resolve or cannot be converted.</summary>
        private static string DescribeInt(MemberInfo? member, object? instance)
        {
            if (instance == null)
            {
                return "?";
            }

            object? value = ReflectionAccess.GetValue(member, instance);
            if (value == null)
            {
                return "?";
            }

            try
            {
                return Convert.ToInt32(value, CultureInfo.InvariantCulture)
                    .ToString(CultureInfo.InvariantCulture);
            }
            catch
            {
                return "?";
            }
        }


        private string DescribeVector(object? vector)
        {
            if (vector == null)
            {
                return "?";
            }

            object? x = ReflectionAccess.GetValue(_vector3XMember, vector);
            object? y = ReflectionAccess.GetValue(_vector3YMember, vector);
            object? z = ReflectionAccess.GetValue(_vector3ZMember, vector);
            if (x == null || y == null || z == null)
            {
                return "?";
            }

            try
            {
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "({0:0.##},{1:0.##},{2:0.##})",
                    Convert.ToDouble(x, CultureInfo.InvariantCulture),
                    Convert.ToDouble(y, CultureInfo.InvariantCulture),
                    Convert.ToDouble(z, CultureInfo.InvariantCulture));
            }
            catch
            {
                return "?";
            }
        }

        public bool Clear(object emitter)
        {
            if (emitter is not EmitterHandle handle || handle.Destroyed || handle.ParticleSystem == null)
            {
                return false;
            }

            if (IsSceneObjectGone(handle))
            {
                FinalizeDeadHandle(handle);
                return false;
            }

            try
            {
                _clear!.Invoke(handle.ParticleSystem, null);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Destroys the emitter and its material. A handle whose scene object Unity already destroyed is finalized
        /// instead (accounting + our own material), never destroyed a second time.
        /// </summary>
        public bool Destroy(object emitter)
        {
            if (emitter is not EmitterHandle handle || handle.Destroyed)
            {
                // Already destroyed (or not ours): never call Destroy twice on the same native object.
                return false;
            }

            if (IsSceneObjectGone(handle))
            {
                FinalizeDeadHandle(handle);
                return false;
            }

            handle.Destroyed = true;
            DestroyObject(handle.ParticleSystem);
            DestroyObject(handle.Material);
            DestroyObject(handle.GameObject);
            handle.ParticleSystem = null;
            handle.Material = null;
            handle.Renderer = null;
            handle.GameObject = null;
            _handles.Remove(handle);
            ReleaseHandleSlot();
            return true;
        }

        /// <summary>
        /// Turns the system's own emission off. Every per-particle value (position, velocity, size, lifetime, colour)
        /// travels with <c>Emit</c>, so the only system-level setting this visual needs is "do not emit on your own":
        /// a freshly added ParticleSystem fires around ten particles per second out of its own shape, which would be
        /// a permanent artifact at the world origin.
        ///
        /// The read-back is not available here (this build exposes <c>EmissionModule.enabled</c> as a setter only), so
        /// the write itself is the proof: when it fails the emitter is refused instead of drawn wrongly.
        /// </summary>
        private bool TryConfigure(object particleSystem, out string failure)
        {
            failure = string.Empty;

            object? emission = _emissionMember == null
                ? null
                : ReflectionAccess.GetValue(_emissionMember, particleSystem);
            if (emission == null || !ReflectionAccess.TrySetValue(_setEmissionEnabled, emission, false))
            {
                // Fail closed: an emitter whose emission module stays on would drop stray particles of its own at
                // the world origin, i.e. a visible artifact that nobody asked for. No motes is the better verdict.
                failure = "ParticleSystem.emission.enabled could not be turned off, so the emitter would spawn "
                    + "particles of its own";
                return false;
            }

            return true;
        }

        private object? EnsureMaterial()
        {
            if (!_materialResolved)
            {
                _materialResolved = true;

                for (int i = 0; i < ShaderCandidates.Length; i++)
                {
                    object? candidate = TryFindShader(ShaderCandidates[i], out string problem);
                    if (candidate == null)
                    {
                        if (problem.Length > 0)
                        {
                            StatusDetail = problem;
                        }

                        continue;
                    }

                    // A shader name is not a guarantee: probe the material it produces and only accept it when the
                    // render queue is in Unity's transparent range. An opaque queue means square, unblended blobs
                    // with no per-particle colour, which is worse than no motes, so it is rejected with a reason.
                    if (!TryProbeTransparency(candidate, out int queue, out string rejectReason))
                    {
                        StatusDetail = rejectReason;
                        continue;
                    }

                    _shader = candidate;
                    _materialDetail = "shader='" + ShaderCandidates[i] + "' queue=" + queue;
                    BuildTexture();
                    break;
                }

                if (_shader == null)
                {
                    // No candidate shader resolved: clone one of the engine's own default materials instead of
                    // guessing a project-specific path. The particle default is transparent; the generic default
                    // may not be, in which case the visual is only reported as degraded.
                    string fallbackName = string.Empty;
                    if (_materialDefaultParticle != null)
                    {
                        _fallbackMaterial = TryInvokeStatic(_materialDefaultParticle, null);
                        fallbackName = "Material.GetDefaultParticleMaterial()";
                    }

                    if (_fallbackMaterial == null && _materialDefault != null)
                    {
                        _fallbackMaterial = TryInvokeStatic(_materialDefault, null);
                        fallbackName = "Material.GetDefaultMaterial()";
                        _degraded = _fallbackMaterial != null;
                    }

                    if (_fallbackMaterial == null)
                    {
                        StatusDetail = "no shader among [" + string.Join(", ", ShaderCandidates)
                            + "] resolved and no engine default material was available";
                        return null;
                    }

                    BuildTexture();
                    int fallbackQueue = MaterialQueue(_fallbackMaterial);
                    if (fallbackQueue > 0 && fallbackQueue < TransparentQueueFloor)
                    {
                        _degraded = true;
                    }

                    _materialDetail = "material=" + fallbackName + " (cloned, queue=" + fallbackQueue
                        + (_degraded ? ", degraded: transparency/colour unverified" : string.Empty) + ")";
                }
            }

            return BuildMaterial();
        }

        /// <summary>
        /// Builds one probe material from <paramref name="shader"/> and rejects it when its render queue is opaque.
        /// The probe is destroyed again immediately; only the shader is kept.
        /// </summary>
        private bool TryProbeTransparency(object shader, out int queue, out string reason)
        {
            queue = 0;
            reason = string.Empty;

            if (_materialCtor == null || _materialRenderQueue == null)
            {
                reason = "Material(Shader)/renderQueue is unavailable, so transparency cannot be verified";
                return false;
            }

            object? probe = TryInvokeCtor(_materialCtor, new[] { shader });
            if (probe == null)
            {
                reason = "new Material(Shader) failed";
                return false;
            }

            try
            {
                queue = MaterialQueue(probe);
            }
            finally
            {
                DestroyObject(probe);
            }

            if (queue <= 0)
            {
                reason = "the material render queue could not be read, so transparency cannot be verified";
                return false;
            }

            if (queue < TransparentQueueFloor)
            {
                reason = "the candidate material renders opaque (renderQueue " + queue + " < "
                    + TransparentQueueFloor + ")";
                return false;
            }

            return true;
        }

        private int MaterialQueue(object material)
        {
            if (_materialRenderQueue == null)
            {
                return 0;
            }

            object? value = ReflectionAccess.GetValue(_materialRenderQueue, material);
            if (value == null)
            {
                return 0;
            }

            try
            {
                return Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// One owned material per emitter: either <c>new Material(shader)</c> for the already validated candidate, or
        /// a clone of the engine default material. Particle colours travel per particle, so the material itself is
        /// left neutral.
        /// </summary>
        private object? BuildMaterial()
        {
            object? material;
            if (_shader != null)
            {
                material = TryInvokeCtor(_materialCtor, new[] { _shader });
                if (material == null)
                {
                    StatusDetail = "new Material(Shader) failed";
                    return null;
                }
            }
            else if (_fallbackMaterial != null && _materialCloneCtor != null)
            {
                material = TryInvokeCtor(_materialCloneCtor, new[] { _fallbackMaterial });
                if (material == null)
                {
                    StatusDetail = "cloning the engine default material failed";
                    return null;
                }
            }
            else
            {
                StatusDetail = "no material could be built for this build";
                return null;
            }

            ApplyTexture(material);
            return material;
        }

        private void ApplyTexture(object material)
        {
            if (_texture != null && _mainTextureMember != null)
            {
                ReflectionAccess.TrySetValue(_mainTextureMember, material, _texture);
            }
        }

        /// <summary>
        /// Soft round alpha mask, built once and shared by every emitter. Optional by design: when any step is
        /// missing the particles simply use the material's own texture and the visual detail says so.
        /// </summary>
        private void BuildTexture()
        {
            if (_texture != null || _textureCtor == null || _textureSetPixel == null || _textureApply == null
                || _colorType == null)
            {
                return;
            }

            object? texture = null;
            try
            {
                texture = _textureCtor.Invoke(new object[] { TextureSize, TextureSize });
                if (texture == null)
                {
                    _materialDetail += " texture=unavailable";
                    return;
                }

                double half = TextureSize / 2.0;
                for (int y = 0; y < TextureSize; y++)
                {
                    for (int x = 0; x < TextureSize; x++)
                    {
                        double dx = (x + 0.5 - half) / half;
                        double dy = (y + 0.5 - half) / half;
                        double distance = Math.Sqrt((dx * dx) + (dy * dy));
                        double alpha = 1.0 - distance;
                        if (alpha < 0.0)
                        {
                            alpha = 0.0;
                        }

                        alpha *= alpha;
                        object? color = CreateColor(1f, 1f, 1f, (float)alpha);
                        if (color == null)
                        {
                            _materialDetail += " texture=unavailable";
                            return;
                        }

                        _textureSetPixel.Invoke(texture, new object[] { x, y, color });
                    }
                }

                _textureApply.Invoke(texture, null);
                _texture = texture;
                texture = null; // Ownership transfers to the bus only after the mask is fully built.
                _materialDetail += " texture=radial32";
            }
            catch (Exception ex)
            {
                _materialDetail += " texture=skipped(" + ex.GetType().Name + ")";
            }
            finally
            {
                if (texture != null)
                {
                    DestroyObject(texture);
                }
            }
        }

        private object? TryFindShader(string shaderName, out string problem)
        {
            problem = string.Empty;
            if (_shaderFind == null)
            {
                problem = "UnityEngine.Shader.Find(string) is not loaded";
                return null;
            }

            object? shader;
            try
            {
                shader = _shaderFind.Invoke(null, new object[] { shaderName });
            }
            catch (Exception ex)
            {
                problem = "Shader.Find('" + shaderName + "') threw " + Describe(ex);
                return null;
            }

            if (shader == null)
            {
                return null;
            }

            if (_shaderSupported != null
                && ReflectionAccess.GetValue(_shaderSupported, shader) is bool supported
                && !supported)
            {
                problem = "shader '" + shaderName + "' is present but not supported by this renderer";
                return null;
            }

            return shader;
        }

        private object? TryInvokeStatic(MethodInfo method, object?[]? arguments)
        {
            try
            {
                return method.Invoke(null, arguments);
            }
            catch
            {
                return null;
            }
        }

        private object? TryInvokeCtor(ConstructorInfo? ctor, object?[] arguments)
        {
            if (ctor == null)
            {
                return null;
            }

            try
            {
                return ctor.Invoke(arguments);
            }
            catch
            {
                return null;
            }
        }

        private void DestroyObject(object? target)
        {
            if (target == null || _destroy == null)
            {
                return;
            }

            try
            {
                _destroy.Invoke(null, new[] { target });
            }
            catch
            {
                // A destroyed or foreign wrapper is not an error worth reporting: the scene owns its lifetime.
            }
        }

        private object? Fail(MoteStatus status, string detail)
        {
            Status = status;
            StatusDetail = Bound(detail);
            return null;
        }

        private bool Resolve()
        {
            if (_resolved)
            {
                return true;
            }

            if (_resolveAttempts >= MaxResolveAttempts)
            {
                return false;
            }

            _resolveAttempts++;
            bool resolved;
            try
            {
                resolved = ResolveCore();
            }
            catch (Exception ex)
            {
                _resolveFailure = Bound("resolving the mote types threw " + Describe(ex));
                resolved = false;
            }

            _resolved = resolved;
            if (!resolved && _resolveFailure.Length == 0)
            {
                _resolveFailure = "the engine particle types this visual needs are not loaded";
            }

            return resolved;
        }

        private bool ResolveCore()
        {
            _gameObjectType = Type(0);
            _transformType = Type(1);
            _particleSystemType = Type(2);
            _particleSystemRendererType = Type(3);
            _emissionModuleType = Type(4);
            _materialType = Type(5);
            _shaderType = Type(6);
            _texture2DType = Type(7);
            Type? rendererType = Type(8);
            _unityObjectType = Type(9);
            _vector3Type = Type(10);
            _colorType = Type(11);
            _color32Type = Type(12);

            if (_gameObjectType == null || _transformType == null || _particleSystemType == null
                || _particleSystemRendererType == null || _emissionModuleType == null || _materialType == null
                || _shaderType == null || _texture2DType == null || rendererType == null || _unityObjectType == null
                || _vector3Type == null || _colorType == null || _color32Type == null)
            {
                _resolveFailure = "missing engine types: " + MissingTypes();
                return false;
            }

            _gameObjectCtor = FindConstructor(_gameObjectType, typeof(string));
            _addComponent = FindMethodWithParameterType(_gameObjectType, "AddComponent", Il2CppSystemTypeName);
            _getComponent = FindMethodWithParameterType(_gameObjectType, "GetComponent", Il2CppSystemTypeName);
            _tryCastParticleSystem = FindTryCast(_particleSystemType);
            _tryCastParticleSystemRenderer = FindTryCast(_particleSystemRendererType);
            _transformMember = ReflectionAccess.FindMember(_gameObjectType, "transform");
            _positionMember = ReflectionAccess.FindMember(_transformType, "position");
            _sharedMaterialMember = ReflectionAccess.FindMember(rendererType, "sharedMaterial");
            _destroy = FindStaticMethodWithParameter(_unityObjectType, "Destroy", _unityObjectType);
            _shaderFind = FindStaticMethodWithParameter(_shaderType, "Find", typeof(string));
            _shaderSupported = ReflectionAccess.FindMember(_shaderType, "isSupported");
            _materialCtor = FindConstructor(_materialType, _shaderType);
            _materialCloneCtor = FindConstructor(_materialType, _materialType);
            _materialDefaultParticle = FindZeroArgumentStatic(_materialType, "GetDefaultParticleMaterial");
            _materialDefault = FindZeroArgumentStatic(_materialType, "GetDefaultMaterial");
            _mainTextureMember = ReflectionAccess.FindMember(_materialType, "mainTexture");
            _materialRenderQueue = ReflectionAccess.FindMember(_materialType, "renderQueue");
            _textureCtor = FindConstructor(_texture2DType, typeof(int), typeof(int));
            _textureSetPixel = FindMethod(_texture2DType, "SetPixel", typeof(int), typeof(int), _colorType);
            _textureApply = FindZeroArgumentInstance(_texture2DType, "Apply");
            _emit = FindEmit();
            _play = FindZeroArgumentInstance(_particleSystemType, "Play");
            _clear = FindZeroArgumentInstance(_particleSystemType, "Clear");

            // The one system-level knob this visual sets, and the only one that is callable in this build: the
            // emission module. The obsolete top-level forwarders (maxParticles, playOnAwake, enableEmission,
            // startSpeed, startSize, startLifetime, simulationSpace) are never touched: writing them throws
            // MissingMethodException because IL2CPP stripped the MainModule members they forward to.
            _emissionMember = ReflectionAccess.FindMember(_particleSystemType, "emission");
            _setEmissionEnabled = ReflectionAccess.FindMember(_emissionModuleType, "enabled");

            _particleSystemTypeArgument = BuildTypeArgument(_particleSystemType);
            _rendererTypeArgument = BuildTypeArgument(_particleSystemRendererType);
            _vector3Zero = CreateVector3(0f, 0f, 0f);

            // Diagnostic-only members for the runtime state probe. A missing one degrades the probe text and never the
            // emitter, so none of them joins the required surface above.
            _boundsType = ReflectionAccess.FindLoadedType("UnityEngine.Bounds");
            _materialPassCountMember = ReflectionAccess.FindMember(_materialType, "passCount");
            _isPlayingMember = ReflectionAccess.FindMember(_particleSystemType, "isPlaying");
            _boundsMember = ReflectionAccess.FindMember(rendererType, "bounds");
            _rendererEnabledMember = ReflectionAccess.FindMember(rendererType, "enabled");
            _rendererVisibleMember = ReflectionAccess.FindMember(rendererType, "isVisible");
            _boundsCenterMember = ReflectionAccess.FindMember(_boundsType, "center");
            _boundsSizeMember = ReflectionAccess.FindMember(_boundsType, "size");
            _vector3XMember = ReflectionAccess.FindMember(_vector3Type, "x");
            _vector3YMember = ReflectionAccess.FindMember(_vector3Type, "y");
            _vector3ZMember = ReflectionAccess.FindMember(_vector3Type, "z");

            if (_gameObjectCtor == null || _addComponent == null || _getComponent == null
                || _tryCastParticleSystem == null || _tryCastParticleSystemRenderer == null || _destroy == null
                || _transformMember == null || _positionMember == null || _sharedMaterialMember == null
                || _materialCtor == null || _materialRenderQueue == null || _emit == null || _play == null
                || _clear == null || _particleSystemTypeArgument == null || _rendererTypeArgument == null
                || _vector3Zero == null)
            {
                _resolveFailure = "missing engine members: " + MissingMembers();
                return false;
            }

            return true;
        }

        private string MissingTypes()
        {
            var missing = new List<string>();
            if (_gameObjectType == null) missing.Add("GameObject");
            if (_transformType == null) missing.Add("Transform");
            if (_particleSystemType == null) missing.Add("ParticleSystem");
            if (_particleSystemRendererType == null) missing.Add("ParticleSystemRenderer");
            if (_emissionModuleType == null) missing.Add("EmissionModule");
            if (_materialType == null) missing.Add("Material");
            if (_shaderType == null) missing.Add("Shader");
            if (_texture2DType == null) missing.Add("Texture2D");
            if (_unityObjectType == null) missing.Add("Object");
            if (_vector3Type == null) missing.Add("Vector3");
            if (_colorType == null) missing.Add("Color");
            if (_color32Type == null) missing.Add("Color32");
            return string.Join(",", missing);
        }

        private string MissingMembers()
        {
            var missing = new List<string>();
            if (_gameObjectCtor == null) missing.Add("GameObject(string)");
            if (_addComponent == null) missing.Add("GameObject.AddComponent(Il2CppSystem.Type)");
            if (_getComponent == null) missing.Add("GameObject.GetComponent(Il2CppSystem.Type)");
            if (_tryCastParticleSystem == null) missing.Add("Il2CppObjectBase.TryCast<ParticleSystem>()");
            if (_tryCastParticleSystemRenderer == null) missing.Add("Il2CppObjectBase.TryCast<ParticleSystemRenderer>()");
            if (_destroy == null) missing.Add("Object.Destroy(Object)");
            if (_transformMember == null) missing.Add("GameObject.transform");
            if (_positionMember == null) missing.Add("Transform.position setter (origin pin)");
            if (_sharedMaterialMember == null) missing.Add("Renderer.sharedMaterial setter");
            if (_materialCtor == null) missing.Add("Material(Shader)");
            if (_materialRenderQueue == null) missing.Add("Material.renderQueue (transparency check)");
            if (_emit == null) missing.Add("ParticleSystem.Emit(position, velocity, size, lifetime, color)");
            if (_play == null) missing.Add("ParticleSystem.Play()");
            if (_clear == null) missing.Add("ParticleSystem.Clear()");
            if (_emissionMember == null) missing.Add("ParticleSystem.emission");
            if (_setEmissionEnabled == null) missing.Add("EmissionModule.enabled setter");
            if (_particleSystemTypeArgument == null) missing.Add("Il2CppType for ParticleSystem");
            if (_rendererTypeArgument == null) missing.Add("Il2CppType for ParticleSystemRenderer");
            if (_vector3Zero == null) missing.Add("Vector3(0,0,0)");
            return string.Join(",", missing);
        }

        private Type? Type(int index) => ReflectionAccess.FindLoadedType(_typeNames[index]);

        private MethodInfo? FindEmit()
        {
            if (_particleSystemType == null)
            {
                return null;
            }

            return FindMethod(
                _particleSystemType,
                "Emit",
                _vector3Type,
                _vector3Type,
                typeof(float),
                typeof(float),
                _color32Type);
        }

        private object? BuildTypeArgument(Type target)
        {
            Type? helper = ReflectionAccess.FindLoadedType(Il2CppTypeTypeName);
            if (helper == null)
            {
                return null;
            }

            foreach (MethodInfo method in helper.GetMethods(StaticFlags))
            {
                if (!method.IsStatic)
                {
                    continue;
                }

                if (string.Equals(method.Name, "From", StringComparison.Ordinal) && !method.IsGenericMethodDefinition)
                {
                    ParameterInfo[] parameters = method.GetParameters();
                    if (parameters.Length == 1 && parameters[0].ParameterType == typeof(Type))
                    {
                        object? built = TryInvokeStatic(method, new object[] { target });
                        if (built != null)
                        {
                            return built;
                        }
                    }

                    continue;
                }

                if (!string.Equals(method.Name, "Of", StringComparison.Ordinal)
                    || !method.IsGenericMethodDefinition
                    || method.GetParameters().Length != 0
                    || method.GetGenericArguments().Length != 1)
                {
                    continue;
                }

                try
                {
                    object? built = TryInvokeStatic(method.MakeGenericMethod(target), null);
                    if (built != null)
                    {
                        return built;
                    }
                }
                catch
                {
                    // Constraint violation: try the next builder.
                }
            }

            return null;
        }

        private object? CreateVector3(float x, float y, float z)
        {
            if (_vector3Type == null)
            {
                return null;
            }

            object? created = TryInvokeCtor(FindConstructor(_vector3Type, typeof(float), typeof(float), typeof(float)), new object[] { x, y, z });
            if (created != null)
            {
                return created;
            }

            try
            {
                object? boxed = Activator.CreateInstance(_vector3Type);
                if (boxed == null)
                {
                    return null;
                }

                if (!ReflectionAccess.TrySetValue(ReflectionAccess.FindMember(_vector3Type, "x"), boxed, x)
                    || !ReflectionAccess.TrySetValue(ReflectionAccess.FindMember(_vector3Type, "y"), boxed, y)
                    || !ReflectionAccess.TrySetValue(ReflectionAccess.FindMember(_vector3Type, "z"), boxed, z))
                {
                    return null;
                }

                return boxed;
            }
            catch
            {
                return null;
            }
        }

        private object? CreateColor(float r, float g, float b, float a)
        {
            if (_colorType == null)
            {
                return null;
            }

            return TryInvokeCtor(
                FindConstructor(_colorType, typeof(float), typeof(float), typeof(float), typeof(float)),
                new object[] { r, g, b, a });
        }

        private object? CreateColor32(float r, float g, float b, float a)
        {
            if (_color32Type == null)
            {
                return null;
            }

            byte rb = ToByte(r);
            byte gb = ToByte(g);
            byte bb = ToByte(b);
            byte ab = ToByte(a);

            object? created = TryInvokeCtor(
                FindConstructor(_color32Type, typeof(byte), typeof(byte), typeof(byte), typeof(byte)),
                new object[] { rb, gb, bb, ab });
            if (created != null)
            {
                return created;
            }

            try
            {
                object? boxed = Activator.CreateInstance(_color32Type);
                if (boxed == null)
                {
                    return null;
                }

                if (!ReflectionAccess.TrySetValue(ReflectionAccess.FindMember(_color32Type, "r"), boxed, rb)
                    || !ReflectionAccess.TrySetValue(ReflectionAccess.FindMember(_color32Type, "g"), boxed, gb)
                    || !ReflectionAccess.TrySetValue(ReflectionAccess.FindMember(_color32Type, "b"), boxed, bb)
                    || !ReflectionAccess.TrySetValue(ReflectionAccess.FindMember(_color32Type, "a"), boxed, ab))
                {
                    return null;
                }

                return boxed;
            }
            catch
            {
                return null;
            }
        }

        private static byte ToByte(float value)
        {
            if (float.IsNaN(value))
            {
                return 0;
            }

            float scaled = value * 255f;
            if (scaled <= 0f)
            {
                return 0;
            }

            return scaled >= 255f ? (byte)255 : (byte)(scaled + 0.5f);
        }

        private static ConstructorInfo? FindConstructor(Type type, params Type[] parameterTypes)
        {
            try
            {
                return type.GetConstructor(InstanceFlags, null, parameterTypes, null)
                    ?? type.GetConstructor(parameterTypes);
            }
            catch
            {
                return null;
            }
        }

        private static MethodInfo? FindMethod(Type type, string name, params Type?[] parameterTypes)
        {
            MethodInfo[] methods;
            try
            {
                methods = type.GetMethods(InstanceFlags);
            }
            catch
            {
                return null;
            }

            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo method = methods[i];
                if (!string.Equals(method.Name, name, StringComparison.Ordinal))
                {
                    continue;
                }

                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length != parameterTypes.Length)
                {
                    continue;
                }

                bool match = true;
                for (int p = 0; p < parameterTypes.Length; p++)
                {
                    if (parameterTypes[p] != null && parameters[p].ParameterType != parameterTypes[p])
                    {
                        match = false;
                        break;
                    }
                }

                if (match)
                {
                    return method;
                }
            }

            return null;
        }

        private static MethodInfo? FindTryCast(Type? target)
        {
            if (target == null)
            {
                return null;
            }

            Type? objectBase = ReflectionAccess.FindLoadedType(
                "Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase");
            if (objectBase == null || !objectBase.IsAssignableFrom(target))
            {
                return null;
            }

            MethodInfo[] methods;
            try
            {
                methods = objectBase.GetMethods(InstanceFlags);
            }
            catch
            {
                return null;
            }

            foreach (MethodInfo method in methods)
            {
                if (!string.Equals(method.Name, "TryCast", StringComparison.Ordinal)
                    || !method.IsGenericMethodDefinition
                    || method.GetParameters().Length != 0
                    || method.GetGenericArguments().Length != 1)
                {
                    continue;
                }

                try
                {
                    MethodInfo closed = method.MakeGenericMethod(target);
                    if (closed.ReturnType == target && closed.GetParameters().Length == 0)
                    {
                        return closed;
                    }
                }
                catch
                {
                    // A constraint or runtime metadata mismatch means the cast is unavailable.
                }
            }

            return null;
        }

        private static object? TryCastComponent(object? component, MethodInfo? tryCast)
        {
            if (component == null || tryCast == null)
            {
                return null;
            }

            try
            {
                object? typed = tryCast.Invoke(component, null);
                return typed != null && tryCast.ReturnType.IsInstanceOfType(typed) ? typed : null;
            }
            catch
            {
                return null;
            }
        }

        private static MethodInfo? FindMethodWithParameterType(Type type, string name, string parameterTypeName)
        {
            MethodInfo[] methods;
            try
            {
                methods = type.GetMethods(InstanceFlags);
            }
            catch
            {
                return null;
            }

            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo method = methods[i];
                if (!string.Equals(method.Name, name, StringComparison.Ordinal))
                {
                    continue;
                }

                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length == 1
                    && string.Equals(parameters[0].ParameterType.FullName, parameterTypeName, StringComparison.Ordinal))
                {
                    return method;
                }
            }

            return null;
        }

        private static MethodInfo? FindStaticMethodWithParameter(Type type, string name, Type parameterType)
        {
            MethodInfo[] methods;
            try
            {
                methods = type.GetMethods(StaticFlags);
            }
            catch
            {
                return null;
            }

            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo method = methods[i];
                if (!string.Equals(method.Name, name, StringComparison.Ordinal))
                {
                    continue;
                }

                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length == 1 && parameters[0].ParameterType == parameterType)
                {
                    return method;
                }
            }

            return null;
        }

        private static MethodInfo? FindZeroArgumentStatic(Type type, string name)
        {
            MethodInfo[] methods;
            try
            {
                methods = type.GetMethods(StaticFlags);
            }
            catch
            {
                return null;
            }

            for (int i = 0; i < methods.Length; i++)
            {
                if (string.Equals(methods[i].Name, name, StringComparison.Ordinal)
                    && methods[i].GetParameters().Length == 0)
                {
                    return methods[i];
                }
            }

            return null;
        }

        private static MethodInfo? FindZeroArgumentInstance(Type type, string name)
        {
            for (Type? current = type; current != null; current = current.BaseType)
            {
                MethodInfo? found = FindMethod(current, name);
                if (found != null && found.GetParameters().Length == 0)
                {
                    return found;
                }
            }

            return null;
        }

        private static string Describe(Exception exception)
        {
            Exception? inner = exception is TargetInvocationException ? exception.InnerException : exception;
            inner ??= exception;
            string text = inner.GetType().Name;
            if (!string.IsNullOrEmpty(inner.Message))
            {
                text += ": " + inner.Message;
            }

            return text;
        }

        internal static string Bound(string detail)
        {
            string flat = detail.Replace('\r', ' ').Replace('\n', ' ');
            return flat.Length <= MaxDetailLength ? flat : flat.Substring(0, MaxDetailLength) + "...";
        }
    }
}
