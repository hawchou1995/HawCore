using System;
using System.Collections.Generic;
using System.Linq;

namespace HawCore.WeaponStatCard;

internal readonly record struct WeaponUiRect(float X,float Y,float W,float H)
{
    internal float Right => X+W;
    internal float Bottom => Y+H;
    internal bool Valid => float.IsFinite(X)&&float.IsFinite(Y)&&float.IsFinite(W)&&float.IsFinite(H)&&W>0&&H>0&&float.IsFinite(Right)&&float.IsFinite(Bottom);
    internal bool Contains(float x,float y) => Valid&&float.IsFinite(x)&&float.IsFinite(y)&&x>=X&&x<Right&&y>=Y&&y<Bottom;
    internal bool Covers(WeaponUiRect other)=>Valid&&other.Valid&&other.X>=X&&other.Y>=Y&&other.Right<=Right&&other.Bottom<=Bottom;
    internal WeaponUiRect Intersect(WeaponUiRect b) => !Valid||!b.Valid?default:new(Math.Max(X,b.X),Math.Max(Y,b.Y),Math.Min(Right,b.Right)-Math.Max(X,b.X),Math.Min(Bottom,b.Bottom)-Math.Max(Y,b.Y));
}
internal readonly record struct WeaponSortRects(WeaponUiRect Metric,WeaponUiRect Direction,WeaponUiRect Reset)
{
    internal bool Valid=>Metric.Valid&&Direction.Valid&&Reset.Valid;
}
internal static class WeaponPickerGeometry
{
    internal static WeaponSortRects Controls(WeaponUiRect lastTab, WeaponUiRect close, WeaponUiRect viewport)
    {
        if(!lastTab.Valid||!close.Valid||!viewport.Valid)return default;
        float y=Math.Max(lastTab.Y,close.Y), height=Math.Min(lastTab.Bottom,close.Bottom)-y;
        // Eye-level alignment comes from the projected visual header, never an oversized collider.
        float cap=Math.Max(14,viewport.H*.045f); if(height>cap){y+=(height-cap)*.5f;height=cap;}
        float left=Math.Max(viewport.X,lastTab.Right+5), right=Math.Min(viewport.Right,close.X-5);
        float width=Math.Min(300,right-left);
        if(height<14||width<150)return default;
        float gap=4, dir=Math.Clamp(width*.22f,43,66), reset=Math.Clamp(width*.24f,44,76), metric=width-dir-reset-gap*2;
        if(metric<55)return default;
        float x=right-width;
        var rects=new WeaponSortRects(new(x,y,metric,height),new(x+metric+gap,y,dir,height),new(right-reset,y,reset,height));
        return viewport.Covers(rects.Metric)&&viewport.Covers(rects.Direction)&&viewport.Covers(rects.Reset)?rects:default;
    }
    internal static WeaponUiRect Star(WeaponUiRect row,WeaponUiRect clip)
    {
        if(!row.Valid||!clip.Valid||row.W<50||row.H<15)return default;
        var visible=row.Intersect(clip);if(!visible.Valid||visible.W<50)return default;
        float size=Math.Min(28,row.H*.72f);var star=new WeaponUiRect(visible.Right-size-4,row.Y+(row.H-size)*.5f,size,size);
        return row.Covers(star)&&clip.Covers(star)?star:default;
    }
    // Visual rects are independent of pointer ownership; invalid/disabled colliders may never hide a visible row.
    internal static WeaponUiRect VisualOrCollider(WeaponUiRect visual,WeaponUiRect collider,WeaponUiRect fallback,WeaponUiRect clip)
    {
        if(visual.Intersect(clip).Valid)return visual;
        if(collider.Intersect(clip).Valid)return collider;
        return fallback.Intersect(clip).Valid?fallback:default;
    }
    internal static WeaponUiRect Tooltip(WeaponUiRect anchor,WeaponUiRect bounds,float width,float height)
    {
        const float margin=8,gap=8;
        if(!anchor.Valid||!bounds.Valid||!float.IsFinite(width)||!float.IsFinite(height)||width<=0||height<=0||width>bounds.W-2*margin||height>bounds.H-2*margin)return default;
        float minX=bounds.X+margin,maxX=bounds.Right-margin-width,minY=bounds.Y+margin,maxY=bounds.Bottom-margin-height;
        float x=anchor.Right+gap;
        if(x>maxX)x=anchor.X-gap-width;
        if(x<minX)x=anchor.X+gap; // info-region companion, never resize the underlying native box
        float y=Math.Clamp(anchor.Y+gap,minY,maxY);
        return new(Math.Clamp(x,minX,maxX),y,width,height);
    }
}
internal static class WeaponPickerCategoryPolicy
{
    // Native category changes may hide/reopen a popup. With no prior scope, only an actual local picker list in its own window may start capture.
    internal static bool CanCaptureContent(bool localPage,bool exactWindow,bool pickerRow,int newSlot,bool hasPrior,bool samePriorScope,int oldSlot)
        =>localPage&&exactWindow&&pickerRow&&WeaponCardRanking.IsGearSlot(newSlot)&&(!hasPrior||(samePriorScope&&oldSlot!=newSlot));
    // A matched window alone does not prove the native prefix read succeeded.
    internal static bool NeedsDeferredOrdering(bool prefixMatchedWindow,int prefixEntryCount)=>!prefixMatchedWindow||prefixEntryCount==0;
    internal static bool CanRebind(bool localPage,bool sameWindow,bool visible,bool sameRundown,int oldSlot,int newSlot)
        =>localPage&&sameWindow&&visible&&sameRundown&&oldSlot!=newSlot&&WeaponCardRanking.IsGearSlot(oldSlot)&&WeaponCardRanking.IsGearSlot(newSlot);
}
/// <summary>Non-visual sort menu and toolbar label mapping shared by the picker overlay and offline QA.</summary>
internal static class WeaponSortMenuPolicy
{
    internal const int MaxMetric = WeaponCardRanking.MaxSortMetric;
    internal const string RawLabel = "原始顺序";
    internal static readonly string[] MetricLabels =
        { "普通DPS", "标准弱点DPS", "弹匣总伤", "补给效率", "扳机伤害", "综合评分", "精准倍率", "有效射程", "硬直DPS", "换弹时间", "换弹效率" };
    // Toolbar keeps the existing compact raw labels for 0..4 and shows sort key 5..10 from this table.
    internal static string ToolbarLabel(int? metric) => metric is int index && index >= 0
        ? index < WeaponCardUi.MetricCount ? WeaponCardUi.MetricLabels[index]
            : index < MetricLabels.Length ? MetricLabels[index] : RawLabel
        : RawLabel;
    internal static string[] MenuLabels(bool metric) => metric
        ? new[] { RawLabel }.Concat(MetricLabels).ToArray()
        : new[] { "降序", "升序" };
    internal static WeaponControl MenuControl(bool metric, int index) => metric
        ? new WeaponControl(WeaponControlKind.MetricOption, null, index - 1)
        : new WeaponControl(WeaponControlKind.DirectionOption, null, index);
}
internal enum WeaponControlKind{None,Metric,Direction,Reset,Star,MetricOption,DirectionOption,Dismiss}
internal readonly record struct WeaponControl(WeaponControlKind Kind,string? Key=null,int Option=-1)
{
    internal bool Valid=>Kind!=WeaponControlKind.None;
}
internal readonly record struct WeaponPressResult(bool Consume,WeaponControl Action);
internal sealed class WeaponPressGate
{
    private bool initialized,previousDown,cancelled;
    private nint page,ownerPage;
    private long ownerGeneration;
    private WeaponControl owner;
    private int lastFrame=-1;private nint lastPage;private bool? lastDown;private bool lastConsume;
    internal bool Owned=>owner.Valid;
    internal bool HasPendingCapture=>Owned||lastConsume;
    internal bool OwnsPage(nint candidate)=>(Owned&&ownerPage==candidate)||(lastConsume&&lastPage==candidate);
    internal void Cancel(){if(Owned)cancelled=true;}
    internal void LoseFocus(){Cancel();previousDown=true;}
    internal void Clear(){initialized=false;previousDown=false;cancelled=false;page=ownerPage=0;owner=default;ownerGeneration=0;lastFrame=-1;lastConsume=false;}
    internal WeaponPressResult Step(int frame,nint currentPage,long generation,bool valid,bool? down,WeaponControl hit)
    {
        if(currentPage==0){Cancel();return default;}
        if(initialized&&page!=currentPage&&Owned)
        {
            // Caller has verified this is the current native loadout page. Drain cancelled capture on that page,
            // even if no popup exists yet; do not leak release/held input onto a newly constructed gear row.
            cancelled=true;page=ownerPage=currentPage;previousDown=true;lastFrame=-1;lastConsume=false;
        }
        else if(initialized&&page!=currentPage&&lastConsume&&lastFrame==frame)
        {page=lastPage=currentPage;previousDown=down!=false;lastDown=down;return new(true,default);}
        else if(!initialized||page!=currentPage)
        {
            Clear();initialized=true;page=currentPage;previousDown=down!=false;
            // If a control appears under a button held from the native opening click, consume it but never activate.
            if(down!=false&&valid&&hit.Valid){owner=hit;ownerPage=currentPage;ownerGeneration=generation;cancelled=true;lastFrame=frame;lastPage=currentPage;lastDown=down;lastConsume=true;return new(true,default);}
            return default;
        }
        if(Owned && (!valid||generation!=ownerGeneration||ownerPage!=currentPage||hit!=owner))cancelled=true;
        if(lastFrame==frame&&lastPage==currentPage&&lastDown==down)return new(lastConsume,default);
        lastFrame=frame;lastPage=currentPage;lastDown=down;
        WeaponPressResult result=default;
        if(Owned)
        {
            if(down==false)
            {
                var action=!cancelled&&valid&&generation==ownerGeneration&&hit==owner?owner:default;
                result=new(true,action);owner=default;cancelled=false;previousDown=!valid;
            }
            else {if(down==null)cancelled=true;result=new(true,default);previousDown=true;}
        }
        else if(down==true)
        {
            if(valid&&hit.Valid){owner=hit;ownerPage=currentPage;ownerGeneration=generation;cancelled=previousDown;result=new(true,default);}
            previousDown=true;
        }
        else if(down==false)previousDown=!valid; // regain focus only after observing a valid release
        else {previousDown=true;if(valid&&hit.Valid){owner=hit;ownerPage=currentPage;ownerGeneration=generation;cancelled=true;result=new(true,default);}} // unknown cannot activate or leak onto a row
        lastConsume=result.Consume;return result;
    }
}
internal readonly record struct WeaponPlacement(float X,float Y,float Start,float End,float Width,float Height)
{
    internal bool Valid => float.IsFinite(X)&&float.IsFinite(Y)&&float.IsFinite(Start)&&float.IsFinite(End)&&float.IsFinite(Width)&&float.IsFinite(Height)&&Width>0&&Height>0&&Start!=End;
}
internal interface IWeaponRowAccess<T> where T:class
{
    T[] Rows(); long Identity(T item); WeaponPlacement Read(T item); void Move(T item,WeaponPlacement place);void Replace(int index,T item);float Scroll{get;}long Selected{get;} void Refresh();
}
internal enum WeaponReorderResult{Refused,Applied,RolledBack,RollbackFailed}
internal static class WeaponRowTransaction
{
    private static bool Near(float a,float b,float tol=.05f)=>float.IsFinite(a)&&float.IsFinite(b)&&Math.Abs(a-b)<=tol;
    internal static WeaponReorderResult Apply<T>(IWeaponRowAccess<T> access,IReadOnlyList<T> ordered) where T:class
        =>ApplyDetailed(access,ordered).Result;
    internal static WeaponReorderReport ApplyDetailed<T>(IWeaponRowAccess<T> access,IReadOnlyList<T> ordered) where T:class
    {
        T[] original;WeaponPlacement[] places;long[] identities,next;long selected;float scroll;
        try
        {
            original=access.Rows();
            if(original==null||ordered==null||original.Length==0||ordered.Count!=original.Length||original.Any(x=>x==null)||ordered.Any(x=>x==null))return new(WeaponReorderResult.Refused,"count-or-null");
            identities=original.Select(access.Identity).ToArray();next=ordered.Select(access.Identity).ToArray();
            if(identities.Any(x=>x==0)||identities.Distinct().Count()!=original.Length||next.Distinct().Count()!=original.Length||!new HashSet<long>(identities).SetEquals(next))return new(WeaponReorderResult.Refused,"identity-set-mismatch");
            selected=access.Selected;scroll=access.Scroll;if(!float.IsFinite(scroll))return new(WeaponReorderResult.Refused,"scroll-nonfinite");
            places=new WeaponPlacement[original.Length];
            for(int i=0;i<original.Length;i++)places[i]=access.Read(original[i]);
            for(int i=0;i<places.Length;i++)
            {
                var p=places[i];if(!p.Valid)return new(WeaponReorderResult.Refused,$"placement-invalid@{i}");
                // Native row height and its PosYStartEnd span must agree; cross-row width/sizeDelta equality is not required.
                if(!Near(Math.Abs(p.End-p.Start),p.Height,.05f))return new(WeaponReorderResult.Refused,$"span-mismatch@{i}");
            }
            if(places.Length>1)
            {
                float y0=places[1].Y-places[0].Y,s0=places[1].Start-places[0].Start;
                if(Math.Abs(y0)<.5f||Math.Abs(s0)<.05f)return new(WeaponReorderResult.Refused,"monotonic-step-collapsed@1");
                for(int i=2;i<places.Length;i++)
                {
                    float dy=places[i].Y-places[i-1].Y,ds=places[i].Start-places[i-1].Start;
                    if(Math.Sign(dy)!=Math.Sign(y0)||Math.Abs(dy)<.5f||Math.Sign(ds)!=Math.Sign(s0)||Math.Abs(ds)<.05f)return new(WeaponReorderResult.Refused,$"monotonic-nonuniform@{i}");
                }
            }
            if(identities.SequenceEqual(next))return new(WeaponReorderResult.Applied,"already-ordered");
        }
        catch(Exception ex){return new(WeaponReorderResult.Refused,"read-exception:"+ex.GetType().Name);}
        bool Verify(long[] ids,out string why)
        {
            why="ok";
            try
            {
                var current=access.Rows();
                if(current.Length!=ids.Length){why="verify-count";return false;}
                if(access.Scroll!=scroll){why="verify-scroll";return false;}
                if(access.Selected!=selected){why="verify-selected";return false;}
                for(int i=0;i<current.Length;i++)
                {
                    if(current[i]==null||access.Identity(current[i])!=ids[i]){why=$"verify-order@{i}";return false;}
                    var p=access.Read(current[i]);var q=places[i];
                    if(!p.Valid||!Near(p.X,q.X,.2f)||!Near(p.Y,q.Y,.2f)||!Near(p.Start,q.Start)||!Near(p.End,q.End)){why=$"verify-pos@{i}";return false;}
                }
                return true;
            }
            catch(Exception ex){why="verify-exception:"+ex.GetType().Name;return false;}
        }
        try
        {
            for(int i=0;i<ordered.Count;i++){access.Move(ordered[i],places[i]);access.Replace(i,ordered[i]);}
            access.Refresh();if(!Verify(next,out var failWhy))throw new InvalidOperationException(failWhy);
            return new(WeaponReorderResult.Applied,"applied");
        }
        catch(Exception error)
        {
            try
            {
                for(int i=0;i<original.Length;i++){access.Move(original[i],places[i]);access.Replace(i,original[i]);}
                access.Refresh();
                return Verify(identities,out var rbWhy)?new(WeaponReorderResult.RolledBack,"rolled-back:"+error.Message):new(WeaponReorderResult.RollbackFailed,"rollback-verify:"+rbWhy);
            }
            catch(Exception rbEx){return new(WeaponReorderResult.RollbackFailed,"rollback-exception:"+rbEx.GetType().Name);}
        }
    }
}
internal readonly record struct WeaponReorderReport(WeaponReorderResult Result,string Reason);
internal enum WeaponPendingDecision{Capture,Wait,RebindToObservedSlot,CancelClosed}
/// <summary>Pure row visibility, category scope and retry policies shared by the native overlay and offline replay.</summary>
internal static class WeaponRowVisibilityPolicy
{
    // Native CM_LobbyScrollItem/CM_InventorySlotItem.SetVisible never write RectTransformComp.IsVisible,
    // and InIntro is a per-part intro animation flag; neither proves a row is off-screen.
    internal static bool TryVisible(bool activeInHierarchy,bool inIntro,bool isVisible,WeaponUiRect projectedRow,WeaponUiRect clip,out WeaponUiRect visible)
    {visible=projectedRow.Intersect(clip);return activeInHierarchy&&visible.Valid;}
}
internal static class WeaponCategoryScopePolicy
{
    // UpdateWeaponWindowInfo never updates m_lastSlotIconPressed; scope ownership follows actual window rows.
    internal static bool SlotMatchesScope(int scopeSlot,int lastSlotIconPressed,int observedWindowSlot)
        =>observedWindowSlot==scopeSlot;
    internal static WeaponPendingDecision ClassifyPending(bool windowActive,bool popupVisible,int scopeSlot,int lastSlotIconPressed,int observedWindowSlot,bool nativeHasRows)
    {
        if(!popupVisible)return WeaponPendingDecision.CancelClosed;
        if(!windowActive||!nativeHasRows)return WeaponPendingDecision.Wait;
        if(observedWindowSlot==scopeSlot)return WeaponPendingDecision.Capture;
        return WeaponCardRanking.IsGearSlot(observedWindowSlot)?WeaponPendingDecision.RebindToObservedSlot:WeaponPendingDecision.Wait;
    }
}
internal static class WeaponReorderRetryPolicy
{
    internal const float RetryIntervalSeconds=.1f,MaxRetrySeconds=4f;
    internal const int MaxRetryAttempts=40;
    internal static bool ShouldRetry(WeaponReorderResult result,int attempts,float elapsedSeconds)
        =>(result==WeaponReorderResult.Refused||result==WeaponReorderResult.RolledBack)&&attempts>=0&&attempts<MaxRetryAttempts&&float.IsFinite(elapsedSeconds)&&elapsedSeconds>=0f&&elapsedSeconds<MaxRetrySeconds;
}

internal sealed class WeaponReorderRetryState
{
    private object? owner;private long generation;private float nextTime,startTime;
    internal int Attempts{get;private set;}
    internal bool Active=>owner!=null;
    internal void Reset(){owner=null;generation=0;Attempts=0;}
    internal bool Schedule(object session,long gen,WeaponReorderResult result,float now)
    {
        if(session==null||!float.IsFinite(now)){Reset();return false;}
        if(result is WeaponReorderResult.Applied or WeaponReorderResult.RollbackFailed){Reset();return false;}
        if(!ReferenceEquals(owner,session)||generation!=gen){owner=session;generation=gen;startTime=now;Attempts=0;}
        if(!WeaponReorderRetryPolicy.ShouldRetry(result,Attempts,now-startTime)){Reset();return false;}
        nextTime=now+WeaponReorderRetryPolicy.RetryIntervalSeconds;Attempts++;return true;
    }
    // Consuming due check: a due window fires at most once (nextTime advances immediately). Any owner/generation
    // mismatch, invalid clock or elapsed budget >= MaxRetrySeconds resets and never fires (including first Tick after a stall).
    internal bool ShouldFire(object? session,long gen,float now)
    {
        if(owner==null)return false;
        float elapsed=now-startTime;
        if(session==null||!ReferenceEquals(owner,session)||generation!=gen||!float.IsFinite(now)||elapsed>=WeaponReorderRetryPolicy.MaxRetrySeconds||elapsed<0f){Reset();return false;}
        if(now<nextTime)return false;
        nextTime=now+WeaponReorderRetryPolicy.RetryIntervalSeconds;return true;
    }
}
internal readonly record struct WeaponRetryStep(bool ClearPrompt,string? StatusText,bool RetryPrompt,bool Applied,bool ReadOnlyFault);
/// <summary>Pure retry lifecycle and status-prompt ownership shared by WeaponCardOverlay and offline replay.</summary>
internal sealed class WeaponRetryController
{
    private readonly WeaponReorderRetryState state=new();private bool promptOwned;
    internal bool Active=>state.Active;internal int Attempts=>state.Attempts;
    internal void Reset(){state.Reset();promptOwned=false;}
    internal void ExternalStatusWritten()=>promptOwned=false;
    internal void SyncPrompt(bool owned)=>promptOwned=owned;
    private bool TakePrompt(){bool owned=promptOwned;promptOwned=false;return owned;}
    private void Stop(){state.Reset();promptOwned=false;}

    internal (bool Run,bool ClearPrompt) Poll(object? session,long generation,float now)
    {
        bool had=promptOwned;
        if(state.ShouldFire(session,generation,now))return (true,false); // due consumed once by ShouldFire
        if(had&&!state.Active)return (false,TakePrompt()); // expired/capped/session-lost reset clears stale pending prompt only if still ours
        return (false,false);
    }

    internal WeaponRetryStep Run(bool isRetry,object session,long generation,float now,bool canOperate,Func<bool> matches,Func<bool> orderable,Func<WeaponReorderResult> apply)
    {
        if(!canOperate){bool clear=TakePrompt();state.Reset();return new WeaponRetryStep(clear,null,false,false,false);}
        if(!matches())
        {
            bool clear=TakePrompt();state.Reset();
            return isRetry?new WeaponRetryStep(clear,null,false,false,false):new WeaponRetryStep(false,"列表不可确认 · 下次打开生效",false,false,false);
        }
        if(!orderable())
        {
            if(!isRetry){Stop();return new WeaponRetryStep(false,"列表不可确认 · 下次打开生效",false,false,false);}
            if(state.Schedule(session,generation,WeaponReorderResult.Refused,now))return new WeaponRetryStep(false,"原生布局稳定后自动排序…",true,false,false);
            Stop();return new WeaponRetryStep(false,"布局未稳 · 下次打开或重选生效",false,false,false);
        }
        var result=apply();
        if(result is WeaponReorderResult.Applied or WeaponReorderResult.RollbackFailed)
        {
            Stop();
            return new WeaponRetryStep(false,result==WeaponReorderResult.Applied?null:"布局异常已隔离",false,result==WeaponReorderResult.Applied,result==WeaponReorderResult.RollbackFailed);
        }
        if(state.Schedule(session,generation,result,now))return new WeaponRetryStep(false,"原生布局稳定后自动排序…",true,false,false);
        Stop();return new WeaponRetryStep(false,"布局未稳 · 下次打开或重选生效",false,false,false);
    }
}

internal readonly record struct WeaponFieldMeasure(string Group,float TextHeight,float DetailHeight);
internal readonly record struct WeaponPackedField(int Index,string Group,WeaponUiRect Text,WeaponUiRect Detail,bool Heading);
internal sealed record WeaponPackedCard(float Width,float Height,IReadOnlyList<WeaponPackedField> Fields);
/// <summary>Pure full-field packing. A noninteractive card may only be shown if every row fits; no ellipsis or scrolling fake.</summary>
internal static class WeaponCardPacker
{
    internal static float InnerWidth(float width,int columns)=>(width-20-(columns-1)*10)/columns;
    internal static WeaponPackedCard? Pack(float width,float maxHeight,float header,float rank,int font,int columns,IReadOnlyList<WeaponFieldMeasure> fields)
    {
        if(!float.IsFinite(width)||!float.IsFinite(maxHeight)||!float.IsFinite(header)||!float.IsFinite(rank)||width<=0||maxHeight<=0||header<0||rank<0||font<1||columns<1||columns>4||fields==null)return null;
        float inner=InnerWidth(width,columns),start=header+rank+(fields.Count>0?font+13:0),max=start;if(inner<=0||!float.IsFinite(start))return null;
        int per=(fields.Count+columns-1)/columns;var result=new List<WeaponPackedField>();
        for(int col=0;col<columns;col++)
        {
            float x=10+col*(inner+10),y=start;int end=Math.Min(fields.Count,(col+1)*per);string? previousGroup=null;
            for(int i=col*per;i<end;i++)
            {
                var field=fields[i];float th=field.TextHeight,dh=field.DetailHeight;if(!float.IsFinite(th)||!float.IsFinite(dh)||th<=0||dh<0)return null;
                string group=string.IsNullOrWhiteSpace(field.Group)?"属性":field.Group;
                if(!string.Equals(previousGroup,group,StringComparison.Ordinal)){float gh=font+6;result.Add(new(-1,group,new(x,y,inner,gh),default,true));y+=gh;previousGroup=group;}
                result.Add(new(i,group,new(x,y,inner,th),new(x,y+th,inner,dh),false));y+=th+dh+3;if(!float.IsFinite(y)||y>maxHeight)return null;
            }
            max=Math.Max(max,y);
        }
        float height=max+font+9;if(!float.IsFinite(height)||height>maxHeight)return null;
        var bounds=new WeaponUiRect(0,0,width,height);
        if(result.Any(x=>!bounds.Covers(x.Text)||(x.Detail.H>0&&!bounds.Covers(x.Detail))))return null;
        return new WeaponPackedCard(width,height,result);
    }
}

internal readonly record struct WeaponTooltipKey(object Data,object? Rating,nint Font,float Width,float Height)
{
    internal bool Matches(WeaponTooltipKey other)=>ReferenceEquals(Data,other.Data)&&ReferenceEquals(Rating,other.Rating)&&Font==other.Font&&Width==other.Width&&Height==other.Height;
}
internal sealed class WeaponTooltipCache<T> where T:class
{
    private WeaponTooltipKey? confirmedKey,failedKey;private T? confirmed;private double nextRetry;
    internal void Clear(){confirmedKey=null;failedKey=null;confirmed=null;nextRetry=0;}
    internal bool Lookup(WeaponTooltipKey next,double now,out T? current,out bool build)
    {
        if(confirmedKey is WeaponTooltipKey old&&old.Matches(next)&&confirmed!=null){current=confirmed;build=false;return true;}
        // A different weapon or font/viewport/score can never render the old field boxes, even during failure.
        confirmedKey=null;confirmed=null;current=null;
        build=!(failedKey is WeaponTooltipKey failed&&failed.Matches(next)&&double.IsFinite(now)&&now<nextRetry);
        return false;
    }
    internal T? Build(WeaponTooltipKey next,double now,Func<T?> build)
    {
        confirmedKey=null;confirmed=null;
        try
        {
            var complete=build();if(complete!=null){confirmed=complete;confirmedKey=next;failedKey=null;nextRetry=0;return complete;}
        }
        catch{/* renderer-only failure must not affect native input */}
        failedKey=next;nextRetry=double.IsFinite(now)?now+.5:0;return null;
    }
}

/// <summary>Restore native order while ownership is still live, then deactivate and always clear managed state.</summary>
internal static class WeaponPickerLifetime
{
    internal static bool RestoreThenDeactivate(Func<bool> restore,Func<bool> deactivate,Func<bool> cleanup)
    {
        bool restored=false,deactivated=false,cleaned=false;
        try{restored=restore();}catch{}finally
        {
            try{deactivated=deactivate();}catch{}finally{try{cleaned=cleanup();}catch{}}
        }
        return restored&&deactivated&&cleaned;
    }
}

internal static class WeaponNativeHitPolicy
{
    // Only a concrete top-hit weapon row, plus its own verified scroll container if present, can activate a star.
    // Other native controls, stale/unknown raycast, or a blank geometric coincidence are not ownership evidence.
    internal static bool Star(bool known,nint row,nint container,IReadOnlyCollection<nint> hits)
        =>known&&row!=0&&hits.Contains(row)&&hits.All(h=>h==row||h==container);
    internal static bool StarInteractive(bool known,nint row,nint container,IReadOnlyCollection<nint> hits,bool uniqueRowAtPointer,bool menuOpen)
        =>known&&row!=0&&uniqueRowAtPointer&&!menuOpen&&(hits.Count==0||Star(true,row,container,hits));
    internal static bool Header(bool known,nint container,IReadOnlyCollection<nint> hits)
        =>known&&hits.All(h=>h==container);
    // Our opened dropdown can cover native weapon rows, but not unrelated overlay controls.
    internal static bool Dropdown(bool known,nint container,IReadOnlyCollection<nint> hits,IReadOnlyCollection<nint> rows)
        =>known&&hits.All(h=>h==container||rows.Contains(h));
}

/// <summary>Production hook ownership seam. Failed cleanup retains uncertain refs; no second patch attempt.</summary>
internal sealed class WeaponHookOwnership<TPatch,TOverlay> where TPatch:class where TOverlay:class
{
    internal TPatch? Patch {get;set;}
    internal TOverlay? Overlay {get;set;}
    internal bool Quarantined {get;private set;}
    internal bool Ready {get;private set;}
    private bool closing,cleanupAttempted;
    internal bool CanInstall=>!Quarantined&&!closing&&Patch==null&&Overlay==null;
    internal bool CanDispatch=>Ready&&!Quarantined&&!closing;
    internal bool CanDrain=>Ready&&!closing;
    internal void Commit(){if(!Quarantined){Ready=true;cleanupAttempted=false;}}
    internal void Quarantine()=>Quarantined=true;
    internal bool SetEnabled(bool enabled,Func<bool,bool> transition,Action forceDisabled)
    {
        if(!CanDispatch)return false;
        try
        {
            if(transition(enabled))return true;
            if(enabled)return false; // enable refusal with known disabled ownership
        }
        catch{try{forceDisabled();}catch{}}
        Quarantine();return false;
    }
    internal bool Refresh(Func<bool> refresh)
    {
        if(!CanDispatch)return false;
        try{return refresh();}catch{return false;}
    }
    internal bool Cleanup(Func<TOverlay,bool> shutdown,Action<TOverlay> destroy,Action<TPatch> unpatch)
    {
        // Never retry an ambiguous native unpatch or object destruction, even on later Uninstall.
        if(closing||cleanupAttempted)return false;
        cleanupAttempted=true;closing=true;Ready=false;bool ok=true;
        try
        {
            var current=Overlay;
            if(current!=null)
            {
                bool stopped=false,destroyed=false;
                try{stopped=shutdown(current);}catch{}
                try{destroy(current);destroyed=true;}catch{}
                if(stopped&&destroyed)Overlay=null;else ok=false;
            }
            var patches=Patch;
            if(patches!=null){try{unpatch(patches);Patch=null;}catch{ok=false;}}
            if(!ok)Quarantined=true;
            return ok&&!Quarantined;
        }
        finally{closing=false;if(!Quarantined)cleanupAttempted=false;}
    }
}
