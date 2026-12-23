# HawCore

当前版本：1.1.8

HawCore 是 GTFO 的 BepInEx 插件，把公共核心和一批内置模组放在一个包里：统一的消息传输与握手、全局共享配置、中文「模组设置」界面，以及模组对照、友伤控制、点击修复、荧光棒挂身、侦察兵触须配色、装备计时器、随机关卡、自定义大厅码、丢弃与放置、堆叠上限、弹药补给修复和共享网络。

这个仓库放的是 HawCore 自身的部分生产源码和随包发布的公开文档，不是完整工程，不能单独编译出可用的 `HawCore.dll`。要安装插件，请从 Releases 下载完整安装包 `HawCore-1.1.8.zip`。

## 安装

- 依赖 BepInExPack_GTFO 3.2.4（Thunderstore 包 `BepInEx-BepInExPack_GTFO-3.2.4`），这是唯一的包依赖。
- 从 [Releases](https://github.com/hawchou1995/HawCore/releases) 下载 `HawCore-1.1.8.zip`。包内只有一个 `HawCore.dll`，内置模组都编译在这个文件里。
- 手动安装时，先装好 BepInEx，再把压缩包内的 `BepInEx/plugins/HawCore/` 目录解压到 GTFO 游戏根目录下的相同位置；使用 Thunderstore 模组管理器时，依赖会自动安装。
- 旧独立版 `conflictmodlist`、`RFFPlus`、`ClickFix`、`GlowStickOnBodyRestored`（旧包名 `GlowStickOnBody_Restored`）、`CyberScouts`（旧包名 `CyberpunkScoutTendrils`）、`EquipmentTimers`、`RandomLevel`、`CustomLobbyCode`、`DropItemEverywhere`、`StackProMax` 已整合进 HawCore，装好之后可以从模组管理器或插件目录移除，避免同一功能加载两份。
- `CombatPanel`、`ItemMarkerProMax`、`KillFeed`、`NativeSpectator` 没有整合进来，仍然需要单独安装。HawCore 只为它们提供公共核心、设置桥接或共享网络层。
- 已有配置不会被覆盖，包括旧版 HawCore、旧独立版的配置文件，以及自定义大厅码里保存的模板。功能说明、设置项和迁移细节见 `Thunderstore/README.md` 与 `Thunderstore/CHANGELOG.md`。

## 仓库内容

仓库以 HawCore 目录为根，包含 HawCore 自身的生产源码（77 个 `.cs`、7 个 `Modules/**/*.targets`、`HawCore.csproj`）、`Thunderstore/` 下的四份公开文件（`README.md`、`CHANGELOG.md`、`manifest.json`、`icon.png`）、第三方声明 `THIRD-PARTY-NOTICES.md` 和本说明。
仓库缺少以下内容，**不能独立编译，也无法单独复现 1.1.8 的完整插件**：

### 1. 9 个同级源码目录

`HawCore.csproj` 通过 `Modules/*/*.targets` 用相对路径（`../../../<目录名>`）链接这些目录，它们原本与 `HawCore` 位于同一个 `Games` 目录下：

| 同级目录 | 被链接的内容 |
|---|---|
| `EquipmentTimers` | `PluginInfo.cs`、`Audio/`、`Diagnostics/`、`Game/`、`Patches/`、`Timers/`、`Ui/` 下的生产源码，以及 `Assets/Audio/ready-sounds.json`、`Assets/Audio/README.txt` |
| `GlowStickOnBodyRestored` | `Patches.cs`、`Rainbow.cs`、`CustomPalette.cs`、`GlowLife.cs`、`StickManager.cs` |
| `CyberpunkScoutTendrils` | `src/CyberpunkScoutTendrils/Core/` 下的 13 个生产源码文件 |
| `DropItemEverywhere.PublicHotfix` | `src/HawChow/DropItemEverywhere/` 下的 19 个生产源码文件 |
| `StackProMax.Stable` | `src/` 下的 9 个生产源码文件 |
| `CustomLobbyCode` | `src/CustomLobbyCode/` 下的 5 个文件和 `src/CustomLobbyCode.Core/*.cs` |
| `RandomLevel` | `src/RandomLevel.Core/*.cs`、`src/RandomLevel/PluginInfo.cs`、`src/RandomLevel/Runtime/*.cs`、`src/RandomLevel/UI/*.cs` |
| `RFFPlus` | `DamageResolver.cs`、`Diagnostics.cs`、`HotReload.cs`、`Obs.cs`、`ObsCore.cs`、`Patches.cs` |
| `conflictmodlist` | `src/` 下的 6 个文件与 `shared/` 下的 14 个生产源码文件 |

### 2. 7 份项目内文件

以下文件没有纳入本仓库：

- `Modules/EquipmentTimers/TimerSlotRowLegacy.cs`
- `Modules/Inventory/DropPreviewLegacy.cs`
- `Modules/Inventory/DropItemEverywhereEntry.cs`
- `Modules/Inventory/DropItemEverywherePatches.cs`
- `Modules/Visual/GlowStick/GlowStickConfig.cs`
- `Modules/Visual/CyberScouts/CyberScoutsModule.cs`
- `Modules/Visual/CyberScouts/CyberScoutsConfig.cs`

### 3. 其他未包含的内容

DLL、ZIP 等二进制产物，`HawCore.Tests` 测试工程，以及构建和发布用的内部文档与脚本均不在本仓库中。

## 从源码构建

本仓库不是自包含工程。要还原完整构建，除了补齐上面的 9 个同级目录和 7 份文件、保持原始目录结构之外，还需要：

- .NET SDK：目标框架 `net6.0`，`LangVersion` 10.0，`ImplicitUsings` 与 `AllowUnsafeBlocks` 开启。
- GTFO 安装目录：通过 MSBuild 属性或环境变量 `GTFO_DIR` 指定。工程从 `$(GTFO_DIR)\BepInEx\core\*.dll`（排除 `dobby.dll`）和 `$(GTFO_DIR)\BepInEx\interop\*.dll` 引用游戏与 BepInEx 程序集。

```text
dotnet build HawCore.csproj -c Release -p:GTFO_DIR=<GTFO 安装目录>
```

`HawCore.csproj` 还有 `InternalsVisibleTo` 指向 `HawCore.Tests`，但测试工程不随本仓库提供。

## 来源与致谢

以下项目提供了思路、行为参考或移植来源，在此署名。相关权利归原作者所有：

- Flowaria — Click 1.0.2（https://thunderstore.io/c/gtfo/p/Flowaria/Click/）：ClickFix 点击修复的挂点与思路来源，本包内为独立实现。
- Brandonious — Rainbow_Scouts 1.0.1（https://thunderstore.io/c/gtfo/p/Brandonious/Rainbow_Scouts/）：侦察兵触须换色的挂点与随机艳色过渡思路参考；本包内的赛博侦察兵触须为独立实现。
- Localia — GlowStickOnBody 1.2.3（https://thunderstore.io/c/gtfo/p/Localia/GlowStickOnBody/）：荧光棒随身挂载的原作者，本包内为其移植实现。
- Hikaria / Mamizu1028 — Hikaria.Core 的 ReceiveAmmoGiveFix：弹药补给修复的公式与行为参考。
- AuriRex — The Archive：自定义大厅码模板变量命名参考。
- BepInEx 团队与 GTFO 模组社区。

## 许可说明

本仓库没有新增根目录 `LICENSE` 文件，也不构成任何新的许可授权。各部分的版权与归属以原项目及上述署名说明为准。CustomLobbyCode（含来自 AuriRex/TheArchive 的衍生材料）与 StackProMax.Stable 的 MIT 许可声明仅针对对应组件保留在 `THIRD-PARTY-NOTICES.md`，不为整个仓库授权。
