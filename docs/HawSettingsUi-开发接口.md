# HawSettingsUi 开发接口说明（依赖模组接入）

本文面向依赖 HawCore 的第三方模组，说明如何在**不修改 HawCore 本体、不引用 internal 成员**的前提下，通过公开的 `HawCore.HawSettingsUi` 与原有六参 `HawCore.HawSettings.Register` 扩展设置页。

> 版本说明：当前源码工程版本为 **1.3.29**（`HawCore.csproj`）。`HawSettingsUi` 等扩展接口自 **1.1.9** 起随包发布，旧版已发布的 1.1.8 不包含这些 API。接入前请确认目标 `HawCore.dll` 版本不低于 1.1.9，且其中存在 `HawCore.HawSettingsUi` 类型。

## 1. 硬依赖

- 编译期需要引用 **`HawCore.dll`**（仅公开类型：`HawCore.HawSettings`、`HawCore.HawModule`、`HawCore.HawSettingsUi`）。
- 配置字段通过 `HawModule.Config.Bind(...)` 绑定时，需要引用 BepInEx 的 **`BepInEx.Core.dll`**（`BepInEx.Configuration`）。
- 运行时由游戏侧 BepInEx 加载 HawCore 插件；你的模组 DLL 放在同一 BepInEx 插件目录即可，无需修改 HawCore 源码、无需 `InternalsVisibleTo`、不使用任何 `internal` 类型或成员。
- 原有契约保持不变：`HawSettings.Register` 仍只有唯一一个公开静态六参签名 `(string id, string name, string category, string description, bool defaultEnabled, bool restartRequired = true)`；新增扩展入口集中在 `HawSettingsUi`，每个方法名唯一、参数均为 BCL 基础类型/委托/数组，便于直接调用或纯反射调用。

## 2. 完整 C# 接入示例（编译期引用 HawCore.dll）

```csharp
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HawCore;

namespace MyMod
{
    /// <summary>依赖模组侧设置接入示例：只使用 HawCore 公开 API，不改核心、不用 internal。</summary>
    internal static class MyModSettingsBridge
    {
        private static HawModule? module;
        private static bool registered;

        internal static void Register()
        {
            if (registered) return;
            registered = true;

            // 1) 注册（或更新）自定义分类：键唯一，order 越小越靠前，英文 key 也能显示中文 label。
            HawSettingsUi.RegisterCategory(
                key: "PerProfile",
                label: "档位配置",
                order: 12,
                description: "按当前游戏档位独立设置");

            // 2) 注册一个设置入口：显示在分类页顶部，也可被全局搜索命中。
            //    点击时先关闭 HawCore 模态面板并恢复原生输入，再执行 onActivate；回调异常会被隔离并记入 HawSettings.Errors。
            //    searchTerms 可传 null；actionLabel 空白回退“打开”；同 id 重复注册原位更新并返回 false。
            HawSettingsUi.RegisterEntry(
                id: "MyMod.PerProfileEditor",
                categoryKey: "PerProfile",
                label: "当前档位编辑",
                description: "修改当前档位的独立参数",
                actionLabel: "打开编辑器",
                onActivate: () => MyPerProfileEditor.Open(),
                searchTerms: new[] { "profile", "档位", "dangwei" });

            // 3) 原有六参 Register 不变；category 填上面注册的分类 key，即归入该分类。
            module = HawSettings.Register(
                id: "MyMod",
                name: "我的模组",
                category: "PerProfile",
                description: "演示设置页开放接口接入",
                defaultEnabled: true,
                restartRequired: false);

            // 4) 正常绑定真实配置字段（走原有 ConfigFile 持久化与热更新链路）。
            ConfigEntry<float> recoil = module.Config.Bind(
                section: "Combat",
                key: "RecoilScale",
                defaultValue: 1.25f,
                description: "后坐力缩放系数说明。");
            ConfigEntry<bool> enabled = module.Config.Bind(
                section: "Combat",
                key: "ShowHud",
                defaultValue: true,
                description: "显示界面提示。");

            // 5) 为真实配置字段注册中文标题覆盖与附加搜索关键词（与 Config.Bind 调用先后无关）。
            //    关键词只在搜索框“标题”范围命中，不泄漏到描述/Key 范围；重复注册会累积合并并忽略大小写去重。
            HawSettingsUi.RegisterSearchField(
                moduleId: "MyMod",
                section: "Combat",
                key: "RecoilScale",
                label: "后坐力倍率",
                searchTerms: new[] { "recoil", "后坐", "hs" });

            // 6) 可选：在模组卸载/关闭时清理注册项（HawSettings.Shutdown 与 ResetForTests 也会统一清理）。
            HawSettings.OnUnload(() =>
            {
                HawSettingsUi.UnregisterSearchField("MyMod", "Combat", "RecoilScale");
                HawSettingsUi.UnregisterEntry("MyMod.PerProfileEditor");
                HawSettingsUi.UnregisterCategory("PerProfile");
                registered = false;
            });

            _ = recoil;
            _ = enabled;
        }
    }

    internal static class MyPerProfileEditor
    {
        internal static void Open()
        {
            // 在这里打开你自己的编辑器窗口。
        }
    }
}
```

## 3. 纯反射接入示例（不编译期引用 HawCore）

适用于不便引用 `HawCore.dll` 的模组（回调仍是 BCL `Action`）：

```csharp
using System;

internal static class MyModReflectionBridge
{
    internal static void RegisterByReflection()
    {
        var api = Type.GetType("HawCore.HawSettingsUi, HawCore", throwOnError: true)!;

        api.GetMethod("RegisterCategory")!.Invoke(null, new object[]
        {
            "PerProfile", "档位配置", 12, "按当前游戏档位独立设置"
        });

        api.GetMethod("RegisterEntry")!.Invoke(null, new object[]
        {
            "MyMod.PerProfileEditor", "PerProfile", "当前档位编辑", "修改当前档位的独立参数", "打开编辑器",
            (Action)(() => { /* 打开编辑器 */ }), new[] { "profile", "档位" }
        });

        api.GetMethod("RegisterSearchField")!.Invoke(null, new object[]
        {
            "MyMod", "Combat", "RecoilScale", "后坐力倍率", new[] { "recoil", "后坐", "hs" }
        });
    }
}
```

## 4. 开放接口清单

| 方法 | 作用 | 返回值 |
| --- | --- | --- |
| `RegisterCategory(key, label, order, description)` | 注册或更新分类元数据；`QOL` 归并到内置 `便捷功能` | 新建 `true`；同 key 已存在并更新 `false` |
| `UnregisterCategory(key)` | 注销自定义分类覆盖 | 存在并删除 `true` |
| `RegisterEntry(id, categoryKey, label, description, actionLabel, onActivate, searchTerms)` | 注册/更新设置入口（不创建配置文件、不带总开关） | 新建 `true`；原位更新 `false` |
| `UnregisterEntry(id)` | 注销设置入口 | 存在并删除 `true` |
| `SetEntryChildWindow(id, isOpen, close)` | 1.3.29 起可选：为入口附加前台子窗口契约，打开时保持设置面板与原导航/搜索/滚动状态；`isOpen` 传 null 解除绑定恢复默认行为 | 入口存在并更新 `true`；不存在 `false` |
| `RegisterSearchField(moduleId, section, key, label, searchTerms)` | 为真实配置字段注册标题覆盖与搜索关键词（与 `Config.Bind` 顺序无关） | 首次注册 `true`；已存在并合并更新 `false` |
| `UnregisterSearchField(moduleId, section, key)` | 清除字段自定义标题与关键词 | 存在并删除 `true` |

模块编辑入口联排约定（1.3.26 起）：若入口 `id` 恰为“模块 ID + `.editor`”，且入口分类与该模块分类相同，分类页会把该入口从顶部移到对应模组行旁（宽窗口与总开关同行显示为独立按钮，窄窗口紧贴模组行正下方），模组详情页总开关附近也会显示同一入口按钮。点击仍复用 `CustomEntry` 的关闭后回调流程；普通未绑定入口、模块未安装/不可见时的入口回退和搜索命中保持不变。

搜索范围对应关系：

- 设置入口：分类标签 → “模组”范围；标题 + `searchTerms` → “标题”范围；描述 → “描述”范围；入口 `Id` → “Key”范围。
- 配置字段：自定义标题 + `searchTerms` 仅在“标题”范围命中；字段仍走原真实编辑/保存/回滚链路，不会替换为伪字段。

## 5. 约束与注意事项

- 分类 key、入口 id、搜索字段 key 不能为空、不能含首尾空白或控制字符，否则抛出 `ArgumentException`。
- 内置分类及默认排序：`便捷功能 0`、`辅助 1`、`修复 2`、`视觉 3`、`界面 4`，未显式注册的其它分类默认 `50`，`其他 90`、`未分类 100`。
- `RegisterSearchField` 不要用于模组主开关键（主开关只在模组列表以快捷开关呈现，详情页不显示该字段）。
- 入口 `onActivate` 默认在面板关闭并恢复原生输入后执行；若通过 1.3.29 的 `SetEntryChildWindow` 附加了前台子窗口且回调后 `isOpen()` 为真，面板保持打开并暂停父页输入/绘制，关闭子窗口后回到原位置。
- 面板打开期间每秒刷新目录快照，运行中注册/注销最多约 1 秒内反映到界面；注销/卸载时记得清理注册项。

## 6. 外部程序集编译验证方法

在独立的外部程序集工程（不加入 `InternalsVisibleTo`，程序集名非 `HawCore.Tests`）中：

1. `<Reference Include="HawCore"><HintPath>.../HawCore.dll</HintPath></Reference>` 引用新版 `HawCore.dll`；
2. 引用 `BepInEx.Core.dll` 以使用 `ConfigFile.Bind`；
3. 把第 2 节示例放入该工程编译，若能 0 error 通过，即证明示例只依赖公开 API、不修改核心、不使用 `internal`。
