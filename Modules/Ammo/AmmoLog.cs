using System;
using System.Collections.Generic;
using BepInEx.Logging;

namespace HawCore.Ammo;

/// <summary>
/// 弹药模块日志。诊断日志默认关闭；错误与首次出现的告警始终输出，同一消息只输出一次，
/// 避免逐帧/逐发刷屏。任何日志调用都不向调用方抛出异常。
/// </summary>
internal static class AmmoLog
{
    private static readonly object Gate = new();
    private static readonly HashSet<string> SeenErrors = new();
    private static readonly HashSet<string> SeenWarnings = new();
    private static ManualLogSource? source;

    internal static void Attach(ManualLogSource? log)
    {
        lock (Gate)
        {
            source = log;
        }
    }

    internal static void Detach()
    {
        lock (Gate)
        {
            source = null;
            SeenErrors.Clear();
            SeenWarnings.Clear();
        }
    }

    internal static void Info(string message)
    {
        try
        {
            Current?.LogInfo(message);
        }
        catch
        {
            // Logging must never break the native call.
        }
    }

    internal static void Debug(string message)
    {
        try
        {
            if (AmmoConfig.Diagnostic.Value)
            {
                Current?.LogInfo("[诊断] " + message);
            }
        }
        catch
        {
            // Diagnostic logging is best-effort.
        }
    }

    internal static void WarnOnce(string message)
    {
        bool first;
        lock (Gate)
        {
            first = SeenWarnings.Add(message);
        }

        if (!first)
        {
            return;
        }

        try
        {
            Current?.LogWarning(message);
        }
        catch
        {
            // Ignore logging failures.
        }
    }

    internal static void ErrorOnce(string message)
    {
        bool first;
        lock (Gate)
        {
            first = SeenErrors.Add(message);
        }

        if (!first)
        {
            return;
        }

        try
        {
            Current?.LogError(message);
        }
        catch
        {
            // Ignore logging failures.
        }
    }

    private static ManualLogSource? Current
    {
        get
        {
            lock (Gate)
            {
                return source ??= Logger.CreateLogSource("HawCore.ReceiveAmmoGiveFix");
            }
        }
    }
}
