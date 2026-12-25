# Compile the actual Windows parser in the same assembly as the test harness.
param([Parameter(Mandatory=$true)][string]$InputFile)
$ErrorActionPreference = 'Stop'
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../../windows/Shared/AgendaLine.cs'))
$source += @'

namespace ChinaClock {
    public static class AgendaRoundTrip {
        public static void Check(string path) {
            string[] lines = System.IO.File.ReadAllLines(path);
            if (lines.Length == 0) throw new Exception("Missing Mac agenda samples");
            foreach (string line in lines) {
                var parsed = AgendaLine.Parse<AgendaLine>(line, true);
                if (parsed == null || parsed.Build() != line) throw new Exception("Incompatible line: " + line);
            }
            Console.WriteLine("Windows AgendaLine round trip passed for " + lines.Length + " entries");
        }
    }
}
'@
Add-Type -TypeDefinition $source -WarningAction SilentlyContinue
[ChinaClock.AgendaRoundTrip]::Check($InputFile)
