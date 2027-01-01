# Tickumo 项目结构

在仓库根目录执行构建命令。Windows 和 macOS 各自编译和发布，安装包名称、应用标识和本机数据目录保持独立。

| 位置 | 开发入口 | 验证与发布 |
| --- | --- | --- |
| [windows/](../windows/) | C#、WinForms、MCP Bridge，使用根目录的 [scripts/](../scripts/) 构建 | [Windows 开发指南](development.md) · [Windows CI](../.github/workflows/windows.yml) |
| [macos/](../macos/) | SwiftUI、AppKit，可用 Xcode 或命令行构建 | [Mac 指南](../macos/README.md) · [发布流程](../macos/RELEASING.md) · [Mac CI](../.github/workflows/macos.yml) |
| [common/](../common/) | 伙伴素材、额度插件清单、历法和假日文件 | 修改共用资源后验证两个平台 |
| [docs/](./) | 用户指南、官网、协议、[品牌素材](brand/README.md)和[产品对比](macos-comparison.md) | 本机构建结果放在 `artifacts/windows/` 和 `artifacts/macos/`，不提交 |

Windows 使用根目录的 [VERSION](../VERSION) 和 `v*` 标签。Mac 使用 [Info.plist](../macos/Tickumo/Info.plist) 和 `macos-v*` 标签。发布 Mac 版时保留 Windows 的 Latest 指向。

## 数据从哪里来

- **共用素材**  两端构建都读取 [伙伴动画](../common/companion/animations.json)及 [CC Switch 清单](../common/quota-plugins/cc-switch/plugin.json)。打包时保持各自的资源名称。
- **历法**  Windows 从 .NET 计算农历，Mac 读取 [离线表](../common/lunar.csv)。可用 [导出脚本](../common/export-lunar.ps1)重新生成。Mac 的[资源脚本](../macos/scripts/resources.sh)从 [Windows 历法源码](../windows/Calendar/)提取节气和黄历表。Mac 另打包 [holiday-cn 假日文件](../common/holidays/)。构建时保留这些目录。
- **格式兼容**  Mac 测试在装有 PowerShell 时编译 Windows 的 [AgendaLine.cs](../windows/Shared/AgendaLine.cs) 和 [ConfigBundle.cs](../windows/Core/ConfigBundle.cs)，验证日程往返及 Windows 备份导入。改变字段时同步更新两端测试。

## macOS 源码

[Tickumo.swift](../macos/Tickumo/Tickumo.swift) 负责启动菜单栏应用、MCP 或更新辅助进程。其余 Swift 文件放在 `macos/Tickumo/` 下的功能目录。Xcode 分组与磁盘目录一致，新增文件时也要加入 Tickumo 构建目标。

| 目录 | 职责 |
| --- | --- |
| `App/` | 应用状态、菜单栏、主辅时区和设置 |
| `Calendar/` | 月历、黄历、节气、休班和翻月 |
| `Agenda/` | 本地记录、快记、提醒和 MCP 工具 |
| `Connections/` | Apple 日历、ICS、CalDAV、飞书和同步 |
| `Desktop/` | 桌面卡片、窗口及全局快捷键 |
| `Companion/`、`Quota/` | 桌面伙伴、动画、额度来源与缓存 |
| `Backup/`、`Updates/` | 备份还原、Windows 导入、首次引导、安装和回滚 |

[测试和样例](../macos/Tests/)与[构建脚本](../macos/scripts/)不参与应用目标编译。[Updates/](../macos/Updates/) 只放发布验证用的公钥，更新实现放在 [Tickumo/Updates/](../macos/Tickumo/Updates/)。

## Windows 源码

主程序与 [MCP 桥接入口](../windows/ChinaClockMcpBridge.cs)共用部分 C# 代码。[辅助工具](../windows/tools/)用于图标生成、专项验证、截图和本机部署。下面的同步、任务栏和历史验证记录针对 Windows 版。

| 目录 | 职责 |
|---|---|
| `windows/Core/` | 启动、兼容性设置、文本配置备份和主时区 |
| `windows/Calendar/` | 历法、节气、黄历、节假日数据 |
| `windows/Agenda/` | 日程行、文件事务、日期展开和提醒查询 |
| `windows/Sync/` | 通用对账、同步协调、飞书及 CalDAV 适配 |
| `windows/Quota/` | 订阅实例身份、内置插件清单与路由、CC Switch 只读适配、额度快照、查询调度与故障隔离 |
| `windows/UI/` | 日历面板、设置与各业务弹窗 |
| `windows/Taskbar/`、`windows/Interop/` | 时钟覆盖窗、定位与绘制、宽时钟占位与恢复、Windows API 与 DPAPI |
| `windows/Shared/`、`windows/Tests/` | 主程序和 Bridge 共用的 JSON、日程锁及日程行写入校验，以及主程序自测 |

主程序和 MCP Bridge 分别用 .NET Framework 的 C# 编译器构建，共用源码编进两个可执行文件。主程序还会嵌入用 MSVC x64 和 Windows SDK 构建的原生任务栏恢复程序。具体步骤见[编译与验证](development.md#编译与验证)。
安装、启动和数据目录沿用 `ChinaClock`，旧设置键、日程格式、飞书映射文件和 MCP 标识沿用原格式。
自测和打包通过同一套脚本，ZIP 在生成后检查文件集合和散列。

## 日历同步

飞书继续使用既有鉴权、事件映射、状态文件和重试流程。飞书和 CalDAV 共用纯对账规则及双向写入互斥。
`ICalendarSyncAdapter` 暴露快照与带版本的写入操作，后续接入其他服务可复用 `CalendarSyncRound`，
将授权、传输和各平台事件映射保留在各自适配器中。

CalDAV 通过 WebDAV 发现账号目录和日历，支持直接填日历地址。读写直接连接服务端。
日历对象以 UID 识别，ETag 检测两轮之间的远端变化，并在写入时通过条件请求防止并发覆盖。
更新基于原始 VEVENT，保留本地模型未使用的属性，例如地点、说明、闹钟和扩展属性。
遇到复杂重复、未知时区规则或会议邀请时仅处理可安全投影的内容，保护相应远端资源。

读取失败或不完整时保留上次对账状态。批量删除或远端列表突然全空时，需要在界面确认当前这轮删除计划。
若本地文件存在坏行且计划删除远端资源，CalDAV 需要确认，飞书暂停删除并要求先修复坏行。
确认后仍会重新读取远端，并核对日程文件是否变化。
断网后重试用稳定 UID 识别先前成功的新建，已发生变化的 ETag 会阻止覆盖或删除远端新版本。

目前每个配置支持一个 CalDAV 账号、一个只读订阅和一个专用双向日历。
独立 ICS 订阅只读展示，不进入本地日程文件、提醒、MCP 或其他同步服务；链接与缓存按当前 Windows 用户加密保存，更新失败时沿用最近一次成功缓存。
百分号编码、服务端报告范围及创建日历能力随服务实现而异。标准发现和事件协议依据 RFC 实现，
参考 Outlook CalDav Synchronizer 文档中的 iCloud 地址与发现流程。代码独立实现，仓库沿用 MIT。
[RFC 4791](https://www.rfc-editor.org/rfc/rfc4791.html) · [RFC 5545](https://www.rfc-editor.org/rfc/rfc5545.html) ·
[RFC 6764](https://www.rfc-editor.org/rfc/rfc6764.html) · [Outlook CalDav Synchronizer](https://github.com/aluxnimm/outlookcaldavsynchronizer)

## 桌面伙伴、订阅额度与插件边界

桌面伙伴和订阅额度在「设置 → 桌面」独立启停，也可右键悬浮窗分别关闭。两者共用一个分层悬浮窗。单开伙伴时不加载额度服务，单开额度时不加载角色资源，全部关闭后释放两者。

角色仅 `idle` 为必需动作，其余内置或外部动作缺图时不进入播放队列；刷新与预警缺图回落待机，互动轮播跳过不可用项，外部清单可用 `enabled: false` 主动停用可选动作。`idle / working / warning` 三组在首屏前常驻，其余动作在窗口显示后由线程池逐组预热并保留缓存，避免互动时同步解码和重复加载；重新加载自定义形象时整体替换缓存。`drag / sleep` 是持续状态，拖动期间的单次动作最多暂存一个；日程提醒、用户保存日程和打开人物入口的日历分别触发独立动作，系统功能不依赖图片是否可用。内置翻日历第 8–10 帧按 `fit` 等比叠加主时钟当天日期；进入拖动立即重绘，避免沿用上一待机帧。
额度查询以严格规范的 `ProviderInstanceID` 区分具体订阅实例，另用 `ConfigRevision` 和操作号隔离换 Key／Base URL 及停用后的在途结果；设置勾选、快照和失败缓存不以显示名称或列表下标作为身份。
CC Switch 是可信内置只读插件：`common/quota-plugins/cc-switch/plugin.json` 在构建时嵌入程序，注册表校验清单、按 `ProviderKind` 路由，并只在发现或查询时创建适配器。首次使用自动发现已启用查询的来源，当前使用优先且最多三个，无需填写 Token 或接口地址；重新扫描只读本地配置，不发起额度请求。默认每分钟定时查询已选来源，用户可调整频率或立即手动刷新，不监控 Token 文件变化。重置时间与更新时间统一经 `MainClock.ConvertFromUtc()` 转换为主时区。第三方扩展拟采用受限 JavaScript 和独立宿主进程，人物形象继续使用纯资源包。当前并未开放第三方 JS 插件安装或网络执行。
主程序不引入 JS 引擎或第三方运行 DLL。内置清单格式、统一快照、第三方插件的网络安全、不可变批准对象、严格 IPC、引擎验证和开放前阻断条件见
[额度插件协议 v1 设计草案](quota-plugin-protocol-v1.md)。

## 设置与任务栏时间

设置窗由 `SettingsForm` 和 `RowSheet` 组织六个页面，`PanelPalette` 与 `SettingsStyle` 负责配色和控件绘制。设置窗默认靠工作区右下角，外观页优先在左侧预览月历。`AnchoredColorDialog` 让自定义强调色和额度配色共用同一套选色框定位逻辑。

`TaskbarTimeDialog` 分为「显示格式」和「字体与位置」两页，共用实时预览。`ClockTemplate` 提供模板和自定义字段解析，`ClockPixelEditor` 处理字号、内容宽度和偏移输入。有效设置即时保存，格式无效时保留本次编辑前的有效值。

默认按原生时钟宽度覆盖。用户开启[宽时钟模式](guide.md#宽时钟模式)后，`WideClock.cs` 检查主屏任务栏布局，仅在需要额外空间且支持扩展时缩短任务栏内容子窗口。`WideClockReservation.cs` 记录占位归属和尺寸，`WideClockGuard.cs` 在占位前启动并确认恢复程序就绪。若启动失败，先回到原宽度，4 秒后可重试。正常释放占位时通知辅助进程退出。若主程序意外结束，`TickumoClockRestore.c` 会核对占位标记并尝试恢复原宽度。

## 验证记录

以下为历史基线，当前验证入口见[开发指南](development.md#编译与验证)。

| 范围 | 结果 |
|---|---|
| 桌面伙伴动作衔接与活跃度（2026-12-19） | 主程序 542 项、CalDAV 41 项、飞书 16 项、MCP Bridge 77 项、协议 36 项，共 712 项通过。另验证全屏时钟恢复、连续点击、动作收尾与三档设置保存。 |
| Windows 构建与本地 CI 步骤 | 原日历同步基线：主程序 260 项、CalDAV 20 项、MCP Bridge 73 项、MCP stdio 回环 26 项通过。另通过主时区反射检查和 ZIP 文件及 SHA256 校验。 |
| 桌面伙伴、额度、ICS 与设置界面完整回归（2026-12-17） | 主程序 526 项、CalDAV 41 项、飞书 16 项、MCP 77 项、协议 36 项，合计 696 项通过；全屏恢复与额度演示关闭退出检查通过。实际界面核对三条额度、第一时区重置时间和更新时间，以及任务栏时间弹窗、等宽下拉框、月份标题与圆角按钮。 |
| 原版数据升级 | 用 `2f42cfd` 生成设置、DPAPI 飞书凭据、含旧别名的日程和飞书映射状态。新版读取成功，三个文件的散列一致。 |
| CalDAV 网络回归 | 回环 HTTP 覆盖认证失败、离线恢复、部分写入重试、重复同步、ETag 冲突、远端属性保留、误删保护、只读缓存和夏令时。 |
| 实际 CalDAV 服务 | 本机 Radicale 3.9.3 通过认证、发现和日历创建。使用同步引擎验证导入、上载、重复实例展开、保留时长与附加属性的修改，以及删除后重复同步。 |
| Win11 图形界面 | 在 26300、96 DPI 下检查深浅主题。通过 CalDAV 窗口测试失败认证后重新连接、创建和选择日历、保存加密凭据及立即同步。任务栏定位、置顶恢复及面板开关见性能记录。 |

本地验证通过后，基线 `8c1ef0a` 的 GitHub 托管 CI 已通过。[基线 Windows CI](https://github.com/oyjq0000/Tickumo/actions/runs/48471771535)
后续审核问题和回归结果见 [8c1ef0a 审核修复](audit-8c1ef0a.md)。

真实 iCloud、飞书、Nextcloud 与 Synology 账户，Win10 实机、多显示器和多 DPI、实际 Explorer 重启及虚拟桌面切换待验证。
本次验证使用独立数据目录。正式发布包由带版本标签的 CI 构建生成。

## 已知限制与后续验证

- 双向日历只管理本地行格式可表示且可安全更新的事件。服务端展开的复杂重复和受保护资源显示为「远端只读」。
  订阅仅覆盖约过去两个月至未来一年。服务端未正确展开重复事件时保留最近一次成功缓存。
- 多个远端事件可能映射成同一条本地日程。CalDAV 保留每个 UID；从本地删除这一条合并展示的行时不会批量删除对应远端事件。
- 正式发布前，优先以专用 iCloud 日历验证移动设备对同一事件的编辑和删除，再验证 Nextcloud、Synology 及 Win10/11 实机矩阵。
  UIA 复探和长期桌面恢复可继续用性能脚本采集数据。

[Windows 性能记录与复测脚本用法](performance.md)
