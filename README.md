# HawCore

GTFO 公共核心库与内置模组合集，独立 BepInEx 插件，GUID `HawChow.HawCore`，版本 1.3.25。所有内置模组共用同一份全局配置，游戏设置页提供全中文的「模组设置」界面。

源码与版本记录见 [GitHub — hawchou1995/HawCore](https://github.com/hawchou1995/HawCore)。

反馈见 [青橘社区反馈](https://qingju.me) 和 [小黑盒开黑频道](https://chat.xiaoheihe.cn/in1wpsjd)。

## 安装与依赖

- 依赖 `BepInEx-BepInExPack_GTFO-3.2.4` 与 `GTFOModding-GTFO_API-0.6.1`，模组包管理器会自动带上依赖。
- 同机混装已确认有风险：本机装了 CombatPanel 的，请把 HawCore 与 CombatPanel 同步更新，不要保留早于 1.19.99 的旧面板，以免它仍单独采集和发包；本机本轮医疗零次显示需面板 1.19.101 + 核心 ≥ 1.3.24，本轮推荐 HawCore 1.3.25 配 CombatPanel 1.19.101；旧版面板 1.19.99 可在 HawCore 1.3.25 下继续使用。CombatPanel 只负责本机界面，不装面板、只装同一版本的 HawCore 也能共享，队友不需要为了共享安装面板。
- 手动安装时把包内 `BepInEx/plugins/HawCore/` 整个目录原样放进 GTFO 的同一路径。
- 内置模组全部编译在单一的 `HawCore.dll` 内，包内不附带任何独立模组 DLL。
- 插件包成员固定为 `manifest.json`、`README.md`、`CHANGELOG.md`、`icon.png`、`BepInEx/plugins/HawCore/HawCore.dll`，以及随 `EquipmentTimers` 1.1.25 一同运行的 `BepInEx/plugins/HawCore/Assets/Audio/ready-sounds.json` 与同目录 `README.txt`。这两个音频映射文件必须与 `HawCore.dll` 同级放在 `Assets/Audio/`，供装备计时器在插件目录解析就绪提示音映射表，配置文件里 `使用自定义提示音映射` 默认开启，映射表缺失时回退默认就绪音。

## 公共核心

- 统一消息信封（`haw`/`ns`/`type`/`round`/`sender`/`seq`/`ack`/`payload`）与编解码。
- HELLO → HELLO_ACK → READY 握手状态机，主版本拒绝与最高公共次版本协商。
- 按 round、协商 sender 与单调 seq 校验，可靠缺口触发 resync 请求，换局清空序号与缓存。
- 主机权威怪物血量缓存（`Host` > `DamageSyncCompat` > `LocalFallback`），客机本地发布返回 false。
- 公共参数注册表拒绝同名重复，事件总线按模块隔离异常。
- CombatPanel v8 原样透传适配（`CombatPanelV8Adapter`），不改 v8 字节与 `kind 1–6` 语义。
- 模组生命周期（`IHawModule` / `HawModule` / `HawModuleBase`）、热重载轮询、按命名空间隔离的 Harmony 补丁工具，以及供外部模组复用的公共 Steam 大厅共享层。
后台共享由 HawCore 统一持有并驱动战斗统计的采集、账本、医疗结算与 Squad v8 交换，面板只负责界面。即使关闭面板界面或未启用面板，共享采集与数据交换仍继续运行，不会清账。联机补给次数按主机汇总、本机直报和医疗施用者凭据合并。A 给 B 用只记在 B 名下，自己用记给自己。消耗确认与补给效率分开显示，记录完整并确认未用时显示 0，确实缺报仍显示问号，多个来源指向同一笔时不重复累加。弹药包、工具包和血包分项与总次数相符时，面板显示已记录的血包零次。缺失或有冲突的分项仍显示问号。使用包次数记在受益人名下，没有效率样本时补给效率显示横杠。建议参与共享的玩家都更新核心，旧端仍可用原有 v8 交换，不能保证所有旧端提供新的零证明。旧版 CombatPanel 1.19.99 保留原有显示能力，扩展的消耗分项要用新面板 1.19.100。核心同时向 KillFeed 提供累计击杀/积分与动态连击窗口（`max(3 秒, 本图最慢换弹时间 + 0.5 秒)`），向 MagicRin 提供已确认的每人伤害归因。

## 内置模组

分类与默认开关均可在「模组设置」中查看。所有章节、键名、说明、选项、状态与提示均为中文，旧英文键仅作为升级别名识别，不会改动你的旧配置文件。

| 模组 ID | 名称 | 分类 | 默认 | 说明 |
|---|---|---|---|---|
| `ConflictModList` | 模组对照 | 辅助 | 开 | 大厅网络状态与团队已加载模组版本对照。单程估算优先按同一队友的平滑往返折半显示，探针和 Steam 路由估值各自独立，单程按上下行近似对称估算。开关即时生效且只控制对照面板，网络 HUD、探针回声与版本互报始终工作 |
| `RFFPlus` | RFFPlus 友伤控制 | 辅助 | 开 | 子弹友伤免疫，枪械与炮台独立开关并带受击反馈，可选主机反伤（默认关） |
| `ClickFix` | ClickFix 点击修复 | 修复 | 开 | 主菜单定时按钮改为即时点击，跳过提示缩短为一帧阈值，世界长按交互保持原样 |
| `GlowStickOnBodyRestored` | 荧光棒随身挂载 | 视觉 | 开 | 荧光棒挂身，保留彩虹变色、自定义色组（`自定义颜色列表` 以 `|` 分隔 `#RRGGBBAA` 色值）与永久发光设置 |
| `CyberScouts` | 赛博侦察兵触须 | 视觉 | 关 | 为侦察兵触须提供霓虹配色、渐变呼吸与发光。先启用赛博侦察兵触须，再到特效中打开启用光粒特效。曳光可独立开关，两者默认关闭，保持曳光关闭即可只看光粒 |
| `EquipmentTimers` | 装备计时器 | 辅助 | 开 | 装备计时器 1.1.25（上游 `HawChow.EquipmentTimers`）。就绪提示音映射表随包位于插件目录 `Assets/Audio/ready-sounds.json`，缺失时回退原生就绪音 |
| `RandomLevel` | 随机关卡 | 便捷功能 | 关 | 行动页与大厅页提供原生「随机关卡」按钮。关闭时不安装补丁、不创建按钮 |
| `CustomLobbyCode` | 自定义大厅码 | 便捷功能 | 开 | 自定义「复制大厅 ID」写入剪贴板的内容，可自定义模板、按钮文字、富文本与大厅主名 |
| `DropItemEverywhere` | 丢弃与放置 | 便捷功能 | 开 | 把资源包、消耗品、钥匙卡或神器核心存入附近容器或放到准星所指表面 |
| `StackProMax` | 堆叠上限 | 便捷功能 | 开 | 主机拾取时把同类资源包、消耗品并入已有的堆。资源包与消耗品可分别开关并设上限 |
| `ReceiveAmmoGiveFix` | 弹药补给修复 | 修复 | 开 | 修复弹药补给溢出与 Fusion 地图弹药站预裁剪导致的补给丢失。检测到 Hikaria.Core 同类修复时自动退让 |
| `HUDFix` | HUDFix · HUD 状态修复 | 修复 | 开 | 修复原版第一人称生命百分比与血条显示异常，以及 Tab 地图弹药百分比不同步。生命百分比数字已经正确但血条未刷新时也会把血条一并校正。只校正本地显示，不改变真实血量、弹药、网络状态或其他玩家，检测到原地图弹药修复时自动避让 |
| `Sharing` | 共享网络 | 辅助 | 开 | 通用 Steam 大厅能力发现、逐队友握手、会话收发与门控，供外部模组复用。局内切换共享不会关闭本地物品标记 |

另有常驻的「模组设置」界面本身，不属于可禁用模组。

## 武器数据卡

武器数据卡挂在原版装备选择器中，在游戏里实测确认可用的位置悬停显示，支持置顶星标、按原始顺序正向或反向排列，以及按指标排序。武器图标已放大，文字下沿留出更多空间。悬停在同一把武器上时，卡片位置固定。把鼠标移到距离曲线上仍可查看对应伤害。置顶与排序是偏好设置，不自动替你选择武器。

主武器与特殊武器分开比较。卡片读取游戏当前版本的原始属性，包括弹丸数、单弹丸伤害、散布、后坐、穿透、射击计时与弹药消耗，并展示满弹总伤、单次扳机总伤、不含换弹的两类 DPS 与补给效率（按 20% 补给率计算，显示去掉旧前缀，不影响实际计算）。综合评分使用八个维度，包括普通 DPS、精准倍率、满弹总伤、20% 补给效率、单次扳机伤害、有效射程、硬直 DPS 与换弹效率，默认权重依次为 12、8、15、15、10、18、10、12。每个维度可单独开关并调整权重，至少启用 5 项、最多 8 项，只对启用维度归一化，非法设置保留上次有效值并提示，旧五维权重会自动迁移且不改写磁盘上的旧键。卡片常用宽布局为三列按行展示属性、综合评分与八项指标，窄卡片自动改为两列，评分雷达与距离伤害曲线并排显示。评分雷达保留从图心直接连到外沿的完整轴线，外沿改标为与表格同样的整数轴分，真实未取整位置不变，落点随当前武器在同槽武器池中该项的排名变化，不画 50% 内圈，也没有固定每 10% 一圈的中间圈。刻度按去重后的不同数值分档，同值落在同一位置。排序除原有项目外，新增按精准倍率、有效射程、硬直 DPS、换弹时间与换弹效率排序。任一所启用维度缺项时该武器综合评分保持未评级，其余维度仍可显示与单独排序。评分基于与目标无关的静态名义形态，带加速、自动开火或命中后额外伤害的武器按未触发时的基础形态显示，不能确定的项目仍然保持 N/A。近战与职业工具显示适用的原始字段，不编造枪械排名。当游戏布局或操作方式出现不确定时，受影响的增强会停用并回退为原版选择器，第三方输入与不支持的菜单保持原版行为。

下面两张是 1.3.16 旧版实测截图，仅作旧版卡片布局示意；1.3.17 至 1.3.25 的实际画面以游戏内实际显示为准。

主武器 Buckland SBS III（1.3.16 旧版实测示意）

![主武器 Buckland SBS III 武器数据卡（1.3.16 旧版实测示意）](https://raw.githubusercontent.com/hawchou1995/HawCore/v1.3.16/docs/images/weapon-card-primary.png)

特殊武器 Lockwood 300（1.3.16 旧版实测示意）

![特殊武器 Lockwood 300 武器数据卡（1.3.16 旧版实测示意）](https://raw.githubusercontent.com/hawchou1995/HawCore/v1.3.16/docs/images/weapon-card-special.png)

## 设置与配置

- 所有设置保存在当前 Windows 用户目录的 `%USERPROFILE%/AppData/LocalLow/GTFO_HawCore/<模组 ID>.cfg`，按模组各自独立配置文件（如 `GlowStickOnBodyRestored.cfg`、`CyberScouts.cfg`、`EquipmentTimers.cfg`），所有游戏档位共享同一份配置，切换档位不需要重新设置。
- 每个模组的主开关在 `[模组管理]` 章节的 `启用模组` 项。旧版 `[HawCore] Enabled` 会被读取并迁移为新键，旧段保留不删。
- 内置模组的总开关可在局内切换。手动保存配置文件后，游戏每半秒检查一次改动。拾取、投掷等操作会在下次触发时使用新设置。
- 游戏设置页提供常驻的「模组设置」入口，按用途分类查看模组与配置，支持开关、数值、选项、文本、按键绑定、校验与滚动。
- 设置项以紧凑单行显示，左侧是标题，右侧是当前值。鼠标移到标题上会弹出浮层，显示完整标题和说明，长说明自动换行，靠近屏幕边缘时浮层会翻到屏幕内。
- 模组设置页顶部提供搜索框，可按「模组」「标题」「描述」「Key」四项分别勾选，默认全选，勾选的范围中只要有一处匹配，就会显示这项设置。没有输入内容时不搜索，四个范围都关闭时会提示至少勾选一项。搜索结果按模组和设置分组显示，可直接在结果里改值，改完回到原来的结果和滚动位置。
- 文本和数值项可以直接编辑保存，输入有误会给出提示并保留原值。固定取值的项显示 ▼ 并弹出下拉列表，界面显示中文名称，保存的仍是配置里的原始值，下拉底部可以恢复默认，也可以选『手动输入』填写有效值。模板、路径、颜色、组合键和任意文本等字段保持自由输入。旧配置里不在列表中的值会原样显示和保留，不会被自动改写。
- 荧光棒自定义配色在 `[彩虹变色]` 的 `自定义颜色列表` 中填写以 `|` 分隔的 `#RRGGBBAA` 色值（默认 `#FF0000FF|#00FF00FF|#0000FFFF`），配合 `自定义随机颜色顺序`、`自定义随机换色间隔`、`自定义固定间隔（秒）`、`自定义随机最小间隔（秒）`、`自定义随机最大间隔（秒）` 使用，非法色组回退默认值。

## 接入约定

- CombatPanel 1.19.99 起在编译期引用 `HawCore.dll` 的共享统计类型，并在 `BepInDependency` 中声明 `HawChow.HawCore >= 1.3.17`；旧版面板仍通过反射读取 `HawCore.HawCorePlugin.Current` 与 `.Service`，并继续走原有的单独采集和发包路径，所以本机装了面板时请把它和核心一起更新到 1.19.99，不要同机混装。HawCore 未安装或注册被拒时只记录一条降级日志并继续走既有 v8 路径。CombatPanel 1.19.100 起需要 HawCore 1.3.20 及以上（联机补给计数），并在 `BepInDependency` 中声明 `HawChow.HawCore >= 1.3.20`；CombatPanel 1.19.101 起需要 HawCore 1.3.24 及以上（本机本轮医疗零次显示需面板 1.19.101 + 核心 ≥ 1.3.24，本轮推荐 HawCore 1.3.25），并在 `BepInDependency` 中声明 `HawChow.HawCore >= 1.3.24`；HawCore 1.3.25 仍兼容旧版 CombatPanel 1.19.99。
- 外部模组可通过 `HawSettings.Register(...)` 注册自己的设置页入口，配置同样落在 `GTFO_HawCore` 目录，并自动获得中文「模组设置」中的可编辑项。

## 兼容与来源

- 依赖 `BepInEx-BepInExPack_GTFO-3.2.4` 与 `GTFOModding-GTFO_API-0.6.1`。
- `ItemMarkerProMax` 1.5.0 以本包为硬依赖，两包需同时安装。
- 旧版独立安装的 `conflictmodlist`、RFFPlus、ClickFix、GlowStickOnBodyRestored、CyberScouts、RandomLevel、CustomLobbyCode、DropItemEverywhere、StackProMax 已内置，可由部署流程移除，保留 `Hikaria.Core`。

以下上游只作行为参考、署名或移植来源，与原包同名同作者发布物互不覆盖。上游包内均未发现 LICENSE 或授权声明，仅为署名，不构成授权确认，也不对平台审核结果作任何保证。

- **Flowaria** — Click 1.0.2（`https://thunderstore.io/c/gtfo/p/Flowaria/Click/`）是 ClickFix 点击修复的挂点与思路来源，独立实现，不覆盖原版 Click。加载前校验 `eTimedButtonClickType` 四值顺序，不符则失败关闭、不装补丁。菜单按钮在 `CM_TimedButton.SetupCMItem` 前后都写 `Instant + 0`，并在点击前再次断言，覆盖原生 setup 重写的按压时长。跳过提示改为正阈值 `1 ms`（取原值与 1 ms 较小者），并以一次性门控在每轮 `PUI_SkipText.Setup` 只触发一次回调。世界长按交互保持原样。
- **Brandonious** — Rainbow_Scouts 1.0.1（`https://thunderstore.io/c/gtfo/p/Brandonious/Rainbow_Scouts/`）提供侦察兵触须换色的挂点（`ScoutAntennaDetection.UpdateTendrilState` Postfix）与「随机艳色过渡」理念参考。本包内的赛博侦察兵触须为独立实现，来源为 `CyberpunkScoutTendrils` 0.1.x 源码线，源码声明不包含其代码或资产。每个侦察兵独立状态与限频，多侦察者可错峰刷新，而非全局静态计时器。可配置调色板、固定或随机取色与间隔、平滑渐变、亮度呼吸，可选材质发光路线，停用、离场与卸载时还原原始颜色并清理陈旧状态。
- **Localia** — GlowStickOnBody 1.2.3（`https://thunderstore.io/c/gtfo/p/Localia/GlowStickOnBody/`）的作者，本包内为其完整移植，保留中文配置、彩虹变色与自定义色组。
- **Hikaria / Mamizu1028** — Hikaria.Core 的 ReceiveAmmoGiveFix 提供弹药补给修复的公式与行为参考。本包内置版只看本机，并在检测到 Hikaria.Core 同类补丁时自动退让，同时额外覆盖 Fusion 地图弹药站预裁剪。
- **AuriRex** — The Archive 提供自定义大厅码模板变量命名参考及 IL2CPP 伤害链路理解参考。
- **BepInEx** 团队与 GTFO 模组社区。
