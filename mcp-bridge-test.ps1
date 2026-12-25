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
$eventName = "tickumo-stdout-$($p.Id)"
Register-ObjectEvent -InputObject $p -SourceIdentifier $eventName -EventName OutputDataReceived -Action $onOut | Out-Null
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

$script:toolId = 26
$agendaPath = Join-Path $tmp 'agenda.txt'
$reviewUtf8 = [Text.UTF8Encoding]::new($false)
function Test-Tool([string]$name, [hashtable]$arguments) {
  $script:toolId++
  Send-Raw (ConvertTo-Json -InputObject @{ jsonrpc = '2.0'; id = $script:toolId; method = 'tools/call';
    params = @{ name = $name; arguments = $arguments } } -Compress -Depth 5)
  $response = ConvertFrom-Json -InputObject (Wait-Line)
  if ($response.id -ne $script:toolId -or $null -eq $response.result) { throw 'Invalid MCP response.' }
  return $response.result
}

function Get-AgendaBytes {
  return [Convert]::ToBase64String([IO.File]::ReadAllBytes($agendaPath))
}

foreach ($count in @(0, 1, 2)) {
  $fixture = @('# Fixture', '  ')
  if ($count -gt 0) { $fixture += '2027-01-10|唯一目标' }
  if ($count -gt 1) { $fixture += '2027-01-11|另一个目标' }
  [IO.File]::WriteAllLines($agendaPath, [string[]]$fixture, $reviewUtf8)
  $before = Get-AgendaBytes
  $unchanged = $true
  foreach ($bad in @(
    @{ tool = 'agenda_delete'; field = 'query'; args = @{ query = " `t " } },
    @{ tool = 'agenda_delete'; field = 'ref'; args = @{ ref = '  ' } },
    @{ tool = 'agenda_update'; field = 'query'; args = @{ query = '  '; text = '新标题' } },
    @{ tool = 'agenda_add'; field = 'dry_run'; args = @{ date = '2027-01-12'; text = '新建'; dry_run = 'true' } },
    @{ tool = 'agenda_add'; field = 'countdown'; args = @{ date = '2027-01-12'; text = '新建'; countdown = 'true' } },
    @{ tool = 'agenda_delete'; field = 'dry_run'; args = @{ query = '唯一目标'; dry_run = $null } },
    @{ tool = 'agenda_update'; field = 'dry_run'; args = @{ query = '唯一目标'; text = '新标题'; dry_run = 1 } }
  )) {
    $reply = Test-Tool $bad.tool $bad.args
    $unchanged = $unchanged -and $reply.isError -and $reply.content[0].text.Contains($bad.field) -and (Get-AgendaBytes) -ceq $before
  }
  if ($count -gt 0) {
    $reply = Test-Tool 'agenda_update' @{ query = '唯一目标'; countdown = 'false' }
    $unchanged = $unchanged -and $reply.isError -and $reply.content[0].text.Contains('countdown') -and (Get-AgendaBytes) -ceq $before
  }
  Check ("R05 $count 条日程时拒绝空白选择器和错误布尔类型，文件字节不变") $unchanged ''

  $reply = Test-Tool 'agenda_add' @{ date = '2027-01-12'; text = '预览'; dry_run = $true }
  $safePreview = -not $reply.isError -and $reply.content[0].text.Contains('2027-01-12|预览') -and (Get-AgendaBytes) -ceq $before
  if ($count -gt 0) {
    $reply = Test-Tool 'agenda_update' @{ query = '  唯一目标  '; text = '改名预览'; dry_run = $true }
    $safePreview = $safePreview -and -not $reply.isError -and $reply.content[0].text.Contains('2027-01-10|改名预览') -and (Get-AgendaBytes) -ceq $before
    $reply = Test-Tool 'agenda_delete' @{ ref = ' 2027-01-10|唯一目标 '; dry_run = $true }
    $safePreview = $safePreview -and -not $reply.isError -and $reply.content[0].text.Contains('2027-01-10|唯一目标') -and (Get-AgendaBytes) -ceq $before
  }
  Check ("R05 $count 条日程时合法布尔预览正常且不写文件") $safePreview ''
}

$annual = @('每年 05-21|公历生日', '农历 08-15|农历生日')
[IO.File]::WriteAllLines($agendaPath, [string[]]$annual, $reviewUtf8)
$before = Get-AgendaBytes
$needsDate = $true
foreach ($row in $annual) {
  $reply = Test-Tool 'agenda_update' @{ ref = $row; countdown = $true }
  $needsDate = $needsDate -and $reply.isError -and $reply.content[0].text.Contains('date') -and (Get-AgendaBytes) -ceq $before
  foreach ($invalidDate in @('', '2027-02-29', '0001-01-01')) {
    $reply = Test-Tool 'agenda_update' @{ ref = $row; countdown = $true; date = $invalidDate }
    $needsDate = $needsDate -and $reply.isError -and $reply.content[0].text.Contains('date') -and (Get-AgendaBytes) -ceq $before
  }
}
Check 'R08 公历与农历重复转倒数需明确有效目标日' $needsDate ''
$solar = Test-Tool 'agenda_update' @{ ref = $annual[0]; countdown = $true; date = '2027-05-21' }
$lunar = Test-Tool 'agenda_update' @{ ref = $annual[1]; countdown = $true; date = '2027-09-15' }
$onDisk = [IO.File]::ReadAllLines($agendaPath)
$converted = -not $solar.isError -and -not $lunar.isError -and $onDisk.Count -eq 2
$converted = $converted -and $onDisk -ccontains '倒数 2027-05-21|公历生日' -and $onDisk -ccontains '倒数 2027-09-15|农历生日'
Check 'R08 公历与农历重复可以按明确日期转为倒数' $converted ($onDisk -join ';')

$row = '2027-01-10|例会'
$rejected = $true
foreach ($title in @('10:00', '10:00 发布版本')) {
  foreach ($entry in @(
    @{ tool = 'agenda_add'; args = @{ date = '2027-01-11'; text = $title } },
    @{ tool = 'agenda_update'; args = @{ ref = $row; text = $title } }
  )) {
    [IO.File]::WriteAllLines($agendaPath, [string[]]@('# Fixture', $row), [Text.Encoding]::UTF8)
    $before = Get-AgendaBytes
    $reply = Test-Tool $entry.tool $entry.args
    $rejected = $rejected -and $reply.isError -and $reply.content[0].text.Contains('标题') -and (Get-AgendaBytes) -ceq $before
  }
}
Check 'MCP 新增与修改拒绝会被解释为时间的全天标题，文件字节不变' $rejected ''

[IO.File]::WriteAllLines($agendaPath, [string[]]@('# Fixture', $row), $reviewUtf8)
$reply = Test-Tool 'agenda_update' @{ ref = $row; time = '10:00'; text = '例会' }
$reloaded = Test-Tool 'agenda_update' @{ ref = '2027-01-10|10:00 例会'; dry_run = $true }
$onDisk = [IO.File]::ReadAllLines($agendaPath)
Check 'MCP 仍可写入并重新读取显式设置的 10:00 例会' `
  (-not $reply.isError -and -not $reloaded.isError -and $onDisk.Count -eq 2 -and $onDisk[1] -ceq '2027-01-10|10:00 例会') ($onDisk -join ';')

$protected = @('# 注释', '每周 2027-01-10|09:00 本机', '分钟 5 2027-01-10|09:00 本机提醒', '坏行', '提前 ３ 2027-01-10|坏数字', '每年 02-31|坏日期')
[IO.File]::WriteAllLines($agendaPath, [string[]]($protected + @('2027-01-10|9:00 例会')), [Text.Encoding]::UTF8)
$before = Get-AgendaBytes
$unchanged = $true
foreach ($line in $protected) {
  foreach ($preview in @($true, $false)) {
    $reply = Test-Tool 'agenda_delete' @{ ref = $line; dry_run = $preview }
    $unchanged = $unchanged -and $reply.isError -and (Get-AgendaBytes) -ceq $before
  }
  $reply = Test-Tool 'agenda_update' @{ ref = $line; text = '新标题' }
  $unchanged = $unchanged -and $reply.isError -and (Get-AgendaBytes) -ceq $before
}
Check 'MCP 预览和写入均不能删除或修改注释、坏行或本地规则' $unchanged ''
$duplicate = Test-Tool 'agenda_add' @{ date = '2027-01-10'; time = '09:00'; text = '例会' }
Check 'MCP 拒绝补零后重复的日程' ($duplicate.isError -and $duplicate.content[0].text.Contains('已存在') -and (Get-AgendaBytes) -ceq $before) ''

$unchanged = $true
foreach ($bad in @(
  @{ time = 930 }, @{ text = 123 }, @{ recurrence = 1 }, @{ end_date = $false },
  @{ date = 20270101 }, @{ time = $null }, @{ advance_days = $null }
)) {
  $addArgs = @{ date = '2027-01-12'; text = '新建' }
  $updateArgs = @{ ref = '2027-01-10|9:00 例会'; text = '新标题' }
  foreach ($key in $bad.Keys) { $addArgs[$key] = $bad[$key]; $updateArgs[$key] = $bad[$key] }
  $add = Test-Tool 'agenda_add' $addArgs
  $update = Test-Tool 'agenda_update' $updateArgs
  $unchanged = $unchanged -and $add.isError -and $update.isError -and (Get-AgendaBytes) -ceq $before
}
Check 'MCP 新增与更新都拒绝类型错误和显式 null' $unchanged ''
$reply = Test-Tool 'agenda_add' @{ date = '2027-01-11'; text = '新建' }
$backup = [Convert]::ToBase64String([IO.File]::ReadAllBytes($agendaPath + '.bak'))
$rows = [IO.File]::ReadAllLines($agendaPath)
Check 'MCP 保留坏行并生成完整的原文件备份' (-not $reply.isError -and $backup -ceq $before -and $rows -ccontains $protected[4] -and $rows -ccontains '2027-01-11|新建') ''

$unchanged = $true
foreach ($withBom in @($false, $true)) {
  $invalid = [byte[]]($reviewUtf8.GetBytes('2027-01-10|例会') + @(13, 10, 255))
  if ($withBom) { $invalid = [byte[]]([Text.Encoding]::UTF8.GetPreamble() + $invalid) }
  [IO.File]::WriteAllBytes($agendaPath, $invalid)
  $before = Get-AgendaBytes
  $add = Test-Tool 'agenda_add' @{ date = '2027-01-11'; text = '新建' }
  $update = Test-Tool 'agenda_update' @{ ref = '2027-01-10|例会'; text = '新标题' }
  $delete = Test-Tool 'agenda_delete' @{ ref = '2027-01-10|例会' }
  $unchanged = $unchanged -and $add.isError -and $update.isError -and $delete.isError -and (Get-AgendaBytes) -ceq $before
}
Check 'MCP 拒绝改写含无效 UTF-8 字节的文件，覆盖有无 BOM 两种情况' $unchanged ''

[IO.File]::WriteAllBytes($agendaPath, [Text.Encoding]::Unicode.GetBytes('2027-01-10|meeting'))
$before = Get-AgendaBytes
$add = Test-Tool 'agenda_add' @{ date = '2027-01-11'; text = '新建' }
$unchanged = $add.isError -and (Get-AgendaBytes) -ceq $before
[IO.File]::WriteAllLines($agendaPath, [string[]]@($row), $reviewUtf8)
$before = Get-AgendaBytes
$badTitle = '新' + [char]0 + '建'
$add = Test-Tool 'agenda_add' @{ date = '2027-01-11'; text = $badTitle }
$update = Test-Tool 'agenda_update' @{ ref = $row; text = $badTitle }
Check 'MCP 拒绝改写无 BOM 的 UTF-16 文件及含空字符的标题' ($unchanged -and $add.isError -and $update.isError -and (Get-AgendaBytes) -ceq $before) ''

# ---- C1/C2 regression: lunar window out of supported range, whitespace-only query ----
[IO.File]::WriteAllLines($agendaPath, [string[]]@('# Fixture', 'lunar 08-15|MidAutumn'), $reviewUtf8)
$reply = Test-Tool 'agenda_list' @{ from = '1890-01-01'; to = '1890-01-31' }
Check 'C1 lunar agenda in a window before 1901 answers without error' (-not $reply.isError) ($reply.content[0].text)
$reply = Test-Tool 'agenda_list' @{ from = '2101-06-01' }
Check 'C1 lunar agenda in a window after 2101 answers without error' (-not $reply.isError) ($reply.content[0].text)
$reply = Test-Tool 'agenda_list' @{ from = '2026-09-20'; to = '2026-09-30' }
Check 'C1 lunar agenda still expands inside the supported range' (-not $reply.isError -and $reply.content[0].text.Contains('MidAutumn')) ($reply.content[0].text)
$reply = Test-Tool 'agenda_search' @{ query = '   ' }
Check 'C2 whitespace-only query is rejected as a parameter error' ($reply.isError) ($reply.content[0].text)
$reply = Test-Tool 'agenda_search' @{ query = 'MidAutumn' }
Check 'C2 normal query still matches' (-not $reply.isError -and $reply.content[0].text.Contains('MidAutumn')) ($reply.content[0].text)

Send-Raw ('x' * (1024 * 1024 + 1))
$oversize = ConvertFrom-Json -InputObject (Wait-Line)
Send-Raw '{"jsonrpc":"2.0","id":900,"method":"ping"}'
$ping = ConvertFrom-Json -InputObject (Wait-Line)
Check '拒绝超长输入后继续服务下一帧' ($oversize.error.code -eq -32700 -and $oversize.error.message.Contains('1 MiB') -and $ping.id -eq 900) ''

# ---- C3 regression: batch array (protocol 2025-03-26) and non-object frames ----
Send-Raw '[{"jsonrpc":"2.0","id":800,"method":"ping"},{"jsonrpc":"2.0","id":801,"method":"ping"}]'
$b1 = Wait-Line; $b2 = Wait-Line
Check 'batch of two requests answers each in order' ($b1 -match '"id":800' -and $b2 -match '"id":801') ($b1 + ' | ' + $b2)

Send-Raw '[{"jsonrpc":"2.0","method":"notifications/initialized"},{"jsonrpc":"2.0","id":802,"method":"ping"}]'
$b1 = Wait-Line
Check 'batch notification stays silent and next response follows' ($b1 -match '"id":802') $b1

Send-Raw '[1,"x",{"jsonrpc":"2.0","id":803,"method":"ping"}]'
$b1 = Wait-Line; $b2 = Wait-Line; $b3 = Wait-Line
Check 'batch invalid elements each get -32600, valid one answered' ($b1.Contains('-32600') -and $b2.Contains('-32600') -and $b3 -match '"id":803') ($b1 + ' | ' + $b2 + ' | ' + $b3)

Send-Raw '42'
Send-Raw '{"jsonrpc":"2.0","id":804,"method":"ping"}'
$b1 = Wait-Line; $b2 = Wait-Line
Check 'valid JSON that is not object or array gets -32600' ($b1.Contains('-32600') -and $b1.Contains('"id":null') -and $b2 -match '"id":804') ($b1 + ' | ' + $b2)

Send-Raw '[{"jsonrpc":"2.0","id":805,"method":"ping"}]'
$b1 = Wait-Line
Check 'single-element batch behaves like a single request' ($b1 -match '"id":805') $b1

# ---- 6. EOF：关 stdin → 进程退出码 0 ----
$p.StandardInput.Close()
$p.WaitForExit(5000) | Out-Null
Check 'EOF 正常退出 ExitCode=0' ($p.HasExited -and $p.ExitCode -eq 0) ('ExitCode=' + $p.ExitCode)

Unregister-Event -SourceIdentifier $eventName -ErrorAction SilentlyContinue
Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue

Write-Output ('RESULT: ' + ($(if ($script:fail -eq 0) { 'ALL PASS' } else { "$($script:fail) FAILED" })) + " ($($script:pass) checks)")
if ($script:fail -ne 0) { exit 1 }
