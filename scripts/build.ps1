# Compile the standalone executables and embed the native wide clock helper.
param(
    [string]$OutputDirectory = '',
    [string]$IconPath = '',
    [string]$ReleaseTag = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repoRoot = Split-Path -Parent $PSScriptRoot
$windowsRoot = Join-Path $repoRoot 'windows'
if (-not $OutputDirectory) { $OutputDirectory = $repoRoot }
if (-not $IconPath) { $IconPath = Join-Path $windowsRoot 'TaskbarChinaClock.ico' }
$output = [IO.Path]::GetFullPath($OutputDirectory)
$icon = [IO.Path]::GetFullPath($IconPath)
New-Item -ItemType Directory -Force -Path $output | Out-Null

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    throw ('The .NET Framework compiler was not found: ' + $csc)
}

# Local and branch builds carry a preview suffix. Only a matching release tag
# produces stable binaries, and both applications compile the same attributes.
$number = [IO.File]::ReadAllText((Join-Path $repoRoot 'VERSION')).Trim()
if ($number -cnotmatch '^(0|[1-9][0-9]{0,3})\.(0|[1-9][0-9]{0,3})(\.[1-9][0-9]{0,3})?$') { throw 'Invalid VERSION.' }
if ($env:GITHUB_REF_TYPE -eq 'tag' -and $env:GITHUB_REF_NAME -clike 'v*') {
    if ($ReleaseTag -and $ReleaseTag -cne $env:GITHUB_REF_NAME) { throw 'Conflicting release tags.' }
    $ReleaseTag = $env:GITHUB_REF_NAME
}
if ($ReleaseTag -and $ReleaseTag -cne ('v' + $number)) { throw 'Release tag does not match VERSION.' }
$fileVersion = if ($number.Split('.').Length -eq 2) { "$number.0.0" } else { "$number.0" }
$label = if ($ReleaseTag) { $number } else { "$number-preview" }
$commit = 'local'
if ((Test-Path -LiteralPath (Join-Path $repoRoot '.git')) -and (Get-Command git -ErrorAction SilentlyContinue)) {
    $sha = git -C $repoRoot rev-parse --short=10 HEAD
    if ($sha -cmatch '^[0-9a-f]{10,40}$') { $commit = $sha }
}
$versionSource = Join-Path $output 'BuildVersion.g.cs'
[IO.File]::WriteAllText($versionSource, @"
using System.Reflection;
[assembly: AssemblyVersion("$fileVersion")]
[assembly: AssemblyFileVersion("$fileVersion")]
[assembly: AssemblyInformationalVersion("$label")]
internal static class BuildVersion {
    public const string Label = "$label";
    public const string Number = "$number";
    public const string Commit = "$commit";
}
"@)

$gac = Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL'
$references = @('System.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Xml.Linq.dll', 'System.IO.Compression.dll')
foreach ($assembly in @('UIAutomationClient', 'UIAutomationTypes', 'WindowsBase')) {
    $references += Join-Path $gac "$assembly\v4.0_4.0.0.0__31bf3856ad364e35\$assembly.dll"
}

$mainSources = @($versionSource)
foreach ($directory in @('Core', 'Calendar', 'Agenda', 'Sync', 'Quota', 'UI', 'Taskbar', 'Interop', 'Tests', 'Shared')) {
    $mainSources += @(Get-ChildItem -LiteralPath (Join-Path $windowsRoot $directory) -Filter '*.cs' -Recurse -File |
        Sort-Object FullName | ForEach-Object { $_.FullName })
}
$sharedSources = @($versionSource, (Join-Path $windowsRoot 'Core\LocalDataFile.cs')) + @(Get-ChildItem -LiteralPath (Join-Path $windowsRoot 'Shared') -Filter '*.cs' -File |
    Sort-Object FullName | ForEach-Object { $_.FullName })

$mainExe = Join-Path $output 'TaskbarChinaClock.exe'
$mainArgs = @('-nologo', '-codepage:65001', '-target:winexe', ('-win32icon:' + $icon), ('-out:' + $mainExe))
foreach ($reference in $references) { $mainArgs += '-r:' + $reference }
$companionTiming = Get-Content -LiteralPath (Join-Path $repoRoot 'common\companion\animations.json') -Raw | ConvertFrom-Json
$companionActions = @($companionTiming.animations.PSObject.Properties | ForEach-Object { $_.Name })
foreach ($action in $companionActions) {
    $frames = Join-Path $repoRoot "common\companion\$action.png"
    if (Test-Path -LiteralPath $frames) {
        $mainArgs += "-resource:$frames,ChinaClock.Companion.$action.png"
    } elseif ($action -eq 'idle') {
        throw ('Missing required companion animation: ' + $frames)
    }
}
foreach ($resource in @('animations.json', 'REPLACE_GUIDE.txt')) {
    $path = Join-Path $repoRoot "common\companion\$resource"
    if (-not (Test-Path -LiteralPath $path)) { throw ('Missing companion resource: ' + $path) }
    $mainArgs += "-resource:$path,ChinaClock.Companion.$resource"
}
$quotaPluginRoot = Join-Path $repoRoot 'common\quota-plugins'
foreach ($directory in @(Get-ChildItem -LiteralPath $quotaPluginRoot -Directory | Sort-Object Name)) {
    if ($directory.Name -notmatch '^[a-z0-9-]{1,64}$') { throw ('Invalid quota plugin directory: ' + $directory.Name) }
    $manifest = Join-Path $directory.FullName 'plugin.json'
    if (-not (Test-Path -LiteralPath $manifest)) { throw ('Missing quota plugin manifest: ' + $manifest) }
    $mainArgs += "-resource:$manifest,ChinaClock.QuotaPlugins.$($directory.Name).plugin.json"
}
$native = Join-Path $output ('clock-native-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $native | Out-Null
try {
    & (Join-Path $PSScriptRoot 'build-clock-restore.cmd') $native
    if ($LASTEXITCODE -ne 0) { throw 'Clock recovery helper compilation failed.' }
    $mainArgs += "-resource:$native\TickumoClockRestore.exe,ChinaClock.TickumoClockRestore.exe"
    & $csc @mainArgs @mainSources
    if ($LASTEXITCODE -ne 0) { throw ('Main application compilation failed: ' + $LASTEXITCODE) }
} finally {
    foreach ($file in @('TickumoClockRestore.exe', 'TickumoClockRestore.obj')) {
        $path = Join-Path $native $file
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
    [IO.Directory]::Delete($native)
}

$bridgeExe = Join-Path $output 'ChinaClockMcpBridge.exe'
& $csc -nologo -codepage:65001 -target:exe ('-out:' + $bridgeExe) -r:System.dll (Join-Path $windowsRoot 'ChinaClockMcpBridge.cs') @sharedSources
if ($LASTEXITCODE -ne 0) { throw ('MCP bridge compilation failed: ' + $LASTEXITCODE) }
