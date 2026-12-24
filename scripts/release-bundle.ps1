# Package the verified binaries into a release zip with a MCP config sample
# and a SHA256 manifest. Runs inside CI after verify.ps1 has passed.
# ASCII only: Windows PowerShell 5.1 reads BOM-less scripts as ANSI.
param(
    [string]$ArtifactDirectory = '',
    [string]$Tag = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ArtifactDirectory)) {
    $ArtifactDirectory = Join-Path $repoRoot 'artifacts\windows'
}
$ArtifactDirectory = [IO.Path]::GetFullPath($ArtifactDirectory)

$mainExe = Join-Path $ArtifactDirectory 'TaskbarChinaClock.exe'
$bridgeExe = Join-Path $ArtifactDirectory 'ChinaClockMcpBridge.exe'
foreach ($f in @($mainExe, $bridgeExe)) {
    if (-not (Test-Path -LiteralPath $f)) { throw ('Missing binary: ' + $f) }
}

$mainVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($mainExe).ProductVersion
$bridgeVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($bridgeExe).ProductVersion
if (!$mainVersion -or $mainVersion -cne $bridgeVersion -or ($Tag -and $Tag -cne ('v' + $mainVersion))) {
    throw 'Package tag and both product versions must match.'
}

# MCP config sample. Default install: no env override, so bridge and the GUI both
# resolve the shared %APPDATA%\ChinaClock data directory (re-audit R08: a data-dir
# env in the sample split AI and GUI onto two separate agenda sets). Portable users
# add the env block themselves and set the SAME variable for the GUI (see README).
# Must stay valid JSON: hosts parse it as-is.
# The server key is "china-clock" -- same name the in-app "复制接入配置" button and the
# README use. It used to be "tickumo-agenda" here, so a user copying the sample saw a
# different server name than the app produced (review of the v1.4 release).
# The path points at the default deploy dir (%LOCALAPPDATA%\ChinaClock); replace the
# user name, or better: use the app's copy button, which fills the real path.
$bridgeJson = '{' + "`n" +
    '  "mcpServers": {' + "`n" +
    '    "china-clock": {' + "`n" +
    '      "command": "C:/Users/YOU/AppData/Local/ChinaClock/ChinaClockMcpBridge.exe",' + "`n" +
    '      "args": []' + "`n" +
    '    }' + "`n" +
    '  }' + "`n" +
    '}' + "`n"
[IO.File]::WriteAllText((Join-Path $ArtifactDirectory 'mcp-config-sample.json'), $bridgeJson,
    (New-Object System.Text.UTF8Encoding($false)))

# SHA256 manifest driven by the SAME explicit payload list as the zip (re-audit R10:
# hashing Get-ChildItem of the whole artifact dir listed CI logs that are not in the
# zip, and a rerun could hash the previous zip into the new manifest).
# LF line endings on purpose: "sha256sum -c" treats a trailing CR as part of the file
# name and fails with "No such file or directory" on Linux/macOS (the Windows
# WriteAllLines default CRLF broke exactly that -- found in the v1.4 release).
$payloadNames = @('TaskbarChinaClock.exe', 'ChinaClockMcpBridge.exe', 'mcp-config-sample.json')
$hashLines = @()
foreach ($name in $payloadNames) {
    $f = Join-Path $ArtifactDirectory $name
    if (-not (Test-Path -LiteralPath $f)) { throw ('Missing payload file: ' + $f) }
    $hash = (Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash.ToLowerInvariant()
    $hashLines += ($hash + '  ' + $name)
}
[IO.File]::WriteAllText((Join-Path $ArtifactDirectory 'SHA256SUMS.txt'),
    (($hashLines -join "`n") + "`n"),
    (New-Object System.Text.UTF8Encoding($false)))

# Zip bundle named after the tag so a release maps to exactly one commit build
$zipName = if ([string]::IsNullOrWhiteSpace($Tag)) { 'tickumo-windows' } else { 'tickumo-windows-' + $Tag }
$zipPath = Join-Path $ArtifactDirectory ($zipName + '.zip')
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
$bundleNames = $payloadNames + 'SHA256SUMS.txt'
$bundleFiles = @($bundleNames | ForEach-Object { Join-Path $ArtifactDirectory $_ })
Compress-Archive -LiteralPath $bundleFiles -DestinationPath $zipPath

# Check the packaged files as well as the build outputs. The EXEs ship without
# a managed DLL, and the sample/manifest must be in the zip root.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    if (Compare-Object @($bundleNames | Sort-Object) @($zip.Entries.FullName | Sort-Object)) {
        throw 'Bundle entries differ from the distribution manifest.'
    }
    foreach ($entry in $zip.Entries) {
        $stream = $entry.Open()
        try {
            $expected = (Get-FileHash -LiteralPath (Join-Path $ArtifactDirectory $entry.FullName)).Hash
            if ((Get-FileHash -InputStream $stream).Hash -ne $expected) {
                throw ('Bundle entry differs from the build output: ' + $entry.FullName)
            }
        }
        finally { $stream.Dispose() }
    }
}
finally { $zip.Dispose() }

# The zip's own checksum, written as a separate .sha256 file (re-audit: printing it
# to the log only means it never reaches the user; the file ships next to the zip).
# LF line ending, same reason as SHA256SUMS.txt above.
$zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText((Join-Path $ArtifactDirectory ($zipName + '.zip.sha256')),
    ($zipHash + '  ' + $zipName + '.zip' + "`n"),
    (New-Object System.Text.UTF8Encoding($false)))
Write-Host ('release bundle: ' + $zipPath)
Write-Host ('zip sha256: ' + $zipHash)
Write-Host (($hashLines | Out-String).TrimEnd())
