# Reflection test for F3 main-timezone feature: MainClock resolution + LocalClock.Distinct.
# ASCII only (Windows PowerShell 5.1 reads BOM-less scripts as ANSI).
# NOTE: never touches the real %APPDATA% settings.ini - FilePath is redirected to a temp file.
# Build from the repo root with .\scripts\build.ps1 first.
param([string]$ExePath = (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'TaskbarChinaClock.exe'))
$ErrorActionPreference = 'Stop'

$a = [Reflection.Assembly]::LoadFrom([IO.Path]::GetFullPath($ExePath))

function Get-Static([type]$t, [string]$name) {
    $b = [Reflection.BindingFlags]'Public,Static'
    $p = $t.GetProperty($name, $b)
    if ($p) { return $p.GetValue($null, $null) }
    return $t.GetField($name, $b).GetValue($null)
}
function Set-Static([type]$t, [string]$name, $value) {
    $b = [Reflection.BindingFlags]'Public,Static'
    $p = $t.GetProperty($name, $b)
    if ($p -and $p.CanWrite) { $p.SetValue($null, $value, $null); return }
    $t.GetField($name, $b).SetValue($null, $value)
}

$fail = 0
function Assert-Eq([string]$name, $actual, $expected) {
    if ("$actual" -eq "$expected") { Write-Host "[PASS] $name = $actual" }
    else { Write-Host "[FAIL] $name expected=$expected actual=$actual"; $script:fail++ }
}

$settings  = $a.GetType('ChinaClock.Settings')
$mainClock = $a.GetType('ChinaClock.MainClock')
$localClock = $a.GetType('ChinaClock.LocalClock')
$local = [TimeZoneInfo]::Local
$localId = $local.Id
$nowUtc = [DateTime]::UtcNow
$localOffset = $local.GetUtcOffset($nowUtc)

# MainClock.ResetForTest is internal static: drop the zone cache so each case re-resolves
$resetMethod = $mainClock.GetMethod('ResetForTest', [Reflection.BindingFlags]'Public,NonPublic,Static')
function Reset-MainClock { $script:resetMethod.Invoke($null, $null) }

# redirect ini writes to a temp file (protect the user's real settings)
$tmpIni = Join-Path ([IO.Path]::GetTempPath()) ("ChinaClock-test-" + [Guid]::NewGuid().ToString("N") + "\settings.ini")
Set-Static $settings 'FilePath' $tmpIni

# --- MainClock.Zone resolution ---
Set-Static $settings 'MainTzId' 'China Standard Time'
Assert-Eq 'zone default Beijing' (Get-Static $mainClock 'Zone').Id 'China Standard Time'
Assert-Eq 'now year sane' (Get-Static $mainClock 'Now').Year ([TimeZoneInfo]::ConvertTimeFromUtc($nowUtc, [TimeZoneInfo]::FindSystemTimeZoneById('China Standard Time'))).Year

Set-Static $settings 'MainTzId' $localId
Assert-Eq 'zone explicit local id' (Get-Static $mainClock 'Zone').Id $localId
Assert-Eq 'Distinct main=local false' (Get-Static $localClock 'Distinct') 'False'

Set-Static $settings 'MainTzId' 'Local'
Assert-Eq 'zone Local marker' (Get-Static $mainClock 'Zone').Id $localId
Assert-Eq 'Distinct Local false' (Get-Static $localClock 'Distinct') 'False'

# Choose a matching offset for this machine and season.
$peer = [TimeZoneInfo]::GetSystemTimeZones() | Where-Object {
    $_.Id -ne $localId -and $_.GetUtcOffset($nowUtc) -eq $localOffset
} | Select-Object -First 1
if ($peer) {
    Set-Static $settings 'MainTzId' $peer.Id
    Assert-Eq 'matching-offset zone id kept' (Get-Static $mainClock 'Zone').Id $peer.Id
    Assert-Eq 'Distinct same-offset-diff-id false' (Get-Static $localClock 'Distinct') 'False'
} else {
    Write-Host '[SKIP] No other installed zone matches the current local offset'
}

Set-Static $settings 'MainTzId' 'Tokyo Standard Time'
Assert-Eq 'zone Tokyo' (Get-Static $mainClock 'Zone').Id 'Tokyo Standard Time'
Assert-Eq 'Distinct Tokyo matches offset difference' (Get-Static $localClock 'Distinct') ($localOffset -ne [TimeSpan]::FromHours(9))

Set-Static $settings 'MainTzId' 'Bogus/Zone'
Assert-Eq 'zone invalid falls back Beijing' (Get-Static $mainClock 'Zone').Id 'China Standard Time'
Assert-Eq 'Distinct fallback matches offset difference' (Get-Static $localClock 'Distinct') ($localOffset -ne [TimeSpan]::FromHours(8))

# --- Follow-system option (MainTzFollowSystem) ---
Reset-MainClock
Set-Static $settings 'MainTzFollowSystem' $true
Set-Static $settings 'MainTzId' 'Tokyo Standard Time'   # fixed id must be ignored while following
Assert-Eq 'zone follow-system true = local' (Get-Static $mainClock 'Zone').Id $localId

Reset-MainClock
Set-Static $settings 'MainTzFollowSystem' $false
Set-Static $settings 'MainTzId' 'Tokyo Standard Time'
Assert-Eq 'zone follow-system false = tokyo' (Get-Static $mainClock 'Zone').Id 'Tokyo Standard Time'

# legacy MainTzId=Local alias still follows the system zone
Reset-MainClock
Set-Static $settings 'MainTzId' 'Local'
Assert-Eq 'zone legacy Local alias' (Get-Static $mainClock 'Zone').Id $localId

# --- Settings ini round-trip (temp file) ---
Set-Static $settings 'MainTzId' 'Tokyo Standard Time'
Set-Static $settings 'MainTzFollowSystem' $true
$settings.GetMethod('Save', [Reflection.BindingFlags]'Public,Static').Invoke($null, $null)
Set-Static $settings 'MainTzId' 'China Standard Time'
Set-Static $settings 'MainTzFollowSystem' $false
$settings.GetMethod('Load', [Reflection.BindingFlags]'Public,Static').Invoke($null, $null)
Assert-Eq 'ini round-trip MainTzId' (Get-Static $settings 'MainTzId') 'Tokyo Standard Time'
Assert-Eq 'ini round-trip MainTzFollowSystem' (Get-Static $settings 'MainTzFollowSystem') 'True'

# restore defaults in the temp file, then clean up
Set-Static $settings 'MainTzId' 'China Standard Time'
Set-Static $settings 'MainTzFollowSystem' $false
$settings.GetMethod('Save', [Reflection.BindingFlags]'Public,Static').Invoke($null, $null)
Remove-Item (Split-Path $tmpIni) -Recurse -Force

if ($fail -eq 0) { Write-Host 'RESULT: ALL PASS' } else { Write-Host "RESULT: $fail FAILED"; exit 1 }
