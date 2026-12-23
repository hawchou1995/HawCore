namespace TeamModVersions;

/// <summary>显示开关的配置节、键名与默认值；全部为简体中文。ConflictHost 绑定与测试共用同一组常量。</summary>
public static class ConflictDisplayOptions
{
    public const string Section = "显示选项";
    public const string ShowMatchingModsKey = "显示版本一致的模组";
    public const bool ShowMatchingModsDefault = false;
    public const string ShowMatchingModsDescription =
        "默认隐藏全队已加载且版本一致的模组。开启后，在版本差异表末尾单独显示这些模组。此项只影响本机显示，不影响互报与网络状态。";

    // 旧版英文配置键（只读识别，不在新配置中重写）。
    public const string LegacySection = "Display";
    public const string LegacyShowMatchingModsKey = "ShowMatchingMods";
}
