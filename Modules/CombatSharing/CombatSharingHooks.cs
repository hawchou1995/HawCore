using System;

namespace HawCore;

// 面板可选的 UI/评分设置接线：面板加载自定义评分文件后把同一辅助判定提供给共享账本，
// 不改变任何采集/协议路径；HawCore 单独运行时使用配置键的默认判定。
public static class CombatSharingHooks
{
    public static void SetSupportToolResolver(Func<string, bool> resolver)
    {
        HawChow.GTFOCombatPanel.Plugin.SetSupportToolOverride(resolver);
    }

    public static void ClearSupportToolResolver()
    {
        HawChow.GTFOCombatPanel.Plugin.SetSupportToolOverride(null);
    }
}
