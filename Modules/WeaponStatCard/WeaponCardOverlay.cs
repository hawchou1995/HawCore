using BepInEx;
using BepInEx.Logging;
using System.Diagnostics;
using CellMenu;
using Il2CppInterop.Runtime.Attributes;
using Player;
using UnityEngine;
using NativeRows=Il2CppSystem.Collections.Generic.List<CellMenu.iScrollWindowContent>;

namespace HawCore.WeaponStatCard;

/// <summary>Noninteractive weapon hover card and popup-local controls. Never selects a gear item.</summary>
internal sealed partial class WeaponCardOverlay : MonoBehaviour
{
    public WeaponCardOverlay(IntPtr ptr):base(ptr){}
    internal sealed record Entry(CM_InventorySlotItem Item,int Ordinal,nint GearPointer,uint Checksum,WeaponStatCardData? Data)
    {
        internal WeaponCardRow? Row => Data==null?null:new(Data.StableId,Data.GameplayId,Data.Slot,Data.Metrics,Ordinal,Data.ComparisonModel){Extra=Data.Extra};
    }
    internal sealed class Opening(CM_PlayerLobbyBar bar,CM_PageLoadout page,WeaponCardScope scope)
    {
        internal readonly CM_PlayerLobbyBar Bar=bar;internal readonly CM_PageLoadout Page=page;internal readonly WeaponCardScope Scope=scope;
        internal Entry[] Entries=Array.Empty<Entry>();internal nint Window;internal bool MetricApplied;internal bool SortRejected;
    }
    private sealed record RowHit(Entry Entry,WeaponUiRect Row,WeaponUiRect Star,bool Hovered,bool StarInteractive);
    private sealed record MenuHit(WeaponControl Control,WeaponUiRect Rect,string Label);
    private sealed record Frame(WeaponUiRect Screen,WeaponUiRect Clip,WeaponUiRect Info,WeaponSortRects Controls,RowHit[] Rows,MenuHit[] Menu,float X,float Y,bool CursorValid,bool HeaderInteractive,bool MenuInteractive,long Epoch=0);
    private ManualLogSource? logger;private WeaponCardState? state;private WeaponCardWeights? weights;private string statePath="";
    private bool featureEnabled,stopped,readOnlyPopup,closingLifecycle,lastDisableOk=true;private HashSet<string> uniqueIds=new(StringComparer.Ordinal);private Dictionary<nint,Entry> entryByPtr=new();private readonly HashSet<nint> layoutSeen=new();private readonly HashSet<nint> topHover=new();private long generation;private Opening? pending;private Opening? active;private CM_ScrollWindow? window;
    private readonly WeaponPressGate press=new();private WeaponControlKind menu;private string status="";
    private IReadOnlyDictionary<(int Slot,string StableId),WeaponCardRating> ratings=new Dictionary<(int,string),WeaponCardRating>();
    private int layoutFrame=-1;private float layoutScroll=float.NaN;private Frame? layout;private int pendingFrames;private float pendingDeadline,pendingNextRead;private int diagnosticBudget=18;private int geometryStamp=-1;private bool pickerFaultLogged;private bool hoverDiagnosticLogged;private bool pressDiagnosticDown;
    private long layoutSerial;private long viewEpoch;private float viewScroll=float.NaN;private long viewGeneration=long.MinValue,viewLayout=long.MinValue;
    private int overlayFaultBudget=3,overlayFaultFrame=-1;private readonly HashSet<string> overlayFaultSites=new(StringComparer.Ordinal);private bool drawTimeFirst,visibleDiagLogged;private int drawTimeBudget=5;
    private readonly Dictionary<int,int> unratedSlotBudget=new();private readonly HashSet<string> unratedSeen=new(StringComparer.Ordinal);private int actionDiagBudget=12;
    private Entry[]? refreshEntries;private int refreshIndex;private float nextRefresh;private float nextRead;
    private readonly WeaponRetryController reorderRetry=new();private string lastReorderReason="";
    [HideFromIl2Cpp]
    internal void Initialize(ManualLogSource log,WeaponCardState preferences,WeaponCardWeights scoring,string path,bool initiallyEnabled)
    {logger=log;state=preferences;weights=scoring;statePath=path;featureEnabled=initiallyEnabled;}
    [HideFromIl2Cpp]
    internal bool SetEnabled(bool value)
    {
        if(stopped||closingLifecycle)return false;
        if(!lastDisableOk)return false;
        if(featureEnabled==value)return true;
        if(value){featureEnabled=true;lastDisableOk=true;return true;}
        closingLifecycle=true; // first gate: no new draw, input or opening while original geometry is restored
        try{return lastDisableOk=WeaponPickerLifetime.RestoreThenDeactivate(RestoreOriginal,()=>{featureEnabled=false;return true;},()=>CleanupDisabled(false));}
        finally{featureEnabled=false;closingLifecycle=false;}
    }
    [HideFromIl2Cpp]
    internal bool RefreshWeights()
    {
        if(stopped||closingLifecycle||!lastDisableOk)return false;
        try
        {
            if(featureEnabled)
            {
                RecalculateRatings();InvalidateLayout();cardCache.Clear();
                if(active!=null&&state?.GetSort(active.Scope).Metric==WeaponCardRanking.OverallSortMetric){press.Cancel();menu=WeaponControlKind.None;Reorder();}
            }
            return true;
        }catch{return false;}
    }
    [HideFromIl2Cpp]
    internal void ForceDisabled(){featureEnabled=false;lastDisableOk=false;try{CleanupDisabled(false);}catch{}}
    [HideFromIl2Cpp]
    internal bool Shutdown()
    {
        if(stopped)return lastDisableOk;
        if(closingLifecycle)return false;closingLifecycle=true;
        try{bool prior=lastDisableOk;bool cleaned=WeaponPickerLifetime.RestoreThenDeactivate(RestoreOriginal,()=>{stopped=true;featureEnabled=false;return true;},()=>CleanupDisabled(true));return lastDisableOk=prior&&cleaned;}
        finally{stopped=true;featureEnabled=false;closingLifecycle=false;}
    }
    [HideFromIl2Cpp]
    private bool CleanupDisabled(bool unload)
    {
        bool ok=true;
        try{CancelPopup();}catch{ok=false;active=null;pending=null;window=null;press.Cancel();}
        try{if(unload)press.Clear();}catch{ok=false;}
        try{if(!ReleaseRendering())ok=false;}catch{ok=false;}
        return ok;
    }
    private void OnDestroy()=>Shutdown();
    [HideFromIl2Cpp]
    internal Opening? BeginOpening(CM_PlayerLobbyBar bar,InventorySlot slot)
    {
        if(!featureEnabled||stopped||closingLifecycle||state==null)return null;
        var page=CM_PageLoadout.Current;
        if(!Alive(page)||!page.m_isActive||!LocalBar(bar,page)||(int)slot is not (1 or 2 or 3 or 10))return null;
        var rundown=RundownManager.ActiveRundownKey;var profile=Paths.ConfigPath;
        if(string.IsNullOrWhiteSpace(rundown)||string.IsNullOrWhiteSpace(profile))return null;
        CancelPopup();if(!press.HasPendingCapture)press.Clear();
        return new Opening(bar,page,new WeaponCardScope(profile,rundown,(int)slot));
    }
    [HideFromIl2Cpp]
    internal Opening? BeginCategoryContent(CM_ScrollWindow candidate,NativeRows content)
    {
        var prior=active??pending;if(content==null||content.Count==0||!featureEnabled||stopped||closingLifecycle||!Alive(candidate))return null;
        var row=content[0]?.TryCast<CM_InventorySlotItem>();if(!Alive(row)||!row!.m_isWeaponPicker||row.m_gearID==null)return null;
        var bar=row.m_parentBar;var page=CM_PageLoadout.Current;if(!Alive(bar)||!Alive(page))return null;
        bool samePrior=prior!=null&&Same(prior.Bar,bar)&&Same(prior.Page,page)&&string.Equals(RundownManager.ActiveRundownKey,prior.Scope.Rundown,StringComparison.Ordinal);
        if(!WeaponPickerCategoryPolicy.CanCaptureContent(LocalBar(bar,page),Same(bar.m_popupScrollWindow,candidate),true,(int)row.m_slot,prior!=null,samePrior,prior?.Scope.Slot??0))return null;
        return BeginOpening(bar,row.m_slot);
    }
    [HideFromIl2Cpp]
    private void RebindOrCancel()
    {
        var prior=active??pending;var w=window??prior?.Bar.m_popupScrollWindow;
        if(prior!=null&&Alive(w))
        {
            int observed=ObservedWindowSlot(w!);
            bool sameListWindow=Same(prior.Bar.m_popupScrollWindow,w)&&prior.Bar.m_popupVisible&&w!.gameObject.activeInHierarchy;
            bool allow=WeaponPickerCategoryPolicy.CanRebind(LocalBar(prior.Bar,prior.Page),Same(prior.Bar.m_popupScrollWindow,w),prior.Bar.m_popupVisible&&w!.gameObject.activeInHierarchy,string.Equals(RundownManager.ActiveRundownKey,prior.Scope.Rundown,StringComparison.Ordinal),(int)prior.Scope.Slot,observed)
                ||(sameListWindow&&observed==prior.Scope.Slot&&WeaponCardRanking.IsGearSlot(observed));
            if(allow)
            {
                var next=BeginOpening(prior.Bar,(InventorySlot)observed);
                if(next!=null){pending=next;pendingFrames=0;pendingNextRead=Time.unscaledTime;pendingDeadline=pendingNextRead+2.5f;TryCapturePending();return;}
            }
        }
        CancelPopup();
    }
    [HideFromIl2Cpp]
    private static int ObservedWindowSlot(CM_ScrollWindow w)
    {
        try{var list=w.m_contentItems;if(list==null||list.Count==0)return -1;for(int i=0;i<list.Count;i++){var row=list[i]?.TryCast<CM_InventorySlotItem>();if(Alive(row)&&row!.m_isWeaponPicker)return (int)row.m_slot;}return -1;}catch{return -1;}
    }
    [HideFromIl2Cpp]
    internal void PrepareIncoming(Opening session,CM_ScrollWindow candidate,ref NativeRows content)
    {
        if(!featureEnabled||stopped||closingLifecycle||!LocalBar(session.Bar,session.Page)||!Same(session.Bar.m_popupScrollWindow,candidate)||content==null)return;
        session.Window=candidate.Pointer;
        var entries=ReadEntries(content,session);
        session.Entries=entries;
        if(entries.Length!=content.Count||!TryOrdered(session,entries,out var desired,out bool metricApplied)){session.SortRejected=true;return;}
        session.MetricApplied=metricApplied;
        // Only replace the incoming argument for the real native call. Never call SetContentItems ourselves and
        // never mutate its original list: native construction and originally selected row references remain intact.
        if(desired.Select(e=>e.Item.Pointer).SequenceEqual(entries.Select(e=>e.Item.Pointer)))return;
        var newList=new NativeRows();foreach(var e in desired)
        {
            var row=e.Item.TryCast<iScrollWindowContent>();if(row==null)return;newList.Add(row);
        }
        content=newList;
    }
    [HideFromIl2Cpp]
    internal void FinishOpening(Opening session,CM_PlayerLobbyBar bar)
    {
        if(!featureEnabled||closingLifecycle||!Same(session.Bar,bar)||!LocalBar(bar,session.Page))return;
        pending=session;pendingFrames=0;pendingNextRead=Time.unscaledTime;pendingDeadline=pendingNextRead+2.5f;TryCapturePending();
    }
    [HideFromIl2Cpp]
    private Entry[] ReadEntries(NativeRows list,Opening session)
    {
        var result=new List<Entry>();var seen=new HashSet<nint>();
        for(int i=0;i<list.Count;i++)
        {
            var row=list[i]?.TryCast<CM_InventorySlotItem>();
            if(!IsWeaponRow(row,session)||!seen.Add(row!.Pointer))return Array.Empty<Entry>();
            var gear=row.m_gearID;var pointer=gear.Pointer;var checksum=gear.m_checksum;
            if(pointer==IntPtr.Zero)return Array.Empty<Entry>();
            var data=ReadData(row,session.Scope.Slot);
            if(row.m_gearID==null||row.m_gearID.Pointer!=pointer||row.m_gearID.m_checksum!=checksum)return Array.Empty<Entry>();
            result.Add(new Entry(row,i,pointer,checksum,data));
        }
        return result.ToArray();
    }
    [HideFromIl2Cpp]
    private void TryCapturePending()
    {
        var session=pending;if(session==null)return;
        var candidate=session.Bar.m_popupScrollWindow;
        bool windowAlive=Alive(candidate),windowActive=windowAlive&&candidate!.gameObject.activeInHierarchy;
        if(!featureEnabled||stopped||!LocalBar(session.Bar,session.Page)||!Same(CM_PageLoadout.Current,session.Page)){pending=null;return;}
        ++pendingFrames;
        if(session.Window!=0&&(!windowAlive||session.Window!=candidate!.Pointer)){pending=null;return;}
        var native=windowAlive?candidate!.m_contentItems:null;
        int observed=windowAlive?ObservedWindowSlot(candidate!):-1;
        var decision=WeaponCategoryScopePolicy.ClassifyPending(windowActive,session.Bar.m_popupVisible,session.Scope.Slot,(int)session.Bar.m_lastSlotIconPressed,observed,native!=null&&native.Count>0);
        if(decision==WeaponPendingDecision.CancelClosed){pending=null;return;}
        if(pendingFrames>600||!float.IsFinite(pendingDeadline)||Time.unscaledTime>pendingDeadline)
        {
            pending=null;
            Notice($"装备选择器行未就绪已结束本次等待 slot={session.Scope.Slot} lastIcon={(int)session.Bar.m_lastSlotIconPressed} popup={session.Bar.m_popupVisible} active={windowActive} observedSlot={observed} native={native?.Count??0}");
            return;
        }
        if(decision==WeaponPendingDecision.RebindToObservedSlot)
        {
            var next=BeginOpening(session.Bar,(InventorySlot)observed);
            if(next!=null){pending=next;pendingFrames=0;pendingNextRead=Time.unscaledTime;pendingDeadline=pendingNextRead+2.5f;}
            return;
        }
        if(decision!=WeaponPendingDecision.Capture||native==null)return;
        var entries=session.Entries;bool readLate=false;
        if(entries.Length==0||entries.Length!=native.Count||!NativeMatches(native,entries,session))
        {
            if(Time.unscaledTime<pendingNextRead)return;
            pendingNextRead=Time.unscaledTime+.1f;
            entries=ReadEntries(native,session);if(entries.Length==0)return;
            session.Entries=entries;session.MetricApplied=false;readLate=true;
        }
        bool needsDeferredOrdering=readLate||WeaponPickerCategoryPolicy.NeedsDeferredOrdering(session.Window!=0,session.Entries.Length);
        active=session;active.Entries=entries;active.Window=candidate!.Pointer;window=candidate;generation++;pending=null;menu=WeaponControlKind.None;readOnlyPopup=false;geometryStamp=-1;pickerFaultLogged=false;hoverDiagnosticLogged=false;pressDiagnosticDown=false;visibleDiagLogged=false;
        ResetReorderRetry();IndexEntries(entries);nextRefresh=Time.unscaledTime+5f;refreshEntries=null;refreshIndex=0;
        status=state?.CanSave==false?"偏好不可写，仅本次有效":session.SortRejected?"列表不可确认 · 保留原布局":state?.GetSort(session.Scope).Metric!=null&&!session.MetricApplied?"指标不可比较 · 保留置顶":string.Empty;
        RecalculateRatings();InvalidateLayout();
        if(needsDeferredOrdering)Reorder(); // apply saved/preference order once verified native rows exist
        try{logger?.LogInfo($"[武器情报] 本机装备槽{session.Scope.Slot} 原生行{entries.Length}；可辨识{entries.Count(e=>e.Data!=null)}；排序{(session.MetricApplied?"已应用":"原生或置顶")}");}catch{}
        DiagnoseSort("open",session,entries);
        try{DiagnoseUnrated(session,entries);}catch{}
    }
    [HideFromIl2Cpp]
    private static WeaponStatCardData? ReadData(CM_InventorySlotItem row,int slot)
    {
        WeaponStatCardData? data=null;string? rowName=null;
        // 行副标题/GearArchetypeName 是原生 LoadData 为该行自己的 GearIDRange 写入的本地化名；读取失败时由活动数据块回退。
        try{rowName=row.GearArchetypeName;}catch{}
        try{data=WeaponStatsReader.Read(row.m_gearID,slot,rowName);}catch{}
        return data!=null&&(data.Slot!=slot||string.IsNullOrWhiteSpace(data.StableId)||data.Metrics==null||data.Metrics.Length!=5)?null:data;
    }
    [HideFromIl2Cpp]
    private void IndexEntries(Entry[] entries)
    {
        entryByPtr=entries.ToDictionary(e=>e.Item.Pointer);
        uniqueIds=entries.Where(e=>e.Data!=null).GroupBy(e=>e.Data!.StableId,StringComparer.Ordinal).Where(g=>g.Count()==1).Select(g=>g.Key).ToHashSet(StringComparer.Ordinal);
    }
    [HideFromIl2Cpp]
    private static bool GearStillSame(Entry e)
    {
        var gear=e.Item.m_gearID;return gear!=null&&gear.Pointer==e.GearPointer&&gear.m_checksum==e.Checksum;
    }
    [HideFromIl2Cpp]
    private static bool NativeMatches(NativeRows native,Entry[] entries,Opening session)
    {
        if(native.Count!=entries.Length||entries.Any(e=>!GearStillSame(e)))return false;var ids=entries.Select(e=>e.Item.Pointer).ToHashSet();if(ids.Count!=entries.Length)return false;
        for(int i=0;i<native.Count;i++){var row=native[i]?.TryCast<CM_InventorySlotItem>();if(!IsWeaponRow(row,session)||!ids.Remove(row!.Pointer))return false;}return ids.Count==0;
    }
    [HideFromIl2Cpp]
    private static bool Alive(Component? value)
    {
        if(value is null)return false;
        try{return !value.WasCollected&&value.Pointer!=IntPtr.Zero;}catch{return false;}
    }
    [HideFromIl2Cpp]
    private static bool Same(Component? a,Component? b)=>Alive(a)&&Alive(b)&&a!.Pointer==b!.Pointer;
    [HideFromIl2Cpp]
    private static bool LocalBar(CM_PlayerLobbyBar bar,CM_PageLoadout page)
        =>Alive(bar)&&Alive(page)&&page.m_isActive&&page.gameObject.activeInHierarchy&&Same(bar.m_parentPage,page)&&bar.m_player!=null&&bar.m_player.IsLocal;
    [HideFromIl2Cpp]
    private static bool IsWeaponRow(CM_InventorySlotItem? row,Opening session)
        =>Alive(row)&&row!.m_isWeaponPicker&&(int)row.m_slot==session.Scope.Slot&&Same(row.m_parentBar,session.Bar)&&row.m_gearID!=null;
    [HideFromIl2Cpp]
    private bool IsCurrent()
    {
        var s=active;var w=window;
        if(!featureEnabled||stopped||s==null||!Alive(w)||!Same(CM_PageLoadout.Current,s.Page)||!LocalBar(s.Bar,s.Page))return false;
        if(!s.Bar.m_popupVisible||!Same(s.Bar.m_popupScrollWindow,w)||!w!.gameObject.activeInHierarchy)return false;
        if(!string.Equals(RundownManager.ActiveRundownKey,s.Scope.Rundown,StringComparison.Ordinal))return false;
        int observed=ObservedWindowSlot(w!);
        return observed<0||WeaponCategoryScopePolicy.SlotMatchesScope(s.Scope.Slot,(int)s.Bar.m_lastSlotIconPressed,observed);
    }
    private void Update()
    {
        if(stopped||closingLifecycle||!featureEnabled||(active==null&&pending==null))return;
        if(!Focused()){LoseFocus();return;}
        try
        {
            if(pending!=null)TryCapturePending();
            if(active!=null)
            {
                if(!IsCurrent()||window!=null&&window.m_contentItems!=null&&!SameNativeRows(window,active))RebindOrCancel();
                else {RefreshStaticSnapshot();RetryReorderIfDue();}
            }
        }catch{CancelPopup();}
    }
    [HideFromIl2Cpp]
    private bool SameNativeRows(CM_ScrollWindow w,Opening s)
    {
        var list=w.m_contentItems;if(list==null||list.Count!=s.Entries.Length||list.Count==0)return false;
        try{var row=list[0]?.TryCast<CM_InventorySlotItem>();return row!=null&&entryByPtr.ContainsKey(row.Pointer);}catch{return false;}
    }
    // The adapter has no verified hot-reload revision event. Never scan data in the gameplay/background or per frame.
    // During this popup only, refresh at most one row per 150ms after a five-second pause, publish a complete snapshot.
    [HideFromIl2Cpp]
    private void RefreshStaticSnapshot()
    {
        var s=active;var w=window;if(s==null||w==null)return;float now=Time.unscaledTime;if(!float.IsFinite(now))return;
        if(refreshEntries==null){if(now<nextRefresh)return;if(!NativeMatches(w.m_contentItems,s.Entries,s)){CancelPopup();return;}refreshEntries=new Entry[s.Entries.Length];refreshIndex=0;nextRead=now;}
        if(now<nextRead)return;nextRead=now+.15f;
        if(refreshIndex>=s.Entries.Length)return;
        var entry=s.Entries[refreshIndex];if(!IsWeaponRow(entry.Item,s)||!GearStillSame(entry)){CancelPopup();return;}
        var data=ReadData(entry.Item,s.Scope.Slot);if(!GearStillSame(entry)){CancelPopup();return;}
        if(entry.Data!=null&&data!=null&&!string.Equals(entry.Data.StableId,data.StableId,StringComparison.Ordinal)){CancelPopup();return;}
        refreshEntries[refreshIndex++]=entry with {Data=data};
        if(refreshIndex<refreshEntries.Length)return;
        var complete=refreshEntries;refreshEntries=null;nextRefresh=now+5f;
        if(!NativeMatches(w.m_contentItems,s.Entries,s)){CancelPopup();return;}
        bool changed=s.Entries.Where((old,i)=>!WeaponStats.SameData(old.Data,complete[i].Data)).Any();
        if(!changed)return;s.Entries=complete;IndexEntries(complete);RecalculateRatings();InvalidateLayout();cardCache.Clear();
        if(state?.GetSort(s.Scope).Metric!=null){press.Cancel();menu=WeaponControlKind.None;Reorder();}
    }
    [HideFromIl2Cpp]
    private static bool Focused(){try{return Application.isFocused;}catch{return false;}}
    [HideFromIl2Cpp]
    private void LoseFocus(){menu=WeaponControlKind.None;press.LoseFocus();cardCache.Clear();InvalidateLayout();ClearHoverKeep();}
    [HideFromIl2Cpp]
    internal void CloseBar(CM_PlayerLobbyBar bar){if(closingLifecycle)return;if((active!=null&&Same(active.Bar,bar))||(pending!=null&&Same(pending.Bar,bar)))CancelPopup();}
    [HideFromIl2Cpp]
    internal void ClosePage(CM_PageLoadout page){if(closingLifecycle)return;if((active!=null&&Same(active.Page,page))||(pending!=null&&Same(pending.Page,page)))CancelPopup();}
    [HideFromIl2Cpp]
    internal void CancelPopup()
    {generation++;press.Cancel();ResetReorderRetry();active=null;pending=null;window=null;menu=WeaponControlKind.None;status="";ratings=new Dictionary<(int,string),WeaponCardRating>();entryByPtr.Clear();uniqueIds.Clear();layoutSeen.Clear();refreshEntries=null;cardCache.Clear();iconCache.Clear();InvalidateLayout();}
    private void ResetReorderRetry(){reorderRetry.Reset();lastReorderReason="";}
    [HideFromIl2Cpp]
    private void InvalidateLayout(){layout=null;layoutFrame=-1;layoutScroll=float.NaN;layoutSerial++;}
    [HideFromIl2Cpp]
    private long FrameEpoch(float scroll)
    {
        // Camera/mouse projection drift is not a view change: only native scroll, rebind/generation or a real layout reset opens a new anchor epoch.
        if(!viewScroll.Equals(scroll)||viewGeneration!=generation||viewLayout!=layoutSerial){viewScroll=scroll;viewGeneration=generation;viewLayout=layoutSerial;viewEpoch++;}
        return viewEpoch;
    }
    [HideFromIl2Cpp]
    private bool TryOrdered(Opening s,Entry[] entries,out Entry[] result,out bool metricApplied)
    {
        result=entries;metricApplied=false;
        if(state==null||entries.Length==0||entries.Any(e=>e.Row==null||e.Data==null||string.IsNullOrWhiteSpace(e.Data.StableId)))return false;
        var rows=entries.Select(e=>e.Row!).ToArray();
        var map=new Dictionary<string,Entry>(entries.Length,StringComparer.Ordinal);
        foreach(var entry in entries)if(!map.TryAdd(entry.Data!.StableId,entry))return false;
        // Migrate legacy instance-bound pin keys only from a complete, unambiguous roster of this slot.
        if(state.MigratePinAliases(s.Scope,entries.Select(e=>(e.Data!.LegacyId,e.Data.StableId))))state.Save(statePath);
        var ratings=weights!=null&&state.GetSort(s.Scope).Metric==WeaponCardRanking.OverallSortMetric?WeaponCardRanking.Rate(rows,weights):null;
        if(!state.TryOrder(s.Scope,rows,out var ordered,out metricApplied,ratings))return false;
        result=ordered.Select(r=>map[r.StableId]).ToArray();return result.Length==entries.Length;
    }
    [HideFromIl2Cpp]
    private void DiagnoseSort(string phase,Opening s,Entry[] entries)
    {
        if(diagnosticBudget<=0)return;diagnosticBudget--;
        try{var rows=entries.Where(e=>e.Row!=null).Select(e=>e.Row!).ToArray();var counts=Enumerable.Range(0,5).Select(i=>rows.Count(r=>WeaponCardRanking.Metric(r,i).HasValue));int full5=rows.Count(WeaponCardRanking.HasCompleteMetrics),matched=0,graded=0;foreach(var e in entries){if(e.Data==null||!ratings.TryGetValue((s.Scope.Slot,e.Data.StableId),out var rating))continue;matched++;if(!string.IsNullOrWhiteSpace(rating.Grade))graded++;}logger?.LogInfo($"[WeaponCardDiag] {phase} slot={s.Scope.Slot} rows={entries.Length} keys={uniqueIds.Count} full5={full5} comparable={string.Join("/",counts)} matched={matched} graded={graded} metric={state?.GetSort(s.Scope).Metric} rejected={s.SortRejected} applied={s.MetricApplied}");}catch{}
    }
    [HideFromIl2Cpp]
    internal static (string Mask,string Reason) DescribeUnrated(double?[]? metrics,string? unratedReason,bool hasGrade,bool poolEmpty,bool ambiguous)
    {
        string mask=metrics==null||metrics.Length!=5?"-----":new string(Enumerable.Range(0,5).Select(i=>metrics[i] is double v&&double.IsFinite(v)&&v>=0?'0':'1').ToArray());
        string reason=SanitizeReason(unratedReason);
        if(reason.Length==0)reason=mask=="-----"?"nodata":mask=="00000"&&!hasGrade?poolEmpty?"full5-pool0":ambiguous?"full5-ambiguous":"full5-nograde":hasGrade?"graded":"partial";
        return (mask,reason);
    }
    [HideFromIl2Cpp]
    private static string SanitizeReason(string? raw)
    {
        if(string.IsNullOrWhiteSpace(raw))return "";var sb=new System.Text.StringBuilder();
        foreach(char c in raw){if(sb.Length>=24)break;if(c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' or ':' or '-')sb.Append(c);}
        return sb.ToString();
    }
    [HideFromIl2Cpp]
    internal static string[] FormatUnrated(int slot,IReadOnlyList<(int Ordinal,uint ArchetypeId,string Mask,string Reason)> lines,int perLine=8)
    {
        if(!WeaponCardRanking.IsRankedSlot(slot)||lines.Count==0)return Array.Empty<string>();
        var result=new List<string>();var buf=new System.Text.StringBuilder();int count=0;
        foreach(var line in lines.Take(32))
        {
            if(count==0){buf.Clear();buf.Append("[WeaponCardDiag] unrated slot=").Append(slot).Append(" rows=").Append(Math.Min(lines.Count,32));}
            buf.Append(" | o=").Append(line.Ordinal).Append(":a=").Append(line.ArchetypeId).Append(",m=").Append(line.Mask).Append(",r=").Append(line.Reason);
            if(++count>=perLine){result.Add(buf.ToString());count=0;}
        }
        if(count>0)result.Add(buf.ToString());return result.ToArray();
    }
    [HideFromIl2Cpp]
    internal static string MenuActionCode(WeaponControl action)=>action.Kind switch
    {
        WeaponControlKind.Reset=>"clear",WeaponControlKind.DirectionOption=>action.Option==0?"dir-desc":"dir-asc",WeaponControlKind.MetricOption=>"metric-opt",_=>""
    };
    [HideFromIl2Cpp]
    internal static string NativeHead(IReadOnlyList<nint> nativeOrder,IReadOnlyDictionary<nint,int> ordinalByPtr,int limit=5)
    {
        var parts=new List<string>(Math.Min(nativeOrder.Count,limit));
        for(int i=0;i<nativeOrder.Count&&parts.Count<limit;i++)parts.Add(ordinalByPtr.TryGetValue(nativeOrder[i],out int ordinal)?ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture):"?");
        return string.Join(",",parts);
    }
    [HideFromIl2Cpp]
    private void DiagnoseUnrated(Opening s,Entry[] entries)
    {
        if(!WeaponCardRanking.IsRankedSlot(s.Scope.Slot))return;int slot=s.Scope.Slot;
        if(!unratedSlotBudget.TryGetValue(slot,out int left))left=32;if(left<=0)return;
        var lines=new List<(int Ordinal,uint ArchetypeId,string Mask,string Reason)>();
        foreach(var e in entries.OrderBy(e=>e.Ordinal))
        {
            if(left<=0)break;var data=e.Data;ratings.TryGetValue((slot,data?.StableId??""),out var rating);
            bool hasGrade=!string.IsNullOrWhiteSpace(rating?.Grade);
            if(hasGrade)continue;
            var described=DescribeUnrated(data?.Metrics,data?.UnratedReason,hasGrade,rating?.PoolSize==0,data!=null&&!uniqueIds.Contains(data.StableId));
            string key=slot+":"+e.Ordinal+":"+(data?.ArchetypeId??0)+":"+described.Mask+":"+described.Reason;
            if(!unratedSeen.Add(key))continue;
            lines.Add((e.Ordinal,data?.ArchetypeId??0,described.Mask,described.Reason));left--;
        }
        unratedSlotBudget[slot]=left;
        foreach(var line in FormatUnrated(slot,lines))try{logger?.LogInfo(line);}catch{}
    }
    [HideFromIl2Cpp]
    private void DiagnoseAction(Opening s,string code)
    {
        if(actionDiagBudget<=0||!WeaponCardRanking.IsRankedSlot(s.Scope.Slot)||string.IsNullOrEmpty(code))return;
        actionDiagBudget--;try{logger?.LogInfo($"[WeaponCardDiag] menu slot={s.Scope.Slot} act={code}");}catch{}
    }
    [HideFromIl2Cpp]
    private void DiagnoseReorder(Opening s,string outcome)
    {
        if(actionDiagBudget<=0||!WeaponCardRanking.IsRankedSlot(s.Scope.Slot))return;string head="";
        try
        {
            var list=window?.m_contentItems;
            if(list!=null)
            {
                var order=new nint[Math.Min(list.Count,5)];
                for(int i=0;i<order.Length;i++){var row=list[i]?.TryCast<CM_InventorySlotItem>();order[i]=Alive(row)?row!.Pointer:0;}
                head=NativeHead(order,s.Entries.ToDictionary(e=>e.Item.Pointer,e=>e.Ordinal));
            }
        }catch{}
        actionDiagBudget--;try{logger?.LogInfo($"[WeaponCardDiag] native slot={s.Scope.Slot} outcome={outcome} head={head}");}catch{}
    }
    [HideFromIl2Cpp]
    private static double DrawMs(long from,long to)=>(to-from)*1000d/Stopwatch.Frequency;
    [HideFromIl2Cpp]
    private static string FaultSite(Exception error)
    {
        try
        {
            foreach(var line in (error?.StackTrace??string.Empty).Split('\n'))
            {
                string frame=line.Trim();if(!frame.StartsWith("at ",StringComparison.Ordinal)||!frame.Contains("WeaponCardOverlay",StringComparison.Ordinal))continue;
                frame=frame.Substring(3).Trim();int paren=frame.IndexOf('(');if(paren>0)frame=frame.Substring(0,paren);
                var parts=frame.Split('.');return parts.Length>=2?parts[^2]+"."+parts[^1]:frame;
            }
        }
        catch{}
        return "unknown";
    }
    [HideFromIl2Cpp]
    private void ReportDrawFault(string phase,Exception error)
    {
        try
        {
            if(overlayFaultBudget<=0||overlayFaultFrame==Time.frameCount)return;
            string site=FaultSite(error);if(!overlayFaultSites.Add(phase+"@"+site))return;
            overlayFaultBudget--;overlayFaultFrame=Time.frameCount;pickerFaultLogged|=phase=="Render";
            logger?.LogWarning($"[WeaponCardDiag] draw failed phase={phase} at={site} type={error.GetType().Name}");
        }
        catch{}
    }
    [HideFromIl2Cpp]
    private void SampleDrawTime(long start,long current,long frame,long end)
    {
        try
        {
            if(drawTimeBudget<=0)return;double total=DrawMs(start,end);
            if(drawTimeFirst&&total<30d)return;
            drawTimeBudget--;bool first=!drawTimeFirst;drawTimeFirst=true;
            logger?.LogInfo($"[WeaponCardDiag] draw time kind={(first?"first":"slow")} isCurrent={DrawMs(start,current):0.0} getFrame={DrawMs(current,frame):0.0} render={DrawMs(frame,end):0.0} total={total:0.0} ms");
        }
        catch{}
    }
    [HideFromIl2Cpp]
    private void DiagnoseVisible(Opening s,List<RowHit> rows)
    {
        if(visibleDiagLogged||diagnosticBudget<=0||rows.Count==0)return;
        visibleDiagLogged=true;diagnosticBudget--;
        try
        {
            var text=new System.Text.StringBuilder("[WeaponCardDiag] visible slot=").Append(s.Scope.Slot).Append(" count=").Append(rows.Count).Append(" roster=").Append(s.Entries.Length);
            foreach(var row in rows)
            {
                var data=row.Entry.Data;
                text.Append(" | ordinal=").Append(row.Entry.Ordinal).Append(" mask=");
                if(data?.Metrics==null||data.Metrics.Length!=5)text.Append("-----");
                else for(int i=0;i<5;i++)text.Append(data.Metrics[i] is double v&&double.IsFinite(v)&&v>=0?'0':'1');
                string grade="nodata",pool="-";
                if(data!=null&&ratings.TryGetValue((s.Scope.Slot,data.StableId),out var rating))
                {grade=string.IsNullOrWhiteSpace(rating.Grade)?"empty":rating.Grade!;pool=rating.PoolSize.ToString();}
                else if(data!=null)grade="missing";
                text.Append(" grade=").Append(grade).Append(" pool=").Append(pool);
            }
            logger?.LogInfo(text.ToString());
        }
        catch{}
    }
    [HideFromIl2Cpp]
    private void RecalculateRatings()
    {ratings=active!=null&&weights!=null?WeaponCardRanking.Rate(active.Entries.Where(e=>e.Row!=null).Select(e=>e.Row!),weights):new Dictionary<(int,string),WeaponCardRating>();}
    [HideFromIl2Cpp]
    private void RetryReorderIfDue()
    {
        var poll=reorderRetry.Poll(active,generation,Time.unscaledTime);
        if(poll.ClearPrompt)Status("");
        if(poll.Run)Reorder(true);
    }
    [HideFromIl2Cpp]
    private void Reorder(bool isRetry=false)
    {
        var s=active;if(s==null)return;
        var w=window;Entry[]? orderedItems=null;bool metricApplied=false;WeaponReorderReport report=default;
        var step=reorderRetry.Run(isRetry,s,generation,Time.unscaledTime,
            w!=null&&!readOnlyPopup&&IsCurrent(),
            ()=>NativeMatches(w!.m_contentItems,s.Entries,s),
            ()=>TryOrdered(s,s.Entries,out orderedItems,out metricApplied),
            ()=>{report=WeaponRowTransaction.ApplyDetailed(new NativeAccess(w!,s.Bar),orderedItems!.Select(e=>e.Item).ToArray());return report.Result;});
        if(step.Applied)
        {
            s.MetricApplied=metricApplied;Status(!metricApplied&&state?.GetSort(s.Scope).Metric!=null?"指标不可比较 · 保留置顶":"");
            if(isRetry)DiagnoseSort("reorder-applied-after-retry",s,s.Entries);
            try{DiagnoseReorder(s,isRetry?"applied-retry":"applied");}catch{}
        }
        else if(step.ReadOnlyFault){Status(step.StatusText!);readOnlyPopup=true;Notice("排序回滚未确认；已停用当前弹窗操作");try{DiagnoseReorder(s,"rejected-readonly");}catch{}}
        else if(step.StatusText!=null)
        {
            Status(step.StatusText);reorderRetry.SyncPrompt(step.RetryPrompt);
            if(!isRetry&&step.StatusText=="列表不可确认 · 下次打开生效")DiagnoseSort("reorder-rejected",s,s.Entries);
            else if(step.StatusText=="布局未稳 · 下次打开或重选生效")DiagnoseSort($"reorder-{report.Result}({report.Reason})",s,s.Entries);
            else if(step.RetryPrompt)
            {
                string reason=!string.IsNullOrEmpty(report.Reason)?report.Reason:"data-not-orderable";
                if(lastReorderReason!=reason&&diagnosticBudget>0){lastReorderReason=reason;diagnosticBudget--;try{logger?.LogInfo($"[WeaponCardDiag] reorder-pending slot={s.Scope.Slot} reason={reason}");}catch{}}
            }
            try{DiagnoseReorder(s,step.RetryPrompt?"pending":"rejected");}catch{}
        }
        else if(step.ClearPrompt)Status("");
        InvalidateLayout();
    }
    [HideFromIl2Cpp]
    private bool RestoreOriginal()
    {
        try
        {
            if(active==null||window==null||!Alive(window)||!window.gameObject.activeInHierarchy)return true;
            if(!IsCurrent()||readOnlyPopup||!NativeMatches(window.m_contentItems,active.Entries,active))return false;
            var original=active.Entries.OrderBy(e=>e.Ordinal).Select(e=>e.Item).ToArray();
            if(WeaponRowTransaction.Apply(new NativeAccess(window,active.Bar),original)==WeaponReorderResult.Applied)return true;
            Notice("当前布局无法安全恢复；下次打开恢复原生顺序");return false;
        }catch{return false;}
    }
    private sealed class NativeAccess(CM_ScrollWindow w,CM_PlayerLobbyBar b):IWeaponRowAccess<CM_InventorySlotItem>
    {
        public CM_InventorySlotItem[] Rows(){var list=w.m_contentItems;var result=new CM_InventorySlotItem[list.Count];for(int i=0;i<result.Length;i++)result[i]=list[i].TryCast<CM_InventorySlotItem>()??throw new InvalidOperationException("nonweapon row");return result;}
        public long Identity(CM_InventorySlotItem item)=>item.Pointer.ToInt64();
        public WeaponPlacement Read(CM_InventorySlotItem item){var p=item.GetPosition();var range=item.PosYStartEnd;var h=item.GetSize().y;float w=item.RectTrans.rect.width;return new(p.x,p.y,range.x,range.y,w,h);}
        public void Move(CM_InventorySlotItem item,WeaponPlacement place){item.SetPosition(new Vector2(place.X,place.Y));item.PosYStartEnd=new Vector2(place.Start,place.End);}
        public void Replace(int index,CM_InventorySlotItem item)=>w.m_contentItems[index]=item.TryCast<iScrollWindowContent>()??throw new InvalidOperationException("row interface");
        public float Scroll=>w.m_posOffset;public long Selected=>b.selectedWeaponSlotItem?.Pointer.ToInt64()??0;
        public void Refresh()=>w.UpdateContentItemVisibility();
    }
    [HideFromIl2Cpp]
    private void Status(string message){reorderRetry.ExternalStatusWritten();status=state?.CanSave==false?"偏好不可写，仅本次有效":message;}
    [HideFromIl2Cpp]
    private void Notice(string message){try{logger?.LogWarning("[武器情报] "+message);}catch{}}
    [HideFromIl2Cpp]
    private void Act(WeaponControl action)
    {
        var s=active;if(s==null||state==null||window==null||readOnlyPopup||!Focused()||!IsCurrent()||!NativeMatches(window.m_contentItems,s.Entries,s))return;
        bool changed=false;
        switch(action.Kind)
        {
            case WeaponControlKind.Metric:menu=menu==action.Kind?WeaponControlKind.None:action.Kind;break;
            case WeaponControlKind.Direction:menu=menu==action.Kind?WeaponControlKind.None:action.Kind;break;
            case WeaponControlKind.Dismiss:menu=WeaponControlKind.None;break;
            case WeaponControlKind.Star:
                if(action.Key!=null&&uniqueIds.Contains(action.Key)){state.TogglePin(s.Scope,action.Key);changed=true;}
                menu=WeaponControlKind.None;break;
            case WeaponControlKind.Reset:
            case WeaponControlKind.MetricOption:
            case WeaponControlKind.DirectionOption:
                changed=ApplySortAction(state,s.Scope,action);menu=WeaponControlKind.None;break;
        }
        if(changed){bool saved=state.Save(statePath);try{DiagnoseAction(s,MenuActionCode(action));}catch{}Reorder();if(!saved)Status("偏好未保存 · 保留原文件");}
        InvalidateLayout();
    }
    /// <summary>Maps toolbar choices to sort preferences; raw ascending is ordinal forward, raw descending is reverse.</summary>
    [HideFromIl2Cpp]
    internal static bool ApplySortAction(WeaponCardState state,WeaponCardScope scope,WeaponControl action)
    {
        switch(action.Kind)
        {
            case WeaponControlKind.Reset:
                if(!WeaponCardRanking.IsRankedSlot(scope.Slot))return false;
                state.ClearSort(scope);return true;
            case WeaponControlKind.MetricOption:
            {
                var prev=state.GetSort(scope);
                return state.SetSort(scope,action.Option<0?null:action.Option,action.Option<0?false:prev.Metric.HasValue?prev.Descending:true);
            }
            case WeaponControlKind.DirectionOption:
                return state.SetSort(scope,state.GetSort(scope).Metric,action.Option==0);
            default:return false;
        }
    }
    [HideFromIl2Cpp]
    internal bool ConsumePress(CM_PageBase candidate)
    {
        if(closingLifecycle)return candidate!=null&&SuppressFault(candidate);
        if((active==null&&!press.HasPendingCapture)||candidate==null||candidate.WasCollected)return false;
        // Track every loadout-page native edge, even when popup is closed, so opening presses cannot become a pin click.
        var page=CM_PageLoadout.Current;if(!Same(candidate,page))return false;
        bool? down=null;try{down=page.MainButtonStatus;}catch{}
        bool valid=false;WeaponControl hit=default;
        try{bool focused=Focused();if(!focused)LoseFocus();valid=focused&&IsCurrent()&&!readOnlyPopup;if(valid){var frame=GetFrame();valid=frame!=null&&frame.CursorValid;if(valid)hit=Hit(frame!);}}catch{valid=false;}
        if(down==true&&!pressDiagnosticDown&&diagnosticBudget>0&&active!=null){pressDiagnosticDown=true;diagnosticBudget--;try{logger?.LogInfo($"[WeaponCardDiag] press valid={valid} control={hit.Kind} rows={layout?.Rows.Length} header={layout?.HeaderInteractive} cursor={layout?.CursorValid}");}catch{}}else if(down==false)pressDiagnosticDown=false;
        var result=press.Step(Time.frameCount,page.Pointer,generation,valid,down,hit);
        if(result.Action.Valid)try{Act(result.Action);}catch{Status("操作未确认");}
        return result.Consume;
    }
    [HideFromIl2Cpp]
    internal bool SuppressFault(CM_PageBase candidate)
    {try{if(candidate==null||!press.OwnsPage(candidate.Pointer))return false;press.Cancel();return true;}catch{return false;}}
    [HideFromIl2Cpp]
    private WeaponControl Hit(Frame frame)
    {
        if(!WeaponCardRenderGuard.FrameInteractive(paintedFrame,Time.frameCount))return default;if(!frame.CursorValid)return default;float x=frame.X,y=frame.Y;
        if(frame.MenuInteractive)foreach(var option in frame.Menu)if(option.Rect.Contains(x,y))return option.Control;
        if(frame.HeaderInteractive&&frame.Controls.Valid&&active!=null&&WeaponCardRanking.IsRankedSlot(active.Scope.Slot))
        {
            if(frame.Controls.Metric.Contains(x,y))return new(WeaponControlKind.Metric);
            if(frame.Controls.Direction.Contains(x,y))return new(WeaponControlKind.Direction);
            if(frame.Controls.Reset.Contains(x,y))return new(WeaponControlKind.Reset);
        }
        foreach(var row in frame.Rows)if(row.StarInteractive&&row.Star.Contains(x,y)&&row.Entry.Data!=null)return new(WeaponControlKind.Star,row.Entry.Data.StableId);
        if(menu!=WeaponControlKind.None&&frame.MenuInteractive&&frame.Clip.Contains(x,y))return new(WeaponControlKind.Dismiss);
        return default;
    }
    private void OnGUI()
    {
        if(!featureEnabled||stopped||closingLifecycle||active==null||Event.current==null||Event.current.type!=EventType.Repaint)return;
        if(!Focused()){LoseFocus();return;}
        long t0=Stopwatch.GetTimestamp(),t1=t0,t2=t0,t3=t0;string phase="IsCurrent";
        try
        {
            if(!IsCurrent()){RebindOrCancel();return;}
            t1=Stopwatch.GetTimestamp();phase="GetFrame";
            var frame=GetFrame();
            t2=Stopwatch.GetTimestamp();
            if(frame==null)return;
            phase="Render";Render(frame);t3=Stopwatch.GetTimestamp();
            SampleDrawTime(t0,t1,t2,t3);
        }
        catch(Exception error){ReportDrawFault(phase,error);InvalidateLayout();}
    }
    [HideFromIl2Cpp]
    private Frame? GetFrame()
    {
        var s=active;var w=window;if(s==null||w==null||!IsCurrent())return null;
        int frame=Time.frameCount;float scroll=w.m_posOffset;
        if(layout!=null&&layoutFrame==frame&&layoutScroll==scroll)return layout;
        var screen=new WeaponUiRect(0,0,Screen.width,Screen.height);if(!screen.Valid)return null;
        Camera? cam=s.Page.m_guiLayer?.m_menuCamera?.m_camera;if(cam==null||!cam.isActiveAndEnabled)cam=CM_PageBase.Camera;if(cam==null||!cam.isActiveAndEnabled)return null;
        var clip=ProjectRect(cam,w.m_clipRect).Intersect(screen);if(!clip.Valid)return null;
        var info=w.InfoBox;var anchor=info!=null?WeaponPickerGeometry.VisualOrCollider(ProjectRect(cam,info.RectTrans),ProjectCollider(cam,info.m_collider),default,screen):default;
        var close=w.m_exitButton!=null?WeaponPickerGeometry.VisualOrCollider(ProjectRect(cam,w.m_exitButton.RectTrans),ProjectCollider(cam,w.m_exitButton.m_collider),default,screen):default;WeaponUiRect lastTab=default;
        var headers=w.m_headers;if(headers!=null)foreach(var h in headers){if(!Alive(h)||!h.gameObject.activeInHierarchy)continue;var r=WeaponPickerGeometry.VisualOrCollider(ProjectRect(cam,h.RectTrans),ProjectCollider(cam,h.m_collider),default,screen);if(r.Valid&&(!lastTab.Valid||r.Right>lastTab.Right))lastTab=r;}
        var controls=WeaponPickerGeometry.Controls(lastTab,close,screen);
        Vector3 point=cam.WorldToScreenPoint(s.Page.CursorWorldPosition);float mx=point.x,my=Screen.height-point.y;bool pointer=float.IsFinite(point.z)&&point.z>0&&screen.Contains(mx,my);
        var native=w.m_contentItems;if(native==null||native.Count!=s.Entries.Length||!NativeMatches(native,s.Entries,s)){RebindOrCancel();return null;}
        layoutSeen.Clear();topHover.Clear();bool hoverAvailable=false;
        try{var hits=s.Page.m_currentHoverItems;if(hits!=null){hoverAvailable=true;int depth=int.MinValue;for(int i=0;i<hits.Count;i++){var item=hits[i];if(item==null||!item.HitByRaycast)continue;int d=item.HitDepth;if(d>depth){topHover.Clear();depth=d;}if(d==depth)topHover.Add(item.Pointer);}}}catch{topHover.Clear();hoverAvailable=false;}
        var live=new List<(Entry entry,WeaponUiRect full,WeaponUiRect vis,nint ptr)>();int activeRows=0,visibleRows=0,introRows=0;
        for(int i=0;i<native.Count;i++)
        {
            var r=native[i]?.TryCast<CM_InventorySlotItem>();
            if(!IsWeaponRow(r,s)||!entryByPtr.TryGetValue(r!.Pointer,out var entry)||!layoutSeen.Add(r.Pointer)||!GearStillSame(entry)){RebindOrCancel();return null;}
            bool activeRow=r.gameObject.activeInHierarchy;if(activeRow)activeRows++;if(r.InIntro)introRows++;
            var full=ProjectRect(cam,r.RectTrans);if(!full.Intersect(clip).Valid){full=ProjectCollider(cam,r.m_slotCollider);if(!full.Intersect(clip).Valid)full=ProjectCollider(cam,r.m_collider);}
            if(!WeaponRowVisibilityPolicy.TryVisible(activeRow,r.InIntro,r.IsVisible,full,clip,out var visible))continue;
            visibleRows++;live.Add((entry,full,visible,r.Pointer));
        }
        int atPointer=pointer?live.Count(x=>x.vis.Contains(mx,my)):0;
        var rows=new List<RowHit>(live.Count);
        foreach(var item in live)
        {
            var star=readOnlyPopup||item.entry.Data==null||!uniqueIds.Contains(item.entry.Data.StableId)?default:WeaponPickerGeometry.Star(item.full,clip);
            bool hovered=pointer&&item.vis.Contains(mx,my);
            bool starInteractive=WeaponNativeHitPolicy.StarInteractive(hoverAvailable,item.ptr,w.Pointer,topHover,atPointer==1&&item.vis.Contains(mx,my),menu!=WeaponControlKind.None);
            rows.Add(new RowHit(item.entry,item.vis,star,hovered,starInteractive));
        }
        DiagnoseVisible(s,rows);
        if(diagnosticBudget>0&&(geometryStamp<0||(frame-geometryStamp>=60&&geometryStamp>=0&&geometryStamp!=int.MaxValue)))
        {
            diagnosticBudget--;try{logger?.LogInfo($"[WeaponCardDiag] geometry slot={s.Scope.Slot} screen={screen} clip={clip} tab={lastTab} close={close} info={anchor} native={native.Count} active={activeRows} visible={visibleRows} intro={introRows} rows={rows.Count} stars={rows.Count(x=>x.Star.Valid)} hover={rows.Count(x=>x.Hovered)} tops={topHover.Count} header={WeaponNativeHitPolicy.Header(hoverAvailable,w.Pointer,topHover)}");}catch{}
            geometryStamp=geometryStamp<0?frame:int.MaxValue;
        }
        if(!hoverDiagnosticLogged&&diagnosticBudget>0&&pointer&&clip.Contains(mx,my)){hoverDiagnosticLogged=true;diagnosticBudget--;try{var uiRow=rows.FirstOrDefault(x=>x.Row.Contains(mx,my));logger?.LogInfo($"[WeaponCardDiag] pointer in clip rows={rows.Count} matching={rows.Count(x=>x.Row.Contains(mx,my))} hover={rows.Count(x=>x.Hovered)} top={topHover.Count} row={uiRow?.Row} star={uiRow?.Star} starInteractive={uiRow?.StarInteractive}");}catch{}}
        var options=MenuRects(controls,screen);layout=new Frame(screen,clip,anchor,controls,rows.ToArray(),options,mx,my,pointer,WeaponNativeHitPolicy.Header(hoverAvailable,w.Pointer,topHover),WeaponNativeHitPolicy.Dropdown(hoverAvailable,w.Pointer,topHover,entryByPtr.Keys),FrameEpoch(scroll));layoutFrame=frame;layoutScroll=scroll;return layout;
    }
    [HideFromIl2Cpp]
    private MenuHit[] MenuRects(WeaponSortRects controls,WeaponUiRect screen)
    {
        if(!controls.Valid||readOnlyPopup||active==null||!WeaponCardRanking.IsRankedSlot(active.Scope.Slot)||menu is not (WeaponControlKind.Metric or WeaponControlKind.Direction))return Array.Empty<MenuHit>();
        bool metric=menu==WeaponControlKind.Metric;var anchor=metric?controls.Metric:controls.Direction;
        var labels=WeaponSortMenuPolicy.MenuLabels(metric);
        float h=Math.Clamp(anchor.H,20,30),width=Math.Min(screen.W-16,Math.Max(anchor.W,metric?154:76));if(width<=0)return Array.Empty<MenuHit>();
        float x=Math.Clamp(anchor.X,screen.X+8,screen.Right-8-width),height=labels.Length*h,y=anchor.Bottom+2;
        if(y+height>screen.Bottom-8)y=anchor.Y-2-height;if(y<screen.Y+8)return Array.Empty<MenuHit>();
        return labels.Select((label,index)=>new MenuHit(WeaponSortMenuPolicy.MenuControl(metric,index),new WeaponUiRect(x,y+index*h,width,h),label)).ToArray();
    }
    [HideFromIl2Cpp]
    private static WeaponUiRect ProjectCollider(Camera cam,Collider2D? collider)
    {
        if(collider==null||!collider.enabled||!collider.gameObject.activeInHierarchy)return default;
        var b=collider.bounds;return Project(cam,new Vector3(b.min.x,b.min.y,b.center.z),new Vector3(b.max.x,b.min.y,b.center.z),new Vector3(b.max.x,b.max.y,b.center.z),new Vector3(b.min.x,b.max.y,b.center.z));
    }
    [HideFromIl2Cpp]
    private static WeaponUiRect ProjectRect(Camera cam,RectTransform? rect)
    {
        if(rect==null)return default;var r=rect.rect;return Project(cam,rect.TransformPoint(new Vector3(r.xMin,r.yMin,0)),rect.TransformPoint(new Vector3(r.xMax,r.yMin,0)),rect.TransformPoint(new Vector3(r.xMax,r.yMax,0)),rect.TransformPoint(new Vector3(r.xMin,r.yMax,0)));
    }
    [HideFromIl2Cpp]
    private static WeaponUiRect Project(Camera cam,Vector3 a,Vector3 b,Vector3 c,Vector3 d)
    {
        var pa=cam.WorldToScreenPoint(a);var pb=cam.WorldToScreenPoint(b);var pc=cam.WorldToScreenPoint(c);var pd=cam.WorldToScreenPoint(d);
        if(!ValidPoint(pa)||!ValidPoint(pb)||!ValidPoint(pc)||!ValidPoint(pd))return default;
        float minX=Math.Min(Math.Min(pa.x,pb.x),Math.Min(pc.x,pd.x)),maxX=Math.Max(Math.Max(pa.x,pb.x),Math.Max(pc.x,pd.x));float minY=Math.Min(Math.Min(pa.y,pb.y),Math.Min(pc.y,pd.y)),maxY=Math.Max(Math.Max(pa.y,pb.y),Math.Max(pc.y,pd.y));
        return new(minX,Screen.height-maxY,maxX-minX,maxY-minY);
    }
    [HideFromIl2Cpp]
    private static bool ValidPoint(Vector3 p)=>float.IsFinite(p.x)&&float.IsFinite(p.y)&&float.IsFinite(p.z)&&p.z>0;
}
