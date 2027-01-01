# Windows 开发指南

[项目结构](architecture.md) · [macOS 构建与测试](../macos/README.md)

Windows 版使用 C#、WinForms 和 .NET Framework 4.8。主程序和 MCP Bridge 分别编译，共享的日程校验、JSON 解析和文件锁会编入两个程序。

## 编译与验证

构建前请安装 Visual Studio Build Tools（MSVC x64 和 Windows SDK）。构建脚本将原生任务栏恢复程序嵌入主程序，用户无需单独安装。Windows 11 [宽时钟模式](guide.md#宽时钟模式)预留空间前，会校验并启动 `%LOCALAPPDATA%\ChinaClock\Helpers\TickumoClockRestore.exe`，释放占位后它会退出。

在 Windows 上打开 PowerShell，进入仓库根目录。完整验证包括生成图标、编译、主程序与 Bridge 自测、MCP 协议回环、日历服务本机 HTTP 测试、主时区测试和全屏恢复测试。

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
| `.\windows\tools\mcp-bridge-test.ps1` | 通过标准输入输出调用 MCP 工具 |
| `.\windows\tools\tz-logic-test.ps1` | 主时区解析、跟随系统、回退与配置读写 |

完整验证后，可在 `artifacts/windows/` 目录单独复测以下项目。将环境变量 `TICKUMO_TEST_SHOTS` 指向已有目录可输出组件测试截图。

| 隔离桌面测试 | 范围 |
| --- | --- |
| `.\ClockResumeTest.exe .\TaskbarChinaClock.exe --wide-recovery` | 模拟任务栏占位与恢复，检查恢复进程句柄失效、退出和启动失败后的重试 |
| `.\ClockResumeTest.exe .\TaskbarChinaClock.exe --resize` | 检查桌面组件四边四角缩放、日期命中、尺寸恢复和吸附排列 |

桌面检查的测试进程按 DPI 感知运行，布局跟随当前显示缩放，而不是被系统虚拟化成 96 DPI。在 125%、150% 这类非整数缩放的机器上，组件的手动尺寸按整 DIP 保存，拖动松手后对侧边缘可能有 1 个设备像素的取整误差，缩放检查对此留了余量；100% 缩放下仍要求完全吻合。

主程序支持 `--show-panel`、`--settings`、`--agenda-demo`、`--list-demo`、`--picker-demo`、`--day-detail`、`--feishu-demo`、`--quota-demo` 等界面测试入口。`--settings:N` 按固定编号打开页面，0 为外观、1 为时钟、2 为日程与提醒、3 为备份与同步、4 为桌面、5 为关于与更新。可用 `--pretend-dock:left`、`--pretend-dock:top` 或 `--pretend-dock:right` 模拟任务栏停靠位置。模拟停靠时不启用宽时钟占位。

## 版本与程序更新

每批改动共用一个本地预览版本。确定目标版本时写入仓库根目录的 `VERSION`，常规构建自动添加 `-preview`。在本机反复试用、修复和回归期间保持版本号不变，按需用构建产物的 SHA-256 区分同号构建。

- 功能版使用两段版本号，如 `v1.14`。预览期的修复继续合入 `1.14-preview`。
- 正式版发布后，若只修复问题，合并同批修复再递增第三位，如 `v1.14.1`、`v1.14.2`。下一个功能版使用 `v1.15`，省略末尾的零。
- 本机试用稳定、相关问题复测和完整验证通过后，再集中提交和发布。仅更新本机时不推送、不打发布标签。发布前用最终代码复核两个程序的版本和安装包校验值。

标签构建要求 `v` 后的版本与 `VERSION` 完全一致。主程序和 MCP 桥接程序共用编译时生成的版本属性，打包时再核对两个文件的产品版本与标签。可用 `./scripts/build.ps1 -ReleaseTag ('v' + (Get-Content -Raw VERSION).Trim()) -OutputDirectory artifacts/local-tag` 在隔离目录演练对应版本的构建。

程序只接受固定仓库的 GitHub 正式版。更新需要匹配的 API 摘要、独立 ZIP 校验文件以及包内清单。SHA-256 校验文件完整性，来源依赖官方仓库的 HTTPS 连接，当前没有独立发布者签名。缺少摘要时保留手动下载。不得把不可逆数据迁移加入新版启动路径，更新器仅回滚程序文件。

更新器将文件暂存到程序旁的 `.tickumo-update-*` 目录，先更新已安装的桥接程序和已有的刻豆校验清单，最后替换时钟。清单沿用已校验安装包里的原始字节。目录里没有清单或清单属于其他软件时跳过该文件。启动握手失败会尝试按相反顺序恢复备份。如果断电或文件锁导致自动还原失败，请退出相关程序，核实该目录中的 `.bak` 文件和原版本后再恢复，勿直接删除备份。

写入 `discard` 标记的暂存目录（更新放弃或已完成）会整目录清理。启动时还会清扫既没有 `commit` 标记、也没有 `.bak` 的残留目录，它们是暂存之后、确认更新之前进程被终止留下的，更新助手不会执行它们。有 `commit` 标记或含 `.bak` 的目录一律保留，等待更新助手或人工处理。

从 v1.14 更新时，旧版更新助手只替换程序。新程序完成启动握手后若发现原清单中的主程序摘要过期，会尝试从已安装版本的固定发布地址补取清单。只有主程序和已安装的桥接程序都匹配才会替换。网络失败或文件被修改时保留原清单，不阻塞启动。

## 更新本地部署

若使用 `%LocalAppData%\ChinaClock\` 里的部署副本，先确认目标目录，保存未完成的编辑并从时钟右键菜单退出刻豆，再运行下列命令。部署脚本会强制结束该目录中仍在运行的时钟实例，替换程序后重新启动。

```powershell
powershell -File scripts/build.ps1
powershell -File windows/tools/update-deploy.ps1
```

若 AI 客户端占用 Bridge，脚本会跳过该文件并提示。关闭客户端后重新运行部署脚本。开机自启记录的是启用时的程序路径，变更路径后请重新勾选。MCP 配置也应指向正在使用的副本。

如果是直接从仓库根目录运行（例如开机自启指向仓库里的 `TaskbarChinaClock.exe`），先从托盘退出刻豆，再运行 `powershell -File scripts/build.ps1`，最后重新启动根目录里的程序。程序运行期间不要向同一目录编译，输出文件被占用，编译会失败。

## 本地数据文件

默认目录为 `%APPDATA%\ChinaClock\`。测试时可设置 `CHINA_CLOCK_DATA_DIR` 隔离数据。主程序和 Bridge 应使用同一目录。

| 文件 | 内容 |
| --- | --- |
| `updates.json` | 是否由用户打开自动检查、检查时间、最近正式版、跳过与稍后提醒记录 |
| `settings.ini` | 时钟、时区、主题、交互、提醒及桌面组件设置 |
| `holidays.txt` | 手动标记的休班日期，如 `休 2026-10-01 2026-10-08`、`班 2026-09-27`。每行是 `休` 或 `班` 加 `yyyy-MM-dd`，可再跟一个结束日期；范围最长十年，结束早于开始或超出十年的行按无效处理 |
| `agenda.txt` | 本地日程，每行一条。示例见下方。 |
| `agenda.txt.bak` | 主程序或 MCP 更新已有日程文件前的上一版内容，包括行级合并保存 |
| `holidays-cache.txt` | 在线节假日缓存 |
| `feishu-calendar-state.txt` | 飞书事件映射 |
| `caldav-calendar-state-*.txt` | 双向日历的 UID、ETag、基线和同步时区 |
| `caldav-subscription.txt`、`caldav-protected.txt` | 只读订阅和双向日历中保留为只读的远端实例 |
| `ics-*.dat` | 每个 ICS 订阅的加密链接、名称、颜色与缓存，配置导出不包含此文件 |
| `*.reminder-times`、`reminder-log.txt` | 远端提醒时刻和可选的本地明文提醒历史。日志达到 1 MiB 后，下一次写入将旧日志移到 `reminder-log.txt.1` |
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

- 修改 `AppIcon.DrawMark` 后运行 `powershell -File windows/tools/make-ico.ps1` 并重新编译。详见[品牌与图标](brand/README.md)。
- 在 Windows 图形会话中运行 `powershell -NoProfile -File .\scripts\site-shots.ps1`。脚本默认读取仓库根目录已编译的 `TaskbarChinaClock.exe`，用隔离桌面和临时演示数据生成 15 张界面图及社交分享图，写入 `docs/`。可用 `-Executable` 指定程序路径，或用 `-OutputDirectory` 先输出到其他目录。官网尺寸以 100% 显示缩放为准。
- 更新截图时，一并核对根目录 README、使用指南和官网的图注、尺寸与操作路径。主线预览功能与当前正式版有差异时，在下载入口附近标明。
- [官网](https://oyjq0000.github.io/Tickumo/)由 GitHub Pages 发布 `main` 分支的 `docs/` 目录。源码为 `index.html` 和 `site.css`。

## 参考资料

- [源码架构与验证记录](architecture.md) · [性能测试](performance.md) · [首次审核](audit-8c1ef0a.md) · [复审](reaudit-f4dd075.md)
- 农历使用 .NET 的 `ChineseLunisolarCalendar`。节气日期按年整理为离线日序列，回归样例对照[香港天文台历表](https://www.hko.gov.hk/sc/gts/time/conversion.htm)。数据来源和许可见[首页](../README.md#开发与许可)。
- 交互和历法展示参考了 Windows 日历、[优效日历](https://www.youxiaocalendar.com/)、[Ant Design Calendar](https://ant-design.antgroup.com/components/calendar-cn)、[v-calendar](https://github.com/nathanreyes/v-calendar)、[ElevenClock](https://github.com/marticliment/ElevenClock)、[TrafficMonitor](https://github.com/zhongyang219/TrafficMonitor) 和 [lunar](https://github.com/6tail/lunar-javascript)。
