using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace HawCore.WeaponStatCard;

/// <summary>
/// Display-only union of clean player-facing fields from the two reference mods and the current reader.
/// The raw reader/model remains available internally for evidence and scoring.
/// </summary>
internal static class WeaponCardPresentation
{
    private static readonly HashSet<(string Group,string Label)> ReferenceFields = new()
    {
        // A: title fire mode/rate/bolt group; A+B: numeric stats.
        ("射击与伤害","射击模式"), ("射击与伤害","单弹丸伤害"),
        ("射击与伤害","弹丸数"), ("射击与伤害","精准倍率"),
        ("射击与伤害","硬直倍率"), ("射击与伤害","标准射速"),
        ("射击与伤害","基础射速（非实际）"), ("射击与伤害","连发组"), ("射击与伤害","蓄力时间"),
        ("射击与伤害","SemiBurst 超时"),
        ("弹药与补给","弹匣容量"), ("弹药与补给","最大携弹"), ("弹药与补给","炮塔总弹"),
        ("弹药与补给","换弹时间"),
        ("操控","衰减开始"), ("操控","衰减结束"),
        ("操控","穿透"), ("操控","穿透次数上限"),
        ("操控","腰射散布"), ("操控","瞄准散布"),
        ("操控","霰弹弹丸散布"), ("操控","霰弹综合散布"),
        // A melee verbose reach + hit capability; A/B detailed attack fields.
        ("近战","轻击伤害"), ("近战","蓄力伤害"),
        ("近战","轻击硬直倍率"), ("近战","蓄力硬直倍率"),
        ("近战","轻击精准倍率"), ("近战","蓄力精准倍率"),
        ("近战","轻击休眠倍率"), ("近战","蓄力休眠倍率"),
        ("近战","轻击背击倍率"), ("近战","蓄力背击倍率"),
        ("近战","轻击环境倍率"), ("近战","蓄力环境倍率"),
        ("近战","近战距离"), ("近战","多目标命中"),
        ("近战","蓄力时可跑"), ("近战","满伤蓄力"),
    };

    private static int CoreMetric(string group,string label) => (group,label) switch
    {
        ("射击与伤害","普通 DPS") => 0,
        ("射击与伤害","标准弱点 DPS") => 1,
        ("弹药与补给","弹匣总伤") => 2,
        ("弹药与补给","20% 补给效率") => 3,
        ("射击与伤害","单次扳机总伤") => 4,
        _ => -1
    };

    internal static bool HasValue(string? value)
        => !string.IsNullOrWhiteSpace(value)
            && !string.Equals(value.Trim(),"N/A",StringComparison.OrdinalIgnoreCase);

    internal static bool ValidMetric(WeaponStatCardData data,int index)
        => index>=0 && index<data.Metrics.Length && data.Metrics[index] is double d
            && double.IsFinite(d) && d>=0;

    private static string CleanLabel(string label) => label switch
    {
        "最大携弹（理论）" => "最大携弹",
        "理论炮塔总弹" => "炮塔总弹",
        _ => label.EndsWith("（理论）",StringComparison.Ordinal)?label[..^4]:label
    };

    private static bool CleanValue(string value,out string clean)
    {
        clean=value.Trim();
        return !clean.StartsWith("约",StringComparison.Ordinal)
            && !clean.Contains('–') && !clean.Contains('~') && !clean.Contains('～')
            && !clean.Contains('（') && !clean.Contains('(');
    }

    private static bool Applicable(string label,string value)
    {
        if(label=="穿透"&&value=="关闭")return false;
        if(label is "穿透次数上限" or "蓄力时间" or "满伤蓄力")
        {
            int i=0;while(i<value.Length&&(char.IsDigit(value[i])||value[i]=='.'))i++;
            if(i>0&&double.TryParse(value.AsSpan(0,i),NumberStyles.Float,CultureInfo.InvariantCulture,out double v)&&v==0)return false;
        }
        return true;
    }

    private static bool ValidScalar(double? value) => value.HasValue && double.IsFinite(value.Value) && value.Value >= 0;
    private static bool HasExtraValue(WeaponCardExtra? extra)
        => extra != null && (ValidScalar(extra.Precision) || ValidScalar(extra.StaggerDps) || ValidScalar(extra.ReloadSeconds)
            || ValidScalar(extra.ReloadEfficiency) || (extra.Falloff != null && extra.Falloff.RetentionAt(0) != null));
    private static bool DuplicateScoredAxis(WeaponStatCardData data, string label)
    {
        if (label == "精准倍率" && ValidScalar(data.Extra?.Precision)) return true;
        if (label == "硬直 DPS" && ValidScalar(data.Extra?.StaggerDps)) return true;
        if (label == "换弹效率" && ValidScalar(data.Extra?.ReloadEfficiency)) return true;
        if ((label is "衰减开始" or "衰减结束") && data.Extra?.Falloff is WeaponFalloff falloff && falloff.RetentionAt(0) != null) return true;
        return false;
    }

    internal static IReadOnlyList<WeaponStatField> Filter(WeaponStatCardData data,bool ranked)
    {
        var result=new List<WeaponStatField>();
        foreach(var field in data.Fields)
        {
            if(!HasValue(field.Value)||!CleanValue(field.Value,out string value))continue;
            string label=CleanLabel(field.Label);
            int metric=CoreMetric(field.Group,label);
            // The rating block already prints admitted scalar metrics; never duplicate them.
            // Non-admitted or unranked known static values (including the 20% supply percentage) stay visible.
            if(ranked&&metric>=0&&ValidMetric(data,metric))continue;
            if(ranked&&DuplicateScoredAxis(data,label))continue;
            if(metric<0&&!ReferenceFields.Contains((field.Group,label)))continue;
            if(!Applicable(label,value))continue;
            result.Add(new(label,value){Group=field.Group});
        }
        return result;
    }

    // TheArchive displays 60f / (Burst ? Max(BurstDelay, ShotDelay) : ShotDelay).
    // Solely the raw game archetype reference, never effective cycle or DPS.
    internal static double? ReferenceBaseRate(bool verifiedSource, bool burst, float delay, float burstDelay)
    {
        if (!verifiedSource || !float.IsFinite(delay) || delay<0 ||
            (burst && (!float.IsFinite(burstDelay) || burstDelay<0))) return null;
        float denominator=burst?Math.Max(delay,burstDelay):delay;
        if (denominator<=0) return null;
        float value=60f/denominator;
        return float.IsFinite(value)?value:null;
    }

    // Both references use float division, truncate to integer, then add loaded clip.
    // Refill budget is independent and deliberately absent.
    internal static double? ReferenceMaxCarry(bool verifiedSource,double cap,float cost,int clip)
    {
        if(!verifiedSource||!double.IsFinite(cap)||cap<0||cap>int.MaxValue||
            cap!=Math.Truncate(cap)||!float.IsFinite(cost)||cost<=0||clip<0) return null;
        float reserve=(float)cap/cost;
        if(!float.IsFinite(reserve)||reserve<0||(double)reserve>int.MaxValue-clip) return null;
        return (int)reserve+clip;
    }

    internal static double? CombinedShotgunSpread(float pellet,float cone)
    {
        // The reference adds its two native float fields before formatting.
        float combined=pellet+cone;
        return WeaponStats.Nonnegative(pellet)&&WeaponStats.Nonnegative(cone)&&WeaponStats.Nonnegative(combined)
            ? combined : null;
    }

    // Reference A describes qualitative reach, not CameraDamageRayLength itself.
    internal static string? MeleeReach(double length)
        => !WeaponStats.Nonnegative(length)?null:length<1.76?"短距":length<2.5?"中距":"长距";

    internal static string Status(WeaponStatCardData data,bool ranked,bool hasFields)
    {
        if(hasFields||ranked&&(Enumerable.Range(0,5).Any(i=>ValidMetric(data,i))||HasExtraValue(data.Extra)))return string.Empty;
        bool conflict=data.Fields.Any(f=>f.Group=="来源" &&
            f.Label is "数据来源冲突" or "模式来源冲突" or "弹丸模型" or "装备数据");
        if(conflict||ranked&&data.ComparisonModel=="unverified")return "数据未确认 · 暂无参考属性";
        return "此类装备暂无参考属性";
    }
}
