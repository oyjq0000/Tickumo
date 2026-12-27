# Build and verify on Windows with the inbox .NET Framework compiler.
# CalDAV and Feishu tests use loopback HTTP fixtures. UI tests run on a dedicated
# desktop. Verification does not deploy or contact external calendar services.
# ASCII source keeps this compatible with Windows PowerShell 5.1.
param(
    [string]$ArtifactDirectory = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ArtifactDirectory)) {
    $ArtifactDirectory = Join-Path $repoRoot 'artifacts\windows'
}
$ArtifactDirectory = [IO.Path]::GetFullPath($ArtifactDirectory)
New-Item -ItemType Directory -Force -Path $ArtifactDirectory | Out-Null
$utf8 = New-Object System.Text.UTF8Encoding($false)
[Console]::OutputEncoding = $utf8

function Save-Report([string]$Name, [string]$Report) {
    [IO.File]::WriteAllText((Join-Path $ArtifactDirectory $Name), $Report, $utf8)
    Write-Host $Report
}

function Assert-PassingReport([string]$Label, [string]$Report, [int]$MinimumChecks) {
    $summary = [regex]::Match($Report, '(?m)^RESULT: ALL PASS \((\d+) checks\)\s*$')
    if (-not $summary.Success -or $Report -match '(?m)^\[FAIL\]') {
        throw ($Label + ' did not report ALL PASS without failures.')
    }
    $observed = [regex]::Matches($Report, '(?m)^\[PASS\]').Count
    if ([int]$summary.Groups[1].Value -ne $observed) {
        throw ($Label + ' reported an incorrect count. Observed: ' + $observed)
    }
    if ($observed -lt $MinimumChecks) {
        throw ($Label + ' ran fewer checks than expected: ' + $summary.Groups[1].Value)
    }
}

# ICO frame layout: "width x height:payload" per directory entry (0 means 256).
# payload is "png" when the entry's data range is in bounds and PNG-signed, else
# "bad" - directory headers alone must not pass (re-audit: payload validation).
function Get-IcoFrameLayout([byte[]]$Bytes) {
    if ($Bytes.Length -lt 6) { return @('too-short') }
    $count = [BitConverter]::ToUInt16($Bytes, 4)
    if ($count -le 0) { return @('no-frames') }
    $layout = @()
    for ($i = 0; $i -lt $count; $i++) {
        $e = 6 + 16 * $i
        if ($e + 16 -gt $Bytes.Length) { return @('truncated') }
        $w = $Bytes[$e]; if ($w -eq 0) { $w = 256 }
        $h = $Bytes[$e + 1]; if ($h -eq 0) { $h = 256 }
        $dataLen = [BitConverter]::ToUInt32($Bytes, $e + 8)
        $dataOff = [BitConverter]::ToUInt32($Bytes, $e + 12)
        $state = 'bad'
        if ($dataLen -ge 8 -and $dataOff -gt 0 -and ([int64]$dataOff + $dataLen) -le $Bytes.Length) {
            if ([BitConverter]::ToString($Bytes, $dataOff, 8) -eq '89-50-4E-47-0D-0A-1A-0A') {
                $state = 'png'
            }
        }
        $layout += ("$w x ${h}:$state")
    }
    return $layout
}

Start-Transcript -Path (Join-Path $ArtifactDirectory 'verification.log') -Force | Out-Null
Push-Location $repoRoot
try {
    $committedIcon = Join-Path $repoRoot 'windows\TaskbarChinaClock.ico'
    $committedIconBytes = [IO.File]::ReadAllBytes($committedIcon)
    $iconPath = Join-Path $ArtifactDirectory 'TaskbarChinaClock.ico'
    $iconPreviewDirectory = Join-Path $ArtifactDirectory 'icons'
    & (Join-Path $repoRoot 'windows\tools\make-ico.ps1') -OutputPath $iconPath -PreviewDirectory $iconPreviewDirectory
    if (-not (Test-Path -LiteralPath $iconPath)) {
        throw 'Icon generation did not produce TaskbarChinaClock.ico.'
    }
    $regeneratedIconBytes = [IO.File]::ReadAllBytes($iconPath)
    if ($committedIconBytes -ne $null -and (Get-FileHash -InputStream ([IO.MemoryStream]::new($committedIconBytes))).Hash -ne (Get-FileHash -InputStream ([IO.MemoryStream]::new($regeneratedIconBytes))).Hash) {
        # GDI+ bytes can differ by Windows version. Compare the frame layout
        # and require a valid PNG signature for every frame in both files.
        $committedFrames = Get-IcoFrameLayout $committedIconBytes
        $regeneratedFrames = Get-IcoFrameLayout $regeneratedIconBytes
        if (($committedFrames -join ',') -ne ($regeneratedFrames -join ',') -or
            @($committedFrames | Where-Object { $_ -notmatch ':png$' }).Count -gt 0) {
            throw ('The checked-in ICO structure differs from the shared C# renderer. ' +
                'committed=[' + ($committedFrames -join ',') + '] regenerated=[' + ($regeneratedFrames -join ',') + ']. ' +
                'Regenerate with windows\tools\make-ico.ps1, commit, and rerun verification.')
        }
        Write-Host 'ICO bytes differ by renderer environment (expected); frame structure matches.'
    }

    & (Join-Path $PSScriptRoot 'build.ps1') -OutputDirectory $ArtifactDirectory -IconPath $iconPath
    $mainExe = Join-Path $ArtifactDirectory 'TaskbarChinaClock.exe'
    $bridgeExe = Join-Path $ArtifactDirectory 'ChinaClockMcpBridge.exe'

    # The GUI executable returns immediately to a shell unless explicitly waited for.
    # Remove any old report so a crash cannot reuse a previous successful result.
    $mainReportPath = Join-Path $ArtifactDirectory 'selftest-result.txt'
    if (Test-Path -LiteralPath $mainReportPath) { Remove-Item -LiteralPath $mainReportPath -Force }
    $mainTest = Start-Process -FilePath $mainExe -ArgumentList '--selftest' -WindowStyle Hidden -Wait -PassThru
    if (-not (Test-Path -LiteralPath $mainReportPath)) { throw "Main self-test did not write a result (exit $($mainTest.ExitCode))." }
    $mainReport = [IO.File]::ReadAllText($mainReportPath, [Text.Encoding]::UTF8)
    Save-Report 'main-selftest.txt' $mainReport
    if ($mainTest.ExitCode -ne 0) { throw ('Main self-test exited with code ' + $mainTest.ExitCode) }
    Assert-PassingReport 'Main self-test' $mainReport 686

    # Use a separate process so loading the assembly never locks it in the build shell.
    $zoneLines = @(& powershell.exe -NoProfile -File (Join-Path $repoRoot 'windows\tools\tz-logic-test.ps1') -ExePath $mainExe)
    $zoneExit = $LASTEXITCODE
    $zoneReport = $zoneLines -join [Environment]::NewLine
    Save-Report 'timezone-selftest.txt' $zoneReport
    if ($zoneExit -ne 0 -or $zoneReport -notmatch '(?m)^RESULT: ALL PASS\s*$' -or
        $zoneReport -match '(?m)^\[FAIL\]' -or [regex]::Matches($zoneReport, '(?m)^\[PASS\]').Count -lt 15) {
        throw 'Time zone tests failed or did not run.'
    }

    # Exercise actual window visibility and WinForms ticks outside the user's desktop.
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $clockTest = Join-Path $ArtifactDirectory 'ClockResumeTest.exe'
    & $csc -nologo -codepage:65001 -target:exe ('-out:' + $clockTest) -r:System.Drawing.dll -r:System.Windows.Forms.dll (Join-Path $PSScriptRoot 'ClockResumeTest.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Clock resume test compilation failed.' }
    & $clockTest $mainExe
    if ($LASTEXITCODE -ne 0) { throw 'Clock resume test failed.' }

    $davReportPath = Join-Path $ArtifactDirectory 'caldav-selftest-result.txt'
    if (Test-Path -LiteralPath $davReportPath) { Remove-Item -LiteralPath $davReportPath -Force }
    $davTest = Start-Process -FilePath $mainExe -ArgumentList '--caldav-selftest' -WindowStyle Hidden -Wait -PassThru
    if (-not (Test-Path -LiteralPath $davReportPath)) { throw 'CalDAV self-test did not write a result.' }
    $davReport = [IO.File]::ReadAllText($davReportPath, [Text.Encoding]::UTF8)
    Save-Report 'caldav-selftest.txt' $davReport
    if ($davTest.ExitCode -ne 0) { throw ('CalDAV self-test exited with code ' + $davTest.ExitCode) }
    Assert-PassingReport 'CalDAV self-test' $davReport 44

    $feishuReportPath = Join-Path $ArtifactDirectory 'feishu-selftest-result.txt'
    if (Test-Path -LiteralPath $feishuReportPath) { Remove-Item -LiteralPath $feishuReportPath -Force }
    $feishuTest = Start-Process -FilePath $mainExe -ArgumentList '--feishu-selftest' -WindowStyle Hidden -Wait -PassThru
    if (-not (Test-Path -LiteralPath $feishuReportPath)) { throw 'Feishu self-test did not write a result.' }
    $feishuReport = [IO.File]::ReadAllText($feishuReportPath, [Text.Encoding]::UTF8)
    Save-Report 'feishu-selftest.txt' $feishuReport
    if ($feishuTest.ExitCode -ne 0) { throw ('Feishu self-test exited with code ' + $feishuTest.ExitCode) }
    Assert-PassingReport 'Feishu self-test' $feishuReport 16

    $bridgeLines = @(& $bridgeExe --selftest)
    $bridgeExit = $LASTEXITCODE
    $bridgeReport = $bridgeLines -join [Environment]::NewLine
    Save-Report 'bridge-selftest.txt' $bridgeReport
    if ($bridgeExit -ne 0) { throw ('Bridge self-test exited with code ' + $bridgeExit) }
    Assert-PassingReport 'Bridge self-test' $bridgeReport 81

    # The protocol script owns a temporary agenda directory, never the user's data.
    $protocolLines = @(& (Join-Path $repoRoot 'windows\tools\mcp-bridge-test.ps1') -ExePath $bridgeExe)
    $protocolExit = $LASTEXITCODE
    $protocolReport = $protocolLines -join [Environment]::NewLine
    Save-Report 'mcp-protocol-test.txt' $protocolReport
    if ($protocolExit -ne 0) { throw ('MCP protocol test exited with code ' + $protocolExit) }
    Assert-PassingReport 'MCP protocol test' $protocolReport 43

    Write-Host 'Windows build and all six verification suites plus the desktop checks passed.'
}
finally {
    Pop-Location
    Stop-Transcript | Out-Null
}
