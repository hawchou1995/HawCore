using System;
using System.Collections.Generic;
using System.Globalization;
using AK;
using Agents;
using GameData;
using HarmonyLib;
using Player;
using UnityEngine;

namespace GlowStickOnBodyRestored;

// 原版五个补丁的移植 + 1.1.0 彩虹变色 + 1.2.0 永久发光（挂身/落地/手持全线覆盖）
internal static class Patches
{
    private static readonly Vector3 ZeroPos = new(0f, -2000f, 0f);

    // ============ 1.0.0 原有：挂身逻辑（未改动） ============

    // 持枪状态下按 RMB：假投掷（不真扔），触发复制体在隐藏坐标生成
    [HarmonyPatch(typeof(ThrowingWeapon), "Update")]
    internal static class Patch_OnThrowingWeaponUpdate
    {
        public static void Postfix(ThrowingWeapon __instance)
        {
            if (!__instance.m_ready || __instance.m_inThrowCharge || __instance.m_inThrowRelease
                || __instance.m_hasThrown || !__instance.IsEnabled
                || __instance.Owner == null || __instance.FireButtonPressed || !__instance.CanWield
                || !InputMapper.GetButtonDown.Invoke((InputAction)7, __instance.Owner.InputFilter)
                || !__instance.ItemDataBlock.name.Contains("GlowStick"))
            {
                return;
            }
            FakeThrow(__instance);
            __instance.m_hasThrown = true;
        }

        private static void FakeThrow(ThrowingWeapon glowstick)
        {
            glowstick.Sound.Post(EVENTS.GLOWSTICKBOUNCE, glowstick.transform.position);
            PlayerBackpackManager.LocalBackpack.AmmoStorage.UpdateBulletsInPack((AmmoType)5, -1);
            var data = new pItemData
            {
                itemID_gearCRC = glowstick.ItemDataBlock.persistentID
            };
            ItemReplicationManager.ThrowItem(
                data, null, (ItemMode)3,
                ZeroPos, glowstick.transform.rotation,
                glowstick.Owner.FPSCamera.CameraRayDir * 0f, ZeroPos,
                glowstick.Owner.CourseNode, glowstick.Owner);
            glowstick.m_ready = false;
            glowstick.m_waitingForReady = true;
            glowstick.m_gotoReadyTimer = Clock.Time + 0.5f;
            glowstick.Owner.FPItemHolder.ItemHiddenTrigger = true;
            glowstick.Owner.Sync.SendThrowStatus(pPlayerThrowStatus.StatusEnum.Throw, false);
        }
    }

    // 复制体生成于隐藏坐标 → 挂到玩家身上
    [HarmonyPatch(typeof(ItemReplicationManager), "OnItemSpawn")]
    internal static class Patch_OnItemSpawn
    {
        public static void Postfix(ItemReplicationManager __instance, pItemSpawnData spawnData, ItemReplicator replicator)
        {
            string name = replicator.Item.gameObject.name;
            if (name.Contains("Consumable_GlowStick_Instance")
                && spawnData.position.x == 0f && spawnData.position.y == -2000f && spawnData.position.z == 0f)
            {
                StickManager.SetParent(replicator.Item);
            }
        }
    }

    // 荧光棒更新：本地光源跟随相机胸口位置；渐隐期延长寿命；彻底耗尽后归位隐藏
    [HarmonyPatch(typeof(GlowstickInstance), "Update")]
    internal static class Patch_Update
    {
        public static void Postfix(GlowstickInstance __instance)
        {
            int instanceId = __instance.transform.gameObject.GetInstanceID();
            if (!StickManager.IsLocalStick.ContainsKey(instanceId))
            {
                return;
            }
            var owner = __instance.Owner;
            var stickGo = __instance.transform.gameObject;

            if ((int)__instance.m_state == 1 && __instance.m_progression == 0f)
            {
                __instance.s_lightLifeTime *= 0.5f;
                __instance.m_light.Range = __instance.s_lightRange * (StickManager.IsLocalStick[instanceId] ? 4f : 2f);
            }

            if (!StickManager.IsValidStick[instanceId] && (int)__instance.m_state == 2)
            {
                __instance.m_progression = 1f;
                __instance.m_progressionSpeed = 1f / 3f;
                __instance.m_state = (eFadeState)3;
            }

            if ((int)__instance.m_state == 4)
            {
                // 永久发光时不许"消失"：先看寿命策略要不要救回来
                bool superseded = GlowLife.IsSuperseded(StickManager.IsValidStick.TryGetValue(instanceId, out bool valid), valid);
                bool manage = GlowLife.ShouldManage(ModConfig.Permanent.Value, ModConfig.PermanentMountedOnly.Value,
                    StickManager.IsLocalStick[instanceId]);
                if (GlowLife.Decide(manage, superseded, (int)__instance.m_state) == GlowAction.Revive)
                {
                    __instance.m_state = (eFadeState)GlowLife.StateOne;
                    __instance.m_progression = 1f;
                }
                else
                {
                    stickGo.transform.parent = null;
                    __instance.m_light.transform.position = ZeroPos;
                    stickGo.transform.localPosition = ZeroPos;
                    return;
                }
            }

            if (StickManager.IsLocalStick[instanceId] && owner.IsLocallyOwned)
            {
                var pos = owner.FPSCamera.Position;
                pos.y -= 0.8f;
                pos += ((LookCameraController)owner.FPSCamera).FlatForward.normalized * -0.3f;
                pos += ((LookCameraController)owner.FPSCamera).FlatRight.normalized * 0.4f;
                if (pos.y < owner.Position.y + 0.2f)
                {
                    pos.y = owner.Position.y + 0.2f;
                }
                __instance.m_light.transform.position = pos;
            }
        }
    }

    // 荧光棒消失 → 清理字典与彩虹缓存
    [HarmonyPatch(typeof(GlowstickInstance), "OnDespawn")]
    internal static class Patch_OnDespawn
    {
        public static void Postfix(GlowstickInstance __instance)
        {
            int instanceId = __instance.transform.gameObject.GetInstanceID();
            if (StickManager.IsLocalStick.ContainsKey(instanceId))
            {
                StickManager.IsLocalStick.Remove(instanceId);
                StickManager.IsValidStick.Remove(instanceId);
            }
            RainbowRegistry.Forget(instanceId);
            GlowLifeRegistry.Forget(instanceId);
            StickTint.Forget(instanceId);
        }
    }

    // 局结束/撤离 → 清空；进图前预热音效事件
    [HarmonyPatch(typeof(GameStateManager), "DoChangeState")]
    internal static class Patch_DoChangeState
    {
        public static void Postfix(GameStateManager __instance, eGameStateName nextState)
        {
            int s = (int)nextState;
            if (s == 10 || s == 11)
            {
                StickManager.IsLocalStick.Clear();
                StickManager.IsValidStick.Clear();
                RainbowRegistry.Clear();
                GlowLifeRegistry.Clear();
                StickTint.Clear();
            }
            if (s == 7 || s == 10)
            {
                CellSound.Post(EVENTS.GLOWSTICKBOUNCE, Vector3.zero - Vector3.up * 100f);
            }
        }
    }

    // ============ 1.2.0 新增：永久发光 ============

    // 让荧光棒"点着就不会灭"：两条互不依赖的机制兜住，不依赖寿命字段的具体方向
    //   ① 永久模式下每帧把 s_lightLifeTime 钉回基线（若游戏是倒计时，则永远回不到 0）
    //   ② 一旦进入 FadeOut/Done，直接拉回 One（=稳定点燃）并给满 progression
    // 已被新棒顶替的旧棒（IsValidStick=false）不救，保留原版"让位淡出"。
    [HarmonyPatch(typeof(GlowstickInstance), "Update")]
    internal static class Patch_PermanentGlow
    {
        public static void Postfix(GlowstickInstance __instance)
        {
            if (!ModConfig.Permanent.Value && ModConfig.LifeMultiplier.Value == 1f)
            {
                return;
            }

            GameObject go;
            try
            {
                go = __instance.transform.gameObject;
            }
            catch
            {
                return;
            }
            if (go == null)
            {
                return;
            }

            int id = go.GetInstanceID();
            bool mounted = StickManager.IsLocalStick.ContainsKey(id);
            bool manage = GlowLife.ShouldManage(ModConfig.Permanent.Value, ModConfig.PermanentMountedOnly.Value, mounted);
            bool superseded = GlowLife.IsSuperseded(StickManager.IsValidStick.TryGetValue(id, out bool valid), valid);

            if (!manage && ModConfig.LifeMultiplier.Value == 1f)
            {
                return;
            }

            float current = __instance.s_lightLifeTime;
            float baseline = GlowLifeRegistry.Baseline(id, current);
            float target = GlowLife.TargetLifeTime(baseline, current, ModConfig.LifeMultiplier.Value);

            bool permanent = manage && !superseded;
            if (permanent)
            {
                // 每帧钉住：倒计时永远走不到头
                __instance.s_lightLifeTime = target;
            }
            else if (GlowLifeRegistry.ShouldApplyOnce(id, target))
            {
                // 非永久模式：只写一次，保证是"有限但更长/更短"
                __instance.s_lightLifeTime = target;
            }

            bool revived = false;
            if (GlowLife.Decide(permanent, superseded, (int)__instance.m_state) == GlowAction.Revive)
            {
                __instance.m_state = (eFadeState)GlowLife.StateOne;
                __instance.m_progression = 1f;
                revived = true;
            }

            GlowLifeRegistry.Report(__instance, permanent, mounted, target, revived);
        }
    }

    // ============ 1.1.0 新增：彩虹变色 ============

    // 每一个荧光棒实例（挂在身上的、投掷落地的都算）：光源 + 本体材质一起变彩。
    // 刻意放在独立的补丁类里，这样它不受"仅有挂身实例进字典"的早退影响 → 所有荧光棒都生效。
    [HarmonyPatch(typeof(GlowstickInstance), "Update")]
    internal static class Patch_RainbowGlowstickUpdate
    {
        public static void Postfix(GlowstickInstance __instance)
        {
            if (!ModConfig.Enabled.Value)
            {
                return;
            }

            GameObject go;
            try
            {
                go = __instance.transform.gameObject;
            }
            catch
            {
                return;
            }
            if (go == null)
            {
                return;
            }


            int id = go.GetInstanceID();
            bool mounted = StickManager.IsLocalStick.ContainsKey(id);
            if (!RainbowPolicy.ShouldApply(true, ModConfig.OnlyMounted.Value, mounted))
            {
                return;
            }

            RainbowSettings settings = ModConfig.Snapshot();
            RainbowCycle cycle = RainbowRegistry.Get(id);

            Color original = __instance.m_LightColorTarget;
            bool custom = settings.Style == RainbowStyle.CustomPalette;
            Color color;
            if (custom) color = RainbowRegistry.CustomColor(id, Time.deltaTime);
            else
            {
                Rgb tint = cycle.Apply(Time.time, Time.deltaTime, new Rgb(original.r, original.g, original.b), settings, mounted);
                color = new Color(tint.R, tint.G, tint.B, original.a <= 0f ? 1f : original.a);
            }
            Color lightColor = custom ? RainbowRegistry.LightColor(color) : color;
            __instance.m_LightColorTarget = lightColor;
            try
            {
                if (__instance.m_light != null)
                {
                    __instance.m_light.Color = lightColor;
                }
            }
            catch
            {
            }

            if (ModConfig.SyncBodyMaterial.Value)
            {
                StickTint.Apply(go, color, mounted, custom);
            }

            RainbowRegistry.Report(cycle, color, mounted);
        }
    }

    // 手持（还没扔出去）的荧光棒：模型本体一起变彩
    [HarmonyPatch(typeof(ThrowingWeapon), "Update")]
    internal static class Patch_RainbowHeldGlowStick
    {
        public static void Postfix(ThrowingWeapon __instance)
        {
            if (!ModConfig.Enabled.Value || !ModConfig.SyncBodyMaterial.Value)
            {
                return;
            }
            if (ModConfig.OnlyMounted.Value)
            {
                return;
            }

            string itemName = null;
            try
            {
                var block = __instance.ItemDataBlock;
                if (block != null)
                {
                    itemName = block.name;
                }
            }
            catch
            {
            }
            if (string.IsNullOrEmpty(itemName) || !itemName.Contains("GlowStick"))
            {
                return;
            }

            GameObject go;
            try
            {
                go = __instance.transform.gameObject;
            }
            catch
            {
                return;
            }
            if (go == null)
            {
                return;
            }

            int id = go.GetInstanceID();
            RainbowCycle cycle = RainbowRegistry.Get(id);
            RainbowSettings settings = ModConfig.Snapshot();
            bool custom = settings.Style == RainbowStyle.CustomPalette;
            Color color;
            if (custom) color = RainbowRegistry.CustomColor(id, Time.deltaTime);
            else
            {
                Rgb tint = cycle.Apply(Time.time, Time.deltaTime, new Rgb(1f, 1f, 1f), settings, true);
                color = new Color(tint.R, tint.G, tint.B, 1f);
            }
            StickTint.Apply(go, color, false, custom);
        }
    }
}

// 每支荧光棒的寿命基线（第一次看到时的 s_lightLifeTime），以及"倍率只写一次"的记账
internal static class GlowLifeRegistry
{
    private static readonly Dictionary<int, float> BaselineLife = new();
    private static readonly HashSet<int> MultiplierApplied = new();

    private static float _nextReport;
    private static int _targets;
    private static int _permanentTargets;
    private static int _mountedTargets;
    private static int _revives;
    private static float _lastLife = -1f;

    public static float Baseline(int instanceId, float current)
    {
        if (BaselineLife.TryGetValue(instanceId, out float baseline) && baseline > 0f)
        {
            return baseline;
        }
        if (current > 0f)
        {
            BaselineLife[instanceId] = current;
            return current;
        }
        return current;
    }

    // 倍率模式只写一次，避免每帧写导致"倒计时也被冻住"
    public static bool ShouldApplyOnce(int instanceId, float target)
    {
        if (MultiplierApplied.Contains(instanceId))
        {
            return false;
        }
        MultiplierApplied.Add(instanceId);
        return true;
    }

    public static void Forget(int instanceId)
    {
        BaselineLife.Remove(instanceId);
        MultiplierApplied.Remove(instanceId);
    }

    public static void Clear()
    {
        BaselineLife.Clear();
        MultiplierApplied.Clear();
        _targets = 0;
        _permanentTargets = 0;
        _mountedTargets = 0;
        _revives = 0;
        _lastLife = -1f;
    }

    // 每秒最多一条诊断行：证明永久发光确实在生效
    public static void Report(GlowstickInstance instance, bool permanent, bool mounted, float lifeTime, bool revived)
    {
        _targets++;
        if (permanent)
        {
            _permanentTargets++;
        }
        if (mounted)
        {
            _mountedTargets++;
        }
        if (revived)
        {
            _revives++;
        }
        int state = (int)instance.m_state;
        if (state == GlowLife.StateOne || state == GlowLife.StateFadeIn)
        {
            _lastLife = lifeTime;
        }

        float now = Time.time;
        if (now < _nextReport)
        {
            return;
        }
        _nextReport = now + 1f;

        if (!ModConfig.Diag.Value)
        {
            _targets = 0;
            _permanentTargets = 0;
            _mountedTargets = 0;
            return;
        }

        EntryPoint.Logger?.LogInfo(string.Format(CultureInfo.InvariantCulture,
            "[GSOB-Life] permanent={0} mounted={1} state={2} life={3:0.###} targets={4} permanentTargets={5} mountedTargets={6} revives={7} multiplier={8}",
            permanent, mounted, state, _lastLife, _targets, _permanentTargets, _mountedTargets, _revives, ModConfig.LifeMultiplier.Value));
        _targets = 0;
        _permanentTargets = 0;
        _mountedTargets = 0;
        _revives = 0;
    }
}

// 每个荧光棒实例一个变色状态机；同实例 ID 复用，避免每帧分配
internal static class RainbowRegistry
{
    private static readonly Dictionary<int, RainbowCycle> Cycles = new();
    private static readonly Dictionary<int, PaletteCycle> PaletteCycles = new();

    public static Color LightColor(Color color)
    {
        PaletteColor light = new PaletteColor(color.r, color.g, color.b, color.a).LightColor();
        return new Color(light.R, light.G, light.B, light.A);
    }

    public static Color CustomColor(int instanceId, float deltaTime)
    {
        if (!PaletteCycles.TryGetValue(instanceId, out PaletteCycle cycle))
        {
            cycle = new PaletteCycle(unchecked((uint)instanceId * 2654435761u) | 1u);
            PaletteCycles[instanceId] = cycle;
        }
        PaletteColor c = cycle.Evaluate(ModConfig.GetPalette(), ModConfig.PaletteRandomOrder.Value,
            ModConfig.PaletteRandomInterval.Value, ModConfig.PaletteFixedSeconds.Value,
            ModConfig.PaletteMinSeconds.Value, ModConfig.PaletteMaxSeconds.Value, deltaTime);
        return new Color(c.R, c.G, c.B, c.A);
    }
    private static float _nextReport;
    private static int _targets;
    private static int _mountedTargets;
    private static float _lastHue = -1f;
    private static Color _lastRgb = new Color(0f, 0f, 0f, 0f);

    public static RainbowCycle Get(int instanceId)
    {
        if (!Cycles.TryGetValue(instanceId, out RainbowCycle cycle))
        {
            unchecked
            {
                cycle = new RainbowCycle((uint)(instanceId * 2654435761u) | 1u);
            }
            Cycles[instanceId] = cycle;
        }
        return cycle;
    }

    public static void Forget(int instanceId)
    {
        Cycles.Remove(instanceId);
        PaletteCycles.Remove(instanceId);
    }

    public static void Clear()
    {
        Cycles.Clear();
        PaletteCycles.Clear();
        _targets = 0;
        _mountedTargets = 0;
        _lastHue = -1f;
        _lastRgb = new Color(0f, 0f, 0f, 0f);
    }

    // 每秒最多一条诊断行：证明颜色在变、覆盖到几个荧光棒
    public static void Report(RainbowCycle cycle, Color color, bool mounted)
    {
        _targets++;
        if (mounted)
        {
            _mountedTargets++;
        }

        float now = Time.time;
        if (now < _nextReport)
        {
            return;
        }
        _nextReport = now + 1f;

        if (!ModConfig.Diag.Value)
        {
            _targets = 0;
            _mountedTargets = 0;
            return;
        }

        float hue = ModConfig.UseCustomPalette ? -2f : cycle.CurrentHue;
        bool changed = _lastHue < -1.5f || (hue >= -1.5f && Math.Abs(hue - _lastHue) > 0.0005f)
            || (ModConfig.UseCustomPalette && (_lastRgb.r != color.r || _lastRgb.g != color.g || _lastRgb.b != color.b));
        _lastHue = hue;
        _lastRgb = color;
        EntryPoint.Logger?.LogInfo(string.Format(CultureInfo.InvariantCulture,
            "[GSOB-Rainbow] hue={0:0.000} rgb=({1:0.000},{2:0.000},{3:0.000}) changed={4} targets={5} mounted={6} style={7} onlyMounted={8}",
            hue, color.r, color.g, color.b, changed, _targets, _mountedTargets, ModConfig.Style.Value, ModConfig.OnlyMounted.Value));
        _targets = 0;
        _mountedTargets = 0;
    }
}

// 把颜色写进荧光棒的模型材质：按 shader 现有的颜色属性自适应，找不到就只写光源
internal static class StickTint
{
    internal sealed class Target
    {
        public GameObject Owner;
        public Renderer[] Renderers = Array.Empty<Renderer>();
        public Material[] Materials = Array.Empty<Material>();
        public int[] PropIds = Array.Empty<int>();
        public string[] PropNames = Array.Empty<string>();
        public float[] EmissionScale = Array.Empty<float>();
        public UnityEngine.Light[] UnityLights = Array.Empty<UnityEngine.Light>();
        public EffectLight[] EffectLights = Array.Empty<EffectLight>();
        public bool ProbeLogged;

        public bool IsEmpty => Materials.Length == 0 && UnityLights.Length == 0 && EffectLights.Length == 0;
    }

    private static readonly StickTintCache<Target> Cache = new();
    private static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
    private static readonly string[] FallbackPropNames = { "_Color", "_BaseColor", "_TintColor", "_SwatchColor", "_MainColor", "_GlowColor" };
    private static readonly string[] ExcludeHints = { "specular", "rim", "shadow", "ambient", "outline", "fog", "mask", "emission", "back", "front", "detail", "eye", "hair" };
    private static int _lastPruneFrame = int.MinValue;

    public static void Apply(GameObject go, Color color, bool mounted, bool alphaAffectsLight = false)
    {
        int id;
        int frame;
        try
        {
            if (!IsUnityAlive(go))
            {
                return;
            }
            id = go.GetInstanceID();
            frame = Time.frameCount;
        }
        catch
        {
            return;
        }

        Target target;
        if (Cache.TryGetEntry(id, out StickTintCache<Target>.Entry entry) && IsTargetReusable(entry, go, frame))
        {
            target = entry.Value;
        }
        else
        {
            // 首次构建、对象销毁、instance ID 复用、材质/灯光失效或空结果到期：重新探测一次
            target = Build(go);
            Cache.Set(id, target, target.IsEmpty, frame);
        }
        Cache.Touch(id, frame);

        if (!target.IsEmpty)
        {
            bool fullyApplied = false;
            try
            {
                fullyApplied = ApplyTo(target, color, alphaAffectsLight);
            }
            catch
            {
                // 目标被销毁或写入失败：立刻移除，下次重新 Build，避免旧 Target 长期滞留
                Cache.Remove(id);
                return;
            }
            if (!fullyApplied)
            {
                // ApplyTo 原先对分离的材质/灯光只 continue；这里让缓存失效，下一帧重建
                Cache.Remove(id);
                return;
            }
        }

        if (!target.ProbeLogged && ModConfig.Diag.Value)
        {
            target.ProbeLogged = true;
            EntryPoint.Logger?.LogInfo(string.Format(CultureInfo.InvariantCulture,
                "[GSOB-Rainbow] body-probe obj={0} mats={1} props={2} emission={3} lights={4} mounted={5}",
                go.name, target.Materials.Length, string.Join("|", target.PropNames), JoinFloats(target.EmissionScale),
                target.UnityLights.Length + target.EffectLights.Length, mounted));
        }

        SweepStale(frame, id);
    }

    public static void Forget(int instanceId)
    {
        Cache.Remove(instanceId);
    }

    public static void Clear()
    {
        Cache.Clear();
        _lastPruneFrame = int.MinValue;
    }

    private static Target Build(GameObject go)
    {
        var target = new Target { Owner = go };
        List<Renderer> renderers = CollectRenderers(go);
        target.Renderers = renderers.ToArray();
        var materials = new List<Material>();
        var scales = new List<float>();
        var ids = new List<int>();
        var names = new List<string>();

        foreach (Renderer renderer in renderers)
        {
            if (!IsUnityAlive(renderer))
            {
                continue;
            }

            Material material = null;
            try
            {
                material = renderer.material;
            }
            catch
            {
            }
            if (!IsUnityAlive(material))
            {
                continue;
            }

            materials.Add(material);
            float scale = 0f;
            try
            {
                if (material.HasProperty(EmissionId))
                {
                    Color emission = material.GetColor(EmissionId);
                    scale = Mathf.Max(emission.r, Mathf.Max(emission.g, emission.b));
                }
            }
            catch
            {
            }
            scales.Add(scale);
            CollectColorProps(material, ids, names);
        }

        target.Materials = materials.ToArray();
        target.EmissionScale = scales.ToArray();
        target.PropIds = ids.ToArray();
        target.PropNames = names.ToArray();

        var lights = new List<UnityEngine.Light>();
        try
        {
            foreach (var light in go.GetComponentsInChildren<UnityEngine.Light>(true))
            {
                if (IsUnityAlive(light))
                {
                    lights.Add(light);
                }
            }
        }
        catch
        {
        }
        target.UnityLights = lights.ToArray();

        var effectLights = new List<EffectLight>();
        try
        {
            foreach (var light in go.GetComponentsInChildren<EffectLight>(true))
            {
                if (IsEffectLightAlive(light))
                {
                    effectLights.Add(light);
                }
            }
        }
        catch
        {
        }
        target.EffectLights = effectLights.ToArray();

        return target;
    }

    private static bool IsTargetReusable(StickTintCache<Target>.Entry entry, GameObject go, int frame)
    {
        Target target = entry.Value;
        if (target == null)
        {
            return false;
        }
        bool ownerAlive = IsUnityAlive(target.Owner);
        bool ownerMatches = ownerAlive && OwnerMatches(target.Owner, go);
        bool targetsAlive = AreTargetsAlive(target);
        return StickTintCacheRules.ShouldReuse(ownerAlive, ownerMatches, entry.Empty, targetsAlive, entry.BuiltFrame, frame);
    }

    private static bool OwnerMatches(GameObject owner, GameObject current)
    {
        try
        {
            if (owner == null || current == null)
            {
                return false;
            }
            return owner.GetInstanceID() == current.GetInstanceID();
        }
        catch
        {
            return false;
        }
    }

    private static bool AreTargetsAlive(Target target)
    {
        for (int i = 0; i < target.Renderers.Length; i++)
        {
            if (!IsUnityAlive(target.Renderers[i]))
            {
                return false;
            }
        }
        for (int i = 0; i < target.Materials.Length; i++)
        {
            if (!IsUnityAlive(target.Materials[i]))
            {
                return false;
            }
        }
        for (int i = 0; i < target.UnityLights.Length; i++)
        {
            if (!IsUnityAlive(target.UnityLights[i]))
            {
                return false;
            }
        }
        for (int i = 0; i < target.EffectLights.Length; i++)
        {
            if (!IsEffectLightAlive(target.EffectLights[i]))
            {
                return false;
            }
        }
        return true;
    }

    internal static bool IsUnityAlive(UnityEngine.Object obj)
    {
        try
        {
            return obj != null;
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsEffectLightAlive(EffectLight light)
    {
        try
        {
            return light != null;
        }
        catch
        {
            return false;
        }
    }

    private static void SweepStale(int frame, int currentId)
    {
        if (_lastPruneFrame == frame)
        {
            return;
        }
        _lastPruneFrame = frame;
        Cache.Prune(StickTintCacheRules.PruneBudget, entry => IsEntryAlive(entry, frame));
        Cache.TrimOldest(StickTintCacheRules.MaxEntries, currentId, StickTintCacheRules.PruneBudget);
    }

    private static bool IsEntryAlive(StickTintCache<Target>.Entry entry, int frame)
    {
        Target target = entry.Value;
        if (target == null)
        {
            return false;
        }
        bool ownerAlive = IsUnityAlive(target.Owner);
        bool targetsAlive = AreTargetsAlive(target);
        return StickTintCacheRules.IsEntryAlive(ownerAlive, entry.Empty, targetsAlive, entry.BuiltFrame, entry.LastSeenFrame, frame);
    }

    // MeshRenderer / SkinnedMeshRenderer 都是具体类型，IL2CPP 里比抽象 Renderer 更稳
    private static List<Renderer> CollectRenderers(GameObject go)
    {
        var result = new List<Renderer>();
        try
        {
            foreach (var r in go.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r != null)
                {
                    result.Add(r);
                }
            }
        }
        catch
        {
        }
        try
        {
            foreach (var r in go.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (r != null)
                {
                    result.Add(r);
                }
            }
        }
        catch
        {
        }
        return result;
    }

    private static void CollectColorProps(Material material, List<int> ids, List<string> names)
    {
        Shader shader = null;
        try
        {
            shader = material.shader;
        }
        catch
        {
        }

        if (shader != null)
        {
            int count = 0;
            try
            {
                count = shader.GetPropertyCount();
            }
            catch
            {
                count = 0;
            }
            for (int i = 0; i < count; i++)
            {
                string propName = null;
                try
                {
                    propName = shader.GetPropertyName(i);
                }
                catch
                {
                }
                if (string.IsNullOrEmpty(propName) || !IsColorLike(propName))
                {
                    continue;
                }
                AddProp(propName, ids, names);
            }
        }

        foreach (string fallback in FallbackPropNames)
        {
            try
            {
                if (material.HasProperty(fallback))
                {
                    AddProp(fallback, ids, names);
                }
            }
            catch
            {
            }
        }
    }

    private static void AddProp(string propName, List<int> ids, List<string> names)
    {
        int id = Shader.PropertyToID(propName);
        if (ids.Contains(id))
        {
            return;
        }
        ids.Add(id);
        names.Add(propName);
    }

    private static bool IsColorLike(string propName)
    {
        string lower = propName.ToLowerInvariant();
        bool hinted = lower.Contains("color") || lower.Contains("colour") || lower.Contains("swatch")
            || lower.Contains("tint") || lower.Contains("glow");
        if (!hinted)
        {
            return false;
        }
        foreach (string bad in ExcludeHints)
        {
            if (lower.Contains(bad))
            {
                return false;
            }
        }
        return true;
    }

    private static bool ApplyTo(Target target, Color color, bool alphaAffectsLight)
    {
        bool fullyApplied = true;
        for (int i = 0; i < target.Materials.Length; i++)
        {
            Material material = target.Materials[i];
            if (!IsUnityAlive(material))
            {
                fullyApplied = false;
                continue;
            }
            for (int p = 0; p < target.PropIds.Length; p++)
            {
                material.SetColor(target.PropIds[p], color);
            }
            // 原本会自发光才保持自发光：按原有 HDR 强度缩放，不给不发光的材质凭空加光
            float scale = target.EmissionScale[i];
            if (scale > 0.0001f)
            {
                material.SetColor(EmissionId, new Color(color.r * scale, color.g * scale, color.b * scale, color.a));
            }
        }

        for (int i = 0; i < target.UnityLights.Length; i++)
        {
            var light = target.UnityLights[i];
            if (!IsUnityAlive(light))
            {
                fullyApplied = false;
                continue;
            }
            light.color = alphaAffectsLight ? RainbowRegistry.LightColor(color) : color;
        }

        for (int i = 0; i < target.EffectLights.Length; i++)
        {
            var light = target.EffectLights[i];
            if (!IsEffectLightAlive(light))
            {
                fullyApplied = false;
                continue;
            }
            light.Color = alphaAffectsLight ? RainbowRegistry.LightColor(color) : color;
        }
        return fullyApplied;
    }

    private static string JoinFloats(float[] values)
    {
        var parts = new string[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            parts[i] = values[i].ToString("0.###", CultureInfo.InvariantCulture);
        }
        return string.Join("|", parts);
    }
}

// 纯逻辑缓存判定：不引用 UnityEngine，测试工程可离线断言这些规则
internal static class StickTintCacheRules
{
    public const int EmptyRetryFrames = 30;
    public const int EmptyExpireFrames = 300;
    public const int IdleExpireFrames = 1800;
    public const int PruneBudget = 4;
    public const int MaxEntries = 512;

    // 能否复用已有 Target：新物体复用同一 instance ID 时旧 Owner 已销毁 → false；
    // 起初未就绪的空结果只在短窗口内复用，到期重探；材质/灯光任一失效 → false
    public static bool ShouldReuse(bool ownerAlive, bool ownerMatches, bool empty, bool targetsAlive, int builtFrame, int nowFrame)
    {
        if (!ownerAlive || !ownerMatches)
        {
            return false;
        }
        if (empty)
        {
            return nowFrame - builtFrame < EmptyRetryFrames;
        }
        return targetsAlive;
    }

    // 后台清理时判断记录是否仍有效：空结果有上限寿命，非空结果要求目标和材质仍活且不过久未使用
    public static bool IsEntryAlive(bool ownerAlive, bool empty, bool targetsAlive, int builtFrame, int lastSeenFrame, int nowFrame)
    {
        if (!ownerAlive)
        {
            return false;
        }
        if (empty)
        {
            return nowFrame - builtFrame <= EmptyExpireFrames;
        }
        if (!targetsAlive)
        {
            return false;
        }
        return nowFrame - lastSeenFrame <= IdleExpireFrames;
    }
}

// 有界缓存：过期判定由调用方提供，淘汰按预算推进，避免每帧遍历整表
internal sealed class StickTintCache<TValue> where TValue : class
{
    internal sealed class Entry
    {
        public int Id { get; }
        public TValue Value { get; }
        public bool Empty { get; }
        public int BuiltFrame { get; }
        public int LastSeenFrame { get; private set; }

        internal Entry(int id, TValue value, bool empty, int builtFrame)
        {
            Id = id;
            Value = value;
            Empty = empty;
            BuiltFrame = builtFrame;
            LastSeenFrame = builtFrame;
        }

        internal void MarkSeen(int frame)
        {
            LastSeenFrame = frame;
        }
    }

    private readonly Dictionary<int, Entry> _entries = new();
    private readonly LinkedList<int> _order = new();
    private readonly Dictionary<int, LinkedListNode<int>> _nodes = new();

    public int Count => _entries.Count;

    public bool TryGetEntry(int id, out Entry entry)
    {
        return _entries.TryGetValue(id, out entry);
    }

    public Entry Set(int id, TValue value, bool empty, int frame)
    {
        var entry = new Entry(id, value, empty, frame);
        if (_entries.ContainsKey(id))
        {
            _entries[id] = entry;
            Touch(id, frame);
            return entry;
        }
        _entries.Add(id, entry);
        _nodes.Add(id, _order.AddLast(id));
        return entry;
    }

    public bool Touch(int id, int frame)
    {
        if (!_entries.TryGetValue(id, out Entry entry))
        {
            return false;
        }
        entry.MarkSeen(frame);
        if (_nodes.TryGetValue(id, out LinkedListNode<int> node) && node.List != null
            && !ReferenceEquals(node, _order.Last))
        {
            _order.Remove(node);
            _order.AddLast(node);
        }
        return true;
    }

    public bool Remove(int id)
    {
        if (!_entries.Remove(id))
        {
            return false;
        }
        if (_nodes.TryGetValue(id, out LinkedListNode<int> node))
        {
            _nodes.Remove(id);
            if (node.List != null)
            {
                _order.Remove(node);
            }
        }
        return true;
    }

    public void Clear()
    {
        _entries.Clear();
        _nodes.Clear();
        _order.Clear();
    }

    // 从最旧一端轮转检查至多 budget 条；存活的移回尾部，避免反复检查同几条
    public int Prune(int budget, Func<Entry, bool> isAlive)
    {
        if (budget <= 0 || _order.First == null)
        {
            return 0;
        }
        int checkedCount = 0;
        int removed = 0;
        LinkedListNode<int> node = _order.First;
        while (node != null && checkedCount < budget)
        {
            LinkedListNode<int> next = node.Next;
            int id = node.Value;
            if (!_entries.TryGetValue(id, out Entry entry))
            {
                _nodes.Remove(id);
                _order.Remove(node);
                node = next;
                continue;
            }
            checkedCount++;
            bool alive;
            try
            {
                alive = isAlive(entry);
            }
            catch
            {
                alive = false;
            }
            if (!alive)
            {
                Remove(id);
                removed++;
            }
            else
            {
                _order.Remove(node);
                _order.AddLast(node);
            }
            node = next;
        }
        return removed;
    }

    // 超出上限时按预算从最旧一端淘汰，当前正在使用的 id 尽量保留
    public int TrimOldest(int maxCount, int keepId, int budget)
    {
        if (budget <= 0 || maxCount < 0)
        {
            return 0;
        }
        int removed = 0;
        int steps = 0;
        while (_entries.Count > maxCount && _order.First != null && steps < budget)
        {
            steps++;
            LinkedListNode<int> first = _order.First;
            if (first.Value == keepId)
            {
                if (_order.Count <= 1)
                {
                    break;
                }
                _order.Remove(first);
                _order.AddLast(first);
                continue;
            }
            Remove(first.Value);
            removed++;
        }
        return removed;
    }
}
