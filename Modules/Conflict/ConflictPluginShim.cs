using BepInEx.Configuration;
using BepInEx.Logging;

namespace TeamModVersions;

// HawCore 专用适配层（替代原 conflictmodlist/src/Plugin.cs 的静态字段）：
// 原工程其余生产源码按只读链接编译，仅通过这里的 Logger / ShowMatches / Id 与宿主交互。
internal static class Plugin
{
    internal const string ModName = "ConflictModList";
    internal const string Id = "HawChow.HawCore.ConflictModList";
    internal const string Version = "1.1.15";
    internal static ManualLogSource Logger = null!;
    internal static ConfigEntry<bool> ShowMatches = null!;
    internal static TeamVersionsDriver? Driver;
}
