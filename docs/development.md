# 刻豆开发指南

刻豆使用 C#、WinForms 和 .NET Framework 4.8。主程序和 MCP Bridge 分别编译，共享的日程校验、JSON 解析和文件锁会编入两个程序。

## 编译与验证

在 Windows 上打开 PowerShell，进入仓库根目录。完整验证包括生成图标、编译、主程序与 Bridge 自测、MCP 协议回环、日历服务本机 HTTP 测试和全屏恢复测试。

```powershell
powershell -File scripts/verify.ps1
```

输出位于 `artifacts/windows/`。仅编译时运行 `powershell -File scripts/build.ps1`，默认在仓库根目录生成两个 EXE。可用 `-OutputDirectory` 指定其他目录。

| 单独验证 | 范围 |
| --- | --- |
| `.\TaskbarChinaClock.exe --selftest` | 历法、提醒、日程、同步规则、备份回滚和窗口布局 |
| `.\TaskbarChinaClock.exe --feishu-selftest` | 飞书日历同步与错误恢复 |
| `.\TaskbarChinaClock.exe --caldav-selftest` | CalDAV 服务发现、认证、冲突、删除保护、时区与 ICS 缓存 |
| `.\ChinaClockMcpBridge.exe --selftest` | MCP 查询、写入、文件锁和读取失败 |
| `.\mcp-bridge-test.ps1` | 通过标准输入输出调用 MCP 工具 |
| `.\tz-logic-test.ps1` | 主时区解析、跟随系统、回退与配置读写 |

完整验证结束后，可在 `artifacts/windows/` 目录单独运行 `.\ClockResumeTest.exe .\TaskbarChinaClock.exe --resize`，在隔离桌面上检查四边四角缩放、日期命中、尺寸恢复和吸附排列。将环境变量 `TICKUMO_TEST_SHOTS` 指向已有目录可输出测试截图。

主程序支持 `--show-panel`、`--settings`、`--settings:0` 至 `--settings:7`、`--agenda-demo`、`--list-demo`、`--picker-demo`、`--day-detail`、`--feishu-demo`、`--quota-demo` 等界面测试入口。可用 `--pretend-dock:left`、`--pretend-dock:top` 或 `--pretend-dock:right` 模拟任务栏停靠位置。

## 更新本地部署

若使用 `%LocalAppData%\ChinaClock\` 里的部署副本，先确认目标目录，再运行下列命令。脚本会关闭该目录的时钟实例，替换程序后重新启动。

```powershell
powershell -File scripts/build.ps1
powershell -File update-deploy.ps1
```

若 AI 客户端占用 Bridge，脚本会跳过该文件并提示。关闭客户端后重新运行部署脚本。开机自启记录的是启用时的程序路径，变更路径后请重新勾选。MCP 配置也应指向正在使用的副本。

## 本地数据文件

默认目录为 `%APPDATA%\ChinaClock\`。测试时可设置 `CHINA_CLOCK_DATA_DIR` 隔离数据。主程序和 Bridge 应使用同一目录。

| 文件 | 内容 |
| --- | --- |
| `settings.ini` | 时钟、时区、主题、交互、提醒及桌面组件设置 |
| `holidays.txt` | 手动标记的休班日期，如 `休 2026-10-01 2026-10-08`、`班 2026-09-27` |
| `agenda.txt` | 本地日程，每行一条。示例见下方。 |
| `agenda.txt.bak` | 上次全量写入前的备份，行级合并保存不产生此文件 |
| `holidays-cache.txt` | 在线节假日缓存 |
| `feishu-calendar-state.txt` | 飞书事件映射 |
| `caldav-calendar-state-*.txt` | 双向日历的 UID、ETag、基线和同步时区 |
| `caldav-subscription.txt`、`caldav-protected.txt` | 只读订阅和双向日历中保留为只读的远端实例 |
| `ics-*.dat` | 每个 ICS 订阅的加密链接、名称、颜色与缓存，配置导出不包含此文件 |
| `*.reminder-times`、`reminder-log.txt` | 远端提醒时刻和本地提醒历史 |
| `reminders.tsv` | 近期提醒发生日、规则摘要与延后期限（UTC ticks），用于重启去重和延后恢复。仅保存在本机 |

```text
2026-12-18|15:00 产品评审
2026-12-21 2026-12-23|出差
每年 05-12|生日
农历 08-15|中秋团聚
提前 3 倒数 2027-01-01|新年
分钟 15 工作日 2027-01-04|09:30 站会
每周 2027-01-04|15:00 复盘
```

桌面快记支持本地规则 `[分钟 N] [每天|每周|工作日] 开始日期|时间 标题`。分钟提前量限 0 到 60，只能用于有时间的日程。每周以起始日期的星期为准，工作日以 `CalendarData.Get(day).Badge` 判断。含这类前缀的记录不推送至双向日历，MCP Bridge 会跳过并原样保留。固定目标只在设置中记录标识，单条日程修改成功后更新关联。

原有日程前缀也接受 `yearly`、`solar`、`lunar`、`countdown`、`advance N` 等英文别名。程序写入时使用中文格式。

## 图标、截图与官网

- 修改 `AppIcon.DrawMark` 后运行 `powershell -File make-ico.ps1` 并重新编译。详见[品牌与图标](brand/README.md)。
- 使用 `scripts/site-shots.ps1` 在隔离目录生成示例截图。**请勿在日常工作机运行旧版 `oss-shots.ps1`**，它会结束其他时钟进程并覆盖真实配置。
- [官网](https://oyjq0000.github.io/Tickumo/)由 GitHub Pages 发布 `main` 分支的 `docs/` 目录。源码为 `index.html` 和 `site.css`。

## 参考资料

- [源码架构与验证记录](architecture.md) · [性能测试](performance.md) · [首次审核](audit-8c1ef0a.md) · [复审](reaudit-f4dd075.md)
- 农历使用 .NET 的 `ChineseLunisolarCalendar`。节气日期按年整理为离线日序列，回归样例对照[香港天文台历表](https://www.hko.gov.hk/sc/gts/time/conversion.htm)。数据来源和许可见[首页](../README.md#开发与许可)。
- 交互和历法展示参考了 Windows 日历、[优效日历](https://www.youxiaocalendar.com/)、[Ant Design Calendar](https://ant-design.antgroup.com/components/calendar-cn)、[v-calendar](https://github.com/nathanreyes/v-calendar)、[ElevenClock](https://github.com/marticliment/ElevenClock)、[TrafficMonitor](https://github.com/zhongyang219/TrafficMonitor) 和 [lunar](https://github.com/6tail/lunar-javascript)。
