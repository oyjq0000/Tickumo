# Export the same ChineseLunisolarCalendar month boundaries used by CalendarData.cs.
# Run with Windows PowerShell or pwsh. Output is independent of locale and TZ.
$ErrorActionPreference = 'Stop'
$calendar = [Globalization.ChineseLunisolarCalendar]::new()
$invariant = [Globalization.CultureInfo]::InvariantCulture
$rows = foreach ($year in 1901..2100) {
    $first = $calendar.ToDateTime($year, 1, 1, 0, 0, 0, 0)
    $leap = [Math]::Max(0, $calendar.GetLeapMonth($year) - 1)
    $months = foreach ($month in 1..($calendar.GetMonthsInYear($year))) {
        $calendar.GetDaysInMonth($year, $month)
    }
    $first.ToString('yyyy-MM-dd', $invariant) + ',' + $leap + ',' + ($months -join ',')
}
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'lunar.csv'), ($rows -join "`n") + "`n", [Text.Encoding]::ASCII)
