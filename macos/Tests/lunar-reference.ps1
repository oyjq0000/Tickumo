# Generate independent, daily .NET results in the same order as CalendarTests.
param([Parameter(Mandatory=$true)][string]$OutputFile)
$ErrorActionPreference = 'Stop'
$lunar = [Globalization.ChineseLunisolarCalendar]::new()
$writer = [IO.StreamWriter]::new($OutputFile, $false, [Text.Encoding]::ASCII)
try {
    for ($date = $lunar.MinSupportedDateTime; $date.Year -le 2100; $date = $date.AddDays(1)) {
        $year = $lunar.GetYear($date)
        $month = $lunar.GetMonth($date)
        $leap = $lunar.GetLeapMonth($year)
        $isLeap = [int]($leap -eq $month)
        if ($leap -gt 0 -and $month -ge $leap) { $month-- }
        $day = $lunar.GetDayOfMonth($date)
        $writer.WriteLine("$year,$month,$isLeap,$day")
    }
} finally {
    $writer.Dispose()
}
