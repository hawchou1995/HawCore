using System.Security.Cryptography;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;

namespace HawCore.WeaponStatCard;

/// <summary>Built-in settings registration, no extra native menu entry and no gameplay writes.</summary>
public sealed class WeaponStatCardRegistrar : IHawModule
{
    public void Register()
    {
        var module=HawSettings.Register("WeaponStatCard","武器数据卡（WeaponStatCard）","便捷功能",
            "在当前关卡原生装备选择器悬浮显示武器数据、独立置顶与排序。主武器、副武器分别比较；未知数据不参与评分，不切换装备或修改伤害、弹药。",
            defaultEnabled:true,restartRequired:false);
        var runtime=new WeaponCardSettingsRuntime(module,BepInEx.Logging.Logger.CreateLogSource("HawCore.WeaponStatCard"));
        try { runtime.Initialize(HawCorePlugin.Current); }
        catch { runtime.Dispose();throw; }
        HawSettings.OnUnload(runtime.Dispose);
    }
}

/// <summary>Coalesces weight edits/reloads onto the Unity main thread. No state I/O or polling on quiet frames.</summary>
internal sealed class WeaponCardSettingsRuntime : IDisposable
{
    private readonly HawModule module;
    private readonly ManualLogSource log;
    private readonly WeaponCardWeightConfig weightConfig=new();
    private readonly ConfigEntry<double>[] entries;
    private int dirty=1, revision, disposed;
    private readonly WeaponCardHookLifecycle lifecycle=new();
    private bool invalidReported, quarantineReported;
    private HawCorePlugin? plugin;
    private WeaponCardSettingsDriver? driver;
    private WeaponCardState? state;
    private string? statePath;

    internal WeaponCardSettingsRuntime(HawModule module,ManualLogSource log)
    {
        this.module=module;this.log=log;
        const string section="评分权重";
        const string guidance="相对权重，可为0；至少一项大于0，自动归一化。无效组合恢复上次有效设置。";
        entries=new[]
        {
            module.Config.Bind(section,"普通 DPS 权重",30d,"理论持续射击伤害，不计换弹。"+guidance),
            module.Config.Bind(section,"标准弱点 DPS 权重",30d,"统一游戏精准倍率基准，不涉及特定敌人弱点。"+guidance),
            module.Config.Bind(section,"弹匣总伤害权重",15d,"一次满弹匣可发射的总伤害。"+guidance),
            module.Config.Bind(section,"20% 补给效率权重",15d,"名义资源包补给占最大携弹比例。"+guidance),
            module.Config.Bind(section,"单次扳机伤害权重",10d,"一次扳机完整冲量伤害，包括适用弹丸和连发。"+guidance),
        };
    }

    internal void Initialize(HawCorePlugin? owner)
    {
        plugin=owner;
        module.EnabledChanged+=OnEnabled;
        foreach(var entry in entries) entry.SettingChanged+=OnWeight;
        // Offline registration/tests can inspect the module without creating any IL2CPP object.
        if(owner==null)return;
        driver=owner.AddComponent<WeaponCardSettingsDriver>();
        driver.Attach(this);
    }

    private void OnEnabled(bool _) => MarkDirty();
    private void OnWeight(object? sender,EventArgs args) => MarkDirty();
    private void MarkDirty()
    {
        if(Volatile.Read(ref disposed)!=0)return;
        Interlocked.Increment(ref revision);Interlocked.Exchange(ref dirty,1);
    }
    private double[] ReadWeights()=>entries.Select(entry=>entry.Value).ToArray();

    internal void Drain()
    {
        if(Volatile.Read(ref disposed)!=0||Interlocked.Exchange(ref dirty,0)==0)return;
        try
        {
            int observed=Volatile.Read(ref revision);
            double[] values=ReadWeights();
            if(observed!=Volatile.Read(ref revision)){Interlocked.Exchange(ref dirty,1);return;}
            if(weightConfig.TryAccept(values,out bool changed))
            {
                invalidReported=false;
                if(changed)lifecycle.WeightsChanged();
            }
            else
            {
                if(!invalidReported){invalidReported=true;Warn("无效评分权重，保留上次有效设置。");}
                // A concurrent new edit wins; otherwise restore only this module's five config entries, once.
                if(observed==Volatile.Read(ref revision)&&ReadWeights().SequenceEqual(values)) RestoreWeights(observed,values);
            }

            // One explicit dirty snapshot means at most one transition attempt. Failure leaves the feature gate
            // inactive; the persisted user preference stays intact, and only the next explicit edit can retry.
            var outcome=lifecycle.Apply(module.Active,Install,WeaponPickerHooks.SetEnabled,WeaponPickerHooks.RefreshWeights,WeaponPickerHooks.Uninstall,()=>WeaponPickerHooks.IsQuarantined);
            if(outcome==WeaponCardHookResult.Quarantined)
            {
                if(!quarantineReported)
                {
                    quarantineReported=true;
                    ReportFailure("武器数据卡运行时已隔离；原生恢复/卸载未确认，需要重启游戏。设置开关仅代表保存偏好。");
                }
            }
            else if(outcome!=WeaponCardHookResult.Applied)
                ReportFailure($"运行时未激活（{outcome}）。设置开关仅代表保存偏好，可修改权重或切换开关后重试。");
        }
        catch(Exception error)
        {
            if(lifecycle.Touched&&!lifecycle.Shutdown(WeaponPickerHooks.SetEnabled,WeaponPickerHooks.Uninstall))
                ReportFailure("异常后的数据卡清理未确认。");
            ReportFailure("数据卡设置应用失败，运行时未激活："+error.GetType().Name+"。可重新启用模块重试。");
        }
    }

    private bool Install()
    {
        var owner=plugin;
        if(owner==null)return false;
        if(state==null)
        {
            if(string.IsNullOrWhiteSpace(Paths.ConfigPath))throw new InvalidOperationException("Profile config path unavailable.");
            // ProfileStore intentionally ignores dot-prefix directories: internal pin state is not an editable config.
            statePath=Path.Combine(Path.GetFullPath(Paths.ConfigPath),".HawCore","WeaponStatCard.json");
            state=WeaponCardState.Load(statePath);
            if(!state.CanSave)Warn("置顶/排序配置无法确认，将仅保留会话内操作，不覆盖原文件。");
        }
        return WeaponPickerHooks.Install(owner,log,state,weightConfig.Weights,statePath!,true);
    }

    private static string? TryFileHash(string path)
    {
        try { return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))); }
        catch { return null; }
    }

    private void RestoreWeights(int observed,double[] invalidValues)
    {
        try
        {
            // The core config poller remembers the loaded stamp. Do not overwrite a revision it has not loaded.
            // Hash checks immediately before Save are best effort for noncooperating external writers, not a guarantee.
            string path=module.Config.ConfigFilePath;
            bool stableBefore=!module.HasFileChanged();
            string? oldHash=stableBefore?TryFileHash(path):null;
            if(observed!=Volatile.Read(ref revision)||!ReadWeights().SequenceEqual(invalidValues))return;
            bool save=module.Config.SaveOnConfigSet;
            module.Config.SaveOnConfigSet=false;
            try
            {
                for(int i=0;i<entries.Length;i++)if(entries[i].Value!=weightConfig.Raw[i]) entries[i].Value=weightConfig.Raw[i];
                int restored=Volatile.Read(ref revision);
                bool currentMatches=ReadWeights().SequenceEqual(weightConfig.Raw);
                bool stableStamp=stableBefore&&!module.HasFileChanged();
                bool stableHash=oldHash!=null&&string.Equals(oldHash,TryFileHash(path),StringComparison.Ordinal);
                bool sameRevision=restored==Volatile.Read(ref revision);
                if(WeaponCardWeightConfig.MayRestoreOnDisk(sameRevision,currentMatches,stableStamp,stableHash))
                {
                    module.Config.Save();
                    module.CaptureFileStamp();
                }
                else Warn("权重文件可能有未加载的外部修改；仅保留有效内存权重，不覆盖磁盘文件。");
            }
            finally{module.Config.SaveOnConfigSet=save;}
        }
        catch(Exception error){Warn("恢复权重文件失败，运行时仍使用上次有效值："+error.GetType().Name);}
    }

    private void Warn(string message){try{log.LogWarning("[WeaponStatCard] "+message);}catch{}}
    private static void ReportFailure(string message)=>HawSettings.ReportError("[WeaponStatCard] "+message);
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        module.EnabledChanged-=OnEnabled;
        foreach(var entry in entries)entry.SettingChanged-=OnWeight;
        if(lifecycle.Touched&&!lifecycle.Shutdown(WeaponPickerHooks.SetEnabled,WeaponPickerHooks.Uninstall))
            ReportFailure("关闭时数据卡清理未确认，已禁用交互。");
        var old=driver;driver=null;
        if(!ReferenceEquals(old,null))
        {
            old.Detach();
            try { UnityEngine.Object.Destroy(old); }catch(Exception error){Warn("设置驱动卸载失败："+error.GetType().Name);}
        }
        plugin=null;state=null;statePath=null;
    }
}

// Native injected callback only schedules lightweight managed settings updates; zero file reads on non-dirty frames.
public sealed class WeaponCardSettingsDriver : MonoBehaviour
{
    private WeaponCardSettingsRuntime? runtime;
    public WeaponCardSettingsDriver(IntPtr pointer):base(pointer){}
    [HideFromIl2Cpp] internal void Attach(WeaponCardSettingsRuntime value)=>runtime=value;
    [HideFromIl2Cpp] internal void Detach()=>runtime=null;
    private void Update()=>runtime?.Drain();
}
