# 用 MCP 读写本地日程

Mac 版在「设置 → 日程 → 本地日程 MCP」点「复制提示词」，粘贴到 AI 客户端的对话框。默认只读，使用 `Tickumo --mcp --read-only`。下文的接入步骤面向 Windows。Mac 版用 `query` 修改和删除时要求完整标题且唯一匹配。关键词可用于搜索或 `dry_run` 预览，核对目标后用原行 `ref` 写入。参见 [Mac 配置与工具范围](../macos/README.md#本地日程-mcp)。

刻豆随 Windows 发布包提供 `ChinaClockMcpBridge.exe`。支持 MCP 的 AI 客户端可以通过它查询和修改本地 `agenda.txt`，即使刻豆没有运行也能使用。只读日历订阅不在查询范围内。

## 接入

1. 把 `ChinaClockMcpBridge.exe` 和 `TaskbarChinaClock.exe` 放在同一目录。
2. 在「设置 → 备份与同步 → MCP 接入（本地 AI）」点击「预览提示词」，核对程序路径和日程读写权限，再在弹窗内点击「复制提示词」。
3. 把提示词粘贴到 AI 客户端的对话框，由客户端自己写入 MCP 配置；按它的提示重启客户端。先试着问“这周有哪些日程？”

提示词里带有本机桥接程序的实际路径。需要手动配置时，参考发布包里的 `mcp-config-sample.json`，把下面的 `command` 改为实际路径。

```json
{
  "mcpServers": {
    "china-clock": {
      "command": "C:/Users/YOU/AppData/Local/ChinaClock/ChinaClockMcpBridge.exe",
      "args": []
    }
  }
}
```

默认数据目录为 `%APPDATA%\ChinaClock\`。使用自定义目录时，主程序和 MCP 服务进程要设置相同的 `CHINA_CLOCK_DATA_DIR`。升级或移动软件后，检查客户端仍指向新版程序。

## 工具与参数

| 工具 | 用途 |
| --- | --- |
| `agenda_list` | 按 `from`、`to` 和 `kind` 列出日程，默认今天起 7 天，最长 60 天。返回的 `ref` 可用于修改和删除。 |
| `agenda_search` | 用 `query` 搜索全部日程，忽略大小写。 |
| `agenda_next` | 查询下一条尚未开始的日程，包含今天的全天日程。 |
| `agenda_add` | 必填 `date`、`text`，可选 `time`、`end_date`、`recurrence`、`countdown`、`advance_days`。 |
| `agenda_update` | 用 `ref` 或唯一匹配的 `query` 定位，只传需要修改的字段。 |
| `agenda_delete` | 用 `ref` 或唯一匹配的 `query` 删除日程。 |

- 日期用 `yyyy-MM-dd`，时间可用 `H:mm` 或 `HH:mm`。需要定时提醒时，将时间单独填入 `time`。提前天数为 1 至 30。
- `kind` 可选 `all`、`once`、`yearly`、`lunar`、`countdown`。新增或更新时，`recurrence` 可选 `none`、`solar_yearly`、`lunar_yearly`。
- 写入前可设置 `dry_run: true` 预览。更新时传空字符串可清除 `time` 或 `end_date`，传 `advance_days: 0` 可清除提前提醒。重复日程转倒数日需指定目标日期。
- 修改或删除时建议用上一步查询返回的 `ref`。若原行已变更，请重新查询。程序会检查重复日程，并与主程序共用文件锁。运行中的刻豆通常在 15 秒内重新加载。

服务通过标准输入输出传输 UTF-8 JSON-RPC 消息，支持 `initialize`、`tools/list`、`tools/call` 和 `ping`。单条请求上限为 1 MiB。一行的内容是批量数组时逐条应答；合法 JSON 但既不是请求对象也不是数组时返回 `-32600`。工具失败时返回 `isError: true` 和错误说明。

Bridge 只修改自己能够查询的日程。注释、异常行、每日或每周等本地重复规则与单项分钟提醒均会保留。更新已有文件时，上一版存为 `agenda.txt.bak`。若提示编码错误，请先另存原件，核对文字后再将日程文件保存为 UTF-8。

[开发指南](development.md) · [返回首页](../README.md)
