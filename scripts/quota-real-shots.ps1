# Isolated real CC Switch quota preview. No credentials or response bodies are logged.
param([switch]$AppearanceOnly, [switch]$CombinedOnly)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class QuotaShotNative {
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr handle);
  [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr handle);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr handle, IntPtr dc, uint flags);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
}
'@
[QuotaShotNative]::SetProcessDPIAware() | Out-Null
$dpiGraphics = [System.Drawing.Graphics]::FromHwnd([IntPtr]::Zero)
try { $dpiScale = $dpiGraphics.DpiX / 96.0 } finally { $dpiGraphics.Dispose() }
$repo = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $repo 'artifacts\windows\TaskbarChinaClock.exe'
$outDir = Join-Path $repo 'artifacts\windows'
$dataDir = Join-Path $repo 'artifacts\quota-preview-data'
$oldDataDir = $env:CHINA_CLOCK_DATA_DIR
$proc = $null
$baseName = [string]::Join('', @([char]0x523B,[char]0x8C46,[char]0x20,[char]0x00B7,[char]0x20))
$settingsName = $baseName + [string]::Join('', @([char]0x8BBE,[char]0x7F6E))
$combinedName = $baseName + [string]::Join('', @([char]0x684C,[char]0x9762,[char]0x4F19,[char]0x4F34,[char]0x4E0E,[char]0x989D,[char]0x5EA6))
$quotaOnlyName = $baseName + [string]::Join('', @([char]0x8BA2,[char]0x9605,[char]0x989D,[char]0x5EA6))
$companionOnlyName = $baseName + [string]::Join('', @([char]0x684C,[char]0x9762,[char]0x4F19,[char]0x4F34))
$quotaToggleName = [string]::Join('', @([char]0x663E,[char]0x793A,[char]0x8BA2,[char]0x9605,[char]0x989D,[char]0x5EA6))
$companionToggleName = [string]::Join('', @([char]0x663E,[char]0x793A,[char]0x684C,[char]0x9762,[char]0x4F19,[char]0x4F34))
$allOverlayNames = @($combinedName, $quotaOnlyName, $companionOnlyName)
function Find-Window([int]$ProcessId, [string]$Name) {
  $root = [System.Windows.Automation.AutomationElement]::RootElement
  $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
  $windows = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $condition)
  foreach ($window in $windows) { if ($window.Current.Name -eq $Name) { return $window } }
  return $null
}
function Wait-Window([int]$ProcessId, [string]$Name) {
  for ($i = 0; $i -lt 40; $i++) {
    $window = Find-Window $ProcessId $Name
    if ($null -ne $window) { return $window }
    Start-Sleep -Milliseconds 500
  }
  throw ('Window not found in isolated preview process: ' + $ProcessId + ' / ' + $Name)
}
function Save-Bitmap($Bitmap, [string]$Name) {
  $path = Join-Path $outDir $Name
  $Bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
  Write-Output ('saved ' + $Name)
}
function Capture-Window($Window, [string]$Name) {
  $r = $Window.Current.BoundingRectangle
  if ($r.Width -le 0 -or $r.Height -le 0) { throw 'Empty preview window bounds' }
  if ($Name -like '*settings.png') {
    $bmp = New-Object System.Drawing.Bitmap([int]$r.Width, [int]$r.Height, [System.Drawing.Imaging.PixelFormat]::Format32bppPArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
      $g.Clear([System.Drawing.Color]::White)
      $dc = $g.GetHdc()
      try { $ok = [QuotaShotNative]::PrintWindow([IntPtr]$Window.Current.NativeWindowHandle, $dc, 2) }
      finally { $g.ReleaseHdc($dc) }
      if (-not $ok) { throw 'PrintWindow failed for settings preview' }
      Save-Bitmap $bmp $Name
    } finally { $g.Dispose(); $bmp.Dispose() }
    return
  }
  # Layered windows cannot be captured by PrintWindow. Put a script-owned white
  # backdrop behind the isolated overlay so screenshots contain no other app.
  $scale = $dpiScale
  $expandedWidth = [int](426 * $scale)
  $expandedHeight = [int][Math]::Max(318 * $scale, $r.Height)
  $backdrop = New-Object System.Windows.Forms.Form
  $backdrop.FormBorderStyle = [System.Windows.Forms.FormBorderStyle]::None
  $backdrop.ShowInTaskbar = $false
  $backdrop.StartPosition = [System.Windows.Forms.FormStartPosition]::Manual
  $backdrop.BackColor = [System.Drawing.Color]::White
  $backdrop.TopMost = $true
  $backdrop.Size = New-Object System.Drawing.Size -ArgumentList $expandedWidth,$expandedHeight
  $backdrop.Location = New-Object System.Drawing.Point -ArgumentList ([int]$r.Left),([int]($r.Bottom - $expandedHeight))
  try {
    $backdrop.Show()
    [QuotaShotNative]::SetWindowPos([IntPtr]$Window.Current.NativeWindowHandle, [IntPtr]::new(-1), 0,0,0,0, 0x0043) | Out-Null
    Start-Sleep -Milliseconds 500
    $r = $Window.Current.BoundingRectangle
    $bmp = New-Object System.Drawing.Bitmap([int]$r.Width, [int]$r.Height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
      $size = New-Object System.Drawing.Size -ArgumentList ([int]$r.Width),([int]$r.Height)
      $g.CopyFromScreen([int]$r.Left, [int]$r.Top, 0, 0, $size)
      Save-Bitmap $bmp $Name
    } finally { $g.Dispose(); $bmp.Dispose() }
  } finally { $backdrop.Close(); $backdrop.Dispose() }
}
function Stop-Preview {
  if ($null -ne $script:proc) {
    try { if (-not $script:proc.HasExited) { $script:proc.Kill() }; $script:proc.WaitForExit(3000) | Out-Null } catch { }
    $script:proc = $null
  }
}
function Start-Preview([bool]$Companion, [bool]$Quota, [int]$SettingsPage,
  [int]$WarningPercent = 20, [string]$NormalColor = '', [string]$WarningColor = '', [string]$DepletedColor = '') {
  Stop-Preview
  $ini = "CompanionEnabled=$Companion`r`nQuotaEnabled=$Quota`r`nQuotaRefreshMinutes=5`r`nOverlayPositionSaved=False`r`nThemeMode=0`r`n"
  $ini += "QuotaWarningPercent=$WarningPercent`r`nQuotaNormalColor=$NormalColor`r`nQuotaWarningColor=$WarningColor`r`nQuotaDepletedColor=$DepletedColor`r`n"
  [IO.File]::WriteAllText((Join-Path $dataDir 'settings.ini'), $ini, (New-Object System.Text.UTF8Encoding($false)))
  $script:proc = Start-Process -FilePath $exe -ArgumentList ("--settings:" + $SettingsPage) -PassThru
  return Wait-Window $script:proc.Id $settingsName
}
function Close-Settings($Settings) {
  $pattern = $Settings.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
  $pattern.Close()
  Start-Sleep -Seconds 2
  if ($script:proc.HasExited) { throw 'Isolated preview exited after closing settings' }
}
function Click-Overlay($Window, [double]$X, [double]$Y) {
  $r = $Window.Current.BoundingRectangle
  [QuotaShotNative]::SetCursorPos([int]($r.Left + $X * $dpiScale), [int]($r.Top + $Y * $dpiScale)) | Out-Null
  [QuotaShotNative]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
  [QuotaShotNative]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
}
function Wait-Expanded([int]$ProcessId, [string]$Name) {
  $window = Wait-Window $ProcessId $Name
  for ($i = 0; $i -lt 20 -and $window.Current.BoundingRectangle.Height -lt (300 * $dpiScale); $i++) {
    Start-Sleep -Milliseconds 300
    $window = Wait-Window $ProcessId $Name
  }
  if ($window.Current.BoundingRectangle.Height -lt (300 * $dpiScale)) { throw ('Overlay did not expand: ' + $Name) }
  return $window
}
function Select-SettingsPage($Settings, [int]$Index) {
  $r = $Settings.Current.BoundingRectangle
  [QuotaShotNative]::SetCursorPos([int]($r.Left + 84 * $dpiScale), [int]($r.Top + (48 + 12 + $Index * 44 + 18) * $dpiScale)) | Out-Null
  [QuotaShotNative]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
  [QuotaShotNative]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
  Start-Sleep -Milliseconds 700
}
function Find-SettingControl($Settings, [string]$Name) {
  $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Name)
  for ($i = 0; $i -lt 12; $i++) {
    $control = $Settings.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if ($null -ne $control) { return $control }
    Start-Sleep -Milliseconds 500
  }
  return $null
}
function Toggle-Setting($Settings, [string]$Name) {
  $control = Find-SettingControl $Settings $Name
  if ($null -eq $control) { throw ('Settings toggle not found: ' + $Name) }
  $pattern = $control.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
  $pattern.Toggle()
  Start-Sleep -Seconds 1
}
function Assert-OnlyOverlay([int]$ProcessId, [string]$Expected, [string[]]$AllNames) {
  if ($Expected.Length -gt 0) { $null = Wait-Window $ProcessId $Expected }
  foreach ($name in $AllNames) {
    if ($name -eq $Expected) { continue }
    if ($null -ne (Find-Window $ProcessId $name)) { throw ('Unexpected overlay remains: ' + $name) }
  }
}
try {
  if (Test-Path -LiteralPath $dataDir) { Remove-Item -LiteralPath $dataDir -Recurse -Force }
  New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
  $env:CHINA_CLOCK_DATA_DIR = $dataDir

  if (-not $AppearanceOnly) {
  $settings = Start-Preview $true $true 5
  Start-Sleep -Seconds 12
  if ($proc.HasExited) { throw 'Isolated combined preview exited unexpectedly' }
  Capture-Window $settings 'quota-real-settings.png'

  # Exercise live setting changes in one process: combined -> each single layout
  # -> both off -> combined. No restart and no persisted legacy master switch.
  Toggle-Setting $settings $quotaToggleName
  Assert-OnlyOverlay $proc.Id $companionOnlyName $allOverlayNames
  Toggle-Setting $settings $quotaToggleName
  Assert-OnlyOverlay $proc.Id $combinedName $allOverlayNames
  Select-SettingsPage $settings 4
  Toggle-Setting $settings $companionToggleName
  Assert-OnlyOverlay $proc.Id $quotaOnlyName $allOverlayNames
  Toggle-Setting $settings $companionToggleName
  Assert-OnlyOverlay $proc.Id $combinedName $allOverlayNames
  Select-SettingsPage $settings 5
  Toggle-Setting $settings $quotaToggleName
  Assert-OnlyOverlay $proc.Id $companionOnlyName $allOverlayNames
  Select-SettingsPage $settings 4
  Toggle-Setting $settings $companionToggleName
  Assert-OnlyOverlay $proc.Id '' $allOverlayNames
  Toggle-Setting $settings $companionToggleName
  Assert-OnlyOverlay $proc.Id $companionOnlyName $allOverlayNames
  Select-SettingsPage $settings 5
  Toggle-Setting $settings $quotaToggleName
  Assert-OnlyOverlay $proc.Id $combinedName $allOverlayNames
  Write-Output 'live layout switching passed: combined / companion / quota / off'

  $combined = Wait-Window $proc.Id $combinedName
  Close-Settings $settings
  Capture-Window $combined 'quota-real-collapsed.png'
  Click-Overlay $combined 220 110
  $combined = Wait-Expanded $proc.Id $combinedName
  Capture-Window $combined 'quota-real-expanded.png'
  $baseExpandedHeight = $combined.Current.BoundingRectangle.Height
  Click-Overlay $combined 250 182
  for ($i = 0; $i -lt 20 -and $combined.Current.BoundingRectangle.Height -le $baseExpandedHeight; $i++) {
    Start-Sleep -Milliseconds 250
    $combined = Wait-Window $proc.Id $combinedName
  }
  if ($combined.Current.BoundingRectangle.Height -le $baseExpandedHeight) {
    throw 'Kimi subscription did not expand its additional quota window'
  }
  Capture-Window $combined 'quota-real-expanded-details.png'
  Write-Output 'single-source detail expansion passed with real CC Switch data'
  if ($CombinedOnly) {
    Write-Output 'combined real CC Switch quota preview passed'
    return
  }

  $settings = Start-Preview $false $true 5
  Start-Sleep -Seconds 12
  $quotaOnly = Wait-Window $proc.Id $quotaOnlyName
  Close-Settings $settings
  Capture-Window $quotaOnly 'quota-only-collapsed.png'
  Click-Overlay $quotaOnly 90 70
  $quotaOnly = Wait-Expanded $proc.Id $quotaOnlyName
  Capture-Window $quotaOnly 'quota-only-expanded.png'

  $settings = Start-Preview $true $false 4
  Start-Sleep -Seconds 4
  $companionOnly = Wait-Window $proc.Id $companionOnlyName
  Close-Settings $settings
  Start-Sleep -Seconds 3
  Capture-Window $companionOnly 'companion-only-collapsed.png'
  }

  $settings = Start-Preview $false $true 5 50 '#4472C4' '#9B59B6' '#E0483E'
  Start-Sleep -Seconds 12
  Capture-Window $settings 'quota-appearance-settings.png'
  $quotaOnly = Wait-Window $proc.Id $quotaOnlyName
  Close-Settings $settings
  Capture-Window $quotaOnly 'quota-appearance-collapsed.png'
  Click-Overlay $quotaOnly 90 70
  $quotaOnly = Wait-Expanded $proc.Id $quotaOnlyName
  Capture-Window $quotaOnly 'quota-appearance-expanded.png'
  $appearanceIni = [IO.File]::ReadAllText((Join-Path $dataDir 'settings.ini'))
  if ($appearanceIni -notmatch 'QuotaWarningPercent=50' -or
      $appearanceIni -notmatch 'QuotaNormalColor=#4472C4' -or
      $appearanceIni -notmatch 'QuotaWarningColor=#9B59B6' -or
      $appearanceIni -notmatch 'QuotaDepletedColor=#E0483E') {
    throw 'Custom quota appearance was not preserved by the running application'
  }
  Write-Output 'custom threshold and three quota colors passed with real CC Switch data'
} finally {
  Stop-Preview
  if ($null -ne $oldDataDir) { $env:CHINA_CLOCK_DATA_DIR = $oldDataDir }
  else { Remove-Item Env:CHINA_CLOCK_DATA_DIR -ErrorAction SilentlyContinue }
}
