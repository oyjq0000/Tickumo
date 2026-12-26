# Use the actual Windows frame writer without loading WinForms, credentials or user data.
param([Parameter(Mandatory=$true)][string]$OutputFile)
$ErrorActionPreference = 'Stop'
$src = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../../windows/Core/ConfigBundle.cs'))
function Get-CodeRange([string]$Start, [string]$Stop) {
    $i = $src.IndexOf($Start, [StringComparison]::Ordinal)
    $j = $src.IndexOf($Stop, $i, [StringComparison]::Ordinal)
    if ($i -lt 0 -or $j -lt $i) { throw 'ConfigBundle writer not found' }
    return $src.Substring($i, $j - $i)
}
$code = Get-CodeRange 'using System;' 'private static string[] DataPaths()'
$code += Get-CodeRange 'internal static string FormatBundle(' 'internal static Dictionary<string, string> Parse('
$code += Get-CodeRange 'private static string Digest(' '// Legacy text backups'
$code += @'
    }
    internal static class LocalDataFile {
        public static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    }
    public static class ExportExample {
        public static void Save(string path) {
            string bundle = ConfigBundle.FormatBundle(new Dictionary<string,string> {
                {"settings","MainTzId=Tokyo Standard Time\r\nThemeMode=2\r\nAutoFetchHolidays=False\r\nRemindAdvanceMinutes=3\r\nWidgetTarget=next\r\nWidgetPeekKey=P\r\nWidgetQuickKey=Q\r\nWidgetTodayStyle=True,True,False,True,90,130,110,24\r\nQuotaNormalColor=#123456\r\n"},
                {"holidays","班 2027-01-16\r\n休 2027-02-01 2027-02-03\r\n"},
                {"agenda","2027-01-15|09:00 出发 🍊\r\n# [agenda]\r\n农历 01-01|春节\r\n"}
            });
            File.WriteAllText(path,bundle,LocalDataFile.Utf8);
        }
    }
}
'@
Add-Type -TypeDefinition $code -WarningAction SilentlyContinue
[ChinaClock.ExportExample]::Save($OutputFile)
