using System;
using UnityEngine;

namespace HawCore.Ammo;

/// <summary>
/// 主线程重试器：Fusion 地图程序集可能晚于 HawCore 加载，或在切图后才被注入。
/// 低开销策略：只在 <see cref="AmmoStationAdapter.IsDirty"/> 为真（首次探测、AssemblyLoad 置脏或显式重置）
/// 时才调用一次可选反射补丁安装；非 Fusion 档位一轮探测后不再扫描程序集，仅每 0.5 秒读一个布尔值。
/// 卸载/禁用时由注册器销毁并从 <see cref="AmmoStationAdapter.UnhookAssemblyLoad"/> 解除订阅。
/// </summary>
public sealed class AmmoStationPatchDriver : MonoBehaviour
{
    private float nextCheckAt;

    public AmmoStationPatchDriver(IntPtr pointer) : base(pointer)
    {
    }

    private void Update()
    {
        try
        {
            if (AmmoPatches.StationPatched)
            {
                return;
            }

            float now = Time.unscaledTime;
            if (now < nextCheckAt)
            {
                return;
            }

            nextCheckAt = now + 0.5f;

            // Cheap gate first: after the first negative probe (and without new assemblies) this
            // does not enumerate GetAssemblies at all.
            if (!AmmoStationAdapter.IsDirty)
            {
                return;
            }

            AmmoPatches.TryEnsureStationPatched("主线程重试");
        }
        catch (Exception ex)
        {
            AmmoLog.WarnOnce("弹药站重试器异常: " + ex.GetType().Name + ": " + ex.Message);
        }
    }
}
