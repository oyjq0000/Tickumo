# 第三波验证：N2 近期日程列表 + N1 当日提醒气泡（--list-demo，全程无鼠标操作）
# 审查 T15 重写：数据写入独立临时目录（CHINA_CLOCK_DATA_DIR），不触碰真实用户
# 数据；只管理本脚本启动的进程；种子日期相对测试当天生成（含今天的农历/每年项）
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
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  public struct RECT { public int L, T, R, B; }
}
'@
[W]::SetProcessDPIAware() | Out-Null
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
$dir = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
$oldDataDir = $env:CHINA_CLOCK_DATA_DIR   # 保留调用者原值，退出时还原（审查 R11）

# ---- 独立测试数据目录 ----
$dataDir = Join-Path ([IO.Path]::GetTempPath()) ('chinaclock-wave3-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
$env:CHINA_CLOCK_DATA_DIR = $dataDir
$spawned = @()
$fail = $null
try {

# 日程种子：今天两条（一条带时间）、明天一条、公历每年、13 天后一条。
# （农历每年项不可靠地落在"今天"，改为固定农历月中日期进入近期列表验证。）
$today = (Get-Date).Date.ToString('yyyy-MM-dd')
$tomorrow = (Get-Date).Date.AddDays(1).ToString('yyyy-MM-dd')
$later = (Get-Date).Date.AddDays(13).ToString('yyyy-MM-dd')
Set-Content -Path (Join-Path $dataDir 'agenda.txt') -Value @(
  "$today|提交周报",
  "$today|15:00 例会",
  "$tomorrow|看牙医",
  '每年 11-12|结婚纪念日',
  '农历 08-15|妈妈生日(农历)',
  "$later|季度评审"
) -Encoding UTF8

$p = Start-Process -FilePath (Join-Path $dir 'TaskbarChinaClock.exe') -ArgumentList '--list-demo' -PassThru
$spawned += $p

# 面板窗口查找（按本脚本启动的 PID，绝不匹配用户正在运行的实例）
$hw = [IntPtr]::Zero
foreach ($i in 1..25) {
  Start-Sleep -Milliseconds 200
  if ($p.HasExited) { throw ("clock process exited before showing a window (exit code " + $p.ExitCode + ")") }
  $script:targetPid = $p.Id
  $script:hit = [IntPtr]::Zero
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
  [W]::EnumWindows($cb, [IntPtr]::Zero) | Out-Null
  if ($script:hit -ne [IntPtr]::Zero) { $hw = $script:hit; break }
}
if ($hw -eq [IntPtr]::Zero) { throw 'panel window not found' }

function Shot([string]$name, [int]$w, [int]$h, [int]$up) {
  # 进程死了就别再截屏假装成功（审查 R11：此前不检查存活，截图全黑也输出 done）
  foreach ($proc in $spawned) {
    if ($proc.HasExited) { throw "clock process exited before $name (exit code $($proc.ExitCode))" }
  }
  $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
  $bmp = New-Object System.Drawing.Bitmap($w, $h)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.CopyFromScreen($b.Width - $w, $b.Height - $h - $up, 0, 0, (New-Object System.Drawing.Size($w, $h)))
  $out = Join-Path $dir $name
  $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
  $g.Dispose(); $bmp.Dispose()
  if (-not (Test-Path -LiteralPath $out)) { throw "screenshot not written: $name" }
  Write-Output "saved: $name"
}

# 面板整窗截图：按窗口矩形 PrintWindow 取景（旧版固定右下角区域裁剪，高 DPI 下
# 只截到面板一角，近期日程列表整体落在画面外，看起来像"空白列表"）
function Shot-Panel([string]$name) {
  foreach ($proc in $spawned) {
    if ($proc.HasExited) { throw "clock process exited before $name (exit code $($proc.ExitCode))" }
  }
  $r = New-Object W+RECT
  [W]::GetWindowRect($hw, [ref]$r) | Out-Null
  $w = $r.R - $r.L; $h = $r.B - $r.T
  $bmp = New-Object System.Drawing.Bitmap($w, $h)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $hdc = $g.GetHdc()
  $ok = [W]::PrintWindow($hw, $hdc, 2)   # PW_RENDERFULLCONTENT
  $g.ReleaseHdc($hdc)
  $g.Dispose()
  if (-not $ok) {
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.L, $r.T, 0, 0, (New-Object System.Drawing.Size($w, $h)))
    $g.Dispose()
  }
  $out = Join-Path $dir $name
  $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
  $g.Dispose(); $bmp.Dispose()
  if (-not (Test-Path -LiteralPath $out)) { throw "screenshot not written: $name" }
  Write-Output "saved: $name"
}

Start-Sleep -Milliseconds 2500
Shot-Panel 'n2-list.png'          # 列表视图（面板整窗 + 近期日程）

# N1：15s 定时器触发"今日日程"气泡，连拍三张抓 toast
Start-Sleep -Milliseconds 13500
Shot 'n1-toast-1.png' 560 400 0
Start-Sleep -Milliseconds 2500
Shot 'n1-toast-2.png' 560 400 0
Start-Sleep -Milliseconds 2500
Shot 'n1-toast-3.png' 560 400 0

} catch {
  $fail = $_
} finally {
  foreach ($proc in $spawned) { try { if (-not $proc.HasExited) { $proc.Kill() } } catch { } }
  if ($null -ne $oldDataDir) { $env:CHINA_CLOCK_DATA_DIR = $oldDataDir }
  else { Remove-Item Env:CHINA_CLOCK_DATA_DIR -ErrorAction SilentlyContinue }
  Start-Sleep -Milliseconds 300
  try { Remove-Item -Recurse -Force $dataDir -ErrorAction Stop } catch { }
}
if ($fail -ne $null) { Write-Output ("FAILED: " + $fail.Message); exit 1 }
Write-Output 'done'
