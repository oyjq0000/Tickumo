# 刻豆 · Tickumo

<img src="docs/brand/icon.svg" alt="刻豆：橙色折角小豆子" width="112" height="112">

**小小一颗，记着每一刻。**

[![CI](https://github.com/oyjq0000/Tickumo/actions/workflows/windows.yml/badge.svg)](https://github.com/oyjq0000/Tickumo/actions/workflows/windows.yml)
[![Release](https://img.shields.io/github/v/release/oyjq0000/Tickumo)](https://github.com/oyjq0000/Tickumo/releases/latest)
[![License](https://img.shields.io/badge/License-MIT-FF6B28.svg)](LICENSE)
[![Website](https://img.shields.io/badge/%E5%AE%98%E7%BD%91-oyjq0000.github.io%2FTickumo-291D36.svg)](https://oyjq0000.github.io/Tickumo/)

时钟 · 农历 · 日程。刻豆是一款轻量的 Windows 任务栏时钟与日历工具，原名「中国时间」。
官网：**<https://oyjq0000.github.io/Tickumo/>** · 下载：[Releases](https://github.com/oyjq0000/Tickumo/releases/latest) · 反馈：[Issues](https://github.com/oyjq0000/Tickumo/issues)

**A tiny Windows taskbar clock replacement that shows China Standard Time (UTC+8) by default, with a configurable timezone and a Chinese lunar calendar flyout** — 农历、节气、节日、干支、法定假日调休、日程备忘与提醒。

把 Windows 11 任务栏右下角的系统时钟替换成**中国标准时间（北京时间 UTC+8）**（主时区可在设置中指定为其他时区），点击弹出月历面板，
单击日期还可查看**当日详情卡片**（农历/节日/假期/日程/黄历/物候/月相/每日一言）。
任务栏停靠在 下/左/顶/右 均自动适配；本机时区≠主时区时，悬停提示与日历面板顶部自动附显**本地时间**（一致时自动隐藏防重复）。
C# / WinForms / .NET Framework 4.8，主程序以单个 EXE 发布，零第三方运行依赖。退出程序后恢复原生任务栏时钟。

[品牌图形、配色与名称说明](docs/brand/README.md)

**目录**：[截图](#截图) · [功能](#功能)（[任务栏时钟](#任务栏时钟替代原系统时钟) / [日历面板](#日历面板左键单击时钟打开关闭) / [飞书日历同步](#飞书日历同步日程--飞书日历手机可看可改) / [MCP 接入](#mcp-接入本地-ai-读写日程面向开发者)） · [安装与使用](#安装与使用) · [配置文件](#配置文件) · [构建与自测](#构建与自测) · [数据来源与致谢](#数据来源与致谢) · [已知限制](#已知限制)

## 截图

| | |
|---|---|
| <img src="docs/day-detail.png" alt="月历面板与当日详情卡片" width="560"> | |
| 月历面板 + 当日详情卡片：农历 / 节气 / 休班角标 / 日程圆点；卡片含黄历、倒数、年度进度 | |
| <img src="docs/panel-light.png" alt="浅色面板" width="300"> | <img src="docs/panel-dark.png" alt="深色面板" width="300"> |
| 月历面板 · 浅色（强调色可自定义，图中为品牌橙） | 深色模式跟随系统 |
| <img src="docs/agenda-list.png" alt="近期日程" width="300"> | <img src="docs/picker.png" alt="年月选择器" width="300"> |
| 近期日程：未来 14 天清单 | 标题栏下钻：月历 → 选月 → 选年 |
| <img src="docs/settings.png" alt="设置窗口" width="360"> | <img src="docs/feishu-sync.png" alt="飞书同步状态卡片" width="300"> |
| 设置窗口（时钟页：主时区可勾选「跟随系统」） | 飞书同步状态卡片：已连接 · 自动同步中 |
| <img src="docs/clock.png" alt="任务栏时钟" width="200"> | <img src="docs/agenda-editor.png" alt="日程编辑器" width="260"> |
| 任务栏时钟：窄槽位自动切成三行，时间保住可读字号 | 双击日期编辑日程（支持每年/农历重复） |

## 功能

### 任务栏时钟（替代原系统时钟）
- 时间行格式可配置：秒/星期/日期行显隐，支持自定义 DateTime 格式串；**默认跟随系统 12/24 小时制**（en-US 系统显示 4:18 PM 同款形态）
- **主时区可指定**：默认北京时间，可勾选「跟随系统」（与 Windows 时区一致，程序运行中改系统时区会自动跟上），也可在下拉里改选其他城市（取消勾选即恢复原选）；任务栏时钟、日历面板、日程与到点提醒全部跟随，时区数据带夏令时自动换算
- **任务栏四边适配**：停靠在 下/左/顶/右 自动检测（Win10 原生四边；Win11 需 ExplorerPatcher 等），定位/找钟/底色采样/面板锚点全部跟随
- **找钟三通道**：Win10 原生/ExplorerPatcher 走 `TrayNotifyWnd→TrayClockWClass` 类名直连（不随系统语言变化）；Win11 XAML 时钟走 UIA（兼容"17:22"时间开头与"系统时钟,""System clock,""Clock "等各语言名称前缀）；兜底几何估算（Win10 自动预留时钟右侧的操作中心带，Win11 不预留——OS 版本读注册表判定，不受无清单 exe 的版本谎报影响）。实测失败自动重试，成功后定期刷新，explorer 重启/挪任务栏自动跟上
- **本地时间**：本机时区≠主时区时，悬停时钟提示与日历面板顶部（大时间右侧）自动显示本地时间（可在设置关闭；与主时区一致——同 Id 或同偏移——自动隐藏防重复；不上任务栏——字号太小看不清）
- **第二时区双时钟**：时钟下追加一行其他时区（UTC/东京/纽约等，标签可改）
- **点击行为可配置**：左键/中键分别映射到 日历面板/设置/新建日程/无操作（中键默认打开设置）；右键菜单可直跳 Windows 日期时间设置
- **全局热键**：`Ctrl+Alt+C` 随时开/关日历面板（设置可关；被其他程序占用时静默跳过）
- **悬停提示**：完整日期 + 农历 + 干支时辰 + 节日/节气 + 假期倒计时 + 距下一节气 + 数九/三伏/物候 + 本地时间
- 背景色自动适配任务栏（深色/浅色主题、Mica 材质采样）；explorer 重启自动对位；点击不抢焦点；**explorer 重启后托盘图标自动恢复**
### 日历面板（左键单击时钟打开/关闭）
- **多月滚动卡片流**（优效日历式）：每个月是独立视觉块（月标题 + 周头 + 6×7 网格，块间分隔），
  **滚轮连续滚动**浏览相邻月份（像素级平滑，可停在任意位置不回弹；滚动时顶部显示当前月份提示，
  停止后当前月标题以强调色突出）；点月块标题逐级下钻年月选择器，方向键/卡片翻日跨月时视口自动滚动跟随
- 农历、节气、节日、干支纪年月日**与时辰**；今天强调色圆圈；周数列（可选，每月块自带）
- **当日详情卡片**（优效日历式）：单击某天，面板旁边弹出独立圆角卡片——大字日期（查看今天时为强调色）、节日/节气、**物候（七十二候）**、**数九/三伏**、休/班原因、假期倒计时**胶囊徽章**、**倒数日胶囊**、当天日程（可一键编辑）、
  **黄历**（宜/忌彩色标签·十二建星、冲煞·**二十八星宿**、纳音五行、值神黄道/黑道、**喜神/财神方位**、**彭祖百忌**）、**月相**、**每日一言**（古典名句按日轮换）、**年度进度条**（第几周/第几天/百分比）；
  查看**今天**时附**今日已过/剩余时长与当日进度条**；卡片上 `‹` `›` 逐日翻看，再点同天/Esc/× 收起
- **年月选择器**：点任意月块标题逐级下钻（月历 → 选月 → 十年选年），滚轮按当前层级翻页，
  点空白/Esc 收起——与 Windows 自带日历 / WinUI CalendarView / v-calendar 同款交互
- **键盘导航**：方向键移日（跨月时视口滚动跟随）、PgUp/PgDn 翻月、`T` 回今天、`Enter` 打开当日卡片、Esc 逐级收起
- **可拖动**：按住面板头部（大时间/日期区）拖动到任意位置，位置自动记忆（拔掉显示器等拓扑变化自动收回屏幕内）
- **月历格**：农历小字常显（节日/节气当天不再被顶掉，第二行着色显示）、悬停高亮、休/班圆角角标、日程圆点
- **日程备忘**：详情卡片上"+ 添加日程 / ✏ 编辑日程"图标按钮编辑（日期格不响应双击，连点浏览不误弹编辑窗），
  格底圆点标记，悬停显示清单；支持一次性、跨天区间、`每年 MM-DD`（公历每年）、`农历 MM-DD`（农历每年）、`倒数 yyyy-MM-dd`（倒数日）、`提前 N`（提前 N 天提醒）六种格式
- **近期日程**：底部按钮打开未来 14 天清单（显示日程时间与倒数日），点条目跳转那天
- **日程提醒**：当日日程弹托盘气泡；内容开头带 `HH:mm` 的到点单独提醒（可设**提前 1~30 分钟**，提前窗口标题"即将开始"）；**点击气泡 = 稍后提醒**（5 分钟后重弹）；`提前 N` 条目在目标日前 N 天弹横幅
- **休/班角标**：法定假日与周末标"休"、调休补班标"班"；悬停显示节日名
- 深色模式跟随系统（可强制，改后立即生效），强调色自定义；面板各视图均支持失焦回退

### 假日数据
- 角标优先级：**手动配置 > 在线数据（自动更新）> 内置规则**，都没有时周末标"休"
- 自动接入 [holiday-cn](https://github.com/NateScarlet/holiday-cn)（依据国务院公告的开源数据集）：
  每日拉取当年+次年数据（jsDelivr/raw 多镜像），公布次年安排后**无需更新程序**角标自动跟上
- 内置 13 天法定假日兜底（2025 年起施行的放假办法：元旦1、春节4 含除夕、清明1、劳动节2、端午1、中秋1、国庆3），
  对所有生效年份恒定生效，离线/新年份不再漏标；**年度调休**（补班/连休）由在线数据或 `holidays.txt` 补充

### 飞书日历同步（日程 ↔ 飞书日历，手机可看可改）
- 日程（`agenda.txt`）与**飞书日历**双向同步：日程以真实日历事件出现在飞书 App / PC 的
  日历视图里（独立共享日历「刻豆 · 日程」，可整日历显隐/配色，不与你其他日历混杂）；
  手机上直接增删改日程，任务栏时钟的日历/提醒自动跟上；电脑端改动也自动推回云端
- **隐私优先**：数据只写入**你自己飞书租户**的日历，不经过任何第三方服务器；
  应用凭据由你在开发者后台创建**自己的应用**获得（个人版/免费版租户即可），
  App Secret 经 **DPAPI 按当前 Windows 用户加密**落盘，明文不保存、换机需重填；
  程序只访问它自己创建的那一个共享日历，你飞书里的主日历与其他日历**完全不动**
- 三步接入（设置 →「假日与日程」→「飞书同步…」，全程约 3 分钟，**无需发布版本**）：
  1. 在[飞书开发者后台](https://open.feishu.cn/app)「创建企业自建应用」（个人版/免费版租户即可，
     名称随意）；左侧**「添加应用能力」→ 添加「机器人」**（日历接口的应用身份必需）
  2. 左侧「权限管理」→「批量导入/导出权限」→ 粘贴弹窗里一键复制的 JSON 并确认新增权限：
     ```json
     { "scopes": { "tenant": [ "calendar:calendar", "contact:user.id:readonly" ] } }
     ```
     （也可在「开通权限」里逐个搜索 `calendar:calendar` 日历 / `contact:user.id:readonly`
     手机号查用户 ID）；权限显示「待管理员审核」时，到 [管理后台](https://admin.feishu.cn)
     → 应用审核 通过（个人租户你自己就是管理员）；顶部"应用发布后方可生效"提示可先忽略
  3. 回到弹窗填 App ID / App Secret / **你的飞书手机号** →「连接并开始同步」：
     自动创建共享日历「刻豆 · 日程」、把你加为日历编辑者（手机端可直接编辑）、首次全量上传；
     首次连接后到飞书客户端「日历」里**订阅**「刻豆 · 日程」（共享通知里点一下即可，
     仅此一次）
- 格式映射覆盖一次性、全天与定时跨天、简单公历年度重复、倒数和提前提醒。定时跨天事件在飞书覆盖到结束日，本机每天按行内时间提醒。农历条目和夏令时跳时空档里的定时条目保留在本机。飞书中新建的未来年度系列到首次发生日期才导入。
- 批次读完所有分页后才对账。已关联的日程按飞书事件 ID 追踪，状态丢失时重新采纳相同日程。两端都改时保留两个版本。在「日程管理」直接编辑原行时，只有原行和已同步的远端版本能确认，才会更新原事件。改开始时间时保留原时长。同一轮同步前先删再新增日程时，会保留原会议，并同步独立的新日程。
- 删除前复核远端日程和参与人。有同步历史且本地可同步日程归零时，先保留原映射。请核对文件和云端日程，再从同步窗口确认。文件或远端版本变化后需重新确认。遇到多个远端事件对应同一行、重复系列、附加信息或参与人无法核对时，远端事件会保留，可以在飞书中处理。旧版已经丢失结束日的日程可从原备份恢复，然后核对飞书时段。
- 「设置 → 数据与备份」可导出带完整性校验的备份。导入会预览各段记录，清空日程需单独确认，导入前的日程会保留恢复副本。双向同步暂停后，可在核对两端日程后到同步设置恢复。
- **故障持久可见**：同步失败会一直显示在弹窗与设置页「飞书同步」行；按错误类别给出
  对应动作——权限缺失 → 引导开通 `calendar:calendar` 后重试；凭据失效 →「更换凭据」；
  应用没加机器人 → 提示到后台「添加应用能力 → 机器人」后重试；日历被删 →
  「重新连接并建日历」；「修复并重试」= 重新授权日历 + 立即同步（**不建新日历**）
- 轮询间隔 1/2/5/10/30 分钟可调，默认 10 分钟。大日历的完整分页、事件核对与写入会增加 API 请求。日程编辑器保存后立即推送。
  断网/未配置时完全本地运行（离线改动联网后自动补推）
- **弹窗组不置顶**（设置窗与全部弹窗统一）：切到浏览器/编辑器时整组沉到后面不再遮挡，
  任务栏条目 / Alt-Tab 随时找回；**再点时钟或托盘图标会把弹窗组拉回最前**（设置窗打开
  期间点时钟=拉回弹窗而非开面板）。若时钟窗被系统误禁用（弹窗模态链的边界行为），
  程序每秒自检自动恢复，无需重启。已保存的 Secret 在输入框显示 ● 占位掩码（真实值
  永不回显），清空重输即更换；接入教程是独立弹窗（已连接后在「更多 ▾ → 接入教程」
  随时可看）
- **提醒**：本机托盘提醒不受影响（到点/提前量/稍后提醒照旧）；飞书端的日程提醒由
  你在飞书日程详情里自行设置（应用创建的事件，提醒设置仅对创建者身份生效，
  这是飞书日历的平台限制）；`提前 N` 条目本机在目标日前 N 天弹横幅
- 断开连接清除本机凭据与映射状态，云端日历与本地日程都不动；重新填入凭据可复用原日历
  （已有授权时手机号可留空）

### CalDAV 与 iCloud 日历（主线源码）

CalDAV 由当前主线源码提供。标记为 v1.5.1 的正式下载包提供飞书日历同步。

打开 **设置 → 假日与日程 → CalDAV · iCloud**。iCloud 使用默认地址 `https://caldav.icloud.com/`、
Apple 账户和应用专用密码。Apple 账户须先启用双重认证。Nextcloud、Synology 等服务填写其 HTTPS
CalDAV 地址，使用对应账户或应用密码。可在 Apple 的说明中查看密码生成步骤。[Apple 支持](https://support.apple.com/zh-cn/102654)

1. 点击 **测试并查找日历**。可以选一个已有日历作 **只读订阅**。事件显示在月历详情和近期日程中，标有「订阅」。
2. 如需 **双向同步**，先暂停飞书自动同步，再点击 **创建「刻豆」日历**。服务端未开放创建时，手动建一个「刻豆」日历后重新查找。只读和双向可同时使用不同的日历。
3. 点击 **保存配置**，再点 **立即同步** 或等后台更新。配置完成后每五分钟自动更新，本地编辑可提前触发同步。遇到删除保护时，先核对两端日程，再在窗口中重试并确认。

只读订阅使用服务端展开的重复实例，时间范围约为过去两个月至未来一年。最近一次成功读取的结果可离线查看，
与本地编辑、提醒、MCP 及飞书上传隔离。双向同步覆盖可表示为本地日程行的全天、跨天、定时和简单公历每年重复事件。
复杂重复规则、未来才开始的远端年度重复和会议邀请会保留在服务端。服务端能展开的实例会标为「远端只读」。
日程行无法唯一识别改名时会保留两个版本，供用户核对。新绑定使用当前主时区，重新绑定同一个日历时使用它已保存的时区。
受账号、服务端或 Windows 环境限制的验证情况见 [架构与验证记录](docs/architecture.md) 和 [复审修复记录](docs/reaudit-f4dd075.md)。

### MCP 接入（本地 AI 读写日程，面向开发者）

以 **MCP（Model Context Protocol）stdio server** 形式把日程暴露给本地 AI 宿主（ZCode / Claude Desktop / Cursor 等）：
让 AI「看看我这周有什么安排 / 把明天 15:00 的评审记到日历」成为一行配置的事。

**架构（文件为中心，零 IPC，天然跨平台）**：AI 宿主把 `ChinaClockMcpBridge.exe` 作为 stdio 子进程拉起；
读操作直接解析 `agenda.txt`（主程序没运行也能用）；写入工具经 参数校验→语义去重→原子写（临时文件 + Replace）
回写同一文件，主程序提醒扫描（15 秒）检测 `LastWriteTime` 变化自动重载——提醒与面板无需重启即生效。
macOS 端复用同一份协议与工具定义（bridge 换运行时各写一份即可）。

数据目录解析顺序：`CHINA_CLOCK_DATA_DIR` 环境变量（测试/便携/双端共享用）> Windows `%APPDATA%\ChinaClock` >
macOS `~/Library/Application Support/ChinaClock` > Linux `~/.config/ChinaClock`。

快捷入口：设置窗口 →「数据与备份」→「MCP 接入（本地 AI）」→**复制接入配置**（自动探测 bridge 路径生成 JSON 片段）。

提供 6 个工具（入参一律结构化 `yyyy-MM-dd`，不接受自然语言日期——解析交给 AI）：

| 工具 | 参数 | 说明 |
|---|---|---|
| `agenda_list` | `from` / `to`（默认今天起 7 天，窗口上限 60 天自动截断）、`kind`（all/once/yearly/lunar/countdown） | 窗口内全部日程（一次性/跨天/公历每年/农历每年自动展开到发生日）+ 全部未来倒数日；每条附 `ref`（agenda.txt 原始行） |
| `agenda_search` | `query` | 全量关键词搜索（不分大小写），附 `ref` |
| `agenda_next` | — | 下一条未开始的日程（今天已过点的时间日程不算，全天日程今天即算） |
| `agenda_add` | `date`✱、`text`✱、`time`、`end_date`（跨天）、`recurrence`（none/solar_yearly/lunar_yearly）、`countdown`、`advance_days`（1~30）、`dry_run` | 语义重复（同日期+时间+内容，含别名/补位差异）拒绝并返回现有 `ref`；`dry_run=true` 只预览规范行；缺文件自动按格式规范新建 |
| `agenda_delete` | `ref` 或 `query`、`dry_run` | `ref`（读侧返回的原始行）精确定位；`query` 仅唯一命中时执行，多条命中拒绝并列出候选 |
| `agenda_update` | `ref`/`query` 定位 + 任意字段子集、`dry_run` | 未传字段继承旧值（跨天只改 `text` 保留区间）；`time` 空串清除时间、`advance_days:0` 清除提前提醒、`end_date` 空串改回单日；修改后与他人语义重复拒绝 |

写侧安全设计：所有写操作走「校验→语义去重→原子写」三步；`|`/换行/超长内容拒绝；改前返回新旧行对照
（`dry_run` 可先预览）；重复行合并为一条；注释与手工行原样保留，只在目标行上动刀；
agenda.txt 读取失败（文件被占用等）时写操作中止不落盘，绝不把读失败当成空文件覆盖真实日程；
主程序与 bridge 的写入共用同一把跨进程文件锁，与「日程管理」窗口的行级合并保存互不覆盖。

选择器去掉首尾空白后须有内容。布尔参数使用 JSON 的 `true` 或 `false`。公历或农历重复日程转为倒数日时，须在 `date` 提供目标日期。

接入示例（把路径换成你的实际编译位置）：

```json
// ZCode/.mcp.json、Claude Desktop (claude_desktop_config.json)、Cursor 同构
{ "mcpServers": {
    "china-clock": { "command": "D:/path/ChinaClockMcpBridge.exe", "args": [] }
} }
// macOS：command 指向对应平台的 bridge 可执行文件；数据目录同上解析规则
```

协议实现为 MCP 最小子集：`initialize` / `tools/list` / `tools/call` / `ping`，JSON-RPC 2.0 行分帧 UTF-8；
工具报错走 `isError:true` 的可读文本，调用方 AI 可自行修正重试。

## 安装与使用

要求：Windows 10/11，.NET Framework 4.8（系统自带），无需管理员权限。

1. 从 [Releases](https://github.com/oyjq0000/Tickumo/releases/latest) 下载带 `v` 标签的发布包
   （内含主程序 + MCP bridge + 接入配置示例 + SHA256 校验值；tag 与 commit 一一对应），或按下方命令自行编译
2. 双击运行（单实例），时钟即刻覆盖系统时钟；左键单击打开日历面板
3. 右键时钟 →「设置…」调整全部选项；「开机自启」可一键注册（HKCU Run）

### 从「中国时间」升级

应用显示名称与图标已更新为「刻豆 / Tickumo」，仓库也已更名为 [`Tickumo`](https://github.com/oyjq0000/Tickumo)
（旧地址 `ChinaTimeWidget` 的网页、git 与 Release 下载链接均自动跳转）。为继续识别已有配置，可执行文件
`TaskbarChinaClock.exe` / `ChinaClockMcpBridge.exe`、`ChinaClock` 数据与部署目录、开机自启注册表值，
以及 MCP 的 `china-clock` / `china-clock-agenda` 标识保持不变。
更新程序后继续使用原来的设置、日程、飞书同步配置和 MCP 接入配置，无需搬迁数据。

### 设置窗口

左侧分类导航（**外观 / 时钟 / 提醒与交互 / 假日与日程 / 数据与备份**）+ 右侧行式布局（标题 + 灰字说明 + 右侧控件），视觉跟随深浅色主题与强调色；改动**即时保存生效**（自定义时间格式、时区标签等文本框在失焦或回车后生效），无需点保存按钮。窗口头部可拖动，Esc 关闭。

| 操作 | 功能 |
|---|---|
| 左键单击时钟 | 打开/关闭日历面板（可在设置改为 打开设置/新建日程/无操作） |
| 中键单击时钟 | 默认打开设置（可配置） |
| `Ctrl+Alt+C` | 全局热键：开/关日历面板 |
| 悬停时钟 | 农历/节日/假期倒计时/节气倒数/数九三伏/本机时间提示 |
| 单击面板某天 | 打开/收起当日详情卡片（连点浏览时卡片稳定跟随；卡片 `‹` `›` 逐日翻看，Esc 逐级收起） |
| 滚轮（面板上） | 连续滚动浏览相邻月份，松手自动吸附对齐月界 |
| 方向键 / PgUp / PgDn / T / Enter | 面板键盘导航：移日 / 翻月 / 回今天 / 开卡片 |
| 点击面板标题（年月） | 逐级切换 月历 → 选月 → 选年 |
| 卡片"+ 添加日程 / ✏ 编辑日程"按钮 | 编辑当日日程备忘 |
| 点击日程提醒气泡 | 稍后提醒（5 分钟后重弹） |
| 面板底部"近期日程" | 未来 14 天日程清单 |
| 右键 → 设置… | 打开设置窗口（菜单精简为 设置/日历面板/系统时间设置/开机自启/退出；重新校准位置在设置窗「时钟」页） |
| 节假日配置 / 日程管理 | 节假日在设置窗弹窗的月历上直接点选 标休/标班（再点一次取消）；日程为结构化弹窗编辑；纯文本编辑保留为弹窗内可选入口 |
| 右键 → 退出（恢复系统时钟） | 移除覆盖，原生时钟即刻回来 |

## 配置文件

均在 `%APPDATA%\ChinaClock\`；设 `CHINA_CLOCK_DATA_DIR` 环境变量可整体指向独立目录，供测试/便携使用。

| 文件 | 说明 |
|---|---|
| `settings.ini` | 全部设置（时钟格式/主时区 MainTzId/主时区跟随系统 MainTzFollowSystem/第二时区/本地时间/周数/主题/强调色/点击行为/提醒提前量/全局热键等），由设置窗口维护；MCP bridge 读侧同样跟随 MainTzId 与 MainTzFollowSystem |
| `holidays.txt` | 手动休/班配置，**优先级最高**：`休 2026-10-01 2026-10-08`、`班 2026-09-27` |
| `agenda.txt` | 日程：`日期\|内容` / `开始 结束\|内容`（跨天） / `每年 MM-DD\|内容` / `农历 MM-DD\|内容` / `倒数 yyyy-MM-dd\|名称`，可加 `提前 N ` 前缀；内容开头可带 `HH:mm`；前缀另接受英文别名 `yearly`/`solar`/`lunar`/`countdown`/`advance N`（大小写不敏感，MCP/跨平台脚本友好；写侧始终输出中文规范形） |
| `agenda.txt.bak` | 上一次全量写盘前的自动备份（原子写失败可手动恢复；行级合并保存不产生此文件） |
| `holidays-cache.txt` | holiday-cn 在线数据缓存（自动维护） |
| `feishu-calendar-state.txt` | 飞书日历同步的事件映射状态（自动维护，勿手改；删除后下次同步自动重新对账） |
| `caldav-calendar-state-*.txt` | 每个双向日历的 UID、ETag 和基线，含该日历建立时的同步时区 |
| `caldav-subscription.txt` | 所选只读日历最近一次成功更新的本地缓存 |
| `caldav-protected.txt` | 双向日历中无法写成日程行的远端只读实例缓存 |
| `*.reminder-times` | 已验证的远端绝对提醒时刻，随对应的双向同步状态更新 |
| `reminder-log.txt` | 日程提醒历史（含飞书同步通知） |

## 构建与自测

Windows 上可运行 `powershell -File scripts/verify.ps1` 生成图标、编译主程序与 MCP bridge，执行其自测、
MCP 协议回环，以及飞书与 CalDAV 的本机 HTTP 回归。结果、图标预览与可执行文件保存在 `artifacts/windows/`。
GitHub Actions 在 PR 与主线更新时执行同样的验证，并检查发布包的内容和散列。

仅编译时运行 `powershell -File scripts/build.ps1`。脚本使用系统自带的 .NET Framework 编译器，
在仓库根目录生成独立的 `TaskbarChinaClock.exe` 和 `ChinaClockMcpBridge.exe`。用 `-OutputDirectory` 可指定其他输出目录。
主程序按职责组织源码，`Shared/` 的 JSON 解析器和日程文件锁编译进两个程序，发布包可直接运行。

- `TaskbarChinaClock.exe --selftest` 在独立数据目录验证历法、提醒、日程读写、同步规则、备份回滚和窗口几何，结果写入 `selftest-result.txt`。
- `TaskbarChinaClock.exe --caldav-selftest` 启动本机 HTTP 测试服务，覆盖发现、认证、离线重试、冲突、删除保护和时区。
- `ChinaClockMcpBridge.exe --selftest` 验证查询和写入，包括缺文件、共享写锁和读取失败。`mcp-bridge-test.ps1` 另通过 stdio 子进程验证真实工具调用。

本轮问题与测试记录见 [8c1ef0a 审核修复](docs/audit-8c1ef0a.md)。

应用图标为「刻豆」橙色折角小豆子：运行时托盘/窗体图标由 `AppIcon` 按目标尺寸独立绘制，16/20px 使用简化细节。
`make-ico.ps1` 直接复用源码中的 `AppIcon` 绘制实现，生成 `TaskbarChinaClock.ico`，供 `-win32icon` 编译期嵌入；
修改 `AppIcon.DrawMark` 后运行 `powershell -File make-ico.ps1`，再重新编译程序。品牌 SVG 与使用说明见 [docs/brand](docs/brand/README.md)。
另有主时区逻辑反射测试 `tz-logic-test.ps1`（先运行 `scripts/build.ps1`），校验时区解析/**跟随系统勾选**/非法 Id 回退/同偏移隐藏本机时间/ini 读写。
另有无鼠标视觉验证入口：`--show-panel` / `--settings`（或 `--settings:N` 直开第 N 页，0 外观 … 4 数据与备份）/ `--agenda-demo` / `--list-demo` / `--picker-demo` / `--day-detail`（日期详情卡片）/ `--feishu-demo`，
以及调试入口 `--pretend-dock:left|top|right`（强制按指定停靠边定位，无需真的挪任务栏）。

### 截图与官网

- `scripts/site-shots.ps1`：生成 README 与官网用的全部截图（`docs/*.png`）。每张图用隔离的临时数据目录
  和示例日程启动一个演示实例，窗口内容用 PrintWindow 取、圆角外转透明；**不读写真实的 `%APPDATA%\ChinaClock`，
  只结束自己启动的进程**。根目录的 `oss-shots.ps1` 是早期脚本，会结束所有时钟进程并覆写真实配置目录，勿在日常工作机上运行。
- 官网是 `docs/` 下的纯静态页面（`index.html` + `site.css`，无构建、无外部依赖），由 GitHub Pages 直接从 `main` 分支的
  `docs/` 目录发布（仓库 Settings → Pages → Source 选 "Deploy from a branch" → `main` / `/docs`；`docs/.nojekyll` 关闭 Jekyll 处理），
  推送后一两分钟内生效：<https://oyjq0000.github.io/Tickumo/>。本地预览直接打开 `docs/index.html` 即可。

### 更新本地部署

「开机自启」注册的是**当前正在运行的那份 exe** 的完整路径（HKCU Run）：从 `%LocalAppData%\ChinaClock\` 副本运行时指向副本、
从仓库目录运行时指向仓库 exe。因此直接重新编译仓库里的 exe **不会**让运行中的时钟更新，注册路径也不会跟着变；
`update-deploy.ps1` **不会**改动自启动注册——若之前注册的是仓库/旧目录路径，部署后在设置里重新开关一次「开机自启」即可指向部署副本。
先用 `scripts/build.ps1` 编译到默认输出目录，再运行 `update-deploy.ps1`（右键 → 使用 PowerShell 运行，或 `powershell -ExecutionPolicy Bypass -File update-deploy.ps1`），
它会自动：校验新 exe → 停掉正在运行的时钟 → 覆盖副本（主程序 + MCP bridge）→ 重启；
bridge 被运行中的 AI 宿主占用时会跳过并提示（关闭宿主后重跑即可），时钟重启不受影响。
**MCP 接入配置请指向部署副本目录下的 `ChinaClockMcpBridge.exe`**，避免升级后 AI 桥接到旧版或失效路径。

## 数据来源与致谢

- [holiday-cn](https://github.com/NateScarlet/holiday-cn) — 法定假日/调休数据集（MIT）
- 农历使用 .NET 内置 `ChineseLunisolarCalendar`。1901–2100 年节气的公历日摘自 ChineseZodiac.com v1.0.0，
  按年保存为节气日序列以供离线查表，使用 CC BY 4.0 许可。回归样例对照了香港天文台的历表。
  [节气数据](https://chinesezodiac.com/data/chinese-calendar) · [数据许可](https://creativecommons.org/licenses/by/4.0/) · [香港天文台历表](https://www.hko.gov.hk/sc/gts/time/conversion.htm)
- 黄历（宜忌/冲煞/纳音/值神/喜神财神方位/彭祖百忌/时柱/月相/数九/三伏/七十二候）：由干支与节气纯算法推算的通行简明口径，供日常参考，非权威择日
- 交互设计参考：[优效日历](https://www.youxiaocalendar.com/)（日期详情卡片）、[Ant Design Calendar](https://ant-design.antgroup.com/components/calendar-cn)（信息分层/标签）、Windows 自带日历 / WinUI CalendarView、[v-calendar](https://github.com/nathanreyes/v-calendar)、[ElevenClock](https://github.com/marticliment/ElevenClock)（点击行为/热键/系统设置入口，设置窗左侧分类导航同其与 Win11 设置的模式）、[TrafficMonitor](https://github.com/zhongyang219/TrafficMonitor)（显示项可配置）、[lunar 系列算法库](https://github.com/6tail/lunar-javascript)（黄历维度口径）、桌面日程/便签类开源项目（倒数日/跨天日程/提醒文案）

## 已知限制

- 主时区改为非北京时区后，农历/节气/黄历/法定假日仍按中国历法随该时区的日期计算（海外时区与北京可能差一天）
- 系统日历面板（Win+N）、锁屏界面等处的时间无法替换，仍为本地时间
- 仅覆盖主显示器任务栏；任务栏停靠于 下/左/顶/右 均自动适配（Win11 原生仅支持底部，
  其余停靠需 ExplorerPatcher/StartAllBack 等工具）；`--pretend-dock` 为近似模拟
- 与优效日历等"任务栏时钟增强"类软件共存会互相干扰
- 独占全屏（部分游戏）可能暂时盖住时钟；任务栏自动隐藏收起时时钟悬浮在原位置
- 农历与节气日期表覆盖 1901–2100 年，日期临近午夜时不同历表的日期可能相差一天。
- 飞书日历同步保留两端同时修改的版本，可在核对后手动合并。`agenda.txt` 中的注释、无法解析的行和农历条目保留在本机。
- 飞书日历的日程提醒需在飞书日程详情里自行设置（应用创建的事件，提醒仅对创建者
  身份生效，平台限制）；本机托盘提醒不受影响
- 飞书同步凭据经 DPAPI 绑定当前 Windows 用户：换电脑/换用户需重新填写 App Secret；
  云端日历本身保留，重新连接时自动复用（授权过的手机号可留空）
- CalDAV 密码同样使用 DPAPI。双向同步使用首次绑定的主时区。主时区发生变化时暂停双向同步，恢复原时区后继续。独立只读订阅继续跟随当前主时区。
  只读日历须支持带展开的 `calendar-query`。仅接受受系统信任的 HTTPS 证书，本机回环可用于 HTTP 测试。
- 勿扰模式开启时提醒横幅不弹（仍会进通知中心，并记录到 `reminder-log.txt`）

## License

[MIT](LICENSE)
