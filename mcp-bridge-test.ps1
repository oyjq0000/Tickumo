# MCP bridge 协议回环测试：真实以 stdio 子进程拉起 ChinaClockMcpBridge.exe，
# 逐条发 JSON-RPC（行分帧 UTF-8），校验 initialize/tools/list/tools/call/错误处理/EOF。
# 用法：powershell -File mcp-bridge-test.ps1（需先编译出 ChinaClockMcpBridge.exe）
param([string]$ExePath = (Join-Path $PSScriptRoot 'ChinaClockMcpBridge.exe'))
$ErrorActionPreference = 'Stop'
$exe = [IO.Path]::GetFullPath($ExePath)
if (-not (Test-Path $exe)) { throw 'ChinaClockMcpBridge.exe 不存在，请先编译' }

# ---- 临时数据目录（env 覆盖，不碰真实 %APPDATA%）----
$tmp = Join-Path $env:TEMP ('chinaclock-mcp-e2e-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
$cdDate = (Get-Date).Date.AddDays(300).ToString('yyyy-MM-dd')
[IO.File]::WriteAllLines((Join-Path $tmp 'agenda.txt'), @(
  '# 日程备忘（e2e 测试）',
  '2026-12-01|15:00 发布评审',
  ('countdown ' + $cdDate + '|高考'),
  'lunar 08-15|妈妈生日'))
# ---- 拉起 bridge（stdin/stdout 重定向，显式 UTF-8）----
$si = New-Object System.Diagnostics.ProcessStartInfo
$si.FileName = $exe
$si.UseShellExecute = $false
$si.EnvironmentVariables['CHINA_CLOCK_DATA_DIR'] = $tmp
$si.RedirectStandardInput = $true
$si.RedirectStandardOutput = $true
$si.RedirectStandardError = $true
$si.StandardOutputEncoding = [Text.Encoding]::UTF8
$p = [System.Diagnostics.Process]::Start($si)

# 异步收 stdout（同步 ReadLine 在"通知不回包"场景无法带超时）
$script:lines = New-Object System.Collections.Queue
$onOut = {
  if ($EventArgs.Data -ne $null) { $global:lines.Enqueue($EventArgs.Data) }
}
$global:lines = $script:lines
Register-ObjectEvent -InputObject $p -EventName OutputDataReceived -Action $onOut | Out-Null
$p.BeginOutputReadLine()

function Send-Raw([string]$s) {
  $b = [Text.Encoding]::UTF8.GetBytes($s + "`n")
  $p.StandardInput.BaseStream.Write($b, 0, $b.Length)
  $p.StandardInput.BaseStream.Flush()
}

function Wait-Line([int]$ms = 8000) {
  $deadline = [DateTime]::UtcNow.AddMilliseconds($ms)
  while ([DateTime]::UtcNow -lt $deadline) {
    if ($script:lines.Count -gt 0) { return [string]$script:lines.Dequeue() }
    Start-Sleep -Milliseconds 40
  }
  throw '等待 bridge 响应超时'
}

$script:pass = 0; $script:fail = 0
function Check([string]$name, [bool]$ok, [string]$detail) {
  if ($ok) { $script:pass++ ; Write-Output ('[PASS] ' + $name) }
  else { $script:fail++; Write-Output ('[FAIL] ' + $name + '  → ' + $detail) }
}

# ---- 1. initialize：id 回显 + 协议版本 + serverInfo ----
Send-Raw '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"e2e-test","version":"0"}}}'
$r = Wait-Line
Check 'initialize id 回显=1' ($r -match '"id":1,') $r
Check 'initialize 协议版本按客户端回显' ($r -match '"protocolVersion":"2025-03-26"') $r
Check 'initialize serverInfo 名字' ($r.Contains('china-clock-agenda')) $r

# ---- 2. 通知不回包（initialized 后紧跟 ping，第一条响应必须是 ping 的）----
Send-Raw '{"jsonrpc":"2.0","method":"notifications/initialized"}'
Send-Raw '{"jsonrpc":"2.0","id":2,"method":"ping"}'
$r = Wait-Line
Check '通知无 id 不回包' ($r -match '"id":2') $r

# ---- 3. tools/list：3 个读侧工具 ----
Send-Raw '{"jsonrpc":"2.0","id":3,"method":"tools/list"}'
$r = Wait-Line
Check 'tools/list 含 agenda_list' ($r.Contains('agenda_list')) $r
Check 'tools/list 含 agenda_search/next' ($r.Contains('agenda_search') -and $r.Contains('agenda_next')) $r
Check 'tools/list schema 枚举 kind' ($r.Contains('"kind"') -and $r.Contains('countdown')) $r

# ---- 4. tools/call：list / countdown / search / next ----
Send-Raw '{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"agenda_list","arguments":{"from":"2026-11-29","to":"2026-12-05"}}}'
$r = Wait-Line
Check 'agenda_list 命中一次性+时间' ($r.Contains('发布评审') -and $r.Contains('15:00')) $r
Check 'agenda_list 带 ref 原始行' ($r.Contains('ref=2026-12-01|15:00 发布评审')) $r
Check 'agenda_list isError=false' ($r.Contains('"isError":false')) $r

Send-Raw ('{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"agenda_list","arguments":{"kind":"countdown"}}}')
$r = Wait-Line
Check ('agenda_list kind=countdown 含剩余天数(' + $cdDate + ')') ($r.Contains($cdDate) -and $r.Contains('剩余')) $r

Send-Raw '{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"agenda_search","arguments":{"query":"高考"}}}'
$r = Wait-Line
Check 'agenda_search 命中倒数日' ($r.Contains($cdDate) -and $r.Contains('ref=countdown ' + $cdDate + '|高考')) $r

Send-Raw '{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"agenda_next","arguments":{}}}'
$r = Wait-Line
Check 'agenda_next 返回最近日程' ($r.Contains('下一条日程') -and ($r.Contains('发布评审') -or $r.Contains('妈妈生日'))) $r

# ---- 5. 错误路径：坏 kind / 未知方法 / 坏 JSON 后服务继续 ----
Send-Raw '{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"agenda_list","arguments":{"kind":"xxx"}}}'
$r = Wait-Line
Check '坏 kind → isError=true 提示' ($r.Contains('"isError":true') -and $r.Contains('kind 只支持')) $r

Send-Raw '{"jsonrpc":"2.0","id":9,"method":"resources/list"}'
$r = Wait-Line
Check '未知方法 → -32601' ($r.Contains('-32601')) $r

Send-Raw '{坏掉的json'
Send-Raw '{"jsonrpc":"2.0","id":10,"method":"ping"}'
$r = Wait-Line
Check '坏 JSON → -32700' ($r.Contains('-32700')) $r
$r = Wait-Line
Check '坏 JSON 后服务继续(id=10 ping)' ($r -match '"id":10') $r

# ---- 写侧（M2）stdio 全链路：add → 落盘 → 去重 → dry_run → update → delete ----
$tomorrow = (Get-Date).Date.AddDays(1).ToString('yyyy-MM-dd')
Send-Raw ('{"jsonrpc":"2.0","id":20,"method":"tools/call","params":{"name":"agenda_add","arguments":{"date":"' + $tomorrow + '","text":"AI写入的评审","time":"15:00"}}}')
$r = Wait-Line
Check ("agenda_add stdio 写入(" + $tomorrow + ")") ($r.Contains('"isError":false') -and $r.Contains('ref=' + $tomorrow + '|15:00 AI写入的评审')) $r
$onDisk = [IO.File]::ReadAllLines((Join-Path $tmp 'agenda.txt'))
Check 'agenda_add 落盘 canonical 行' ($onDisk -contains ($tomorrow + '|15:00 AI写入的评审')) ($onDisk -join ';')

Send-Raw ('{"jsonrpc":"2.0","id":21,"method":"tools/call","params":{"name":"agenda_add","arguments":{"date":"' + $tomorrow + '","text":"AI写入的评审","time":"15:00"}}}')
$r = Wait-Line
Check 'agenda_add stdio 语义去重 → isError' ($r.Contains('"isError":true') -and $r.Contains('已存在语义相同')) $r

Send-Raw ('{"jsonrpc":"2.0","id":22,"method":"tools/call","params":{"name":"agenda_add","arguments":{"date":"' + $tomorrow + '","text":"预览不落盘","dry_run":true}}}')
$r = Wait-Line
Check 'agenda_add stdio dry_run' ($r.Contains('"isError":false') -and $r.Contains('未写入')) $r

Send-Raw ('{"jsonrpc":"2.0","id":23,"method":"tools/call","params":{"name":"agenda_update","arguments":{"ref":"' + $tomorrow + '|15:00 AI写入的评审","time":"16:30"}}}')
$r = Wait-Line
Check 'agenda_update stdio 改时间' ($r.Contains('已更新') -and ($r.Contains('新行：' + $tomorrow + '|16:30 AI写入的评审') -or $r.Contains('新行:' + $tomorrow + '|16:30 AI写入的评审'))) $r

Send-Raw ('{"jsonrpc":"2.0","id":24,"method":"tools/call","params":{"name":"agenda_delete","arguments":{"ref":"' + $tomorrow + '|16:30 AI写入的评审"}}}')
$r = Wait-Line
Check 'agenda_delete stdio 按 ref 删' ($r.Contains('"isError":false') -and $r.Contains('已删除 1 条')) $r

Send-Raw ('{"jsonrpc":"2.0","id":25,"method":"tools/call","params":{"name":"agenda_delete","arguments":{"ref":"' + $tomorrow + '|16:30 AI写入的评审"}}}')
$r = Wait-Line
Check 'agenda_delete stdio 再删 → isError' ($r.Contains('"isError":true') -and $r.Contains('未找到该行')) $r

Send-Raw '{"jsonrpc":"2.0","id":26,"method":"tools/call","params":{"name":"agenda_add","arguments":{"date":"2027-03-05","text":"含|竖线"}}}'
$r = Wait-Line
Check 'agenda_add stdio 拒绝含 | 内容' ($r.Contains('"isError":true') -and $r.Contains('不能包含')) $r

# ---- 6. EOF：关 stdin → 进程退出码 0 ----
$p.StandardInput.Close()
$p.WaitForExit(5000) | Out-Null
Check 'EOF 正常退出 ExitCode=0' ($p.HasExited -and $p.ExitCode -eq 0) ('ExitCode=' + $p.ExitCode)

Unregister-Event -SourceIdentifier ($p.Id.ToString()) -ErrorAction SilentlyContinue
Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue

Write-Output ('RESULT: ' + ($(if ($script:fail -eq 0) { 'ALL PASS' } else { "$($script:fail) FAILED" })) + " ($($script:pass) checks)")
