using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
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
    private static readonly AmmoDiagnosticBudget DiagnosticBudget = new(64);
    internal static bool DiagnosticEnabled
    {
        get { try { return AmmoConfig.Diagnostic?.Value == true; } catch { return false; } }
    }
    internal static int TryDiagnosticEvent() => DiagnosticBudget.Take(DiagnosticEnabled);
    // Construct message only inside event != 0 branches.
    internal static void Trace(int eventId, FormattableString message)
    {
        if (DiagnosticEnabled) AmmoDiagnosticBudget.Write(eventId, message, Debug);
    }

    internal static void Attach(ManualLogSource? log)
    {
        lock (Gate)
        {
            source = log;
            DiagnosticBudget.Reset();
        }
    }

    internal static void Detach()
    {
        lock (Gate)
        {
            source = null;
            DiagnosticBudget.Reset();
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

/// <summary>Install-bounded local event identifiers, enabled only by explicit opt-in.</summary>
internal sealed class AmmoDiagnosticBudget
{
    private readonly int limit;
    private int used;
    internal AmmoDiagnosticBudget(int limit) => this.limit = Math.Max(0, limit);
    internal int Take(bool enabled)
    {
        if (!enabled) return 0;
        while (true)
        {
            int old = Volatile.Read(ref used);
            if (old >= limit) return 0;
            if (Interlocked.CompareExchange(ref used, old + 1, old) == old) return old + 1;
        }
    }
    internal void Reset() => Interlocked.Exchange(ref used, 0);
    internal static void Write(int eventId, FormattableString message, Action<string> sink)
    {
        if (eventId <= 0) return;
        try { sink($"event={eventId} " + message.ToString(CultureInfo.InvariantCulture)); }
        catch { /* Diagnostics cannot change gameplay or cleanup. */ }
    }
}
