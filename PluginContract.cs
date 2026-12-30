namespace HawCore;

// Single source of the HawCore plugin identity: the BepInPlugin attribute, the loader log and the
// Thunderstore manifest all read these constants.
public static class HawPluginInfo
{
    public const string Guid = "HawChow.HawCore";
    public const string Name = "HawCore";
    public const string Version = "1.3.25";
}

// The plugin lifecycle kept free of BepInEx so the headless suite can exercise load / new round /
// unload without a running game. The BepInEx entry only forwards its calls and logs their lines.
public sealed class HawPluginLifecycle
{
    private HawCoreService? service;

    public bool Loaded => service != null;

    public HawCoreService? Service => service;

    public string Load() => LoadForHost(false);

    public string LoadForHost(bool isHost)
    {
        service = new HawCoreService(isHost, new HawVersion(Protocol.Version, 0), default);
        return $"[{HawPluginInfo.Name}] loaded {HawPluginInfo.Name} {HawPluginInfo.Version} (guid={HawPluginInfo.Guid}, protocol={Protocol.Version})";
    }

    public void SetHostRole(bool isHost)
    {
        if (service != null && service.IsHost != isHost)
        {
            service.SetHostRole(isHost);
            service.StartNewRound(service.CurrentRound);
        }
    }

    public string BeginRound(string round)
    {
        if (service == null)
        {
            return $"[{HawPluginInfo.Name}] round '{round}' ignored: plugin is not loaded";
        }

        service.StartNewRound(new RoundId(round ?? string.Empty));
        return $"[{HawPluginInfo.Name}] round {round} started; sequence and health cache reset";
    }

    public string Unload()
    {
        service = null;
        return $"[{HawPluginInfo.Name}] unloaded {HawPluginInfo.Name} {HawPluginInfo.Version}";
    }
}
