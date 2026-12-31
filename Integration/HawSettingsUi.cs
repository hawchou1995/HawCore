using System;
using HawCore.SettingsUI;

namespace HawCore;

/// <summary>
/// 依赖模组开放设置扩展入口（不改动六参 HawSettings.Register 与 HawModule 反射契约）。
/// 全部方法名唯一、参数均为 BCL 类型（string/int/Action/string[]/bool），支持直接调用或纯反射调用（无需编译期引用 HawCore）。
/// 面板打开期间每秒自动刷新目录快照，运行中注册/注销最多 1 秒内反映到界面。
///
/// 用法示例（编译期引用 HawCore）：
///   HawSettingsUi.RegisterCategory("PerProfile", "档位配置", 12, "按当前游戏档位独立设置");
///   HawSettingsUi.RegisterEntry("MyMod.PerProfileEditor", "PerProfile", "当前档位编辑", "修改当前档位的独立参数", "打开编辑器",
///       () => MyEditorWindow.Open(), new[] { "profile", "档位", "dangwei" });
///   HawSettingsUi.SetEntryChildWindow("MyMod.PerProfileEditor", () => MyEditorWindow.IsOpen, MyEditorWindow.Close);
///   HawSettingsUi.RegisterSearchField("MyMod", "Combat", "RecoilScale", "后坐力倍率", new[] { "recoil", "后坐" });
///
/// 纯反射用法（与 KillFeed/NativeSpectator 的 HawCore 桥相同模式）：
///   var asm = typeof(HawSettings).Assembly; // 或 AppDomain.CurrentDomain 找 "HawCore"
///   var api = asm.GetType("HawCore.HawSettingsUi", true);
///   api.GetMethod("RegisterCategory").Invoke(null, new object[] { "PerProfile", "档位配置", 12, "按档位设置" });
///   api.GetMethod("RegisterEntry").Invoke(null, new object[] { "MyMod.Entry", "PerProfile", "当前档位编辑", "说明", "打开", (Action)(() => OpenEditor()), new[] { "profile" } });
/// </summary>
// This API adds categories and entries inside the single HawCore Mod Settings panel; never creates a native sidebar button.
public static class HawSettingsUi
{
    /// <summary>
    /// 注册或更新一个分类（键唯一，不区分大小写归并仅限内置 QOL→便捷功能，其余 Ordinal 精确匹配）。
    /// key：分类键；模组用原六参 HawSettings.Register(..., category: key, ...) 即归入本分类，英文 key 也能显示中文 label。
    /// label：分类显示名（空白回退 canonical key）。order：排序权重（内置：便捷功能 0、辅助 1、修复 2、视觉 3、界面 4，默认自定义区间 50）。
    /// description：分类说明（显示在分类卡片/摘要元数据）。返回 true 表示新建，false 表示同 key 已存在并已更新。
    /// 分类下至少有一个模组或设置入口时出现在分类列表中。
    /// </summary>
    public static bool RegisterCategory(string key, string label, int order, string description)
        => SettingsUiCustomRegistry.RegisterCategory(key, label, order, description);

    /// <summary>注销自定义分类覆盖；分类键不存在时返回 false。不影响已注册的 HawModule。</summary>
    public static bool UnregisterCategory(string key)
        => SettingsUiCustomRegistry.UnregisterCategory(key);

    /// <summary>
    /// 注册或更新一个设置入口（无需先走六参 Register、不创建配置文件、不带总开关）。
    /// 入口默认显示在 categoryKey 分类列表顶部；当 id 为“模块 ID + .editor”且与模块同分类时，分类页与模块详情页会把它联排到模块行/总开关旁。也可被全局搜索命中（标题+searchTerms→标题范围，描述→描述范围，Id→Key 范围，分类名→模组范围）。
    /// 点击入口会先关闭 HawCore 模态面板并恢复原生输入，再执行 onActivate（适合打开模组自己的编辑器窗口）；onActivate 异常被隔离并记入 HawSettings.Errors。
    /// actionLabel：右侧按钮文案（空白回退“打开”）；searchTerms：附加搜索关键词（可传 null）。同 id 重复调用原位更新，返回 true 表示新建。
    /// </summary>
    public static bool RegisterEntry(string id, string categoryKey, string label, string description, string actionLabel, Action onActivate, string[]? searchTerms)
        => SettingsUiCustomRegistry.RegisterEntry(id, categoryKey, label, description, actionLabel, onActivate, searchTerms);

    /// <summary>注销指定 id 的设置入口；不存在时返回 false。</summary>
    public static bool UnregisterEntry(string id)
        => SettingsUiCustomRegistry.UnregisterEntry(id);

    /// <summary>
    /// 可选：为已注册的设置入口附加前台子窗口契约（例如打开模组自己的编辑器窗口）。
    /// 入口触发后先执行原 onActivate；若随后 isOpen() 返回 true，HawCore 设置面板保持打开并保留当前分类、模组详情、
    /// 搜索内容、范围选中与滚动位置，子窗口作为唯一前台接管输入与绘制；父页在子窗口期间不处理输入、不覆盖子窗口。
    /// 子窗口打开期间关闭 HawCore 面板（离开设置页、卸载、关闭按钮、异常收尾）会调用 close() 请求子窗口同步关闭，异常隔离。
    /// isOpen 返回 false 或回调/查询抛错时父页保持可用，不进入前台锁定。isOpen 传 null 解除绑定，恢复默认“先关面板再回调”。
    /// 只影响该 id 的入口，不改变其他 RegisterEntry 的签名、二进制和默认关闭行为。
    /// </summary>
    public static bool SetEntryChildWindow(string id, Func<bool>? isOpen, Action? close)
        => SettingsUiCustomRegistry.SetEntryChildWindow(id, isOpen, close);

    /// <summary>
    /// 为模块的某个真实配置字段注册中文标题覆盖与附加搜索关键词（与 Config.Bind / HawSettings.Register 调用先后顺序无关）。
    /// moduleId：六参 Register 的 id；section/key：ConfigFile 中的节名与键名（界面里主开关键不显示，勿用于主开关）。
    /// label：非空白时覆盖该字段默认显示名（用于 HawChinese 未收录的英文键），空白则保留原显示名。
    /// searchTerms：附加搜索关键词，在搜索框勾选“标题”范围时可命中（不区分大小写），可跨多次调用累积合并、自动去重。
    /// 字段在普通详情页和搜索结果页均保持原生真实编辑/保存/回滚链路。返回 true 表示该字段首次注册。
    /// </summary>
    public static bool RegisterSearchField(string moduleId, string section, string key, string label, string[]? searchTerms)
        => SettingsUiCustomRegistry.RegisterSearchField(moduleId, section, key, label, searchTerms);

    /// <summary>清除指定字段的自定义标题与搜索关键词，恢复默认本地化标题；不存在时返回 false。</summary>
    public static bool UnregisterSearchField(string moduleId, string section, string key)
        => SettingsUiCustomRegistry.UnregisterSearchField(moduleId, section, key);
}
