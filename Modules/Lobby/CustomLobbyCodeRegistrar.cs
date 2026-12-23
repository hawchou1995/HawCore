using CustomLobbyCode;

namespace HawCore.Modules.Lobby;

// Task 19 · CustomLobbyCode (default enabled). The module master switch is the global
// [模组管理] 启用模组 entry; the rich template/menu options live in the Chinese companion file
// CustomLobbyCode.settings.cfg. Disabled means no Harmony hooks, no pump and no copy service.
public sealed class CustomLobbyCodeRegistrar : IHawModule
{
    public void Register()
    {
        var module = HawSettings.Register(
            "CustomLobbyCode",
            "自定义大厅码",
            "便捷功能",
            "把游戏原生“复制大厅 ID”按钮写入剪贴板的内容改成自定义模板，并可自定义菜单按钮文字、富文本与粘贴大厅主名；关闭时恢复原版按钮行为。",
            true,
            false);

        if (Plugin.IsBoundTo(module)) return;
        var adapter = Plugin.Bind(module);

        if (module.Active) adapter.Load();
        module.EnabledChanged += enabled =>
        {
            if (enabled) adapter.Load();
            else adapter.Unload();
        };
        HawSettings.OnUnload(adapter.Shutdown);
    }
}
