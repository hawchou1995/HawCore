using System;
using System.Collections.Generic;
using System.Reflection;
using Player;

namespace HawCore.Ammo;

/// <summary>
/// 资源站补给上下文收集器（纯逻辑，可离线测试）。Fusion 的 LEGACY.LegacyOverride.ResourceStations.AmmoStation.Replenish
/// 在调用 GiveAmmoRel 之前先把每个槽的补给量按地图上限和补给效率裁剪：
///   r_s = max(0, min(Uplimit_s - RelInPack_s, Efficiency_s))
/// 当 RelInPack_s + Efficiency_s 超过 Uplimit_s 时，超出上限的效率份额被裁掉。
/// 本类按“站实例”记录裁剪前快照，供 GiveAmmoRel 的 Prefix 把被裁掉的量转给另一槽（不超过另一槽地图上限）。
///
/// 约定：
///   * 按 key（资源站对象）隔离，不同站互不覆盖；
///   * 每个快照只消费一次，不重复转补；未消费的由 Replenish Postfix/Finalizer 归还；
///   * 嵌套进入同一 key 时新快照叠在栈顶，内层抛出后归还栈顶恢复外层；
///   * 每站最多 <see cref="MaxDepth"/> 层、全局最多 <see cref="MaxEntries"/> 条，并带 2 秒过期；
///   * 仅普通玩家两槽使用；不参与类武器（ClassAmmo）或非本机调用。
/// </summary>
internal static class AmmoStationTracker
{
    internal const int MaxDepth = 8;
    internal const int MaxEntries = 64;
    private const long ExpireMilliseconds = 2000;

    internal sealed class Snapshot
    {
        internal Snapshot(long sequence, StationSupplyContext context, object key, int depth)
        {
            Sequence = sequence;
            Context = context;
            Key = key;
            Depth = depth;
            CreatedTicks = Environment.TickCount64;
        }

        internal long Sequence { get; }
        internal StationSupplyContext Context { get; }
        internal object Key { get; }
        internal int Depth { get; }
        internal long CreatedTicks { get; }
        internal bool Consumed { get; set; }
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<object, List<Snapshot>> ByKey = new();
    private static readonly List<Snapshot> All = new();
    private static long sequence;

    internal static Snapshot? Push(object? key, StationSupplyContext context)
    {
        if (key == null)
        {
            return null;
        }

        lock (Gate)
        {
            PruneExpiredLocked();
            if (!ByKey.TryGetValue(key, out var list))
            {
                list = new List<Snapshot>(2);
                ByKey[key] = list;
            }

            if (list.Count >= MaxDepth)
            {
                AmmoLog.WarnOnce("资源站补给嵌套超过上限 " + MaxDepth + "，本次预裁剪快照已丢弃。");
                return null;
            }

            while (All.Count >= MaxEntries)
            {
                PruneOldestLocked();
            }

            var snapshot = new Snapshot(++sequence, context, key, list.Count + 1);
            list.Add(snapshot);
            All.Add(snapshot);
            return snapshot;
        }
    }

    /// <summary>取走指定 key 最新未消费快照（消费即移除，防止重复转补）。</summary>
    internal static Snapshot? Take(object? key, bool allowCrossKey = false)
    {
        lock (Gate)
        {
            PruneExpiredLocked();

            if (key != null && ByKey.TryGetValue(key, out var list) && list.Count > 0)
            {
                var top = list[list.Count - 1];
                list.RemoveAt(list.Count - 1);
                if (list.Count == 0)
                {
                    ByKey.Remove(key);
                }

                top.Consumed = true;
                All.Remove(top);
                return top;
            }

            if (!allowCrossKey)
            {
                return null;
            }

            Snapshot? candidate = null;
            for (var i = All.Count - 1; i >= 0; i--)
            {
                var entry = All[i];
                if (entry.Consumed)
                {
                    continue;
                }

                if (candidate != null)
                {
                    // More than one unrelated pending snapshot: refuse to guess.
                    return null;
                }

                candidate = entry;
            }

            if (candidate == null)
            {
                return null;
            }

            candidate.Consumed = true;
            All.Remove(candidate);
            if (ByKey.TryGetValue(candidate.Key, out var ownerList))
            {
                ownerList.Remove(candidate);
                if (ownerList.Count == 0)
                {
                    ByKey.Remove(candidate.Key);
                }
            }

            return candidate;
        }
    }

    /// <summary>归还一个未被消费的快照（Replenish 抛出或未进入 GiveAmmoRel 时）。幂等。</summary>
    internal static void Release(Snapshot? snapshot)
    {
        if (snapshot == null)
        {
            return;
        }

        lock (Gate)
        {
            if (snapshot.Consumed)
            {
                return;
            }

            snapshot.Consumed = true;
            All.Remove(snapshot);
            if (ByKey.TryGetValue(snapshot.Key, out var list))
            {
                list.Remove(snapshot);
                if (list.Count == 0)
                {
                    ByKey.Remove(snapshot.Key);
                }
            }
        }
    }

    internal static int PendingCount
    {
        get
        {
            lock (Gate)
            {
                PruneExpiredLocked();
                return All.Count;
            }
        }
    }

    internal static void Reset()
    {
        lock (Gate)
        {
            ByKey.Clear();
            All.Clear();
            sequence = 0;
        }
    }

    private static void PruneExpiredLocked()
    {
        var now = Environment.TickCount64;
        for (var i = All.Count - 1; i >= 0; i--)
        {
            var entry = All[i];
            if (now - entry.CreatedTicks > ExpireMilliseconds)
            {
                entry.Consumed = true;
                RemoveLocked(entry);
            }
        }
    }

    private static void PruneOldestLocked()
    {
        if (All.Count == 0)
        {
            return;
        }

        var oldest = All[0];
        oldest.Consumed = true;
        RemoveLocked(oldest);
    }

    private static void RemoveLocked(Snapshot entry)
    {
        All.Remove(entry);
        if (ByKey.TryGetValue(entry.Key, out var list))
        {
            list.Remove(entry);
            if (list.Count == 0)
            {
                ByKey.Remove(entry.Key);
            }
        }
    }
}

/// <summary>
/// 可选反射适配 Fusion 的 LEGACY.LegacyOverride.ResourceStations.AmmoStation：不硬依赖地图 DLL，
/// 找不到 Fusion 类型或成员时安静降级（仅保留接收端修复）。识别依据为 Fusion 反编译：
///   * 类型 LEGACY.LegacyOverride.ResourceStations.AmmoStation（重写 protected Replenish(PlayerAgent)）；
///   * 实例属性 def，其 SupplyEfficiency / SupplyUplimit 的 AmmoStandard / AmmoSpecial；
///   * Replenish 内 player.GiveAmmoRel(null, num, num2, 0f)。
/// 两槽当前备弹占比 RelInPack 通过已编译的 GTFO interop 类型读取，不依赖 Fusion 类型。
/// </summary>
internal static class AmmoStationAdapter
{
    internal const string StationTypeName = "LEGACY.LegacyOverride.ResourceStations.AmmoStation";
    internal const string ReplenishMethodName = "Replenish";

    private static readonly object Gate = new();
    private static Type? stationType;
    private static MethodInfo? replenishMethod;
    private static bool defMembersResolved;
    private static bool dirty = true;
    private static bool assemblyLoadHooked;
    private static PropertyInfo? defProperty;
    private static PropertyInfo? efficiencyProperty;
    private static PropertyInfo? uplimitProperty;
    private static PropertyInfo? ammoStandardEfficiency;
    private static PropertyInfo? ammoSpecialEfficiency;
    private static PropertyInfo? ammoStandardUplimit;
    private static PropertyInfo? ammoSpecialUplimit;

    internal static bool Available
    {
        get
        {
            lock (Gate)
            {
                return stationType != null && replenishMethod != null && defMembersResolved;
            }
        }
    }

    /// <summary>是否值得重新扫描程序集：程序集加载事件置脏或显式重置后为真。</summary>
    internal static bool IsDirty
    {
        get
        {
            lock (Gate)
            {
                return dirty && stationType == null;
            }
        }
    }

    internal static Type? StationType
    {
        get
        {
            EnsureResolved();
            return stationType;
        }
    }

    internal static MethodBase? StationReplenishMethod
    {
        get
        {
            EnsureResolved();
            return replenishMethod;
        }
    }

    /// <summary>
    /// 订阅 AppDomain.AssemblyLoad，仅在新程序集加载时把“需要重新扫描”置脏，避免每帧扫描全部程序集。
    /// 卸载/重置时解除订阅。可重复调用。
    /// </summary>
    internal static void HookAssemblyLoad()
    {
        lock (Gate)
        {
            HookAssemblyLoadLocked();
        }
    }

    private static void HookAssemblyLoadLocked()
    {
        if (assemblyLoadHooked)
        {
            return;
        }

        assemblyLoadHooked = true;
        try
        {
            AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
        }
        catch
        {
            assemblyLoadHooked = false;
        }
    }

    /// <summary>解除 AssemblyLoad 订阅（模块卸载时）。</summary>
    internal static void UnhookAssemblyLoad()
    {
        lock (Gate)
        {
            if (!assemblyLoadHooked)
            {
                return;
            }

            assemblyLoadHooked = false;
            try
            {
                AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoad;
            }
            catch
            {
                // Best-effort.
            }
        }
    }

    private static void OnAssemblyLoad(object? sender, AssemblyLoadEventArgs args)
    {
        // Cheap: leave scanning to the main-thread retry. Only re-arm when the Fusion type is still missing.
        lock (Gate)
        {
            if (stationType == null)
            {
                dirty = true;
            }
        }
    }

    /// <summary>测试接缝：模拟“Fusion 程序集后加载”的置脏。</summary>
    internal static void MarkDirtyForTests()
    {
        lock (Gate)
        {
            if (stationType == null)
            {
                dirty = true;
            }
        }
    }

    /// <summary>
    /// 解析 Fusion 弹药站类型与方法；找不到时返回 false 且不抛异常。
    /// 负结果由 dirty 标记门控：只有首次探测、收到 AssemblyLoad 或显式置脏时才扫描全部程序集，
    /// 非 Fusion 档位后续调用只是读一个布尔值，不重复枚举程序集。
    /// </summary>
    internal static bool EnsureResolved()
    {
        lock (Gate)
        {
            if (stationType != null && replenishMethod != null)
            {
                return true;
            }

            if (!dirty)
            {
                return false;
            }

            dirty = false;
            HookAssemblyLoadLocked();
            try
            {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type? found;
                    try
                    {
                        found = assembly.GetType(StationTypeName, throwOnError: false, ignoreCase: false);
                    }
                    catch
                    {
                        found = null;
                    }

                    if (found != null)
                    {
                        stationType = found;
                        break;
                    }
                }

                if (stationType == null)
                {
                    return false;
                }

                replenishMethod = FindReplenish(stationType);
                if (replenishMethod == null)
                {
                    AmmoLog.WarnOnce("发现 Fusion 弹药站类型但没有 Replenish(PlayerAgent)，已跳过资源站适配。");
                    stationType = null;
                    return false;
                }

                ResolveDefMembersLocked();
                return true;
            }
            catch (Exception ex)
            {
                AmmoLog.WarnOnce("查找 Fusion 弹药站类型失败，已跳过资源站适配: " + ex.GetType().Name + ": " + ex.Message);
                stationType = null;
                replenishMethod = null;
                return false;
            }
        }
    }

    /// <summary>测试接缝：注入合成站类型（无需 Fusion DLL）。</summary>
    internal static void InjectForTests(Type? type)
    {
        lock (Gate)
        {
            stationType = type;
            replenishMethod = type == null ? null : FindReplenish(type);
            dirty = type == null;
            defMembersResolved = false;
            defProperty = null;
            efficiencyProperty = null;
            uplimitProperty = null;
            ammoStandardEfficiency = null;
            ammoSpecialEfficiency = null;
            ammoStandardUplimit = null;
            ammoSpecialUplimit = null;
            if (type != null)
            {
                ResolveDefMembersLocked();
            }
        }
    }

    internal static void ResetForTests()
    {
        ResetState();
    }

    /// <summary>清空解析缓存并由 dirty 重新允许一次全量扫描（安装/卸载内部使用）。</summary>
    internal static void ResetState()
    {
        lock (Gate)
        {
            stationType = null;
            replenishMethod = null;
            defMembersResolved = false;
            dirty = true;
            defProperty = null;
            efficiencyProperty = null;
            uplimitProperty = null;
            ammoStandardEfficiency = null;
            ammoSpecialEfficiency = null;
            ammoStandardUplimit = null;
            ammoSpecialUplimit = null;
        }
    }

    /// <summary>
    /// 读取站实例 def 上的四项配置值。测试可直接调用；字段/属性均可（按属性后字段查找）。
    /// </summary>
    internal static bool TryReadDefValues(
        object? stationInstance,
        out float efficiencyStandard,
        out float efficiencySpecial,
        out float uplimitStandard,
        out float uplimitSpecial)
    {
        efficiencyStandard = 0f;
        efficiencySpecial = 0f;
        uplimitStandard = 0f;
        uplimitSpecial = 0f;
        if (stationInstance == null)
        {
            return false;
        }

        try
        {
            lock (Gate)
            {
                if (!defMembersResolved)
                {
                    ResolveDefMembersLocked();
                }
            }

            var def = defProperty?.GetValue(stationInstance);
            var efficiency = def == null ? null : efficiencyProperty?.GetValue(def);
            var uplimit = def == null ? null : uplimitProperty?.GetValue(def);
            if (efficiency == null || uplimit == null)
            {
                return false;
            }

            efficiencyStandard = ToFloat(ammoStandardEfficiency?.GetValue(efficiency));
            efficiencySpecial = ToFloat(ammoSpecialEfficiency?.GetValue(efficiency));
            uplimitStandard = ToFloat(ammoStandardUplimit?.GetValue(uplimit));
            uplimitSpecial = ToFloat(ammoSpecialUplimit?.GetValue(uplimit));
            return true;
        }
        catch (Exception ex)
        {
            AmmoLog.WarnOnce("读取 Fusion 弹药站配置失败，本次不转补: " + ex.GetType().Name + ": " + ex.Message);
            return false;
        }
    }

    /// <summary>测试接缝：读取两槽 RelInPack；生产默认走 GTFO interop。</summary>
    internal static Func<PlayerAgent?, (float Standard, float Special)?> RelInPackReader = DefaultRelInPackReader;

    private static (float Standard, float Special)? DefaultRelInPackReader(PlayerAgent? player)
    {
        try
        {
            var owner = ReferenceEquals(player, null) ? null : player!.Owner;
            if (owner == null)
            {
                return null;
            }

            var backpack = PlayerBackpackManager.GetBackpack(owner);
            if (backpack == null)
            {
                return null;
            }

            var storage = backpack.AmmoStorage;
            if (storage == null)
            {
                return null;
            }

            var standard = storage.StandardAmmo;
            var special = storage.SpecialAmmo;
            if (standard == null || special == null)
            {
                return null;
            }

            return (standard.RelInPack, special.RelInPack);
        }
        catch (Exception ex)
        {
            AmmoLog.WarnOnce("读取本机弹药槽占比失败，本次不转补: " + ex.GetType().Name + ": " + ex.Message);
            return null;
        }
    }

    /// <summary>Replenish Prefix：在 Fusion 裁剪前记录快照。</summary>
    internal static AmmoStationTracker.Snapshot? BeginReplenish(object? stationInstance, PlayerAgent? player)
    {
        // ReferenceEquals: PlayerAgent derives from UnityEngine.Object and its overloaded null check
        // forces IL2CPP static initialization (throws before the runtime exists).
        if (stationInstance == null || ReferenceEquals(player, null))
        {
            return null;
        }

        try
        {
            if (!AmmoConfig.BalanceStation.Value)
            {
                return null;
            }

            // Only the local player's own two pools are balanced; never rewrite shares for another player.
            var owner = player!.Owner;
            if (owner == null || !owner.IsLocal)
            {
                return null;
            }

            int trace = AmmoLog.TryDiagnosticEvent();
            if (!TryReadDefValues(stationInstance, out var effStd, out var effSp, out var upStd, out var upSp))
            {
                if (trace != 0) AmmoLog.Trace(trace, $"station local skip=no-definition");
                return null;
            }

            var rel = RelInPackReader(player);
            if (!rel.HasValue)
            {
                if (trace != 0) AmmoLog.Trace(trace, $"station local skip=no-reserve");
                return null;
            }

            var context = new StationSupplyContext(effStd, effSp, upStd, upSp, rel.Value.Standard, rel.Value.Special);
            var snapshot = AmmoStationTracker.Push(stationInstance, context);
            if (trace != 0) AmmoLog.Trace(trace, $"station local snapshot={snapshot != null} efficiency={effStd:R}/{effSp:R} uplimit={upStd:R}/{upSp:R} reserve-rel={rel.Value.Standard:R}/{rel.Value.Special:R}");
            return snapshot;
        }
        catch (Exception ex)
        {
            AmmoLog.ErrorOnce("记录 Fusion 弹药站上下文失败: " + ex.GetType().Name + ": " + ex.Message);
            return null;
        }
    }

    /// <summary>GiveAmmoRel Prefix 询问待消费的资源站上下文；只取一条，不重复。</summary>
    internal static StationSupplyContext? TryTakeContext(PlayerAgent? receiver)
    {
        if (ReferenceEquals(receiver, null))
        {
            return null;
        }

        try
        {
            if (!AmmoConfig.BalanceStation.Value)
            {
                return null;
            }

            return TakePendingContext();
        }
        catch (Exception ex)
        {
            AmmoLog.ErrorOnce("取出 Fusion 弹药站上下文失败: " + ex.GetType().Name + ": " + ex.Message);
            return null;
        }
    }

    /// <summary>取出一条待消费的资源站上下文（不检查接收者，供内部与单测使用）。</summary>
    internal static StationSupplyContext? TakePendingContext()
    {
        var snapshot = AmmoStationTracker.Take(key: null, allowCrossKey: true);
        return snapshot?.Context;
    }

    /// <summary>
    /// 可选反射补丁：Fusion 弹药站存在时给它补上 Replenish 的 Prefix/Postfix/Finalizer；
    /// 不存在时返回 false（静默降级）。生产通过 <see cref="AmmoPatches.StationPatchInstaller"/> 调用，
    /// 测试可替换该接缝避免真实 Harmony 补丁。
    /// </summary>
    internal static bool TryInstallReplenishPatch(HarmonyLib.Harmony harmony)
    {
        if (harmony == null || !EnsureResolved())
        {
            return false;
        }

        var method = replenishMethod;
        if (method == null)
        {
            return false;
        }

        try
        {
            var prefix = new HarmonyLib.HarmonyMethod(typeof(AmmoStationPatches), nameof(AmmoStationPatches.ReplenishPrefix));
            var postfix = new HarmonyLib.HarmonyMethod(typeof(AmmoStationPatches), nameof(AmmoStationPatches.ReplenishPostfix));
            var finalizer = new HarmonyLib.HarmonyMethod(typeof(AmmoStationPatches), nameof(AmmoStationPatches.ReplenishFinalizer));
            harmony.Patch(method, prefix: prefix, postfix: postfix, finalizer: finalizer);
            return true;
        }
        catch (Exception ex)
        {
            AmmoLog.WarnOnce("给 Fusion 弹药站补丁失败，已仅保留接收端修复: " + ex.GetType().Name + ": " + ex.Message);
            return false;
        }
    }

    internal static void TryUninstallReplenishPatch(HarmonyLib.Harmony? harmony)
    {
        if (harmony == null)
        {
            return;
        }

        try
        {
            var method = replenishMethod;
            if (method != null)
            {
                harmony.Unpatch(method, HarmonyLib.HarmonyPatchType.All, harmony.Id);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private static MethodInfo? FindReplenish(Type type)
    {
        for (var current = type; current != null && current != typeof(object); current = current.BaseType)
        {
            foreach (var method in current.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (!string.Equals(method.Name, ReplenishMethodName, StringComparison.Ordinal))
                {
                    continue;
                }

                var parameters = method.GetParameters();
                if (parameters.Length == 1 &&
                    string.Equals(parameters[0].ParameterType.Name, "PlayerAgent", StringComparison.Ordinal))
                {
                    return method;
                }
            }
        }

        return null;
    }

    private static void ResolveDefMembersLocked()
    {
        defProperty = null;
        efficiencyProperty = null;
        uplimitProperty = null;
        ammoStandardEfficiency = null;
        ammoSpecialEfficiency = null;
        ammoStandardUplimit = null;
        ammoSpecialUplimit = null;
        defMembersResolved = false;
        try
        {
            var type = stationType;
            if (type == null)
            {
                return;
            }

            defProperty = FindProperty(type, "def");
            if (defProperty == null)
            {
                return;
            }

            var defType = defProperty.PropertyType;
            efficiencyProperty = FindProperty(defType, "SupplyEfficiency");
            uplimitProperty = FindProperty(defType, "SupplyUplimit");
            if (efficiencyProperty == null || uplimitProperty == null)
            {
                return;
            }

            ammoStandardEfficiency = FindProperty(efficiencyProperty.PropertyType, "AmmoStandard");
            ammoSpecialEfficiency = FindProperty(efficiencyProperty.PropertyType, "AmmoSpecial");
            ammoStandardUplimit = FindProperty(uplimitProperty.PropertyType, "AmmoStandard");
            ammoSpecialUplimit = FindProperty(uplimitProperty.PropertyType, "AmmoSpecial");
            defMembersResolved =
                ammoStandardEfficiency != null && ammoSpecialEfficiency != null &&
                ammoStandardUplimit != null && ammoSpecialUplimit != null;
            if (!defMembersResolved)
            {
                AmmoLog.WarnOnce("Fusion 弹药站定义结构不符合预期（缺少 SupplyEfficiency/SupplyUplimit 字段），已跳过资源站适配。");
            }
        }
        catch
        {
            defMembersResolved = false;
        }
    }

    private static float ToFloat(object? value)
    {
        if (value == null)
        {
            return float.NaN;
        }

        return Convert.ToSingle(value);
    }

    private static PropertyInfo? FindProperty(Type type, string name)
    {
        for (var current = type; current != null && current != typeof(object); current = current.BaseType)
        {
            try
            {
                var property = current.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (property != null)
                {
                    return property;
                }
            }
            catch
            {
                // Some IL2CPP wrappers throw on ambiguous metadata; fall through to the next base.
            }
        }

        return null;
    }
}
