using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace HawCore.WeaponStatCard;

internal sealed record WeaponStatField(string Label, string Value, string? Detail = null)
{
    internal string Group { get; init; } = "基础属性";
}
internal sealed record WeaponStatCardData(int Slot, string StableId, string GameplayId, string DisplayName,
    string ComparisonModel, double?[] Metrics, IReadOnlyList<WeaponStatField> Fields, string? LegacyId = null,
    string? LocalizedName = null)
{
    internal uint ArchetypeId { get; init; }
    internal string? UnratedReason { get; init; }
    internal WeaponCardExtra? Extra { get; init; }
}

internal sealed record WeaponCardExtra(double? Precision, double? StaggerDps, double? ReloadSeconds,
    double? ReloadEfficiency, WeaponFalloff? Falloff);

// Native/EWC curve over a shared distance axis: start<end declines linearly to the runtime floor
// (BulletWeapon.s_falloffMin); start==end is a step (Map returns 1 below start, 0 otherwise, then max floor).
internal sealed record WeaponFalloff
{
    internal WeaponFalloff(double startMeters, double endMeters, double minimumRetention)
    {
        StartMeters = startMeters;
        EndMeters = endMeters;
        MinimumRetention = minimumRetention;
    }

    internal double StartMeters { get; }
    internal double EndMeters { get; }
    internal double MinimumRetention { get; }
    internal double SpanMeters => EndMeters - StartMeters;
    internal bool IsStep => EndMeters == StartMeters;
    // Geometric mid-point of the falloff span and the distance where retention reaches the floor.
    // Half-damage point only exists when the floor is <=50%: a linear decline (or a step whose
    // floor is <=50%) first reaches <=50% at its mid-point/start; floors >50% never do.
    internal double? HalfMeters => MinimumRetention <= 0.5 ? StartMeters + 0.5 * SpanMeters : null;
    internal double FloorMeters => StartMeters + (1 - MinimumRetention) * SpanMeters;
    private bool Valid => double.IsFinite(StartMeters) && double.IsFinite(EndMeters) && StartMeters >= 0
        && EndMeters >= StartMeters && double.IsFinite(MinimumRetention) && MinimumRetention >= 0 && MinimumRetention <= 1;

    internal double? RetentionAt(double meters)
    {
        if (!Valid || !double.IsFinite(meters) || meters < 0) return null;
        if (IsStep) return meters < StartMeters ? 1 : MinimumRetention;
        double raw = (EndMeters - meters) / SpanMeters;
        return Math.Min(1, Math.Max(MinimumRetention, raw));
    }

    internal double? AveragePercent(double extentMeters)
    {
        if (!Valid || !double.IsFinite(extentMeters) || extentMeters <= 0) return null;
        double area;
        if (IsStep)
        {
            double step = Math.Min(extentMeters, StartMeters);
            area = step + (extentMeters - step) * MinimumRetention;
        }
        else if (extentMeters <= StartMeters) area = extentMeters;
        else
        {
            double floorAt = FloorMeters;
            double linearEnd = Math.Min(extentMeters, floorAt);
            double length = linearEnd - StartMeters;
            area = StartMeters + (length - length * length / (2 * SpanMeters))
                + Math.Max(0, extentMeters - floorAt) * MinimumRetention;
        }
        double percent = area / extentMeters * 100;
        return double.IsFinite(percent) ? percent : null;
    }

    internal double? DamageAt(double meters, double triggerDamage)
    {
        if (!double.IsFinite(triggerDamage) || triggerDamage < 0) return null;
        if (RetentionAt(meters) is not double retention) return null;
        double damage = triggerDamage * retention;
        return double.IsFinite(damage) ? damage : null;
    }
}

internal enum WeaponChargeMode { Unknown, None, Serial, OverlapTail, FirstHoldOnly, FirstHoldSteady, AfterGate, SemiBurst }
internal enum WeaponTailMode { Unknown, Partial, CompleteOnly }
internal enum WeaponCooldownMode { Unknown, ReplaceBurst, MaxAll }
internal sealed record WeaponMetricInput(
    double Damage, int Pellets, int Magazine, int TriggerShots, double ShotDelay, double BurstDelay,
    double Cooldown, double Charge, WeaponChargeMode ChargeMode, WeaponTailMode TailMode,
    double Precision, double AmmoCost, double ReserveUnits, double ResourceUnits,
    bool DamageComparable = true, bool TimingComparable = true, bool TriggerComparable = true,
    bool AmmoComparable = true, WeaponCooldownMode CooldownMode = WeaponCooldownMode.Unknown,
    int SemiBurstShots = 0, double SemiBurstTimeout = 0);
internal sealed record WeaponMetricResult(double?[] Metrics, double? DpsLow, double? DpsHigh,
    double? NominalRpm, double? TriggerNominal, double? MagazineLow, double? MagazineHigh,
    double? ReserveShots, double? MaxCarry, double? NominalRefill, double? NominalRefillPercent)
{
    internal double? MagazineSeconds { get; init; }
}

internal sealed record WeaponIdentity(string Stable,string Gameplay,string Legacy,bool Comparable);
internal sealed record WeaponTimingDecision(double Delay,bool Known,WeaponCooldownMode CooldownMode,double TimerScale = 1d);

internal static class WeaponStats
{
    internal const int MetricCount = 5;
    internal static WeaponTimingDecision ResolveTiming(double delay,bool present,bool hasData,bool proven,bool burst,double charge,double cooldown)
    {
        // EWC activation is required for its component model. Its local fire-rate component clamps
        // CurrentFireRate to [0.001, 512] (interval [1/512, 1000]) and scales Burst/Cooldown by
        // BaseFireRate / CurrentFireRate; unclamped values keep the native fields (scale 1).
        bool componentModel=present&&hasData&&proven;
        bool validDelay=Nonnegative(delay);
        double baseDelay=validDelay?Math.Max(delay,1d/512d):delay;
        double resolved=componentModel&&validDelay?Math.Min(baseDelay,1000d):delay;
        bool clamped=componentModel&&validDelay&&resolved!=delay;
        bool known=Positive(resolved)&&!clamped&&(componentModel||!hasData);
        double scale=componentModel&&validDelay&&resolved>0?resolved/baseDelay:1d;
        return new(resolved,known,componentModel?WeaponCooldownMode.ReplaceBurst:WeaponCooldownMode.Unknown,scale);
    }
    // Authority is the active chain: category.BaseItem -> ItemDataBlock,
    // GearBuilder.GetArchetypeID(category, selectedMode) -> ArchetypeDataBlock.
    // Gear BaseItem component and raw mode differ legitimately from the active instance.
    internal static bool KnownFireMode(int mode) => mode is 0 or 1 or 2 or 3 or 10 or 11 or 12 or 13;
    internal static bool SourceAgreement(uint categoryBase,int selectedMode,int actualMode)
        => categoryBase!=0 && selectedMode is 0 or 1 or 2 or 3 or 10 or 11 or 12 or 13 && KnownFireMode(actualMode);
    internal static WeaponIdentity BuildIdentity(int slot,uint category,uint fireMode,IReadOnlyList<uint> components,
        bool complete,string? item,string? instance)
    {
        complete=complete && components.Count==54;
        string prefix=$"{slot}:{category}:{fireMode}";
        var all=new StringBuilder(prefix);
        var gameplay=new StringBuilder(prefix);
        bool knownPerks=true;
        for(int i=0;i<components.Count&&i<54;i++)
        {
            int x=i+1; uint id=components[i];
            all.Append(':').Append(id);
            if(x is <8 or >11) gameplay.Append(':').Append(id);
            if(id!=0 && x is 15 or 18 or 20 or 22 or 24 or 26 or 28 or 31 or 34 or 38 or 41 or 43 or 45 or 47 or 49 or 51 or 52 or 53 or 54)
                knownPerks=false;
        }
        item??=""; instance??="";
        if(!complete&&string.IsNullOrWhiteSpace(instance)) return new("","","",false);
        // Exact pre-fix key: retained only to migrate existing stores, never as the primary pin identity.
        string legacyKey=(string.IsNullOrWhiteSpace(instance)?all.ToString():prefix)
            +$":{item.Length}:{item}:{instance.Length}:{instance}";
        // A PlayFab item instance id is regenerated on relogin/gear rebuild. A complete 54-component
        // signature plus the catalog item id identifies the same equippable across instances without
        // ever falling back to a display name or conflating distinct gear with shared names.
        string stableKey=complete?all.ToString()+$":{item.Length}:{item}":legacyKey;
        string stable=Hash(stableKey);
        bool comparable=complete&&knownPerks;
        return new(stable,comparable?Hash(gameplay.ToString()):stable,Hash(legacyKey),comparable);
    }
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    internal static bool Nonnegative(double x) => double.IsFinite(x) && x >= 0;
    internal static bool Positive(double x) => double.IsFinite(x) && x > 0;
    private static double? Finite(double x) => Nonnegative(x) ? x : null;
    internal static double? EffectiveAmmoCost(double rawCost,bool sentry,bool shotgun,int pellets,double classFactor)
    {
        if(!Positive(rawCost)) return null;
        // Both installed reference GetTotalAmmo implementations multiply pellets and the
        // class factor ONLY for sentry. Player shotgun consumes one weapon shell cost.
        if(!sentry) return rawCost;
        if(!Positive(classFactor)||(shotgun&&pellets<=0)) return null;
        double effective=rawCost*classFactor*(shotgun?pellets:1);
        return Positive(effective)?effective:null;
    }

    // Evaluates a documented, target-independent static model. A nominal value can be shown
    // even if an input is not comparable. Only admitted scalar metrics go into ranking.
    internal static WeaponMetricResult Evaluate(WeaponMetricInput s)
    {
        var metrics = new double?[MetricCount];
        double? shot = Nonnegative(s.Damage) && s.Pellets > 0 ? Finite(s.Damage*s.Pellets) : null;
        double? reserve = null, carry = null, refill = null, percentage = null;
        // Full-carry count depends only on live ammo budget, cost and loaded clip;
        // refill pool and tool-refill comparability affect only axis 3.
        if (Positive(s.AmmoCost) && Nonnegative(s.ReserveUnits) && s.Magazine>0)
        {
            // Reference GetTotalAmmo truncates float(cap)/float(cost) before adding clip.
            float reserveFloat=(float)s.ReserveUnits/(float)s.AmmoCost;
            reserve=Nonnegative(reserveFloat)&&reserveFloat<=int.MaxValue?Finite(Math.Truncate(reserveFloat)):null;
            if (reserve.HasValue) carry=Finite(reserve.Value+s.Magazine);
        }
        if (Positive(s.AmmoCost) && Nonnegative(s.ResourceUnits) && carry.HasValue && carry.Value>0)
        {
            refill=Finite(.20*s.ResourceUnits/s.AmmoCost);
            if (refill.HasValue) percentage=Finite(refill.Value/carry.Value*100);
            if (s.AmmoComparable) metrics[3]=percentage;
        }
        // Axis 2: 100% full-carry non-weakspot total damage. Shot already includes pellets;
        // carry is total rounds (loaded + reserve), not trigger groups, so burst tails do not apply.
        double? carryDamage=carry.HasValue&&shot.HasValue?Finite(carry.Value*shot.Value):null;
        if (carryDamage.HasValue && s.DamageComparable && s.TriggerComparable) metrics[2]=carryDamage;
        double? trigger = null, magLow = null, magHigh = null;
        double? dpsLow = null, dpsHigh = null, rpm = null, magazineSeconds = null;
        if (shot.HasValue && s.Magazine > 0 && s.TriggerShots > 0)
        {
            int k = s.TriggerShots;
            int complete = s.Magazine / k * k;
            int remainder = s.Magazine - complete;
            int triggerCount = Math.Min(k, s.Magazine);
            trigger = Finite(shot.Value*triggerCount);
            bool triggerKnown = s.Magazine >= k || s.TailMode == WeaponTailMode.Partial;
            if (!triggerKnown && s.TailMode == WeaponTailMode.CompleteOnly) trigger = null;
            if (triggerKnown && s.DamageComparable && s.TriggerComparable) metrics[4] = trigger;

            int lowShots = remainder == 0 || s.TailMode == WeaponTailMode.Partial ? s.Magazine : complete;
            int highShots = s.TailMode == WeaponTailMode.CompleteOnly ? complete : s.Magazine;
            magLow = Finite(shot.Value*lowShots);
            magHigh = Finite(shot.Value*highShots);

            if (triggerKnown && Nonnegative(s.ShotDelay) && Nonnegative(s.BurstDelay) &&
                Nonnegative(s.Cooldown) && Nonnegative(s.Charge) && (triggerCount == 1 || s.ShotDelay > 0))
            {
                double replacementTail=Math.Max(s.ShotDelay,s.Cooldown>0?s.Cooldown:s.BurstDelay);
                double maxTail=Math.Max(s.ShotDelay,Math.Max(s.BurstDelay,s.Cooldown));
                double tailA=s.CooldownMode==WeaponCooldownMode.MaxAll?maxTail:replacementTail;
                double tailB=s.CooldownMode==WeaponCooldownMode.ReplaceBurst?replacementTail:maxTail;
                var a=CycleBounds(tailA);
                var b=CycleBounds(tailB);
                double lowCycle=Math.Min(a.Low,b.Low), highCycle=Math.Max(a.High,b.High);
                bool known=a.Known&&b.Known&&Math.Abs(lowCycle-highCycle)<1e-9;
                (double Low,double High,bool Known) CycleBounds(double tail)
                {
                    double within=(triggerCount-1)*s.ShotDelay;
                    double ordinary=within+tail;
                    double serial=ordinary+s.Charge;
                    double overlap=within+Math.Max(tail,s.Charge);
                    double firstHold=double.NaN;
                    if(lowShots==highShots&&highShots>0)
                    {
                        int groups=highShots/k, last=highShots%k;
                        double duration=groups*((k-1)*s.ShotDelay+tail);
                        if(last>0) duration+=(last-1)*s.ShotDelay+tail;
                        duration+=s.Charge;
                        if(Positive(duration)) firstHold=duration*triggerCount/highShots;
                    }
                    // C=0 only collapses to the plain ordinary cycle for the normal no-charge
                    // model; SemiBurst and Auto(FirstHoldSteady) carry their own C=0 semantics
                    // (averaging/reset/boundary and steady S) and must not skip their branch.
                    // Unknown/AfterGate also keep their dedicated branch when C=0.
                    if(s.Charge==0 && s.ChargeMode==WeaponChargeMode.None) return (ordinary,ordinary,true);
                    switch(s.ChargeMode)
                    {
                        // Auto continuous hold: startup charge and post-release K/B are not per-shot;
                        // steady cycle is ShotDelay alone.
                        case WeaponChargeMode.FirstHoldSteady: return (s.ShotDelay,s.ShotDelay,true);
                        case WeaponChargeMode.AfterGate:
                        {
                            double gate = s.Cooldown > 0 ? s.Cooldown : Math.Max(s.ShotDelay, s.BurstDelay);
                            double cycle = (triggerCount - 1) * s.ShotDelay + Math.Max(s.ShotDelay, gate + s.Charge);
                            return (cycle, cycle, true);
                        }
                        case WeaponChargeMode.SemiBurst:
                        {
                            // Native BWA_SemiBurst: K=0 writes +0x3c=max(S,B) after every shot;
                            // K>0 fires one shot per trigger, n shots arm cooldown K. d=max(S,C)
                            // is the fastest in-group click interval; timeout resets the count.
                            if(s.Cooldown <= 0)
                            {
                                double perShot=Math.Max(s.ShotDelay,s.BurstDelay)+s.Charge;
                                return Positive(perShot)?(perShot,perShot,true):(double.NaN,double.NaN,false);
                            }
                            double d=Math.Max(s.ShotDelay,s.Charge);
                            double tailGate=Math.Max(s.ShotDelay,s.Cooldown+s.Charge);
                            int n=s.SemiBurstShots;
                            if(n <= 1) return (tailGate,tailGate,true);
                            if(!Positive(d)||!Nonnegative(s.SemiBurstTimeout)||Math.Abs(d-s.SemiBurstTimeout)<1e-9)
                                return (double.NaN,double.NaN,false);
                            double burstCycle=d < s.SemiBurstTimeout ? ((n - 1) * d + tailGate) / n : d;
                            return (burstCycle,burstCycle,true);
                        }
                        case WeaponChargeMode.Serial: return (serial,serial,true);
                        case WeaponChargeMode.OverlapTail: return (overlap,overlap,true);
                        case WeaponChargeMode.FirstHoldOnly: return (firstHold,firstHold,true);
                        default:
                            // Important: not a guaranteed physical confidence interval, only the
                            // envelope of explicit candidate timer models; never rank this result.
                            double low=Math.Min(serial,overlap);
                            double high=Math.Max(serial,overlap);
                            if(Positive(firstHold)){low=Math.Min(low,firstHold);high=Math.Max(high,firstHold);}
                            return (low,high,false);
                    }
                }
                if (Positive(lowCycle) && Positive(highCycle))
                {
                    dpsLow=Finite(shot.Value*triggerCount/highCycle);
                    dpsHigh=Finite(shot.Value*triggerCount/lowCycle);
                    if (known)
                    {
                        // Nominal magazine firing time = capacity * cycle / triggerCount; independent of
                        // whether the last burst is partial and still defined at zero damage.
                        if (triggerCount > 0 && Positive(lowCycle))
                            magazineSeconds = Finite(s.Magazine * lowCycle / triggerCount);
                        if (s.TimingComparable) rpm=Finite(60*triggerCount/lowCycle);
                        if (s.DamageComparable && s.TimingComparable && s.TriggerComparable)
                        {
                            metrics[0]=dpsHigh;
                            if (Nonnegative(s.Precision) && metrics[0] is double dps)
                                metrics[1]=Finite(dps*s.Precision);
                        }
                    }
                }
            }
        }
        return new(metrics,dpsLow,dpsHigh,rpm,trigger,magLow,magHigh,reserve,carry,refill,percentage)
            { MagazineSeconds = magazineSeconds };
    }

    internal static WeaponFalloff? Falloff(double startMeters,double endMeters,double minimumRetention)
        =>Nonnegative(startMeters)&&Nonnegative(endMeters)&&endMeters>=startMeters
            &&double.IsFinite(minimumRetention)&&minimumRetention>=0&&minimumRetention<=1
            ?new WeaponFalloff(startMeters,endMeters,minimumRetention):null;

    internal static WeaponCardExtra Extra(WeaponMetricResult r,double precision,double staggerMultiplier,
        double reloadSeconds,WeaponFalloff? falloff,bool reloadKnown)
    {
        double? precisionValue=Finite(precision);
        double? ordinaryDps=r.Metrics.Length>0?r.Metrics[0]:null;
        double? staggerDps=ordinaryDps.HasValue&&Nonnegative(staggerMultiplier)
            ?Finite(ordinaryDps.Value*staggerMultiplier):null;
        double? reload=reloadKnown?Finite(reloadSeconds):null;
        double? magazineSeconds=ordinaryDps.HasValue?r.MagazineSeconds:null;
        double? efficiency=magazineSeconds.HasValue&&reload.HasValue
            &&magazineSeconds.Value+reload.Value>0
            ?Finite(magazineSeconds.Value/(magazineSeconds.Value+reload.Value)*100):null;
        return new(precisionValue,staggerDps,reload,efficiency,falloff);
    }

    // 行副标题/ArchetypeName 优先，PublicName 回退；与型号仅大小写或安全色码不同则视为重复。
    // 原文本原样返回，安全颜色由渲染侧 SafeMarkup 统一清洗。
    internal static string? LocalizedName(string? rowName,string? archetypeName,string? publicName,string? model)
        =>DistinctName(rowName,model)??DistinctName(archetypeName,model)??DistinctName(publicName,model);
    internal static string? DistinctName(string? candidate,string? model)
    {
        if(string.IsNullOrWhiteSpace(candidate)) return null;
        string name=candidate.Trim();
        string plain=WeaponCardUi.PlainText(name).Trim();
        return plain.Length==0||string.Equals(plain,WeaponCardUi.PlainText(model).Trim(),StringComparison.OrdinalIgnoreCase)?null:name;
    }
    internal static bool SameData(WeaponStatCardData? a,WeaponStatCardData? b)
        =>a==null?b==null:b!=null&&a.StableId==b.StableId&&a.LegacyId==b.LegacyId&&a.GameplayId==b.GameplayId&&a.DisplayName==b.DisplayName&&a.LocalizedName==b.LocalizedName&&a.ComparisonModel==b.ComparisonModel&&a.Metrics.SequenceEqual(b.Metrics)&&a.Fields.SequenceEqual(b.Fields)&&Equals(a.Extra,b.Extra);
}
