# <img src="docs/brand/icon.svg" alt="" width="36" height="36"> 刻豆 · Tickumo

刻豆是一款桌面时钟和日历，默认显示北京时间。点击时钟就能查农历、看调休、记日程、设提醒。

**[下载 Windows 版](https://github.com/oyjq0000/Tickumo/releases/latest)** · **[下载 macOS 预览版](https://github.com/oyjq0000/Tickumo/releases/tag/macos-v0.13.0-preview)** · [官网](https://oyjq0000.github.io/Tickumo/) · [反馈问题](https://github.com/oyjq0000/Tickumo/issues)

| 平台 | 从哪里打开 | 使用指南 |
| --- | --- | --- |
| Windows 10 / 11 | 任务栏时钟或 `Ctrl+Alt+C` | [安装与使用](docs/guide.md) |
| macOS 13 及以上，Apple 芯片和 Intel | 菜单栏日期图标或 `⌃⌥C` | [首次使用](macos/README.md#首次使用与软件更新) · [显示与时区](macos/README.md#菜单栏显示) · [从 Windows 导入](macos/README.md#从-windows-导入) |

## macOS 预览版

**0.13.0** 支持 Apple 芯片和 Intel。本版使用自签名，未经 Apple 公证，macOS 可能阻止打开。仅供手动下载，不推送自动更新。也可以[在本机从源码构建](macos/README.md#在本机运行)。

本版可[自定义菜单栏的两行内容](macos/screenshots/dialog-format.png)，预览月历的颜色和字号，在桌面月历显示周数。今日小卡和常驻月历可分别隐藏日程标题。月历和今日小卡也会提示距离下一项日程还有多久。

刻豆会省去与系统时钟重复的时间。北京与本地跨日时，菜单栏会标出北京日期。也可以只显示动态日期图标。

<img src="macos/screenshots/light.png" alt="刻豆 macOS 月历和日期详情" width="350"> <img src="macos/screenshots/dark.png" alt="刻豆 macOS 深色月历" width="350">

- 查看[月历与黄历](macos/README.md#月历与黄历)，用中文快记添加日程，设置重复和[跨天提醒](macos/README.md#通知)。
- 按需开启[桌面组件](macos/README.md#桌面组件)、[桌面伙伴与订阅额度](macos/README.md#桌面伙伴与订阅额度)。
- [连接第三方日历](macos/README.md#日历连接)，通过 [MCP 管理本机日程](macos/README.md#本地日程-mcp)，或[备份和还原](macos/README.md#数据与备份)。新安装时可分别选择是否自动检查软件更新和更新中国节假日。

## Windows 版安装与使用

支持 Windows 10 / 11，需要 .NET Framework 4.8，无需管理员权限。

1. 下载 `tickumo-windows-v*.zip`，解压后双击 `TaskbarChinaClock.exe`。首次启动时「开机自启（推荐）」默认勾选，可取消后再点「开始使用」。
2. 左键点击任务栏时钟或按 `Ctrl+Alt+C` 打开月历。点击日期可查看详情、添加日程。
3. 右键点击时钟可新建日程或打开设置。选择「退出刻豆」会移除刻豆表盘，保留 Windows 的时钟设置。

如果在 Windows 中关闭系统时钟，刻豆会让出原来的位置，避免遮挡托盘图标。此时仍可通过托盘菜单或快捷键打开月历。重新显示系统时钟后，刻豆表盘会自动恢复。

<img src="docs/day-detail.png" alt="刻豆月历和日期详情，显示农历、休班标记、假期倒计时和当天日程" width="520">

在「设置 → 关于与更新」里查看当前版本，点「检查更新」阅读更新日志，有新版时在同一页确认更新。刻豆默认不自动检查版本，需要时在页内打开「自动检查更新」。v1.13 及更早版本请先[手动升级](docs/guide.md#升级与备份)。

## Windows 版更多功能

- **[生肖与农历年](docs/picker.png)**　月历和桌面组件显示干支生肖年。点击月份标题，再点「选择年份」，可以查到各年正月初一的公历日期。
- **月历工具栏**　默认显示「近期日程」和「…」。选好日期，点「… → 新建日程」或按 Ctrl+N 快速记录。「生日与倒数日」和「桌面组件」也在「…」里。翻月或选中其他日期后，点月份旁的「今天」或按 T 返回今天。点「… → 自定义工具栏」调整顺序和显隐。
- **任务栏时间**　提供标准双行、简洁、大字和农历等模板。可自定义两行格式、字体、字号和位置，实时预览并重新校准。主时区与第二时区都可按城市选择。
- **日程与提醒**　输入「明天下午3点开会」，预览时间后保存。可查看未来 14 天的安排，右键编辑单条日程，在日程管理中按标题搜索。多项提醒可分别推迟 5 分钟，重启后继续提醒。
- **[日历订阅与同步](docs/calendar-sync.md)**　通过 ICS 只读订阅 Google 日历和课程表，或用飞书、CalDAV 和 iCloud 双向同步。
- **[桌面组件](docs/guide.md#桌面组件)**　可独立开启今日小卡、倒数日和常驻月历。拖动边框或四角调整每张卡的大小。支持日程固定、三日和周视图、成组拖动、单卡外观、快捷录入和临时查看。
- **[桌面伙伴](docs/companion-actions.md)与[订阅额度](docs/quota.md)**　按需显示可互动人物和 CC Switch 订阅能量条，两者可独立启停。
- **[MCP 接入](docs/mcp.md)**　让 AI 助手查询和编辑本地日程。

## 开发与许可

- [项目结构与共享数据](docs/architecture.md) · [Mac 日历对比与用户反馈](docs/macos-comparison.md)
- 在 Mac 上运行 `./macos/scripts/test.sh` 自测，运行 `./macos/scripts/build.sh` 生成应用。详见 [Mac 指南](macos/README.md)和[发布说明](macos/RELEASING.md)。
- 在 Windows 上运行 `powershell -File scripts/verify.ps1` 编译并自测。详见[开发指南](docs/development.md)。
- 代码采用 [MIT 许可](LICENSE)。假日数据来自 [holiday-cn](https://github.com/NateScarlet/holiday-cn)，节气日期整理自 [ChineseZodiac.com v1.0.0](https://chinesezodiac.com/data/chinese-calendar)（[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)）。
