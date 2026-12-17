# Compile both standalone executables with the Windows .NET Framework compiler.
param(
    [string]$OutputDirectory = '',
    [string]$IconPath = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $OutputDirectory) { $OutputDirectory = $repoRoot }
if (-not $IconPath) { $IconPath = Join-Path $repoRoot 'TaskbarChinaClock.ico' }
$output = [IO.Path]::GetFullPath($OutputDirectory)
$icon = [IO.Path]::GetFullPath($IconPath)
New-Item -ItemType Directory -Force -Path $output | Out-Null

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    throw ('The .NET Framework compiler was not found: ' + $csc)
}

$gac = Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL'
$references = @('System.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Xml.Linq.dll')
foreach ($assembly in @('UIAutomationClient', 'UIAutomationTypes', 'WindowsBase')) {
    $references += Join-Path $gac "$assembly\v4.0_4.0.0.0__31bf3856ad364e35\$assembly.dll"
}

$mainSources = @()
foreach ($directory in @('Core', 'Calendar', 'Agenda', 'Sync', 'Quota', 'UI', 'Taskbar', 'Interop', 'Tests', 'Shared')) {
    $mainSources += @(Get-ChildItem -LiteralPath (Join-Path $repoRoot $directory) -Filter '*.cs' -Recurse -File |
        Sort-Object FullName | ForEach-Object { $_.FullName })
}
$sharedSources = @(Get-ChildItem -LiteralPath (Join-Path $repoRoot 'Shared') -Filter '*.cs' -File |
    Sort-Object FullName | ForEach-Object { $_.FullName })

$mainExe = Join-Path $output 'TaskbarChinaClock.exe'
$mainArgs = @('-nologo', '-codepage:65001', '-target:winexe', ('-win32icon:' + $icon), ('-out:' + $mainExe))
foreach ($reference in $references) { $mainArgs += '-r:' + $reference }
$companionTiming = Get-Content -LiteralPath (Join-Path $repoRoot 'Resources\Companion\animations.json') -Raw | ConvertFrom-Json
$companionActions = @($companionTiming.animations.PSObject.Properties | ForEach-Object { $_.Name })
foreach ($action in $companionActions) {
    $frames = Join-Path $repoRoot "Resources\Companion\$action.png"
    if (Test-Path -LiteralPath $frames) {
        $mainArgs += "-resource:$frames,ChinaClock.Companion.$action.png"
    } elseif ($action -eq 'idle') {
        throw ('Missing required companion animation: ' + $frames)
    }
}
foreach ($resource in @('animations.json', 'REPLACE_GUIDE.txt')) {
    $path = Join-Path $repoRoot "Resources\Companion\$resource"
    if (-not (Test-Path -LiteralPath $path)) { throw ('Missing companion resource: ' + $path) }
    $mainArgs += "-resource:$path,ChinaClock.Companion.$resource"
}
$quotaPluginRoot = Join-Path $repoRoot 'Resources\QuotaPlugins'
foreach ($directory in @(Get-ChildItem -LiteralPath $quotaPluginRoot -Directory | Sort-Object Name)) {
    if ($directory.Name -notmatch '^[a-z0-9-]{1,64}$') { throw ('Invalid quota plugin directory: ' + $directory.Name) }
    $manifest = Join-Path $directory.FullName 'plugin.json'
    if (-not (Test-Path -LiteralPath $manifest)) { throw ('Missing quota plugin manifest: ' + $manifest) }
    $mainArgs += "-resource:$manifest,ChinaClock.QuotaPlugins.$($directory.Name).plugin.json"
}
& $csc @mainArgs @mainSources
if ($LASTEXITCODE -ne 0) { throw ('Main application compilation failed: ' + $LASTEXITCODE) }

$bridgeExe = Join-Path $output 'ChinaClockMcpBridge.exe'
& $csc -nologo -codepage:65001 -target:exe ('-out:' + $bridgeExe) -r:System.dll (Join-Path $repoRoot 'ChinaClockMcpBridge.cs') @sharedSources
if ($LASTEXITCODE -ne 0) { throw ('MCP bridge compilation failed: ' + $LASTEXITCODE) }
