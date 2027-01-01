# Build the capture helper only. The app must already be built (scripts/build.ps1).
param(
    [string]$Executable = (Join-Path $PSScriptRoot '..\TaskbarChinaClock.exe'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\docs')
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $Executable).Path
$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$work = Join-Path ([IO.Path]::GetTempPath()) ('tickumo-site-' + [Guid]::NewGuid().ToString('N'))
$shots = Join-Path $work 'shots'
$helper = Join-Path $work 'SiteShots.exe'
[void][IO.Directory]::CreateDirectory($shots)
try {
    & $csc -nologo -codepage:65001 -r:System.Drawing.dll -r:System.Windows.Forms.dll "-out:$helper" (Join-Path $PSScriptRoot 'SiteShots.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Cannot compile SiteShots.' }
    & $helper $app $shots (Join-Path $work 'data')
    if ($LASTEXITCODE -ne 0) { throw 'Screenshot generation failed. No images copied.' }
    [void][IO.Directory]::CreateDirectory($OutputDirectory)
    Get-ChildItem -LiteralPath $shots -File -Filter '*.png' | Copy-Item -Destination $OutputDirectory
} finally {
    # The helper and the isolated demo profile only exist in this unique directory.
    if ((Split-Path -Leaf $work) -cmatch '^tickumo-site-[0-9a-f]{32}$' -and
        (Split-Path -Parent $work) -eq [IO.Path]::GetTempPath().TrimEnd('\')) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
