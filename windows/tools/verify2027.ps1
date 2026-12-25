# B1 端到端验证：打开面板 → 点月块标题下钻选月 → 点“2月” → 截图（应出现在线数据的休/班角标）。
# 审查重写（卡片流布局适配 + R11 规范）：
#   - 数据写入独立临时目录（CHINA_CLOCK_DATA_DIR），不触碰真实 %APPDATA%；退出还原调用者环境变量；
#   - 只管理本脚本自己启动的进程，绝不按进程名 Stop-Process（否则会误杀用户正在运行的正式时钟）；
#   - 旧版硬编码逻辑坐标基于已移除的固定网格布局（且“选年”层级在卡片流重构后已无鼠标入口，
#     _pickMode=2 成为不可达代码），改为按实测比例点击当前可达路径：月历 → 选月器 → 目标月；
#   - 截图用 PrintWindow（PW_RENDERFULLCONTENT），避免被前台窗口遮挡时截到别的窗口；
#   - 仓库根目录 exe 比 .cs 源旧时告警（旧版正是栽在跑了过期 exe 上）。
# 视觉探针：进程/窗口不存在即失败退出；截图仅作人工比对，不自动判定角标正确性。
param([string]$ExePath = '', [int]$TargetMonth = 2)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class W {
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint x, uint y, uint d, UIntPtr i);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
  [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
  public struct RECT { public int L, T, R, B; }
  public struct POINT { public int X, Y; }
}
'@
[W]::SetProcessDPIAware() | Out-Null
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
$dir = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
if (-not $ExePath) { $ExePath = Join-Path $dir 'TaskbarChinaClock.exe' }

# 仓库根 exe 过期告警：源码比 exe 新说明没重新编译（旧版 B1 曾因此验证了旧构建）
$exeItem = Get-Item -LiteralPath $ExePath
$newestSrc = (Get-ChildItem -LiteralPath $dir -Filter '*.cs' -Recurse -File |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1).LastWriteTime
if ($exeItem.LastWriteTime -lt $newestSrc) {
    Write-Warning ('exe is older than newest .cs source (exe=' + $exeItem.LastWriteTime.ToString('s') +
        ' src=' + $newestSrc.ToString('s') + '). Run scripts\build.ps1 or pass -ExePath to a fresh build.')
}

$oldDataDir = $env:CHINA_CLOCK_DATA_DIR   # 保留调用者原值，退出时还原
$dataDir = Join-Path ([IO.Path]::GetTempPath()) ('chinaclock-b1-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
$env:CHINA_CLOCK_DATA_DIR = $dataDir
$fail = $null
try {

# 默认设置（AutoFetchHolidays=true）会在线拉取休/班数据，截图角标依赖网络可用。
$p = Start-Process -FilePath $ExePath -ArgumentList '--show-panel' -PassThru
$hw = [IntPtr]::Zero
foreach ($i in 1..25) {
    Start-Sleep -Milliseconds 200
    if ($p.HasExited) { throw ('process exited before showing a window (exit code ' + $p.ExitCode + ')') }
    $script:hit = [IntPtr]::Zero
    $cb = [W+EnumProc]{
        param($h, $l)
        $pid2 = 0
        [W]::GetWindowThreadProcessId($h, [ref]$pid2) | Out-Null
        if ($pid2 -eq $p.Id -and [W]::IsWindowVisible($h)) {
            $r = New-Object W+RECT
            [W]::GetWindowRect($h, [ref]$r) | Out-Null
            if (($r.R - $r.L) -gt 300 -and ($r.B - $r.T) -gt 400) { $script:hit = $h; return $false }
        }
        return $true
    }
    [W]::EnumWindows($cb, [IntPtr]::Zero) | Out-Null
    if ($script:hit -ne [IntPtr]::Zero) { $hw = $script:hit; break }
}
if ($hw -eq [IntPtr]::Zero) { throw 'panel not found' }

function Get-Rect([IntPtr]$h) {
    $r = New-Object W+RECT
    [W]::GetWindowRect($h, [ref]$r) | Out-Null
    return $r
}

# 截图窗口自身内容（遮挡免疫）；PrintWindow 失败再退回屏幕拷贝
function Shot-Window([IntPtr]$h, [string]$name) {
    Start-Sleep -Milliseconds 400
    $r = Get-Rect $h
    $w = $r.R - $r.L; $ht = $r.B - $r.T
    $bmp = New-Object System.Drawing.Bitmap($w, $ht)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    $ok = [W]::PrintWindow($h, $hdc, 2)   # PW_RENDERFULLCONTENT
    $g.ReleaseHdc($hdc)
    $g.Dispose()
    if (-not $ok) {
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CopyFromScreen($r.L, $r.T, 0, 0, (New-Object System.Drawing.Size($w, $ht)))
        $g.Dispose()
    }
    $out = Join-Path $dir $name
    $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    if (-not (Test-Path -LiteralPath $out)) { throw ('screenshot not written: ' + $name) }
    Write-Output ('saved: ' + $name)
}

# 点击：SetCursorPos 后立即回读光标校验（真实鼠标移动会覆盖虚拟定位），再注入
# 下/上两击。实测本机面板对"零间隔 SendInput 三合一批"无反应（17:18/17:19 两轮
# 通过遮挡守卫且 sent=3/3 却无状态变化），而 SetCursorPos -> mouse_event 方式
# （17:01/17:02/17:07/17:21 四轮）稳定命中，故沿用后者。
function Click-Frac([double]$fx, [double]$fy) {
    if ($p.HasExited) { throw 'clock process exited mid-probe' }
    $r = Get-Rect $hw
    $x = $r.L + [int][Math]::Round(($r.R - $r.L) * $fx)
    $y = $r.T + [int][Math]::Round(($r.B - $r.T) * $fy)
    # 遮挡守卫：落点处的顶层窗口必须还是面板本体。面板被浏览器等窗口盖住时，
    # 注入点击会落到别人的窗口上（既测不到，还误点用户界面）——直接报错中止。
    $ptAt = New-Object W+POINT
    $ptAt.X = $x; $ptAt.Y = $y
    $under = [W]::WindowFromPoint($ptAt)
    if ($under -ne $hw) {
        throw ('click point (' + $x + ',' + $y + ') is occluded by another window; ' +
            'the panel must be visible on screen when this probe runs. Close/move the overlapping window and rerun.')
    }
    $placed = $false
    foreach ($try in 1..3) {
        [W]::SetCursorPos($x, $y) | Out-Null
        Start-Sleep -Milliseconds 60
        $pt = New-Object W+POINT
        [W]::GetCursorPos([ref]$pt) | Out-Null
        if ($pt.X -eq $x -and $pt.Y -eq $y) { $placed = $true; break }
        Write-Output ('cursor moved by real input (' + $pt.X + ',' + $pt.Y + '), repositioning (' + $try + '/3)')
    }
    if (-not $placed) { throw 'cursor keeps being moved by real input; rerun when the mouse is idle' }
    [W]::mouse_event(0x02, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 70
    [W]::mouse_event(0x04, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 700
}

# 点击效果校验：窗口 24x24 缩略图哈希。点击后视图必须变化，否则视为被桌面噪声
# 吃掉（真人鼠标/前台弹窗竞争），换一次机会重试。
function View-Hash([IntPtr]$h) {
    $r = Get-Rect $h
    $w = $r.R - $r.L; $ht = $r.B - $r.T
    $bmp = New-Object System.Drawing.Bitmap($w, $ht)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    [W]::PrintWindow($h, $hdc, 2) | Out-Null
    $g.ReleaseHdc($hdc); $g.Dispose()
    $thumb = New-Object System.Drawing.Bitmap(24, 24)
    $tg = [System.Drawing.Graphics]::FromImage($thumb)
    $tg.DrawImage($bmp, 0, 0, 24, 24)
    $tg.Dispose()
    $ms = New-Object IO.MemoryStream
    $thumb.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $thumb.Dispose(); $bmp.Dispose()
    $sha = [Security.Cryptography.SHA256]::Create()
    $hash = [BitConverter]::ToString($sha.ComputeHash($ms.ToArray())).Replace('-', '')
    $sha.Dispose(); $ms.Dispose()
    return $hash
}

# 当前月块标题（视口顶块）：实测比例（详情卡片未开时标定于 678/683 两种窗宽）。
# 月历 → 选月：点块标题下钻（DrillTitle 仅在 _pickMode==0 可达）。
Shot-Window $hw 'b1-step1-panel.png'

# 带效果校验的点击：点击前后窗口缩略图哈希必须变化，否则重试
function Click-Verified([double]$fx, [double]$fy, [int]$tries) {
    $before = View-Hash $hw
    foreach ($i in 1..$tries) {
        Click-Frac $fx $fy
        $after = View-Hash $hw
        if ($after -ne $before) { return }
        Write-Output ('click had no visible effect (attempt ' + $i + '/' + $tries + '), retrying')
    }
    throw ('click at (' + $fx + ',' + $fy + ') never changed the view; desktop too busy - rerun when idle')
}

Click-Verified 0.43 0.24 3
Shot-Window $hw 'b1-step2-monthpick.png'

# 选月器 12 格（4 列 × 3 行）铺在月历列上；2月 = 第 1 格（0 基），
# 实测格心比例 row0: (0.60w, 0.34h)。选中后视口顶块归位为目标月。
$m = $TargetMonth - 1
$fx = 0.385 + 0.145 * (($m % 4) + 0.5)
$fy = 0.338 + 0.228 * [Math]::Floor($m / 4)
Click-Verified $fx $fy 3
$stamp = (Get-Date).ToString('yyyy')
Shot-Window $hw ('b1-' + $stamp + 'feb.png')

if ($p.HasExited) { throw 'clock process exited before final capture' }

} catch {
    $fail = $_
} finally {
    # 只停本脚本启动的进程（绝不按进程名误杀用户正在运行的时钟）
    if ($p -ne $null -and -not $p.HasExited) { try { $p.Kill() } catch { } }
    if ($null -ne $oldDataDir) { $env:CHINA_CLOCK_DATA_DIR = $oldDataDir }
    else { Remove-Item Env:CHINA_CLOCK_DATA_DIR -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 300
    try { Remove-Item -Recurse -Force $dataDir -ErrorAction Stop } catch { }
}
if ($fail -ne $null) { Write-Output ('FAILED: ' + $fail.ToString()); exit 1 }
Write-Output 'done'
