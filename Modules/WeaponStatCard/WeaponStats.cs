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
}

internal enum WeaponChargeMode { Unknown, None, Serial, OverlapTail, FirstHoldOnly, FirstHoldSteady, AfterGate }
internal enum WeaponTailMode { Unknown, Partial, CompleteOnly }
internal enum WeaponCooldownMode { Unknown, ReplaceBurst, MaxAll }
internal sealed record WeaponMetricInput(
    double Damage, int Pellets, int Magazine, int TriggerShots, double ShotDelay, double BurstDelay,
    double Cooldown, double Charge, WeaponChargeMode ChargeMode, WeaponTailMode TailMode,
    double Precision, double AmmoCost, double ReserveUnits, double ResourceUnits,
    bool DamageComparable = true, bool TimingComparable = true, bool TriggerComparable = true,
    bool AmmoComparable = true, WeaponCooldownMode CooldownMode = WeaponCooldownMode.Unknown);
internal sealed record WeaponMetricResult(double?[] Metrics, double? DpsLow, double? DpsHigh,
    double? NominalRpm, double? TriggerNominal, double? MagazineLow, double? MagazineHigh,
    double? ReserveShots, double? MaxCarry, double? NominalRefill, double? NominalRefillPercent);

internal sealed record WeaponIdentity(string Stable,string Gameplay,string Legacy,bool Comparable);
internal sealed record WeaponTimingDecision(double Delay,bool Known,WeaponCooldownMode CooldownMode);

internal static class WeaponStats
{
    internal const int MetricCount = 5;
    internal static WeaponTimingDecision ResolveTiming(double delay,bool present,bool hasData,bool proven,bool burst,double charge,double cooldown)
    {
        // Installation alone is not activation: the exact source creates a custom component
        // only if TryGetCustomData succeeds. Unknown/missing data never borrows the EWC clamp.
        bool componentModel=present&&hasData&&proven;
        double resolved=componentModel&&Nonnegative(delay)?Math.Max(delay,1d/512d):delay;
        // Do not rank an actually clamped extreme rate without runtime cadence evidence.
        bool clamped=componentModel&&resolved!=delay;
        // Static nominal cadence is also defined for burst groups (BurstDelay + (k-1)*ShotDelay);
        // charge/cooldown cycle certainty is decided by ChargeMode/CooldownMode in Evaluate.
        bool known=Positive(resolved)&&!clamped&&(componentModel||!hasData);
        return new(resolved,known,componentModel?WeaponCooldownMode.ReplaceBurst:WeaponCooldownMode.Unknown);
    }
    // Authority is the active chain: category.BaseItem -> ItemDataBlock,
    // GearBuilder.GetArchetypeID(category, selectedMode) -> ArchetypeDataBlock.
    // Gear BaseItem component and raw mode differ legitimately from the active instance.
    internal static bool KnownFireMode(int mode) => mode is 0 or 1 or 2 or 10 or 11 or 12 or 13;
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
        double? dpsLow = null, dpsHigh = null, rpm = null;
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
                    if(s.Charge==0) return (ordinary,ordinary,true);
                    switch(s.ChargeMode)
                    {
                        case WeaponChargeMode.FirstHoldSteady: return (ordinary,ordinary,true);
                        case WeaponChargeMode.AfterGate:
                        {
                            double gate = s.Cooldown > 0 ? s.Cooldown : Math.Max(s.ShotDelay, s.BurstDelay);
                            double cycle = (triggerCount - 1) * s.ShotDelay + Math.Max(s.ShotDelay, gate + s.Charge);
                            return (cycle, cycle, true);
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
                        rpm=Finite(60*triggerCount/lowCycle);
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
        return new(metrics,dpsLow,dpsHigh,rpm,trigger,magLow,magHigh,reserve,carry,refill,percentage);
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
        =>a==null?b==null:b!=null&&a.StableId==b.StableId&&a.LegacyId==b.LegacyId&&a.GameplayId==b.GameplayId&&a.DisplayName==b.DisplayName&&a.LocalizedName==b.LocalizedName&&a.ComparisonModel==b.ComparisonModel&&a.Metrics.SequenceEqual(b.Metrics)&&a.Fields.SequenceEqual(b.Fields);
}
