# 任务栏自动隐藏与通知中心

刻豆继续使用 Tickumo 的轻量时钟覆盖方式。程序通过 Explorer 任务栏窗口的位置变化同步时钟。在任务栏滑动动画期间，时钟随最新矩形移动；任务栏收起到屏幕边缘的唤醒条时，时钟隐藏。监听不到窗口事件时，程序会短暂轮询任务栏矩形作为补偿。时钟窗口不激活、不夺取焦点。

默认时钟左键打开刻豆日历，中键打开设置。设置中的点击动作可指定“Windows 通知中心”：Windows 10 使用 Win+A，Windows 11 使用 Win+N。直接按系统快捷键始终由 Windows 处理。这样通知查看保留系统入口，日历和通知分开切换。

Explorer 重启后，程序重新查找任务栏、建立位置监听并重新校准。退出刻豆会卸载钩子并恢复 Windows 原始时钟。这项改动不替换系统通知中心或修改 Windows 系统文件。

## 构建与测试

在 Windows PowerShell 5.1 中运行 `powershell.exe -NoProfile -File .\scripts\verify.ps1 -ArtifactDirectory .\artifacts\verify-A`。完成后可运行 `powershell.exe -NoProfile -File .\scripts\test-auto-hide.ps1 -AppId (Get-Process TaskbarChinaClock).Id`。测试脚本会暂时移动鼠标到任务栏边缘，只在屏幕命中本程序窗口时点击，检查刻豆日历能否打开，最后关闭测试日历并恢复鼠标位置。

此前版本曾在 Windows 11 家庭中文版 25H2、内部版本 26200.9974 和 2560 × 1440 桌面上完成三轮自动隐藏实测。当前提交的最终构建尚未完成现场复测：测试脚本调用系统鼠标输入接口时收到 Win32 错误 5，未移动鼠标。其他 Windows 版本和多显示器布局也尚待验证。
