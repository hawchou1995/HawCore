using System;
using System.Collections.Generic;
using System.Globalization;
using CyberpunkScoutTendrils.Config;
using System.Reflection;

namespace CyberpunkScoutTendrils.Runtime
{
    /// <summary>
    /// What the cosmetic tendril effect does.
    /// <see cref="Motes"/> is the delivered default: light motes circling the tendril while it extends.
    /// <see cref="Tracer"/> keeps the 0.1.5 behaviour (a straight tracer fired from a finished tendril) so a
    /// user can A/B the two, and <see cref="Off"/> leaves the tendrils untouched.
    /// </summary>
    public enum VfxMode
    {
        Motes = 0,
        Tracer = 1,
        Off = 2,
#if HAWCORE_EMBEDDED
        Both = 3
#endif
    }

    /// <summary>
    /// Cosmetic tendril effect knobs; the motes are the delivered default and the 0.1.5 tracer stays
    /// selectable. Every field is clamped by Plugin.ReadOptions before it reaches this type; the hard limits
    /// below are the absolute ceiling and are also asserted by the offline suite.
    ///
    /// The effect is local and visual only: the motes are engine particles this plugin creates and owns, the
    /// optional tracer is played through the game's own FX pool, and nothing here touches transforms of game
    /// objects, physics, agents or state replication.
    /// </summary>
    public sealed class VfxOptions
    {
        internal const int EmitterHardMax = 8;
        internal const int LiveHardMax = 16;
        internal const double FireIntervalMin = 0.25;
        internal const double FireIntervalMax = 10.0;
        internal const double LifetimeMin = 0.35;
        internal const double LifetimeMax = 0.95;
        internal const double SpeedMin = 0.5;
        internal const double SpeedMax = 40.0;

        // --- Mote limits (the delivered default mode). Same role as the tracer limits above: the absolute
        // ceiling the offline suite asserts, independent of what the cfg asks for.
        internal const int MotesPerTendrilHardMax = 6;
        internal const int MotesPerScoutHardMax = 12;
        internal const int MotesGlobalHardMax = 48;
        internal const double MoteLifetimeMin = 0.3;
        internal const double MoteLifetimeMax = 4.0;
        internal const double MoteSparkLifetimeMin = 0.05;
        internal const double MoteSparkLifetimeMax = 1.0;
        internal const double MoteSparkIntervalMin = 0.02;
        internal const double MoteSparkIntervalMax = 0.5;
        internal const double MoteSpawnIntervalMin = 0.05;
        internal const double MoteSpawnIntervalMax = 2.0;
        internal const double MoteOrbitRadiusMin = 0.01;
        internal const double MoteOrbitRadiusMax = 0.5;
        internal const double MoteOrbitSpeedMax = 1440.0;
        internal const double MoteSizeMin = 0.005;
        internal const double MoteSizeMax = 0.5;

        /// <summary>Name of an existing game content prefab loaded through Resources at runtime.</summary>
        internal const string DefaultPrefabName = "FXC_MovingTracer";

        private bool _enabled = true;
        private VfxMode _mode = VfxMode.Motes;
        private string _prefabName = DefaultPrefabName;
        private int _maxEmittersPerScout = 3;
        private double _fireIntervalSeconds = 0.8;
        private int _maxLivePerScout = 6;
        private double _lifetimeSeconds = 0.9;
        private double _speed = 6.0;
        private bool _requireReachedEnd = true;
        private int _motesPerTendril = 3;
        private int _maxMotesPerScout = 6;
        private int _maxMotesGlobal = 24;
        private double _moteLifetimeSeconds = 1.6;
        private double _moteSparkLifetimeSeconds = 0.18;
        private double _moteSparkIntervalSeconds = 0.06;
        private double _moteSpawnIntervalSeconds = 0.15;
        private double _moteOrbitRadius = 0.08;
        private double _moteOrbitDegreesPerSecond = 220.0;
        private double _moteSize = 0.05;
        private bool _moteActiveStateOnly = true;

        /// <summary>
        /// Cached signature string. It is rebuilt only when a setter actually changed a value, so the dispatcher's
        /// per-tick comparison allocates nothing. Every setter invalidates it, and two instances holding the same
        /// values still produce the same string - which is what keeps a config reload (a fresh instance) from
        /// releasing live effects it does not have to release.
        /// </summary>
        private string? _signature;

        public bool Enabled
        {
            get => _enabled;
            set => Set(ref _enabled, value);
        }

        /// <summary>Which effect runs: <see cref="VfxMode.Motes"/> (default), the 0.1.5 tracer, or off.</summary>
        public VfxMode Mode
        {
            get => _mode;
            set => Set(ref _mode, value);
        }

        public string PrefabName
        {
            get => _prefabName;
            set => Set(ref _prefabName, value);
        }

        /// <summary>Upper bound on firing tendrils per Scout.</summary>
        public int MaxEmittersPerScout
        {
            get => _maxEmittersPerScout;
            set => Set(ref _maxEmittersPerScout, value);
        }

        public double FireIntervalSeconds
        {
            get => _fireIntervalSeconds;
            set => Set(ref _fireIntervalSeconds, value);
        }

        /// <summary>Upper bound on effects in flight per Scout.</summary>
        public int MaxLivePerScout
        {
            get => _maxLivePerScout;
            set => Set(ref _maxLivePerScout, value);
        }

        /// <summary>Bookkeeping lifetime; clamped below the tracer prefab's own serialized life.</summary>
        public double LifetimeSeconds
        {
            get => _lifetimeSeconds;
            set => Set(ref _lifetimeSeconds, value);
        }

        /// <summary>Used to shorten the lifetime when the tendril target is close.</summary>
        public double Speed
        {
            get => _speed;
            set => Set(ref _speed, value);
        }

        /// <summary>Only tendrils that finished extending fire unless this is false (tracer mode only).</summary>
        public bool RequireReachedEnd
        {
            get => _requireReachedEnd;
            set => Set(ref _requireReachedEnd, value);
        }

        /// <summary>Motes per extending tendril; they are spread along its own axis.</summary>
        public int MotesPerTendril
        {
            get => _motesPerTendril;
            set => Set(ref _motesPerTendril, value);
        }

        /// <summary>Hard cap on live motes of one Scout.</summary>
        public int MaxMotesPerScout
        {
            get => _maxMotesPerScout;
            set => Set(ref _maxMotesPerScout, value);
        }

        /// <summary>Hard cap on live motes of the whole session (all Scouts).</summary>
        public int MaxMotesGlobal
        {
            get => _maxMotesGlobal;
            set => Set(ref _maxMotesGlobal, value);
        }

        /// <summary>How long one mote exists; after this it is gone and its quota is free again.</summary>
        public double MoteLifetimeSeconds
        {
            get => _moteLifetimeSeconds;
            set => Set(ref _moteLifetimeSeconds, value);
        }

        /// <summary>Lifetime of one drawn spark; several overlapping sparks make the smooth trail.</summary>
        public double MoteSparkLifetimeSeconds
        {
            get => _moteSparkLifetimeSeconds;
            set => Set(ref _moteSparkLifetimeSeconds, value);
        }

        /// <summary>How often one live mote emits a spark (the trail cadence).</summary>
        public double MoteSparkIntervalSeconds
        {
            get => _moteSparkIntervalSeconds;
            set => Set(ref _moteSparkIntervalSeconds, value);
        }

        /// <summary>Minimum time between two new motes on the same tendril (the birth-rate cap).</summary>
        public double MoteSpawnIntervalSeconds
        {
            get => _moteSpawnIntervalSeconds;
            set => Set(ref _moteSpawnIntervalSeconds, value);
        }

        /// <summary>Orbit radius around the tendril axis in metres, also capped by 25% of the tendril length.</summary>
        public double MoteOrbitRadius
        {
            get => _moteOrbitRadius;
            set => Set(ref _moteOrbitRadius, value);
        }

        /// <summary>Angular speed of the orbit in degrees per second (0 = the motes keep their phase).</summary>
        public double MoteOrbitDegreesPerSecond
        {
            get => _moteOrbitDegreesPerSecond;
            set => Set(ref _moteOrbitDegreesPerSecond, value);
        }

        /// <summary>World size of one spark in metres.</summary>
        public double MoteSize
        {
            get => _moteSize;
            set => Set(ref _moteSize, value);
        }

        /// <summary>Only tendrils that are extending right now carry motes when this is true.</summary>
        public bool MoteActiveStateOnly
        {
            get => _moteActiveStateOnly;
            set => Set(ref _moteActiveStateOnly, value);
        }

        /// <summary>Cached, change-tracked signature of every value that changes what the effect does.</summary>
        internal string Signature => _signature ??= BuildSignature();

        private void Set<T>(ref T field, T value)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return;
            }

            field = value;
            _signature = null;
        }

        private string BuildSignature() => string.Concat(
            _enabled ? "1" : "0",
            "|",
            ((int)_mode).ToString(CultureInfo.InvariantCulture),
            "|",
            _prefabName ?? string.Empty,
            "|",
            _maxEmittersPerScout.ToString(CultureInfo.InvariantCulture),
            "|",
            _fireIntervalSeconds.ToString("R", CultureInfo.InvariantCulture),
            "|",
            _maxLivePerScout.ToString(CultureInfo.InvariantCulture),
            "|",
            _lifetimeSeconds.ToString("R", CultureInfo.InvariantCulture),
            "|",
            _speed.ToString("R", CultureInfo.InvariantCulture),
            "|",
            _requireReachedEnd ? "1" : "0",
            "|",
            _motesPerTendril.ToString(CultureInfo.InvariantCulture),
            "|",
            _maxMotesPerScout.ToString(CultureInfo.InvariantCulture),
            "|",
            _maxMotesGlobal.ToString(CultureInfo.InvariantCulture),
            "|",
            _moteLifetimeSeconds.ToString("R", CultureInfo.InvariantCulture),
            "|",
            _moteSparkLifetimeSeconds.ToString("R", CultureInfo.InvariantCulture),
            "|",
            _moteSparkIntervalSeconds.ToString("R", CultureInfo.InvariantCulture),
            "|",
            _moteSpawnIntervalSeconds.ToString("R", CultureInfo.InvariantCulture),
            "|",
            _moteOrbitRadius.ToString("R", CultureInfo.InvariantCulture),
            "|",
            _moteOrbitDegreesPerSecond.ToString("R", CultureInfo.InvariantCulture),
            "|",
            _moteSize.ToString("R", CultureInfo.InvariantCulture),
            "|",
            _moteActiveStateOnly ? "1" : "0");
    }

    /// <summary>Where a cosmetic effect should be placed. Plain floats so tests need no Unity types.</summary>
    internal readonly struct FxPlacement
    {
        internal FxPlacement(float x, float y, float z, float dirX, float dirY, float dirZ, bool hasDirection)
        {
            X = x;
            Y = y;
            Z = z;
            DirX = dirX;
            DirY = dirY;
            DirZ = dirZ;
            HasDirection = hasDirection;
        }

        internal float X { get; }

        internal float Y { get; }

        internal float Z { get; }

        internal float DirX { get; }

        internal float DirY { get; }

        internal float DirZ { get; }

        internal bool HasDirection { get; }

        internal bool IsFinite =>
            float.IsFinite(X) && float.IsFinite(Y) && float.IsFinite(Z)
            && float.IsFinite(DirX) && float.IsFinite(DirY) && float.IsFinite(DirZ);
    }

    internal enum FxStatus
    {
        Ready = 0,

        /// <summary>The FX type/reflection surface itself is not in this build.</summary>
        ApiUnavailable = 1,
        ManagerUnavailable = 2,
        PrefabUnavailable = 3,

        /// <summary>
        /// <c>Resources.Load(string, Il2CppSystem.Type)</c> could not be resolved, could not be called, or
        /// did not yield a <c>GameObject</c> through the native-class cast. This is a distinct verdict from
        /// <see cref="ApiUnavailable"/>: the FX types exist, the interop shape of the load call does not
        /// match what this build exposes.
        /// </summary>
        ResourcesLoadUnavailable = 4,

        /// <summary>
        /// <c>FX_Manager.CreatePool(GameObject)</c> was reached with a real <c>GameObject</c> and did not
        /// return a pool (it threw, or returned null).
        /// </summary>
        PoolCreateFailed = 5
    }

    /// <summary>Where a cosmetic tracer must travel. Plain floats so tests need no Unity types.</summary>
    internal readonly struct FxAim
    {
        internal FxAim(float targetX, float targetY, float targetZ, float dirX, float dirY, float dirZ, float speed, float distance)
        {
            TargetX = targetX;
            TargetY = targetY;
            TargetZ = targetZ;
            DirX = dirX;
            DirY = dirY;
            DirZ = dirZ;
            Speed = speed;
            Distance = distance;
        }

        internal float TargetX { get; }

        internal float TargetY { get; }

        internal float TargetZ { get; }

        internal float DirX { get; }

        internal float DirY { get; }

        internal float DirZ { get; }

        internal float Speed { get; }

        /// <summary>Distance from the emission point to the target, used for the tracer's travel budget.</summary>
        internal float Distance { get; }

        internal bool IsFinite =>
            float.IsFinite(TargetX) && float.IsFinite(TargetY) && float.IsFinite(TargetZ)
            && float.IsFinite(DirX) && float.IsFinite(DirY) && float.IsFinite(DirZ)
            && float.IsFinite(Speed) && float.IsFinite(Distance);
    }

    /// <summary>
    /// The complete set of game calls the cosmetic effect is allowed to make. Keeping it this small
    /// is what makes "visual only" reviewable: there is no acquisition of any object that could
    /// carry behaviour, and no member that could apply an outcome.
    /// </summary>
    internal interface IFxBus
    {
        FxStatus Status { get; }

        object? EnsurePool(string prefabName);

        object? Acquire(object pool);

        /// <summary>
        /// Writes the motion fields the tracer prefab needs (target, forward, speed) before it is
        /// played. Returns false when those fields cannot be written, which means "do not fire at
        /// all" - an unaimed tracer would travel towards the world origin.
        /// </summary>
        bool Configure(object effect, FxAim aim);

        /// <summary>Why the last <see cref="Configure"/> call refused; empty when it succeeded.</summary>
        string AimFailureDetail { get; }

        /// <summary>
        /// Why the last <see cref="EnsurePool"/> status was reported. Bounded, type-level detail only
        /// (exception type plus the inner exception type), never a stack trace; empty when there is
        /// nothing to add.
        /// </summary>
        string StatusDetail { get; }

        bool Play(object effect, FxPlacement placement);

        /// <summary>Hands one effect back to the pool. Returns false when it is not known to still be
        /// in use (already returned by the game), in which case nothing is called.</summary>
        bool Return(object effect);

        void ReleasePools();
    }

    /// <summary>
    /// Reflection implementation of <see cref="IFxBus"/> over the game's own FX types. The signatures
    /// were read from the profile interop assembly and mirror the one real local usage pattern
    /// (Resources.Load of an existing content prefab, then create-pool, acquire, play). Method
    /// handles are resolved once; nothing here runs per frame.
    /// </summary>
    internal sealed class UnityFxBus : IFxBus
    {
        /// <summary>
        /// Every game/Unity type this class is allowed to resolve. The offline contract test asserts
        /// that entries stay inside these namespaces, so a future edit cannot quietly reach into a
        /// projectile, agent or replication type.
        /// </summary>
        internal static readonly string[] AllowedTypeNames =
        {
            "FX_EffectSystem.FX_Manager",
            "FX_EffectSystem.FX_Pool",
            "FX_EffectSystem.FX_EffectBase_Poolable",
            "UnityEngine.Resources",
            "UnityEngine.GameObject",
            "UnityEngine.Vector3",
            "UnityEngine.Quaternion",
            "UnityEngine.Object",
            "FX_EffectSystem.FX_TracerMoving",
            "FX_EffectSystem.FX_Trigger"
        };

        /// <summary>
        /// Interop base type that owns <c>TryCast&lt;T&gt;()</c>. It is resolved by name, not through
        /// <see cref="AllowedTypeNames"/>, because that allowlist is asserted to stay inside
        /// <c>FX_EffectSystem.*</c>/<c>UnityEngine.*</c>.
        /// </summary>
        internal const string Il2CppObjectBaseTypeName = "Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase";

        /// <summary>
        /// The interop helper that builds the <c>Il2CppSystem.Type</c> value <c>Resources.Load</c> wants.
        /// Resolved by name for the same reason as <see cref="Il2CppObjectBaseTypeName"/>: it is interop
        /// plumbing, not a game/engine type.
        /// </summary>
        internal const string Il2CppTypeTypeName = "Il2CppInterop.Runtime.Il2CppType";

        /// <summary>
        /// Metadata name of the <b>second</b> parameter of the real
        /// <c>UnityEngine.Resources.Load</c> overload: <c>Il2Cppmscorlib!Il2CppSystem.Type</c>. It is not
        /// the CoreCLR <c>System.Type</c>, and matching on <c>typeof(Type)</c> can never succeed.
        /// </summary>
        internal const string Il2CppSystemTypeName = "Il2CppSystem.Type";

        /// <summary>Ceiling for one warn-once detail string, so a diagnostic stays one line.</summary>
        private const int MaxDetailLength = 140;

        private const int ManagerIndex = 0;
        private const int PoolIndex = 1;
        private const int PoolableIndex = 2;
        private const int ResourcesIndex = 3;
        private const int GameObjectIndex = 4;
        private const int Vector3Index = 5;
        private const int QuaternionIndex = 6;
        private const int TracerIndex = 8;
        private const int TriggerIndex = 9;

        private const BindingFlags StaticFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>
        /// A failed resolution is retried a bounded number of times instead of being cached forever,
        /// so a type that only appears after another assembly loads can still be picked up. The plugin
        /// additionally calls <see cref="ResetResolution"/> on every AppDomain assembly load.
        /// </summary>
        private const int MaxResolveAttempts = 6;

        private bool _resolved;
        private int _resolveAttempts;
        private Type? _vector3Type;
        private Type? _quaternionType;
        private Type? _gameObjectType;

        // FX_EffectBase.Play's first parameter type (FX_EffectSystem.FX_Trigger). The overload is only usable
        // when that exact type is declared, never a lookalike.
        private Type? _triggerType;
        private MethodInfo? _resourcesLoad;

        // Resources.Load(string, Il2CppSystem.Type) : UnityEngine.Object needs two extra pieces: the
        // Il2CppSystem.Type argument (Il2CppType.Of<GameObject>()) and the native-class cast that turns the
        // returned Object wrapper into the GameObject FX_Manager.CreatePool(GameObject) declares.
        private MethodInfo? _il2cppTypeOf;
        private MethodInfo? _il2cppTypeFrom;
        private object? _resourceTypeArgument;
        private MethodInfo? _tryCastToGameObject;

        // First (not last) failure only: repeated ticks would otherwise overwrite the actionable text.
        private string _resourcesLoadFailure = string.Empty;
        private string _poolCreateFailure = string.Empty;
        private MethodInfo? _createPool;
        private MethodInfo? _acquireEffect;
        private MethodInfo? _playEffect;
        private MethodInfo? _lookRotation;
        private MemberInfo? _quaternionIdentity;
        private PropertyInfo? _currentManager;
        private MethodInfo? _returnEffect;
        private MemberInfo? _vx;
        private MemberInfo? _vy;
        private MemberInfo? _vz;

        // FX_Pool.m_inUse decides whether an entry really is still checked out; without it the plugin
        // never calls ReturnEffect (a second return would duplicate the pool entry).
        private MemberInfo? _poolInUse;

        // The pool always hands back the base wrapper (interop IL: AquireEffect's only successful branch
        // is `newobj FX_EffectBase_Poolable::.ctor(native int)`), and Object.GetType() cannot be
        // overridden, so the concrete component is reached the way the game/mods do it: the native class
        // check inside Il2CppObjectBase.TryCast<T>(), which returns a fresh wrapper over the same pointer.
        private Type? _tracerType;
        private MethodInfo? _tryCastToTracer;
        private string _aimCastFailure = string.Empty;

        // FX_Pool.m_inUse is Il2CppSystem.Collections.Generic.List<T>: no CLR interfaces, but it does
        // expose Count and this[int]. Membership therefore has to be a native-pointer comparison over
        // those two members - managed reference identity can never match (every access makes a new
        // wrapper).
        private const int MaxInUseScan = 512;

        private MethodInfo? _inUseCount;
        private MethodInfo? _inUseItem;
        private readonly object?[] _inUseIndexArgs = new object?[1];
        private string _inUseFailure = string.Empty;

        // Aim members are resolved per runtime effect type (verified from the interop IL: they are
        // properties declared on FX_EffectSystem.FX_TracerMoving, not on FX_EffectBase_Poolable).
        private const int MaxAimBindings = 8;

        private readonly Dictionary<Type, AimBinding> _aimBindings = new();
        private Type? _lastAimType;
        private AimBinding? _lastAimBinding;

        private readonly string[] _typeNames;

            private object? _pool;

            // Native identity of the FX manager that owns the cached pool. The interop Current getter builds a
            // fresh wrapper per read (its IL ends in `newobj FX_Manager::.ctor(IntPtr)`), so managed reference
            // identity always differs; comparing the native Pointer is what tells "same manager" from
            // "the level created another one".
            private long _poolManagerPointer;
            private string _poolPrefab = string.Empty;

        public UnityFxBus()
            : this(null)
        {
        }

        /// <summary>
        /// Test seam: <paramref name="typeNames"/> is index-aligned with
        /// <see cref="AllowedTypeNames"/>, so the offline suite can prove that a missing game type fails
        /// safely and is retried instead of being cached forever.
        /// </summary>
        internal UnityFxBus(string[]? typeNames)
        {
            _typeNames = typeNames ?? AllowedTypeNames;
        }

        public FxStatus Status { get; private set; } = FxStatus.ApiUnavailable;

        /// <summary>
        /// Why the last <see cref="EnsurePool"/> verdict was reported: the first <c>Resources.Load</c> or
        /// <c>CreatePool</c> problem, at exception-type granularity. Empty for the other verdicts.
        /// </summary>
        public string StatusDetail { get; private set; } = string.Empty;

        /// <summary>Exposed for the offline suite: a failed resolution must stay retryable.</summary>
        internal bool IsResolved => _resolved;

        /// <summary>Exposed for the offline suite: bounded retry counter.</summary>
        internal int ResolveAttempts => _resolveAttempts;

        /// <summary>
        /// Drops every resolved handle and the retry counter. Called when an assembly loads and from
        /// the dispatcher cache reset, so a missing game type is never a permanent verdict.
        /// </summary>
        internal void ResetResolution()
        {
            _resolved = false;
            _resolveAttempts = 0;
            _resourcesLoad = null;
            _createPool = null;
            _acquireEffect = null;
            _playEffect = null;
            _lookRotation = null;
            _quaternionIdentity = null;
            _currentManager = null;
            _returnEffect = null;
            _poolInUse = null;
            _tracerType = null;
            _tryCastToTracer = null;
            _aimCastFailure = string.Empty;
            _inUseCount = null;
            _inUseItem = null;
            _il2cppTypeOf = null;
            _il2cppTypeFrom = null;
            _resourceTypeArgument = null;
            _tryCastToGameObject = null;
            _triggerType = null;
            _resourcesLoadFailure = string.Empty;
            _poolCreateFailure = string.Empty;
            _inUseFailure = string.Empty;
            _aimBindings.Clear();
            _lastAimType = null;
            _lastAimBinding = null;
            AimFailureDetail = string.Empty;
            StatusDetail = string.Empty;
        }

        /// <summary>Diagnostic for the pool-membership path; empty when it works or was never needed.</summary>
        internal string InUseLookupFailure => _inUseFailure;

        public object? EnsurePool(string prefabName)
        {
            Status = FxStatus.ApiUnavailable;
            StatusDetail = string.Empty;

            if (!Resolve())
            {
                // Two very different worlds end up here and they must not look alike in the log: a build
                // that simply has no FX types, and a build whose Resources.Load interop shape is not the
                // one this code knows how to call.
                Status = UnresolvedStatus();
                if (Status == FxStatus.ResourcesLoadUnavailable)
                {
                    StatusDetail = _resourcesLoadFailure;
                }

                return null;
            }

            if (string.IsNullOrEmpty(prefabName))
            {
                return null;
            }

            object? manager = ReadManager();
            if (manager == null)
            {
                // Leaving the level tears the FX manager down; the cached pool belongs to the previous
                // manager instance and must not be reused.
                ReleasePools();
                Status = FxStatus.ManagerUnavailable;
                return null;
            }

            if (_pool != null && string.Equals(_poolPrefab, prefabName, StringComparison.Ordinal))
            {
                if (!SameManagerAsCachedPool(manager))
                {
                    // A different native manager owns a different pool root: reacquire below.
                    ReleasePools();
                }
                else
                {
                    Status = FxStatus.Ready;
                    return _pool;
                }
            }

            if (_pool != null)
            {
                ReleasePools();
            }

            if (!TryLoadPrefab(prefabName, out object? prefab))
            {
                Status = FxStatus.ResourcesLoadUnavailable;
                StatusDetail = _resourcesLoadFailure;
                return null;
            }

            if (prefab == null)
            {
                Status = FxStatus.PrefabUnavailable;
                return null;
            }

            object? created = null;
            try
            {
                // The declared parameter is UnityEngine.GameObject, so only the native-class cast result
                // may be passed: handing the base UnityEngine.Object wrapper to the binder is an
                // ArgumentException, not a pool.
                created = _createPool!.Invoke(null, new[] { prefab });
            }
            catch (Exception ex)
            {
                // Reflection wraps the real failure in TargetInvocationException; Describe keeps the type
                // names (outer and inner) and cuts the message, so one warn-once line says what happened.
                FailPoolCreate(Describe(ex));
            }

            if (created == null)
            {
                FailPoolCreate("CreatePool(GameObject) returned no pool");
                Status = FxStatus.PoolCreateFailed;
                StatusDetail = _poolCreateFailure;
                return null;
            }

            _pool = created;
            _poolManagerPointer = ReadManagerPointer(manager);
            _poolPrefab = prefabName;
            Status = FxStatus.Ready;
            return _pool;
        }

        /// <summary>
        /// Writes the tracer's motion inputs. They are properties declared on
        /// <c>FX_EffectSystem.FX_TracerMoving</c>, but <c>FX_Pool.AquireEffect()</c> is typed as
        /// <c>FX_EffectBase_Poolable</c> and its only successful interop branch constructs exactly that
        /// base wrapper, so the handle itself never carries them. The handle is therefore re-typed
        /// through <c>Il2CppObjectBase.TryCast&lt;FX_TracerMoving&gt;()</c> - a native class check that
        /// hands back a second wrapper over the same pointer - and the values are written on that
        /// wrapper. <c>Play</c> is still called on the original base handle by the dispatcher. Returns
        /// false when the pooled object is not a tracer or the members are not writable, so an unaimed
        /// tracer (which would fly towards the world origin) is never played.
        /// </summary>
        public bool Configure(object effect, FxAim aim)
        {
            _aimCastFailure = string.Empty;

            if (effect == null || !aim.IsFinite)
            {
                AimFailureDetail = string.Empty;
                return false;
            }

            if (!Resolve())
            {
                AimFailureDetail = "the FX type surface of this build is unavailable";
                return false;
            }

            AimBinding binding = ResolveAim(effect.GetType());
            object target = effect;

            if (!binding.Supported)
            {
                // The pool hands out the base wrapper, so the concrete component has to be reached the
                // way the game and other mods do it: the native class check inside TryCast<T>. A cast
                // that is unavailable, throws or finds a non-tracer is a refusal, never a guess.
                object? concrete = TryCastToTracer(effect);
                if (concrete == null)
                {
                    AimFailureDetail = CastFailureMessage(binding.Reason);
                    return false;
                }

                AimBinding concreteBinding = ResolveAim(concrete.GetType());
                if (!concreteBinding.Supported)
                {
                    AimFailureDetail = concreteBinding.Reason;
                    return false;
                }

                target = concrete;
                binding = concreteBinding;
            }

            object? targetVector = CreateVector(aim.TargetX, aim.TargetY, aim.TargetZ);
            object? forwardVector = CreateVector(aim.DirX, aim.DirY, aim.DirZ);
            if (targetVector == null || forwardVector == null)
            {
                AimFailureDetail = "the Vector3 type of this build could not be constructed";
                return false;
            }

            if (!ReflectionAccess.TrySetValue(binding.Target, target, targetVector)
                || !ReflectionAccess.TrySetValue(binding.Forward, target, forwardVector))
            {
                AimFailureDetail = binding.Reason.Length > 0
                    ? binding.Reason
                    : "writing m_targetPos/m_forward on " + RuntimeName(target.GetType()) + " failed";
                return false;
            }

            // Optional motion knobs: a prefab without them still has a usable target and forward.
            if (binding.Speed != null)
            {
                ReflectionAccess.TrySetValue(binding.Speed, target, aim.Speed);
            }

            if (binding.Distance != null)
            {
                ReflectionAccess.TrySetValue(binding.Distance, target, aim.Distance);
            }

            AimFailureDetail = string.Empty;
            return true;
        }

        /// <summary>
        /// Refusal text for a handle the interop cast could not turn into a tracer. It names the type of
        /// the acquired handle, the member that was missing there and the cast that was tried, because
        /// that is the only actionable information such a diagnostic can carry.
        /// </summary>
        private string CastFailureMessage(string handleReason)
        {
            string tracer = _tracerType != null ? RuntimeName(_tracerType) : "'FX_TracerMoving'";
            string reason = handleReason.Length > 0 ? handleReason : "it exposes no writable aim member";
            string cast = _aimCastFailure.Length > 0
                ? "TryCast<" + tracer + ">() threw " + _aimCastFailure
                : "TryCast<" + tracer + ">() found no tracer behind that pointer";
            return reason + "; " + cast;
        }

        /// <summary>Why the last <see cref="Configure"/> call refused to write; empty on success.</summary>
        public string AimFailureDetail { get; private set; } = string.Empty;

        /// <summary>
        /// Per-runtime-type aim binding. <c>ReflectionAccess.FindMember</c> walks the base chain from the
        /// runtime type, so a member declared on the concrete component (the real case: FX_TracerMoving)
        /// or inherited from a base is found; a base-typed handle that does not expose the members is
        /// reported as unsupported instead of being assumed playable.
        /// </summary>
        private sealed class AimBinding
        {
            internal MemberInfo? Target;
            internal MemberInfo? Forward;
            internal MemberInfo? Speed;
            internal MemberInfo? Distance;
            internal bool Supported;
            internal string Reason = string.Empty;
        }

        private AimBinding ResolveAim(Type runtimeType)
        {
            if (_lastAimType == runtimeType && _lastAimBinding != null)
            {
                return _lastAimBinding;
            }

            if (_aimBindings.TryGetValue(runtimeType, out AimBinding? cached))
            {
                _lastAimType = runtimeType;
                _lastAimBinding = cached;
                return cached;
            }

            var binding = new AimBinding
            {
                Target = ReflectionAccess.FindMember(runtimeType, "m_targetPos"),
                Forward = ReflectionAccess.FindMember(runtimeType, "m_forward"),
                Speed = ReflectionAccess.FindMember(runtimeType, "m_speed"),
                Distance = ReflectionAccess.FindMember(runtimeType, "m_distanceToTravel")
            };

            if (!IsWritable(binding.Target, _vector3Type))
            {
                binding.Reason = RuntimeName(runtimeType) + " exposes no writable m_targetPos:Vector3";
            }
            else if (!IsWritable(binding.Forward, _vector3Type))
            {
                binding.Reason = RuntimeName(runtimeType) + " exposes no writable m_forward:Vector3";
            }
            else if (binding.Speed != null && !IsWritable(binding.Speed, typeof(float)))
            {
                binding.Speed = null;
            }
            else if (binding.Distance != null && !IsWritable(binding.Distance, typeof(float)))
            {
                binding.Distance = null;
            }

            binding.Supported = binding.Reason.Length == 0;

            if (_aimBindings.Count < MaxAimBindings)
            {
                _aimBindings[runtimeType] = binding;
            }

            _lastAimType = runtimeType;
            _lastAimBinding = binding;
            return binding;
        }

        /// <summary>
        /// A member is usable when it is writable and its declared type is exactly the type we can supply
        /// (a mismatched type must refuse rather than silently drop the value).
        /// </summary>
        private static bool IsWritable(MemberInfo? member, Type? expectedType)
        {
            if (member == null || expectedType == null)
            {
                return false;
            }

            Type? declared = ReflectionAccess.GetMemberType(member);
            if (declared == null || declared != expectedType)
            {
                return false;
            }

            if (member is FieldInfo field)
            {
                return !field.IsInitOnly;
            }

            if (member is PropertyInfo property)
            {
                return property.SetMethod != null;
            }

            return false;
        }

        private static string RuntimeName(Type type)
        {
            string name = type.FullName ?? type.Name;
            return "'" + name + "'";
        }

        public object? Acquire(object pool)
        {
            if (_acquireEffect == null || pool == null)
            {
                return null;
            }

            try
            {
                return _acquireEffect.Invoke(pool, null);
            }
            catch
            {
                return null;
            }
        }

        public bool Play(object effect, FxPlacement placement)
        {
            if (_playEffect == null || effect == null || !placement.IsFinite)
            {
                return false;
            }

            object? position = CreateVector(placement.X, placement.Y, placement.Z);
            object? rotation = CreateRotation(placement);
            if (position == null || rotation == null)
            {
                return false;
            }

            try
            {
                _playEffect.Invoke(effect, new object?[] { null, position, rotation });
                return true;
            }
            catch
            {
                return false;
            }
        }

        public bool Return(object effect)
        {
            if (_returnEffect == null || _pool == null || effect == null)
            {
                return false;
            }

            // Hand back only an entry the pool still lists as checked out. A tracer that reached its own
            // lifetime has already returned itself; calling ReturnEffect again would put the same
            // component into the free queue twice.
            if (!IsCheckedOut(effect))
            {
                return false;
            }

            try
            {
                _returnEffect.Invoke(_pool, new[] { effect });
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Membership test against <c>FX_Pool.m_inUse</c>. The list is
        /// <c>Il2CppSystem.Collections.Generic.List&lt;FX_EffectBase_Poolable&gt;</c>: it implements no CLR
        /// collection interface (verified against the interop assembly) and every access hands out a
        /// fresh wrapper, so managed reference identity can never match. Membership is therefore decided
        /// on the native <c>Pointer</c> of the entries, read through the list's own
        /// <c>get_Count()</c>/<c>get_Item(int)</c>. When any of that is unreadable the answer is "not
        /// checked out" (fail closed): a duplicate return would corrupt the free queue, while the
        /// prefab's own lifetime still hands the entry back.
        /// </summary>
        private bool IsCheckedOut(object effect)
        {
            if (_pool == null || effect == null)
            {
                return false;
            }

            if (_poolInUse == null)
            {
                _poolInUse = ReflectionAccess.FindMember(_pool.GetType(), "m_inUse");
                if (_poolInUse == null)
                {
                    FailInUse("the FX pool exposes no m_inUse list");
                    return false;
                }
            }

            object? inUse = ReflectionAccess.GetValue(_poolInUse, _pool);
            if (inUse == null)
            {
                FailInUse("the FX pool m_inUse list could not be read");
                return false;
            }

            if ((_inUseCount == null || _inUseItem == null) && !ResolveInUseAccessors(inUse.GetType()))
            {
                return false;
            }

            int count;
            try
            {
                count = Convert.ToInt32(_inUseCount!.Invoke(inUse, null), CultureInfo.InvariantCulture);
            }
            catch (Exception ex)
            {
                FailInUse("m_inUse.Count is not readable (" + ex.GetType().Name + ")");
                return false;
            }

            if (count <= 0)
            {
                return false;
            }

            if (!TryReadPointer(effect, out long target))
            {
                FailInUse(RuntimeName(effect.GetType()) + " exposes no native Pointer");
                return false;
            }

            int limit = count < MaxInUseScan ? count : MaxInUseScan;
            for (int i = 0; i < limit; i++)
            {
                object? item;
                _inUseIndexArgs[0] = i;
                try
                {
                    item = _inUseItem!.Invoke(inUse, _inUseIndexArgs);
                }
                catch (Exception ex)
                {
                    FailInUse("m_inUse[" + i.ToString(CultureInfo.InvariantCulture) + "] is not readable (" + ex.GetType().Name + ")");
                    return false;
                }
                finally
                {
                    _inUseIndexArgs[0] = null;
                }

                if (item != null && TryReadPointer(item, out long pointer) && pointer == target)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Resolves <c>get_Count()</c> and <c>get_Item(int)</c> on the runtime type of the pool's list.
        /// Both are plain methods on the interop list type; a shape that differs is reported once and
        /// permanently disables the membership test instead of being interpreted.
        /// </summary>
        private bool ResolveInUseAccessors(Type listType)
        {
            _inUseCount = ReflectionAccess.FindMethod(listType, "get_Count", 0);
            _inUseItem = ReflectionAccess.FindMethod(listType, "get_Item", 1);

            ParameterInfo[]? parameters = _inUseItem?.GetParameters();
            if (_inUseCount == null || _inUseCount.ReturnType != typeof(int)
                || _inUseItem == null || parameters == null || parameters.Length != 1
                || parameters[0].ParameterType != typeof(int))
            {
                _inUseCount = null;
                _inUseItem = null;
                FailInUse(RuntimeName(listType) + " exposes no readable Count/Item");
                return false;
            }

            return true;
        }

        /// <summary>
        /// Native identity of the live FX manager, or 0 when this build does not expose one.
        /// <c>ReflectionAccess.FindLoadedType("...FX_Manager").GetProperty("Current")</c> is the interop
        /// property whose getter ends in <c>newobj FX_Manager::.ctor(IntPtr)</c>, so every read hands back a
        /// <b>new</b> managed wrapper over the same native object; only the pointer can identify it.
        /// </summary>
        private static long ReadManagerPointer(object manager) =>
            TryReadPointer(manager, out long pointer) ? pointer : 0L;

        /// <summary>
        /// Whether <paramref name="manager"/> is the same native manager that owns the cached pool. Managed
        /// reference identity can never answer that (a fresh wrapper per read); when the pointer cannot be
        /// read on either side the answer is "not the same", which rebuilds instead of reusing blindly.
        /// </summary>
        private bool SameManagerAsCachedPool(object manager)
        {
            if (!TryReadPointer(manager, out long pointer))
            {
                return false;
            }

            return _poolManagerPointer != 0L && pointer == _poolManagerPointer;
        }

        /// <summary>
        /// Strict native identity of an interop wrapper: <c>Pointer</c> must exist, be declared as
        /// <see cref="IntPtr"/> and be non-zero. <see cref="ReflectionAccess.Identity"/> is only used
        /// after those checks, because its hash-code fallback would silently recreate the
        /// "always false membership" defect this method exists to remove.
        /// </summary>
        private static bool TryReadPointer(object instance, out long pointer)
        {
            pointer = 0L;
            if (instance == null)
            {
                return false;
            }

            MemberInfo? member = ReflectionAccess.FindMember(instance.GetType(), "Pointer");
            if (member == null || ReflectionAccess.GetMemberType(member) != typeof(IntPtr))
            {
                return false;
            }

            if (ReflectionAccess.GetValue(member, instance) is not IntPtr raw || raw == IntPtr.Zero)
            {
                return false;
            }

            pointer = ReflectionAccess.Identity(instance);
            return pointer != 0L;
        }

        /// <summary>Records the first pool-membership problem; later ones would only repeat it.</summary>
        private void FailInUse(string reason)
        {
            if (_inUseFailure.Length == 0)
            {
                _inUseFailure = reason;
            }
        }

        /// <summary>
        /// Drops this plugin's reference to the FX pool. The pool itself is owned by the game's FX
        /// manager, so it is never destroyed here.
        /// </summary>
        public void ReleasePools()
        {
            _pool = null;
            _poolManagerPointer = 0L;
            _poolPrefab = string.Empty;
            Status = FxStatus.ApiUnavailable;
            StatusDetail = string.Empty;
        }

        private bool Resolve()
        {
            if (_resolved)
            {
                return _createPool != null && _playEffect != null && _acquireEffect != null;
            }

            // A failed resolution is retried instead of being cached forever, so a type that only
            // appears after another assembly loads is still picked up. The attempt count is capped so a
            // build without the FX types cannot turn every tick into a full assembly scan.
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
            catch
            {
                resolved = false;
            }

            _resolved = resolved;
            return resolved;
        }

        private bool ResolveCore()
        {
            _vector3Type = ReflectionAccess.FindLoadedType(_typeNames[Vector3Index]);
            _quaternionType = ReflectionAccess.FindLoadedType(_typeNames[QuaternionIndex]);
            _gameObjectType = ReflectionAccess.FindLoadedType(_typeNames[GameObjectIndex]);
            Type? resourcesType = ReflectionAccess.FindLoadedType(_typeNames[ResourcesIndex]);
            Type? managerType = ReflectionAccess.FindLoadedType(_typeNames[ManagerIndex]);
            Type? poolType = ReflectionAccess.FindLoadedType(_typeNames[PoolIndex]);
            Type? poolableType = ReflectionAccess.FindLoadedType(_typeNames[PoolableIndex]);

            if (_vector3Type == null || _quaternionType == null || _gameObjectType == null
                || resourcesType == null || managerType == null || poolType == null || poolableType == null)
            {
                return false;
            }

            _vx = ReflectionAccess.FindMember(_vector3Type, "x");
            _vy = ReflectionAccess.FindMember(_vector3Type, "y");
            _vz = ReflectionAccess.FindMember(_vector3Type, "z");
            if (_vx == null || _vy == null || _vz == null)
            {
                return false;
            }

            _resourcesLoad = FindResourcesLoad(resourcesType, _gameObjectType);
            if (_resourcesLoad == null)
            {
                FailResourcesLoad("no Load(string, " + Il2CppSystemTypeName + ") overload that returns "
                    + _gameObjectType.Name + " (a System.Type parameter is not the interop shape)");
            }
            // Resources.Load(string, Il2CppSystem.Type) is only callable with an Il2CppSystem.Type, and its
            // result is always an UnityEngine.Object wrapper: both pieces are resolved here, once.
            _resourceTypeArgument = _resourcesLoad != null ? BuildResourceTypeArgument(_resourcesLoad) : null;
            _createPool = FindStatic(managerType, "CreatePool", 1, _gameObjectType);
            _currentManager = managerType.GetProperty("Current", StaticFlags);
            _lookRotation = FindStatic(_quaternionType, "LookRotation", 2, null);
            _quaternionIdentity = _quaternionType.GetProperty("identity", StaticFlags)
                ?? (MemberInfo?)_quaternionType.GetField("identity", StaticFlags);
            _acquireEffect = FindInstance(poolType, "AquireEffect", 0);
            _returnEffect = FindInstance(poolType, "ReturnEffect", 1);
            _triggerType = ReflectionAccess.FindLoadedType(_typeNames[TriggerIndex]);
            _playEffect = FindPlay(poolableType);

            // The prefab comes back as UnityEngine.Object, so the pool call only gets a GameObject after this
            // native-class cast - the same mechanism the pooled tracer handle uses below. A build that cannot
            // close the cast is a load-shape failure with its own reason, not a generic "API unavailable".
            _tryCastToGameObject = BuildTryCast(_gameObjectType, out string gameObjectCastProblem);
            if (_tryCastToGameObject == null)
            {
                FailResourcesLoad("the native-class cast for the prefab failed: " + gameObjectCastProblem);
            }

            // Optional: the concrete tracer component and the native-class cast used to reach it. A
            // build without them still resolves the rest; Configure then refuses to fire (fail closed).
            _tracerType = ReflectionAccess.FindLoadedType(_typeNames[TracerIndex]);
            _tryCastToTracer = BuildTryCast(_tracerType, out _);

            if (_createPool != null && !poolType.IsAssignableFrom(_createPool.ReturnType))
            {
                _createPool = null;
            }

            return _createPool != null && _acquireEffect != null && _playEffect != null
                && _resourcesLoad != null && _resourceTypeArgument != null && _tryCastToGameObject != null;
        }

        /// <summary>
        /// Closes <c>Il2CppObjectBase.TryCast&lt;T&gt;()</c> once for one target interop type (the pooled
        /// tracer component, or <c>UnityEngine.GameObject</c> for the prefab that comes back from
        /// <c>Resources.Load</c>). The generic instantiation is fixed, so the hot path is a plain
        /// <c>Invoke</c> on the cached method. <paramref name="problem"/> carries a bounded, actionable
        /// reason when the closure fails (missing interop base, no generic <c>TryCast</c>, constraint
        /// violation), so a caller that <b>requires</b> the cast reports that reason instead of a bare
        /// "unavailable".
        /// </summary>
        private static MethodInfo? BuildTryCast(Type? castType, out string problem)
        {
            problem = string.Empty;

            if (castType == null)
            {
                problem = "the target type is not loaded";
                return null;
            }

            Type? objectBaseType = ReflectionAccess.FindLoadedType(Il2CppObjectBaseTypeName);
            if (objectBaseType == null)
            {
                problem = Il2CppObjectBaseTypeName + " is not loaded";
                return null;
            }

            MethodInfo[] methods;
            try
            {
                methods = objectBaseType.GetMethods(InstanceFlags);
            }
            catch (Exception ex)
            {
                problem = "reading " + Il2CppObjectBaseTypeName + " threw " + Describe(ex);
                return null;
            }

            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo method = methods[i];
                if (!string.Equals(method.Name, "TryCast", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!method.IsGenericMethodDefinition || method.GetParameters().Length != 0)
                {
                    continue;
                }

                if (method.GetGenericArguments().Length != 1)
                {
                    continue;
                }

                try
                {
                    return method.MakeGenericMethod(castType);
                }
                catch (Exception ex)
                {
                    // Constraint violation: the target type is not an Il2CppObjectBase.
                    problem = "TryCast<" + castType.Name + ">() cannot be closed: " + Describe(ex);
                    return null;
                }
            }

            problem = "no generic TryCast<T>() on " + Il2CppObjectBaseTypeName;
            return null;
        }

        /// <summary>
        /// Re-types a base pool wrapper to the concrete tracer component through the native class check.
        /// Returns null when the cast is unavailable, the native class does not match, or the generated
        /// interop type initializer fails - the caller then refuses to fire.
        /// </summary>
        private object? TryCastToTracer(object effect)
        {
            if (_tryCastToTracer == null)
            {
                return null;
            }

            try
            {
                return _tryCastToTracer.Invoke(effect, null);
            }
            catch (Exception ex)
            {
                // TypeInitializationException (GetIl2CppClass inside the generated cctor),
                // ArgumentException (T not an interop type), TargetException (foreign handle): all mean
                // "the concrete component cannot be identified", which must not be guessed around.
                _aimCastFailure = ex.GetType().Name;
                return null;
            }
        }

        private object? ReadManager()
        {
            if (_currentManager == null)
            {
                return null;
            }

            try
            {
                return _currentManager.GetValue(null);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Loads the prefab and produces the <c>GameObject</c> the pool call declares. Two interop facts
        /// make this two steps instead of one: the second parameter of <c>Resources.Load</c> is the interop
        /// <c>Il2CppSystem.Type</c> (not the CoreCLR <c>System.Type</c>), and the wrapper it returns is
        /// always <c>UnityEngine.Object</c> (that overload's IL ends in
        /// <c>newobj UnityEngine.Object::.ctor(IntPtr)</c>), so the concrete <c>GameObject</c> only exists
        /// after the native-class cast - exactly like the pool handle path.
        ///
        /// Returns false only when the load API itself cannot be used; the caller then reports
        /// <see cref="FxStatus.ResourcesLoadUnavailable"/>. A null <paramref name="prefab"/> with a true
        /// result means "no such asset", which is <see cref="FxStatus.PrefabUnavailable"/>.
        /// </summary>
        private bool TryLoadPrefab(string prefabName, out object? prefab)
        {
            prefab = null;

            if (_resourcesLoad == null || _resourceTypeArgument == null || _tryCastToGameObject == null)
            {
                FailResourcesLoad("no Resources.Load(string, " + Il2CppSystemTypeName + ") + TryCast<GameObject> shape");
                return false;
            }

            object? loaded;
            try
            {
                loaded = _resourcesLoad.Invoke(null, new[] { prefabName, _resourceTypeArgument });
            }
            catch (Exception ex)
            {
                FailResourcesLoad("Resources.Load threw " + Describe(ex));
                return false;
            }

            if (loaded == null)
            {
                return true;
            }

            try
            {
                prefab = _tryCastToGameObject.Invoke(loaded, null);
            }
            catch (Exception ex)
            {
                FailResourcesLoad("TryCast<GameObject>() threw " + Describe(ex));
                return false;
            }

            if (prefab == null)
            {
                FailResourcesLoad("Resources.Load returned a '" + loaded.GetType().Name
                    + "' wrapper whose native class is not UnityEngine.GameObject");
                return false;
            }

            return true;
        }

        /// <summary>
        /// Builds the value for the second parameter of <c>Resources.Load</c>: the interop
        /// <c>Il2CppSystem.Type</c> describing <c>UnityEngine.GameObject</c>. It is built once, through
        /// <c>Il2CppType.Of&lt;T&gt;()</c> with <c>Il2CppType.From(Type)</c> as the fallback, and cached. A
        /// value that is not an instance of the resolved overload's parameter type is a refusal, never a
        /// guess: that mismatch is exactly what silently disabled the tracer.
        /// </summary>
        private object? BuildResourceTypeArgument(MethodInfo resourcesLoad)
        {
            string problem = string.Empty;
            Type? gameObjectType = _gameObjectType;
            Type declared = resourcesLoad.GetParameters()[1].ParameterType;

            if (gameObjectType == null)
            {
                FailResourcesLoad("UnityEngine.GameObject is not loaded");
                return null;
            }

            Type? il2cppType = ReflectionAccess.FindLoadedType(Il2CppTypeTypeName);
            if (il2cppType == null)
            {
                FailResourcesLoad(Il2CppTypeTypeName + " is not loaded, so no " + Il2CppSystemTypeName + " can be built");
                return null;
            }

            MethodInfo[] methods;
            try
            {
                methods = il2cppType.GetMethods(StaticFlags);
            }
            catch (Exception ex)
            {
                FailResourcesLoad("reading " + Il2CppTypeTypeName + " threw " + Describe(ex));
                return null;
            }

            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo method = methods[i];
                if (!method.IsStatic)
                {
                    continue;
                }

                if (_il2cppTypeOf == null
                    && string.Equals(method.Name, "Of", StringComparison.Ordinal)
                    && method.IsGenericMethodDefinition
                    && method.GetGenericArguments().Length == 1
                    && method.GetParameters().Length == 0)
                {
                    try
                    {
                        _il2cppTypeOf = method.MakeGenericMethod(gameObjectType);
                    }
                    catch (Exception ex)
                    {
                        problem = Note(problem, "Il2CppType.Of<" + gameObjectType.Name + ">() could not be closed: " + Describe(ex));
                    }
                }
                else if (_il2cppTypeFrom == null
                    && string.Equals(method.Name, "From", StringComparison.Ordinal)
                    && !method.IsGenericMethodDefinition)
                {
                    ParameterInfo[] fromParameters = method.GetParameters();
                    if (fromParameters.Length == 1 && fromParameters[0].ParameterType == typeof(Type))
                    {
                        _il2cppTypeFrom = method;
                    }
                }
            }

            object? argument = InvokeTypeBuilder(_il2cppTypeOf, null, ref problem);
            argument ??= InvokeTypeBuilder(_il2cppTypeFrom, new object?[] { gameObjectType }, ref problem);

            if (argument == null)
            {
                FailResourcesLoad(Note(problem, "neither Il2CppType.Of<T>() nor Il2CppType.From(Type) produced a value"));
                return null;
            }

            if (!declared.IsInstanceOfType(argument))
            {
                FailResourcesLoad("the built argument is '" + (argument.GetType().FullName ?? argument.GetType().Name)
                    + "', but Resources.Load declares '" + (declared.FullName ?? declared.Name) + "'");
                return null;
            }

            return argument;
        }

        private object? InvokeTypeBuilder(MethodInfo? builder, object?[]? arguments, ref string problem)
        {
            if (builder == null)
            {
                return null;
            }

            try
            {
                return builder.Invoke(null, arguments);
            }
            catch (Exception ex)
            {
                problem = Note(problem, "'" + builder.Name + "' on " + Il2CppTypeTypeName + " threw " + Describe(ex));
                return null;
            }
        }

        private static string Note(string problem, string detail) => problem.Length > 0 ? problem : detail;

        /// <summary>Records the first Resources.Load problem; later attempts would only repeat it.</summary>
        private void FailResourcesLoad(string detail)
        {
            if (_resourcesLoadFailure.Length == 0)
            {
                _resourcesLoadFailure = Bound(detail);
            }
        }

        /// <summary>Records the first CreatePool problem; later attempts would only repeat it.</summary>
        private void FailPoolCreate(string detail)
        {
            if (_poolCreateFailure.Length == 0)
            {
                _poolCreateFailure = Bound(detail);
            }
        }

        /// <summary>
        /// Names the <c>Resources.Load</c> pieces that did not resolve, so the fail-closed verdict always
        /// carries a reason instead of an empty detail.
        /// </summary>
        private string MissingLoadPiece()
        {
            string missing = _resourcesLoad == null ? "Load(string, " + Il2CppSystemTypeName + ")" : string.Empty;
            if (_resourceTypeArgument == null)
            {
                missing = missing.Length == 0 ? "Il2CppType.Of<GameObject>()" : missing + " + Il2CppType.Of<GameObject>()";
            }

            if (_tryCastToGameObject == null)
            {
                missing = missing.Length == 0 ? "TryCast<GameObject>()" : missing + " + TryCast<GameObject>()";
            }

            return "could not resolve " + missing;
        }

        /// <summary>
        /// The verdict for a failed resolution. The FX types can be present while the Resources.Load interop
        /// shape is not, and those two situations must never share one log line again.
        /// </summary>
        private FxStatus UnresolvedStatus()
        {
            if (_resourcesLoad == null || _resourceTypeArgument == null || _tryCastToGameObject == null)
            {
                if (_createPool != null || _acquireEffect != null || _playEffect != null)
                {
                    if (_resourcesLoadFailure.Length == 0)
                    {
                        // Never leave this verdict without a reason: name the piece that failed to resolve.
                        FailResourcesLoad(MissingLoadPiece());
                    }

                    return FxStatus.ResourcesLoadUnavailable;
                }
            }

            return FxStatus.ApiUnavailable;
        }

        /// <summary>
        /// Exception type chain plus the innermost message, cut to <see cref="MaxDetailLength"/>. Reflection
        /// wraps the real failure in <c>TargetInvocationException</c>, so the inner type is the actionable
        /// part (an <c>ArgumentException</c> for a parameter type mismatch, for example).
        /// </summary>
        private static string Describe(Exception exception)
        {
            string text = exception.GetType().Name;
            Exception? inner = exception.InnerException;
            for (int depth = 0; inner != null && depth < 2; depth++)
            {
                text += " <- " + inner.GetType().Name;
                inner = inner.InnerException;
            }

            string message = (exception.InnerException ?? exception).Message;
            if (message.Length > 0)
            {
                text += ": " + message;
            }

            return Bound(text);
        }

        /// <summary>One line with a fixed ceiling: a warn-once diagnostic must never become a stack trace.</summary>
        private static string Bound(string detail)
        {
            string flat = detail.Replace('\r', ' ').Replace('\n', ' ');
            return flat.Length <= MaxDetailLength ? flat : flat.Substring(0, MaxDetailLength) + "...";
        }

        private object? CreateVector(float x, float y, float z)
        {
            if (_vector3Type == null)
            {
                return null;
            }

            try
            {
                object? created = Activator.CreateInstance(_vector3Type, new object[] { x, y, z });
                if (created != null)
                {
                    return created;
                }
            }
            catch
            {
                // Fall through to field writes on a default instance.
            }

            try
            {
                object? boxed = Activator.CreateInstance(_vector3Type);
                if (boxed == null)
                {
                    return null;
                }

                if (!TryWriteComponent(_vx, boxed, x) || !TryWriteComponent(_vy, boxed, y) || !TryWriteComponent(_vz, boxed, z))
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

        private static bool TryWriteComponent(MemberInfo? member, object boxed, float value)
        {
            return member != null && ReflectionAccess.TrySetValue(member, boxed, value);
        }

        private object? CreateRotation(FxPlacement placement)
        {
            if (placement.HasDirection && _lookRotation != null)
            {
                object? forward = CreateVector(placement.DirX, placement.DirY, placement.DirZ);
                object? up = CreateVector(0f, 1f, 0f);
                if (forward != null && up != null)
                {
                    try
                    {
                        object? rotated = _lookRotation.Invoke(null, new[] { forward, up });
                        if (rotated != null)
                        {
                            return rotated;
                        }
                    }
                    catch
                    {
                        // Fall through to the identity rotation.
                    }
                }
            }

            if (_quaternionIdentity == null)
            {
                return null;
            }

            object? identity = ReflectionAccess.GetValue(_quaternionIdentity, null);
            return identity;
        }

        private static MethodInfo? FindStatic(Type type, string name, int parameterCount, Type? lastParameterType)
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
                if (parameters.Length != parameterCount)
                {
                    continue;
                }

                if (lastParameterType != null
                    && !parameters[parameterCount - 1].ParameterType.IsAssignableFrom(lastParameterType))
                {
                    continue;
                }

                return method;
            }

            return null;
        }

        /// <summary>
        /// Resolves <c>Resources.Load(string, Type)</c> as this build actually declares it: the second
        /// parameter is the interop <c>Il2Cppmscorlib!Il2CppSystem.Type</c>, <b>not</b> the CoreCLR
        /// <c>System.Type</c>. Matching on <c>typeof(Type)</c> can never succeed there, which is what kept
        /// the tracer switched off, so the shape is matched on the parameter's full name. The return type is
        /// <c>UnityEngine.Object</c>; the concrete resource type never appears in this signature, so the
        /// caller has to cast the result instead of reading it off the return type.
        /// </summary>
        private static MethodInfo? FindResourcesLoad(Type resourcesType, Type resourceType)
        {
            MethodInfo[] methods;
            try
            {
                methods = resourcesType.GetMethods(StaticFlags);
            }
            catch
            {
                return null;
            }

            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo method = methods[i];
                if (!string.Equals(method.Name, "Load", StringComparison.Ordinal))
                {
                    continue;
                }

                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length != 2)
                {
                    continue;
                }

                if (parameters[0].ParameterType != typeof(string)
                    || !string.Equals(parameters[1].ParameterType.FullName, Il2CppSystemTypeName, StringComparison.Ordinal))
                {
                    continue;
                }

                if (method.ReturnType == typeof(void) || !method.ReturnType.IsAssignableFrom(resourceType))
                {
                    continue;
                }

                return method;
            }

            return null;
        }

        private static MethodInfo? FindInstance(Type type, string name, int parameterCount)
        {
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
                    if (!string.Equals(methods[i].Name, name, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (methods[i].GetParameters().Length == parameterCount)
                    {
                        return methods[i];
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Resolves the three-argument <c>Play(FX_Trigger, Vector3, Quaternion)</c> overload - the one the
        /// shipped local usage calls with a null trigger. All three parameter types must be the real ones:
        /// <c>FX_Trigger</c> is an interop <b>class</b> (not an enum or a value type), so a lookalike
        /// parameter type is a refusal rather than an overload this code could call.
        /// </summary>
        private MethodInfo? FindPlay(Type poolableType)
        {
            if (_triggerType == null)
            {
                // FX_EffectSystem.FX_Trigger is not in this build: no Play overload can be called exactly.
                return null;
            }

            for (Type? current = poolableType; current != null; current = current.BaseType)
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
                    MethodInfo method = methods[i];
                    if (!string.Equals(method.Name, "Play", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    ParameterInfo[] parameters = method.GetParameters();
                    if (parameters.Length != 3)
                    {
                        continue;
                    }

                    if (parameters[0].ParameterType != _triggerType
                        || parameters[1].ParameterType != _vector3Type
                        || parameters[2].ParameterType != _quaternionType)
                    {
                        continue;
                    }

                    return method;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Cosmetic tracer dispatch for one plugin instance.
    ///
    /// Contract (all of it is asserted offline):
    ///   * a deterministic subset of live tendrils fires: tendrils that reached their end first,
    ///     then a stable stride fallback when the user opted into it,
    ///   * per-tendril cooldown plus hard caps on emitters, effects in flight and lifetime,
    ///   * every placement comes from the tendril's own source/current/target values, never from a
    ///     transform write, and a non-finite sample never reaches the game,
    ///   * disable, stale Scout, level change and plugin unload hand the in-flight entries back to
    ///     the pool exactly once and drop the cached pool reference.
    ///
    /// Nothing here can apply an outcome: the only game members reachable through
    /// <see cref="IFxBus"/> are the four FX calls in <see cref="UnityFxBus"/>.
    /// </summary>
    internal sealed class TendrilFxDispatcher
    {
        private const int MaxWarnKeys = 32;
        private const double TravelFloorSeconds = 0.2;

        private sealed class LiveEffect
        {
            internal object? Effect;
            internal double ExpireAt;
        }

        private sealed class ScoutFxState
        {
            internal readonly List<LiveEffect> Live = new();
            internal readonly Dictionary<long, double> NextFireAt = new();
        }

        private sealed class Candidate
        {
            internal long Key;
            internal TendrilPose Pose;
            internal int Index;
        }

        private readonly IFxBus _bus;
        private readonly TendrilMoteDispatcher _motes;
        private readonly TendrilPoseReader _poses;
        private readonly Dictionary<long, ScoutFxState> _scouts = new();
        private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
        private readonly List<Candidate> _candidates = new();
        private readonly List<Candidate> _selected = new();
        private string _optionsSignature = string.Empty;
        private bool _aimUnsupported;
        private string _lastAimDetail = string.Empty;

        internal TendrilFxDispatcher(IFxBus? bus, TendrilPoseReader? poses, IMoteEmitterBus? moteBus = null)
        {
            _bus = bus ?? new UnityFxBus();
            _poses = poses ?? new TendrilPoseReader();
            _motes = new TendrilMoteDispatcher(moteBus, _poses);
        }

        internal IFxBus Bus => _bus;

        /// <summary>Cosmetic mote pool; exposed so the offline suite can assert its caps and lifecycle.</summary>
        internal TendrilMoteDispatcher Motes => _motes;

        internal long Fires { get; private set; }

        internal long FailedFires { get; private set; }

        /// <summary>Fires refused because the configured prefab cannot be aimed (never played unaimed).</summary>
        internal long AimFailures { get; private set; }

        internal long Expired { get; private set; }

        internal long Returned { get; private set; }

        internal int TrackedScoutCount => _scouts.Count;

        internal int LiveEffectCount
        {
            get
            {
                int total = 0;
                foreach (ScoutFxState state in _scouts.Values)
                {
                    total += state.Live.Count;
                }

                return total;
            }
        }

        internal int LiveEffectCountFor(long scoutKey)
        {
            return _scouts.TryGetValue(scoutKey, out ScoutFxState? state) ? state.Live.Count : 0;
        }

        /// <summary>
        /// Drops the cached reflection handles and the "cannot aim" verdict, and lets the bus retry a
        /// resolution that failed earlier. Called by the plugin on assembly load and on unload.
        /// </summary>
        internal void ClearCaches()
        {
            _poses.ClearCaches();
            _warned.Clear();
            _aimUnsupported = false;
            _motes.ClearCaches();
            if (_bus is UnityFxBus unityBus)
            {
                unityBus.ResetResolution();
            }
        }

        /// <summary>
        /// Advances the cosmetic effect for one Scout. Safe to call when the option is disabled: everything in
        /// flight is handed back (tracer) or dropped (motes) and the cached visuals are released.
        /// </summary>
        internal void Tick(
            long scoutKey,
            double now,
            IReadOnlyList<object>? tendrils,
            VfxOptions? options,
            ColorSample color,
            Action<string>? logWarning)
        {
            if (options == null)
            {
                return;
            }

            try
            {
                TickCore(scoutKey, now, tendrils, options, color, logWarning);
            }
            catch (Exception ex)
            {
                WarnOnce("tick-" + ex.GetType().Name, "Tendril effect update failed: " + ex.GetType().Name, logWarning);
            }

            WarnInUseFailure(logWarning);
        }

        /// <summary>
        /// Surfaces a pool-membership problem once. Without it a pool whose <c>m_inUse</c> cannot be read
        /// would keep finished effects around silently until their own lifetime ends them.
        /// </summary>
        private void WarnInUseFailure(Action<string>? logWarning)
        {
            if (_bus is UnityFxBus unityBus && unityBus.InUseLookupFailure.Length > 0)
            {
                WarnOnce(
                    "pool-in-use",
                    "Tendril tracer pool bookkeeping is unavailable (" + unityBus.InUseLookupFailure
                        + "); finished tracers are left to their own lifetime instead of being returned.",
                    logWarning);
            }
        }

        private void TickCore(
            long scoutKey,
            double now,
            IReadOnlyList<object>? tendrils,
            VfxOptions options,
            ColorSample color,
            Action<string>? logWarning)
        {
            if (!options.Enabled || options.Mode == VfxMode.Off)
            {
                ReleaseAll();
                return;
            }

            if (!string.Equals(_optionsSignature, options.Signature, StringComparison.Ordinal))
            {
                // Configuration changed: hand back what is in flight (and drop every mote) so the new caps
                // apply to a known state instead of a half-released pool.
                ReleaseAll();
                _optionsSignature = options.Signature;
            }

#if HAWCORE_EMBEDDED
            if (options.Mode == VfxMode.Both)
            {
                _motes.Tick(scoutKey, now, tendrils, options, color, logWarning);
            }
            else
#endif
            if (options.Mode == VfxMode.Motes)
            {
                // Motes never touch the game's FX pool or the content prefab; the tracer path below is only
                // reached when the user selected it explicitly.
                _motes.Tick(scoutKey, now, tendrils, options, color, logWarning);
                return;
            }

            if (tendrils == null || tendrils.Count == 0)
            {
                Recycle(scoutKey);
                return;
            }

            if (!_scouts.TryGetValue(scoutKey, out ScoutFxState? state))
            {
                state = new ScoutFxState();
                _scouts[scoutKey] = state;
            }

            ExpireLive(state, now);
            Select(state, tendrils, options, now, logWarning);
        }

        private void Select(
            ScoutFxState state,
            IReadOnlyList<object> tendrils,
            VfxOptions options,
            double now,
            Action<string>? logWarning)
        {
            int emitterCap = ClampInt(options.MaxEmittersPerScout, 1, VfxOptions.EmitterHardMax);

            _candidates.Clear();
            for (int i = 0; i < tendrils.Count; i++)
            {
                object? tendril = tendrils[i];
                if (tendril == null)
                {
                    continue;
                }

                if (!_poses.TryRead(tendril, out TendrilPose pose) || !pose.Valid)
                {
                    continue;
                }

                _candidates.Add(new Candidate
                {
                    Key = ReflectionAccess.Identity(tendril),
                    Pose = pose,
                    Index = i
                });
            }

            if (_candidates.Count == 0)
            {
                return;
            }

            // The emitter set is a stable subset, not a per-tick rotation: the first tendrils that
            // finished extending, or a deterministic stride when the user also allowed growing
            // tendrils. Without that, every tick would pick a different tendril and the per-tendril
            // cooldown would never apply.
            _selected.Clear();
            for (int i = 0; i < _candidates.Count && _selected.Count < emitterCap; i++)
            {
                if (_candidates[i].Pose.HasReachedEnd)
                {
                    _selected.Add(_candidates[i]);
                }
            }

            if (_selected.Count < emitterCap && !options.RequireReachedEnd)
            {
                int stride = Math.Max(1, (int)Math.Ceiling(_candidates.Count / (double)emitterCap));
                for (int i = 0; i < _candidates.Count && _selected.Count < emitterCap; i++)
                {
                    if (_candidates[i].Pose.HasReachedEnd || _candidates[i].Index % stride != 0)
                    {
                        continue;
                    }

                    _selected.Add(_candidates[i]);
                }
            }

            for (int i = 0; i < _selected.Count; i++)
            {
                TryFire(state, _selected[i], options, now, logWarning);
            }
        }

        private bool TryFire(ScoutFxState state, Candidate candidate, VfxOptions options, double now, Action<string>? logWarning)
        {
            if (_aimUnsupported)
            {
                // The acquired effect does not expose usable motion members: never fire an unaimed
                // effect (it would fly towards the world origin). One diagnostic, no counters consumed.
                WarnOnce("aim-unsupported", AimSkipMessage(_lastAimDetail), logWarning);
                return false;
            }

            if (state.NextFireAt.TryGetValue(candidate.Key, out double nextFireAt) && now < nextFireAt)
            {
                return false;
            }

            int liveCap = ClampInt(options.MaxLivePerScout, 1, VfxOptions.LiveHardMax);
            if (state.Live.Count >= liveCap)
            {
                return false;
            }

            if (!TryBuildAim(candidate.Pose, options, out FxAim aim))
            {
                // No usable direction/target: skip this tendril without touching the pool or the budget.
                return false;
            }

            object? pool = _bus.EnsurePool(options.PrefabName);
            if (pool == null)
            {
                FailedFires++;
                WarnOnce(
                    "pool-" + (int)_bus.Status,
                    FailReason(_bus.Status, options.PrefabName, _bus.StatusDetail),
                    logWarning);
                return false;
            }

            object? effect = _bus.Acquire(pool);
            if (effect == null)
            {
                FailedFires++;
                WarnOnce("acquire", "Tendril tracer pool returned no effect; cosmetic tracers are skipped this session.", logWarning);
                return false;
            }

            if (!_bus.Configure(effect, aim))
            {
                // Aiming is not possible for this handle: hand the entry back, mark the capability as
                // missing for the rest of the session and consume nothing (no cooldown, no counter).
                string detail = _bus.AimFailureDetail;
                _bus.Return(effect);
                _aimUnsupported = true;
                _lastAimDetail = detail;
                AimFailures++;
                WarnOnce("aim-unsupported", AimSkipMessage(detail), logWarning);
                return false;
            }

            FxPlacement placement = BuildPlacement(candidate.Pose);
            if (!placement.IsFinite || !_bus.Play(effect, placement))
            {
                _bus.Return(effect);
                FailedFires++;
                WarnOnce("play", "Tendril tracer could not be played; the effect was handed back to the pool.", logWarning);
                return false;
            }

            state.Live.Add(new LiveEffect
            {
                Effect = effect,
                ExpireAt = now + EffectiveLifetime(candidate.Pose, options)
            });

            state.NextFireAt[candidate.Key] = now + ClampDouble(options.FireIntervalSeconds, VfxOptions.FireIntervalMin, VfxOptions.FireIntervalMax);
            Fires++;
            return true;
        }

        /// <summary>
        /// Builds the tracer aim from the tendril's own fields: target = <c>m_targetPos</c>, forward =
        /// <c>m_sourcePos -> m_targetPos</c> (falling back to emission point -> target), speed = config.
        /// Returns false when no finite direction/target exists, so an unaimed tracer is never played.
        /// </summary>
        internal static bool TryBuildAim(in TendrilPose pose, VfxOptions options, out FxAim aim)
        {
            aim = default;

            Vec3Sample origin = pose.Origin;
            if (!origin.IsFinite || !pose.Target.IsFinite)
            {
                return false;
            }

            if (!pose.Source.TryDirectionTo(pose.Target, out Vec3Sample direction)
                && !origin.TryDirectionTo(pose.Target, out direction))
            {
                return false;
            }

            double distance = origin.DistanceTo(pose.Target);
            if (!(distance > 0.0) || double.IsNaN(distance) || double.IsInfinity(distance))
            {
                return false;
            }

            float speed = (float)ClampDouble(options.Speed, VfxOptions.SpeedMin, VfxOptions.SpeedMax);
            aim = new FxAim(
                pose.Target.X,
                pose.Target.Y,
                pose.Target.Z,
                direction.X,
                direction.Y,
                direction.Z,
                speed,
                (float)distance);

            return aim.IsFinite;
        }

        /// <summary>
        /// One-line explanation for a refused fire. The detail comes from the bus, which knows the
        /// runtime effect type and therefore which member was missing or not writable.
        /// </summary>
        private static string AimSkipMessage(string detail)
        {
            string reason = string.IsNullOrEmpty(detail)
                ? "the acquired FX effect does not expose a writable m_targetPos/m_forward"
                : detail;

            return "Tendril tracer skipped: " + reason + "; it cannot be aimed, so no tracer is played.";
        }

        /// <summary>
        /// One line per verdict. The two interop failures this plugin actually hit are kept apart - a load
        /// call whose shape is unusable is not "the FX API is missing", and a pool that refuses a real
        /// <c>GameObject</c> is not a load failure. The bus supplies bounded, type-level detail only.
        /// </summary>
        private static string FailReason(FxStatus status, string prefabName, string detail)
        {
            switch (status)
            {
                case FxStatus.ManagerUnavailable:
                    return "Tendril tracer skipped: the game FX manager is not available outside a level; cosmetics stay off until the next level.";
                case FxStatus.PrefabUnavailable:
                    return "Tendril tracer skipped: content prefab '" + prefabName + "' was not found; no effect is created and nothing else changes.";
                case FxStatus.ResourcesLoadUnavailable:
                    return "Tendril tracer skipped: Resources.Load(string, "
                        + UnityFxBus.Il2CppSystemTypeName
                        + ") could not produce a GameObject"
                        + DetailSuffix(detail)
                        + "; no effect is created.";
                case FxStatus.PoolCreateFailed:
                    return "Tendril tracer skipped: FX_Manager.CreatePool(GameObject) did not return a pool"
                        + DetailSuffix(detail)
                        + "; no effect is created.";
                default:
                    return "Tendril tracer skipped: the game FX API surface is unavailable in this build; no effect is created.";
            }
        }

        private static string DetailSuffix(string detail) =>
            string.IsNullOrEmpty(detail) ? string.Empty : " (" + detail + ")";

        internal static FxPlacement BuildPlacement(in TendrilPose pose)
        {
            Vec3Sample origin = pose.Origin;
            if (!origin.IsFinite)
            {
                return default;
            }

            if (pose.Source.TryDirectionTo(pose.Target, out Vec3Sample direction)
                || origin.TryDirectionTo(pose.Target, out direction))
            {
                return new FxPlacement(origin.X, origin.Y, origin.Z, direction.X, direction.Y, direction.Z, true);
            }

            return new FxPlacement(origin.X, origin.Y, origin.Z, 0f, 0f, 1f, false);
        }

        /// <summary>
        /// Bookkeeping lifetime. It never exceeds <see cref="VfxOptions.LifetimeMax"/> (which stays
        /// below the tracer prefab's own serialized life) and shrinks so a tracer aimed at a close
        /// target does not outlive its travel.
        /// </summary>
        internal static double EffectiveLifetime(in TendrilPose pose, VfxOptions options)
        {
            double lifetime = ClampDouble(options.LifetimeSeconds, VfxOptions.LifetimeMin, VfxOptions.LifetimeMax);

            if (options.Speed <= 0.0)
            {
                return lifetime;
            }

            Vec3Sample origin = pose.Origin;
            if (!origin.IsFinite || !pose.Target.IsFinite)
            {
                return lifetime;
            }

            double distance = origin.DistanceTo(pose.Target);
            if (!(distance > 0.0) || double.IsNaN(distance) || double.IsInfinity(distance))
            {
                return lifetime;
            }

            double travel = distance / options.Speed;
            if (travel < lifetime)
            {
                return Math.Max(TravelFloorSeconds, travel);
            }

            return lifetime;
        }

        private void ExpireLive(ScoutFxState state, double now)
        {
            for (int i = state.Live.Count - 1; i >= 0; i--)
            {
                if (now >= state.Live[i].ExpireAt)
                {
                    // Natural end: the pooled effect returns itself, so the handle is only dropped.
                    state.Live.RemoveAt(i);
                    Expired++;
                }
            }
        }

        /// <summary>Hands every in-flight effect of one Scout back to the pool and forgets the Scout.</summary>
        internal void Recycle(long scoutKey)
        {
            // The motes are released first: their emitter is owned by this plugin, so it has to go with the
            // Scout instead of waiting for a stale sweep.
            _motes.Recycle(scoutKey);

            if (!_scouts.TryGetValue(scoutKey, out ScoutFxState? state))
            {
                return;
            }

            Release(state);
            _scouts.Remove(scoutKey);
        }

        private void Release(ScoutFxState state)
        {
            for (int i = 0; i < state.Live.Count; i++)
            {
                object? effect = state.Live[i].Effect;
                if (effect != null)
                {
                    // The bus only returns entries the pool still lists as checked out, so an effect
                    // that ended naturally is never put back a second time.
                    if (_bus.Return(effect))
                    {
                        Returned++;
                    }
                }
            }

            state.Live.Clear();
            state.NextFireAt.Clear();
        }

        /// <summary>Disable switch, mode/config change, level change and unload all land here.</summary>
        internal void ReleaseAll()
        {
            foreach (ScoutFxState state in _scouts.Values)
            {
                Release(state);
            }

            _scouts.Clear();
            _bus.ReleasePools();
            _motes.ReleaseAll();
        }

        private void WarnOnce(string key, string message, Action<string>? logWarning)
        {
            if (_warned.Count >= MaxWarnKeys)
            {
                return;
            }

            if (_warned.Add(key))
            {
                logWarning?.Invoke(message);
            }
        }

        private static int ClampInt(int value, int min, int max)
        {
            return value < min ? min : (value > max ? max : value);
        }

        private static double ClampDouble(double value, double min, double max)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                return min;
            }

            return value < min ? min : (value > max ? max : value);
        }
    }
}
