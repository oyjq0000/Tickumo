using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace ChinaClock
{
    internal sealed class QuotaQueryException : Exception
    {
        public QuotaQueryException(string message) : base(message) { }
    }

    // 对齐 CC Switch 4.0.20 的 Claude 凭据解析与 Kimi/MiniMax/智谱内置套餐协议。
    // token_plan 永远走原生查询，不执行、也不按其中的自定义 JavaScript 猜协议。
    // 非原生自定义脚本不进入脚本引擎：仅识别已知、无动态求值的余额模板。
    internal sealed class CcSwitchQuotaSource : ICancellableQuotaSource
    {
        private readonly string _databasePath;

        public CcSwitchQuotaSource() : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cc-switch")) { }

        internal CcSwitchQuotaSource(string directory)
        {
            _databasePath = Path.Combine(directory ?? "", "cc-switch.db");
        }

        public QuotaSourceInfo[] GetSources()
        {
            return CcSwitchDatabase.ReadSources(_databasePath);
        }

        public QuotaSnapshot[] Query(QuotaSourceInfo source, DateTime utcNow)
        {
            return Query(source, utcNow, CancellationToken.None);
        }

        public QuotaSnapshot[] Query(QuotaSourceInfo source, DateTime utcNow, CancellationToken cancellation)
        {
            if (source == null || !source.IsSupported) throw new QuotaQueryException("该额度查询模板暂不支持");
            Uri address;
            if (!TryAddress(source.BaseUrl, out address) || (source.Protocol != QuotaProtocol.ZhipuBalance
                && NativeProtocol(address) != source.Protocol))
                throw new QuotaQueryException("查询地址与供应商不匹配，请在 CC Switch 中重新确认");
            Func<Uri, string, bool, string> get = (url, key, raw) => QuotaHttpClient.GetJson(url, key, raw, cancellation);
            switch (source.Protocol)
            {
                case QuotaProtocol.Kimi:
                    return ParseKimi(source, get(new Uri("https://api.kimi.com/coding/v1/usages"), source.ApiKey, false), utcNow);
                case QuotaProtocol.MiniMaxCn:
                    return ParseMiniMax(source, get(
                        new Uri("https://api.minimaxi.com/v1/api/openplatform/coding_plan/remains"), source.ApiKey, false), utcNow);
                case QuotaProtocol.MiniMaxGlobal:
                    return ParseMiniMax(source, get(
                        new Uri("https://api.minimax.io/v1/api/openplatform/coding_plan/remains"), source.ApiKey, false), utcNow);
                case QuotaProtocol.Zhipu:
                    return QueryZhipu(source, utcNow, get);
                case QuotaProtocol.ZhipuBalance:
                    return ParseZhipuBalance(source, get(
                        new Uri(source.BaseUrl + "/user/balance", UriKind.Absolute), source.ApiKey, false), utcNow, false);
                default:
                    throw new QuotaQueryException("该来源不支持真实查询");
            }
        }

        internal static QuotaSourceInfo ParseProvider(string id, string appType, string name,
            string settingsJson, string metaJson, bool isCurrent, int sortIndex)
        {
            Dictionary<string, object> meta = Json.Obj(Json.Parse(metaJson));
            Dictionary<string, object> usage = Json.Obj(Json.Val(meta, "usage_script"));
            object enabled = Json.Val(usage, "enabled");
            if (!(enabled is bool) || !(bool)enabled) return null;

            string sourceId = ProviderInstanceIdentity.ForCcSwitch(appType, id);
            // 无法形成稳定身份的行不参与自动发现，但不能拖垮同库其他正常来源。
            if (sourceId.Length == 0) return null;
            Dictionary<string, object> settings = Json.Obj(Json.Parse(settingsJson));
            Dictionary<string, object> env = Json.Obj(Json.Val(settings, "env"));
            bool nativePlan = string.Equals(Json.Str(usage, "templateType"), "token_plan", StringComparison.Ordinal);
            string code = (Json.Str(usage, "code") ?? "").Trim();
            string planProvider = (Json.Str(usage, "codingPlanProvider") ?? "").Trim().ToLowerInvariant();
            Func<string, QuotaSourceInfo> unsupported = reason => new QuotaSourceInfo(
                sourceId, name, isCurrent, sortIndex, QuotaProtocol.Unsupported, "", "", reason);
            if (!string.Equals(appType, "claude", StringComparison.OrdinalIgnoreCase))
                return unsupported("该应用类型的凭据布局暂不支持");

            const string unbound = "额度地址和凭据未配对，请在 CC Switch 中重新确认";
            const string mismatch = "查询地址与供应商不匹配，请在 CC Switch 中重新确认";
            // Only the Claude key belongs to ANTHROPIC_BASE_URL. Never borrow another
            // provider's key, even when it happens to be present in the same env.
            string baseUrl = (Json.Str(env, "ANTHROPIC_BASE_URL") ?? "").Trim();
            string apiKey = FirstNonEmpty(Json.Str(env, "ANTHROPIC_AUTH_TOKEN"), Json.Str(env, "ANTHROPIC_API_KEY"));
            if (!nativePlan)
            {
                // A custom origin must supply its own credential. A path-only override
                // within the configured origin may still use the original credential.
                string scriptUrl = (Json.Str(usage, "baseUrl") ?? "").Trim();
                string scriptKey = (Json.Str(usage, "apiKey") ?? "").Trim();
                if (scriptKey.Length > 0 && scriptUrl.Length == 0) return unsupported(unbound);
                if (scriptUrl.Length > 0)
                {
                    Uri original, custom;
                    if (!TryAddress(scriptUrl, out custom)) return unsupported(unbound);
                    if (scriptKey.Length > 0) apiKey = scriptKey;
                    else if (!TryAddress(baseUrl, out original) || original.Scheme != custom.Scheme
                        || original.Host != custom.Host || original.Port != custom.Port)
                        return unsupported(unbound);
                    baseUrl = scriptUrl;
                }
            }

            Uri address;
            if (!TryAddress(baseUrl, out address))
                return unsupported(baseUrl.Length == 0 && planProvider.Length == 0 ? "无法识别额度查询方式" : mismatch);
            QuotaProtocol protocol = NativeProtocol(address);
            if (planProvider.Length > 0 && planProvider != ProviderName(protocol)) return unsupported(mismatch);

            if (!nativePlan && code.Length > 0)
            {
                // Only recognize a known balance template. Never execute its JavaScript.
                if (code.IndexOf("/user/balance", StringComparison.Ordinal) < 0
                    || code.IndexOf("response.balance", StringComparison.Ordinal) < 0
                    || code.IndexOf("Bearer {{apiKey}}", StringComparison.Ordinal) < 0)
                    return unsupported("该自定义 JavaScript 暂不支持，未执行脚本");
                protocol = QuotaProtocol.ZhipuBalance;
            }
            else if (protocol == QuotaProtocol.Unsupported || (!nativePlan && protocol == QuotaProtocol.Zhipu))
                return unsupported("无法从查询地址识别内置套餐供应商");

            return new QuotaSourceInfo(sourceId, name, isCurrent, sortIndex, protocol, baseUrl, apiKey, "");
        }

        private static bool TryAddress(string text, out Uri address)
        {
            return Uri.TryCreate(text, UriKind.Absolute, out address)
                && address.Host.Length > 0 && address.UserInfo.Length == 0
                && address.Query.Length == 0 && address.Fragment.Length == 0
                && (address.Scheme == Uri.UriSchemeHttps || (address.IsLoopback && address.Scheme == Uri.UriSchemeHttp));
        }

        private static QuotaProtocol NativeProtocol(Uri address)
        {
            if (address.Scheme != Uri.UriSchemeHttps || !address.IsDefaultPort) return QuotaProtocol.Unsupported;
            switch (address.Host.ToLowerInvariant())
            {
                case "api.kimi.com": return QuotaProtocol.Kimi;
                case "api.minimaxi.com":
                case "api.minimax.cn": return QuotaProtocol.MiniMaxCn;
                case "api.minimax.io": return QuotaProtocol.MiniMaxGlobal;
                case "open.bigmodel.cn":
                case "bigmodel.cn":
                case "api.z.ai": return QuotaProtocol.Zhipu;
                default: return QuotaProtocol.Unsupported;
            }
        }

        private static string ProviderName(QuotaProtocol protocol)
        {
            switch (protocol)
            {
                case QuotaProtocol.Kimi: return "kimi";
                case QuotaProtocol.MiniMaxCn:
                case QuotaProtocol.MiniMaxGlobal: return "minimax";
                case QuotaProtocol.Zhipu: return "zhipu";
                default: return "";
            }
        }

        internal static QuotaSnapshot[] ParseKimi(QuotaSourceInfo source, string json, DateTime utcNow)
        {
            Dictionary<string, object> body = Json.Obj(Json.Parse(json));
            if (body == null) throw new QuotaQueryException("接口返回格式无法识别");
            List<QuotaSnapshot> items = new List<QuotaSnapshot>();
            List<object> limits = Json.Arr(Json.Val(body, "limits"));
            if (limits != null)
                foreach (object value in limits)
                {
                    Dictionary<string, object> detail = Json.Obj(Json.Val(Json.Obj(value), "detail"));
                    QuotaSnapshot item = Window(source, detail, "5 小时", utcNow);
                    if (item != null) items.Add(item);
                }
            QuotaSnapshot weekly = Window(source, Json.Obj(Json.Val(body, "usage")), "每周", utcNow);
            if (weekly != null) items.Add(weekly);
            if (items.Count == 0) throw new QuotaQueryException("接口未返回可展示的额度窗口");
            return items.ToArray();
        }

        internal static QuotaSnapshot[] ParseMiniMax(QuotaSourceInfo source, string json, DateTime utcNow)
        {
            Dictionary<string, object> body = Json.Obj(Json.Parse(json));
            if (body == null) throw new QuotaQueryException("接口返回格式无法识别");
            Dictionary<string, object> baseResponse = Json.Obj(Json.Val(body, "base_resp"));
            double businessCode;
            if (baseResponse != null && Number(Json.Val(baseResponse, "status_code"), out businessCode) && businessCode != 0)
                throw new QuotaQueryException("业务接口返回错误（代码 " + businessCode.ToString("0", CultureInfo.InvariantCulture) + "）");

            Dictionary<string, object> general = null;
            List<object> models = Json.Arr(Json.Val(body, "model_remains"));
            if (models != null)
                foreach (object value in models)
                {
                    Dictionary<string, object> candidate = Json.Obj(value);
                    if (Json.Str(candidate, "model_name") == "general") { general = candidate; break; }
                }
            if (general == null) throw new QuotaQueryException("接口未返回通用编程套餐额度");

            List<QuotaSnapshot> items = new List<QuotaSnapshot>();
            double remaining;
            if (Number(Json.Val(general, "current_interval_remaining_percent"), out remaining))
                items.Add(PercentWindow(source, "5 小时", remaining,
                    ResetTime(Json.Val(general, "end_time")), utcNow));
            double weeklyStatus;
            if (Number(Json.Val(general, "current_weekly_status"), out weeklyStatus) && weeklyStatus == 1
                && Number(Json.Val(general, "current_weekly_remaining_percent"), out remaining))
                items.Add(PercentWindow(source, "每周", remaining,
                    ResetTime(Json.Val(general, "weekly_end_time")), utcNow));
            if (items.Count == 0) throw new QuotaQueryException("接口未返回可展示的额度窗口");
            return items.ToArray();
        }

        internal static QuotaSnapshot[] QueryZhipu(QuotaSourceInfo source, DateTime utcNow,
            Func<Uri, string, bool, string> getJson)
        {
            Uri address;
            if (!TryAddress(source.BaseUrl, out address) || NativeProtocol(address) != QuotaProtocol.Zhipu)
                throw new QuotaQueryException("智谱查询地址与供应商不匹配，请在 CC Switch 中重新确认");
            bool isCn = address.Host != "api.z.ai";
            string root = isCn ? "https://open.bigmodel.cn" : "https://api.z.ai";
            string planJson = getJson(new Uri(root + "/api/monitor/usage/quota/limit", UriKind.Absolute),
                source.ApiKey, true);
            if (IsZhipuNoPlan(planJson))
            {
                string balanceJson = getJson(new Uri(root + "/api/biz/account/query-customer-account-report", UriKind.Absolute),
                    source.ApiKey, true);
                return ParseZhipuBalance(source, balanceJson, utcNow, isCn);
            }
            return ParseZhipuPlan(source, planJson, utcNow);
        }

        internal static bool IsZhipuNoPlan(string json)
        {
            Dictionary<string, object> body = Json.Obj(Json.Parse(json));
            object success = Json.Val(body, "success");
            if (!(success is bool) || (bool)success) return false;
            string message = (Json.Str(body, "msg") ?? "").ToLowerInvariant();
            StringBuilder compact = new StringBuilder(message.Length);
            foreach (char c in message)
                if (!char.IsWhiteSpace(c) && c != '_' && c != '-') compact.Append(c);
            if (compact.ToString().IndexOf("codingplan", StringComparison.Ordinal) < 0) return false;
            string[] missing = { "不存在", "没有", "未开通", "not exist", "not found", "not have",
                "doesn't have", "no coding plan", "not subscribed" };
            foreach (string phrase in missing)
                if (message.IndexOf(phrase, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        internal static QuotaSnapshot[] ParseZhipuPlan(QuotaSourceInfo source, string json, DateTime utcNow)
        {
            Dictionary<string, object> body = Json.Obj(Json.Parse(json));
            if (body == null) throw new QuotaQueryException("套餐接口返回格式无法识别");
            object success = Json.Val(body, "success");
            double businessCode;
            if (success is bool && !(bool)success)
            {
                string suffix = Number(Json.Val(body, "code"), out businessCode)
                    ? "（代码 " + businessCode.ToString("0", CultureInfo.InvariantCulture) + "）" : "";
                throw new QuotaQueryException("套餐接口业务错误" + suffix);
            }
            Dictionary<string, object> data = Json.Obj(Json.Val(body, "data"));
            if (data == null) throw new QuotaQueryException("套餐接口缺少额度数据");

            Dictionary<string, object> fiveHour = null, weekly = null;
            List<Dictionary<string, object>> unclassified = new List<Dictionary<string, object>>();
            List<object> limits = Json.Arr(Json.Val(data, "limits"));
            if (limits != null)
                foreach (object value in limits)
                {
                    Dictionary<string, object> item = Json.Obj(value);
                    string type = Json.Str(item, "type") ?? "";
                    if (!string.Equals(type, "TOKENS_LIMIT", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(type, "CREDIT_LIMIT", StringComparison.OrdinalIgnoreCase)) continue;
                    double unit;
                    if (!Number(Json.Val(item, "unit"), out unit)) unit = -1;
                    if (unit == 3 && fiveHour == null) fiveHour = item;
                    else if (unit == 6 && weekly == null) weekly = item;
                    else unclassified.Add(item);
                }

            // 与 CC Switch 一致：没有重置时间的窗口优先归入五小时，其余按重置时间升序补空位。
            unclassified.Sort(delegate(Dictionary<string, object> a, Dictionary<string, object> b)
            {
                DateTime aReset = ResetTime(Json.Val(a, "nextResetTime"));
                DateTime bReset = ResetTime(Json.Val(b, "nextResetTime"));
                if ((aReset == DateTime.MinValue) != (bReset == DateTime.MinValue))
                    return aReset == DateTime.MinValue ? -1 : 1;
                return aReset.CompareTo(bReset);
            });
            foreach (Dictionary<string, object> item in unclassified)
            {
                if (fiveHour == null) fiveHour = item;
                else if (weekly == null) weekly = item;
            }

            List<QuotaSnapshot> items = new List<QuotaSnapshot>();
            AddZhipuWindow(items, source, "5 小时", fiveHour, utcNow);
            AddZhipuWindow(items, source, "每周", weekly, utcNow);
            if (items.Count == 0) throw new QuotaQueryException("接口未返回可展示的额度窗口");
            return items.ToArray();
        }

        private static void AddZhipuWindow(List<QuotaSnapshot> items, QuotaSourceInfo source,
            string windowName, Dictionary<string, object> detail, DateTime utcNow)
        {
            if (detail == null) return;
            double used;
            // 缺失或非法比例不能按“已用 0%”处理，否则会伪造剩余 100%。
            if (!Number(Json.Val(detail, "percentage"), out used)) return;
            double remaining = Math.Max(0, Math.Min(100, 100 - used));
            items.Add(PercentWindow(source, windowName, remaining,
                ResetTime(Json.Val(detail, "nextResetTime")), utcNow));
        }

        internal static QuotaSnapshot[] ParseZhipuBalance(QuotaSourceInfo source, string json,
            DateTime utcNow, bool isCn)
        {
            Dictionary<string, object> body = Json.Obj(Json.Parse(json));
            object success = Json.Val(body, "success");
            double businessCode;
            if (success is bool && !(bool)success)
            {
                string suffix = Number(Json.Val(body, "code"), out businessCode)
                    ? "（代码 " + businessCode.ToString("0", CultureInfo.InvariantCulture) + "）" : "";
                throw new QuotaQueryException("余额接口业务错误" + suffix);
            }
            if (body == null) throw new QuotaQueryException("余额接口返回格式无法识别");
            Dictionary<string, object> data = Json.Obj(Json.Val(body, "data")) ?? body;
            double balance;
            if (!Number(Json.Val(data, "availableBalance"), out balance)
                && !Number(Json.Val(data, "balance"), out balance))
                throw new QuotaQueryException("余额接口返回格式无法识别");
            if (balance < 0) throw new QuotaQueryException("余额接口返回了无效余额");
            return new[]
            {
                new QuotaSnapshot(source.Id, source.Name, "按量账户", "余额",
                    QuotaEntryKind.Balance, balance, 0, isCn ? "CNY" : "USD", DateTime.MinValue, utcNow, false)
            };
        }

        private static QuotaSnapshot Window(QuotaSourceInfo source, Dictionary<string, object> detail,
            string windowName, DateTime utcNow)
        {
            double total, remaining;
            if (detail == null || !Number(Json.Val(detail, "limit"), out total) || total <= 0
                || !Number(Json.Val(detail, "remaining"), out remaining)) return null;
            return new QuotaSnapshot(source.Id, source.Name, "编程套餐", windowName,
                QuotaEntryKind.QuotaWindow, Math.Max(0, remaining), total, "%",
                ResetTime(Json.Val(detail, "resetTime")), utcNow, false);
        }

        private static QuotaSnapshot PercentWindow(QuotaSourceInfo source, string windowName,
            double remaining, DateTime resetAtUtc, DateTime utcNow)
        {
            return new QuotaSnapshot(source.Id, source.Name, "编程套餐", windowName,
                QuotaEntryKind.QuotaWindow, Math.Max(0, remaining), 100, "%", resetAtUtc, utcNow, false);
        }

        private static string FirstNonEmpty(params string[] values)
        {
            foreach (string value in values) if (!string.IsNullOrEmpty(value)) return value;
            return "";
        }

        private static bool Number(object value, out double result)
        {
            if (value is double) result = (double)value;
            else if (value is string)
            {
                // TryParse 失败时会把 out 写成 0；必须检查返回值，否则 ISO 时间等
                // 非数字字符串会被误判为数值 0，ResetTime 也就永远不会走文本解析。
                if (!double.TryParse((string)value, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
                    return false;
            }
            else result = double.NaN;
            return !double.IsNaN(result) && !double.IsInfinity(result);
        }

        private static DateTime ResetTime(object value)
        {
            double timestamp;
            if (Number(value, out timestamp))
            {
                if (timestamp <= 0) return DateTime.MinValue;
                if (timestamp < 1000000000000.0) timestamp *= 1000.0;
                try { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(timestamp); }
                catch (ArgumentOutOfRangeException) { return DateTime.MinValue; }
            }
            string text = value as string;
            DateTime parsed;
            if (text != null && DateTime.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind | DateTimeStyles.AllowWhiteSpaces, out parsed))
                return NormalizeResetTime(parsed);
            return DateTime.MinValue;
        }

        // 带 Z 或偏移量的重置时间按其自带时区换算；不带时区的按主时区墙钟理解——
        // 界面统一经 MainClock 展示，系统时区与主时区不同时不能借用系统口径。
        private static DateTime NormalizeResetTime(DateTime parsed)
        {
            if (parsed.Kind != DateTimeKind.Unspecified) return parsed.ToUniversalTime();
            try { return TimeZoneInfo.ConvertTimeToUtc(parsed, MainClock.Zone); }
            catch (ArgumentException) { return DateTime.MinValue; } // 恰逢夏令时缺口或歧义时刻，按未提供处理
        }
    }

    internal static class QuotaHttpClient
    {
        internal const int MaxResponseBytes = 2 * 1024 * 1024;

        internal static string GetJson(Uri url, string apiKey, bool rawAuthorization = false,
            CancellationToken cancellation = default(CancellationToken))
        {
            cancellation.ThrowIfCancellationRequested();
            ValidateUrl(url);
            // 部分 .NET Framework 4.8 配置仍默认旧 TLS，智谱端点会在握手阶段直接断开。
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            request.AllowAutoRedirect = false;
            request.Timeout = 15000;
            request.ReadWriteTimeout = 15000;
            request.Accept = "application/json";
            request.UserAgent = "ChinaClock-Quota/1.0";
            request.Headers[HttpRequestHeader.Authorization] = rawAuthorization ? apiKey : "Bearer " + apiKey;
            if (rawAuthorization)
            {
                request.ContentType = "application/json";
                request.Headers[HttpRequestHeader.AcceptLanguage] = "en-US,en";
            }
            if (url.IsLoopback) request.Proxy = null;
            try
            {
                using (cancellation.Register(request.Abort))
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                {
                    int status = (int)response.StatusCode;
                    // HttpWebRequest 在 AllowAutoRedirect=false 时可能把 3xx 当普通响应返回，
                    // 必须在这里显式拒绝，避免把空响应/重定向页误交给 JSON 解析器。
                    if (status < 200 || status > 299)
                        throw new QuotaQueryException(status == 401 || status == 403
                            ? "鉴权失败（HTTP " + status + "）" : "请求失败（HTTP " + status + "）");
                    if (response.ContentLength > MaxResponseBytes) throw new QuotaQueryException("接口响应超过 2 MiB 安全上限");
                    using (Stream stream = response.GetResponseStream())
                    using (MemoryStream memory = new MemoryStream())
                    {
                        byte[] buffer = new byte[16384];
                        while (true)
                        {
                            int count = stream.Read(buffer, 0, buffer.Length);
                            if (count == 0) break;
                            if (memory.Length + count > MaxResponseBytes) throw new QuotaQueryException("接口响应超过 2 MiB 安全上限");
                            memory.Write(buffer, 0, count);
                        }
                        try { return new UTF8Encoding(false, true).GetString(memory.ToArray()); }
                        catch (DecoderFallbackException) { throw new QuotaQueryException("接口响应不是有效的 UTF-8 JSON"); }
                    }
                }
            }
            catch (WebException ex)
            {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                try
                {
                    if (response != null)
                    {
                        int status = (int)response.StatusCode;
                        if (status == 401 || status == 403) throw new QuotaQueryException("鉴权失败（HTTP " + status + "）");
                        throw new QuotaQueryException("请求失败（HTTP " + status + "）");
                    }
                    throw new QuotaQueryException("网络连接失败或请求超时");
                }
                finally { if (response != null) response.Close(); }
            }
            // 不向上抛出原始网络异常：其中可能包含完整 URL、代理信息或响应正文。
        }

        private static void ValidateUrl(Uri url)
        {
            bool loopback = url != null && url.IsLoopback;
            if (url == null || !url.IsAbsoluteUri || url.UserInfo.Length > 0
                || (url.Scheme != Uri.UriSchemeHttps && !(loopback && url.Scheme == Uri.UriSchemeHttp)))
                throw new QuotaQueryException("查询地址必须使用 HTTPS，且不能包含用户凭据");
        }
    }
}
