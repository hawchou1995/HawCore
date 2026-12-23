# HawCore

GTFO 的公共核心与内置模组合集：一个 BepInEx 插件，把常用模组集中在一起，共用一份全局配置，并在游戏设置页提供中文的「模组设置」界面。

- 唯一依赖是 BepInExPack_GTFO 3.2.4。
- 包内只有一个 `HawCore.dll`，内置模组全部编译在其中，不附带其他独立模组的 DLL。
- 配置按模组保存在 `%USERPROFILE%/AppData/LocalLow/GTFO_HawCore/<模组 ID>.cfg`，同一台电脑上的所有档位共用。

## 安装与从旧独立版迁移

- 通过 Thunderstore 模组管理器安装时，BepInExPack_GTFO 依赖会自动带上；手动安装时，先把 BepInEx 装进 GTFO，再把包内的 `BepInEx/plugins/HawCore/` 目录原样复制到同一位置。
- 下面这些旧独立版已经整合进 HawCore，装好 HawCore 后不需要再装，可以从模组管理器或插件目录中移除，避免同一功能加载两份：`conflictmodlist`、`RFFPlus`、`ClickFix`、`GlowStickOnBodyRestored`（旧包名 `GlowStickOnBody_Restored`）、`CyberScouts`（旧包名 `CyberpunkScoutTendrils`）、`EquipmentTimers`、`RandomLevel`、`CustomLobbyCode`、`DropItemEverywhere`、`StackProMax`。
- 以下模组没有整合进 HawCore，仍然需要单独安装：`CombatPanel`、`ItemMarkerProMax`、`KillFeed`、`NativeSpectator`。HawCore 只为它们提供公共核心、设置桥接或共享网络层，不包含这些模组本身。
- 如果仍在使用 `Hikaria.Core`，请保留；HawCore 的弹药补给修复在检测到 Hikaria.Core 的同类修复时会自动退让。
- 已有配置继续沿用：旧版 HawCore 和上述旧独立版的配置文件不会被覆盖；自定义大厅码里已经保存的模板保持原值。

## 内置模组

| 名称 | 分类 | 默认 | 说明 |
|---|---|---|---|
| 模组对照（ConflictModList） | 辅助 | 开 | 大厅网络状态与团队已加载模组版本对照；开关即时生效，只控制对照面板，网络 HUD、探针回声与版本互报始终工作 |
| RFFPlus 友伤控制 | 辅助 | 开 | 玩家子弹友伤免疫（枪械和炮台分别开关，带受击反馈），可选主机反伤（默认关） |
| ClickFix 点击修复 | 修复 | 开 | 主菜单定时按钮改为即时点击，跳过提示缩短为很短的一帧阈值；世界中的长按交互保持原样 |
| 荧光棒随身挂载（GlowStickOnBodyRestored） | 视觉 | 开 | 荧光棒挂身，保留彩虹变色、自定义色组与永久发光设置 |
| 赛博侦察兵触须（CyberScouts） | 视觉 | 关 | 为侦察兵触须提供霓虹配色、渐变呼吸与发光；使用时先启用本模组，再到特效中打开光粒特效，曳光可单独开关，光粒和曳光默认关闭 |
| 装备计时器（EquipmentTimers） | 辅助 | 开 | 装备计时器（沿用上游 EquipmentTimers 1.1.25 的行为）；就绪提示音使用随包附带的映射表，映射表缺失时回退游戏原生就绪音 |
| 随机关卡（RandomLevel） | 便捷功能 | 关 | 行动页和大厅页提供「随机关卡」按钮；关闭时不安装补丁、不创建按钮 |
| 自定义大厅码（CustomLobbyCode） | 便捷功能 | 开 | 自定义「复制大厅 ID」写入剪贴板的内容，可改模板、按钮文字、富文本与大厅主名 |
| 丢弃与放置（DropItemEverywhere） | 便捷功能 | 开 | 把资源包、消耗品、钥匙卡或神器核心存入附近容器，或放到准星所指的表面 |
| 堆叠上限（StackProMax） | 便捷功能 | 开 | 主机拾取时把同类资源包、消耗品并入已有的堆；资源包和消耗品可分别开关并设上限 |
| 弹药补给修复（ReceiveAmmoGiveFix） | 修复 | 开 | 修复弹药补给溢出，以及 Fusion 地图弹药站预裁剪导致的补给丢失；检测到 Hikaria.Core 的同类修复时自动退让 |
| 共享网络（Sharing） | 辅助 | 开 | 提供 Steam 大厅能力发现、逐队友握手、会话收发与门控，供外部模组复用；局内切换共享不会关闭本地物品标记 |

「模组设置」界面本身常驻，不属于可关闭的模组。

## 模组设置与配置

- 所有内置模组的设置在游戏设置页的「模组设置」里按用途分类展示，支持中文搜索（按模组、标题、描述、Key 分别勾选范围）、开关、数值、选项、文本、按键绑定、输入校验与滚动。
- 设置项单行显示：左边是标题，右边是当前值。鼠标停在标题上会弹出浮层，显示完整标题和说明，长说明自动换行，靠近屏幕边缘时浮层会翻到屏幕内。
- 文本和数值项可以直接编辑保存，输入有误会给出提示并保留原值。固定取值的项显示 ▼ 下拉列表，界面显示中文名称，保存的仍是配置里的原始值；下拉底部可以恢复默认，也可以选「手动输入」填写有效值。模板、路径、颜色、组合键和任意文本等字段保持自由输入；旧配置里不在列表中的值会原样显示和保留。
- 配置文件位于 `%USERPROFILE%/AppData/LocalLow/GTFO_HawCore/<模组 ID>.cfg`，每个模组一个文件，所有档位共用。每个模组的主开关在「模组管理」的「启用模组」项；旧版总开关的配置项会被读取并迁移为新的中文项，旧段保留不删。
- 内置模组的总开关可以在局内切换。手动保存配置文件后，游戏每半秒检查一次改动；拾取、投掷等操作会在下次触发时使用新设置。
- 自定义大厅码的默认模板是完整 LF 招募格式：``LF%OpenSlots% %Rundown% %Level% "%ExpeditionName%": `%LobbyID%` ``，包含空位、地图包、关卡、关卡名和房间码占位。已有配置里保存的模板和其他个人设置保持原样，不会被覆盖或改动；在「模组设置」里点击「恢复默认」时使用这份公共默认模板。
- 荧光棒自定义配色：在「彩虹变色」的「自定义颜色列表」中填写用 `|` 分隔的 `#RRGGBBAA` 色值（默认 `#FF0000FF|#00FF00FF|#0000FFFF`），配合「自定义随机颜色顺序」和各项换色间隔使用；非法色组会回退默认值。

## 公共核心

HawCore 也为其他模组提供公共能力：统一的消息传输与编解码、握手与版本协商、按局和发送者校验序号并处理缺口重同步、主机权威的怪物血量缓存与本地后备、公共参数注册表与事件总线，以及供外部模组复用的 Steam 大厅共享层与生命周期管理。CombatPanel 等模组通过这些能力与本包协作，不需要在编译期引用本包。

## 包内文件

- `manifest.json`、`README.md`、`CHANGELOG.md`、`icon.png`
- `BepInEx/plugins/HawCore/HawCore.dll`
- `BepInEx/plugins/HawCore/Assets/Audio/ready-sounds.json` 和同目录的 `README.txt`：装备计时器的就绪提示音映射表与说明；映射表缺失时回退默认就绪音。

## 来源与致谢

以下上游只作行为参考、署名或移植来源，与本包同名同作者的作品互不覆盖。上游包内均未发现 LICENSE 或授权声明，这里仅为署名，不构成授权确认，也不对平台审核结果作任何保证：

- Flowaria — Click 1.0.2（https://thunderstore.io/c/gtfo/p/Flowaria/Click/）：ClickFix 点击修复的挂点与思路来源，本包内为独立实现。
- Brandonious — Rainbow_Scouts 1.0.1（https://thunderstore.io/c/gtfo/p/Brandonious/Rainbow_Scouts/）：侦察兵触须换色的挂点与随机艳色过渡思路参考；本包内的赛博侦察兵触须为独立实现，每个侦察兵分别维护状态，支持配置调色板、固定或随机取色、渐变与亮度呼吸，停用、离场或卸载时会还原原始颜色。
- Localia — GlowStickOnBody 1.2.3（https://thunderstore.io/c/gtfo/p/Localia/GlowStickOnBody/）：荧光棒随身挂载的原作者，本包内为其完整移植，保留中文配置、彩虹变色与自定义色组。
- Hikaria / Mamizu1028 — Hikaria.Core 的 ReceiveAmmoGiveFix：弹药补给修复的公式与行为参考；本包内置版只作用于本机，检测到 Hikaria.Core 同类补丁时自动退让，并额外覆盖 Fusion 地图弹药站预裁剪。
- AuriRex — The Archive：自定义大厅码模板变量命名参考。
- BepInEx 团队与 GTFO 模组社区。

## 兼容性、限制与反馈

- 需要 BepInExPack_GTFO 3.2.4，这是本包唯一的包依赖。
- ItemMarkerProMax、CombatPanel、KillFeed、NativeSpectator 不是本包的内置模组，需要单独安装；其中部分模组依赖本包，版本要求见对应模组页面。
- 赛博侦察兵触须的发光是对原版触须材质的兼容提亮：原版材质没有自发光通道，不会替换着色器，也不会产生真正的自发光或泛光。
- 尚未在每一种游戏模式与模组组合下逐项验证；遇到问题请在 Thunderstore 页面评论区反馈。
