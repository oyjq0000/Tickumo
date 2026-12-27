**这是手动下载的 macOS 预览版，使用自签名，没有 Developer ID 签名，未经 Apple 公证。** macOS 可能阻止打开。本版不通过自动更新推送。适用于 macOS 13 及以上的 Apple 芯片和 Intel Mac。[Windows 用户请下载 Windows 稳定版](https://github.com/oyjq0000/Tickumo/releases/latest)。

### 这次改了什么

- **桌面卡片**　把鼠标移到卡片的四边或四角，看到箭头就能拖动调整大小。月历在较窄的卡片上也能显示年月，周视图更紧凑。
- **月历**　点年月标题，再点年份，可按十年翻页或直接输入年份。开启 ISO 周数后，当前周会以主题色突出显示。
- **设置**　独立窗口保留「菜单栏、桌面、日程、通用」四个入口。提醒时间、快捷键和调休可在对话框里调整。鼠标点击时减少多余的焦点框，按 Tab 仍能看到键盘焦点。
- **本地日程 MCP**　在「设置 → 日程 → 本地日程 MCP」复制提示词，粘贴到 AI 客户端即可开始配置。默认只读。

### 飞书和 CalDAV 用户升级须知

刻豆内置了独立的钥匙串服务。首次从旧版切换时，系统可能询问是否允许「刻豆日历连接」或 `TickumoVault` 读取已有连接密钥。普通更新会复用同一份服务，减少重复授权提示。无需额外安装证书或修改系统信任设置。通知和 Apple 日历权限仍由 macOS 单独管理。

第三方日历连接仅支持默认数据目录。使用自定义 `CHINA_CLOCK_DATA_DIR` 的用户仍可使用本机日程和 MCP。

### 下载与安装

1. 下载下方的 `tickumo-macos-v0.12.0-preview.dmg` 和同名的 `.sha256` 文件。在下载目录打开终端，运行 `shasum -a 256 -c tickumo-macos-v0.12.0-preview.dmg.sha256`，确认显示 `OK`。
2. 已安装旧版的用户请先备份本地日程并退出刻豆。打开 DMG，将 Tickumo 拖入「应用程序」，从那里启动。刻豆常驻菜单栏，Dock 中没有图标。
3. 如果系统阻止启动，可以按[源码构建指南](https://github.com/oyjq0000/Tickumo/blob/macos-v0.12.0-preview/macos/README.md#在本机运行)自行构建。欢迎[反馈问题](https://github.com/oyjq0000/Tickumo/issues)，请隐去日程和连接凭据。
