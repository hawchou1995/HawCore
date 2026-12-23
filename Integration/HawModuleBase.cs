using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;

namespace HawCore;

// Optional convenience base for module implementations (it does not derive from BepInEx BasePlugin).
// Lifecycle wiring stays explicit in the module registrar: call Load() when module.Active and use
// HawSettings.OnUnload(() => instance.Unload()) for cleanup.
public abstract class HawModuleBase
{
    protected HawModuleBase(HawModule module)
    {
        if (module == null)
        {
            throw new ArgumentNullException(nameof(module));
        }

        Config = module.Config;
        Log = BepInEx.Logging.Logger.CreateLogSource("HawCore." + module.Id);
    }

    public ConfigFile Config { get; }

    public ManualLogSource Log { get; }

    public T AddComponent<T>() where T : Component
    {
        var plugin = HawCorePlugin.Current;
        if (plugin == null)
        {
            throw new InvalidOperationException("HawCore plugin is not loaded; cannot add component " + typeof(T).Name + ".");
        }

        return plugin.AddComponent<T>();
    }

    public abstract void Load();

    public virtual bool Unload() => true;
}
