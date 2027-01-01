# <img src="docs/brand/icon.svg" alt="" width="36" height="36"> 刻豆 · Tickumo

刻豆把农历、节气、调休和日程放进 Windows 任务栏和 Mac 菜单栏。默认显示北京时间，也能跟随系统或同时查看两个城市的时间。

**[下载 Windows 正式版](https://github.com/oyjq0000/Tickumo/releases/latest)** · **[下载 macOS 预览版](https://github.com/oyjq0000/Tickumo/releases/tag/macos-v0.13.0-preview)** · [官网](https://oyjq0000.github.io/Tickumo/) · [反馈问题](https://github.com/oyjq0000/Tickumo/issues)

| 平台 | 从哪里打开 | 使用指南 |
| --- | --- | --- |
| Windows 10 / 11 | 任务栏时钟或 `Ctrl+Alt+C` | [安装](#windows-版安装与使用) · [时钟与外观](#windows-时钟与外观) · [使用指南](docs/guide.md) |
| macOS 13 及以上，Apple 芯片和 Intel | 菜单栏里的刻豆或 `⌃⌥C` | [首次使用](#macos-预览版) · [显示与时区](macos/README.md#菜单栏显示) · [从 Windows 导入](macos/README.md#从-windows-导入) |

## Windows 版安装与使用

需要 .NET Framework 4.8，无需管理员权限。

1. 下载 `tickumo-windows-v*.zip`，解压后双击 `TaskbarChinaClock.exe`。首次启动时「开机自启（推荐）」默认勾选，可取消后再点「开始使用」。
2. 左键点击任务栏时钟或按 `Ctrl+Alt+C` 打开月历。点击日期可查看详情、添加日程。
3. 中键点击时钟打开设置。右键可新建日程、打开设置或选择「退出刻豆」恢复系统时钟。

如果在 Windows 中关闭系统时钟，刻豆会让出原来的位置。此时仍可通过托盘菜单或快捷键打开月历。重新显示系统时钟后，刻豆表盘会自动恢复。

在「设置 → 关于与更新」点「检查更新」查看更新日志，确认后才会下载。自动检查默认关闭。v1.13 及更早版本请先[手动升级](docs/guide.md#升级与备份)。

> Windows 截图来自 `main` 分支。新版设置界面、宽时钟模式和「公历与农历」模板仍在预览，[v1.16 正式版](https://github.com/oyjq0000/Tickumo/releases/tag/v1.16)尚未包含这些改动。

<img src="docs/day-detail.png" alt="Windows 月历与日期详情，显示农历、休班标记和当天日程" width="708">

## Windows 时钟与外观

打开「设置 → 时钟」选择主时区和第二时区。点「任务栏时间」右侧的「调整」，边改边看预览。

<img src="docs/settings.png" alt="时钟设置，包含任务栏时间、双时区、鼠标操作和快捷键" width="432"> <img src="docs/taskbar-time.png" alt="任务栏时间设置，顶部实时预览，底部可开启宽时钟模式" width="300">

- **显示格式**　选「简洁」「大字」「农历」等模板，或选「自定义」分别编辑两行。想同时看时间、星期和农历，可在第一行填 `HH:mm:ss {星期}`，第二行填 `yyyy年M月d日 {农历}`。
- **字体与位置**　可分别调整两行字号、内容宽度和水平偏移。如果露出系统日期，点「重新校准」。
- **[宽时钟模式](docs/guide.md#宽时钟模式)**（主线预览）　勾选后，任务栏为较长的日期固定留出空间，居中的图标会略向左移。仅支持部分 Windows 11 任务栏，无法扩展时沿用原宽度。[查看效果](docs/clock.png)
- **[日历外观](docs/guide.md#个性化设置)**　在[「设置 → 外观」](docs/appearance.png)切换深浅色、选择强调色、调节日历字号或显示周数。点「预览日历」可对照月历调整字号。

## Windows 版更多功能

- **[生肖与农历年](docs/picker.png)**　月历和桌面组件显示干支生肖年。点击月份标题，再点「选择年份」，可以查到各年正月初一的公历日期。
- **月历工具栏**　选好日期，按 `Ctrl+N` 新建日程，按 `T` 返回今天。点底部「…」可添加生日和倒数日、开关桌面组件或自定义工具栏。
- **[日程与提醒](docs/guide.md#快速记日程)**　输入「明天下午3点开会」，核对时间后保存。「近期日程」列出今天起 14 天的安排。悬停时钟可看今天下一项日程的倒计时，默认隐藏标题。多项提醒可分别推迟 5 分钟，重启后继续提醒。
- **[日历订阅与同步](docs/calendar-sync.md)**　通过 ICS 只读订阅 Google 日历和课程表，或用飞书、CalDAV 和 iCloud 双向同步。
- **[桌面组件](docs/guide.md#桌面组件)**　可独立开启今日小卡、倒数日和常驻月历。拖动边框或四角调整每张卡的大小。支持日程固定、三日和周视图、成组拖动、单卡外观、快捷录入和临时查看。
- **[桌面伙伴](docs/companion-actions.md)与[订阅额度](docs/quota.md)**　按需显示可互动人物和 CC Switch 订阅能量条，两者可独立启停。
- **[MCP 接入](docs/mcp.md)**　让 AI 助手查询和编辑本地日程。

## macOS 预览版

**0.13.0** 支持 Apple 芯片和 Intel。本版使用自签名，未经 Apple 公证，macOS 可能阻止打开。仅供手动下载，不推送自动更新。详见[安装与首次使用](macos/README.md)，也可以[在本机从源码构建](macos/README.md#在本机运行)。

本版可[自定义菜单栏的两行内容](macos/screenshots/dialog-format.png)，预览月历的颜色和字号，在桌面月历显示周数。今日小卡和常驻月历可分别隐藏日程标题。月历和今日小卡也会提示距离下一项日程还有多久。

智能显示会省去与系统时钟重复的时间。北京与本地跨日时，菜单栏会标出北京日期。也可以只显示动态日期图标。内置的 XPC 服务可减少第三方日历重复请求钥匙串授权的次数。

<img src="macos/screenshots/light.png" alt="刻豆 macOS 月历和日期详情" width="350"> <img src="macos/screenshots/dark.png" alt="刻豆 macOS 深色月历" width="350">

- 查看[月历与黄历](macos/README.md#月历与黄历)，用中文快记添加日程，设置重复和[跨天提醒](macos/README.md#通知)。
- 按需开启[桌面组件](macos/README.md#桌面组件)、[桌面伙伴与订阅额度](macos/README.md#桌面伙伴与订阅额度)。拖动卡片边缘可调整大小。
- [连接第三方日历](macos/README.md#日历连接)，通过 [MCP 管理本机日程](macos/README.md#本地日程-mcp)，或[备份和还原](macos/README.md#数据与备份)。新安装时可分别选择是否自动检查软件更新和更新中国节假日。

## 开发与许可

- [项目结构与共享数据](docs/architecture.md) · [Mac 日历对比与用户反馈](docs/macos-comparison.md)
- 在 Mac 上运行 `./macos/scripts/test.sh` 自测，运行 `./macos/scripts/build.sh` 生成应用。详见 [Mac 指南](macos/README.md)和[发布说明](macos/RELEASING.md)。
- Windows 构建需要 Visual Studio Build Tools（MSVC x64 和 Windows SDK）。在仓库根目录运行 `powershell -File scripts/verify.ps1` 编译并自测。详见[开发指南](docs/development.md)。
- 代码采用 [MIT 许可](LICENSE)。假日数据来自 [holiday-cn](https://github.com/NateScarlet/holiday-cn)，节气日期整理自 [ChineseZodiac.com v1.0.0](https://chinesezodiac.com/data/chinese-calendar)（[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)）。
