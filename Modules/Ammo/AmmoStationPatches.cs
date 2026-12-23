using System;
using Player;

namespace HawCore.Ammo;

/// <summary>
/// 可选反射补丁到 Fusion 的 LEGACY.LegacyOverride.ResourceStations.AmmoStation.Replenish：
/// Prefix 在 Fusion 按 SupplyUplimit/SupplyEfficiency 预裁剪之前记录快照；
/// Postfix/Finalizer 在本次调用未消费快照（例如取消/抛出）时归还，避免残留到下一次补给。
/// 只补 Replenish 一个方法，不引用 Fusion 编译期类型。
/// </summary>
internal static class AmmoStationPatches
{
    public static void ReplenishPrefix(object __instance, PlayerAgent __0, out AmmoStationTracker.Snapshot? __state)
    {
        __state = null;
        try
        {
            __state = AmmoStationAdapter.BeginReplenish(__instance, __0);
        }
        catch (Exception ex)
        {
            AmmoLog.ErrorOnce("Replenish prefix failed: " + ex.GetType().Name + ": " + ex.Message);
            __state = null;
        }
    }

    public static void ReplenishPostfix(AmmoStationTracker.Snapshot? __state)
    {
        // If the snapshot was already consumed by GiveAmmoRel it is a no-op; if not (early return,
        // exception, skipped native call) releasing here prevents it from leaking into the next use.
        AmmoStationTracker.Release(__state);
    }

    public static Exception? ReplenishFinalizer(Exception? __exception, AmmoStationTracker.Snapshot? __state)
    {
        AmmoStationTracker.Release(__state);
        return __exception;
    }
}
