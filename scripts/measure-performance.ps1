# Run from the interactive desktop. Each process uses a fresh sample-data directory.
# Reports process CPU (% of one logical core), memory, and GUI resources.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ExePath,
    [Parameter(Mandatory = $true)][string]$OutputPath,
    [ValidateRange(10, 86400)][int]$IdleSeconds = 60,
    [ValidateRange(10, 3600)][int]$PanelSeconds = 60,
    [ValidateRange(0, 1000)][int]$PanelCycles = 20,
    [ValidateSet('system', 'light', 'dark')][string]$Theme = 'system',
    [switch]$HideClockSeconds
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TickumoPerformance {
    public delegate bool WindowCallback(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")] public static extern bool EnumWindows(WindowCallback callback, IntPtr param);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern uint GetGuiResources(IntPtr process, uint flags);
    [DllImport("user32.dll")] public static extern int GetDpiForWindow(IntPtr hwnd);
    public static IntPtr FindVisible(uint pid, bool clock) {
        IntPtr result = IntPtr.Zero;
        EnumWindows(delegate(IntPtr hwnd, IntPtr unused) {
            uint owner;
            GetWindowThreadProcessId(hwnd, out owner);
            if (owner != pid || !IsWindowVisible(hwnd)) return true;
            int style = GetWindowLong(hwnd, -20);
            bool noActivate = (style & 0x08000000) != 0;
            bool toolWindow = (style & 0x80) != 0;
            if (!toolWindow || noActivate != clock) return true;
            result = hwnd;
            return false;
        }, IntPtr.Zero);
        return result;
    }
}
'@

function Wait-Window([bool]$Clock, [bool]$Present) {
    $wait = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($process.HasExited) { throw "Sample process exited early ($($process.ExitCode))." }
        $handle = [TickumoPerformance]::FindVisible($process.Id, $Clock)
        if (($handle -ne [IntPtr]::Zero) -eq $Present) { return $handle }
        Start-Sleep -Milliseconds 40
    } while ($wait.Elapsed.TotalSeconds -lt 6)
    throw "Timed out waiting for the sample window (clock=$Clock, visible=$Present)."
}

function Take-Sample([string]$Scenario) {
    $process.Refresh()
    if ($process.HasExited) { throw "Sample process exited early ($($process.ExitCode))." }
    $samples.Add([pscustomobject]@{
        Scenario = $Scenario
        ElapsedMs = $run.ElapsedMilliseconds
        CpuMs = $process.TotalProcessorTime.TotalMilliseconds
        WorkingSetBytes = $process.WorkingSet64
        PrivateBytes = $process.PrivateMemorySize64
        GdiObjects = [TickumoPerformance]::GetGuiResources($process.Handle, 0)
        UserObjects = [TickumoPerformance]::GetGuiResources($process.Handle, 1)
        Handles = $process.HandleCount
        Threads = $process.Threads.Count
    })
}

function Measure-Window([string]$Scenario, [bool]$PanelVisible, [int]$Seconds) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        Start-Sleep -Milliseconds 100
        if ([TickumoPerformance]::FindVisible($process.Id, $true) -eq [IntPtr]::Zero) {
            throw "Sample clock went away during $Scenario."
        }
        if (([TickumoPerformance]::FindVisible($process.Id, $false) -ne [IntPtr]::Zero) -ne $PanelVisible) {
            throw "Sample panel visibility changed during $Scenario."
        }
        if ($watch.Elapsed.TotalSeconds -ge 1) {
            Take-Sample $Scenario
            if ($watch.Elapsed.TotalSeconds -ge $Seconds) { break }
            # Do not reset elapsed time; sample about once per second including both endpoints.
            $nextSample = [Math]::Floor($watch.Elapsed.TotalSeconds) + 1
            while ($watch.Elapsed.TotalSeconds -lt ($nextSample - 0.1)) { Start-Sleep -Milliseconds 100 }
        }
    }
}

function Toggle-Panel {
    if (-not [TickumoPerformance]::PostMessage($clock, 0x0202, [IntPtr]::Zero, [IntPtr]0x00050005)) {
        throw 'Unable to send a click to the sample clock.'
    }
}

$exe = (Resolve-Path -LiteralPath $ExePath).Path
$output = [IO.Path]::GetFullPath($OutputPath)
$outputDirectory = Split-Path -Parent $output
New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
$sampleDir = Join-Path $outputDirectory ('performance-data-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $sampleDir | Out-Null
$samples = New-Object 'System.Collections.Generic.List[object]'
$utf8 = New-Object System.Text.UTF8Encoding($false)
$themeMode = @{ system = 0; light = 1; dark = 2 }[$Theme]
$showSeconds = -not $HideClockSeconds.IsPresent
[IO.File]::WriteAllText((Join-Path $sampleDir 'settings.ini'),
    "AutoFetchHolidays=False`r`nHotkeyEnabled=False`r`nShowSeconds=$showSeconds`r`nThemeMode=$themeMode`r`n", $utf8)
$today = [DateTime]::UtcNow.AddHours(8).Date
$entries = for ($day = -14; $day -le 30; $day++) {
    $date = $today.AddDays($day).ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture)
    "$date|09:30 Calendar measurement sample $day"
}
[IO.File]::WriteAllLines((Join-Path $sampleDir 'agenda.txt'), [string[]]$entries, $utf8)

$process = $null
$completed = $false
$run = [Diagnostics.Stopwatch]::StartNew()
try {
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $exe
    $start.WorkingDirectory = $sampleDir
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.EnvironmentVariables['CHINA_CLOCK_DATA_DIR'] = $sampleDir
    $process = [Diagnostics.Process]::Start($start)
    $clock = Wait-Window $true $true
    Start-Sleep -Seconds 4
    [void](Wait-Window $false $false)
    Take-Sample 'idle'
    Measure-Window 'idle' $false $IdleSeconds

    Toggle-Panel
    [void](Wait-Window $false $true)
    Start-Sleep -Seconds 2
    Take-Sample 'panel'
    Measure-Window 'panel' $true $PanelSeconds
    Toggle-Panel
    [void](Wait-Window $false $false)
    Start-Sleep -Milliseconds 700
    Take-Sample 'cycle_start'
    for ($i = 0; $i -lt $PanelCycles; $i++) {
        Toggle-Panel
        [void](Wait-Window $false $true)
        Start-Sleep -Milliseconds 700
        Toggle-Panel
        [void](Wait-Window $false $false)
        Start-Sleep -Milliseconds 700
        Take-Sample 'cycle_closed'
    }
    Start-Sleep -Seconds 2
    Take-Sample 'after_cycles'
    $samples | Export-Csv -LiteralPath $output -NoTypeInformation
    [pscustomobject]@{
        StartedUtc = (Get-Date).ToUniversalTime().AddMilliseconds(-$run.ElapsedMilliseconds).ToString('o')
        ExeSha256 = (Get-FileHash -LiteralPath $exe).Hash
        WindowsVersion = (Get-CimInstance Win32_OperatingSystem).Version
        WindowsBuild = (Get-CimInstance Win32_OperatingSystem).BuildNumber
        DotNetRelease = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full').Release
        LogicalProcessors = [Environment]::ProcessorCount
        WindowDpi = $(try { [TickumoPerformance]::GetDpiForWindow($clock) } catch { $null })
        Theme = $Theme
        ShowClockSeconds = $showSeconds
        IdleSeconds = $IdleSeconds
        PanelSeconds = $PanelSeconds
        PanelCycles = $PanelCycles
    } | ConvertTo-Json | Set-Content -LiteralPath ($output + '.json') -Encoding UTF8
    $completed = $true
    Write-Output "Samples saved to $output"
} finally {
    if ($null -ne $process) {
        if (-not $process.HasExited) {
            $hwnd = [TickumoPerformance]::FindVisible($process.Id, $true)
            if ($hwnd -ne [IntPtr]::Zero) {
                [void][TickumoPerformance]::PostMessage($hwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
            }
            if (-not $process.WaitForExit(3000)) { $process.Kill(); $process.WaitForExit() }
        }
        $process.Dispose()
    }
    if (-not $completed -and $samples.Count -gt 0) {
        $samples | Export-Csv -LiteralPath ($output + '.partial') -NoTypeInformation
    }
    # Delete known sample files and keep any unexpected diagnostics.
    foreach ($name in @('settings.ini', 'agenda.txt', 'holidays.txt', 'reminder-log.txt')) {
        Remove-Item -LiteralPath (Join-Path $sampleDir $name) -ErrorAction SilentlyContinue
    }
    if (@(Get-ChildItem -LiteralPath $sampleDir -Force).Count -eq 0) {
        Remove-Item -LiteralPath $sampleDir
    }
}
