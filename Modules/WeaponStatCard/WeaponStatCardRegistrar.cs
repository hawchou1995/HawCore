using System.Diagnostics;
using System.Globalization;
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
    private const string Section="评分权重";
    private static readonly string[] AxisWeightKeys=
    {
        "普通 DPS 评分权重","精准倍率评分权重","满弹总伤害评分权重","20% 补给效率评分权重",
        "单次扳机伤害评分权重","有效射程评分权重","硬直 DPS 评分权重","换弹效率评分权重",
    };
    private static readonly string[] AxisSwitchKeys=
    {
        "启用普通 DPS 评分","启用精准倍率评分","启用满弹总伤害评分","启用 20% 补给效率评分",
        "启用单次扳机伤害评分","启用有效射程评分","启用硬直 DPS 评分","启用换弹效率评分",
    };
    private static readonly string[] LegacyWeightKeys=
    {
        "普通 DPS 权重","标准弱点 DPS 权重","弹匣总伤害权重","20% 补给效率权重","单次扳机伤害权重",
    };
    private static readonly double[] LegacyWeightDefaults={30d,30d,15d,15d,10d};
    private readonly HawModule module;
    private readonly ManualLogSource log;
    private readonly WeaponCardWeightConfig weightConfig=new();
    private readonly ConfigEntry<double>[] axisEntries;
    private readonly ConfigEntry<bool>[] axisSwitches;
    private int dirty=1, revision, disposed;
    private readonly WeaponCardHookLifecycle lifecycle=new();
    private bool axisInvalidReported, quarantineReported;
    private HawCorePlugin? plugin;
    private WeaponCardSettingsDriver? driver;
    private WeaponCardState? state;
    private string? statePath;

    internal WeaponCardSettingsRuntime(HawModule module,ManualLogSource log)
    {
        this.module=module;this.log=log;
        double[] axisDefaults=ReadAxisDefaults(module.Config.ConfigFilePath);
        // New keys are the only visible settings. Binding must not silently write migrated defaults to disk:
        // the old keys stay as unbound orphaned entries so BepInEx preserves them for rollback.
        bool saveOnConfigSet=module.Config.SaveOnConfigSet;
        module.Config.SaveOnConfigSet=false;
        try
        {
            const string axisGuidance="相对权重，可为0；启用 5–8 项且启用项至少一项大于0，自动归一化。无效组合恢复上次有效设置。";
            axisEntries=new[]
            {
                module.Config.Bind(Section,AxisWeightKeys[0],axisDefaults[0],"八维综合评分：理论持续射击伤害，不计换弹。"+axisGuidance),
                module.Config.Bind(Section,AxisWeightKeys[1],axisDefaults[1],"八维综合评分：精准倍率，取代标准弱点 DPS 计分。"+axisGuidance),
                module.Config.Bind(Section,AxisWeightKeys[2],axisDefaults[2],"八维综合评分：100% 总携弹全中非弱点总伤害。"+axisGuidance),
                module.Config.Bind(Section,AxisWeightKeys[3],axisDefaults[3],"八维综合评分：20% 资源包补给占最大携弹比例。"+axisGuidance),
                module.Config.Bind(Section,AxisWeightKeys[4],axisDefaults[4],"八维综合评分：单次扳机完整冲量伤害。"+axisGuidance),
                module.Config.Bind(Section,AxisWeightKeys[5],axisDefaults[5],"八维综合评分：同池射程范围全域平均伤害保留率。"+axisGuidance),
                module.Config.Bind(Section,AxisWeightKeys[6],axisDefaults[6],"八维综合评分：普通 DPS 乘以硬直倍率。"+axisGuidance),
                module.Config.Bind(Section,AxisWeightKeys[7],axisDefaults[7],"八维综合评分：弹匣名义射击时长占射击与换弹总时长比例。"+axisGuidance),
            };
            const string switchGuidance="启用该评分维度；至少启用 5 项、至多 8 项。关闭项留空且不计分。";
            axisSwitches=new[]
            {
                module.Config.Bind(Section,AxisSwitchKeys[0],true,switchGuidance),
                module.Config.Bind(Section,AxisSwitchKeys[1],true,switchGuidance),
                module.Config.Bind(Section,AxisSwitchKeys[2],true,switchGuidance),
                module.Config.Bind(Section,AxisSwitchKeys[3],true,switchGuidance),
                module.Config.Bind(Section,AxisSwitchKeys[4],true,switchGuidance),
                module.Config.Bind(Section,AxisSwitchKeys[5],true,switchGuidance),
                module.Config.Bind(Section,AxisSwitchKeys[6],true,switchGuidance),
                module.Config.Bind(Section,AxisSwitchKeys[7],true,switchGuidance),
            };
        }
        finally{module.Config.SaveOnConfigSet=saveOnConfigSet;}
    }

    /// <summary>New keys win when already on disk; a legacy-only cfg is read once only to seed migrated defaults.</summary>
    private static double[] ReadAxisDefaults(string? path)
    {
        if(HasAnyAxisKeyOnDisk(path)) return WeaponCardWeightConfig.DefaultAxisRaw.ToArray();
        return WeaponCardWeightConfig.MigrateLegacy(ReadLegacyWeights(path));
    }

    private static bool HasAnyAxisKeyOnDisk(string? path)
    {
        try
        {
            if(string.IsNullOrEmpty(path)||!File.Exists(path))return false;
            return ReadSection(path).Any(pair=>Array.IndexOf(AxisWeightKeys,pair.Key)>=0||Array.IndexOf(AxisSwitchKeys,pair.Key)>=0);
        }
        catch{}
        return false;
    }

    private static double[]? ReadLegacyWeights(string? path)
    {
        try
        {
            if(string.IsNullOrEmpty(path)||!File.Exists(path))return null;
            var values=LegacyWeightDefaults.ToArray();
            bool any=false;
            foreach(var pair in ReadSection(path))
            {
                int index=Array.IndexOf(LegacyWeightKeys,pair.Key);
                if(index<0)continue;
                if(!double.TryParse(pair.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out double value))return null;
                values[index]=value;
                any=true;
            }
            return any?values:null;
        }
        catch{return null;}
    }

    private static IEnumerable<(string Key,string Value)> ReadSection(string path)
    {
        bool inSection=false;
        foreach(var rawLine in File.ReadAllLines(path))
        {
            var line=rawLine.Trim();
            if(line.Length==0||line[0]=='#'||line[0]==';')continue;
            if(line[0]=='['&&line[line.Length-1]==']')
            {
                inSection=string.Equals(line.Substring(1,line.Length-2).Trim(),Section,StringComparison.Ordinal);
                continue;
            }
            if(!inSection)continue;
            int equals=line.IndexOf('=');
            if(equals<0)continue;
            string value=line.Substring(equals+1).Trim();
            int comment=value.IndexOfAny(new[]{'#',';'});
            if(comment>=0)value=value.Substring(0,comment).Trim();
            yield return (line.Substring(0,equals).Trim(),value);
        }
    }

    internal void Initialize(HawCorePlugin? owner)
    {
        plugin=owner;
        module.EnabledChanged+=OnEnabled;
        foreach(var entry in axisEntries) entry.SettingChanged+=OnWeight;
        foreach(var entry in axisSwitches) entry.SettingChanged+=OnWeight;
        // Offline registration/tests can inspect the module without creating any IL2CPP object.
        if(owner==null)return;
        HawSettings.OnUnload(ReadableFontCache.Release);
        PrewarmFont();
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
    private double[] ReadAxisWeights()=>axisEntries.Select(entry=>entry.Value).ToArray();
    private bool[] ReadAxisEnabled()=>axisSwitches.Select(entry=>entry.Value).ToArray();

    private void PrewarmFont()
    {
        bool ok=ReadableFontCache.EnsurePrewarm(module.Active,out bool attempted,out string stage,out long ticks);
        if(!attempted)return;
        double ms=ticks*1000d/Stopwatch.Frequency;
        try{log.LogInfo($"[WeaponCardDiag] stage=font-prewarm ok={(ok?1:0)} path={stage} ms={ms:0.00}");}catch{}
    }

    internal void Drain()
    {
        if(Volatile.Read(ref disposed)!=0||Interlocked.Exchange(ref dirty,0)==0)return;
        try
        {
            PrewarmFont();
            int observed=Volatile.Read(ref revision);
            double[] values=ReadAxisWeights();
            bool[] flags=ReadAxisEnabled();
            if(observed!=Volatile.Read(ref revision)){Interlocked.Exchange(ref dirty,1);return;}
            if(weightConfig.TryAcceptAxes(values,flags,out bool changed))
            {
                axisInvalidReported=false;
                if(changed)lifecycle.WeightsChanged();
            }
            else
            {
                if(!axisInvalidReported){axisInvalidReported=true;Warn("无效评分权重或维度开关，保留上次有效设置。");}
                // A concurrent new edit wins; otherwise restore only this module's sixteen config entries, once.
                if(observed==Volatile.Read(ref revision)&&ReadAxisWeights().SequenceEqual(values)&&ReadAxisEnabled().SequenceEqual(flags))
                    RestoreAxes(observed,values,flags);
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

    private void RestoreAxes(int observed,double[] invalidWeights,bool[] invalidFlags)
    {
        try
        {
            // The core config poller remembers the loaded stamp. Do not overwrite a revision it has not loaded.
            // Hash checks immediately before Save are best effort for noncooperating external writers, not a guarantee.
            string path=module.Config.ConfigFilePath;
            bool stableBefore=!module.HasFileChanged();
            string? oldHash=stableBefore?TryFileHash(path):null;
            if(observed!=Volatile.Read(ref revision)
                ||!ReadAxisWeights().SequenceEqual(invalidWeights)||!ReadAxisEnabled().SequenceEqual(invalidFlags))return;
            bool save=module.Config.SaveOnConfigSet;
            module.Config.SaveOnConfigSet=false;
            try
            {
                for(int i=0;i<axisEntries.Length;i++)if(axisEntries[i].Value!=weightConfig.AxisRaw[i]) axisEntries[i].Value=weightConfig.AxisRaw[i];
                for(int i=0;i<axisSwitches.Length;i++)if(axisSwitches[i].Value!=weightConfig.AxisEnabled[i]) axisSwitches[i].Value=weightConfig.AxisEnabled[i];
                int restored=Volatile.Read(ref revision);
                bool currentMatches=ReadAxisWeights().SequenceEqual(weightConfig.AxisRaw)
                    &&ReadAxisEnabled().SequenceEqual(weightConfig.AxisEnabled);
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
        foreach(var entry in axisEntries)entry.SettingChanged-=OnWeight;
        foreach(var entry in axisSwitches)entry.SettingChanged-=OnWeight;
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
