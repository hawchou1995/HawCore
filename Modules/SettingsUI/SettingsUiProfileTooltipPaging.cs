namespace HawCore.SettingsUI;

// Content identity and actual geometry of the last painted title. Rebuilt item instances need not be retained.
internal readonly record struct ProfileTooltipKey(int Kind,string File,string Section,string Entry,string Title,string Help,
    float RowY,float RowWidth,float Scroll,float ContentX,float ContentY,float ContentWidth,float ContentHeight,int ScreenWidth,int ScreenHeight);

internal readonly record struct ProfileTooltipPlan(float Width,float TitleHeight,float FullHelpHeight,float ViewHeight,float HintHeight,float Step,int PageCount)
{
    internal bool IsValid=>PageCount>0;
    internal bool Overflow=>PageCount>1;
    internal static ProfileTooltipPlan Create(float width,float title,float help,float available,float titleGap,float line,float hint)
    {
        if (!float.IsFinite(width)||width<=0f||!float.IsFinite(title)||title<0f||!float.IsFinite(help)||help<=0f
            ||!float.IsFinite(available)||available<=0f||!float.IsFinite(titleGap)||titleGap<0f
            ||!float.IsFinite(line)||line<=0f||!float.IsFinite(hint)||hint<=0f) return default;
        if (title+titleGap+help<=available) return new(width,title,help,help,0f,0f,1);
        // Reserve a full help line and a page footer before capping an extraordinarily long title.
        float maxTitle=available-titleGap-hint-line;
        if(maxTitle<0f||(title>0f&&maxTitle<Math.Min(title,line))) return default;
        title=Math.Min(title,maxTitle);
        float view=Math.Min(help,available-title-titleGap-hint);
        if(view<=0f) return default;
        if(view>=help) return new(width,title,help,help,0f,0f,1);
        // Pages overlap by a line when physically possible; last page reaches the exact end, never trims content.
        float stride=view>line?Math.Max(1f,view-line):Math.Max(1f,view*0.5f);
        double count=1+Math.Ceiling(((double)help-view)/stride);
        if(count>int.MaxValue||count<2) return default;
        return new(width,title,help,view,hint,stride,(int)count);
    }
    internal float Offset(int page)
    {
        if(!Overflow) return 0f;
        int p=Math.Clamp(page,0,PageCount-1);
        return (float)Math.Min(FullHelpHeight-ViewHeight,(double)p*Step);
    }
}

/// <summary>Only the current hovered profile description is cached; no per-row text measurement or allocations.</summary>
internal sealed class ProfileTooltipPager
{
    private ProfileTooltipKey key;
    private ProfileTooltipPlan plan;
    private bool present;
    private ProfileTooltipKey failedKey;
    private bool pendingRetry;
    private double retryAt;
    internal bool HasOverflow=>present&&plan.Overflow;
    internal int Page { get; private set; }
    internal string Hint { get; private set; }=string.Empty;
    internal bool TryGet(ProfileTooltipKey current,out ProfileTooltipPlan cached)
    {
        cached=plan;
        return present&&key==current;
    }
    internal bool CanMeasure(ProfileTooltipKey current,double now)
        => !pendingRetry||failedKey!=current||!double.IsFinite(now)||now>=retryAt||now<retryAt-0.25;

    // Failed native measurement is not a geometry plan. No fallback may arm the wheel or claim completeness.
    internal bool AcceptMeasurement(ProfileTooltipKey current,ProfileTooltipPlan currentPlan,bool confirmed,double now)
    {
        Clear();
        if(!confirmed)
        {
            failedKey=current;pendingRetry=true;retryAt=double.IsFinite(now)?now+0.25:0;
            return false;
        }
        key=current;plan=currentPlan;present=true;RefreshHint();
        return true;
    }
    internal bool TryTurn(ProfileTooltipKey current,bool shift,float delta)
    {
        if(!shift||!float.IsFinite(delta)||delta==0f||!TryGet(current,out var cached)||!cached.Overflow) return false;
        int next=Page;
        if(delta>0f&&Page<cached.PageCount-1) next++;
        else if(delta<0f&&Page>0) next--;
        if(next!=Page){Page=next;RefreshHint();}
        return true; // even at the boundary; intentional Shift+wheel never moves the underlying list
    }
    private void RefreshHint()=>Hint=plan.Overflow?$"{Page+1}/{plan.PageCount} · Shift+滚轮继续阅读":string.Empty;
    internal void Clear()
    {
        present=false;key=default;plan=default;Page=0;Hint=string.Empty;
        pendingRetry=false;failedKey=default;retryAt=0;
    }
}
