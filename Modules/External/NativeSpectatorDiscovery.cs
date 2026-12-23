using System;
using System.Collections;
using System.IO;
using System.Reflection;
using BepInEx.Configuration;

namespace HawCore.External;

/// <summary>
/// 精准定位已加载的 NativeSpectator 核心插件（GUID HawChow.NativeSpectator.Core）已绑定（ForgeCore.Settings.Adopt）
/// 的那一个 ConfigFile。只认 BepInEx 链加载器为这个 GUID 建立的插件实例的 Config 属性，并校验它指向
/// BepInEx/config/HawChow.NativeSpectator.Core.cfg（与 ForgeCore.Settings.PathOf 规则一致）；
/// 不新建 ConfigFile、不连接普通 ForgeCore（NAinfini.ForgeCore）或其他插件的配置。
/// </summary>
internal static class NativeSpectatorDiscovery
{
    internal const string PluginGuid = "HawChow.NativeSpectator.Core";
    private const string ChainloaderTypeName = "BepInEx.Unity.IL2CPP.IL2CPPChainloader";

    // 测试钩子：不依赖 Unity/IL2CPP 链加载器即可隔离验证。
    internal static Func<ConfigFile?>? LoadedConfigProbe;
    internal static Func<string?>? ConfigDirectoryProbe;

    internal static string? ConfigDirectory
    {
        get
        {
            var probe = ConfigDirectoryProbe;
            if (probe != null)
            {
                return probe();
            }

            try
            {
                return BepInEx.Paths.ConfigPath;
            }
            catch
            {
                return null;
            }
        }
    }

    internal static ConfigFile? FindBoundConfig()
    {
        var probe = LoadedConfigProbe;
        if (probe != null)
        {
            return ValidateConfigPath(probe());
        }

        try
        {
            var info = FindPluginInfo();
            if (info == null)
            {
                return null;
            }

            var instance = GetProperty(info, "Instance");
            if (instance == null)
            {
                return null;
            }

            var config = GetProperty(instance, "Config") as ConfigFile;
            return ValidateConfigPath(config);
        }
        catch
        {
            // 链加载器尚未就绪或反射结构不符时保持未连接状态，由低频轮询再次尝试。
            return null;
        }
    }

    internal static bool IsPluginPresent()
    {
        if (LoadedConfigProbe != null)
        {
            return LoadedConfigProbe() != null;
        }

        try
        {
            return FindPluginInfo() != null;
        }
        catch
        {
            return false;
        }
    }

    internal static ConfigFile? ValidateConfigPath(ConfigFile? config)
    {
        if (config == null)
        {
            return null;
        }

        string directory = ConfigDirectory ?? string.Empty;
        if (string.IsNullOrWhiteSpace(directory))
        {
            return null;
        }

        string actualPath;
        string expectedPath;
        try
        {
            actualPath = Path.GetFullPath(config.ConfigFilePath);
            expectedPath = Path.GetFullPath(Path.Combine(directory, PluginGuid + ".cfg"));
        }
        catch
        {
            return null;
        }

        if (!string.Equals(actualPath, expectedPath, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return config;
    }

    // 读取 BepInEx 链加载器 Plugins 字典里本 GUID 的 PluginInfo（仅本 GUID，不遍历其他模组）。
    private static object? FindPluginInfo()
    {
        var chainloader = FindChainloaderInstance();
        if (chainloader == null)
        {
            return null;
        }

        var plugins = chainloader.GetType().GetProperty("Plugins", BindingFlags.Public | BindingFlags.Instance)?.GetValue(chainloader);
        if (plugins is IDictionary dictionary)
        {
            if (!dictionary.Contains(PluginGuid))
            {
                return null;
            }

            return dictionary[PluginGuid];
        }

        if (plugins != null)
        {
            var indexer = plugins.GetType().GetProperty("Item", new[] { typeof(string) });
            var keyProperty = plugins.GetType().GetProperty("Keys");
            if (indexer == null || keyProperty?.GetValue(plugins) is not IEnumerable keys)
            {
                return null;
            }

            foreach (var key in keys)
            {
                if (key is string text && string.Equals(text, PluginGuid, StringComparison.Ordinal))
                {
                    return indexer.GetValue(plugins, new object[] { text });
                }
            }
        }

        return null;
    }

    internal static object? FindChainloaderInstance()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            string? name;
            try
            {
                name = assembly.GetName().Name;
            }
            catch
            {
                continue;
            }

            if (!string.Equals(name, "BepInEx.Unity.IL2CPP", StringComparison.Ordinal))
            {
                continue;
            }

            Type? type;
            try
            {
                type = assembly.GetType(ChainloaderTypeName, false);
            }
            catch
            {
                continue;
            }

            var property = type?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
            if (property == null)
            {
                continue;
            }

            try
            {
                return property.GetValue(null);
            }
            catch
            {
                return null;
            }
        }

        return null;
    }

    // 订阅链加载器 Finished（全部插件加载结束），可用时用于加载结束后立即连接；失败时由低频轮询兜底。
    internal static IDisposable? HookFinished(Action callback)
    {
        if (LoadedConfigProbe != null)
        {
            return null;
        }

        try
        {
            var chainloader = FindChainloaderInstance();
            if (chainloader == null)
            {
                return null;
            }

            var ev = chainloader.GetType().GetEvent("Finished", BindingFlags.Public | BindingFlags.Instance);
            if (ev?.EventHandlerType == null || callback.Target == null)
            {
                return null;
            }

            var handler = Delegate.CreateDelegate(ev.EventHandlerType, callback.Target, callback.Method, false);
            if (handler == null)
            {
                return null;
            }

            ev.AddEventHandler(chainloader, handler);
            return new EventSubscription(chainloader, ev, handler);
        }
        catch
        {
            return null;
        }
    }

    private static object? GetProperty(object target, string name)
    {
        var property = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        return property?.GetValue(target);
    }

    private sealed class EventSubscription : IDisposable
    {
        private object? target;
        private readonly EventInfo ev;
        private readonly Delegate handler;

        internal EventSubscription(object target, EventInfo ev, Delegate handler)
        {
            this.target = target;
            this.ev = ev;
            this.handler = handler;
        }

        public void Dispose()
        {
            var current = target;
            target = null;
            if (current == null)
            {
                return;
            }

            try
            {
                ev.RemoveEventHandler(current, handler);
            }
            catch
            {
                // 卸载时移除失败不影响其他清理。
            }
        }
    }
}
