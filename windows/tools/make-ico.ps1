# Generate the EXE icon with the same C# renderer used by the tray and windows.
# Run with Windows PowerShell 5.1; no third-party packages or full app build needed.
param(
    [string]$OutputPath = (Join-Path $PSScriptRoot '..\TaskbarChinaClock.ico'),
    [string]$PreviewDirectory = ''
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

# Compile the shared renderer without building the rest of the application.
$sourcePath = Join-Path $PSScriptRoot '..\UI\AppIcon.cs'
$source = [IO.File]::ReadAllText($sourcePath, [Text.Encoding]::UTF8)
$match = [regex]::Match($source, '(?ms)^    internal static class AppIcon\r?\n    \{.*?^    \}')
if (-not $match.Success) { throw 'Cannot find the AppIcon class in windows\UI\AppIcon.cs.' }
$hasher = [Security.Cryptography.SHA256]::Create()
try { $hash = [BitConverter]::ToString($hasher.ComputeHash([Text.Encoding]::UTF8.GetBytes($match.Value))).Replace('-', '') }
finally { $hasher.Dispose() }
$typeName = 'TickumoIconExport_' + $hash.Substring(0, 16)
$iconType = $typeName -as [type]
if (-not $iconType) {
    $iconClass = $match.Value.Replace('internal static class AppIcon', ('public static class ' + $typeName))
    $usings = "using System; using System.Collections.Generic; using System.IO; using System.Drawing; using System.Drawing.Drawing2D;`n"
    Add-Type -TypeDefinition ($usings + $iconClass) -ReferencedAssemblies System.Drawing,System
    $iconType = $typeName -as [type]
}

$sizes = [int[]]@(16, 20, 24, 32, 48, 64, 128, 256)
$bytes = $iconType::BuildIcoBytes($sizes)
$fullOutput = [IO.Path]::GetFullPath($OutputPath)
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($fullOutput)) | Out-Null
[IO.File]::WriteAllBytes($fullOutput, $bytes)

if ($PreviewDirectory) {
    $preview = [IO.Path]::GetFullPath($PreviewDirectory)
    [IO.Directory]::CreateDirectory($preview) | Out-Null
    foreach ($size in $sizes) {
        $bitmap = New-Object System.Drawing.Bitmap($size, $size)
        try {
            $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
            try { $iconType::DrawMark($graphics, $size) }
            finally { $graphics.Dispose() }
            $bitmap.Save((Join-Path $preview ("icon-" + $size + '.png')), [System.Drawing.Imaging.ImageFormat]::Png)
        }
        finally { $bitmap.Dispose() }
    }
}
Write-Host ("Saved " + $fullOutput + ' (' + $bytes.Length + ' bytes; 8 sizes from 16 to 256px).')
