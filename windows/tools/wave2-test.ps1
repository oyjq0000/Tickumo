# 第二波交互测试：日程圆点 → 悬停日程提示 → 单击日期卡片 → 设置窗口截图
# 审查 T15/R11 重写：数据写入独立临时目录（CHINA_CLOCK_DATA_DIR），不触碰真实
# %APPDATA%；只管理本脚本自己启动的进程；种子日期相对测试当天生成；
# 退出时还原调用者的环境变量。几何按当前面板布局（逻辑 708x575：卡片区 244 +
# 月历区 464，格宽 58/行高 60，周一为首列）；单击打开日期卡片（编辑入口已收敛到
# 卡片按钮，旧"双击编辑器"语义已移除）。这是视觉探针：进程/窗口不存在即失败退出，
# 截图仅作人工比对，不自动判定 UI 正确性。
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class W {
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint x, uint y, uint d, UIntPtr i);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
  [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
  public struct RECT { public int L, T, R, B; }
  public struct POINT { public int X, Y; }
}
'@
[W]::SetProcessDPIAware() | Out-Null
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
$dir = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
$oldDataDir = $env:CHINA_CLOCK_DATA_DIR   # 保留调用者原值，退出时还原

# ---- 独立测试数据目录（绝不写真实用户数据）----
$dataDir = Join-Path ([IO.Path]::GetTempPath()) ('chinaclock-wave2-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
$env:CHINA_CLOCK_DATA_DIR = $dataDir
$spawned = @()
$fail = $null
try {

# 测试设置：浅色 + 红强调色 + 周数列 + 东京第二时钟；并预置日程（相对今天）
$tomorrow = (Get-Date).Date.AddDays(1).ToString('yyyy-MM-dd')
$nextWeek = (Get-Date).Date.AddDays(7).ToString('yyyy-MM-dd')
$cfg = Join-Path $dataDir 'settings.ini'
Set-Content -Path $cfg -Value @('ShowSeconds=True','ShowWeekday=True','ShowDateLine=True','CustomTimeFormat=','ShowSecondClock=True','SecondTzId=Tokyo Standard Time','SecondTzLabel=东京','ShowWeekNumbers=True','ThemeMode=1','Accent=#C94F4F','AutoFetchHolidays=False','HolidaysFetchedAt=') -Encoding UTF8
Set-Content -Path (Join-Path $dataDir 'agenda.txt') -Value @(
  "$tomorrow|提交周报", "$tomorrow|15:00 例会", "$nextWeek|口径评审") -Encoding UTF8

function Find-BigWindow($procId) {
  $found = [IntPtr]::Zero
  $cb = [W+EnumProc]{
    param($h, $l)
    $pid2 = 0
    [W]::GetWindowThreadProcessId($h, [ref]$pid2) | Out-Null
    if ($pid2 -eq $script:targetPid -and [W]::IsWindowVisible($h)) {
      $r = New-Object W+RECT
      [W]::GetWindowRect($h, [ref]$r) | Out-Null
      if (($r.R - $r.L) -gt 300 -and ($r.B - $r.T) -gt 400) { $script:hit = $h; return $false }
    }
    return $true
  }
  $script:targetPid = $procId; $script:hit = [IntPtr]::Zero
  [W]::EnumWindows($cb, [IntPtr]::Zero) | Out-Null
  return $script:hit
}

function Wait-Window($proc) {
  foreach ($i in 1..25) {
    if ($proc.HasExited) { throw "process exited before showing a window (exit code $($proc.ExitCode)); single-instance data-dir mutex or startup crash?" }
    $hw = Find-BigWindow $proc.Id
    if ($hw -ne [IntPtr]::Zero) { return $hw }
    Start-Sleep -Milliseconds 200
  }
  throw 'window not found'
}

function Assert-Alive([string]$step) {
  foreach ($proc in $spawned) {
    if (-not $proc.HasExited) { return }
  }
  throw "clock process died at step: $step"
}

# 截图窗口自身内容：PrintWindow(PW_RENDERFULLCONTENT) 不受前台遮挡窗口影响
# （实测设置窗曾被前台半透明窗盖住，CopyFromScreen 截出的标签区域发白不可读）。
# PrintWindow 失败时退回屏幕拷贝（含 8px 边距）。
function Shot-Rect($hw, $r, $name) {
  $w = $r.R - $r.L; $h = $r.B - $r.T
  $bmp = New-Object System.Drawing.Bitmap($w, $h)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $hdc = $g.GetHdc()
  $ok = [W]::PrintWindow($hw, $hdc, 2)
  $g.ReleaseHdc($hdc)
  $g.Dispose()
  if (-not $ok) {
    $m = 8
    $scr = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $x = [Math]::Max(0, $r.L - $m); $y = [Math]::Max(0, $r.T - $m)
    $w2 = [Math]::Min($scr.Width - $x, $w + $m * 2)
    $h2 = [Math]::Min($scr.Height - $y, $h + $m * 2)
    $bmp.Dispose()
    $bmp = New-Object System.Drawing.Bitmap($w2, $h2)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($x, $y, 0, 0, (New-Object System.Drawing.Size($w2, $h2)))
    $g.Dispose()
  }
  $out = Join-Path $dir $name
  $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
  $g.Dispose(); $bmp.Dispose()
  if (-not (Test-Path -LiteralPath $out)) { throw "screenshot not written: $name" }
  Write-Output "saved: $name"
}

function Get-Rect($hw) {
  $r = New-Object W+RECT
  [W]::GetWindowRect($hw, [ref]$r) | Out-Null
  return $r
}

# 今天在月历网格里的格心。按**内容几何**换算（复审 R11/S 提示）：窗口宽度随
# 适屏策略变化（卡片并排/收缩/覆盖式），不能再按整窗 708 等比缩放——那样在
# 小屏或覆盖式下会点到别的格子。这里按实际窗宽推出月历区起点与格宽：
#   月历区起点 = 窗口宽 - 月历区宽（覆盖式时月历占满，起点=0）
#   月历区宽   = 2*pad + 周数列 + 7*格宽（与源码一致：pad=14, 周数列=30, 格宽=58）
#   格心 x = 起点 + pad + 周数列 + 格宽*col + 格宽/2
#   行心 y = 头部(约 132) + 标题(32) + 周行(28) + 格高*row + 格高/2
function Get-TodayCell([datetime]$day, [int]$winW, [int]$winH) {
  $col = ([int][dayofweek]$day.DayOfWeek + 6) % 7          # Mon=0..Sun=6
  $first = New-Object datetime($day.Year, $day.Month, 1)
  $offset = ([int][dayofweek]$first.DayOfWeek + 6) % 7
  $row = [Math]::Floor(($offset + $day.Day - 1) / 7)
  $pad = 14; $wk = 30; $cell = 58; $cellH = 60
  $calW = 2 * $pad + $wk + 7 * $cell
  $calX = [Math]::Max(0, $winW - $calW)                     # 并排时月历靠右；覆盖式时靠左/占满
  $x = $calX + $pad + $wk + $cell * $col + [int]($cell / 2)
  $y = 132 + 32 + 28 + $cellH * $row + [int]($cellH / 2)
  # 纵向按实际窗高等比换算（头部/标题/周行是固定逻辑高度，视口高度会变）
  $y = [int][Math]::Round($y * $winH / 575.0)
  return @($x, $y)
}

# ---- 1. 日历面板：圆点/悬停/单击卡片 ----
$p = Start-Process -FilePath (Join-Path $dir 'TaskbarChinaClock.exe') -ArgumentList '--show-panel' -PassThru
$spawned += $p
Start-Sleep -Milliseconds 600
$hw = Wait-Window $p
$r = Get-Rect $hw
$w = $r.R - $r.L; $h = $r.B - $r.T
$cell = Get-TodayCell (Get-Date) $w $h
$tx = $r.L + $cell[0]
$ty = $r.T + $cell[1]

Shot-Rect $hw $r 'ag-1-dot.png'                                    # 格底圆点
[W]::SetCursorPos($tx, $ty) | Out-Null
Start-Sleep -Milliseconds 1000
Assert-Alive 'hover'
Shot-Rect $hw $r 'ag-2-tip.png'                                    # 悬停日程提示
# 点击（遮挡守卫 + 光标校验）：SetCursorPos 后回读光标确认没被真人鼠标移走，
# 再注入下/上两击。遮挡时绝不注入（会误点用户窗口），直接报错中止。
function Click-Cell([int]$x, [int]$y) {
  $ptAt = New-Object W+POINT
  $ptAt.X = $x; $ptAt.Y = $y
  if ([W]::WindowFromPoint($ptAt) -ne $hw) { throw "click point ($x,$y) is occluded by another window; close/move it and rerun" }
  $placed = $false
  foreach ($tryN in 1..3) {
    [W]::SetCursorPos($x, $y) | Out-Null
    Start-Sleep -Milliseconds 60
    $pt = New-Object W+POINT
    [W]::GetCursorPos([ref]$pt) | Out-Null
    if ($pt.X -eq $x -and $pt.Y -eq $y) { $placed = $true; break }
  }
  if (-not $placed) { throw 'cursor keeps being moved by real input; rerun when the mouse is idle' }
  [W]::mouse_event(0x02, 0, 0, 0, [UIntPtr]::Zero)
  Start-Sleep -Milliseconds 70
  [W]::mouse_event(0x04, 0, 0, 0, [UIntPtr]::Zero)
}
Click-Cell $tx $ty                                              # 单击 → 日期卡片
Start-Sleep -Milliseconds 900
Assert-Alive 'card click'
$r2 = Get-Rect $hw
Shot-Rect $hw $r2 'ag-3-card.png'                                  # 日期卡片（含日程/编辑按钮）

# ---- 2. 设置窗口 ----
try { if (-not $p.HasExited) { $p.Kill() } } catch { }
Start-Sleep -Milliseconds 400
$p2 = Start-Process -FilePath (Join-Path $dir 'TaskbarChinaClock.exe') -ArgumentList '--settings' -PassThru
$spawned += $p2
Start-Sleep -Milliseconds 1500
$hw2 = Wait-Window $p2
Shot-Rect $hw2 (Get-Rect $hw2) 'settings.png'

} catch {
  $fail = $_
} finally {
  # 只停本脚本启动的进程（绝不按进程名误杀用户正在运行的时钟）
  foreach ($proc in $spawned) { try { if (-not $proc.HasExited) { $proc.Kill() } } catch { } }
  if ($null -ne $oldDataDir) { $env:CHINA_CLOCK_DATA_DIR = $oldDataDir }
  else { Remove-Item Env:CHINA_CLOCK_DATA_DIR -ErrorAction SilentlyContinue }
  Start-Sleep -Milliseconds 300
  try { Remove-Item -Recurse -Force $dataDir -ErrorAction Stop } catch { }
}
if ($fail -ne $null) { Write-Output ("FAILED: " + $fail.Message); exit 1 }
Write-Output 'done'
