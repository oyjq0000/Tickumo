# Mac 日历对比与用户反馈复核

2026-12-25 · 调研基线为刻豆 macOS 0.9.1 与 Windows 1.14.2，已补充 0.10.0 和 0.10.1 验收结果。

**保留智能去重。先修提醒时间，再做可固定、能放大的主月历。** 跨时区选时是最能发挥刻豆双时区优势的新功能。跨城市约时间时，用户需要知道另一个城市是几点、哪一天、是否休息，菜单栏本身不用一直显示这些信息。

本次复核以此前的双时钟截图、刻豆公开反馈、同类项目的问题记录、产品说明和 App Store 评论为依据。同类产品按公开材料对比，未逐一安装。历史评论只代表具体使用场景，不能据此推断用户比例或判断最新版仍有相同问题。

## 菜单栏该显示什么

有人希望[点击日期立刻打开月历](https://www.reddit.com/r/MacOS/comments/1ele9t9)，也有人抱怨[使用 Itsycal 后出现两份日期](https://www.reddit.com/r/MacOS/comments/jth655/)。[Calendr #670](https://github.com/pakerwreah/Calendr/issues/670) 提到刘海屏缩短下一项后空间仍可能不够，[#618](https://github.com/pakerwreah/Calendr/issues/618) 记录了进程运行却找不到图标的困惑。

| 场景 | 刻豆当前表现与建议 |
| --- | --- |
| 主时区与本地日期、时间相同 | 默认只留刻豆图标。保留动态日期图标作为可选样式。 |
| 本地在洛杉矶，12 月 24 日 17:57，北京已是 25 日 09:57 | 智能模式显示「北京 25日 09:57」。如果只想要一个时间，选「动态日期图标」，打开月历再看双时区。 |
| 菜单栏放不下，或正在共享屏幕 | 不默认常驻会议标题。保留悬停查看、全局快捷键和从访达重开恢复设置。0.10.1 在长度提示旁增加了[改用动态日期图标](../macos/screenshots/long-menu.png)的入口。 |

可复核[菜单栏规则](../macos/Tickumo/App/Clock.swift)、[恢复窗口](../macos/Tickumo/App/MenuBar.swift)和[跨日样例](../macos/Tests/MenuTests.swift)。

## 哪些做法值得借鉴

| 参考 | 适合刻豆的部分 | 具体取舍 |
| --- | --- | --- |
| [Itsycal](https://mowglii.com/itsycal/menubar) | 日期图标、文本可分别配置 | 已有动态日期、单色和自定义组合。保留右键样式菜单里的「仅刻豆图标」和「动态日期图标」，不自动改动系统时钟。 |
| [Fantastical 迷你窗口](https://flexibits.com/fantastical/help/calendar-views)与 [BusyCal 菜单](https://www.busymac.com/docs/busycal/70606-busycal-menu/) | 月历能脱离菜单栏，跨应用查日期时可保留 | 增加「固定月历」与「收回菜单栏」。保持选中日期和草稿。先验证外接屏拔掉、切换桌面、重新唤醒，避免[切屏后固定窗口消失](https://github.com/pakerwreah/Calendr/issues/144)。桌面卡片继续用于常驻概览。 |
| [Dato](https://sindresorhus.com/dato) | 拖动时间轴，同时预览多地时间 | 从主辅时区标题进入选时，两个城市共用同一个实际时刻。标出跨日、休班和夏令时偏移，点确认才写入草稿。 |
| [BusyCal 快速录入](https://www.busymac.com/docs/busycal/70605-quick-entry/) | 输入时确认解析后的字段 | 刻豆已有中文快记、主时区、日期预览和冲突提示。优先补另一个城市的时间和写入目标，避免把只读来源误认为保存地点。 |
| [Fantastical 日历集](https://flexibits.com/fantastical/help/calendar-sets)和 [Calendr #717](https://github.com/pakerwreah/Calendr/issues/717) | 来源多时快速过滤 | 先做「全部／本地／按来源」临时筛选。筛选只改变显示，保留原同步与提醒状态。 |
| [LunarCal 用户评论](https://apps.apple.com/cn/app/lunarcal/id459976036?mt=12) | 右键直接新建、增强深色模式下的今日识别 | 刻豆已可右键日期新建。这次同步增强主月历与桌面月历的今日文字对比度。 |
| [Just a calendar 评论](https://apps.apple.com/cn/app/just-a-calendar-状态栏上的极简日历/id1600586231?mt=12)与[日历即日历](https://apps.apple.com/cn/app/日历即日历/id6808212741) | 跨年后用户不确定调休数据有没有更新 | 0.10.1 的[缺年提示](../macos/screenshots/missing-year.png)可以直接获取当前选中的年份。通用设置会显示已载入年份、最近成功时间和失败原因。仅凭本地缺数据无法判断官方是否已公布。 |

## 刻豆自己的反馈

| 原始反馈 | Mac 核对结果 | 处理 |
| --- | --- | --- |
| [#7 保持本地优先](https://github.com/oyjq0000/Tickumo/issues/7) | 原有两个独立开关，但首次引导结束前就可能检查节假日更新。 | **本次修正**。新安装两项默认关闭，点击「开始使用」才应用勾选。关闭或跳过保留原选择。已有用户沿用配置，手动更新保留。[首次使用说明](../macos/README.md#首次使用与软件更新) |
| [#2 字号、翻月与对齐](https://github.com/oyjq0000/Tickumo/issues/2) | 已支持默认按月滚动和连续滚动。桌面卡片可调字号，主月历和菜单栏仍缺独立字号。 | **本次改善辨读**。主月历今日底色不变，日期和农历改用深色字。按 sRGB 配色计算，文字对比度约从 2.84∶1 到 5.96∶1。[测试](../macos/Tests/MenuTests.swift)设下限 4.5∶1。后续做主月历字号时一起放大行高、休班角标和点击区域，验证六行月份与周数列。 |
| [#5 选其他年份时看不到年](https://github.com/oyjq0000/Tickumo/issues/5) | [主月历和年月选择器](../macos/Tickumo/Calendar/CalendarView.swift)均显示年份。 | 保留，跨年、闰年切换时回归。 |
| [#3 Google Calendar](https://github.com/oyjq0000/Tickumo/issues/3) | 公开和私密 iCal 地址可通过 [ICS 只读订阅](../macos/README.md#日历连接)显示。 | 原反馈中的链接订阅已覆盖。Google 账号直连和双向写入另行评估，私密地址不应出现在截图或诊断信息里。 |

**联网范围**  软件更新和节假日更新开关不控制日历同步、订阅或额度查询。若后续提供统一离线模式，需要先定义手动更新、暂停后的待同步变更、恢复联网前的确认流程。不要清空现有账号或直接恢复双向写入。

## 第九期复核与后续建议

0.10.1 还修正了回拨日菜单栏的下一项预览，增加了[通知自测](../macos/screenshots/test-notice.png)。复核步骤见[发布前联测](../macos/RELEASING.md#发布前联测)。

1. **0.10.0 已修复时间和数据问题。** [第九期测试](../macos/Tests/PhaseNineTests.swift)覆盖了回拨日的两次 01:30、秒级起点、文件内时区优先级、Windows 提醒和卡片偏好、飞书失效重建与 MCP 查询。测试使用模拟账户和本地通知请求。实际送达还取决于用户授权和系统通知设置。详见 [Mac 同步说明](../macos/README.md#时区与提醒)。
2. **让主月历方便反复查看。** 固定与收回、字号预览、快捷搜索、按天批量编辑。以「看着邮件改下周日程，切回邮件后草稿和日期还在」作为验收场景。
3. **补充跨时区协作。** 做双城选时和来源筛选。暂缓默认全屏提醒、常驻会议标题和自动打开会议链接。
