# 刻豆额度插件协议 v1

状态：**第三方插件 v1 设计草案；可信内置插件清单与注册表已落地**。当前版本包含严格 `ProviderInstanceID`、查询配置版本、嵌入清单校验，以及按需加载的 CC Switch 内置插件。JavaScript 宿主、第三方安装界面、权限批准和第三方网络插件均未开放；下文约束是后续实现的验收门槛，不代表当前程序已经具备这些安全边界。

## 1. 目标与边界

额度插件用于把第三方只读额度接口转换为刻豆统一的 `QuotaSnapshot`。拟议格式是单文件 JavaScript，由独立宿主进程执行；普通插件不使用 DLL，不直接访问 Node.js、浏览器、文件系统、注册表、子进程或 .NET 类型。

以下内容不属于额度插件：

- 人物 GIF／PNG／WebP、动作时长和资源清单，继续走纯资源包。
- 日历、日程、提醒和系统设置写入。
- 自动切换 CC Switch 账号、修改供应商配置或执行其自定义脚本。
- 任意原生代码、任意命令行和不受限的网络访问。

CC Switch 适配器是随主程序分发的可信内置插件。其不可变清单位于 `Resources/QuotaPlugins/cc-switch/plugin.json`，构建时嵌入单 EXE；注册表只在发现或查询时创建适配器，并按 `ProviderKind` 路由。清单不携带代码、端点或秘密，用户不需要编辑。第三方插件作者也不需要了解 CC Switch 数据库结构。

## 2. 身份与生命周期

### 2.1 ProviderKind 与 ProviderInstanceID

`ProviderKind` 表示适配器类型，`ProviderInstanceID` 表示一个具体账号或订阅实例。二者不能混用，也不能使用显示名称或列表下标代替实例 ID。

v1 规范形：

```text
cc-switch:<app-type>:<source-key>
demo:builtin:<source-key>
js:<plugin-id>:<instance-key>
```

示例：

```text
cc-switch:claude:01K...          CC Switch 中的一个 Claude 供应商
cc-switch:claude:team%3Awest     原始 ID 中的冒号必须转义
demo:builtin:coding              内置演示订阅
js:acme-usage:default            Acme 插件的默认实例
js:acme-usage:work               同一插件的另一个账号实例
```

严格规则：

- 规范 ID 总长度最多 512 个 UTF-16 code unit；超限直接拒绝，不截断。比较使用序号语义并区分大小写。
- `app-type` 和 `plugin-id` 使用小写 ASCII；`plugin-id` 为 1–64 位小写字母、数字或连字符。
- 原始 `source-key`／`instance-key` 是不透明字符串：不 Trim、不转小写、不做 Unicode 归一化。
- 编码只把 ASCII 字母、数字和 `- . _ ~` 原样保留；其他 Unicode 文本先按严格 UTF-8 编码，再把每个字节写为大写十六进制 `%HH`。
- 解码只进行一次；非法 `%`、非法 UTF-8、孤立代理项、原始非 unreserved 字符、非大写十六进制、对 unreserved 的多余编码和一切非规范形均拒绝。编码后的 `%` 不再被当成第二次转义。
- 控制字符不得进入实例键。中文等合法 Unicode 按 UTF-8 编码，不先做任何兼容性归一化。
- CC Switch 的实例身份来自 `app-type + 数据库 provider id`。改名和显示排序不改变实例 ID；查询配置是否仍有效由 `ConfigRevision` 单独判断。
- JS 插件首次安装创建 `default` 实例；以后增加账号时，由主程序生成新的实例键。
- 配置、缓存、查询历史、权限批准和“最多展示三个”的勾选状态全部以 `ProviderInstanceID` 为结构化键。

本功能尚未发布，v1 直接写入 `QuotaProviderInstanceIds`，不读取或双写旧的 `QuotaProviderIds`。设置缺失、设置存在但为空、实例暂不可用是三态；显式空选择重启后必须仍为空。

### 2.2 查询配置版本与删除

稳定实例 ID 不等于永久有效的缓存身份。每个实例另有内部 `ConfigRevision`，至少覆盖协议、Base URL 和秘密值的散列指纹，不覆盖显示名、当前来源标记和排序。换 Key 不必重新批准既有权限，但必须：

1. 作废旧配置快照和查询历史；
2. 使旧操作号失效；
3. 在提交前再次核对实例 ID、操作号与 `ConfigRevision`，丢弃旧配置在途结果；
4. 不因网络失败把旧 Key 的陈旧值挂到新配置上。

删除实例必须撤销查询及批准，并清理其配置、秘密、缓存、历史和勾选状态。重新安装即使得到外观相同的 ID，也应创建新生命周期；通用插件宿主应使用不可复用的生命周期代号。当前 CC Switch 数据库若无法区分“字节完全相同的删除重建”，不得声称已提供该通用保证。

### 2.3 窗口身份

`ProviderInstanceID + item.id` 是结构化二元键，不能用无分隔符字符串拼接代替。`item.id` 为 1–64 位小写 ASCII 字母、数字或连字符，在同一实例中保持稳定。窗口标题只用于显示，不能作为缓存键。

## 3. 单文件插件与不可变清单

```js
defineProvider({
  protocolVersion: 1,
  id: "acme-usage",
  name: "Acme Usage",
  endpoints: [{
    origin: "https://api.example.com",
    methods: ["GET"],
    pathPrefixes: ["/v1/usage"]
  }],
  auth: {
    type: "bearer",
    secret: "API_KEY",
    origin: "https://api.example.com"
  },
  settings: [
    { key: "API_KEY", title: "API Key", type: "secure" }
  ],

  async fetchUsage(ctx) {
    const response = await ctx.http.getJSON(
      "https://api.example.com/v1/usage"
    );
    return {
      providerInstanceId: ctx.providerInstanceId,
      planName: "Coding Plan",
      items: [{
        id: "five-hour",
        kind: "quotaWindow",
        label: "5 小时",
        remainingPercent: 100 - response.json.used_percent,
        resetAtUtc: response.json.resets_at,
        windowMinutes: 300
      }]
    };
  }
});
```

`defineProvider` 只在受控安装阶段用于提取清单，必须且只能调用一次。安装校验、批准展示和执行必须读取同一份受控源码及同一份不可变清单；运行查询时不得再次调用 `defineProvider` 或根据脚本输入扩充端点、方法和权限。

`protocolVersion` 必须为 `1`；缺少清单、重复声明、插件 ID 冲突或清单校验失败时，不进入查询阶段。

### 3.1 清单字段

| 字段 | 规则 |
|---|---|
| `protocolVersion` | 必需，固定为 `1` |
| `id` | 必需，1–64 位小写字母、数字或连字符；不得与内置或其他已安装插件重复 |
| `name` | 必需，去除首尾空白后 1–80 个 UTF-8 字节 |
| `endpoints` | 必需，1–16 个公网 HTTPS 目的地；逐项声明精确 Origin、允许的方法及路径前缀范围 |
| `auth` | 可选；绑定一个明确 Origin，不得应用到其他 Origin；类型为 `bearer`、`x-api-key`、`header` 或 `authorization-scheme` |
| `settings` | 可选，最多 32 项；键以 ASCII 字母开头，仅含字母、数字和下划线 |
| `fetchUsage` | 必需，函数或返回 Promise 的函数 |

Origin 只允许 scheme、host 和可选端口，不含路径、查询、fragment 或 userinfo。路径匹配按解析后的段进行，禁止用字符串前缀混淆 `/v1/usage` 与 `/v1/usage-other`；`..`、编码分隔符和非常规反斜杠必须拒绝。

设置项分为 `plain` 和 `secure`。秘密值拟由主程序使用 Windows DPAPI 按当前用户加密保存，插件清单和日志不得包含真实秘密。DPAPI 不是同用户不同进程之间的安全隔离。

v1 默认只允许公网 HTTPS。回环、私网、链路本地和其他非公开地址即使用 HTTPS 也不自动放行；动态 Origin、浏览器 Cookie、OAuth、WebView 和持久化插件存储不在 v1 范围内。

## 4. 宿主 API

`ctx` 只在一次 `fetchUsage` 调用期间有效：

| API | 行为 |
|---|---|
| `ctx.providerInstanceId` | 当前实例的规范 ID，只读 |
| `ctx.settings.get(key)` | 读取已声明的 `plain` 设置；其他键抛出异常 |
| `ctx.http.getJSON(url, options?)` | 经宿主代理发送 GET，返回 `{status, headers, json}` |
| `ctx.http.postJSON(url, options?)` | 经宿主代理发送 JSON POST，返回 `{status, headers, json}` |
| `ctx.fail.<kind>(message?)` | 创建分类错误，见错误模型 |

v1 不把秘密值交给脚本。宿主根据 `auth` 清单自行添加认证头，插件不能覆盖 `Authorization`、声明的认证头、`Host`、`Cookie`、`Content-Length` 或代理相关头。其他 Origin 的请求不得收到秘密。“不向脚本暴露秘密”不等于绝对防止已批准远端在响应中回显秘密，因此响应正文和错误也必须按不可信内容处理。

JavaScript 环境不提供 `require`、`process`、Node 模块、全局 `fetch`、XHR、WebSocket、计时器、文件 API、CLR interop 或动态原生模块加载。宿主只暴露完成只读查询所需的最小 API。

## 5. 返回快照

通用规则：

- 顶层 `providerInstanceId` 必须与 `ctx.providerInstanceId` 完全一致，防止跨实例写入缓存。
- `items` 为 1–8 项；同一 `id` 不得重复。`label` 为 1–40 个 Unicode 标量值；`planName` 最长 80 个，均拒绝控制字符和孤立代理项。
- 所有数字必须是有限 JSON number，拒绝 `NaN`、`Infinity`、数值字符串和布尔值。
- `fetchedAtUtc` 由主程序在成功接收结果时写入，插件不能伪造。
- 不返回原始响应、凭据、任意日志对象或可执行详情内容。
- 可选字段缺失时省略字段；禁止用 `null` 代替缺失值。未知字段默认拒绝，避免版本歧义。

### 5.1 quotaWindow

必须采用以下两种形式之一：

1. `remainingPercent`：0–100，可直接用于能量条。
2. `remaining >= 0`、`total > 0` 且 `remaining <= total`：主程序计算 `remainingPercent = (remaining / total) * 100`；`unit` 可选。

两种形式不能同时出现。`resetAtUtc` 可选，只接受带 `Z` 或明确偏移的 ISO 8601 时间，主程序统一转换为 UTC；`windowMinutes` 可选，必须为 1–525600 的整数。

CodexBar 等使用 `usedPercent` 的适配器必须显式计算 `remainingPercent = 100 - usedPercent`。协议不自动猜测字段语义。

### 5.2 balance

- `remaining` 为大于等于零的有限数值，`unit` 为 1–16 个字符，例如 `CNY`、`USD`、`credits`。
- 不允许 `total`、`remainingPercent`、`resetAtUtc` 或 `windowMinutes`。
- 没有总量时不生成百分比，也不参与“剩余额度低于 20%”判断。

任一窗口违反不变量时，本次查询整体失败并保留同 `ConfigRevision` 的上次成功快照，不接受半份结果。

## 6. 错误、HTTP 与缓存

标准错误类型：

```text
missingCredential
authenticationExpired
permissionDenied
rateLimited
networkFailure
providerUnavailable
parseFailure
apiFailure
```

- 先检查 HTTP 状态并映射错误，再决定是否解析正文 JSON；非成功状态不能因正文碰巧是合法 JSON 而当成功。
- `networkFailure`、`providerUnavailable` 和临时 `rateLimited`：保留同配置版本的上次成功值及原 `fetchedAtUtc`，标记陈旧。
- `authenticationExpired`、`missingCredential` 和 `permissionDenied`：显示明确恢复动作；旧值必须标为不可用，不能伪装成当前额度。
- `parseFailure`、`apiFailure`：不返回服务端正文、URL userinfo、认证头或秘密。
- 陈旧数据不能在未发新请求时自动恢复为当前值；只有新的完整成功结果可清除陈旧状态。
- 不同实例独立查询和失败，单个插件异常不能阻塞其他实例或主程序。
- 同一实例同时最多一个查询；普通手动刷新与定时刷新合并。选择或配置变化使用新操作号，旧操作不得提交。

## 7. 网络、解析与资源上限

| 项目 | v1 上限 |
|---|---|
| 插件源码 | 1 MiB UTF-8 |
| 单次插件执行总时限 | 20 秒，包含注册、清单提取、异步等待、HTTP、结果转换及输出 |
| 单次 HTTP 请求 | 默认 15 秒，且不能突破总 Deadline |
| HTTP 响应 | 1 MiB，按实际读取字节数限制 |
| 自动重定向 | 禁止 |
| Cookie／系统凭据／环境代理自动认证 | 禁止 |
| 引擎托管分配预算 | 目标 64 MiB；不是 JS 堆或进程总内存上限 |
| 每个实例返回窗口 | 8 个 |
| IPC 单帧 | 1 MiB；固定最大帧头、最大帧长和读取 Deadline |

网络代理解析 URL 后再次核对已批准 Origin、方法和路径范围，并拒绝重定向、非 HTTPS、userinfo 和未声明端口。v1 默认不使用系统代理；若以后支持显式代理，代理认证和目的地约束必须另行批准。

必须对最终实际连接的对端地址做公网校验，并使 DNS 校验与连接建立绑定，防止校验后重新解析到私网。仅预先调用一次 DNS 解析不构成防护。TLS 必须验证系统信任链和主机名；DNS、代理、TLS 错误只映射为安全错误摘要。

不可信插件 IPC 不能直接复用主程序宽松 JSON 工具或无界 `ReadLine`。宿主边界需要独立的严格 JSON 解析器、重复键拒绝、深度与字段数量限制、有界帧读取及总 Deadline。安装阶段也必须受同等资源限制，不能通过恶意清单绕过执行预算。

## 8. 安装与批准

安装分两步：

1. 在无网络、无凭据、无查询权限且有资源上限的上下文中读取并校验清单。
2. 设置页展示插件来源、实例生命周期、源码 SHA-256、精确 Origin、方法、路径范围、认证绑定、普通设置名和秘密字段名，由用户明确批准。

批准记录保存在插件文件之外，是不可变对象，至少绑定：

- `ProviderInstanceID` 与不可复用的实例生命周期；
- PluginID、受控源码 SHA-256；
- 规范化后的完整权限指纹；
- 批准策略版本。

任何上述字段变化都必须重新批准。安装校验、用户看到的批准页、宿主实际执行必须引用同一不可变对象，禁止批准后替换源码、清单或端点。不支持“全部插件永久允许”或批量隐式批准。禁用和删除插件不删除其他实例的数据。

## 9. 宿主进程与引擎选型

首个原型优先验证 **Jint**，但尚未冻结生产版本。正式实现前必须锁定具体 NuGet 包版本或源码提交并完成安全复核，不能把开发分支 API 当成稳定版已经具备。

已核实 Jint 官方 `v4.18.2` 是 4.x 安全版本，修复了普通投影对象可达 `System.Type`、反射调用等问题；主分支平台资料提到 .NET Framework 4.7.2，也不能据此推断所有开发线功能已经进入稳定包。参考：[v4.18.2 release](https://github.com/sebastienros/jint/releases/tag/v4.18.2)、[支持平台](https://github.com/sebastienros/jint/blob/main/docs/guide/supported-platforms.md)、[资源约束](https://github.com/sebastienros/jint/blob/main/docs/guide/constraints.md)、[不可信代码](https://github.com/sebastienros/jint/blob/main/docs/guide/untrusted-code.md)。

`LimitMemory` 是引擎托管分配预算，不是 JS 堆或进程总内存限制。Jint 的约束是协作式的，不能抢占不返回的宿主回调。因此 JS 引擎仍拟放入可选的 `QuotaPluginHost.exe`，主程序通过有界标准输入／输出 JSON 协议通信，并在总 Deadline 后终止整个宿主进程。

**独立 EXE 不等于完整安全沙箱。** 正式运行不可信第三方代码前，还需要低权限令牌、Job Object 内存与进程限制、文件／注册表／网络能力隔离和拒绝子进程等系统级措施；否则只能运行明确受信任的自研插件。宿主失败不能带走时钟、日历或其他订阅。

ClearScript／V8 具有跨线程中断和堆约束能力，但需要额外的托管与原生 V8 二进制，部分堆外内存还需单独限制。只有原型证明冻结后的 Jint 无法满足协议或兼容性要求时才重新评估。

主程序保持现有单 EXE、零第三方运行依赖。本阶段不向主程序添加 Jint DLL 或包依赖。

## 10. 实施顺序与阻断条件

1. **已完成**：严格 `ProviderInstanceID`、`ConfigRevision`、操作失效和新设置键；统一 CC Switch、演示源、快照、缓存和 UI 的身份。
2. **已完成**：可信内置插件目录、不可变清单校验、适配器按需加载和 `ProviderKind` 路由；CC Switch 用户开启后自动发现，当前来源优先且最多选择三个，无需填写 Token 或接口地址。
3. 固定严格 JSON 快照验证器和错误分类，使用本地夹具测试，不执行网络或第三方插件代码。
4. 新建独立宿主，只支持无网络解析受信插件；冻结引擎版本，验证超时、内存和跨实例隔离。
5. 实现不可变批准对象、严格有界 IPC、公网目的地绑定、系统级进程隔离和有界 HTTP／DPAPI 凭据代理。
6. 设置页支持第三方安装、查看权限、批准、禁用和删除。

第 5 步任一项未完成，都不得开放不可信第三方 JavaScript 网络插件。内置可信清单注册表不等同于第三方安装接口，也不降低上述任何阻断条件。
