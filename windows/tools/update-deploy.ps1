# Update the deployed copy in %LocalAppData%\ChinaClock and restart the clock process.
# (ASCII only: Windows PowerShell 5.1 reads BOM-less scripts as ANSI.)
# Re-audit R09: a busy bridge EXE (AI host holding it open) must not abort the update
# and leave the clock dead. Bridge copy is best-effort with a loud warning; the GUI
# restart runs in a finally block so every failure path still restores a running clock.
param([switch]$ShowPanel)
$ErrorActionPreference = 'Stop'

$repoExe     = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'TaskbarChinaClock.exe'
$repoBridge  = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'ChinaClockMcpBridge.exe'
$deployExe   = Join-Path $env:LOCALAPPDATA 'ChinaClock\TaskbarChinaClock.exe'
$deployBridge = Join-Path $env:LOCALAPPDATA 'ChinaClock\ChinaClockMcpBridge.exe'

# 0) Sanity check: repo exe must contain the new-layout marker (UTF-16LE of U+8FD1 U+671F U+65E5 U+7A0B)
$needle = [byte[]](0xD1,0x8F, 0x1F,0x67, 0xE5,0x65, 0x0B,0x7A)
$raw = [IO.File]::ReadAllBytes($repoExe)
$found = $false
for ($i = 0; $i -le $raw.Length - $needle.Length; $i++) {
    if ($raw[$i] -ne $needle[0]) { continue }
    $ok = $true
    for ($j = 1; $j -lt $needle.Length; $j++) {
        if ($raw[$i + $j] -ne $needle[$j]) { $ok = $false; break }
    }
    if ($ok) { $found = $true; break }
}
Write-Host ("repo exe contains new-layout marker: " + $found)
if (-not $found) { throw 'repo exe does not look like the new version, aborting.' }

try {
    # 1) Stop the old process -- by deployed exe path, not by process name (re-audit S07:
    #    name matching also killed portable instances running other data dirs, and they
    #    were never restarted)
    $target = [IO.Path]::GetFullPath($deployExe)
    foreach ($proc in @(Get-Process TaskbarChinaClock -ErrorAction SilentlyContinue)) {
        $procPath = $null
        try { $procPath = $proc.Path } catch { }
        if ($procPath -and ([IO.Path]::GetFullPath($procPath) -ieq $target)) {
            Write-Host ("stopping deployed instance PID " + $proc.Id)
            Stop-Process -Id $proc.Id -Force
            Wait-Process -Id $proc.Id -ErrorAction SilentlyContinue
        } else {
            Write-Host ("keeping other instance PID " + $proc.Id + " (" + $procPath + ")")
        }
    }
    Start-Sleep -Milliseconds 500

    # 2) Overwrite the deployed copy (bridge included: MCP config points at the deploy
    #    dir, so a main-only deploy silently strands the AI bridge)
    Copy-Item $repoExe $deployExe -Force
    $done = Get-Item $deployExe
    Write-Host ("deployed: " + $done.FullName + "  size=" + $done.Length + "  mtime=" + $done.LastWriteTime)
    if (Test-Path $repoBridge) {
        try {
            Copy-Item $repoBridge $deployBridge -Force
            Write-Host ("deployed bridge: " + $deployBridge)
        } catch {
            # Busy bridge (AI host still running it): do NOT abort - restart the clock
            # and tell the user how to finish the bridge update.
            Write-Warning ('bridge not updated (file in use by an AI host): ' + $_.Exception.Message)
            Write-Warning 'close the AI host (or the running ChinaClockMcpBridge.exe) and rerun this script to update the bridge.'
        }
    }
}
finally {
    # 3) Restart the clock on EVERY path (success, bridge busy, or any mid-script error)
    #    -- via WMI so the child is spawned by WmiPrvSE.exe (a system service) instead
    #    of inheriting this script's process tree. Start-Process children stay in the
    #    caller's job object: when the caller is an agent/IDE sandbox session, the
    #    freshly started clock gets killed along with that session (observed
    #    2026-11-19: clock+calendar vanished hours after deploy, no crash events).
    #    WMI-created processes survive the caller.
    $commandLine = '"' + $deployExe + '"'
    if ($ShowPanel) { $commandLine += ' --show-panel' }
    $r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $commandLine }
    # Win32_Process.Create returns ReturnValue (0 means success) and ProcessId.
    if ($r.ReturnValue -ne 0) { throw ('WMI create failed: ReturnValue=' + $r.ReturnValue) }
    Write-Host ("started via WMI: PID " + $r.ProcessId)
    Start-Sleep -Seconds 2
    $np = Get-Process TaskbarChinaClock -ErrorAction SilentlyContinue
    if ($np) {
        Write-Host ("running: PID " + $np.Id + "  start=" + $np.StartTime)
        Write-Host ("path: " + $np.Path)
    } else {
        throw 'new process did not start'
    }
}
