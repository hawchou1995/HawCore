namespace HawCore.WeaponStatCard;

internal enum WeaponCardHookResult { Applied, InstallFailed, EnableFailed, DisableFailed, RefreshFailed, CleanupFailed, Quarantined }

/// <summary>Transitions on explicit settings work only. Uncertain native ownership is quarantined until restart.</summary>
internal sealed class WeaponCardHookLifecycle
{
    internal bool Installed {get;private set;}
    internal bool Running {get;private set;}
    internal bool Touched {get;private set;}
    internal bool PendingRefresh {get;private set;}
    internal bool CleanupPending {get;private set;}
    internal bool Quarantined {get;private set;}
    private bool shutdownAttempted;
    internal void WeightsChanged()=>PendingRefresh=true;

    private static bool Attempt(Func<bool> action){try{return action();}catch{return false;}}
    private WeaponCardHookResult Quarantine()
    {
        Quarantined=CleanupPending=Touched=true;
        Running=false;
        return WeaponCardHookResult.Quarantined;
    }
    private bool NativeQuarantined(Func<bool>? query)
    {
        if(Quarantined)return true;
        try {return query?.Invoke()==true;}
        catch {return true;}
    }
    // False disables the UI feature gate but does not prove native cleanup. Never retry.
    private bool Disable(Func<bool,bool> setEnabled)
    {
        Running=false;
        if(Attempt(()=>setEnabled(false)))return true;
        Quarantine();return false;
    }
    private bool Uninstall(Action uninstall)
    {
        Running=Installed=false;
        if(!Touched)return true;
        try { uninstall();Touched=CleanupPending=false;return true; }
        catch { Quarantine();return false; }
    }
    internal WeaponCardHookResult Apply(bool wanted,Func<bool> install,Func<bool,bool> setEnabled,Func<bool> refresh,Action uninstall,Func<bool>? isQuarantined=null)
    {
        if(Quarantined||shutdownAttempted)return WeaponCardHookResult.Quarantined;
        if(NativeQuarantined(isQuarantined))return Quarantine();
        if(!wanted)
            return Installed&&Running&&!Disable(setEnabled)?WeaponCardHookResult.Quarantined:WeaponCardHookResult.Applied;
        if(!Installed)
        {
            Touched=true;
            bool installed=Attempt(install);
            if(NativeQuarantined(isQuarantined))return Quarantine();
            if(!installed)
                return Uninstall(uninstall)?WeaponCardHookResult.InstallFailed:WeaponCardHookResult.Quarantined;
            Installed=Running=true;PendingRefresh=false;
            return WeaponCardHookResult.Applied;
        }
        if(!Running)
        {
            bool enabled=Attempt(()=>setEnabled(true));
            if(NativeQuarantined(isQuarantined))return Quarantine();
            if(!enabled)return Disable(setEnabled)?WeaponCardHookResult.EnableFailed:WeaponCardHookResult.Quarantined;
            Running=true;
        }
        if(PendingRefresh)
        {
            bool refreshed=Attempt(refresh);
            if(NativeQuarantined(isQuarantined))return Quarantine();
            if(!refreshed)return Disable(setEnabled)?WeaponCardHookResult.RefreshFailed:WeaponCardHookResult.Quarantined;
            PendingRefresh=false;
        }
        return WeaponCardHookResult.Applied;
    }
    internal bool Shutdown(Func<bool,bool> setEnabled,Action uninstall)
    {
        if(shutdownAttempted)return !Touched;
        shutdownAttempted=true;
        // In quarantine never attempt to enable or repeat a failing disable. One final teardown only.
        bool disabled=Quarantined||!Installed||Disable(setEnabled);
        bool removed=Uninstall(uninstall);
        return disabled&&removed;
    }
}