using System;
using BepInEx.Configuration;

namespace HawCore.Ammo;

/// <summary>
/// 弹药补给修复子配置。章节、键名与说明均为简体中文；禁用模块时也会先绑定，保证仍可配置。
/// 所有项目读取 ConfigEntry 当前值，热重载由核心轮询刷新后立即生效。
/// </summary>
internal static class AmmoConfig
{
    internal const string Section = "弹药补给修复";

    internal static ConfigEntry<bool> BalanceStation { get; private set; } = null!;

    internal static ConfigEntry<bool> Diagnostic { get; private set; } = null!;

    internal static void Bind(ConfigFile config)
    {
        if (config == null)
        {
            throw new ArgumentNullException(nameof(config));
        }

        BalanceStation = config.Bind(
            Section,
            "平衡弹药站预裁剪",
            true,
            "修复 Fusion 地图的资源站（弹药站）在补给前按地图上限裁剪两槽补给量、导致被裁掉的部分丢失的问题："
            + "把某一槽因地图上限被裁掉的补给量转给另一槽，且不超过另一槽的地图上限。"
            + "仅限主机本人使用 LEGACY/Fusion 弹药站；客机不能恢复主机预裁剪丢失的份额。远端玩家及未安装对应资源站时不执行资源站修复；原版资源包本地接收修复不受影响。");

        Diagnostic = config.Bind(
            Section,
            "输出诊断日志",
            false,
            "开启后输出每次弹药平衡与资源站转补的明细（接收者、前后份额、临时上限与转补量），用于排查；默认关闭，每次启用模块最多记录 64 个本地事件（重启本模块可重新采样）。"
            + "错误与首次告警始终输出，不受此项影响。");
    }
}
