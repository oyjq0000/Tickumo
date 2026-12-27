# Isolated companion input verification with temporary external frames.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class CompanionInputNative {
  public delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);
  [StructLayout(LayoutKind.Sequential)]
  public struct RECT { public int Left, Top, Right, Bottom; }
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern bool ClipCursor(IntPtr rect);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr handle);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr handle, StringBuilder text, int capacity);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr handle);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr handle, out RECT rect);
  [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);
  public static bool CalendarVisible(int processId, IntPtr overlay) {
    bool found = false;
    EnumWindows(delegate(IntPtr handle, IntPtr parameter) {
      uint id;
      GetWindowThreadProcessId(handle, out id);
      RECT r;
      if (id == (uint)processId && handle != overlay && IsWindowVisible(handle) &&
          GetWindowRect(handle, out r) && r.Right - r.Left >= 300 && r.Bottom - r.Top >= 350)
        found = true;
      return !found;
    }, IntPtr.Zero);
    return found;
  }
  public static IntPtr FindOverlay(int processId, string title) {
    IntPtr found = IntPtr.Zero;
    EnumWindows(delegate(IntPtr handle, IntPtr parameter) {
      uint id;
      GetWindowThreadProcessId(handle, out id);
      if (id != (uint)processId || !IsWindowVisible(handle)) return true;
      StringBuilder text = new StringBuilder(256);
      GetWindowText(handle, text, text.Capacity);
      if (text.ToString() != title) return true;
      found = handle;
      return false;
    }, IntPtr.Zero);
    return found;
  }
}
'@
[CompanionInputNative]::SetProcessDPIAware() | Out-Null
$repo = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $repo 'artifacts\windows\TaskbarChinaClock.exe'
$data = Join-Path $repo 'artifacts\companion-input-data'
$out = Join-Path $repo 'artifacts\windows'
$oldData = $env:CHINA_CLOCK_DATA_DIR
$proc = $null
$initialCursor = [System.Windows.Forms.Cursor]::Position
$overlay = [IntPtr]::Zero
$focusForm = $null
function Save-Frame([string]$Action, [System.Drawing.Color]$Color) {
  $dir = Join-Path $data ('companion\frames\' + $Action)
  New-Item -ItemType Directory -Force -Path $dir | Out-Null
  $bmp = New-Object System.Drawing.Bitmap 512,768
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  try {
    $g.Clear([System.Drawing.Color]::Transparent)
    $brush = New-Object System.Drawing.SolidBrush $Color
    try { $g.FillEllipse($brush, 156, 120, 200, 560) } finally { $brush.Dispose() }
    $bmp.Save((Join-Path $dir '01.png'), [System.Drawing.Imaging.ImageFormat]::Png)
  } finally { $g.Dispose(); $bmp.Dispose() }
}
function Get-Bounds([IntPtr]$Handle) {
  $r = New-Object CompanionInputNative+RECT
  if (-not [CompanionInputNative]::GetWindowRect($Handle, [ref]$r)) { throw 'Could not read overlay bounds' }
  return $r
}
function Find-Overlay([int]$ProcessId) {
  $name = [string]::Join('', @([char]0x523B,[char]0x8C46,[char]0x20,[char]0x00B7,[char]0x20,[char]0x684C,[char]0x9762,[char]0x4F19,[char]0x4F34,[char]0x4E0E,[char]0x989D,[char]0x5EA6))
  for ($i = 0; $i -lt 40; $i++) {
    $handle = [CompanionInputNative]::FindOverlay($ProcessId, $name)
    if ($handle -ne [IntPtr]::Zero) { return $handle }
    if (-not $proc.HasExited) { Start-Sleep -Milliseconds 500 } else { throw 'Companion preview exited before creating its overlay' }
  }
  throw 'Companion overlay was not found'
}
function Send-MouseMessage([uint32]$Message, [uint32]$Buttons) {
  $r = Get-Bounds $script:overlay
  $clientX = $script:lastMouseX - $r.Left
  $clientY = $script:lastMouseY - $r.Top
  [CompanionInputNative]::SetCursorPos($script:lastMouseX, $script:lastMouseY) | Out-Null
  $lParam = [IntPtr](($clientX -band 0xFFFF) -bor (($clientY -band 0xFFFF) -shl 16))
  [CompanionInputNative]::SendMessage($script:overlay, $Message, [IntPtr]$Buttons, $lParam) | Out-Null
}
function Mouse-Move([int]$X, [int]$Y) {
  $script:lastMouseX = $X
  $script:lastMouseY = $Y
  Send-MouseMessage 0x0200 ($(if ($script:mouseDown) { 1 } else { 0 }))
}
function Mouse-Down {
  $script:mouseDown = $true
  Send-MouseMessage 0x0201 1
}
function Mouse-Up {
  if (-not $script:mouseDown) { return }
  Send-MouseMessage 0x0202 0
  $script:mouseDown = $false
}
function Capture-Overlay([IntPtr]$Handle, [string]$Name, [switch]$KeepCapture) {
  if ($null -eq $script:focusForm) { throw 'Capture backdrop is unavailable' }
  $r = Get-Bounds $Handle
  $script:focusForm.Size = New-Object System.Drawing.Size -ArgumentList 426,318
  $script:focusForm.Location = New-Object System.Drawing.Point -ArgumentList $r.Left,($r.Bottom - 318)
  $script:focusForm.Refresh()
  [CompanionInputNative]::SetWindowPos($Handle, [IntPtr]::new(-1), 0,0,0,0,0x0043) | Out-Null
  $r = Get-Bounds $Handle
  $width = $r.Right - $r.Left
  $height = $r.Bottom - $r.Top
  $bmp = New-Object System.Drawing.Bitmap $width,$height
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  try {
    $g.CopyFromScreen($r.Left, $r.Top, 0, 0, $bmp.Size)
    $bmp.Save((Join-Path $out $Name), [System.Drawing.Imaging.ImageFormat]::Png)
  } finally { $g.Dispose(); $bmp.Dispose() }
}
try {
  if (Test-Path -LiteralPath $data) { Remove-Item -LiteralPath $data -Recurse -Force }
  New-Item -ItemType Directory -Force -Path $data | Out-Null
  Save-Frame 'drag' ([System.Drawing.Color]::Orange)
  Save-Frame 'pet' ([System.Drawing.Color]::MediumPurple)
  $manifest = '{"animations":{"drag":{"frames":["frames/drag/01.png"],"frameDurationsMs":[200]},"pet":{"frames":["frames/pet/01.png"],"frameDurationsMs":[5000]}}}'
  [IO.File]::WriteAllText((Join-Path $data 'companion\manifest.json'), $manifest, (New-Object System.Text.UTF8Encoding($false)))
  $ini = "CompanionEnabled=True`r`nQuotaEnabled=False`r`nOverlayPositionSaved=False`r`nThemeMode=0`r`n"
  [IO.File]::WriteAllText((Join-Path $data 'settings.ini'), $ini, (New-Object System.Text.UTF8Encoding($false)))
  $env:CHINA_CLOCK_DATA_DIR = $data
  # The demo entry creates only the real overlay, not a second taskbar clock/tray icon.
  $proc = Start-Process -FilePath $exe -ArgumentList '--quota-demo' -PassThru
  $overlay = Find-Overlay $proc.Id
  [CompanionInputNative]::ClipCursor([IntPtr]::Zero) | Out-Null
  $focusForm = New-Object System.Windows.Forms.Form
  $focusForm.Text = 'Companion input verification'
  $focusForm.FormBorderStyle = [System.Windows.Forms.FormBorderStyle]::None
  $focusForm.ShowInTaskbar = $false
  $focusForm.BackColor = [System.Drawing.Color]::White
  $focusForm.StartPosition = [System.Windows.Forms.FormStartPosition]::Manual
  $focusForm.Location = New-Object System.Drawing.Point 0,0
  $focusForm.Size = New-Object System.Drawing.Size 426,318
  $focusForm.TopMost = $true
  $focusForm.Show()
  $focusForm.Activate()
  [CompanionInputNative]::SetForegroundWindow($focusForm.Handle) | Out-Null
  Start-Sleep -Seconds 3
  $before = Get-Bounds $overlay
  $width = $before.Right - $before.Left
  $height = $before.Bottom - $before.Top
  # In the combined demo the avatar is centered at 70 DIP in a 230 DIP tall window.
  $avatarX = [int][Math]::Round(70 * $height / 230)
  $x = [int]($before.Left + $avatarX)
  $y = [int]($before.Top + $height * 0.58)
  Mouse-Move $x $y
  Mouse-Down
  Mouse-Move ($x - 20) ($y - 8)
  Mouse-Move ($x - 90) ($y - 35)
  Start-Sleep -Milliseconds 500
  $during = Get-Bounds $overlay
  $dragMoved = [Math]::Abs($during.Left - $before.Left) -ge 60
  if (-not $dragMoved) { Write-Output ('DRAG DID NOT MOVE: before=' + $before.Left + ' after=' + $during.Left) }
  $dragPixel = $null
  for ($attempt = 0; $attempt -lt 10; $attempt++) {
    Capture-Overlay $overlay 'companion-input-drag.png' -KeepCapture
    $dragShot = [System.Drawing.Bitmap]::FromFile((Join-Path $out 'companion-input-drag.png'))
    try { $dragPixel = $dragShot.GetPixel($avatarX, [int]($dragShot.Height / 2)) }
    finally { $dragShot.Dispose() }
    if ([Math]::Abs($dragPixel.R - 255) -le 15 -and [Math]::Abs($dragPixel.G - 165) -le 15 -and $dragPixel.B -le 15) { break }
    Start-Sleep -Milliseconds 100
  }
  if ([Math]::Abs($dragPixel.R - 255) -gt 15 -or [Math]::Abs($dragPixel.G - 165) -gt 15 -or $dragPixel.B -gt 15) {
    throw ('Drag did not render the temporary drag frame: ' + $dragPixel.ToString())
  }
  Mouse-Up
  Start-Sleep -Milliseconds 700
  if ($proc.HasExited) { throw 'Companion exited after drag release' }
  $released = Get-Bounds $overlay
  $releasedHeight = $released.Bottom - $released.Top
  Mouse-Move ([int]($released.Left - 30)) ([int]($released.Top - 30))
  Start-Sleep -Milliseconds 700
  Mouse-Move ([int]($released.Left + $avatarX)) ([int]($released.Top + $releasedHeight * 0.25))
  Mouse-Down
  Start-Sleep -Milliseconds 80
  Mouse-Up
  # A second press cancels the pending single click. Let the system double-click window expire.
  Start-Sleep -Milliseconds ([System.Windows.Forms.SystemInformation]::DoubleClickTime + 60)
  $pixel = $null
  for ($attempt = 0; $attempt -lt 10; $attempt++) {
    Capture-Overlay $overlay 'companion-input-pet.png' -KeepCapture
    $petShot = [System.Drawing.Bitmap]::FromFile((Join-Path $out 'companion-input-pet.png'))
    try { $pixel = $petShot.GetPixel($avatarX, [int]($petShot.Height / 2)) }
    finally { $petShot.Dispose() }
    if ([Math]::Abs($pixel.R - 147) -le 15 -and [Math]::Abs($pixel.G - 112) -le 15 -and [Math]::Abs($pixel.B - 219) -le 15) { break }
    Start-Sleep -Milliseconds 100
  }
  if ([Math]::Abs($pixel.R - 147) -gt 15 -or [Math]::Abs($pixel.G - 112) -gt 15 -or [Math]::Abs($pixel.B - 219) -gt 15) {
    throw ('Head click did not render the temporary pet frame: ' + $pixel.ToString())
  }
  $calendarBounds = Get-Bounds $overlay
  for ($click = 0; $click -lt 2; $click++) {
    Mouse-Move ([int]($calendarBounds.Left + $avatarX)) ([int]($calendarBounds.Top + $releasedHeight * 0.35))
    Mouse-Down
    Mouse-Up
  }
  for ($i = 0; $i -lt 40 -and ![CompanionInputNative]::CalendarVisible($proc.Id, $overlay); $i++) {
    Start-Sleep -Milliseconds 100
  }
  if (![CompanionInputNative]::CalendarVisible($proc.Id, $overlay)) { throw 'Double click did not open the calendar' }
  Capture-Overlay $overlay 'companion-calendar.png'
  if ($proc.HasExited) { throw 'Companion exited after calendar double click' }
  if (-not $dragMoved) { throw 'Overlay did not move during drag' }
  Write-Output 'PASS: drag, release, pet frame and double-click to open the calendar.'
} finally {
  try { Mouse-Up } catch { }
  [System.Windows.Forms.Cursor]::Position = $initialCursor
  if ($null -ne $focusForm) { try { $focusForm.Close(); $focusForm.Dispose() } catch { } }
  if ($null -ne $proc) {
    try { if (-not $proc.HasExited) { $proc.Kill() }; $proc.WaitForExit(3000) | Out-Null } catch { }
  }
  if ($null -ne $oldData) { $env:CHINA_CLOCK_DATA_DIR = $oldData }
  else { Remove-Item Env:CHINA_CLOCK_DATA_DIR -ErrorAction SilentlyContinue }
}
