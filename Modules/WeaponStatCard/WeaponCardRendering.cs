using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using System.Diagnostics;
using UnityEngine;

namespace HawCore.WeaponStatCard;

internal sealed partial class WeaponCardOverlay
{
    private static readonly Color Background=Rgb(0x222724,.99f),Surface=Rgb(0x292F2B),HoverSurface=Rgb(0x353B36),LineColor=Rgb(0x4B544B),Ink=Rgb(0xE3E7DF),Muted=Rgb(0xA6B0A7),Accent=Rgb(0xEAD53A),DarkInk=Rgb(0x20221A),PinHot=Rgb(0xFFF4B4);
    private static readonly string[] IconSourceNames={"native","cache","file"};
    private Font? ownFont,borrowedFont;private bool fontAttempted,fontPending,ownsFont;private int fontDeferFrame=-1;
    private GUIStyle? normal,small,bold,center,wrap,detail,title;
    private sealed record StyleSet(int Size,nint Font,GUIStyle Normal,GUIStyle Small,GUIStyle Bold,GUIStyle Center,GUIStyle Wrap,GUIStyle Detail,GUIStyle Title);
    private StyleSet? toolbarStyles,cardStyles;
    private readonly WeaponTooltipCache<CardLayout> cardCache=new();
    private Texture2D? starSolid,starOutline;private bool starAttempted;private double starNextTry;
    private sealed record TextOp(WeaponUiRect Rect,string Text,byte Style,Color Color);
    private sealed record CardLayout(float Width,float Height,TextOp[] Ops,WeaponUiRect IconRect,bool Radar,double[] RadarValues,float RadarWidth,float LeftWidth,float Header,float RankHeight,int FontSize);
    private sealed class IconState{internal Sprite? Sprite;internal double NextTry,NextRequest;internal nint GoodNative,BadNative,BadDraw,BadSprite;internal int BadStreak;}
    private enum IconSource{Native,Cache,File}
    private readonly record struct IconCandidate(IconSource Source,Sprite? Sprite,Texture2D? Texture,nint Pointer);
    private readonly Dictionary<uint,IconState> iconCache=new();private readonly List<IconCandidate> iconCandidates=new(3);private WeaponCardFileIcon fileIcon=new();private WeaponUiRect lastInfo;private bool lastLayoutHasIcon;
    private bool atlasApiFailed;private double atlasApiNextTry;private int atlasApiStreak;
    private bool tabDiagArmed=true;private long tabFillTicks,tabLineTicks,tabLabelTicks;
    private const byte STitle=0,SNormal=1,SSmall=2,SBold=3,SCenter=4,SWrap=5,SDetail=6;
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
    private static double AtlasApiBackoff(int streak)=>streak<2?2d:streak==2?5d:streak==3?10d:30d;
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
        if(!fontAttempted)
        {
            fontAttempted=true;
            try{if(WeaponCardUi.TryReuseFont(GUI.skin,out var borrowed))borrowedFont=borrowed;}catch{borrowedFont=null;}
            if(borrowedFont is null){fontPending=true;fontDeferFrame=Time.frameCount;}
            return;
        }
        if(borrowedFont is not null&&!WeaponCardRenderGuard.Alive(borrowedFont))
        {
            borrowedFont=null;
            if(ownFont is null){fontPending=true;fontDeferFrame=Time.frameCount;}
        }
        if(!WeaponCardRenderGuard.Alive(ownFont)){if(ownFont is not null){fontPending=true;fontDeferFrame=Time.frameCount;}ownFont=null;ownsFont=false;}
        if(fontPending&&Time.frameCount>fontDeferFrame)
        {
            fontPending=false;
            try{ownFont=WeaponCardUi.CreateReadableFont();ownsFont=ownFont is not null;}catch{ownFont=null;ownsFont=false;}
        }
    }
    [HideFromIl2Cpp]
    private void EnsureStyles(int size,bool card=false)
    {
        var font=CurrentFont;var identity=WeaponCardRenderGuard.PointerOf(font);
        var styles=card?cardStyles:toolbarStyles;
        if(styles==null||styles.Size!=size||styles.Font!=identity)
        {
            var titleStyle=CreateStyle(size+2,TextAnchor.UpperLeft,font,true,true);titleStyle.richText=true;
            styles=new StyleSet(size,identity,CreateStyle(size,TextAnchor.MiddleLeft,font),CreateStyle(Math.Max(10,size-2),TextAnchor.MiddleLeft,font),CreateStyle(size+2,TextAnchor.UpperLeft,font,true,true),CreateStyle(size,TextAnchor.MiddleCenter,font),CreateStyle(size,TextAnchor.UpperLeft,font,false,true),CreateStyle(Math.Max(10,size-2),TextAnchor.UpperLeft,font,false,true),titleStyle);
            if(card)cardStyles=styles;else toolbarStyles=styles;
        }
        normal=styles.Normal;small=styles.Small;bold=styles.Bold;center=styles.Center;wrap=styles.Wrap;detail=styles.Detail;title=styles.Title;
    }
    [HideFromIl2Cpp]
    private GUIStyle StyleOf(byte style)=>style switch{STitle=>title!,SNormal=>normal!,SSmall=>small!,SBold=>bold!,SCenter=>center!,SWrap=>wrap!,SDetail=>detail!,_=>normal!};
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
        ownFont=borrowedFont=null;ownsFont=false;fontAttempted=fontPending=false;fontDeferFrame=-1;
        starAttempted=false;starNextTry=0;normal=small=bold=center=wrap=detail=title=null;toolbarStyles=cardStyles=null;
        cardCache.Clear();iconCache.Clear();iconCandidates.Clear();atlasApiFailed=false;atlasApiNextTry=0;atlasApiStreak=0;tabDiagArmed=true;tabFillTicks=tabLineTicks=tabLabelTicks=0;lastInfo=default;lastLayoutHasIcon=false;try{fileIcon.Clear();}catch{ok=false;}return ok;
    }
    [HideFromIl2Cpp]
    private void Render(Frame frame)
    {
        if(active==null||state==null)return;
        var depth=GUI.depth;var oldColor=GUI.color;var matrix=GUI.matrix;
        long t0=Stopwatch.GetTimestamp(),t=t0;
        try
        {
            EnsureFont();GUI.depth=-400;int baseSize=Math.Clamp(Mathf.RoundToInt(frame.Screen.H/85),12,18);EnsureStyles(baseSize);
            {long n=Stopwatch.GetTimestamp();Trace("font-style",t,n);t=n;}
            long tToolbar=t;
            var hit=Hit(frame);var sort=state.GetSort(active.Scope);bool ranked=WeaponCardRanking.IsRankedSlot(active.Scope.Slot)&&!readOnlyPopup;
            {long n=Stopwatch.GetTimestamp();Trace("toolbar-hit",tToolbar,n);t=n;}
            if(frame.Controls.Valid)
            {
                string metric=sort.Metric is int index&&index>=0&&index<WeaponCardUi.MetricCount?WeaponCardUi.MetricLabels[index]
                    :sort.Metric is int overall&&overall==WeaponCardRanking.OverallSortMetric&&MetricLabels.Length>overall?MetricLabels[overall]:"原始顺序";
                // Let the user read the selected metric in a compact native header; expanded dropdown carries full names.
                if(frame.Controls.Metric.W<100&&sort.Metric==1)metric="弱点DPS";
                DrawTabControl(frame.Controls.Metric,metric+" ▾",ranked,hit.Kind==WeaponControlKind.Metric,menu==WeaponControlKind.Metric);
                DrawTabControl(frame.Controls.Direction,(sort.Descending?"降序":"升序")+" ▾",ranked,hit.Kind==WeaponControlKind.Direction,menu==WeaponControlKind.Direction);
                DrawTabControl(frame.Controls.Reset,"清排序",ranked,hit.Kind==WeaponControlKind.Reset,false);
                if(!string.IsNullOrEmpty(status))Fill(new(frame.Controls.Metric.X,frame.Controls.Metric.Bottom-2,frame.Controls.Metric.W,2),Accent);
            }
            if(tabDiagArmed){tabDiagArmed=false;TraceFirst("toolbar-fill",tabFillTicks);TraceFirst("toolbar-line",tabLineTicks);TraceFirst("toolbar-label",tabLabelTicks);}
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
            if(!frame.CursorValid||press.Owned||menu!=WeaponControlKind.None||frame.Rows.Any(row=>row.Star.Contains(frame.X,frame.Y)))return;
            if(hit.Valid)
            {
                if(!string.IsNullOrEmpty(status)&&hit.Kind is WeaponControlKind.Metric or WeaponControlKind.Direction or WeaponControlKind.Reset)
                {
                    var box=WeaponPickerGeometry.Tooltip(frame.Controls.Metric,frame.Screen,Math.Min(280,frame.Screen.W-16),32);
                    Fill(box,Background);Border(box,Accent);Label(new(box.X+6,box.Y,box.W-12,box.H),status,small!,Accent);
                }
                return; // no stat card while hovering star, dropdown, clear or held controls
            }
            Entry? hovered=null;int hoveredCount=0;
            foreach(var row in frame.Rows){if(row.Hovered&&row.Entry.Data!=null){hovered=row.Entry;hoveredCount++;}}
            if(hoveredCount!=1)return;var entry=hovered!;ratings.TryGetValue((active.Scope.Slot,entry.Data!.StableId),out var rating);
            if(!frame.Info.Valid)return;DrawCard(frame,entry,rating);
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
        if(tabDiagArmed){long b1=Stopwatch.GetTimestamp();tabFillTicks+=l0-f0;tabLineTicks+=b0-l0;tabLabelTicks+=b1-b0;}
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
                if(p==state.BadSprite){if(++state.BadStreak>=5){state.BadSprite=0;state.BadStreak=0;}else state.NextTry=now+IconBackoff(state.BadStreak);return false;}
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
                if(state is not null){state.GoodNative=nativePtr;state.BadNative=0;state.BadDraw=0;state.BadStreak=0;state.NextTry=0;}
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
        if((allowLookup||state?.Sprite is not null)&&TryCacheIcon(checksum,now,allowLookup,out var cachedCandidate))candidates.Add(cachedCandidate);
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
    private bool DrawIconSprite(WeaponUiRect rect,Sprite sprite,double now,out string phase)
    {
        phase="readable";
        if(!rect.Valid||!WeaponCardRenderGuard.Alive(sprite))return false;
        var texture=sprite.texture;
        if(!WeaponCardRenderGuard.Alive(texture))return false;
        phase="size";
        if(texture!.width<=0||texture.height<=0)return false;
        phase="uv";
        var source=sprite.textureRect;
        if(source.width<=0||source.height<=0)return false;
        float aspect=source.width/source.height,w=rect.W,h=rect.H;
        if(aspect>w/h)h=w/aspect;else w=h*aspect;
        var fit=new WeaponUiRect(rect.X+(rect.W-w)*.5f,rect.Y+(rect.H-h)*.5f,w,h);
        bool atlas=source.x>.5f||source.y>.5f||source.width<texture.width-.5f||source.height<texture.height-.5f;
        phase=atlas?"draw-atlas":"draw-whole";
        var old=GUI.color;
        try
        {
            GUI.color=Color.white;
            if(!atlas){GUI.DrawTexture(RectOf(fit),texture);return true;}
            var coords=new Rect(source.x/texture.width,source.y/texture.height,source.width/texture.width,source.height/texture.height);
            try{GUI.DrawTextureWithTexCoords(RectOf(fit),texture,coords,true);}
            catch{atlasApiFailed=true;atlasApiStreak++;atlasApiNextTry=now+AtlasApiBackoff(atlasApiStreak);throw;}
            atlasApiFailed=false;atlasApiStreak=0;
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
        failed.Sprite=null;failed.GoodNative=0;failed.BadStreak++;
        failed.NextTry=now+IconBackoff(failed.BadStreak);
        if(borrowed)failed.BadSprite=pointer;else failed.BadDraw=pointer;
    }
    [HideFromIl2Cpp]
    private bool DrawOneIcon(WeaponUiRect rect,uint checksum,IconCandidate candidate,double now)
    {
        string source=IconSourceNames[(int)candidate.Source];
        string phase="draw";bool drawn=false;
        try{drawn=candidate.Sprite is not null?DrawIconSprite(rect,candidate.Sprite,now,out phase):DrawTextureFit(rect,candidate.Texture!);}
        catch(Exception error){Fault("card-icon",source,phase,error);}
        if(drawn){IconDrawn(source);return true;}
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
    private void DrawCard(Frame frame,Entry entry,WeaponCardRating? rating)
    {
        var data=entry.Data!;
        uint checksum=0;Gear.GearIDRange? range=null;
        try{range=entry.Item?.m_gearID;if(range!=null)checksum=range.GetChecksum();}catch{}
        if(checksum==0)checksum=entry.Checksum;
        double now=Time.realtimeSinceStartup;
        var candidates=iconCandidates;candidates.Clear();
        bool fileProbed=false;
        if(atlasApiFailed&&now<atlasApiNextTry)
        {
            fileProbed=true;
            try{if(TryFileIcon(checksum,now,out var atlasPng))candidates.Add(atlasPng);}
            catch(Exception error){Fault("card-file-icon","file","read",error);}
        }
        if(candidates.Count==0)
        {
            try{CollectIconCandidates(entry,checksum,range,now,candidates);}
            catch(Exception error){Fault("card-icon-resolve","native","resolve",error);candidates.Clear();}
            if(!fileProbed)fileProbed=candidates.Count==0;
        }
        bool hasIcon=candidates.Count>0;
        if(lastInfo!=frame.Info||lastLayoutHasIcon!=hasIcon){lastInfo=frame.Info;lastLayoutHasIcon=hasIcon;cardCache.Clear();}
        var fontIdentity=WeaponCardRenderGuard.PointerOf(CurrentFont);
        var key=new WeaponTooltipKey(data,rating,fontIdentity,frame.Screen.W,frame.Screen.H);
        cardCache.Lookup(key,now,out var l,out bool build);
        if(build)l=cardCache.Build(key,now,()=>BuildCardLayout(frame.Screen,frame.Info,data,rating,hasIcon));
        if(l==null)
        {
            var area=WeaponCardUi.CardArea(frame.Info,frame.Screen);if(!area.Valid)return;
            var notice=WeaponCardUi.PlaceCard(frame.Info,frame.Screen,Math.Min(320,area.W),Math.Min(40,area.H));if(!notice.Valid)return;
            EnsureStyles(11,true);Fill(notice,Background);Border(notice,LineColor);Label(new(notice.X+6,notice.Y,notice.W-12,notice.H),"窗口不足，无法完整显示情报",small!,Muted);return;
        }
        EnsureStyles(l.FontSize,true);
        var box=WeaponCardUi.PlaceCard(frame.Info,frame.Screen,l.Width,l.Height);if(!box.Valid)return;
        Fill(box,Background);Border(box,LineColor);Fill(new(box.X,box.Y,box.W,3),Accent);
        // Text and score come before optional icon work; a failed icon/style/color never hides the card.
        foreach(var op in l.Ops)
        {
            var r=new WeaponUiRect(box.X+op.Rect.X,box.Y+op.Rect.Y,op.Rect.W,op.Rect.H);
            if(!box.Covers(r)){r=r.Intersect(box);if(!r.Valid)continue;}
            try{Label(r,op.Text,StyleOf(op.Style),op.Color);}catch(Exception error){Fault("card-text","text","label",error);DropStyles();}
        }
        if(l.Radar&&l.RadarValues.Length==WeaponCardUi.MetricCount)
        {
            try{DrawRadar(box,l);}catch(Exception error){Fault("card-radar","radar","draw",error);DropStyles();}
        }
        if(l.IconRect.Valid&&candidates.Count>0)
            DrawCardIcon(new(box.X+l.IconRect.X,box.Y+l.IconRect.Y,l.IconRect.W,l.IconRect.H),checksum,fileProbed,candidates,now);
    }
    [HideFromIl2Cpp]
    private void DrawRadar(WeaponUiRect box,CardLayout l)
    {
        if(l.RadarValues.Length!=WeaponCardUi.MetricCount||l.RadarWidth<=0||l.RankHeight<=0)return;
        float x=box.X+10+l.LeftWidth+8,y=box.Y+l.Header,w=l.RadarWidth,h=l.RankHeight;
        float radius=Math.Max(6,Math.Min((w-44)/2.44f,(h-16)/2.44f));var c=new Vector2(x+w*.5f,y+h*.5f);
        Vector2 Point(int i,double v){float rad=-Mathf.PI*.5f+i*Mathf.PI*2f/5f;return c+new Vector2(Mathf.Cos(rad),Mathf.Sin(rad))*(float)(radius*v);}
        for(int i=0;i<5;i++)
        {
            int j=(i+1)%5;DrawLine(Point(i,1),Point(j,1),1,LineColor);DrawLine(Point(i,.75),Point(j,.75),1,LineColor);DrawLine(Point(i,.5),Point(j,.5),1,LineColor);DrawLine(c,Point(i,1),1,LineColor);
        }
        for(int i=0;i<5;i++){int j=(i+1)%5;DrawLine(Point(i,l.RadarValues[i]),Point(j,l.RadarValues[j]),2,Accent);}
        for(int i=0;i<5;i++)
        {
            var p=Point(i,1.28);var label=new WeaponUiRect(p.x-24,p.y-8,48,l.FontSize+4).Intersect(box);
            if(label.Valid)Label(label,WeaponCardUi.RadarLabel(i),center!,Muted);
        }
    }
    [HideFromIl2Cpp]
    private CardLayout? BuildCardLayout(WeaponUiRect screen,WeaponUiRect info,WeaponStatCardData data,WeaponCardRating? rating,bool hasIcon)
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
        string titleMarkup=WeaponCardUi.SafeMarkup(data.DisplayName),titlePlain=WeaponCardUi.PlainText(data.DisplayName),overall=WeaponCardUi.OverallText(rating);
        string localizedPlain=SubtitleText(titlePlain,WeaponCardUi.PlainText(data.LocalizedName));
        var metricLines=new string[WeaponCardUi.MetricCount];
        if(ranked)for(int i=0;i<WeaponCardUi.MetricCount;i++)
        {
            double? axis=rating?.Axes!=null&&i<rating.Axes.Count?rating.Axes[i]:null;
            metricLines[i]=WeaponCardUi.FormatMetric(i,WeaponCardUi.MetricValue(data,i),axis);
        }
        var radar=ranked?WeaponCardUi.RadarValues(rating):null;
        float width=Math.Min(area.W,760f);int start=Math.Clamp((int)(screen.H/75),13,18);
        for(int font=start;font>=11;font--)
        {
            EnsureStyles(font,true);
            int preferred=width>=680?3:width>=430?2:1;
            for(int pass=0;pass<4;pass++)
            {
                int columns=pass==0?preferred:pass==1?Math.Min(4,preferred+1):pass==2?4:1;
                if(pass==3&&columns==preferred)continue;
                var layout=TryBuild(area,width,font,columns,display,notice,titleMarkup,titlePlain,localizedPlain,overall,metricLines,radar,ranked,hasIcon);
                if(layout!=null)return layout;
            }
        }
        return null;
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
    private CardLayout? TryBuild(WeaponUiRect area,float width,int font,int columns,IReadOnlyList<WeaponStatField> display,string notice,string titleMarkup,string titlePlain,string localizedPlain,string overall,string[] metricLines,double[]? radar,bool ranked,bool hasIcon)
    {
        float iconW=hasIcon?Math.Clamp(width*.30f,40f,112f):0f,iconH=hasIcon?Math.Max(24f,iconW*.5f):0f;
        float titleX=10+(hasIcon?iconW+8f:0f),titleW=width-titleX-10;
        if(titleW<20)return null;
        float titleH=LineHeight(titlePlain,titleW,title!,font),localH=localizedPlain.Length>0?LineHeight(localizedPlain,titleW,wrap!,font):0f;
        float header=Math.Max(iconH,titleH+localH)+10;
        float radarW=radar!=null?Math.Clamp(width*.38f,84,180):0,leftW=Math.Max(40,width-20-(radarW>0?radarW+8:0));
        float overallH=0,rankH=0;float[]? metricH=null;
        if(ranked)
        {
            overallH=LineHeight(overall,leftW,bold!,font)+2;metricH=new float[WeaponCardUi.MetricCount];float leftH=overallH;
            for(int i=0;i<metricH.Length;i++){metricH[i]=string.IsNullOrEmpty(metricLines[i])?0:LineHeight(metricLines[i],leftW,wrap!,font)+1;leftH+=metricH[i];}
            rankH=Math.Max(leftH,radarW>0?radarW+20:0);
        }
        int count=display.Count,per=count==0?0:(count+columns-1)/columns;
        float inner=columns==1?width-20:(width-20-(columns-1)*10)/columns;
        if(count>0&&inner<=10)return null;
        float fieldsStart=header+rankH+(count>0||notice.Length>0?8:0),maxBottom=fieldsStart;bool fits=true;
        var fieldOps=new List<TextOp>();
        if(notice.Length>0)
        {
            float noticeW=width-20;
            if(noticeW<=10)return null;
            float noticeH=LineHeight(notice,noticeW,wrap!,font)+3;
            if(fieldsStart+noticeH>area.H-6)return null;
            fieldOps.Add(new TextOp(new WeaponUiRect(10,fieldsStart,noticeW,noticeH-3),notice,SWrap,Muted));
            maxBottom=Math.Max(maxBottom,fieldsStart+noticeH);
        }
        for(int col=0;col<columns&&fits;col++)
        {
            float x=10+col*(inner+10),y=fieldsStart;int end=Math.Min(count,(col+1)*per);
            for(int i=col*per;i<end;i++)
            {
                var f=display[i];string text=f.Label+"："+f.Value;float h=LineHeight(text,inner,wrap!,font)+3;
                if(y+h>area.H-6){fits=false;break;}
                fieldOps.Add(new TextOp(new WeaponUiRect(x,y,inner,h-3),text,SWrap,Ink));y+=h;
            }
            maxBottom=Math.Max(maxBottom,y);
        }
        if(!fits)return null;
        if(fieldsStart>area.H-4)return null;
        float height=Math.Min(area.H,maxBottom+8);
        if(header+rankH+8>height)return null;
        var ops=new List<TextOp>(9+fieldOps.Count){new(new WeaponUiRect(titleX,6,titleW,Math.Max(1,titleH)),titleMarkup,STitle,Accent)};
        if(localizedPlain.Length>0)ops.Add(new TextOp(new WeaponUiRect(titleX,6+titleH,titleW,Math.Max(1,localH)),localizedPlain,SWrap,Ink));
        if(ranked)
        {
            ops.Add(new TextOp(new WeaponUiRect(10,header,leftW,Math.Max(1,overallH-2)),overall,SBold,Accent));
            float y=header+overallH;
            for(int i=0;i<metricH!.Length;i++){if(metricH[i]<=0)continue;ops.Add(new TextOp(new WeaponUiRect(10,y,leftW,Math.Max(1,metricH[i]-1)),metricLines[i],SWrap,Ink));y+=metricH[i];}
        }
        ops.AddRange(fieldOps);
        var iconRect=hasIcon?new WeaponUiRect(10,6,iconW,iconH):default;
        return new CardLayout(width,height,ops.ToArray(),iconRect,radar!=null,radar??Array.Empty<double>(),radarW,leftW,header,rankH,font);
    }
    [HideFromIl2Cpp]
    private static float LineHeight(string text,float width,GUIStyle style,int font)
    {var h=Measure(text,width,style);return float.IsFinite(h)&&h>0?h:font+4;}
    [HideFromIl2Cpp]
    private static float Measure(string text,float width,GUIStyle style)
    {if(string.IsNullOrEmpty(text))return 0;float height=style.CalcHeight(new GUIContent(text),Math.Max(1,width));return float.IsFinite(height)&&height>0?(float)Math.Ceiling(height)+1:float.NaN;}
}
