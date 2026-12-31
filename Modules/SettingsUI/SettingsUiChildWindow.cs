using System;

namespace HawCore.SettingsUI;

/// <summary>
/// 设置入口可选前台子窗口状态机（纯逻辑，离线可测）。依赖模组通过
/// HawSettingsUi.SetEntryChildWindow 为入口附加 IsChildOpen/CloseChild 后，入口触发不再关闭 HawCore 设置面板；
/// 子窗口作为唯一前台接管输入与绘制期间父页保持全部导航/搜索/滚动状态，关闭当帧继续吞掉父页输入防止
/// Esc 或关闭点击穿透。回调/探针/关闭委托抛错一律隔离，父页保持可用，不进入永久锁定。
/// </summary>
internal sealed class SettingsUiChildWindowHost
{
    internal const int NoFrame = int.MinValue;

    internal enum SyncResult
    {
        None,
        StillOpen,
        JustClosed,
    }

    private SettingsUiCustomEntry? active;
    private int closedFrame = NoFrame;
    private bool foreground;
    private bool reportedProbeError;

    internal bool Foreground => foreground;
    internal SettingsUiCustomEntry? ActiveEntry => active;
    internal int ClosedFrame => closedFrame;

    internal static bool Supports(SettingsUiCustomEntry? entry)
        => entry != null && entry.IsChildOpen != null;

    /// <summary>执行入口回调；回调成功后若子窗口报告在前台则接管父页，返回 true。异常只记录不上抛。</summary>
    internal bool Launch(SettingsUiCustomEntry entry)
    {
        try
        {
            entry.OnActivate();
        }
        catch (Exception ex)
        {
            HawSettings.ReportError($"[HawCore] settings entry '{entry.Id}' activate failed: {ex.GetType().Name}: {ex.Message}");
        }
        if (!QueryOpen(entry))
        {
            active = null;
            foreground = false;
            return false;
        }
        active = entry;
        foreground = true;
        reportedProbeError = false;
        return true;
    }

    /// <summary>每帧查询子窗口是否仍打开；由打开变关闭的那一帧返回 JustClosed。</summary>
    internal SyncResult Sync(int frame)
    {
        if (!foreground && active == null) return SyncResult.None;
        var entry = active;
        if (entry != null && QueryOpen(entry))
        {
            foreground = true;
            return SyncResult.StillOpen;
        }
        active = null;
        foreground = false;
        closedFrame = frame;
        return SyncResult.JustClosed;
    }

    /// <summary>子窗口前台或刚关闭的那一帧，父页不得处理输入/绘制（防打开键、关闭点击与 Esc 穿透）。</summary>
    internal bool BlocksParentInput(int frame)
        => foreground || active != null || frame == closedFrame;

    /// <summary>父面板关闭（离开设置页、禁用/卸载、关闭按钮、异常收尾）时请求子窗口同步关闭；只调用一次且隔离异常。</summary>
    internal bool CloseChild()
    {
        var entry = active;
        active = null;
        foreground = false;
        closedFrame = NoFrame;
        reportedProbeError = false;
        if (entry == null) return false;
        var close = entry.CloseChild;
        if (close == null) return false;
        try
        {
            close();
            return true;
        }
        catch (Exception ex)
        {
            HawSettings.ReportError($"[HawCore] settings entry '{entry.Id}' child close failed: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    internal void Reset()
    {
        active = null;
        foreground = false;
        closedFrame = NoFrame;
        reportedProbeError = false;
    }

    private bool QueryOpen(SettingsUiCustomEntry entry)
    {
        var probe = entry.IsChildOpen;
        if (probe == null) return false;
        try
        {
            return probe();
        }
        catch (Exception ex)
        {
            if (!reportedProbeError)
            {
                reportedProbeError = true;
                HawSettings.ReportError($"[HawCore] settings entry '{entry.Id}' child state failed: {ex.GetType().Name}: {ex.Message}");
            }
            return false;
        }
    }
}
