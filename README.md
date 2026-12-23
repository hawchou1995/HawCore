# HawCore

当前版本：1.1.8

HawCore 是 GTFO 的 BepInEx 插件，把公共核心和一批内置模组放在一个包里：统一的消息传输与握手、全局共享配置、中文「模组设置」界面，以及模组对照、友伤控制、点击修复、荧光棒挂身、侦察兵触须配色、装备计时器、随机关卡、自定义大厅码、丢弃与放置、堆叠上限、弹药补给修复和共享网络。

这个仓库包含 HawCore 自身的生产源码、内置模组源码和随包发布的公开文档。根目录的 `HawCore.csproj` 可以直接构建，生成与发布版一致的 `HawCore.dll`。安装插件时，普通用户仍可直接从 Releases 下载 `HawCore-1.1.8.zip`。

## 安装

- 依赖 BepInExPack_GTFO 3.2.4（Thunderstore 包 `BepInEx-BepInExPack_GTFO-3.2.4`），这是唯一的包依赖。
- 从 [Releases](https://github.com/hawchou1995/HawCore/releases) 下载 `HawCore-1.1.8.zip`。包内只有一个 `HawCore.dll`，内置模组都编译在这个文件里。
- 手动安装时，先装好 BepInEx，再把压缩包内的 `BepInEx/plugins/HawCore/` 目录解压到 GTFO 游戏根目录下的相同位置；使用 Thunderstore 模组管理器时，依赖会自动安装。
- 旧独立版 `conflictmodlist`、`RFFPlus`、`ClickFix`、`GlowStickOnBodyRestored`（旧包名 `GlowStickOnBody_Restored`）、`CyberScouts`（旧包名 `CyberpunkScoutTendrils`）、`EquipmentTimers`、`RandomLevel`、`CustomLobbyCode`、`DropItemEverywhere`、`StackProMax` 已整合进 HawCore，装好之后可以从模组管理器或插件目录移除，避免同一功能加载两份。
- `CombatPanel`、`ItemMarkerProMax`、`KillFeed`、`NativeSpectator` 没有整合进来，仍然需要单独安装。HawCore 只为它们提供公共核心、设置桥接或共享网络层。
- 已有配置不会被覆盖，包括旧版 HawCore、旧独立版的配置文件，以及自定义大厅码里保存的模板。功能说明、设置项和迁移细节见 `Thunderstore/README.md` 与 `Thunderstore/CHANGELOG.md`。

## 仓库结构

仓库以 HawCore 目录为根，包含：

- `HawCore.csproj` 和 HawCore 自身的生产源码。
- `Modules/`：各功能域模块的适配源码与 7 个 `*.targets` 构建文件。7 份原 HawCore 文件也保留在原来的模块路径下：
  - `Modules/EquipmentTimers/TimerSlotRowLegacy.cs`
  - `Modules/Inventory/DropPreviewLegacy.cs`
  - `Modules/Inventory/DropItemEverywhereEntry.cs`
  - `Modules/Inventory/DropItemEverywherePatches.cs`
  - `Modules/Visual/GlowStick/GlowStickConfig.cs`
  - `Modules/Visual/CyberScouts/CyberScoutsModule.cs`
  - `Modules/Visual/CyberScouts/CyberScoutsConfig.cs`
- `Embedded/`：9 个内置模组源码目录，保持各自原来的内部结构和文件名，由 `Modules/*/*.targets` 用相对路径显式链接。`Embedded/**` 已从 SDK 默认通配中排除，避免重复编译。

| `Embedded/` 下的目录 | 内容 |
|---|---|
| `EquipmentTimers` | 46 个 `.cs` 生产源码，以及随构建复制的 `Assets/Audio/ready-sounds.json`、`Assets/Audio/README.txt` |
| `GlowStickOnBodyRestored` | 5 个 `.cs` 生产源码 |
| `CyberpunkScoutTendrils` | 13 个 `.cs` 生产源码 |
| `DropItemEverywhere.PublicHotfix` | 19 个 `.cs` 生产源码 |
| `StackProMax.Stable` | 9 个 `.cs` 生产源码和 `LICENSE` |
| `CustomLobbyCode` | 18 个 `.cs` 生产源码和 `LICENSE` |
| `RandomLevel` | 34 个 `.cs` 生产源码 |
| `RFFPlus` | 6 个 `.cs` 生产源码 |
| `conflictmodlist` | 20 个 `.cs` 生产源码 |

- `Thunderstore/`：四份公开文件（`README.md`、`CHANGELOG.md`、`manifest.json`、`icon.png`）。
- `THIRD-PARTY-NOTICES.md` 和本说明。

仓库不包含 DLL、ZIP 等二进制产物，不包含 `HawCore.Tests` 测试工程，也不包含构建和发布用的内部文档与脚本。

## 从源码构建

需要准备：

- .NET SDK：工程目标框架为 `net6.0`，`LangVersion` 为 10.0，`ImplicitUsings` 与 `AllowUnsafeBlocks` 开启。已验证的版本是 .NET SDK 8.0.428。
- GTFO 和 BepInEx：仓库不附带游戏或 BepInEx 程序集，需要自行安装并指定 GTFO 根目录。工程从 `$(GTFO_DIR)\BepInEx\core\*.dll`（排除 `dobby.dll`）和 `$(GTFO_DIR)\BepInEx\interop\*.dll` 引用依赖。这个目录只要包含 `BepInEx/core` 和 `BepInEx/interop` 即可，例如安装了 BepInExPack_GTFO 3.2.4 的游戏目录或对应的灾变配置档目录。

在仓库根目录执行（与 1.1.8 发布版相同的无调试选项）：

```text
dotnet build HawCore.csproj -c Release -p:GTFO_DIR="<GTFO 目录>" -p:DebugType=none -p:DebugSymbols=false -p:Deterministic=true
```

构建产物在 `bin/Release/net6.0/HawCore.dll`，同时会生成 `HawCore.deps.json` 和 `Assets/Audio/` 下的两个文件。用 .NET SDK 8.0.428 按上面的命令构建，得到的 `HawCore.dll` 为 1,225,216 字节，SHA-256 为 `0C14F1811BBA7A09134BD6628CE87AF3C7BB02252EAF8F375B3CFE9F8ADF9127`，与 1.1.8 发布包内的 DLL 一致。

`HawCore.csproj` 里还有 `InternalsVisibleTo` 指向 `HawCore.Tests`，但测试工程不随本仓库提供。

## 来源与致谢

以下项目提供了思路、行为参考或移植来源，在此署名。相关权利归原作者所有：

- Flowaria — Click 1.0.2（https://thunderstore.io/c/gtfo/p/Flowaria/Click/）：ClickFix 点击修复的挂点与思路来源，本包内为独立实现。
- Brandonious — Rainbow_Scouts 1.0.1（https://thunderstore.io/c/gtfo/p/Brandonious/Rainbow_Scouts/）：侦察兵触须换色的挂点与随机艳色过渡思路参考；本包内的赛博侦察兵触须为独立实现。
- Localia — GlowStickOnBody 1.2.3（https://thunderstore.io/c/gtfo/p/Localia/GlowStickOnBody/）：荧光棒随身挂载的原作者，本包内为其移植实现。
- Hikaria / Mamizu1028 — Hikaria.Core 的 ReceiveAmmoGiveFix：弹药补给修复的公式与行为参考。
- AuriRex — The Archive：自定义大厅码模板变量命名参考。
- BepInEx 团队与 GTFO 模组社区。

## 许可说明

本仓库没有新增根目录 `LICENSE` 文件，也不构成任何新的许可授权。各部分的版权与归属以原项目及上述署名说明为准。CustomLobbyCode（含来自 AuriRex/TheArchive 的衍生材料）与 StackProMax.Stable 的 MIT 许可声明仅针对对应组件，保留在 `THIRD-PARTY-NOTICES.md`，并随源码目录保留原始 `LICENSE` 文件（`Embedded/CustomLobbyCode/LICENSE`、`Embedded/StackProMax.Stable/LICENSE`），不为整个仓库授权。
