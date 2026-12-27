using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using BepInEx.Configuration;
using BepInEx.Logging;

namespace HawCore;

// Global, per-user module registry and configuration. Files live outside the game profile in
// %USERPROFILE%/AppData/LocalLow/GTFO_HawCore/<id>.cfg, so every Gale profile shares them.
// Only the module's own <id>.cfg is ever read or written.
public static class HawSettings
{
    public const string Section = "模组管理";
    public const string EnabledKey = "启用模组";
    public const string LegacySection = "HawCore";
    public const string LegacyEnabledKey = "Enabled";
    private const string EnabledDescriptionRestart = "启用此模组。切换总开关需重启游戏。多数其他设置保存后自动应用。";
    private const string EnabledDescriptionInstant = "启用此模组。总开关即时生效。";
    private const string FolderName = "GTFO_HawCore";
    private const int MaxRecordedErrors = 200;

    private static readonly object Gate = new();
    private static readonly List<HawModule> modules = new();
    private static readonly List<Action> unloadActions = new();
    private static readonly List<string> errors = new();
    private static readonly ManualLogSource Log = Logger.CreateLogSource("HawCore");
    private static string? rootOverride;
    private static bool initialized;

    // Registered modules in registration order; discovery registration therefore follows the
    // registrars' full type name order. Returns a snapshot so callers cannot mutate the registry.
    public static IReadOnlyList<HawModule> Modules
    {
        get
        {
            lock (Gate)
            {
                return modules.ToArray();
            }
        }
    }

    public static string Root
    {
        get
        {
            var overridden = Volatile.Read(ref rootOverride);
            if (!string.IsNullOrEmpty(overridden))
            {
                return overridden!;
            }

            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(userProfile))
            {
                userProfile = Environment.GetEnvironmentVariable("USERPROFILE") ?? string.Empty;
            }

            var baseDir = string.IsNullOrEmpty(userProfile)
                ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                : Path.Combine(userProfile, "AppData", "LocalLow");
            return Path.Combine(baseDir, FolderName);
        }
    }

    public static HawModule Register(string id, string name, string category, string description, bool defaultEnabled, bool restartRequired = true)
    {
        if (!IsValidId(id))
        {
            throw new ArgumentException("Module id must be a non-empty file-name-safe identifier without path separators.", nameof(id));
        }

        name ??= id;
        category ??= string.Empty;
        description ??= string.Empty;

        lock (Gate)
        {
            foreach (var existing in modules)
            {
                if (string.Equals(existing.Id, id, StringComparison.Ordinal))
                {
                    // Idempotent: the first registration owns the entry and its config file.
                    return existing;
                }
            }

            var root = Root;
            var path = Path.Combine(root, id + ".cfg");
            ConfigFile config;
            ConfigEntry<bool> enabledEntry;
            try
            {
                Directory.CreateDirectory(root);
                // Backward compatibility: an existing [HawCore] Enabled value seeds the new
                // [模组管理] 启用模组 key. BepInEx keeps the old section in the file untouched on Save.
                var initialDefault = TryReadLegacyEnabled(path, out var legacyEnabled) ? legacyEnabled : defaultEnabled;
                config = new ConfigFile(path, true);
                enabledEntry = config.Bind(Section, EnabledKey, initialDefault, restartRequired ? EnabledDescriptionRestart : EnabledDescriptionInstant);
                config.Save();
            }
            catch (Exception ex)
            {
                var message = $"[HawCore] module '{id}' config initialization failed: {ex.GetType().Name}: {ex.Message}";
                ReportError(message);
                throw new InvalidOperationException(message, ex);
            }

            var module = new HawModule(id, name, category, description, restartRequired, config, enabledEntry);
            module.CaptureFileStamp();
            modules.Add(module);
            return module;
        }
    }

    // Cleanup callbacks registered here run in reverse registration order during Shutdown.
    public static void OnUnload(Action action)
    {
        if (action == null)
        {
            throw new ArgumentNullException(nameof(action));
        }

        lock (Gate)
        {
            unloadActions.Add(action);
        }
    }

    // Main-thread polling entry: reloads any module config file that changed on disk.
    internal static void Poll()
    {
        HawModule[] snapshot;
        lock (Gate)
        {
            snapshot = modules.ToArray();
        }

        foreach (var module in snapshot)
        {
            try
            {
                if (module.HasFileChanged())
                {
                    module.ReloadFromDisk();
                }
            }
            catch (Exception ex)
            {
                ReportError($"[HawCore] module '{module.Id}' config poll failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    internal static void Initialize()
    {
        Initialize(typeof(HawSettings).Assembly);
    }

    // Discovers and runs IHawModule registrars from the given assembly, sorted by full type name.
    // Each registrar is isolated: a constructor or Register failure is logged and the next one runs.
    internal static void Initialize(Assembly registrarAssembly)
    {
        if (registrarAssembly == null)
        {
            throw new ArgumentNullException(nameof(registrarAssembly));
        }

        lock (Gate)
        {
            if (initialized)
            {
                return;
            }

            initialized = true;
        }

        Type[] types;
        try
        {
            types = registrarAssembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            var loaded = new List<Type>();
            foreach (var candidate in ex.Types)
            {
                if (candidate != null)
                {
                    loaded.Add(candidate);
                }
            }

            ReportError($"[HawCore] module discovery could not load every type in {registrarAssembly.GetName().Name}: {ex.Message}");
            types = loaded.ToArray();
        }
        catch (Exception ex)
        {
            ReportError($"[HawCore] module discovery failed for {registrarAssembly.GetName().Name}: {ex.GetType().Name}: {ex.Message}");
            return;
        }

        var registrars = new List<Type>();
        foreach (var type in types)
        {
            if (IsRegistrar(type))
            {
                registrars.Add(type);
            }
        }

        registrars.Sort((a, b) => string.CompareOrdinal(a.FullName, b.FullName));
        foreach (var type in registrars)
        {
            try
            {
                var registrar = (IHawModule)Activator.CreateInstance(type)!;
                registrar.Register();
            }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException invocation && invocation.InnerException != null ? invocation.InnerException : ex;
                ReportError($"[HawCore] module registrar '{type.FullName}' failed: {inner.GetType().Name}: {inner.Message}");
            }
        }
    }

    // Runs registered cleanup callbacks in reverse order, isolating failures, then clears the
    // registry so the next Initialize re-reads persisted Enabled values as fresh initial state.
    internal static void Shutdown()
    {
        Action[] actions;
        lock (Gate)
        {
            actions = unloadActions.ToArray();
            unloadActions.Clear();
        }

        for (var i = actions.Length - 1; i >= 0; i--)
        {
            try
            {
                actions[i]();
            }
            catch (Exception ex)
            {
                ReportError($"[HawCore] unload callback #{i} failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        lock (Gate)
        {
            modules.Clear();
            initialized = false;
        }
        SettingsUI.SettingsUiCustomRegistry.Clear();
    }

    internal static IReadOnlyList<string> Errors
    {
        get
        {
            lock (Gate)
            {
                return errors.ToArray();
            }
        }
    }

    internal static void ReportError(string message)
    {
        try
        {
            lock (Gate)
            {
                if (errors.Count >= MaxRecordedErrors)
                {
                    errors.RemoveAt(0);
                }

                errors.Add(message);
            }
        }
        catch
        {
            // Error recording must never throw into module or polling code.
        }

        try
        {
            Log.LogError(message);
        }
        catch
        {
            // Logging is best-effort.
        }
    }

    // Test isolation: point Root at a scratch directory; production always derives Root from the user profile.
    internal static void UseRootForTests(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new ArgumentException("A scratch root path is required.", nameof(root));
        }

        Volatile.Write(ref rootOverride, Path.GetFullPath(root));
    }

    internal static void ResetForTests()
    {
        lock (Gate)
        {
            modules.Clear();
            unloadActions.Clear();
            errors.Clear();
            initialized = false;
            rootOverride = null;
        }
        SettingsUI.SettingsUiCustomRegistry.Clear();
    }

    // Reads the pre-rename master switch ([HawCore] Enabled) straight from the file before
    // BepInEx binds any entry, because ConfigFile only exposes entries after Bind. The legacy
    // section is never rewritten or removed; it is only consulted when the new key is absent.
    private static bool TryReadLegacyEnabled(string path, out bool value)
    {
        value = false;
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            string? section = null;
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith(";", StringComparison.Ordinal))
                {
                    continue;
                }

                if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal))
                {
                    section = line.Substring(1, line.Length - 2).Trim();
                    continue;
                }

                if (!string.Equals(section, LegacySection, StringComparison.Ordinal))
                {
                    continue;
                }

                var equals = line.IndexOf('=');
                if (equals < 0)
                {
                    continue;
                }

                var key = line.Substring(0, equals).Trim();
                if (!string.Equals(key, LegacyEnabledKey, StringComparison.Ordinal))
                {
                    continue;
                }

                var rawValue = line.Substring(equals + 1).Trim();
                var comment = rawValue.IndexOf('#');
                if (comment >= 0)
                {
                    rawValue = rawValue.Substring(0, comment).Trim();
                }

                return bool.TryParse(rawValue, out value);
            }
        }
        catch
        {
            // A malformed or unreadable legacy file simply falls back to the caller's default.
        }

        value = false;
        return false;
    }

    private static bool IsRegistrar(Type? type)
    {
        if (type == null || !type.IsClass || type.IsAbstract || type.IsGenericTypeDefinition)
        {
            return false;
        }

        if (!typeof(IHawModule).IsAssignableFrom(type))
        {
            return false;
        }

        return type.GetConstructor(BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null) != null;
    }

    private static bool IsValidId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || !string.Equals(id, id!.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        if (id == "." || id == ".." || id.IndexOf("..", StringComparison.Ordinal) >= 0)
        {
            return false;
        }

        if (id.IndexOf('/') >= 0 || id.IndexOf('\\') >= 0)
        {
            return false;
        }

        return id.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }
}
