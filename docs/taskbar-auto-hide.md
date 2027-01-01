# 任务栏自动隐藏与通知中心

刻豆根据 Explorer 任务栏的位置调整时钟覆盖窗。任务栏滑动时，时钟随它移动。任务栏收起到屏幕边缘时，时钟隐藏。监听不到窗口事件时，程序会短暂轮询任务栏位置。时钟窗口不夺取焦点。

默认左键点击时钟打开刻豆日历，中键打开设置。可在「设置 → 时钟 → 点击时钟」选择「系统通知中心」。Windows 10 使用 Win+A，Windows 11 使用 Win+N。直接按系统快捷键始终由 Windows 处理。

Explorer 重启后，程序重新查找任务栏、建立位置监听并重新校准。正常退出刻豆会卸载钩子并恢复 Windows 原始时钟。

Windows 主线预览版中，[宽时钟模式](guide.md#宽时钟模式)默认关闭。仅部分 Windows 11 主屏横向任务栏可预留额外空间。全屏期间暂停占位，返回桌面后重新检测。若主程序和恢复程序同时被强制结束，任务栏可能暂时留下空白，重新启动刻豆后可关闭宽时钟模式。

## 构建与测试

在 Windows PowerShell 5.1 中运行 `powershell.exe -NoProfile -File .\scripts\verify.ps1 -ArtifactDirectory .\artifacts\verify-A`。完成后可运行 `powershell.exe -NoProfile -File .\scripts\test-auto-hide.ps1 -AppId (Get-Process TaskbarChinaClock).Id`。测试脚本会暂时移动鼠标到任务栏边缘，只在屏幕命中本程序窗口时点击，检查刻豆日历能否打开，最后关闭测试日历并恢复鼠标位置。

历史记录中，Windows 11 家庭中文版 25H2（内部版本 26200.9974、2560 × 1440）完成过三轮自动隐藏实测。后续一次复测因系统鼠标输入接口返回 Win32 错误 5，未能移动鼠标。其他 Windows 版本和多显示器布局仍需分别验证。宽时钟恢复的隔离测试见[开发指南](development.md#编译与验证)。
