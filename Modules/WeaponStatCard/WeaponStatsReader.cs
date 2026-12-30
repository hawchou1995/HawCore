using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;


using GameData;
using Gear;
using HawReplayUI;
using Localization;
using Player;

namespace HawCore.WeaponStatCard;

// Reads only active native datablocks. Never assembles equipment, asks for a prefab instance,
// spawns a tool, mutates loadout or evaluates a target-dependent damage callback.
internal static class WeaponStatsReader
{
    // Both verified ordinary and EWC timer models use damage/nominal steady firing-cycle seconds;
    // no target, no reload, no measured frame cadence. The effective interval must be comparable.
    private const string StaticModel = "active-static-nominal-refill-v1";
    private const string UnknownModel = "unverified";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static Type? _ewcManager;

    internal static WeaponStatCardData? Read(GearIDRange gear, int slot, string? rowName = null)
    {
        if (gear == null) return null;
        string name = "装备";
        string stable = "";
        string gameplay = "";
        string legacy = "";
        uint categoryId = 0, modeId = 0, archetypeId = 0;
        string? unratedReason = null;
        GearCategoryDataBlock? categoryBlock = null;
        ItemDataBlock? itemBlock = null;
        ArchetypeDataBlock? archetypeBlock = null;
        var fields = new List<WeaponStatField>();
        try
        {
            name = !string.IsNullOrWhiteSpace(gear.PublicGearName) ? gear.PublicGearName :
                !string.IsNullOrWhiteSpace(gear.PlayfabItemName) ? gear.PlayfabItemName : "装备";
            categoryId = gear.GetCompID(eGearComponent.Category);
            modeId = gear.GetCompID(eGearComponent.FireMode);
            var id = Identity(gear, slot, categoryId, modeId);
            stable = id.Stable; gameplay = id.Gameplay; legacy = id.Legacy;
            bool identityComparable = id.Comparable;
            if (string.IsNullOrEmpty(stable)) return null; // no reliable pin/sort key
            var category = GameDataBlockBase<GearCategoryDataBlock>.GetBlock(categoryId);
            if (category == null) return Missing();
            categoryBlock = category;
            uint componentBase=gear.GetCompID(eGearComponent.BaseItem);
            Add(fields,"类别 BaseItem",category.BaseItem.ToString(Invariant),"GearCategoryDataBlock.BaseItem","来源");
            Add(fields,"装备 BaseItem",componentBase==0?"N/A":componentBase.ToString(Invariant),"GearIDRange.BaseItem（非权威输入）","来源");
            if(componentBase!=0&&componentBase!=category.BaseItem)
            {
                var other=GameDataBlockBase<ItemDataBlock>.GetBlock(componentBase);
                Add(fields,"装备 BaseItem 类型",other==null?"N/A":PrefabKind(other),"GearIDRange对应的活动ItemDataBlock","来源");
            }
            var item = GameDataBlockBase<ItemDataBlock>.GetBlock(category.BaseItem);
            itemBlock = item;
            if(item!=null) Add(fields,"类别 BaseItem 类型",PrefabKind(item),"GearCategory对应的活动ItemDataBlock","来源");
            Add(fields,"装备 FireMode",modeId.ToString(Invariant),"GearIDRange.FireMode（原始选择）","来源");
            if (item == null || (int)item.inventorySlot != slot) return Missing();
            if (slot == (int)InventorySlot.GearMelee)
            {
                ReadMelee(category, fields);
                return Make(UnknownModel, new double?[WeaponStats.MetricCount]);
            }

            bool ranged = slot == (int)InventorySlot.GearStandard || slot == (int)InventorySlot.GearSpecial;
            bool sentry = slot == (int)InventorySlot.GearClass && IsPrefab(item,"SentryGunFirstPerson") &&
                modeId is >= 10 and <= 13;
            if (!ranged && !sentry)
            {
                ReadTool(gear, item, fields);
                return Make(UnknownModel, new double?[WeaponStats.MetricCount]);
            }

            eWeaponFireMode mode = (eWeaponFireMode)modeId;
            // Sentry-encoded firemodes for held weapons are mapped to corresponding conventional
            // modes, as both installed references distinguish class sentry from ranged gear.
            if (ranged)
                mode = mode switch {
                    eWeaponFireMode.SentryGunSemi => eWeaponFireMode.Semi,
                    eWeaponFireMode.SentryGunAuto => eWeaponFireMode.Auto,
                    eWeaponFireMode.SentryGunBurst => eWeaponFireMode.Burst,
                    eWeaponFireMode.SentryGunShotgunSemi => eWeaponFireMode.Semi,
                    _ => mode
                };
            var archetype = sentry ? SentryGunInstance_Firing_Bullets.GetArchetypeDataForFireMode(mode) :
                GameDataBlockBase<ArchetypeDataBlock>.GetBlock(GearBuilder.GetArchetypeID(category,mode));
            if (archetype == null) return Missing();
            archetypeBlock = archetype;
            archetypeId = archetype.persistentID;

            bool shotgun = sentry ? mode == eWeaponFireMode.SentryGunShotgunSemi :
                IsPrefab(item,"ShotgunWeaponFirstPerson");
            bool bullet = IsPrefab(item,"BulletWeaponFirstPerson");
            // A custom archetype/prefab disagreement must not silently guess projectile count.
            int pellets = shotgun && (!bullet || sentry) ? archetype.ShotgunBulletCount :
                (!shotgun && (bullet || sentry) && archetype.ShotgunBulletCount == 0 ? 1 : 0);
            var fire = archetype.FireMode;
            bool burst = fire is eWeaponFireMode.Burst or eWeaponFireMode.SentryGunBurst;
            bool knownTrigger = fire is eWeaponFireMode.Semi or eWeaponFireMode.Auto or eWeaponFireMode.Burst or eWeaponFireMode.SemiBurst
                or eWeaponFireMode.SentryGunSemi or eWeaponFireMode.SentryGunAuto or eWeaponFireMode.SentryGunBurst
                or eWeaponFireMode.SentryGunShotgunSemi;
            int group = burst ? archetype.BurstShotCount : knownTrigger ? 1 : 0;
            var ewc = ProbeEwc(archetype.persistentID, false);
            bool sourceAgreement=WeaponStats.SourceAgreement(category.BaseItem,(int)mode,(int)fire);
            if(!sourceAgreement) Add(fields,"模式来源冲突","N/A",$"原始选择 {modeId} / 映射 {mode} → 活动 Archetype.FireMode {fire} 未核实；只显示类别基准，不参与评级","来源");
            Add(fields,"映射 FireMode",mode.ToString(),"GearBuilder参数；非最终实例","来源");
            bool safeMetrics = ewc.Safe && identityComparable && sourceAgreement && pellets>0;
            if (pellets<=0) Add(fields,"弹丸模型","N/A","无法证明活动prefab与archetype的弹丸语义，禁止评级","来源");
            var player = GameDataBlockBase<PlayerDataBlock>.GetBlock(1u);
            double cap = double.NaN, refill = double.NaN;
            if (player != null)
            {
                if (slot==(int)InventorySlot.GearStandard) { cap=player.AmmoStandardMaxCap; refill=player.AmmoStandardResourcePackMaxCap; }
                if (slot==(int)InventorySlot.GearSpecial) { cap=player.AmmoSpecialMaxCap; refill=player.AmmoSpecialResourcePackMaxCap; }
                if (slot==(int)InventorySlot.GearClass) { cap=player.AmmoClassMaxCap; refill=player.AmmoClassResourcePackMaxCap; }
            }
            double cost=WeaponStats.EffectiveAmmoCost(archetype.CostOfBullet,sentry,shotgun,pellets,item.ClassAmmoCostFactor)??double.NaN;
            // EWC installation alone does not activate the actual gun: a matching definition
            // and audited static source are required for its 512 cap and replacement model.
            var timing=WeaponStats.ResolveTiming(archetype.ShotDelay,ewc.Present,ewc.HasCustomData,
                ewc.ProvenTimerModel,burst,archetype.SpecialChargetupTime,archetype.SpecialCooldownTime);
            double timerScale=timing.TimerScale;
            double burstDelay=WeaponStats.Nonnegative(archetype.BurstDelay)?archetype.BurstDelay*timerScale:archetype.BurstDelay;
            double cooldownDelay=WeaponStats.Nonnegative(archetype.SpecialCooldownTime)?archetype.SpecialCooldownTime*timerScale:archetype.SpecialCooldownTime;
            bool semiBurst=fire==eWeaponFireMode.SemiBurst;
            Add(fields,"计时模型",ewc.ProvenTimerModel?"EWC 4.15.9 静态定义":ewc.HasCustomData?"EWC 未核实":burst?"原生连发未核实":"原生普通静态模型",
                "有活动定义且源版确定才使用EWC计时；最终实装射速仍受帧率/状态影响","来源");
            // Generic steady timing: S=ShotDelay, B=BurstDelay, K=Cooldown, C=Charge,
            // G=K>0?K:max(S,B). Native and proven-safe EWC Semi use max(S,G+C); Burst uses
            // (n-1)*S+max(S,G+C); Auto continuous hold uses S alone (startup charge and
            // post-release K/B are not per-shot). Native SemiBurst (never active EWC): K=0 uses
            // max(S,B)+C per shot; K>0 uses d=max(S,C), tail=max(S,K+C), timeout/n averaging.
            // EWC clamps interval to [1/512,1000] and scales B/K by its clamp ratio; clamped or
            // unverified forms stay fail-closed without fabricated DPS/RPM.
            bool timingUsable=(timing.Known||archetype.ShotDelay==0)&&timing.Delay==archetype.ShotDelay;
            // SemiBurst timeout is irrelevant to Semi/Burst timing; SemiBurst validates its own
            // timeout inside Evaluate, so it must not gate the Semi/Burst admission here.
            bool nonNegTiming=WeaponStats.Nonnegative(archetype.ShotDelay)&&WeaponStats.Nonnegative(archetype.BurstDelay)
                &&WeaponStats.Nonnegative(archetype.SpecialCooldownTime)&&WeaponStats.Nonnegative(archetype.SpecialChargetupTime);
            bool positiveTrigger=archetype.ShotDelay>0||burstDelay>0||cooldownDelay>0;
            bool burstGroupValid=!burst||(group>=1&&(group==1||archetype.ShotDelay>0));
            bool semiBurstValid=!semiBurst||(!ewc.HasCustomData&&archetype.BurstShotCount>=0);
            bool afterGateTiming=ewc.Safe&&timingUsable&&nonNegTiming&&positiveTrigger&&burstGroupValid&&semiBurstValid
                &&!sentry&&(fire is eWeaponFireMode.Semi or eWeaponFireMode.Burst or eWeaponFireMode.SemiBurst);
            bool autoHoldTiming=ewc.Safe&&!sentry&&fire==eWeaponFireMode.Auto
                &&timing.Known&&timing.Delay==archetype.ShotDelay&&WeaponStats.Positive(archetype.ShotDelay)
                &&nonNegTiming;
            WeaponChargeMode chargeMode=afterGateTiming?(semiBurst?WeaponChargeMode.SemiBurst:WeaponChargeMode.AfterGate)
                :autoHoldTiming?WeaponChargeMode.FirstHoldSteady
                :semiBurst?WeaponChargeMode.Unknown
                :archetype.SpecialChargetupTime==0?WeaponChargeMode.None
                :WeaponChargeMode.Unknown;
            // A sentry has no clip: only evaluate one hypothetical cycle for displayed base rate/trigger, never rank or show clip damage.
            int modelMagazine=sentry ? group : archetype.DefaultClipSize;
            var input = new WeaponMetricInput(archetype.Damage,pellets,modelMagazine,group,
                timing.Delay,burstDelay,cooldownDelay,archetype.SpecialChargetupTime,chargeMode,
                group==1 ? WeaponTailMode.Partial : WeaponTailMode.Unknown,
                archetype.PrecisionDamageMulti,cost,cap,refill,
                safeMetrics && ranged, safeMetrics && (timing.Known || afterGateTiming || autoHoldTiming),
                safeMetrics && ranged && knownTrigger, safeMetrics && ranged, timing.CooldownMode,
                semiBurst ? archetype.BurstShotCount : 0, semiBurst ? archetype.SpecialSemiBurstCountTimeout : 0);
            var r = WeaponStats.Evaluate(input);
            WeaponCardExtra? extra=null;
            if(ranged&&safeMetrics)
            {
                var falloff=WeaponStats.Falloff(archetype.DamageFalloff.x,archetype.DamageFalloff.y,BulletWeapon.s_falloffMin);
                extra=WeaponStats.Extra(r,archetype.PrecisionDamageMulti,archetype.StaggerDamageMulti,
                    archetype.DefaultReloadTime,falloff,!ewc.ReloadUncertain);
            }
            unratedReason = r.Metrics.All(m => m.HasValue) ? null
                : !identityComparable ? "Identity"
                : !sourceAgreement ? "Source"
                : pellets <= 0 ? "Pellets"
                : !ewc.Safe ? "EwcUnsafe"
                : archetype.SpecialCooldownTime > 0 ? "Cooldown"
                : chargeMode == WeaponChargeMode.Unknown && archetype.SpecialChargetupTime > 0 ? "Charge"
                : "Timing";
            Add(fields,"射击模式", fire.ToString(),"Archetype.FireMode","射击与伤害");
            Num(fields,"单弹丸伤害",archetype.Damage,"伤害","Archetype.Damage；"+(pellets>0?"静态/近距离/不含动态修饰":"原始字段，实际弹丸模型未核实"),"射击与伤害");
            Num(fields,"弹丸数",shotgun && pellets>0 ? pellets : null,"枚","实际 prefab 类型 × ShotgunBulletCount；未知不猜","射击与伤害");
            Num(fields,"单次扳机总伤",r.TriggerNominal,"伤害",r.Metrics[4].HasValue ? "全命中；完整扳机" : "基准；组行为/动态未核实","射击与伤害");
            if (r.Metrics[0].HasValue)
                Num(fields,"普通 DPS",r.Metrics[0],"伤害/s","静态无换弹模型；确定单值，不确定不显示","射击与伤害");
            if (r.Metrics[1].HasValue)
                Num(fields,"标准弱点 DPS",r.Metrics[1],"伤害/s","统一倍率基准，不包含敌人；静态模型，确定单值","射击与伤害");
            Num(fields,"精准倍率",archetype.PrecisionDamageMulti,"×","Archetype.PrecisionDamageMulti","射击与伤害");
            Num(fields,"硬直倍率",archetype.StaggerDamageMulti,"×","Archetype.StaggerDamageMulti","射击与伤害");
            if (r.NominalRpm.HasValue)
                Num(fields,"标准射速",r.NominalRpm,"RPM","同普通DPS静态周期模型；未知计时不推断","射击与伤害");
            else
                Num(fields,"基础射速（非实际）",WeaponCardPresentation.ReferenceBaseRate(sourceAgreement,fire==eWeaponFireMode.Burst,archetype.ShotDelay,archetype.BurstDelay),"RPM","TheArchive static base rate; excludes charge/cooldown/live cadence; unranked","射击与伤害");
            Num(fields,"连发组",(burst||fire==eWeaponFireMode.SemiBurst) && archetype.BurstShotCount>0 ? archetype.BurstShotCount : null,"发","Archetype.BurstShotCount；SemiBurst 组内累计发数","射击与伤害");
            Num(fields,"射击间隔",archetype.ShotDelay,"s","Archetype.ShotDelay","射击与伤害");
            Num(fields,"连发间隔",archetype.BurstDelay,"s","Archetype.BurstDelay","射击与伤害");
            if (archetype.SpecialChargetupTime > 0)
                Num(fields,"蓄力时间",archetype.SpecialChargetupTime,"s","Archetype.SpecialChargetupTime；首发或每轮规则未知时不评分","射击与伤害");
            Num(fields,"特殊冷却",archetype.SpecialCooldownTime,"s","Archetype.SpecialCooldownTime","射击与伤害");
            if (fire==eWeaponFireMode.SemiBurst)
                Num(fields,"SemiBurst 超时",archetype.SpecialSemiBurstCountTimeout,"s","原始计时字段，不推断触发组","射击与伤害");

            Num(fields,"弹匣容量",sentry ? null : archetype.DefaultClipSize,"发","Archetype.DefaultClipSize","弹药与补给");
            if (sentry)
            {
                Num(fields,"炮塔弹药预算",cap,"资源","PlayerDataBlock.AmmoClassMaxCap","弹药与补给");
                Num(fields,"炮塔总弹",WeaponStats.Positive(cost)&&WeaponStats.Nonnegative(cap)?Math.Floor(cap/cost):null,"发",
                    "ClassAmmoCostFactor × CostOfBullet × shotgun pellets；参考口径，未装备实测","弹药与补给");
            }
            else
            {
                Num(fields,"弹匣总伤",r.Metrics[2],"伤害","100% 满弹全携带非弱点总伤；弹丸只计一次，不计换弹","弹药与补给");
                Num(fields,"最大携弹",r.MaxCarry??WeaponCardPresentation.ReferenceMaxCarry(sourceAgreement && ranged,cap,archetype.CostOfBullet,archetype.DefaultClipSize),"发","备用预算/消耗 + 弹匣；参考口径","弹药与补给");
                Num(fields,"20% 补给（名义）",r.NominalRefill,"发","ResourcePackMaxCap×20% / CostOfBullet，未取整/封顶","弹药与补给");
                Num(fields,"20% 补给效率",r.NominalRefillPercent,"%","名义补给/最大携弹；实收受缺弹及动态平衡影响","弹药与补给");
            }
            Num(fields,"弹药消耗",cost,"资源/发","CostOfBullet；手持霰弹每次发射不乘弹丸数","弹药与补给");
            Num(fields,"备用池上限",cap,"资源","PlayerDataBlock.Ammo*MaxCap","弹药与补给");
            Num(fields,"补给基准池",refill,"资源","PlayerDataBlock.Ammo*ResourcePackMaxCap","弹药与补给");
            Num(fields,"换弹时间",sentry?null:archetype.DefaultReloadTime,"s","Archetype.DefaultReloadTime；不计DPS","弹药与补给");

            Num(fields,"衰减开始",archetype.DamageFalloff.x,"m","Archetype.DamageFalloff.x","操控");
            Num(fields,"衰减结束",archetype.DamageFalloff.y,"m","Archetype.DamageFalloff.y","操控");
            Add(fields,"穿透",archetype.PiercingBullets?"启用":"关闭","Archetype.PiercingBullets","操控");
            if (archetype.PiercingBullets)
                Num(fields,"穿透次数上限",archetype.PiercingDamageCountLimit,"次","Archetype.PiercingDamageCountLimit；非实际贯穿命中数","操控");
            Num(fields,"腰射散布",!shotgun ? archetype.HipFireSpread : null,"游戏单位","Archetype.HipFireSpread；原字段，不伪造角度","操控");
            Num(fields,"瞄准散布",!shotgun ? archetype.AimSpread : null,"游戏单位","Archetype.AimSpread；原字段，不伪造角度","操控");
            Num(fields,"霰弹弹丸散布",shotgun ? archetype.ShotgunBulletSpread : null,"游戏单位","Archetype.ShotgunBulletSpread","操控");
            Num(fields,"霰弹综合散布",shotgun ? WeaponCardPresentation.CombinedShotgunSpread(archetype.ShotgunBulletSpread,archetype.ShotgunConeSize) : null,"游戏单位","参考 A 的弹丸散布与锥形范围之和","操控");
            Num(fields,"霰弹锥形范围",shotgun ? archetype.ShotgunConeSize : null,"游戏单位","Archetype.ShotgunConeSize；不与角度混用","操控");
            Add(fields,"移动/蹲伏散布","N/A","未核实活动实例态修饰；不生成武器测量","操控");
            Num(fields,"切出时间",archetype.EquipTransitionTime,"s","Archetype.EquipTransitionTime；原值","操控");
            Num(fields,"瞄准过渡",archetype.AimTransitionTime,"s","Archetype.AimTransitionTime；原值","操控");
            ReadRecoil(archetype,fields);
            if (sentry) ReadSentry(archetype,fields);

            Add(fields,"动态修饰",ewc.Label,"EWC活动定义只读；未知/动态不冒充确认数值","来源");
            Add(fields,"数据来源","当前档位",$"Archetype #{archetype.persistentID} / Item #{category.BaseItem}","来源");
            // The exact comparison contract is common static baseline + continuous nominal
            // resource ratio. Any unknown metric remains null; UI may show theory separately.
            if (!identityComparable) Add(fields,"评级身份","N/A","无法证明皮肤/配件玩法等价，保留独立置顶，排除综合评级","来源");
            Add(fields,"评级口径",ranged&&safeMetrics?"静态名义比较（非实测）":"未核验，不参与评级",
                "主/副各自同单位：稳态周期普通/弱点DPS、满弹全携带非弱点总伤、20%补给效率、单次扳机总伤；无换弹；已知EWC正常计时同口径，帧率/动态/不确定机制不冒充实测","来源");
            return Make(ranged && safeMetrics ? StaticModel : UnknownModel,r.Metrics,extra:extra);
        }
        catch
        {
            if (string.IsNullOrEmpty(stable)) return null;
            return Missing();
        }

        WeaponStatCardData Make(string model,double?[] values,string? reason = null,WeaponCardExtra? extra = null) =>
            new(slot,stable,gameplay,name,model,values,fields,legacy,ResolveName(categoryBlock,archetypeBlock,itemBlock,modeId,slot,name,rowName))
            { ArchetypeId = archetypeId, UnratedReason = reason ?? unratedReason, Extra = extra };
        WeaponStatCardData Missing()
        {
            Add(fields,"装备数据","N/A","当前档位未能核实；不会装配装备或生成实例","来源");
            return Make(UnknownModel,new double?[WeaponStats.MetricCount],"Missing");
        }
    }

    // 按优先级短路：真实行副标题/GearArchetypeName 有效即返回，不再查表；其余复用 Read 已取的块。
    // 已证原生语义（CM_InventorySlotItem.LoadData）：行副标题/GearArchetypeName 来自活动
    // ArchetypeDataBlock（无则类别）PublicName 的本地化文本，GearPublicName 来自 GearIDRange.PublicGearName。
    // 只有主/副与炮塔套用枪械原型名；近战/工具只用类别与 PublicName，不触碰已装备背包对象或实例化装备。
    private static string? ResolveName(GearCategoryDataBlock? category,ArchetypeDataBlock? archetype,ItemDataBlock? item,
        uint modeId,int slot,string model,string? rowName)
    {
        try
        {
            string? name=WeaponStats.DistinctName(rowName,model);
            if(name!=null) return name;
            bool ranged=slot==(int)InventorySlot.GearStandard||slot==(int)InventorySlot.GearSpecial;
            bool sentry=slot==(int)InventorySlot.GearClass&&modeId is >= 10 and <= 13;
            if((ranged||sentry)&&archetype!=null)
            {
                name=WeaponStats.DistinctName(Localized(archetype.PublicName),model);
                if(name!=null) return name;
            }
            if(category==null) return null;
            name=WeaponStats.DistinctName(Localized(category.PublicName),model);
            if(name!=null) return name;
            if(item==null) return null;
            name=WeaponStats.DistinctName(Localized(item.LocalizedName),model);
            return name??WeaponStats.DistinctName(item.publicName,model);
        }
        catch { return null; }
    }
    // 复用 HawCore 共享 LocalizedText 读取：Id -> 游戏当前语言文本，无 Id 用原文；取值失败不外泄。
    private static string? Localized(LocalizedText? value)
    {
        try
        {
            if(value==null) return null;
            string text=GameText.Read(value);
            if(string.IsNullOrWhiteSpace(text)) text=value.UntranslatedText;
            return string.IsNullOrWhiteSpace(text)?null:text;
        }
        catch { return null; }
    }
    private static WeaponIdentity Identity(GearIDRange gear,int slot,uint category,uint mode)
    {
        var components=new List<uint>(54);
        bool complete=true;
        for(int x=1;x<=54;x++)
        {
            try { components.Add(gear.GetCompID((eGearComponent)x)); }
            catch { complete=false;break; }
        }
        return WeaponStats.BuildIdentity(slot,category,mode,components,complete,gear.PlayfabItemId,gear.PlayfabItemInstanceId);
    }
    private static string PrefabKind(ItemDataBlock item) =>
        IsPrefab(item,"ShotgunWeaponFirstPerson")?"ShotgunWeaponFirstPerson":
        IsPrefab(item,"BulletWeaponFirstPerson")?"BulletWeaponFirstPerson":
        IsPrefab(item,"SentryGunFirstPerson")?"SentryGunFirstPerson":(item.publicName??"N/A");
    private static bool IsPrefab(ItemDataBlock item,string suffix)
    {
        if (item.FirstPersonPrefabs != null)
            foreach (string path in item.FirstPersonPrefabs)
                if (path != null && path.EndsWith("/"+suffix+".prefab",StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
    private static double? Multiply(double? a,double b) =>
        a.HasValue && WeaponStats.Nonnegative(b) && WeaponStats.Nonnegative(a.Value*b) ? a.Value*b : null;
    private static string Value(double? x) => x.HasValue && double.IsFinite(x.Value) ? x.Value.ToString("0.##",Invariant) : "N/A";
    private static void Add(List<WeaponStatField> f,string label,string value,string detail,string group) =>
        f.Add(new(label,value,detail){Group=group});
    private static void Num(List<WeaponStatField> f,string label,double? x,string unit,string detail,string group)
    {
        string v=Value(x);
        Add(f,label,v=="N/A" || unit==""?v:v+" "+unit,detail,group);
    }
    private static void Range(List<WeaponStatField> f,string label,double? a,double? b,string unit,string detail,string group)
    {
        string x=Value(a),y=Value(b);
        string v=x=="N/A" || y=="N/A"?"N/A":Math.Abs(a!.Value-b!.Value)<1e-8?x:x+"–"+y;
        Add(f,label,v=="N/A"?v:v+" "+unit,detail,group);
    }
    private static string Bool(bool x)=>x?"是":"否";

    private static void ReadMelee(GearCategoryDataBlock category,List<WeaponStatField> f)
    {
        var m=GameDataBlockBase<MeleeArchetypeDataBlock>.GetBlock(GearBuilder.GetMeleeArchetypeID(category));
        if(m==null) { Add(f,"近战数据","N/A","未找到活动 MeleeArchetypeDataBlock","近战");return; }
        Num(f,"轻击伤害",m.LightAttackDamage,"伤害","MeleeArchetype.LightAttackDamage","近战");
        Num(f,"蓄力伤害",m.ChargedAttackDamage,"伤害","MeleeArchetype.ChargedAttackDamage","近战");
        Num(f,"轻击硬直倍率",m.LightStaggerMulti,"×","LightStaggerMulti","近战");
        Num(f,"蓄力硬直倍率",m.ChargedStaggerMulti,"×","ChargedStaggerMulti","近战");
        Num(f,"轻击精准倍率",m.LightPrecisionMulti,"×","LightPrecisionMulti","近战");
        Num(f,"蓄力精准倍率",m.ChargedPrecisionMulti,"×","ChargedPrecisionMulti","近战");
        Num(f,"轻击休眠倍率",m.LightSleeperMulti,"×","原始通用倍率；不展示任何敌人位置/部位","近战");
        Num(f,"蓄力休眠倍率",m.ChargedSleeperMulti,"×","原始通用倍率","近战");
        Num(f,"轻击背击倍率",m.LightBackstabberMulti,"×","原始游戏属性；无具体敌人部位信息","近战");
        Num(f,"蓄力背击倍率",m.ChargedBackstabberMulti,"×","原始游戏属性","近战");
        Num(f,"轻击环境倍率",m.LightEnvironmentMulti,"×","LightEnvironmentMulti","近战");
        Num(f,"蓄力环境倍率",m.ChargedEnvironmentMulti,"×","ChargedEnvironmentMulti","近战");
        Add(f,"近战距离",WeaponCardPresentation.MeleeReach(m.CameraDamageRayLength)??"N/A","参考 A 的距离分级","近战");
        Num(f,"攻击距离",m.CameraDamageRayLength,"m","CameraDamageRayLength","近战");
        Num(f,"攻击球半径",m.AttackSphereRadius,"m","AttackSphereRadius","近战");
        Num(f,"推击球半径",m.PushDamageSphereRadius,"m","PushDamageSphereRadius","近战");
        Add(f,"多目标命中",Bool(m.CanHitMultipleEnemies),"CanHitMultipleEnemies","近战");
        Add(f,"蓄力时可跑",Bool(m.AllowRunningWhenCharging),"AllowRunningWhenCharging","近战");
        Num(f,"蓄力跑速倍率",m.PlayerRunSpeedMultiWhileCharging,"×","PlayerRunSpeedMultiWhileCharging","近战");
        var animation=GameDataBlockBase<MeleeAnimationSetDataBlock>.GetBlock(GearBuilder.GetMeleeAnimationSetID(m));
        Num(f,"满伤蓄力",animation==null?null:animation.MaxDamageChargeTime,"s","MeleeAnimationSet.MaxDamageChargeTime","近战");
        Num(f,"进入蓄力",animation==null?null:animation.HoldToChargeTime,"s","MeleeAnimationSet.HoldToChargeTime","近战");
        Num(f,"自动攻击时间",animation==null?null:animation.AutoAttackTime,"s","MeleeAnimationSet.AutoAttackTime","近战");
        Add(f,"动态修饰",ProbeEwc(m.persistentID,true).Label,"EWC活动定义只读；基础属性非实战保证","来源");
        Add(f,"数据来源","当前档位",$"MeleeArchetype #{m.persistentID}","来源");
    }

    private static void ReadTool(GearIDRange gear,ItemDataBlock item,List<WeaponStatField> f)
    {
        Add(f,"工具种类",item.publicName ?? "工具","ItemDataBlock.publicName","工具");
        Num(f,"单位消耗因子",item.ClassAmmoCostFactor,"资源","ItemDataBlock.ClassAmmoCostFactor；非枪械实际单位消耗","工具");
        Add(f,"禁止工具补给",Bool(item.BlockToolAmmoRefill),"ItemDataBlock.BlockToolAmmoRefill","工具");
        Num(f,"消耗品上限",item.ConsumableAmmoMax,"原始值","ItemDataBlock.ConsumableAmmoMax（非所有工具适用）","工具");
        var player=GameDataBlockBase<PlayerDataBlock>.GetBlock(1u);
        Num(f,"工具池上限",player==null?null:player.AmmoClassMaxCap,"资源","PlayerDataBlock.AmmoClassMaxCap","工具");
        Num(f,"工具补给基准池",player==null?null:player.AmmoClassResourcePackMaxCap,"资源","PlayerDataBlock.AmmoClassResourcePackMaxCap","工具");
        Add(f,"投送类型",((eGearToolPartDeliveryType)gear.GetCompID(eGearComponent.ToolDeliveryType)).ToString(),"GearIDRange.ToolDeliveryType","工具");
        Add(f,"载荷类型",((eGearToolPartPayloadType)gear.GetCompID(eGearComponent.ToolPayloadType)).ToString(),"GearIDRange.ToolPayloadType","工具");
        Add(f,"瞄准类型",((eGearToolPartTargetingType)gear.GetCompID(eGearComponent.ToolTargetingType)).ToString(),"GearIDRange.ToolTargetingType","工具");
        Add(f,"专属实际用量/范围","N/A","扫描/泡沫/地雷等实装字段位于实例 prefab；不会生成装备来读取","工具");
        Add(f,"枪械五维","N/A","工具不套用枪械公式","来源");
    }

    private static void ReadSentry(ArchetypeDataBlock a,List<WeaponStatField> f)
    {
        Num(f,"启动延时",a.Sentry_StartFireDelay,"s","Archetype.Sentry_StartFireDelay","炮塔");
        Num(f,"旋转速度",a.Sentry_RotationSpeed,"原始值","Sentry_RotationSpeed；不推断角速度单位","炮塔");
        Num(f,"探测范围",a.Sentry_DetectionMaxRange,"m","Sentry_DetectionMaxRange","炮塔");
        Num(f,"探测角度",a.Sentry_DetectionMaxAngle,"原始值","Sentry_DetectionMaxAngle；原字段","炮塔");
        Num(f,"长距阈值",a.Sentry_LongRangeThreshold,"m","Sentry_LongRangeThreshold","炮塔");
        Num(f,"短距阈值",a.Sentry_ShortRangeThreshold,"m","Sentry_ShortRangeThreshold","炮塔");
        Add(f,"仅标记目标",Bool(a.Sentry_FireTagOnly),"Sentry_FireTagOnly","炮塔");
        Add(f,"优先标记",Bool(a.Sentry_PrioTag),"Sentry_PrioTag","炮塔");
        Num(f,"标记伤害倍率",a.Sentry_DamageTagMulti,"×","Sentry_DamageTagMulti","炮塔");
        Num(f,"标记硬直倍率",a.Sentry_StaggerDamageTagMulti,"×","Sentry_StaggerDamageTagMulti","炮塔");
        Num(f,"标记弹药倍率",a.Sentry_CostOfBulletTagMulti,"×","Sentry_CostOfBulletTagMulti","炮塔");
        Num(f,"标记射击间隔倍率",a.Sentry_ShotDelayTagMulti,"×","Sentry_ShotDelayTagMulti","炮塔");
        Num(f,"标记旋转倍率",a.Sentry_RotationSpeedTagMulti,"×","Sentry_RotationSpeedTagMulti","炮塔");
        Num(f,"标记启动倍率",a.Sentry_StartFireDelayTagMulti,"×","Sentry_StartFireDelayTagMulti","炮塔");
    }

    private static void ReadRecoil(ArchetypeDataBlock a,List<WeaponStatField> f)
    {
        try
        {
            var r=GameDataBlockBase<RecoilDataBlock>.GetBlock(a.RecoilDataID);
            if(r==null){Add(f,"后坐力数据","N/A","RecoilDataID对应活动数据未找到","后坐力");return;}
            Range(f,"后坐力强度",r.power.Min,r.power.Max,"原始值","RecoilData.power Min/Max","后坐力");
            Range(f,"水平后坐力",r.horizontalScale.Min,r.horizontalScale.Max,"原始值","RecoilData.horizontalScale Min/Max","后坐力");
            Range(f,"垂直后坐力",r.verticalScale.Min,r.verticalScale.Max,"原始值","RecoilData.verticalScale Min/Max","后坐力");
            Num(f,"后坐力回弹",r.spring,"原始值","RecoilData.spring","后坐力");
            Num(f,"后坐力阻尼",r.dampening,"原始值","RecoilData.dampening","后坐力");
            Num(f,"连续方向相似度",r.directionalSimilarity,"原始值","RecoilData.directionalSimilarity","后坐力");
            Num(f,"瞄准后坐力权重",r.recoilAimingWeight,"原始值","RecoilData.recoilAimingWeight","后坐力");
            Num(f,"腰射准星默认",r.hipFireCrosshairSizeDefault,"原始值","RecoilData.hipFireCrosshairSizeDefault；准星不等于真实散布","后坐力");
            Num(f,"腰射准星最大",r.hipFireCrosshairSizeMax,"原始值","RecoilData.hipFireCrosshairSizeMax","后坐力");
            Num(f,"腰射准星后坐增量",r.hipFireCrosshairRecoilPop,"原始值","RecoilData.hipFireCrosshairRecoilPop","后坐力");
            Add(f,"位置冲量",Vec(r.recoilPosImpulse.x,r.recoilPosImpulse.y,r.recoilPosImpulse.z),"RecoilData.recoilPosImpulse xyz；原始值","后坐力");
            Add(f,"旋转冲量",Vec(r.recoilRotImpulse.x,r.recoilRotImpulse.y,r.recoilRotImpulse.z),"RecoilData.recoilRotImpulse xyz；原始值","后坐力");
            Add(f,"位置偏移",Vec(r.recoilPosShift.x,r.recoilPosShift.y,r.recoilPosShift.z),"RecoilData.recoilPosShift xyz；原始值","后坐力");
            Num(f,"位置刚度",r.recoilPosStiffness,"原始值","RecoilData.recoilPosStiffness","后坐力");
            Num(f,"位置阻尼",r.recoilPosDamping,"原始值","RecoilData.recoilPosDamping","后坐力");
            Num(f,"旋转刚度",r.recoilRotStiffness,"原始值","RecoilData.recoilRotStiffness","后坐力");
            Num(f,"旋转阻尼",r.recoilRotDamping,"原始值","RecoilData.recoilRotDamping","后坐力");
            Num(f,"相机位置权重",r.recoilCameraPosWeight,"原始值","RecoilData.recoilCameraPosWeight","后坐力");
            Num(f,"相机旋转权重",r.recoilCameraRotWeight,"原始值","RecoilData.recoilCameraRotWeight","后坐力");
            Add(f,"姿态实战后坐力","N/A","蹲伏/奔跑/动态配件与 EWC 实际合成未核实","后坐力");
        }
        catch {Add(f,"后坐力数据","N/A","读取失败；不伪造数值","后坐力");}
    }
    private static string Vec(double x,double y,double z) =>
        double.IsFinite(x)&&double.IsFinite(y)&&double.IsFinite(z)?$"{x.ToString("0.##",Invariant)} / {y.ToString("0.##",Invariant)} / {z.ToString("0.##",Invariant)}":"N/A";

    private readonly record struct EwcInfo(bool Present,bool HasCustomData,bool ProvenTimerModel,bool Safe,string Label,bool NeutralOnly = false,bool ReloadUncertain = false);

    // EWC ReloadMod stacks only through its trigger. Triggerless/non-Init triggers leave the
    // untriggered baseline at DefaultReloadTime (TOA #80 Kill), while Init is permanently active
    // and changes a WSC8 dimension without a proven value, so reload stays unknown.
    private static bool EwcInitActive(object p)
    {
        var trigger=p.GetType().GetProperty("Trigger")?.GetValue(p);
        if(trigger==null) return false;
        var activate=trigger.GetType().GetProperty("Activate")?.GetValue(trigger);
        var triggers=activate?.GetType().GetProperty("Triggers")?.GetValue(activate) as IEnumerable;
        if(triggers==null) return true;
        foreach(var item in triggers)
            if(item?.GetType().GetProperty("Name")?.GetValue(item)?.ToString()=="Init") return true;
        return false;
    }

    // Semantic classes of the installed EWC 4.15.9 property types (verified from the decompiled
    // assembly; WeaponPropertyConverter resolves legacy "DamageMod"/"DamageModPerTarget" names to
    // ShotMod/ShotModPerTarget, so classification is by runtime type, never by JSON name).
    // Neutral: innate traits or conditional modifiers that never change the archetype's
    // first-target static damage, pellets, cadence, clip or ammo cost.
    private static readonly HashSet<string> EwcNeutral = new(StringComparer.Ordinal)
    {
        "EWC.CustomWeapon.Properties.Traits.PierceMulti",       // only pierced targets after the first
        "EWC.CustomWeapon.Properties.Traits.ThickBullet",       // bullet hitbox size only
        "EWC.CustomWeapon.Properties.Traits.TumorMulti",        // tumor weakspot only
        "EWC.CustomWeapon.Properties.Traits.BackstabMulti",     // backstab only
        "EWC.CustomWeapon.Properties.Traits.ArmorPierce",       // armor damage only
        "EWC.CustomWeapon.Properties.Traits.Silence",           // stealth noise only
        "EWC.CustomWeapon.Properties.Traits.WallPierce",        // wall penetration only
        "EWC.CustomWeapon.Properties.Traits.HitmarkerCooldown", // hitmarker UI only
        "EWC.CustomWeapon.Properties.Traits.EMPImmunity",       // EMP immunity only
        "EWC.CustomWeapon.Properties.Effects.RecoilMod",        // recoil only
        "EWC.CustomWeapon.Properties.Effects.ReloadMod",        // reload time only (not in the native five axes; WSC8 reload checks Init activation)
        "EWC.CustomWeapon.Properties.Effects.SpreadMod"         // spread only
    };
    // Conditional shot-stat modifiers: the baseline keeps the archetype's first-target value;
    // a permanent Init activation would alter that value and is refused.
    private static readonly HashSet<string> EwcConditional = new(StringComparer.Ordinal)
    {
        "EWC.CustomWeapon.Properties.Effects.ShotMod",
        "EWC.CustomWeapon.Properties.Effects.ShotModPerTarget",
        "EWC.CustomWeapon.Properties.Effects.ShotModDebuff"
    };
    // Hit-triggered independent DOT: DOTController only adds separate ticking damage to the
    // hit target (DamageOverTime.cs:145-233) and never edits the active archetype's first-target
    // damage, pellets, cadence, clip or ammo cost. Only EWC's verified hit triggers are admitted.
    private static readonly HashSet<string> EwcPostHit = new(StringComparer.Ordinal)
    {
        "EWC.CustomWeapon.Properties.Effects.DamageOverTime"
    };
    private static readonly HashSet<string> EwcHitTriggers = new(StringComparer.Ordinal)
    {
        "PushHit","PreHit","Hit","Charge","Damage","Backstab","Stagger","PerTarget"
    };
    private static bool EwcPostHitBaseline(object p,out string detail)
    {
        var t=p.GetType();
        detail=t.Name+"（未纳入静态基准）";
        var coordinator=t.GetProperty("Trigger")?.GetValue(p);
        if(coordinator?.GetType().FullName!="EWC.CustomWeapon.Properties.Shared.Triggers.TriggerCoordinator") return false;
        var ct=coordinator.GetType();
        if(ct.GetProperty("Reset")?.GetValue(coordinator)!=null) return false;
        var activate=ct.GetProperty("Activate")?.GetValue(coordinator);
        if(activate==null || EwcSingleTrigger(activate,out _) is not string name || !EwcHitTriggers.Contains(name)) return false;
        detail="DamageOverTime 命中后独立 DOT（"+name+"，不计基础五维/不冒充常驻）";
        return true;
    }
    // Deferred / aim-switched mechanisms whose untriggered state equals the active archetype.
    private static readonly HashSet<string> EwcDeferred = new(StringComparer.Ordinal)
    {
        "EWC.CustomWeapon.Properties.Effects.FireShot",
        "EWC.CustomWeapon.Properties.Effects.DataSwap"
    };
    private static string? EwcSingleTrigger(object holder,out float threshold)
    {
        threshold=0f;
        if(holder.GetType().GetProperty("Triggers")?.GetValue(holder) is not IEnumerable triggers) return null;
        string? name=null; int count=0;
        foreach(var item in triggers)
        {
            if(item?.GetType().GetProperty("Name")?.GetValue(item)?.ToString() is not string n || n=="Init") return null;
            name=n;
            if(++count>1) return null;
        }
        if(count!=1 || holder.GetType().GetProperty("Threshold")?.GetValue(holder) is not float th || !float.IsFinite(th)) return null;
        threshold=th;
        return name;
    }
    private static double? EwcNumber(object p,string name) =>
        p.GetType().GetProperty(name)?.GetValue(p) switch
        {
            uint u => u,
            int i => i,
            float f when float.IsFinite(f) => f,
            _ => null
        };
    // Proves from the runtime EWC members that no effect is active before its trigger fires
    // (FireShot) or before Aim and after AimEnd (DataSwap); never matches by ID or value table.
    private static bool EwcDeferredBaseline(object p,out string detail)
    {
        var t=p.GetType();
        detail=t.Name+"（未纳入静态基准）";
        var coordinator=t.GetProperty("Trigger")?.GetValue(p);
        if(coordinator?.GetType().FullName!="EWC.CustomWeapon.Properties.Shared.Triggers.TriggerCoordinator") return false;
        var ct=coordinator.GetType();
        var activate=ct.GetProperty("Activate")?.GetValue(coordinator);
        var reset=ct.GetProperty("Reset")?.GetValue(coordinator);
        if(activate==null || EwcSingleTrigger(activate,out float threshold) is not string activateName) return false;
        if(activateName=="Init") return false;
        var aoProp=activate.GetType().GetProperty("ApplyOverrideAmount");
        double? overrideAmount=aoProp?.GetValue(activate) is float ao&&float.IsFinite(ao)?ao:null;
        if(t.FullName?.EndsWith(".FireShot",StringComparison.Ordinal)==true)
        {
            if(reset!=null || activateName!="Fire" || aoProp==null || !(threshold>0) || !(overrideAmount>0)) return false;
            if(EwcNumber(p,"ArchetypeID")!=0 || EwcNumber(p,"Repeat")!=0) return false;
            if(t.GetProperty("Offsets")?.GetValue(p) is not float[] offsets || offsets.Length!=2 || !offsets.All(float.IsFinite)) return false;
            if(t.GetProperty("FireFrom")?.GetValue(p)?.ToString()!="User") return false;
            detail=$"FireShot 基础态（Fire×{threshold.ToString("0.##",Invariant)} 额外发射未触发，不计触发态弹数/伤害）";
            return true;
        }
        if(t.FullName?.EndsWith(".DataSwap",StringComparison.Ordinal)==true)
        {
            if(reset==null || activateName!="Aim" || EwcSingleTrigger(reset,out _) is not "AimEnd") return false;
            if(t.GetProperty("IsPersistent")?.GetValue(p) is not bool persistent || persistent) return false;
            double? swapId=EwcNumber(p,"ArchetypeID");
            if(swapId==null || swapId==0) return false;
            detail=$"DataSwap 未瞄准基础（Aim→{swapId:0}、AimEnd 归位，不计替换形态）";
            return true;
        }
        return false;
    }
    // Trigger-input-only Trait proven by EWC 4.15.9 AutoTrigger.cs:14-27: it caches and clears
    // localGunComp.GunArchetype.m_triggerNeedsPress on weapon setup/clear and never edits damage,
    // cadence, clip, pellets, ammo or duration. Admitted by runtime type/member shape, never by ID.
    private static readonly HashSet<string> EwcTriggerInputTraits = new(StringComparer.Ordinal)
    {
        "EWC.CustomWeapon.Properties.Traits.AutoTrigger"
    };
    private static bool EwcTriggerInputTraitBaseline(Type t,out string detail)
    {
        detail=t.Name+"（未纳入静态基准）";
        if(!EwcTriggerInputTraits.Contains(t.FullName??"")) return false;
        if(t.GetProperty("Trigger")!=null || t.GetField("Trigger")!=null) return false;
        const BindingFlags Declared=BindingFlags.Public|BindingFlags.Instance|BindingFlags.DeclaredOnly;
        foreach(var prop in t.GetProperties(Declared))
            if(prop.PropertyType.IsPrimitive||prop.PropertyType.IsEnum) return false;
        foreach(var field in t.GetFields(Declared))
            if(field.FieldType.IsPrimitive||field.FieldType.IsEnum) return false;
        detail="AutoTrigger 仅改扳机输入 m_triggerNeedsPress（无基础周期/伤害改写）";
        return true;
    }
    // Un-accelerated initial-shot baseline proven by installed EWC 4.15.9:
    // Accelerate._progress starts at 0 and WeaponFireRateContext applies its rate mod only while
    // _progress > 0 (Accelerate.cs:19,166); with EndShotMod=1 and ModStackLayer!=Override,
    // ShotInit/ShotGroupInit are not registered (:105-125), so first-shot damage and cadence equal
    // the active archetype. Projectile only changes the hit carrier (MaxRayDist=1, :205-210)
    // unless StatChanges is configured (EWCProjectileHitbox.cs:688-710). Unknown parameters fail
    // closed; no archetype numbers or weapon IDs are written into production.
    private static readonly HashSet<string> EwcInitialAccel = new(StringComparer.Ordinal)
    {
        "EWC.CustomWeapon.Properties.Effects.Accelerate",
        "EWC.CustomWeapon.Properties.Traits.Projectile"
    };
    private static bool EwcInitialAccelBaseline(object p,out string detail)
    {
        var t=p.GetType();
        detail=t.Name+"（未纳入静态基准）";
        string full=t.FullName??"";
        if(full.EndsWith(".Projectile",StringComparison.Ordinal))
        {
            if(t.GetProperty("StatChanges")?.GetValue(p) is not IEnumerable changes || changes.Cast<object>().Any()) return false;
            detail="Projectile 弹丸载体（无 StatChanges，不改原型伤害/精准）";
            return true;
        }
        if(!full.EndsWith(".Accelerate",StringComparison.Ordinal)) return false;
        var triggerProp=t.GetProperty("Trigger");
        if(triggerProp==null || triggerProp.GetValue(p)!=null) return false;
        if(EwcNumber(p,"EndShotMod")!=1d
            || t.GetProperty("ModStackLayer")?.GetValue(p)?.ToString() is not string layer || layer=="Override"
            || !(EwcNumber(p,"EndFireRate")>0) || EwcNumber(p,"EndFireRateMod")!=1d
            || !(EwcNumber(p,"AccelTime")>0) || !(EwcNumber(p,"DecelTime")>0)
            || !(EwcNumber(p,"DecelDelay")>=0) || !(EwcNumber(p,"AccelExponent")>0)
            || t.GetProperty("UseContinuousGrowth")?.GetValue(p) is not bool cont || cont
            || t.GetProperty("ResetTriggerType")?.GetValue(p)?.ToString() is not ("Invalid" or "" or null)) return false;
        detail="Accelerate 未加速初发基准（_progress=0，EndShotMod=1，不计加速峰值）";
        return true;
    }
    private static EwcInfo ProbeEwc(uint id,bool melee)
    {
        try
        {
            // Mounted assembly only; no disk scans / LoadFrom. Installed 4.15.9 method reads
            // Current._customGunData/_customMeleeData dictionary and does not instantiate gear.
            if (_ewcManager==null)
            {
                var asm=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a=>a.GetName().Name=="ExtraWeaponCustomization");
                if(asm==null) return new(false,false,false,true,"未加载 EWC");
                _ewcManager=asm.GetType("EWC.CustomWeapon.CustomDataManager");
                if(_ewcManager==null) return new(true,false,false,false,"EWC API 未识别");
            }
            bool sourceKnown=_ewcManager.Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                =="1.0.0+715aae999c6b8baf929e0713c339c6ffbb4a59d1";
            var method=_ewcManager.GetMethod(melee?"GetCustomMeleeData":"GetCustomGunData",
                BindingFlags.Public|BindingFlags.Static,null,new[]{typeof(uint)},null);
            if(method==null) return new(true,false,false,false,"EWC API 未识别");
            var data=method.Invoke(null,new object[]{id});
            if(data==null) return new(true,false,false,sourceKnown,sourceKnown?"无对应活动 EWC 定义":"EWC 源版未核实");
            var list=data.GetType().GetProperty("Properties")?.GetValue(data);
            if(list==null) return new(true,true,false,false,"EWC 属性列表未核实");
            var values=list.GetType().GetField("Values")?.GetValue(list) as IEnumerable;
            if(values==null) return new(true,true,false,false,"EWC 属性列表未核实");
            var names=new List<string>();
            bool safe=true, neutralOnly=true, reloadUncertain=false;
            foreach(var p in values)
            {
                if(p==null){safe=false;neutralOnly=false;names.Add("空属性");continue;}
                string full=p.GetType().FullName??"";
                if(!EwcNeutral.Contains(full)) neutralOnly=false;
                if(full=="EWC.CustomWeapon.Properties.Effects.ReloadMod"&&EwcInitActive(p)) reloadUncertain=true;
                if(!ClassifyEwc(p,out string detail)) safe=false;
                names.Add(detail);
            }
            safe=safe&&sourceKnown;
            return new(true,true,safe&&!melee,safe,(names.Count==0?"EWC 空定义":string.Join(", ",names))+
                (safe?"（已核源版静态基准）":"（动态/源版未核实，不评分）"),neutralOnly,reloadUncertain);
        }
        catch { return new(true,false,false,false,"EWC 活动状态不可核实"); }
    }

    // True only when the property cannot change the archetype's first-target static damage,
    // pellets, cadence, clip or ammo cost: the five-axis baseline stays the active archetype data.
    // Unknown types, data/projectile swaps, extra shots, cadence, ammo and nested effects fail closed.
    private static bool ClassifyEwc(object p,out string detail)
    {
        var t=p.GetType();
        string full=t.FullName??"";
        if(EwcNeutral.Contains(full))
        {
            detail=t.Name=="PierceMulti" && t.GetProperty("PierceDamageMulti")?.GetValue(p) is float pierce && float.IsFinite(pierce)
                ?t.Name+" ×"+pierce.ToString("0.##",Invariant):t.Name;
            return true;
        }
        if(EwcPostHit.Contains(full)) return EwcPostHitBaseline(p,out detail);
        if(EwcDeferred.Contains(full)) return EwcDeferredBaseline(p,out detail);
        if(EwcTriggerInputTraits.Contains(full)) return EwcTriggerInputTraitBaseline(t,out detail);
        if(EwcInitialAccel.Contains(full)) return EwcInitialAccelBaseline(p,out detail);
        if(!EwcConditional.Contains(full))
        {
            detail=t.Name+"（未纳入静态基准）";
            return false;
        }
        string stat=t.GetProperty("StatType")?.GetValue(p)?.ToString()??"";
        string mod=t.GetProperty("Mod")?.GetValue(p) is float m&&float.IsFinite(m)?m.ToString("0.##",Invariant):"";
        detail=t.Name+(stat.Length>0?" "+stat:"")+(mod.Length>0?" ×"+mod:"");
        var triggerProp=t.GetProperty("Trigger");
        var trigger=triggerProp?.GetValue(p);
        if(trigger==null) return triggerProp!=null && (t.Name=="ShotMod"||t.Name=="ShotModPerTarget"); // verified triggerless types never activate
        var activate=trigger.GetType().GetProperty("Activate")?.GetValue(trigger);
        var triggers=activate?.GetType().GetProperty("Triggers")?.GetValue(activate) as IEnumerable;
        if(triggers==null) return false;
        bool any=false;
        foreach(var item in triggers)
        {
            any=true;
            if(item?.GetType().GetProperty("Name")?.GetValue(item)?.ToString()=="Init") return false;
        }
        return any;
    }
}
