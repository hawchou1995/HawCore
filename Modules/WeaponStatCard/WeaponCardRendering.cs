using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using System.Diagnostics;
using UnityEngine;

namespace HawCore.WeaponStatCard;

internal sealed partial class WeaponCardOverlay
{
    private static readonly Color Background=Rgb(0x222724,.99f),Surface=Rgb(0x292F2B),HoverSurface=Rgb(0x353B36),LineColor=Rgb(0x4B544B),GridInk=Rgb(0x394148),Ink=Rgb(0xE3E7DF),Muted=Rgb(0xA6B0A7),Accent=Rgb(0xEAD53A),DataInk=Rgb(0x6FE3F2),KeyInk=Rgb(0xF2B44C),DarkInk=Rgb(0x20221A),PinHot=Rgb(0xFFF4B4);
    private static readonly Color CardBg=Rgb(0x1B1E21),CardLine=Rgb(0x363C42),CardRule=Rgb(0x2A2F34),CardInk=Rgb(0xF2F5F7),CardInk2=Rgb(0xC3CBD1),CardMuted=Rgb(0x8E99A1),CardDim=Rgb(0x7E8991),GradeB=Rgb(0xA8B6C1),GradeC=Rgb(0x7C8790);
    private static readonly string[] IconSourceNames={"native","cache","file"};
    private Font? ownFont,borrowedFont;private bool fontAttempted,fontPending,ownsFont,sharedFont;private int fontDeferFrame=-1;private int paintedFrame=-1;private long fontCreateTicks;
    private GUIStyle? normal,small,bold,center,wrap,detail,title,label,labelWrap,weight,score,value,valueWrap,unit,big,den,grade,sub;
    private sealed record StyleSet(int Size,nint Font,GUIStyle Normal,GUIStyle Small,GUIStyle Bold,GUIStyle Center,GUIStyle Wrap,GUIStyle Detail,GUIStyle Title,GUIStyle Label,GUIStyle LabelWrap,GUIStyle Weight,GUIStyle Score,GUIStyle Value,GUIStyle ValueWrap,GUIStyle Unit,GUIStyle Big,GUIStyle Den,GUIStyle Grade,GUIStyle Sub);
    private StyleSet? toolbarStyles,cardStyles;
    private readonly WeaponTooltipCache<CardLayout> cardCache=new();
    private Texture2D? starSolid,starOutline;private bool starAttempted;private double starNextTry;
    private sealed record TextOp(WeaponUiRect Rect,string Text,byte Style,Color Color);
    private sealed record RadarDraw(int[] Axes, double[] Scores, float Cx, float Cy, float Radius, Vector2[] Poly);
    private sealed record CardLayout(float Width,float Height,TextOp[] Ops,WeaponUiRect IconRect,float RankHeight,float Header,int FontSize,
        WeaponUiRect RadarRect,WeaponUiRect CurveRect,WeaponUiRect RadarPlot,WeaponUiRect CurvePlot,WeaponUiRect ReadoutRect,
        RadarDraw? Radar,WeaponCurveModel? CurveModel,double CurveXMax,double[] CurveXTicks,double[] CurveYTicks,bool Compact)
    {
        internal RadarDraw? RadarChart => Radar;
        internal WeaponUiRect ReadoutOpRect => ReadoutRect;
        internal WeaponUiRect[] GridCells { get; init; } = Array.Empty<WeaponUiRect>();
        internal Rule[] GridRules { get; init; } = Array.Empty<Rule>();
        internal WeaponUiRect[] KeyLabelRects { get; init; } = Array.Empty<WeaponUiRect>();
        internal int GridColumns { get; init; }
    }
    private sealed class IconState{internal Sprite? Sprite;internal double NextTry,NextRequest;internal nint GoodNative,BadNative,BadDraw,BadSprite,BadTex;internal int BadStreak;}
    private enum IconSource{Native,Cache,File}
    private readonly record struct IconCandidate(IconSource Source,Sprite? Sprite,Texture2D? Texture,nint Pointer);
    private readonly Dictionary<uint,IconState> iconCache=new();private readonly List<IconCandidate> iconCandidates=new(3);private WeaponCardFileIcon fileIcon=new();private WeaponUiRect lastInfo;private bool lastLayoutHasIcon;private float lastIconAspect=2f;
    private WeaponStatCardData? keepData;private WeaponCardRating? keepRating;private WeaponUiRect keepBox,keepRow,keepInfo,keepScreen;private long keepEpoch;private bool keepValid;private double keepUntil;private const double KeepGraceSeconds=0.5d;
    private WeaponStatCardData? queryData;private double queryMeters=double.NaN,queryTextAt=double.NaN;private string queryText="";
    private bool tabDiagArmed=true;private long tabFillTicks,tabLineTicks,tabLabelTicks,tabFirstLabelTicks;private int tabLabelCount;
    private const byte STitle=0,SNormal=1,SSmall=2,SBold=3,SCenter=4,SWrap=5,SDetail=6,SLabel=7,SLabelWrap=8,SWeight=9,SScore=10,SValue=11,SValueWrap=12,SUnit=13,SBig=14,SDen=15,SGrade=16,SSub=17;
    private readonly HashSet<string> iconDiagSeen=new();private const int IconDiagLimit=24;
    [HideFromIl2Cpp]
    private static Color Rgb(int rgb,float alpha=1f)=>new((rgb>>16&255)/255f,(rgb>>8&255)/255f,(rgb&255)/255f,alpha);
    [HideFromIl2Cpp]
    private static Rect RectOf(WeaponUiRect r)=>new(r.X,r.Y,r.W,r.H);
    [HideFromIl2Cpp]
    private static double Ms(long from,long to)=>(to-from)*1000d/Stopwatch.Frequency;
    private readonly Dictionary<string,int> stageDiagSeen=new();
    [HideFromIl2Cpp]
    private void Trace(string stage,long from,long to)
    {try{if(stageDiagSeen.TryGetValue(stage,out var seen)&&seen>=2)return;stageDiagSeen[stage]=seen+1;logger?.LogInfo($"[WeaponCardDiag] stage={stage} ms={Ms(from,to):0.00}");}catch{}}
    [HideFromIl2Cpp]
    private void TraceFirst(string stage,long ticks)
    {try{logger?.LogInfo($"[WeaponCardDiag] stage={stage} ms={Ms(0,ticks):0.00}");}catch{}}
    [HideFromIl2Cpp]
    private void TraceFont(int labels)
    {try{logger?.LogInfo($"[WeaponCardDiag] stage=toolbar-font path={(sharedFont?"shared":borrowedFont is not null?"borrowed":ownFont is not null?"own":"fallback")} pending={(fontPending?1:0)} labels={labels}");}catch{}}
    [HideFromIl2Cpp]
    private void Fault(string stage,string source,string phase,Exception error)
    {try{if(iconDiagSeen.Count>=IconDiagLimit)return;if(!iconDiagSeen.Add($"fault:{stage}:{source}:{phase}:{error.GetType().Name}"))return;logger?.LogWarning($"[WeaponCardDiag] fault stage={stage} source={source} phase={phase} type={error.GetType().Name}");}catch{}}
    [HideFromIl2Cpp]
    private void IconDrawn(string source)
    {try{if(iconDiagSeen.Count>=IconDiagLimit)return;if(!iconDiagSeen.Add("drawn:"+source))return;logger?.LogInfo($"[WeaponCardDiag] icon-drawn source={source}");}catch{}}
    [HideFromIl2Cpp]
    private void DropStyles()=>toolbarStyles=cardStyles=null;
    [HideFromIl2Cpp]
    private static void Fill(WeaponUiRect r,Color color)
    {if(!r.Valid)return;var white=Texture2D.whiteTexture;if(!WeaponCardRenderGuard.Alive(white))return;var old=GUI.color;try{GUI.color=color;GUI.DrawTexture(RectOf(r),white);}finally{GUI.color=old;}}
    [HideFromIl2Cpp]
    private static void Border(WeaponUiRect r,Color color)
    {if(!r.Valid)return;Fill(new(r.X,r.Y,r.W,1),color);Fill(new(r.X,r.Bottom-1,r.W,1),color);Fill(new(r.X,r.Y,1,r.H),color);Fill(new(r.Right-1,r.Y,1,r.H),color);}
    [HideFromIl2Cpp]
    private static void Label(WeaponUiRect r,string text,GUIStyle style,Color color)
    {if(!r.Valid||string.IsNullOrEmpty(text))return;var before=GUI.color;var content=GUI.contentColor;try{GUI.color=Color.white;GUI.contentColor=Color.white;style.normal.textColor=color;GUI.Label(RectOf(r),text,style);}finally{GUI.color=before;GUI.contentColor=content;}}
    [HideFromIl2Cpp]
    private GUIStyle CreateStyle(int size,TextAnchor alignment,Font? font,bool heavy=false,bool wordwrap=false)
    {
        // Own the style; never retain a clone of another mod's mutable skin. Color is assigned per label.
        var style=new GUIStyle(){fontSize=size,alignment=alignment,fontStyle=heavy?FontStyle.Bold:FontStyle.Normal,wordWrap=wordwrap,richText=false,clipping=TextClipping.Clip,padding=new RectOffset(0,0,0,0)};
        if(font is not null){try{style.font=font;}catch{}}return style;
    }
    private Font? CurrentFont
    {
        get
        {
            var font=WeaponCardRenderGuard.FontOrNull(ownFont)??WeaponCardRenderGuard.FontOrNull(borrowedFont);
            if(font is not null)return font;
            try{return WeaponCardRenderGuard.FontOrNull(GUI.skin?.label?.font);}catch{return null;}
        }
    }
    [HideFromIl2Cpp]
    private void EnsureFont()
    {
        fontCreateTicks=0;
        if(!fontAttempted)
        {
            fontAttempted=true;
            if(ReadableFontCache.TryBorrow(out var shared)){borrowedFont=shared;sharedFont=true;}
            else
            {
                try{if(WeaponCardUi.TryReuseFont(GUI.skin,out var borrowed))borrowedFont=borrowed;}catch{borrowedFont=null;}
            }
            if(borrowedFont is null){fontPending=true;fontDeferFrame=Time.frameCount;}
            return;
        }
        if(borrowedFont is not null&&!WeaponCardRenderGuard.Alive(borrowedFont))
        {
            borrowedFont=null;sharedFont=false;DropStyles();tabDiagArmed=true;
            if(ownFont is null){fontPending=true;fontDeferFrame=Time.frameCount;}
        }
        if(!WeaponCardRenderGuard.Alive(ownFont)){if(ownFont is not null){fontPending=true;fontDeferFrame=Time.frameCount;DropStyles();tabDiagArmed=true;}ownFont=null;ownsFont=false;}
        if(fontPending&&Time.frameCount>fontDeferFrame)
        {
            fontPending=false;
            long started=Stopwatch.GetTimestamp();
            try
            {
                if(ReadableFontCache.TryBorrow(out var shared)){borrowedFont=shared;sharedFont=true;}
                else{ownFont=ReadableFontCache.CreateOwned();ownsFont=ownFont is not null;}
            }
            catch{ownFont=null;ownsFont=false;}
            fontCreateTicks=Stopwatch.GetTimestamp()-started;
        }
    }
    // While the own Chinese font is still pending, defer the frame even when GUI.skin is empty: drawing
    // or measuring with Unity's default fallback font on that frame builds a throwaway atlas and hitches.
    [HideFromIl2Cpp]
    private bool DeferPendingFontFrame()=>fontPending&&ownFont is null&&borrowedFont is null;
    [HideFromIl2Cpp]
    private void EnsureStyles(int size,bool card=false)
    {
        var font=CurrentFont;var identity=WeaponCardRenderGuard.PointerOf(font);
        var styles=card?cardStyles:toolbarStyles;
        if(styles==null||styles.Size!=size||styles.Font!=identity)
        {
            var titleStyle=CreateStyle(size+2,TextAnchor.UpperLeft,font,true,true);titleStyle.richText=true;
            int labelSize=Math.Clamp(size-2,12,13),valueSize=Math.Clamp(size+3,16,19),smallSize=Math.Max(9,labelSize-1);
            styles=new StyleSet(size,identity,CreateStyle(size,TextAnchor.MiddleLeft,font),CreateStyle(Math.Max(10,size-2),TextAnchor.MiddleLeft,font),CreateStyle(size+2,TextAnchor.UpperLeft,font,true,true),CreateStyle(size,TextAnchor.MiddleCenter,font),CreateStyle(size,TextAnchor.UpperLeft,font,false,true),CreateStyle(Math.Max(10,size-2),TextAnchor.UpperLeft,font,false,true),titleStyle,
                CreateStyle(labelSize,TextAnchor.UpperLeft,font),CreateStyle(labelSize,TextAnchor.UpperLeft,font,false,true),CreateStyle(smallSize,TextAnchor.UpperLeft,font),CreateStyle(labelSize,TextAnchor.UpperRight,font),CreateStyle(valueSize,TextAnchor.UpperLeft,font,true),CreateStyle(valueSize,TextAnchor.UpperLeft,font,true,true),CreateStyle(smallSize,TextAnchor.UpperLeft,font),CreateStyle(Math.Clamp(size*5/2,26,40),TextAnchor.UpperRight,font,true),CreateStyle(Math.Max(10,size-1),TextAnchor.UpperRight,font),CreateStyle(Math.Clamp(size*2,24,34),TextAnchor.MiddleCenter,font,true),CreateStyle(size,TextAnchor.UpperLeft,font,false,true));
            if(card)cardStyles=styles;else toolbarStyles=styles;
        }
        normal=styles.Normal;small=styles.Small;bold=styles.Bold;center=styles.Center;wrap=styles.Wrap;detail=styles.Detail;title=styles.Title;
        label=styles.Label;labelWrap=styles.LabelWrap;weight=styles.Weight;score=styles.Score;value=styles.Value;valueWrap=styles.ValueWrap;unit=styles.Unit;big=styles.Big;den=styles.Den;grade=styles.Grade;sub=styles.Sub;
    }
    [HideFromIl2Cpp]
    private GUIStyle StyleOf(byte style)=>style switch{STitle=>title!,SNormal=>normal!,SSmall=>small!,SBold=>bold!,SCenter=>center!,SWrap=>wrap!,SDetail=>detail!,SLabel=>label!,SLabelWrap=>labelWrap!,SWeight=>weight!,SScore=>score!,SValue=>value!,SValueWrap=>valueWrap!,SUnit=>unit!,SBig=>big!,SDen=>den!,SGrade=>grade!,SSub=>sub!,_=>normal!};
    [HideFromIl2Cpp]
    private bool ReleaseStarTextures()
    {
        bool ok=true;
        if(StarTextureAlive(starSolid)){try{UnityEngine.Object.Destroy(starSolid!);}catch{ok=false;}}
        if(StarTextureAlive(starOutline)){try{UnityEngine.Object.Destroy(starOutline!);}catch{ok=false;}}
        starSolid=starOutline=null;return ok;
    }
    [HideFromIl2Cpp]
    private bool ReleaseRendering()
    {
        bool ok=true;
        if(ownsFont&&WeaponCardRenderGuard.Alive(ownFont)){try{UnityEngine.Object.Destroy(ownFont!);}catch{ok=false;}}
        if(!ReleaseStarTextures())ok=false;
        ownFont=borrowedFont=null;ownsFont=false;sharedFont=false;fontAttempted=fontPending=false;fontDeferFrame=-1;paintedFrame=-1;fontCreateTicks=0;
        starAttempted=false;starNextTry=0;normal=small=bold=center=wrap=detail=title=label=labelWrap=weight=score=value=valueWrap=unit=big=den=grade=sub=null;toolbarStyles=cardStyles=null;
        cardCache.Clear();iconCache.Clear();iconCandidates.Clear();tabDiagArmed=true;tabFillTicks=tabLineTicks=tabLabelTicks=tabFirstLabelTicks=0;tabLabelCount=0;lastInfo=default;lastLayoutHasIcon=false;lastIconAspect=2f;keepData=null;keepRating=null;keepBox=default;keepRow=default;keepInfo=default;keepValid=false;keepUntil=0;queryData=null;queryMeters=double.NaN;queryTextAt=double.NaN;queryText="";try{fileIcon.Clear();}catch{ok=false;}return ok;
    }
    [HideFromIl2Cpp]
    private void Render(Frame frame)
    {
        iconCandidates.Clear();
        if(active==null||state==null){ClearHoverKeep();return;}
        var depth=GUI.depth;var oldColor=GUI.color;var matrix=GUI.matrix;
        long t0=Stopwatch.GetTimestamp(),t=t0;
        try
        {
            EnsureFont();if(DeferPendingFontFrame()){paintedFrame=-1;return;}paintedFrame=Time.frameCount;GUI.depth=-400;int baseSize=Math.Clamp(Mathf.RoundToInt(frame.Screen.H/85),12,18);
            {long n=Stopwatch.GetTimestamp();long created=fontCreateTicks;long styleStart=Stopwatch.GetTimestamp();EnsureStyles(baseSize);long s=Stopwatch.GetTimestamp();Trace("font-resolve",t,n-created);Trace("font-create",0,created);Trace("style",styleStart,s);t=s;}
            long tToolbar=t;
            var hit=Hit(frame);var sort=state.GetSort(active.Scope);bool ranked=WeaponCardRanking.IsRankedSlot(active.Scope.Slot)&&!readOnlyPopup;
            {long n=Stopwatch.GetTimestamp();Trace("toolbar-hit",tToolbar,n);t=n;}
            if(frame.Controls.Valid)
            {
                string metric=WeaponSortMenuPolicy.ToolbarLabel(sort.Metric);
                // Let the user read the selected metric in a compact native header; expanded dropdown carries full names.
                if(frame.Controls.Metric.W<100&&sort.Metric==1)metric="弱点DPS";
                DrawTabControl(frame.Controls.Metric,metric+" ▾",ranked,hit.Kind==WeaponControlKind.Metric,menu==WeaponControlKind.Metric);
                DrawTabControl(frame.Controls.Direction,(sort.Descending?"降序":"升序")+" ▾",ranked,hit.Kind==WeaponControlKind.Direction,menu==WeaponControlKind.Direction);
                DrawTabControl(frame.Controls.Reset,"清排序",ranked,hit.Kind==WeaponControlKind.Reset,false);
                if(!string.IsNullOrEmpty(status))Fill(new(frame.Controls.Metric.X,frame.Controls.Metric.Bottom-2,frame.Controls.Metric.W,2),Accent);
            }
            if(tabDiagArmed){tabDiagArmed=false;TraceFirst("toolbar-fill",tabFillTicks);TraceFirst("toolbar-line",tabLineTicks);TraceFirst("toolbar-label",tabLabelTicks);TraceFirst("toolbar-label-first",tabFirstLabelTicks);TraceFirst("toolbar-label-rest",tabLabelTicks-tabFirstLabelTicks);TraceFont(tabLabelCount);}
            {long n=Stopwatch.GetTimestamp();Trace("toolbar-tabs",t,n);Trace("toolbar",tToolbar,n);t=n;}
            foreach(var row in frame.Rows)
            {
                if(!row.Star.Valid||row.Entry.Data==null)continue;
                bool pinned=state.IsPinned(active.Scope,row.Entry.Data.StableId),over=hit.Kind==WeaponControlKind.Star&&hit.Key==row.Entry.Data.StableId;
                // Star-shaped paint only: no square border or hover plate; fill and tone keep pinned and hover states distinct.
                try{DrawStar(row.Star,pinned,over,over?(pinned?PinHot:Accent):pinned?Accent:Muted);}catch(Exception error){Fault("star-draw","star","paint",error);}
                if(WeaponCardRanking.IsRankedSlot(active.Scope.Slot)&&ratings.TryGetValue((active.Scope.Slot,row.Entry.Data.StableId),out var rowRating))
                {
                    var grade=new WeaponUiRect(row.Star.X-28,row.Star.Y,26,row.Star.H);
                    if(row.Row.W>=128&&row.Row.Covers(grade)){try{Label(grade,rowRating.Grade??"—",center!,rowRating.Grade=="S"?Accent:Muted);}catch(Exception error){Fault("star-grade","star","label",error);DropStyles();}}
                }
            }
            {long n=Stopwatch.GetTimestamp();Trace("stars",t,n);t=n;}
            foreach(var option in frame.Menu)DrawControl(option.Rect,option.Label,true,hit==option.Control,false);
            if(!frame.CursorValid||press.Owned||menu!=WeaponControlKind.None){ClearHoverKeep();return;}
            if(frame.Rows.Any(row=>row.Star.Contains(frame.X,frame.Y))){ClearHoverKeep();return;}
            if(hit.Valid)
            {
                ClearHoverKeep();
                if(!string.IsNullOrEmpty(status)&&hit.Kind is WeaponControlKind.Metric or WeaponControlKind.Direction or WeaponControlKind.Reset)
                {
                    var box=WeaponPickerGeometry.Tooltip(frame.Controls.Metric,frame.Screen,Math.Min(280,frame.Screen.W-16),32);
                    Fill(box,Background);Border(box,Accent);Label(new(box.X+6,box.Y,box.W-12,box.H),status,small!,Accent);
                }
                return; // no stat card while hovering star, dropdown, clear or held controls
            }
            double now=Time.realtimeSinceStartup;
            Entry? hovered=null;int hoveredCount=0;WeaponUiRect hoveredRow=default;
            foreach(var row in frame.Rows){if(row.Hovered&&row.Entry.Data!=null){hovered=row.Entry;hoveredRow=row.Row;hoveredCount++;}}
            if(hoveredCount>1){ClearHoverKeep();return;}
            Entry? entry=null;WeaponCardRating? rating=null;bool keeping=false;
            // Anchor: a drifted native InfoBox of the same hovered card keeps the first anchored geometry instead of tracking the mouse.
            WeaponUiRect info=frame.Info;
            if(hoveredCount==1)
            {
                entry=hovered!;ratings.TryGetValue((active.Scope.Slot,entry.Data!.StableId),out rating);
                if(SameAnchor(frame,entry.Data!,hoveredRow)){info=keepInfo;keeping=true;keepUntil=now+KeepGraceSeconds;}
            }
            else if(keepValid&&keepData!=null&&keepBox.Valid&&frame.Info.Valid&&now<=keepUntil&&keepEpoch==frame.Epoch&&keepScreen==frame.Screen)
            {
                // Bridge is judged against the live row and the fixed card; a row move that does not track Info is a real scroll.
                RowHit? live=null;
                foreach(var row in frame.Rows)if(ReferenceEquals(row.Entry.Data,keepData)){live=row;break;}
                if(live==null||!live.Row.Valid||!SameDrift(live.Row,frame.Info,keepRow,keepInfo)){ClearHoverKeep();return;}
                bool inCard=keepBox.Contains(frame.X,frame.Y);
                if(!inCard&&!KeepBridgeContains(live.Row,keepBox,frame.X,frame.Y)){ClearHoverKeep();return;}
                entry=live.Entry;rating=keepRating;keeping=true;info=keepInfo;
                if(ratings.TryGetValue((active.Scope.Slot,entry.Data!.StableId),out var fresh)&&!ReferenceEquals(fresh,keepRating))rating=fresh;
                if(inCard)keepUntil=now+KeepGraceSeconds;
            }
            else{ClearHoverKeep();return;}
            if(!info.Valid){ClearHoverKeep();return;}
            if(!keeping){keepRow=hoveredRow;keepUntil=now+KeepGraceSeconds;}
            DrawCard(frame,entry!,rating,info);
            if(!keepValid)keepUntil=0;
            {long n=Stopwatch.GetTimestamp();Trace("card",t,n);t=n;}
            {long n=Stopwatch.GetTimestamp();Trace("card",t,n);t=n;}
        }
        catch(Exception error){Fault("render","overlay","render",error);DropStyles();}
        finally{GUI.depth=depth;GUI.color=oldColor;GUI.matrix=matrix;}
    }
    [HideFromIl2Cpp]
    private void DrawTabControl(WeaponUiRect rect,string text,bool available,bool hover,bool selected)
    {
        if(!rect.Valid)return;
        var fill=selected?Accent:hover&&available?HoverSurface:Surface;var line=available&&(selected||hover)?Accent:LineColor;
        float cut=Math.Clamp(rect.H*.18f,3,8);
        long f0=tabDiagArmed?Stopwatch.GetTimestamp():0;
        Fill(new(rect.X,rect.Y,rect.W-cut,cut),fill);Fill(new(rect.X,rect.Y+cut,rect.W,rect.H-cut),fill);
        for(int i=0;i<(int)Math.Ceiling(cut);i++){float h=Math.Min(1,cut-i);if(h>0)Fill(new(rect.Right-cut,rect.Y+i,Math.Min(cut,i+1),h),fill);}
        Fill(new(rect.X,rect.Y,rect.W-cut,1),line);Fill(new(rect.X,rect.Y,1,rect.H),line);Fill(new(rect.Right-1,rect.Y+cut,1,rect.H-cut),line);Fill(new(rect.X,rect.Bottom-1,rect.W,1),line);
        long l0=tabDiagArmed?Stopwatch.GetTimestamp():0;
        DrawLine(new(rect.Right-cut,rect.Y),new(rect.Right,rect.Y+cut),1,line);
        long b0=tabDiagArmed?Stopwatch.GetTimestamp():0;
        Label(new(rect.X+3,rect.Y,rect.W-6,rect.H),text,center!,selected?DarkInk:available?Ink:Muted);
        if(tabDiagArmed){long b1=Stopwatch.GetTimestamp();tabFillTicks+=l0-f0;tabLineTicks+=b0-l0;tabLabelTicks+=b1-b0;if(tabLabelCount++==0)tabFirstLabelTicks=b1-b0;}
    }
    [HideFromIl2Cpp]
    private void DrawControl(WeaponUiRect rect,string text,bool available,bool hover,bool selected)
    {
        Fill(rect,selected?Accent:hover&&available?HoverSurface:Surface);Border(rect,available&&(selected||hover)?Accent:LineColor);Label(rect,text,center!,selected?DarkInk:available?Ink:Muted);
    }
    [HideFromIl2Cpp]
    private static void DrawLine(Vector2 a,Vector2 b,float thickness,Color color)
    {
        var delta=b-a;float length=delta.magnitude;if(!(length>.1f)||!float.IsFinite(length))return;
        var matrix=GUI.matrix;try{GUIUtility.RotateAroundPivot(Mathf.Atan2(delta.y,delta.x)*Mathf.Rad2Deg,a);Fill(new(a.x,a.y-thickness*.5f,length,thickness),color);}finally{GUI.matrix=matrix;}
    }
    [HideFromIl2Cpp]
    private static bool StarTextureAlive(Texture2D? texture)
    {
        if(texture is null)return false;
        try
        {
            // Collected wrappers must never reach a Unity overload; destroyed natives keep a stale non-zero pointer.
            if(texture.WasCollected||texture.Pointer==IntPtr.Zero)return false;
            return texture!=null;
        }
        catch{return false;}
    }
    [HideFromIl2Cpp]
    private void DrawStar(WeaponUiRect rect,bool pinned,bool hover,Color color)
    {
        if(!rect.Valid)return;
        double now=Time.realtimeSinceStartup;
        if(!starAttempted&&now>=starNextTry)
        {
            starAttempted=true;
            try{starSolid=WeaponCardRenderGuard.BuildStarTexture(true);starOutline=WeaponCardRenderGuard.BuildStarTexture(false);}
            catch(Exception error){ReleaseStarTextures();starAttempted=false;starNextTry=now+1d;Fault("star-build","star","build",error);}
        }
        if((starSolid is not null||starOutline is not null)&&(!StarTextureAlive(starSolid)||!StarTextureAlive(starOutline)))
        {
            ReleaseStarTextures();
            if(starAttempted){starAttempted=false;starNextTry=now+1d;}
        }
        var texture=pinned?starSolid:starOutline;
        if(texture is not null)
        {
            var old=GUI.color;
            try{GUI.color=color;GUI.DrawTexture(RectOf(rect),texture);return;}
            catch(Exception error){Fault("star-texture","star","draw",error);ReleaseStarTextures();starAttempted=false;starNextTry=now+1d;}
            finally{GUI.color=old;}
        }
        // Compatibility fallback if dynamic textures cannot be created or were collected on this Unity build.
        try
        {
            Vector2 center=new(rect.X+rect.W*.5f,rect.Y+rect.H*.5f);float outer=Math.Min(rect.W,rect.H)*.34f;Vector2 last=default,first=default;
            float width=pinned?2.2f:hover?1.8f:1.25f;
            for(int i=0;i<10;i++)
            {
                float a=-Mathf.PI*.5f+i*Mathf.PI/5f,r=i%2==0?outer:outer*.43f;
                Vector2 p=center+new Vector2(Mathf.Cos(a)*r,Mathf.Sin(a)*r);
                if(i==0)first=p;else DrawLine(last,p,width,color);
                if(pinned)DrawLine(center,p,hover?2.4f:2,color);last=p;
            }
            DrawLine(last,first,width,color);
        }
        catch(Exception error){Fault("star-vector","star","vector",error);}
    }
    [HideFromIl2Cpp]
    private static double IconBackoff(int streak)=>streak<2 ? .25d : streak==2 ? .5d : streak==3 ? 1d : streak==4 ? 2d : 3d;
    [HideFromIl2Cpp]
    private static bool IconReadable(Sprite? sprite,out Exception? error)
    {
        error=null;
        if(!WeaponCardRenderGuard.Alive(sprite))return false;
        try
        {
            var texture=sprite!.texture;
            if(!WeaponCardRenderGuard.Alive(texture)||texture!.width<=0||texture.height<=0)return false;
            var source=sprite.textureRect;
            if(source.width<=0||source.height<=0)source=sprite.rect;
            return source.width>0&&source.height>0;
        }
        catch(Exception exception){error=exception;return false;}
    }
    [HideFromIl2Cpp]
    private static nint IconTexturePointer(Sprite? sprite)
    {
        if(sprite is null)return 0;
        try{return WeaponCardRenderGuard.PointerOf(sprite.texture);}
        catch{return 0;}
    }
    [HideFromIl2Cpp]
    private bool TryFileIcon(uint checksum,double now,out IconCandidate candidate)
    {
        candidate=default;Texture2D? file=null;
        try{file=fileIcon.TryGet(checksum,now);}catch(Exception error){Fault("card-file-icon","file","read",error);return false;}
        if(file is null||!WeaponCardRenderGuard.Alive(file)||file.width<=0||file.height<=0)return false;
        candidate=new IconCandidate(IconSource.File,null,file,WeaponCardRenderGuard.PointerOf(file));return true;
    }
    [HideFromIl2Cpp]
    private bool TryCacheIcon(uint checksum,double now,bool allowLookup,out IconCandidate candidate)
    {
        candidate=default;
        if(!iconCache.TryGetValue(checksum,out var state))return false;
        Sprite? cached=state.Sprite;
        if(cached is not null)
        {
            if(!WeaponCardRenderGuard.Alive(cached)){state.Sprite=null;return false;}
            nint p=WeaponCardRenderGuard.PointerOf(cached);
            if(p==state.BadSprite)
            {
                if(now>=state.NextTry){state.BadStreak++;state.NextTry=now+IconBackoff(state.BadStreak);}
                state.Sprite=null;return false;
            }
            candidate=new IconCandidate(IconSource.Cache,cached,null,p);return true;
        }
        if(!allowLookup)return false;
        try
        {
            if(HawReplayUI.GearIcons.TryGetDrawn(checksum,out var sprite)&&WeaponCardRenderGuard.Alive(sprite))
            {
                nint p=WeaponCardRenderGuard.PointerOf(sprite);
                if(p==state.BadSprite){if(now<state.NextTry)return false;state.BadSprite=0;}
                // Same failed native pointer still cooling: never re-offer that sprite/texture as a cache candidate.
                else if(p==state.BadDraw&&now<state.NextTry&&IconTexturePointer(sprite)==state.BadTex)return false;
                state.Sprite=sprite;state.BadSprite=0;
                candidate=new IconCandidate(IconSource.Cache,sprite,null,p);return true;
            }
        }
        catch(Exception error){Fault("icon-cache","cache","lookup",error);}
        return false;
    }
    // Ordered candidates for the hovered checksum; a failed draw never short-circuits the next source.
    [HideFromIl2Cpp]
    private void CollectIconCandidates(Entry entry,uint checksum,Gear.GearIDRange? range,double now,List<IconCandidate> candidates)
    {
        IconState? state=null;
        if(checksum!=0&&!iconCache.TryGetValue(checksum,out state)){state=new IconState();iconCache[checksum]=state;}
        bool cooling=state is not null&&now<state.NextTry;
        Sprite? native=null;
        try{native=entry.Item?.m_icon?.sprite;}catch(Exception error){Fault("icon-native","native","property",error);}
        nint nativePtr=WeaponCardRenderGuard.PointerOf(native);
        bool blocked=state is not null&&nativePtr!=0&&(state.BadNative==nativePtr||state.BadDraw==nativePtr||state.BadSprite==nativePtr)&&cooling;
        bool nativeUsable=false;
        if(native is not null&&nativePtr!=0&&!blocked)
        {
            Exception? error=null;
            if(IconReadable(native,out error))
            {
                // Readability is not draw success: a readable sprite that keeps failing to draw must keep its backoff.
                if(state is not null){state.GoodNative=nativePtr;state.BadNative=0;}
                candidates.Add(new IconCandidate(IconSource.Native,native,null,nativePtr));nativeUsable=true;
            }
            else
            {
                if(error is not null)Fault("icon-native","native","readable",error);
                if(state is not null){state.BadNative=nativePtr;state.GoodNative=0;state.BadStreak++;state.NextTry=now+IconBackoff(state.BadStreak);}
            }
        }
        // Only consult the gear cache when native is unusable; a failed native draw probes it on demand.
        bool allowLookup=!nativeUsable&&!cooling;
        if((allowLookup||state?.Sprite is not null)&&TryCacheIcon(checksum,now,allowLookup,out var cachedCandidate))
        {
            // A borrowed cache sprite whose texture is no longer readable is dropped instead of being
            // offered as a draw candidate every frame; a later cache entry or the native job takes over.
            Exception? cacheError=null;
            if(cachedCandidate.Sprite is not null&&IconReadable(cachedCandidate.Sprite,out cacheError))candidates.Add(cachedCandidate);
            else
            {
                if(cacheError is not null)Fault("icon-cache","cache","readable",cacheError);
                if(state is not null){state.Sprite=null;state.BadSprite=cachedCandidate.Pointer;state.BadStreak++;state.NextTry=now+IconBackoff(state.BadStreak);}
            }
        }
        bool fileProbed=candidates.Count==0;
        if(fileProbed&&TryFileIcon(checksum,now,out var file))candidates.Add(file);
        if(candidates.Count==0&&!cooling&&range!=null&&(state is null||now>=state.NextRequest))
        {
            try{Gear.GearManager.PostIconJobs(range);}catch(Exception error){Fault("icon-request","native","request",error);}
            if(state is not null)state.NextRequest=now+3d;
        }
        if(candidates.Count==0&&state is not null&&now>=state.NextTry)state.NextTry=now+.25d;
    }
    [HideFromIl2Cpp]
    private bool DrawIconSprite(WeaponUiRect rect,Sprite sprite,out string phase)
    {
        phase="readable";
        if(!rect.Valid||!WeaponCardRenderGuard.Alive(sprite))return false;
        var texture=sprite.texture;
        if(!WeaponCardRenderGuard.Alive(texture))return false;
        phase="size";
        int tw=texture!.width,th=texture.height;
        if(tw<=0||th<=0)return false;
        phase="uv";
        var source=sprite.textureRect;
        // Graphics.DrawTexture samples normalized UV with a bottom-left origin; reject a textureRect that
        // is not a finite, positive, in-bounds pixel rect instead of passing pixels as UV.
        if(!float.IsFinite(source.x)||!float.IsFinite(source.y)||!float.IsFinite(source.width)||!float.IsFinite(source.height)
            ||source.width<=0||source.height<=0||source.x<0||source.y<0||source.x+source.width>tw+.01f||source.y+source.height>th+.01f)return false;
        float aspect=source.width/source.height,w=rect.W,h=rect.H;
        if(aspect>w/h)h=w/aspect;else w=h*aspect;
        var fit=new WeaponUiRect(rect.X+(rect.W-w)*.5f,rect.Y+(rect.H-h)*.5f,w,h);
        bool atlas=source.x>.5f||source.y>.5f||source.width<tw-.5f||source.height<th-.5f;
        phase=atlas?"draw-atlas":"draw-whole";
        var old=GUI.color;
        try
        {
            GUI.color=Color.white;
            if(!atlas){GUI.DrawTexture(RectOf(fit),texture);return true;}
            // Pixel textureRect converted to normalized UV (bottom-left origin); Unity 2019.4 documents
            // the neutral Graphics.DrawTexture tint as (.5,.5,.5,.5).
            var uv=new Rect(source.x/tw,source.y/th,source.width/tw,source.height/th);
            Graphics.DrawTexture(RectOf(fit),texture,uv,0,0,0,0,new Color(.5f,.5f,.5f,.5f));
            return true;
        }
        finally{GUI.color=old;}
    }
    [HideFromIl2Cpp]
    private static bool DrawTextureFit(WeaponUiRect rect,Texture2D texture)
    {
        if(!rect.Valid||!WeaponCardRenderGuard.Alive(texture))return false;
        if(texture.width<=0||texture.height<=0)return false;
        float aspect=texture.width/(float)texture.height,w=rect.W,h=rect.H;
        if(aspect>w/h)h=w/aspect;else w=h*aspect;
        var fit=new WeaponUiRect(rect.X+(rect.W-w)*.5f,rect.Y+(rect.H-h)*.5f,w,h);
        var old=GUI.color;
        try{GUI.color=Color.white;GUI.DrawTexture(RectOf(fit),texture);return true;}
        finally{GUI.color=old;}
    }
    [HideFromIl2Cpp]
    private void MarkIconFailed(IconCandidate candidate,uint checksum,double now)
    {
        if(!iconCache.TryGetValue(checksum,out var failed))return;
        var pointer=candidate.Pointer;
        if(pointer==0)return;
        bool borrowed=candidate.Source==IconSource.Cache||(failed.Sprite is not null&&WeaponCardRenderGuard.PointerOf(failed.Sprite)==pointer);
        if(borrowed)failed.Sprite=null;
        failed.GoodNative=0;failed.BadStreak++;
        failed.NextTry=now+IconBackoff(failed.BadStreak);
        if(borrowed)failed.BadSprite=pointer;else{failed.BadDraw=pointer;failed.BadTex=IconTexturePointer(candidate.Sprite);}
    }
    [HideFromIl2Cpp]
    private void MarkIconDrawn(IconCandidate candidate,uint checksum)
    {
        if(candidate.Source==IconSource.File||candidate.Pointer==0||!iconCache.TryGetValue(checksum,out var state))return;
        if(candidate.Source==IconSource.Native)
        {
            state.GoodNative=candidate.Pointer;state.BadNative=0;state.BadDraw=0;state.BadSprite=0;state.BadTex=0;state.BadStreak=0;state.NextTry=0;
            return;
        }
        // A fallback pointer that draws must not erase another failing pointer's record or its backoff.
        if(candidate.Pointer==state.BadSprite)state.BadSprite=0;
        if(candidate.Pointer==state.BadDraw&&IconTexturePointer(candidate.Sprite)==state.BadTex){state.BadDraw=0;state.BadTex=0;}
        if(state.BadDraw==0&&state.BadNative==0){state.BadSprite=0;state.BadTex=0;state.BadStreak=0;state.NextTry=0;}
    }
    [HideFromIl2Cpp]
    private bool DrawOneIcon(WeaponUiRect rect,uint checksum,IconCandidate candidate,double now)
    {
        string source=IconSourceNames[(int)candidate.Source];
        string phase="draw";bool drawn=false;
        try{drawn=candidate.Sprite is not null?DrawIconSprite(rect,candidate.Sprite,out phase):DrawTextureFit(rect,candidate.Texture!);}
        catch(Exception error){Fault("card-icon",source,phase,error);}
        if(drawn){IconDrawn(source);MarkIconDrawn(candidate,checksum);return true;}
        if(candidate.Source==IconSource.File){if(candidate.Texture is not null)fileIcon.InvalidateTexture(now);}
        else MarkIconFailed(candidate,checksum,now);
        return false;
    }
    [HideFromIl2Cpp]
    private void DrawCardIcon(WeaponUiRect rect,uint checksum,bool fileProbed,List<IconCandidate> candidates,double now)
    {
        foreach(var candidate in candidates){if(DrawOneIcon(rect,checksum,candidate,now))return;}
        if(TryCacheIcon(checksum,now,true,out var cached)&&DrawOneIcon(rect,checksum,cached,now))return;
        if(!fileProbed&&TryFileIcon(checksum,now,out var file))DrawOneIcon(rect,checksum,file,now);
    }
    [HideFromIl2Cpp]
    private static float IconAspect(IconCandidate candidate,float fallback=2f)
    {
        try
        {
            if(candidate.Sprite is not null&&WeaponCardRenderGuard.Alive(candidate.Sprite))
            {
                var s=candidate.Sprite.textureRect;
                if(!(s.width>0&&s.height>0))s=candidate.Sprite.rect;
                if(s.width>0&&s.height>0&&float.IsFinite(s.width/s.height))return s.width/s.height;
            }
            if(candidate.Texture is not null&&WeaponCardRenderGuard.Alive(candidate.Texture)&&candidate.Texture.width>0&&candidate.Texture.height>0)return candidate.Texture.width/(float)candidate.Texture.height;
        }
        catch{}
        return fallback;
    }
    [HideFromIl2Cpp]
    private void ClearHoverKeep()
    {
        keepData=null;keepRating=null;keepBox=default;keepRow=default;keepInfo=default;keepScreen=default;keepEpoch=0;keepValid=false;keepUntil=0;
        queryData=null;queryMeters=double.NaN;queryTextAt=double.NaN;queryText="";
    }
    [HideFromIl2Cpp]
    private static bool KeepBridgeContains(WeaponUiRect row,WeaponUiRect box,float x,float y)
    {
        if(!row.Valid||!box.Valid)return false;
        float left=row.Right,right=box.X,top=Math.Min(row.Y,box.Y),bottom=Math.Max(row.Bottom,box.Bottom);
        return right>left&&float.IsFinite(left)&&float.IsFinite(right)&&x>=left&&x<=right&&y>=top&&y<=bottom;
    }
    [HideFromIl2Cpp]
    private static bool SameDrift(WeaponUiRect rowA,WeaponUiRect infoA,WeaponUiRect rowB,WeaponUiRect infoB)
        =>rowA.Valid&&infoA.Valid&&rowB.Valid&&infoB.Valid&&Math.Abs((infoA.X-rowA.X)-(infoB.X-rowB.X))<=.5f&&Math.Abs((infoA.Y-rowA.Y)-(infoB.Y-rowB.Y))<=.5f;
    [HideFromIl2Cpp]
    private bool SameAnchor(Frame frame,WeaponStatCardData data,WeaponUiRect row)
        =>keepValid&&keepData!=null&&ReferenceEquals(keepData,data)&&keepInfo.Valid&&frame.Info.Valid&&keepEpoch==frame.Epoch&&keepScreen==frame.Screen&&SameDrift(row,frame.Info,keepRow,keepInfo);
    [HideFromIl2Cpp]
    private void DrawCard(Frame frame,Entry entry,WeaponCardRating? rating,WeaponUiRect info)
    {
        var data=entry.Data!;
        uint checksum=0;Gear.GearIDRange? range=null;
        try{range=entry.Item?.m_gearID;if(range!=null)checksum=range.GetChecksum();}catch{}
        if(checksum==0)checksum=entry.Checksum;
        double now=Time.realtimeSinceStartup;
        var candidates=iconCandidates;candidates.Clear();
        bool fileProbed;
        try{CollectIconCandidates(entry,checksum,range,now,candidates);}
        catch(Exception error){Fault("card-icon-resolve","native","resolve",error);candidates.Clear();}
        fileProbed=candidates.Count==0;
        bool hasIcon=candidates.Count>0;
        float iconAspect=hasIcon?IconAspect(candidates[0]):2f;
        if(lastInfo!=info||lastLayoutHasIcon!=hasIcon||Math.Abs(lastIconAspect-iconAspect)>.01f){lastInfo=info;lastLayoutHasIcon=hasIcon;lastIconAspect=iconAspect;cardCache.Clear();}
        var fontIdentity=WeaponCardRenderGuard.PointerOf(CurrentFont);
        var key=new WeaponTooltipKey(data,rating,fontIdentity,frame.Screen.W,frame.Screen.H);
        cardCache.Lookup(key,now,out var l,out bool build);
        if(build)l=cardCache.Build(key,now,()=>BuildCardLayoutForIcon(frame.Screen,info,data,rating,hasIcon,iconAspect));
        if(l==null)
        {
            var area=WeaponCardUi.CardArea(info,frame.Screen);if(!area.Valid){ClearHoverKeep();return;}
            var notice=WeaponCardUi.PlaceCard(info,frame.Screen,Math.Min(320,area.W),Math.Min(40,area.H));if(!notice.Valid){ClearHoverKeep();return;}
            EnsureStyles(11,true);Fill(notice,CardBg);Border(notice,CardLine);Label(new(notice.X+6,notice.Y,notice.W-12,notice.H),"窗口不足，无法完整显示情报",small!,CardMuted);
            keepData=data;keepRating=rating;keepBox=notice;keepInfo=info;keepScreen=frame.Screen;keepEpoch=frame.Epoch;keepValid=true;
            queryData=null;queryMeters=double.NaN;queryTextAt=double.NaN;queryText="";
            return;
        }
        EnsureStyles(l.FontSize,true);
        var box=WeaponCardUi.PlaceCard(info,frame.Screen,l.Width,l.Height);if(!box.Valid){ClearHoverKeep();return;}
        if(!ReferenceEquals(queryData,data)){queryData=data;queryMeters=double.NaN;queryTextAt=double.NaN;queryText="";}
        double query=double.NaN;
        if(l.CurveModel is { } curve)
        {
            var plotAbs=new WeaponUiRect(box.X+l.CurvePlot.X,box.Y+l.CurvePlot.Y,l.CurvePlot.W,l.CurvePlot.H);
            if(l.CurvePlot.Valid&&plotAbs.Valid&&frame.CursorValid&&plotAbs.Contains(frame.X,frame.Y))
            {
                double x=Math.Clamp((frame.X-plotAbs.X)/plotAbs.W*curve.XMax,0,curve.XMax);
                queryMeters=Math.Round(x*2)/2;
            }
            else if(double.IsNaN(queryMeters))queryMeters=Math.Min(20d,curve.XMax);
            query=queryMeters;
            if(double.IsNaN(queryTextAt)||Math.Abs(queryTextAt-query)>1e-6){queryTextAt=query;queryText=WeaponCardUi.CurveReadout(curve.Falloff,curve.TriggerDamage,query);}
        }
        Fill(box,CardBg);Border(box,CardLine);
        // Geometry first, then text and optional icon; a failed chart/style/color never hides the card.
        if(l.RadarChart is not null&&l.RadarPlot.Valid){try{DrawRadar(box,l);}catch(Exception error){Fault("card-radar","radar","draw",error);}}
        if(l.CurveModel is not null&&l.CurvePlot.Valid){try{DrawCurve(box,l,query);}catch(Exception error){Fault("card-curve","curve","draw",error);}}
        foreach(var rule in l.GridRules)Fill(new(box.X+rule.Rect.X,box.Y+rule.Rect.Y,rule.Rect.W,rule.Rect.H),rule.Color);
        foreach(var op in l.Ops)
        {
            var r=new WeaponUiRect(box.X+op.Rect.X,box.Y+op.Rect.Y,op.Rect.W,op.Rect.H);
            if(!box.Covers(r)){r=r.Intersect(box);if(!r.Valid)continue;}
            try{Label(r,op.Text,StyleOf(op.Style),op.Color);}catch(Exception error){Fault("card-text","text","label",error);DropStyles();}
        }
        if(l.CurveModel is not null&&l.ReadoutRect.Valid&&!string.IsNullOrEmpty(queryText))
        {
            var rr=new WeaponUiRect(box.X+l.ReadoutRect.X,box.Y+l.ReadoutRect.Y,l.ReadoutRect.W,l.ReadoutRect.H);
            if(!box.Covers(rr))rr=rr.Intersect(box);
            if(rr.Valid){try{Label(rr,queryText,detail!,CardInk2);}catch(Exception error){Fault("card-text","text","readout",error);DropStyles();}}
        }
        if(l.IconRect.Valid&&candidates.Count>0)
        {
            DrawCardIcon(new(box.X+l.IconRect.X,box.Y+l.IconRect.Y,l.IconRect.W,l.IconRect.H),checksum,fileProbed,candidates,now);
            candidates.Clear();
        }
        keepData=data;keepRating=rating;keepBox=box;keepInfo=info;keepScreen=frame.Screen;keepEpoch=frame.Epoch;keepValid=true;
    }
    // Axis score s (50–100) maps to radial fraction s/100: 50 sits at 0.5R, 100 at the outer boundary R, with no 50% inner ring.
    private static float RadarRadial(double normalized)=>(float)(0.5d+0.5d*Math.Clamp(normalized,0d,1d));
    // One text and one rounding for the grid cell and the radar label of an axis; no percent sign.
    private static string AxisScoreText(double score)=>"轴分 "+WeaponCardUi.Number(Math.Clamp(score,50d,100d),"0");
    private static double RadarAxisScore(WeaponCardRating? rating,int axis,double normalized)
    {
        if(rating?.Axes is { } axes&&axis>=0&&axis<axes.Count&&axes[axis] is double raw&&double.IsFinite(raw))return raw;
        return 50d+50d*Math.Clamp(normalized,0d,1d);
    }
    [HideFromIl2Cpp]
    private void DrawRadar(WeaponUiRect box,CardLayout l)
    {
        var r=l.RadarChart;if(r==null||r.Axes.Length<WeaponCardRanking.MinimumEnabledAxes||!l.RadarPlot.Valid||r.Radius<=0)return;
        var c=new Vector2(box.X+r.Cx,box.Y+r.Cy);int n=r.Axes.Length;
        Vector2 Dir(int i){float a=-Mathf.PI*.5f+i*Mathf.PI*2f/n;return new Vector2(Mathf.Cos(a),Mathf.Sin(a));}
        Vector2 Point(int i,double radial)=>c+Dir(i)*((float)radial*r.Radius);
        // Background grid only: n full radial axes from chart center to the 100% outer vertices plus the 100% outer polygon; no inner ring, no intermediate rings, no fill.
        for(int i=0;i<n;i++)DrawLine(Point(i,0d),Point(i,1d),1,GridInk);
        for(int i=0;i<n;i++){int j=(i+1)%n;DrawLine(Point(i,1d),Point(j,1d),1,LineColor);}
        for(int i=0;i<n;i++){int j=(i+1)%n;DrawLine(Point(i,RadarRadial(r.Scores[i])),Point(j,RadarRadial(r.Scores[j])),2,DataInk);}
        for(int i=0;i<n;i++)
        {
            var d=Dir(i);var tan=new Vector2(-d.y,d.x);var p=Point(i,RadarRadial(r.Scores[i]));
            DrawLine(p-tan*3f,p+tan*3f,2,CardInk);
            Fill(new WeaponUiRect(p.x-2,p.y-2,4,4),DataInk);
        }
    }
    [HideFromIl2Cpp]
    private void DrawCurve(WeaponUiRect box,CardLayout l,double queryMeters)
    {
        var m=l.CurveModel;if(m==null||!l.CurvePlot.Valid)return;
        var plot=new WeaponUiRect(box.X+l.CurvePlot.X,box.Y+l.CurvePlot.Y,l.CurvePlot.W,l.CurvePlot.H);
        float MapX(double x)=>plot.X+(float)(Math.Clamp(x/m.XMax,0,1)*plot.W);
        float MapY(double y)=>plot.Bottom-(float)(Math.Clamp(y/m.YMax,0,1)*plot.H);
        foreach(double x in l.CurveXTicks)DrawLine(new Vector2(MapX(x),plot.Y),new Vector2(MapX(x),plot.Bottom),1,x<=0?LineColor:GridInk);
        foreach(double y in l.CurveYTicks)DrawLine(new Vector2(plot.X,MapY(y)),new Vector2(plot.Right,MapY(y)),1,y<=0?LineColor:GridInk);
        for(int i=1;i<m.Xs.Length&&i<m.Ys.Length;i++)
            DrawLine(new Vector2(MapX(m.Xs[i-1]),MapY(m.Ys[i-1])),new Vector2(MapX(m.Xs[i]),MapY(m.Ys[i])),2,DataInk);
        for(int i=0;i<m.KeyX.Length&&i<m.KeyY.Length;i++)
        {
            var p=new Vector2(MapX(m.KeyX[i]),MapY(m.KeyY[i]));
            Fill(new WeaponUiRect(p.x-2,p.y-2,4,4),KeyInk);
        }
        if(!double.IsNaN(queryMeters)&&queryMeters>=0&&queryMeters<=m.XMax)
        {
            float qx=MapX(queryMeters),qy=MapY(m.TriggerDamage*(m.Falloff.RetentionAt(queryMeters)??0));
            DrawLine(new Vector2(qx,plot.Y),new Vector2(qx,plot.Bottom),1,Muted);
            Fill(new WeaponUiRect(qx-1,plot.Bottom-1,2,4),Ink);
            Fill(new WeaponUiRect(qx-3,qy-3,6,6),DataInk);
            Fill(new WeaponUiRect(qx-2,qy-2,4,4),Ink);
        }
        foreach(var kr in l.KeyLabelRects)Fill(new(box.X+kr.X,box.Y+kr.Y,kr.W,kr.H),CardBg);
    }
    private sealed record GridCell(string Label,string Weight,string Score,string Value,string Unit,Color ScoreColor,bool Off);
    private sealed record GridSpec(GridCell Cell,float LabelW,float LabelH,float WeightW,float WeightH,float ScoreW,float ScoreH,float ValueW,float ValueH,float UnitW,float UnitH,float Height,byte LabelStyle,byte ValueStyle,float WeightX);
    private readonly record struct Rule(WeaponUiRect Rect,Color Color);
    private static readonly string[] BasePriority={ "射击模式","标准射速","基础射速（非实际）","单弹丸伤害","弹匣 / 最大携弹","弹匣容量","最大携弹","换弹时间","硬直倍率","衰减起止","穿透","连发组","蓄力时间","SemiBurst 超时","腰射散布","瞄准散布","霰弹散布（单丸/综合）","霰弹弹丸散布","霰弹综合散布" };
    private static int PriorityOf(string label){int i=Array.IndexOf(BasePriority,label);return i>=0?i:BasePriority.Length;}
    [HideFromIl2Cpp]
    private static Color GradeColor(string? grade)=>grade switch{"S"=>KeyInk,"A"=>DataInk,"B"=>GradeB,"C"=>GradeC,_=>Muted};
    [HideFromIl2Cpp]
    private CardLayout? BuildCardLayout(WeaponUiRect screen,WeaponUiRect info,WeaponStatCardData data,WeaponCardRating? rating,bool hasIcon)
        =>BuildCardLayoutForIcon(screen,info,data,rating,hasIcon,2f);
    [HideFromIl2Cpp]
    private CardLayout? BuildCardLayoutForIcon(WeaponUiRect screen,WeaponUiRect info,WeaponStatCardData data,WeaponCardRating? rating,bool hasIcon,float iconAspect)
    {
        var area=WeaponCardUi.CardArea(info,screen);if(!area.Valid||area.W<60||area.H<50)return null;
        bool ranked=WeaponCardRanking.IsRankedSlot(data.Slot);
        var display=new List<WeaponStatField>();
        foreach(var field in WeaponCardPresentation.Filter(data,ranked))
        {
            bool dps=field.Label.Contains("DPS",StringComparison.Ordinal);
            if(dps&&(field.Label.Contains("理论",StringComparison.Ordinal)||field.Value.Contains("~",StringComparison.Ordinal)||field.Value.Contains("～",StringComparison.Ordinal)))continue;
            display.Add(field);
        }
        string notice=WeaponCardPresentation.Status(data,ranked,display.Count>0);
        string titleMarkup=WeaponCardUi.SafeMarkup(data.DisplayName),titlePlain=WeaponCardUi.PlainText(data.DisplayName);
        string localizedPlain=SubtitleText(titlePlain,WeaponCardUi.PlainText(data.LocalizedName));
        double extent=WeaponCardUi.PoolExtent(rating,data);
        var radar=ranked?WeaponCardUi.RadarPolygon(rating):null;
        var curve=ranked?WeaponCardUi.BuildCurve(data,extent):null;
        var cells=BuildGridCells(data,rating,ranked,display,extent);
        float width=Math.Min(area.W,760f);int start=Math.Clamp((int)(screen.H/75),13,18);
        for(int font=start;font>=11;font--)
        {
            EnsureStyles(font,true);
            var layout=TryBuild(area,width,font,cells,notice,titleMarkup,titlePlain,localizedPlain,rating,ranked,hasIcon,radar,curve,WeaponCardUi.EnabledAxisCount(rating),iconAspect);
            if(layout!=null)return layout;
        }
        return null;
    }
    [HideFromIl2Cpp]
    private static List<GridCell> BuildGridCells(WeaponStatCardData data,WeaponCardRating? rating,bool ranked,IReadOnlyList<WeaponStatField> display,double extent)
    {
        var cells=new List<GridCell>();
        if(ranked)
        {
            foreach(int axis in WeaponCardUi.AxisDisplayOrder)
            {
                double? raw=WeaponCardUi.AxisRaw(data,axis,extent);if(!raw.HasValue)continue;
                double? score=rating?.Axes!=null&&axis<rating.Axes.Count?rating.Axes[axis]:null;
                bool enabled=rating?.EnabledAxes is not { } flags||axis>=flags.Count||flags[axis];
                bool scored=enabled&&score is double s&&double.IsFinite(s);
                bool unscored=rating!=null&&!scored;
                string scoreText=scored?AxisScoreText(score!.Value):unscored?"未计入":string.Empty;
                string weight=enabled?WeaponCardUi.AxisWeightText(rating,axis):string.Empty;
                cells.Add(new(WeaponCardUi.AxisLabels[axis],weight,scoreText,WeaponCardUi.AxisValue(axis,raw),WeaponCardUi.AxisUnit(axis),unscored?CardDim:DataInk,unscored));
            }
            if(WeaponCardUi.WeaknessDps(data) is double weak)cells.Add(new("弱点 DPS","","",WeaponCardUi.Number(weak),"",CardDim,false));
        }
        var fields=new List<(string Label,string Value)>();
        foreach(var f in display)fields.Add((WeaponCardUi.DisplayLabel(f.Label),f.Value));
        var rest=new List<(string Label,string Value,string Unit)>();
        string? Take(List<(string Label,string Value)> list,string label)
        {
            for(int i=0;i<list.Count;i++)if(list[i].Label==label){string v=list[i].Value;list.RemoveAt(i);return v;}
            return null;
        }
        void AddValue(string label,string raw)
        {
            WeaponCardUi.SplitValue(raw,out string v,out string u);rest.Add((label,v,u));
        }
        string? mag=Take(fields,"弹匣容量"),carry=Take(fields,"最大携弹");
        if(mag!=null&&carry!=null){WeaponCardUi.SplitValue(mag,out string mv,out string mu);WeaponCardUi.SplitValue(carry,out string cv,out string cu);rest.Add(("弹匣 / 最大携弹",mv+" / "+cv,mu.Length>0?mu:cu));}
        else{if(mag!=null)AddValue("弹匣容量",mag);if(carry!=null)AddValue("最大携弹",carry);}
        string? pel=Take(fields,"霰弹弹丸散布"),cone=Take(fields,"霰弹综合散布");
        if(pel!=null&&cone!=null){WeaponCardUi.SplitValue(pel,out string pv,out string pu);WeaponCardUi.SplitValue(cone,out string sv,out string su);rest.Add(("霰弹散布（单丸/综合）",pv+" / "+sv,pu.Length>0?pu:su));}
        else{if(pel!=null)AddValue("霰弹弹丸散布",pel);if(cone!=null)AddValue("霰弹综合散布",cone);}
        if(ranked&&WeaponCardUi.FalloffLine(data) is string falloff)rest.Add(("衰减起止",falloff,"m"));
        foreach(var (label,value) in fields)AddValue(label,value);
        var ordered=rest.Select((x,i)=>(x,i)).OrderBy(t=>PriorityOf(t.x.Label)).ThenBy(t=>t.i).Select(t=>t.x);
        foreach(var x in ordered)cells.Add(new(x.Label,"","",x.Value,x.Unit,CardDim,false));
        return cells;
    }
    private static string HeaderKey(string? text)
    {
        if(string.IsNullOrEmpty(text))return string.Empty;
        var parts=text.Split(new[]{' ','\t','\r','\n'},StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ",parts).ToLowerInvariant();
    }
    private static string SubtitleText(string titlePlain,string localizedPlain)
    {
        string key=HeaderKey(localizedPlain);
        if(key.Length==0)return string.Empty;
        return string.Equals(key,HeaderKey(titlePlain),StringComparison.Ordinal)?string.Empty:localizedPlain;
    }
    [HideFromIl2Cpp]
    private static bool RectsOverlap(WeaponUiRect a,WeaponUiRect b)
        => a.Valid&&b.Valid&&a.X<b.Right-.01f&&b.X<a.Right-.01f&&a.Y<b.Bottom-.01f&&b.Y<a.Bottom-.01f;
    private static bool OverlapsAny(WeaponUiRect r,IReadOnlyList<WeaponUiRect> list)
    {
        for(int i=0;i<list.Count;i++)if(RectsOverlap(r,list[i]))return true;
        return false;
    }
    private static bool CurveHitsRect(WeaponUiRect rect,WeaponUiRect plot,WeaponCurveModel m)
    {
        float MapX(double x)=>plot.X+(float)(Math.Clamp(x/m.XMax,0,1)*plot.W);
        float MapY(double y)=>plot.Bottom-(float)(Math.Clamp(y/m.YMax,0,1)*plot.H);
        for(int i=1;i<m.Xs.Length&&i<m.Ys.Length;i++)
        {
            float x1=MapX(m.Xs[i-1]),y1=MapY(m.Ys[i-1]),x2=MapX(m.Xs[i]),y2=MapY(m.Ys[i]);
            float minX=Math.Min(x1,x2),maxX=Math.Max(x1,x2),minY=Math.Min(y1,y2),maxY=Math.Max(y1,y2);
            if(rect.Right<minX-.5f||rect.X>maxX+.5f||rect.Bottom<minY-.5f||rect.Y>maxY+.5f)continue;
            for(int s=0;s<=4;s++){float t=s/4f;float px=x1+(x2-x1)*t,py=y1+(y2-y1)*t;if(px>=rect.X-.5f&&px<=rect.Right+.5f&&py>=rect.Y-.5f&&py<=rect.Bottom+.5f)return true;}
        }
        return false;
    }
    [HideFromIl2Cpp]
    private CardLayout? TryBuild(WeaponUiRect area,float width,int font,IReadOnlyList<GridCell> cells,string notice,string titleMarkup,string titlePlain,string localizedPlain,WeaponCardRating? rating,bool ranked,bool hasIcon,RadarModel? radarData,WeaponCurveModel? curveData,int enabledAxes,float iconAspect)
    {
        float pad=width>=640f?20f:14f,innerW=width-pad*2f;if(innerW<=20f)return null;
        if(width<360f&&(cells.Count>0||curveData!=null||radarData!=null))return null;
        var ops=new List<TextOp>(64+cells.Count*5);
        var rules=new List<Rule>(12);
        float top=8f;
        float gradeSize=Math.Clamp(font*2.2f,24f,34f);
        string? gradeText=ranked&&!string.IsNullOrWhiteSpace(rating?.Grade)?rating!.Grade!.Trim():null;
        double? totalScore=ranked&&rating?.Score is double sc&&double.IsFinite(sc)?sc:null;
        string scoreText=totalScore.HasValue?WeaponCardUi.Number(totalScore.Value,"0.00"):ranked?"未评级":"";
        string denText=totalScore.HasValue?"/10":"";
        string metaText=ranked&&totalScore.HasValue?"综合 · "+enabledAxes+" 轴加权":"";
        float bigH=ranked?LineHeight(scoreText,400f,big!,font):0f;
        float denH=denText.Length>0?LineHeight(denText,400f,den!,font):0f;
        float metaH=metaText.Length>0?LineHeight(metaText,400f,small!,font):0f;
        float scoreW=ranked?TextWidth(scoreText,big!):0f;
        float metaW=metaH>0?TextWidth(metaText,small!):0f;
        float metaColW=Math.Max(scoreW,metaW);
        float denW=denText.Length>0?TextWidth(denText,den!):0f;
        float gradeW=gradeText!=null?gradeSize:0f;
        float blockW=ranked?Math.Max(scoreW+(denW>0?3f+denW:0f),metaW)+(gradeW>0?10f+gradeW:0f):0f;
        float iconW=0f,iconH=0f,iconReserve=0f;
        if(hasIcon)
        {
            iconW=Math.Min(Math.Clamp(width*.30f,96f,220f),Math.Max(80f,innerW*.42f));iconH=Math.Clamp(iconW*.39f,46f,88f);
            // Reserve only the centered icon body width plus its trailing inset so the title keeps the slot's unused whitespace.
            float fitAspect=float.IsFinite(iconAspect)&&iconAspect>0f?iconAspect:2f;
            iconReserve=iconW*.5f+Math.Min(iconW,fitAspect*iconH)*.5f;
        }
        float titleX=pad+(hasIcon?iconReserve+14f:0f);
        float nameW=width-pad-titleX-blockW-(ranked?14f:0f);
        if(nameW<36f)return null;
        float titleH=LineHeight(titlePlain,nameW,title!,font);
        float localH=localizedPlain.Length>0?LineHeight(localizedPlain,nameW,sub!,font):0f;
        float namesH=titleH+localH;
        float scoreH=ranked?Math.Max(bigH,denH)+(metaH>0?2f+metaH:0f):0f;
        float contentH=Math.Max(iconH,Math.Max(namesH,scoreH));
        float headerBottom=top+contentH+8f;
        float namesY=top+(contentH-namesH)*.5f,iconY=top+(contentH-iconH)*.5f,scoreTop=top+(contentH-scoreH)*.5f;
        var iconRect=hasIcon?new WeaponUiRect(pad,iconY,iconW,iconH):default;
        ops.Add(new TextOp(new WeaponUiRect(titleX,namesY,nameW,Math.Max(1,titleH)),titleMarkup,STitle,CardInk));
        if(localizedPlain.Length>0)ops.Add(new TextOp(new WeaponUiRect(titleX,namesY+titleH,nameW,Math.Max(1,localH)),localizedPlain,SSub,CardInk2));
        if(ranked)
        {
            float right=width-pad;
            float rowH=Math.Max(bigH,denH);
            float scoreRight=right-(gradeW>0?10f+gradeW:0f)-(denW>0?3f+denW:0f);
            ops.Add(new TextOp(new WeaponUiRect(scoreRight-scoreW,scoreTop,scoreW,Math.Max(1,bigH)),scoreText,SBig,totalScore.HasValue?CardInk:CardMuted));
            if(denW>0)ops.Add(new TextOp(new WeaponUiRect(right-(gradeW>0?10f+gradeW:0f)-denW,scoreTop+Math.Max(0f,bigH-denH-1f),denW,Math.Max(1,denH)),denText,SDen,CardMuted));
            if(metaH>0)ops.Add(new TextOp(new WeaponUiRect(right-(gradeW>0?10f+gradeW:0f)-metaColW,scoreTop+rowH+2f,metaColW,Math.Max(1,metaH)),metaText,SSmall,CardDim));
            if(gradeText!=null)
            {
                float grH=LineHeight(gradeText,400f,grade!,font);
                var gr=new WeaponUiRect(right-gradeW,scoreTop+(scoreH-grH)*.5f,gradeW,grH);
                Color gc=GradeColor(gradeText);
                ops.Add(new TextOp(gr,gradeText,SGrade,gc));
                rules.Add(new Rule(new(gr.X,gr.Y,gr.W,1.5f),gc));rules.Add(new Rule(new(gr.X,gr.Bottom-1.5f,gr.W,1.5f),gc));
                rules.Add(new Rule(new(gr.X,gr.Y,1.5f,gr.H),gc));rules.Add(new Rule(new(gr.Right-1.5f,gr.Y,1.5f,gr.H),gc));
            }
        }
        float cursorY=headerBottom+8f;
        rules.Add(new Rule(new WeaponUiRect(pad,headerBottom,innerW,1f),CardRule));
        bool showRadar=ranked&&radarData!=null,showCurve=ranked&&curveData!=null;
        // Two-line axis labels ("轴分 100" is wider than a short axis name) and the glyph slack grow the chart band so labels never squeeze the polygon below a readable radius.
        float minRadius=innerW>=600f?56f:46f;
        float axisLabelH=showRadar?LabelStackHeight("普通","轴分 100",label!,font):0f;
        float chartH=Math.Max(Math.Clamp(innerW*.30f,190f,210f),axisLabelH*2f+12f+minRadius*2f+LineHeight("评分雷达",200f,label!,font)+2f);
        string AxisText(int i)=>AxisScoreText(RadarAxisScore(rating,radarData!.Axes[i],radarData.Values[i]));
        WeaponUiRect radarRect=default,curveRect=default,radarPlot=default,curvePlot=default,readoutRect=default;
        RadarDraw? radarDraw=null;double[] xTicks=Array.Empty<double>(),yTicks=Array.Empty<double>();WeaponUiRect[] keyRects=Array.Empty<WeaponUiRect>();
        bool narrow=false;
        if(showRadar||showCurve)
        {
            float radarW=0f;const float ChartGap=20f;
            string[] names=Array.Empty<string>();float wName=0f,labelW=0f;
            if(showRadar)
            {
                var axes=radarData!.Axes;names=new string[axes.Length];float wScore=0f;
                for(int i=0;i<axes.Length;i++)
                {
                    names[i]=WeaponCardUi.AxisShortLabels[axes[i]];
                    wName=Math.Max(wName,TextWidth(names[i],label!));
                    wScore=Math.Max(wScore,TextWidth(AxisText(i),label!));
                }
                labelW=Math.Max(wName,wScore);
                radarW=innerW>=600f?Math.Clamp(innerW*.38f,265f,280f):Math.Clamp(innerW*.40f,128f,240f);
                radarW=Math.Max(radarW,labelW*2f+10f+minRadius*2f);
            }
            if(showRadar&&showCurve&&innerW-radarW-ChartGap<130f)showRadar=false;
            if(showRadar&&radarW>innerW)showRadar=false;
            float curveW=showCurve?(showRadar?innerW-radarW-ChartGap:innerW):0f;
            if(showCurve&&curveW<90f)return null;
            float chartBottom=cursorY+chartH;
            if(showRadar)
            {
                radarRect=new WeaponUiRect(pad,cursorY,radarW,chartH);
                float rx=radarRect.X,ry=radarRect.Y,rw=radarRect.W,rh=radarRect.H;
                string rTitle="评分雷达";float titleW=TextWidth(rTitle,label!),titleH2=LineHeight(rTitle,200f,label!,font);
                ops.Add(new TextOp(new WeaponUiRect(rx,ry,titleW,Math.Max(1,titleH2)),rTitle,SLabel,CardInk));
                string rNote="轴分 50–100";
                float noteW=TextWidth(rNote,detail!),noteH=LineHeight(rNote,rw,detail!,font);
                bool noteSame=titleW+8f+noteW<=rw;
                float py=ry+titleH2+2f;
                if(noteSame)ops.Add(new TextOp(new WeaponUiRect(rx+rw-noteW,ry+Math.Max(0f,(titleH2-noteH)*.5f),noteW,Math.Max(1,noteH)),rNote,SDetail,CardDim));
                else{ops.Add(new TextOp(new WeaponUiRect(rx,py,rw,Math.Max(1,noteH)),rNote,SDetail,CardDim));py+=noteH+1f;}
                radarPlot=new WeaponUiRect(rx,py,rw,ry+rh-py);
                if(radarPlot.H<40f)return null;
                int n=radarData!.Axes.Length;if(n<WeaponCardRanking.MinimumEnabledAxes)return null;
                float hName=LineHeight("普通",200f,label!,font),hScore=LineHeight("轴分 100",200f,label!,font);
                float labelH=hName+hScore;
                float cx=radarPlot.X+radarPlot.W*.5f,cy=radarPlot.Y+radarPlot.H*.5f;
                float radius=0f;WeaponUiRect[] placed=Array.Empty<WeaponUiRect>();
                for(int shrink=0;shrink<20;shrink++)
                {
                    radius=float.MaxValue;
                    for(int i=0;i<n;i++)
                    {
                        float a=-Mathf.PI*.5f+i*Mathf.PI*2f/n,co=Math.Abs(Mathf.Cos(a)),si=Math.Abs(Mathf.Sin(a));
                        float proj=co*labelW*.5f+si*labelH*.5f;
                        if(co>1e-4f)radius=Math.Min(radius,(radarPlot.W*.5f-2f-labelW*.5f)/co-3f-proj);
                        if(si>1e-4f)radius=Math.Min(radius,(radarPlot.H*.5f-2f-labelH*.5f)/si-3f-proj);
                    }
                    radius=Math.Min(radius,Math.Min(radarPlot.W,radarPlot.H)*.5f-4f)-shrink*2f;
                    if(radius<18f)return null;
                    bool overlap=false;placed=new WeaponUiRect[n];
                    for(int i=0;i<n&&!overlap;i++)
                    {
                        float a=-Mathf.PI*.5f+i*Mathf.PI*2f/n,co=Mathf.Cos(a),si=Mathf.Sin(a);
                        float proj=Math.Abs(co)*labelW*.5f+Math.Abs(si)*labelH*.5f;
                        float lx=cx+co*(radius+3f+proj)-labelW*.5f,ly=cy+si*(radius+3f+proj)-labelH*.5f;
                        placed[i]=new WeaponUiRect(lx,ly,labelW,labelH);
                        if(lx<radarPlot.X-0.01f||ly<radarPlot.Y-0.01f||lx+labelW>radarPlot.Right+.01f||ly+labelH>radarPlot.Bottom+.01f)overlap=true;
                        for(int j=0;j<i&&!overlap;j++)if(RectsOverlap(placed[i],placed[j]))overlap=true;
                    }
                    if(!overlap)break;
                }
                var values=radarData.Values;var poly=new Vector2[n];
                for(int i=0;i<n;i++){float a=-Mathf.PI*.5f+i*Mathf.PI*2f/n,rho=RadarRadial(values[i]);poly[i]=new Vector2(cx+Mathf.Cos(a)*(radius*rho),cy+Mathf.Sin(a)*(radius*rho));}
                for(int i=0;i<n;i++)
                {
                    var lr=placed[i];
                    ops.Add(new TextOp(new WeaponUiRect(lr.X+(labelW-wName)*.5f,lr.Y,wName,Math.Max(1,hName)),names[i],SLabel,CardInk));
                    string st=AxisText(i);
                    float sw=TextWidth(st,label!);
                    ops.Add(new TextOp(new WeaponUiRect(lr.X+(labelW-sw)*.5f,lr.Y+hName,sw,Math.Max(1,hScore)),st,SLabel,DataInk));
                }
                radarDraw=new RadarDraw(radarData.Axes,radarData.Values,cx,cy,radius,poly);
            }
            if(showCurve)
            {
                float cx0=showRadar?pad+radarW+ChartGap:pad,cw=curveW;
                curveRect=new WeaponUiRect(cx0,cursorY,cw,chartH);
                string cTitle="距离—伤害";float tw=TextWidth(cTitle,label!),th=LineHeight(cTitle,200f,label!,font);
                string cNote="单次扳机 · 全弹丸命中"+(cw<240f?" · 缩略":"");float nw=TextWidth(cNote,detail!),nh=LineHeight(cNote,200f,detail!,font);
                bool row=tw+6f+nw<=cw;float ty=cursorY;
                ops.Add(new TextOp(new WeaponUiRect(cx0,ty,tw,Math.Max(1,th)),cTitle,SLabel,CardInk));
                if(row)ops.Add(new TextOp(new WeaponUiRect(cx0+cw-nw,ty+Math.Max(0f,(th-nh)*.5f),nw,Math.Max(1,nh)),cNote,SDetail,CardDim));
                else ops.Add(new TextOp(new WeaponUiRect(cx0,ty+th,cw,Math.Max(1,nh)),cNote,SDetail,CardDim));
                ty+=row?th:th+nh;ty+=2f;
                string s0=WeaponCardUi.CurveReadout(curveData!.Falloff,curveData.TriggerDamage,0d);
                string sMax=WeaponCardUi.CurveReadout(curveData.Falloff,curveData.TriggerDamage,curveData.XMax);
                string sMid=WeaponCardUi.CurveReadout(curveData.Falloff,curveData.TriggerDamage,curveData.XMax*.5);
                float rh=Math.Max(LineHeight(s0,cw,detail!,font),Math.Max(LineHeight(sMax,cw,detail!,font),LineHeight(sMid,cw,detail!,font)));
                readoutRect=new WeaponUiRect(cx0,ty,cw,Math.Max(1,rh));ty+=rh;
                float xLabelH=LineHeight("0",200f,detail!,font);
                double xStep=WeaponCardUi.NiceStep(curveData.XMax,cw<260f?4:5),yStep=WeaponCardUi.NiceStep(curveData.YMax,cw<260f?3:5);
                double[] xs=WeaponCardUi.Ticks(curveData.XMax,xStep),ys=WeaponCardUi.Ticks(curveData.YMax,yStep);
                float yTickW=0f;foreach(double v in ys)yTickW=Math.Max(yTickW,TextWidth(WeaponCardUi.Number(v),detail!));
                float xPad=yTickW+8f,plotTop=ty+2f,plotBottom=cursorY+chartH-4f-xLabelH; // 2px top margin + 2px bottom reserve so glyph-slack X labels keep the 1px bottom guard
                curvePlot=new WeaponUiRect(cx0+xPad,plotTop,cw-xPad-2f,plotBottom-plotTop);
                if(curvePlot.W<60f||curvePlot.H<40f)return null;
                if(xs.Length>3)
                {
                    float spacing=curvePlot.W/(float)(curveData.XMax/xStep);
                    float need=TextWidth(WeaponCardUi.Number(xs[xs.Length-1])+" m",detail!)+2f;
                    if(spacing<need){var reduced=new List<double>();for(int i=0;i<xs.Length;i+=2)reduced.Add(xs[i]);xs=reduced.ToArray();}
                }
                var occupied=new List<WeaponUiRect>(18){new WeaponUiRect(curveRect.X,curveRect.Y,cw,ty-curveRect.Y)};
                for(int i=0;i<xs.Length;i++)
                {
                    double v=xs[i];string text=i==xs.Length-1?WeaponCardUi.Number(v)+" m":WeaponCardUi.Number(v);
                    float w=TextWidth(text,detail!);
                    float px=curvePlot.X+(float)(Math.Clamp(v/curveData.XMax,0,1)*curvePlot.W);
                    var tr=new WeaponUiRect(Math.Clamp(px-w*.5f,curveRect.X,Math.Max(curveRect.X,curveRect.Right-w)),curvePlot.Bottom+2f,w,Math.Max(1,xLabelH));
                    if(tr.Bottom>curveRect.Bottom-1f||OverlapsAny(tr,occupied))continue;
                    ops.Add(new TextOp(tr,text,SDetail,CardDim));occupied.Add(tr);
                }
                for(int i=0;i<ys.Length;i++)
                {
                    double v=ys[i];string text=WeaponCardUi.Number(v);
                    float w=TextWidth(text,detail!);
                    float py=curvePlot.Bottom-(float)(Math.Clamp(v/curveData.YMax,0,1)*curvePlot.H);
                    var tr=new WeaponUiRect(curvePlot.X-w-4f,py-xLabelH*.5f,w,Math.Max(1,xLabelH));
                    if(tr.X<curveRect.X+1f||tr.Y<curveRect.Y+1f||tr.Bottom>curveRect.Bottom-1f||OverlapsAny(tr,occupied))continue;
                    ops.Add(new TextOp(tr,text,SDetail,CardDim));occupied.Add(tr);
                }
                var keys=new List<WeaponUiRect>(curveData.KeyX.Length);
                for(int k=0;k<curveData.KeyX.Length;k++)
                {
                    float px=curvePlot.X+(float)(Math.Clamp(curveData.KeyX[k]/curveData.XMax,0,1)*curvePlot.W);
                    float py=curvePlot.Bottom-(float)(Math.Clamp(curveData.KeyY[k]/curveData.YMax,0,1)*curvePlot.H);
                    string text=curveData.KeyLabels[k];float kw=TextWidth(text,detail!),kh=Math.Max(1f,LineHeight(text,200f,detail!,font));
                    bool placedKey=false;WeaponUiRect chosen=default;
                    for(int attempt=0;attempt<2&&!placedKey;attempt++)
                    {
                        (float X,float Y)[] candidates={
                            (px-kw*.5f,py-kh-4f),(px-kw*.5f,py+4f),(px+5f,py-kh-4f),
                            (px+5f,py+4f),(px-kw-5f,py-kh-4f),(px-kw-5f,py+4f)};
                        foreach(var c in candidates)
                        {
                            float x=Math.Clamp(c.X,curveRect.X+2f,Math.Max(curveRect.X+2f,curveRect.Right-2f-kw));
                            float y=Math.Clamp(c.Y,curveRect.Y+2f,Math.Max(curveRect.Y+2f,curveRect.Bottom-2f-kh));
                            var cand=new WeaponUiRect(x,y,kw,kh);
                            if(OverlapsAny(cand,occupied))continue;
                            if(attempt==0&&CurveHitsRect(cand,curvePlot,curveData))continue;
                            chosen=cand;placedKey=true;break;
                        }
                    }
                    if(!placedKey)
                    {
                        float y0=Math.Clamp(py-kh-4f,curveRect.Y+2f,Math.Max(curveRect.Y+2f,curveRect.Bottom-2f-kh));
                        for(int step=0;step<12&&!placedKey;step++)
                        {
                            float dy=(step%2==0?1:-1)*((step/2+1)*2f);
                            float y=Math.Clamp(y0+dy,curveRect.Y+2f,Math.Max(curveRect.Y+2f,curveRect.Bottom-2f-kh));
                            var cand=new WeaponUiRect(Math.Clamp(px-kw*.5f,curveRect.X+2f,Math.Max(curveRect.X+2f,curveRect.Right-2f-kw)),y,kw,kh);
                            if(!OverlapsAny(cand,occupied)){chosen=cand;placedKey=true;}
                        }
                    }
                    if(!placedKey)return null;
                    ops.Add(new TextOp(chosen,text,SDetail,KeyInk));occupied.Add(chosen);keys.Add(chosen);
                }
                keyRects=keys.ToArray();xTicks=xs;yTicks=ys;
            }
            if(showRadar&&showCurve)rules.Add(new Rule(new WeaponUiRect(radarRect.Right+ChartGap*.5f-.5f,headerBottom+1f,1f,chartBottom-headerBottom+1f),CardRule));
            cursorY=chartBottom+6f;
            rules.Add(new Rule(new WeaponUiRect(pad,chartBottom+2f,innerW,1f),CardRule));
        }
        WeaponUiRect[] gridCells=Array.Empty<WeaponUiRect>();int gridColumns=0;
        float maxBottom=cursorY;
        if(cells.Count>0)
        {
            int columns=width>=640f?3:width>=260f?2:1;
            float cellW=innerW/columns,padX=width>=640f?14f:7f,cellInner=cellW-padX*2f;
            if(cellInner<30f)return null;
            float minCellH=Math.Clamp(font*3f,32f,44f);
            var specs=new List<GridSpec>(cells.Count);
            foreach(var c in cells)
            {
                float gScoreW=c.Score.Length>0?TextWidth(c.Score,score!):0f;
                float gScoreH=c.Score.Length>0?LineHeight(c.Score,200f,score!,font):0f;
                float labelAllowed=cellInner-gScoreW-(gScoreW>0?5f:0f);
                if(labelAllowed<16f)return null;
                float labelW=TextWidth(c.Label,label!);
                byte labelStyle=SLabel;float usedLabelW=labelW,labelH=LineHeight(c.Label,200f,label!,font);
                if(labelW>labelAllowed){labelStyle=SLabelWrap;usedLabelW=labelAllowed;labelH=LineHeight(c.Label,labelAllowed,labelWrap!,font);}
                float weightW=0f,weightH=0f,weightX=0f;
                if(c.Weight.Length>0)
                {
                    float ww=TextWidth(c.Weight,weight!);
                    if(usedLabelW+4f+ww+gScoreW+(gScoreW>0?5f:0f)<=cellInner){weightW=ww;weightH=LineHeight(c.Weight,200f,weight!,font);weightX=padX+usedLabelW+4f;}
                }
                float headH=Math.Max(labelH,Math.Max(weightH,gScoreH));
                float valueW=TextWidth(c.Value,value!),unitW=c.Unit.Length>0?TextWidth(c.Unit,unit!):0f;
                float unitH=c.Unit.Length>0?LineHeight(c.Unit,200f,unit!,font):0f;
                byte valueStyle=SValue;float usedValueW=valueW,valueH=LineHeight(c.Value,200f,value!,font);
                if(c.Unit.Length>0){if(valueW+2f+unitW>cellInner)return null;}
                else if(valueW>cellInner){valueStyle=SValueWrap;usedValueW=cellInner;valueH=LineHeight(c.Value,cellInner,valueWrap!,font);}
                float cellH=3f+headH+1f+valueH+2f;
                specs.Add(new GridSpec(c,usedLabelW,labelH,weightW,weightH,gScoreW,gScoreH,usedValueW,valueH,unitW,unitH,Math.Max(minCellH,cellH),labelStyle,valueStyle,weightX));
                if(weightW==0f&&c.Weight.Length>0)specs[^1]=specs[^1] with{WeightH=0f};
            }
            float gridTop=cursorY,y=gridTop;gridColumns=columns;
            var cellRects=new List<WeaponUiRect>(cells.Count+columns);
            for(int start=0;start<specs.Count;start+=columns)
            {
                int count=Math.Min(columns,specs.Count-start);float rowH=0f;
                for(int j=0;j<count;j++)rowH=Math.Max(rowH,specs[start+j].Height);
                for(int j=0;j<columns;j++)
                {
                    float cx=pad+j*cellW;
                    cellRects.Add(new WeaponUiRect(cx,y,cellW,rowH));
                    if(j>=count)continue;
                    var sp=specs[start+j];var c=sp.Cell;
                    float topY=y+3f;
                    ops.Add(new TextOp(new WeaponUiRect(cx+padX,topY,Math.Max(1f,sp.LabelW),Math.Max(1f,sp.LabelH)),c.Label,sp.LabelStyle,c.Off?CardDim:CardMuted));
                    if(sp.WeightW>0f)ops.Add(new TextOp(new WeaponUiRect(cx+sp.WeightX,topY,sp.WeightW,Math.Max(1f,sp.WeightH)),c.Weight,SWeight,CardDim));
                    if(sp.ScoreW>0f)ops.Add(new TextOp(new WeaponUiRect(cx+cellW-padX-sp.ScoreW,topY,sp.ScoreW,Math.Max(1f,sp.ScoreH)),c.Score,SScore,c.ScoreColor));
                    float vy=topY+Math.Max(sp.LabelH,Math.Max(sp.WeightH,sp.ScoreH))+1f;
                    float vx=cx+padX;
                    ops.Add(new TextOp(new WeaponUiRect(vx,vy,Math.Max(1f,sp.ValueW),Math.Max(1f,sp.ValueH)),c.Value,sp.ValueStyle,c.Off?CardInk2:CardInk));
                    if(sp.UnitW>0f)ops.Add(new TextOp(new WeaponUiRect(vx+sp.ValueW+2f,vy+Math.Max(0f,sp.ValueH-sp.UnitH),sp.UnitW,Math.Max(1f,sp.UnitH)),c.Unit,SUnit,CardDim));
                }
                if(start+columns<specs.Count)rules.Add(new Rule(new WeaponUiRect(pad+1f,y+rowH-1f,innerW-2f,1f),CardRule));
                y+=rowH;
            }
            for(int col=1;col<columns;col++)rules.Add(new Rule(new WeaponUiRect(pad+col*cellW-.5f,gridTop,1f,y-gridTop),CardRule));
            gridCells=cellRects.ToArray();maxBottom=y+3f;
        }
        if(notice.Length>0)
        {
            float ny=cells.Count>0?maxBottom+2f:cursorY;
            float noticeH=LineHeight(notice,innerW,wrap!,font);
            if(ny+noticeH>area.H-4f)return null;
            ops.Add(new TextOp(new WeaponUiRect(pad,ny,innerW,Math.Max(1f,noticeH)),notice,SWrap,CardMuted));
            maxBottom=ny+noticeH;
        }
        if(maxBottom+4f>area.H)return null;
        float height=Math.Min(area.H,maxBottom+6f);
        foreach(var op in ops)
        {
            var r=op.Rect;
            if(r.X<-0.01f||r.Y<-0.01f||r.Right>width+.01f||r.Bottom>height+.01f)return null;
        }
        if(readoutRect.Valid&&(readoutRect.X<-0.01f||readoutRect.Y<-0.01f||readoutRect.Right>width+.01f||readoutRect.Bottom>height+.01f))return null;
        return new CardLayout(width,height,ops.ToArray(),iconRect,0f,headerBottom,font,radarRect,curveRect,radarPlot,curvePlot,readoutRect,radarDraw,curveData,curveData?.XMax??0d,xTicks,yTicks,narrow)
        {
            GridCells=gridCells,GridRules=rules.ToArray(),KeyLabelRects=keyRects,GridColumns=gridColumns
        };
    }
    [HideFromIl2Cpp]
    private static float TextWidth(string text,GUIStyle style)
    {
        if(string.IsNullOrEmpty(text))return 0f;
        try{var size=style.CalcSize(new GUIContent(text));if(float.IsFinite(size.x)&&size.x>0)return (float)Math.Ceiling(size.x)+1f;}catch{}
        return WeaponCardUi.EstimateWidth(text,style.fontSize);
    }
    // Unity's FreeType glyphs sit 1-3px lower than GDI's em box; every measured height carries this net clearance so the drawn rect never clips a descender.
    private const float GlyphSlack=3f;
    private static float LineHeight(string text,float width,GUIStyle style,int font)
    {var h=Measure(text,width,style);return float.IsFinite(h)&&h>0?h:font+4+GlyphSlack;}
    [HideFromIl2Cpp]
    private static float Measure(string text,float width,GUIStyle style)
    {if(string.IsNullOrEmpty(text))return 0;float height=style.CalcHeight(new GUIContent(text),Math.Max(1,width));return float.IsFinite(height)&&height>0?(float)Math.Ceiling(height)+1+GlyphSlack:float.NaN;}
    // Height of a stacked two-line axis label (name above score), each line carrying its own glyph slack.
    private static float LabelStackHeight(string name,string score,GUIStyle style,int font)
        =>LineHeight(name,200f,style,font)+LineHeight(score,200f,style,font);
}
