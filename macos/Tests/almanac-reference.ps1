# Compile the Windows implementation. Omit file / network integration so this
# test never touches holidays.txt, settings or personal data.
param([Parameter(Mandatory=$true)][string]$OutputFile)
$ErrorActionPreference = 'Stop'
function Get-CalendarSource([string]$Name) {
    [IO.File]::ReadAllText((Join-Path $PSScriptRoot "../../windows/Calendar/$Name.cs"))
}
$calendar = Get-CalendarSource 'CalendarData'
function Remove-Integration([string]$Start, [string]$Stop, [string]$Replacement) {
    $i = $calendar.IndexOf($Start, [StringComparison]::Ordinal)
    $j = $calendar.IndexOf($Stop, $i, [StringComparison]::Ordinal)
    if ($i -lt 0 -or $j -lt $i) { throw "Windows integration block missing $Start" }
    $calendar.Substring(0,$i) + $Replacement + $calendar.Substring($j)
}
$calendar = Remove-Integration 'public static string OverrideFilePath' 'private static string OverrideFor' 'private static void LoadOverrides() { _overridesLoaded = true; } '
$calendar = Remove-Integration 'public static Dictionary<DateTime, string> ParseHolidayCn' 'public static void ReloadOverrides' ''
$src = $calendar + (Get-CalendarSource 'SolarTermDates') + (Get-CalendarSource 'Almanac').Replace('using System;', '')
$src += @'
namespace ChinaClock {
    public static class AlmanacReference {
        public static void Write(string path) {
            using (var writer = new StreamWriter(path, false, new UTF8Encoding(false))) {
                for (var d = new DateTime(1901,2,19); d.Year <= 2100; d = d.AddDays(1)) {
                    var info = CalendarData.Get(d);
                    string day = info.GanZhiDay, month = info.GanZhiMonth;
                    string officer = Almanac.Officer(day,month);
                    bool yellow;
                    string spirit = Almanac.ZhiShen(day,month,out yellow);
                    writer.WriteLine(string.Join("|", new string[] {
                        info.LunarYearText, month, day, Almanac.HourPillar(day,d.DayOfYear % 24),
                        officer, Almanac.Yi(officer), Almanac.Ji(officer), Almanac.ChongSha(day),
                        Almanac.Nayin(day), spirit, yellow ? "黄道" : "黑道", Almanac.XiShen(day),
                        Almanac.CaiShen(day), Almanac.PengZu(day), CalendarData.Xiu(d), CalendarData.XiuRegion(d),
                        CalendarData.SanFu(d) ?? CalendarData.ShuJiu(d), CalendarData.Hou(d), CalendarData.MoonPhase(d),
                        CalendarData.DailyQuote(d), CalendarData.IsoWeek(d).ToString(), CalendarData.MonthYearText(d,false)
                    }));
                }
            }
        }
    }
}
'@
Add-Type -TypeDefinition $src -WarningAction SilentlyContinue
[ChinaClock.AlmanacReference]::Write($OutputFile)
