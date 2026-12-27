namespace TeamModVersions;

/// <summary>显示开关的配置节、键名与默认值；全部为简体中文。ConflictHost 绑定与测试共用同一组常量。</summary>
public static class ConflictDisplayOptions
{
    public const string Section = "显示选项";
    public const string ShowMatchingModsKey = "显示版本一致的模组";
    public const bool ShowMatchingModsDefault = false;
    public const string ShowMatchingModsDescription =
        "默认只显示已同步清单确认的版本或加载差异；启用则在差异后显示版本一致、版本未知和单份清单明细。未同步者不参与比较。本设置只影响本地显示，不影响互报或网络状态";

    // 旧版英文配置键（只读识别，不在新配置中重写）。
    public const string LegacySection = "Display";
    public const string LegacyShowMatchingModsKey = "ShowMatchingMods";
}
