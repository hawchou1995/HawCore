namespace TeamModVersions;

/// <summary>
/// 对照面板开关状态机（模块 Enabled 即时生效）。
/// 只控制对照面板本身：入口按钮、面板显示与输入拦截。
/// 大厅网络 HUD、探针回声与版本清单互报不属于这个状态机：驱动对它们的调用始终无条件执行，
/// 不读取 Enabled 或本状态的任何属性（由真实调用路径与源码闸门共同验证）。
/// </summary>
public sealed class ConflictPanelToggle
{
    private bool enabled = true;

    public bool Enabled => enabled;
    public bool PanelOpen { get; private set; }

    /// <summary>玩家栏里的「模组对照」入口是否可见/可点。</summary>
    public bool EntryVisible => enabled;

    /// <summary>是否处理面板自己的按键、鼠标、滚轮与大厅按压拦截。</summary>
    public bool InputActive => enabled;

    public bool CanOpen(ulong player) => enabled && player != 0;

    public bool Open(ulong player)
    {
        if (!CanOpen(player)) return false;
        PanelOpen = true;
        return true;
    }

    public void Close() => PanelOpen = false;

    public void SetEnabled(bool value)
    {
        enabled = value;
        if (!value) PanelOpen = false;
    }

    /// <summary>面板打开并按住自身区域，或仍持有刚关闭那一次按压时才拦截大厅输入。</summary>
    public bool SuppressLobbyPress(bool panelHeld, bool railHeld, bool ownedPressArmed)
        => enabled && ((PanelOpen && (panelHeld || railHeld)) || ownedPressArmed);
}
