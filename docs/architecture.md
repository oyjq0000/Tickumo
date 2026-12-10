# Tickumo 架构调整和验证

## 源码与构建

| 目录 | 职责 |
|---|---|
| `Core/` | 启动、兼容性设置、文本配置备份和主时区 |
| `Calendar/` | 历法、节气、黄历、节假日数据 |
| `Agenda/` | 日程行、文件事务、日期展开和提醒查询 |
| `Sync/` | 通用对账、同步协调、飞书及 CalDAV 适配 |
| `UI/` | 日历面板、设置与各业务弹窗 |
| `Taskbar/`、`Interop/` | 覆盖窗、定位和绘制，Windows API 与 DPAPI |
| `Shared/`、`Tests/` | 主程序和 Bridge 共用的 JSON、日程锁，以及主程序自测 |

构建使用 Windows 内置 C# 编译器。主程序、MCP Bridge 各自编译，共用源码编进两个可执行文件。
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

读取失败或不完整时保留上次对账状态。批量删除、远端列表突然全空或本地文件存在坏行而要删除远端资源时，
需要在界面确认当前这轮计划。确认后仍会重新读取远端，并核对日程文件是否变化。
断网后重试用稳定 UID 识别先前成功的新建，已发生变化的 ETag 会阻止覆盖或删除远端新版本。

目前每个配置支持一个 CalDAV 账号、一个只读订阅和一个专用双向日历。
百分号编码、服务端报告范围及创建日历能力随服务实现而异。标准发现和事件协议依据 RFC 实现，
参考 Outlook CalDav Synchronizer 文档中的 iCloud 地址与发现流程。代码独立实现，仓库沿用 MIT。
[RFC 4791](https://www.rfc-editor.org/rfc/rfc4791.html) · [RFC 5545](https://www.rfc-editor.org/rfc/rfc5545.html) ·
[RFC 6764](https://www.rfc-editor.org/rfc/rfc6764.html) · [Outlook CalDav Synchronizer](https://github.com/aluxnimm/outlookcaldavsynchronizer)
