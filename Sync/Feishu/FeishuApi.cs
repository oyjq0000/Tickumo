using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;

namespace ChinaClock
{
    // 飞书开放平台最小客户端：tenant_access_token（2h 缓存）+ 共享日历/日程 CRUD
    // + 手机号换 open_id。全部 HTTPS REST（HttpWebRequest + Json），零第三方依赖。
    // v1.5 起同步目标从多维表格换成日历（手机端日历视图可看可改）：
    // 权限只需两个 scope：calendar:calendar（日历与日程）与 contact:user.id:readonly
    //（手机号换 open_id，把共享日历授权给用户）。日历 API 用应用身份时要求
    // 应用已添加「机器人」能力（错误码 190007 → BotMissing 分类引导）
    internal static class FeishuApi
    {
        public const string ConsoleUrl = "https://open.feishu.cn/app";
        public const string ScopeCalendar = "calendar:calendar";         // 查看、创建及更新日历与日程
        public const string ScopeContactId = "contact:user.id:readonly"; // 通过手机号或邮箱获取用户 ID

        // C1：Windows 时区 Id → IANA 时区 Id（MainTzOptions 的 11 个候选全覆盖）。
        // 事件的 timezone 字段影响客户端展示与 FREQ=YEARLY 重复锚定日；未知 Id
        // 回退 Asia/Shanghai（默认主时区）
        public static string IanaTz(string windowsId)
        {
            switch (windowsId == null ? "" : windowsId.Trim())
            {
                case "China Standard Time": return "Asia/Shanghai";
                case "UTC": return "Etc/UTC";
                case "GMT Standard Time": return "Europe/London";
                case "Eastern Standard Time": return "America/New_York";
                case "Pacific Standard Time": return "America/Los_Angeles";
                case "Tokyo Standard Time": return "Asia/Tokyo";
                case "Singapore Standard Time": return "Asia/Singapore";
                case "AUS Eastern Standard Time": return "Australia/Sydney";
                case "SE Asia Standard Time": return "Asia/Bangkok";
                case "Arabian Standard Time": return "Asia/Dubai";
                case "Russia Time Zone 3": return "Europe/Moscow";
                default: return "Asia/Shanghai";
            }
        }

        private static string _token = "";
        private static DateTime _tokenExp = DateTime.MinValue;
        private static readonly object _lock = new object();
        public static string LastError = "";
        // F3：最近一次 HTTP 状态与飞书业务码，供 FeishuSync.ClassifyError 做错误分类。
        // LastStatus=0 表示请求未达服务器（网络层失败/DNS/超时）；LastBizCode=0 表示
        // 无业务码（成功也是 0）。每次 HttpJson 出入都重置/更新，避免读到上一轮的旧值
        public static int LastStatus = 0;
        public static int LastBizCode = 0;

        static FeishuApi() { try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { } } // TLS 1.2

        private static string HttpJson(string url, string method, string body, string token, out int status)
        {
            status = 0;
            LastError = "";
            LastStatus = 0;   // F3
            LastBizCode = 0;  // F3
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = method;
                req.ContentType = "application/json; charset=utf-8";
                req.UserAgent = "ChinaClock/1.0";
                req.Timeout = 15000;
                req.ReadWriteTimeout = 15000;
                if (!string.IsNullOrEmpty(token)) req.Headers["Authorization"] = "Bearer " + token;
                if (body != null)
                {
                    byte[] bs = Encoding.UTF8.GetBytes(body);
                    req.ContentLength = bs.Length;
                    using (Stream st = req.GetRequestStream()) st.Write(bs, 0, bs.Length);
                }
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    status = (int)resp.StatusCode;
                    LastStatus = status;
                    string text = sr.ReadToEnd();
                    LastBizCode = PeekBizCode(text);
                    return text;
                }
            }
            catch (WebException ex)
            {
                HttpWebResponse er = ex.Response as HttpWebResponse;
                if (er != null)
                {
                    status = (int)er.StatusCode;
                    LastStatus = status;
                    using (StreamReader sr = new StreamReader(er.GetResponseStream(), Encoding.UTF8)) LastError = sr.ReadToEnd();
                    LastBizCode = PeekBizCode(LastError);
                }
                else LastError = ex.Message;
                return null;
            }
            catch (Exception ex) { LastError = ex.Message; return null; }
        }

        // F3：从响应体顶层取飞书业务码（失败码>0；解析不出=0，后续靠文本分类兜底）。
        // 成功响应 code=0，不影响 LastBizCode 维持 0
        private static int PeekBizCode(string respBody)
        {
            try
            {
                Dictionary<string, object> d = Json.Obj(Json.Parse(respBody));
                if (d == null) return 0;
                double c = Json.Num(d, "code", 0);
                return c > 0 ? (int)c : 0;
            }
            catch { return 0; }
        }

        // 飞书业务错误码 → 人类可读（权限缺失附引导）
        private static string Describe(Dictionary<string, object> d, string where)
        {
            int code = (int)Json.Num(d, "code", -1);
            string msg = Json.Str(d, "msg");
            string s = where + "失败：" + (code >= 0 ? "[" + code + "] " : "") +
                (msg != null && msg.Length > 0 ? msg : (LastError.Length > 0 ? LastError : "网络错误"));
            if (msg != null && (msg.IndexOf("permission", StringComparison.OrdinalIgnoreCase) >= 0
                || msg.IndexOf("scope", StringComparison.OrdinalIgnoreCase) >= 0
                || msg.IndexOf("权限") >= 0))
                s += "\n缺少 API 权限：开发者后台 → 权限管理，开通权限清单后重试";
            return s;
        }

        // tenant_access_token（应用身份）。2h 有效，本地缓存留 5 分钟余量；
        // 换 token 无需任何用户交互。失败返回 null 并置 LastError
        public static string GetToken(bool force)
        {
            lock (_lock)
            {
                if (!force && _token.Length > 0 && DateTime.Now < _tokenExp) return _token;
            }
            // F4a：统一走 GetTokenWith——缓存未命中时按 Settings 凭据鉴权，
            // 行为与旧实现一致（--feishu-nettest 等入口不受影响）
            return GetTokenWith(Settings.FeishuAppId, Settings.FeishuSecret);
        }

        // F4a：不依赖 Settings 的鉴权入口——Connect 先用候选凭据验证、成功后才落盘，
        // 杜绝"Secret 打错却覆盖了本来正确的凭据"。成功时刷新共享 token 缓存：
        // Connect 后续的建表/补字段调用经 GetToken(false) 直接复用该 token，
        // 不会读到尚未落盘的 Settings 凭据。失败返回 null 并置 LastError/LastStatus/LastBizCode
        public static string GetTokenWith(string appId, string secretPlain)
        {
            lock (_lock)
            {
                if (string.IsNullOrEmpty(appId) || string.IsNullOrEmpty(secretPlain))
                {
                    LastError = "未填写应用凭据";
                    LastStatus = 0;
                    LastBizCode = 0;
                    return null;
                }
                int status;
                string body = "{\"app_id\":" + Json.Encode(appId) +
                    ",\"app_secret\":" + Json.Encode(secretPlain) + "}";
                string resp = HttpJson("https://open.feishu.cn/open-apis/auth/v3/tenant_access_token/internal",
                    "POST", body, null, out status);
                Dictionary<string, object> d = Json.Obj(Json.Parse(resp));
                if (d == null) { if (LastError.Length == 0) LastError = "网络错误"; return null; }
                string tk = Json.Str(d, "tenant_access_token");
                if (string.IsNullOrEmpty(tk)) { LastError = Describe(d, "鉴权"); return null; }
                _token = tk;
                double exp = Json.Num(d, "expire", 7200);
                if (exp < 600) exp = 600;
                _tokenExp = DateTime.Now.AddSeconds(exp - 300);
                return _token;
            }
        }

        // R4：主动失效共享 token 缓存。Connect 用候选凭据鉴权成功后若后续步骤失败
        //（补字段权限报错/换 App ID 重连后放弃等），Settings 仍是旧凭据而缓存里是
        // 候选应用的 token——不失效则后台 MaybePoll 最长 2 小时拿错 token 访问
        // 旧表，报出误导性错误。失败即调用（Connect 用 try/finally 保证）
        public static void InvalidateToken()
        {
            lock (_lock)
            {
                _token = "";
                _tokenExp = DateTime.MinValue;
            }
        }

        // R4：进程内是否存在有效 token 缓存（自测/诊断用）
        internal static bool HasCachedToken
        {
            get { lock (_lock) { return _token.Length > 0 && DateTime.Now < _tokenExp; } }
        }

        private static bool CodeOk(Dictionary<string, object> d) { return d != null && (int)Json.Num(d, "code", -1) == 0; }

        // 创建共享日历（应用身份，要求应用已添加「机器人」能力）→ calendar_id。
        // 真实响应包裹在 data.calendar 下（文档口径）：{"code":0,"data":{"calendar":{"calendar_id":..}}}
        public static string CalCreate(string name)
        {
            string tk = GetToken(false);
            if (tk == null) return null;
            int st;
            string resp = HttpJson("https://open.feishu.cn/open-apis/calendar/v4/calendars", "POST",
                "{\"summary\":" + Json.Encode(name) + ",\"permissions\":\"private\"}", tk, out st);
            var d = Json.Obj(Json.Parse(resp));
            var data = d != null ? Json.Obj(Json.Val(d, "data")) : null;
            var cal = data != null ? Json.Obj(Json.Val(data, "calendar")) : null;
            string calId = cal != null ? Json.Str(cal, "calendar_id") : null;
            if (string.IsNullOrEmpty(calId) && data != null) calId = Json.Str(data, "calendar_id"); // 兼容无包裹差异
            if (string.IsNullOrEmpty(calId))
            {
                LastError = Describe(d, "创建日历");
                // code=0 却取不到字段 → 响应结构与预期不符，附原始片段便于定位
                if (d != null && (int)Json.Num(d, "code", -1) == 0)
                    LastError += "\n（响应结构与预期不符，原始内容：" + Truncate(resp, 200) + "）";
                return null;
            }
            return calId;
        }

        private static string Truncate(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= n ? s : s.Substring(0, n) + "…";
        }

        // 把用户加为日历成员（writer=编辑者，手机端可直接增删改日程）。
        // 重复授权（成员已存在）按成功处理——Repair 的 best-effort 重授权不误报
        public static bool CalAclAdd(string calId, string openId)
        {
            string tk = GetToken(false);
            if (tk == null) return false;
            int st;
            string body = "{\"role\":\"writer\",\"scope\":{\"type\":\"user\",\"user_id\":" + Json.Encode(openId) + "}}";
            string resp = HttpJson("https://open.feishu.cn/open-apis/calendar/v4/calendars/" + calId +
                "/acls?user_id_type=open_id", "POST", body, tk, out st);
            if (CodeOk(Json.Obj(Json.Parse(resp)))) return true;
            string low = (LastError ?? "").ToLowerInvariant();
            if (low.Contains("exist") || low.Contains("already") || low.Contains("重复") || low.Contains("已存在"))
                return true;
            LastError = Describe(Json.Obj(Json.Parse(resp)), "日历授权");
            return false;
        }

        // 在日历上创建日程（body 由映射层 FeishuCalMap.LineToEventBody 拼好）→ event_id。
        // idemKey 幂等键（32-128 字符）：重试/状态丢失重推不会产生重复事件
        public static string EventCreate(string calId, string body, string idemKey)
        {
            string tk = GetToken(false);
            if (tk == null) return null;
            int st;
            string resp = HttpJson("https://open.feishu.cn/open-apis/calendar/v4/calendars/" + calId +
                "/events?idempotency_key=" + Uri.EscapeDataString(idemKey), "POST", body, tk, out st);
            var d = Json.Obj(Json.Parse(resp));
            var data = d != null ? Json.Obj(Json.Val(d, "data")) : null;
            var ev = data != null ? Json.Obj(Json.Val(data, "event")) : null;
            string evId = ev != null ? Json.Str(ev, "event_id") : null;
            if (string.IsNullOrEmpty(evId))
            {
                LastError = Describe(d, "创建日程");
                if (d != null && (int)Json.Num(d, "code", -1) == 0)
                    LastError += "\n（响应结构与预期不符，原始内容：" + Truncate(resp, 200) + "）";
                return null;
            }
            return evId;
        }

        // 更新日程（body 只含要改的字段；本地编辑同标题行判为编辑时使用，保住事件身份）
        public static bool EventPatch(string calId, string eventId, string body)
        {
            string tk = GetToken(false);
            if (tk == null) return false;
            int st;
            string resp = HttpJson("https://open.feishu.cn/open-apis/calendar/v4/calendars/" + calId +
                "/events/" + eventId, "PATCH", body, tk, out st);
            if (CodeOk(Json.Obj(Json.Parse(resp)))) return true;
            LastError = Describe(Json.Obj(Json.Parse(resp)), "更新日程");
            return false;
        }

        // 删除日程。目标已不存在（event/calendar 级 404 族）按成功处理——删除天然幂等，
        // 重试与状态丢失重推都不会卡死
        public static bool EventDelete(string calId, string eventId)
        {
            string tk = GetToken(false);
            if (tk == null) return false;
            int st;
            string resp = HttpJson("https://open.feishu.cn/open-apis/calendar/v4/calendars/" + calId +
                "/events/" + eventId, "DELETE", null, tk, out st);
            if (CodeOk(Json.Obj(Json.Parse(resp)))) return true;
            int code = (int)Json.Num(Json.Obj(Json.Parse(resp)), "code", -1);
            if (code == 193001 || code == 193003 || code == 191000 || code == 191003) return true;
            LastError = Describe(Json.Obj(Json.Parse(resp)), "删除日程");
            return false;
        }

        // 全量拉取日历日程（固定大窗口 + 分页）。文档口径：不传时间窗口时"一次性返回、
        // 不分页、受 page_size 截断"——截断被对账误读为批量删除会触发误删，因此固定
        // 1970–2100 窗口强制走分页（重复游标/空游标/页数上限保护与旧 RecordsLoad 同构）
        public static bool EventsList(string calId, List<string> ids, List<Dictionary<string, object>> events)
        {
            ids.Clear();
            events.Clear();
            string tk = GetToken(false);
            if (tk == null) return false;
            string pageToken = null;
            var seenTokens = new HashSet<string>();
            const int MaxPages = 100; // 500/页 × 100 = 5 万条封顶，防游标异常时的无限循环
            int pages = 0;
            while (true)
            {
                string url = "https://open.feishu.cn/open-apis/calendar/v4/calendars/" + calId +
                    "/events?page_size=500&start_time=0&end_time=4102444800" +
                    (pageToken != null ? "&page_token=" + Uri.EscapeDataString(pageToken) : "");
                int st;
                string resp = HttpJson(url, "GET", null, tk, out st);
                var d = Json.Obj(Json.Parse(resp));
                var data = d != null ? Json.Obj(Json.Val(d, "data")) : null;
                if (!CodeOk(d) || data == null) { LastError = Describe(d, "读取日历日程"); return false; }
                List<object> items = Json.Arr(Json.Val(data, "items"));
                if (items != null)
                    foreach (object o in items)
                    {
                        var ev = Json.Obj(o);
                        if (ev == null) continue;
                        string eid = Json.Str(ev, "event_id");
                        if (string.IsNullOrEmpty(eid)) continue;
                        ids.Add(eid);
                        events.Add(ev);
                    }
                if (!(Json.Val(data, "has_more") is bool) || !(bool)Json.Val(data, "has_more")) break;
                pageToken = Json.Str(data, "page_token");
                if (string.IsNullOrEmpty(pageToken)) { LastError = "日历分页返回空 page_token，已中止读取以防空转"; return false; }
                if (!seenTokens.Add(pageToken)) { LastError = "日历分页游标重复，已中止读取"; return false; }
                if (++pages >= MaxPages) { LastError = "日历日程超过 " + MaxPages + " 页，超出同步能力上限"; return false; }
            }
            return true;
        }

        // 日历可读性探测（Connect 复用/Repair 检查）。失败原因在 LastError
        public static bool CalProbe(string calId)
        {
            List<string> ids = new List<string>();
            List<Dictionary<string, object>> evs = new List<Dictionary<string, object>>();
            return EventsList(calId, ids, evs);
        }

        // 手机号 → open_id（租户内查找；个人版租户即本人）。未匹配返回 null 并置 LastError
        public static string UserIdByMobile(string mobile)
        {
            string tk = GetToken(false);
            if (tk == null) return null;
            int st;
            string body = "{\"mobiles\":[" + Json.Encode((mobile ?? "").Trim()) + "]}";
            string resp = HttpJson("https://open.feishu.cn/open-apis/contact/v3/users/batch_get_id?user_id_type=open_id",
                "POST", body, tk, out st);
            var d = Json.Obj(Json.Parse(resp));
            if (!CodeOk(d)) { LastError = Describe(d, "查找用户"); return null; }
            var data = Json.Obj(Json.Val(d, "data"));
            List<object> userList = data != null ? Json.Arr(Json.Val(data, "user_list")) : null;
            if (userList != null)
                foreach (object o in userList)
                {
                    var u = Json.Obj(o);
                    string uid = u != null ? Json.Str(u, "user_id") : null;
                    if (!string.IsNullOrEmpty(uid)) return uid;
                }
            LastError = "手机号未匹配到当前租户的用户（个人版请填写注册飞书时使用的手机号）";
            return null;
        }

        // C1：幂等键 = SHA256(日历+规范形行) hex（67 字符，满足飞书 32–128 要求）。
        // 同一行重试/状态丢失重推得到同一键 → 服务端去重，不产生重复事件
        public static string IdemKey(string calId, string line)
        {
            try
            {
                using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
                {
                    byte[] b = sha.ComputeHash(Encoding.UTF8.GetBytes((calId ?? "") + "|" + (line ?? "")));
                    var sb = new StringBuilder(b.Length * 2 + 3);
                    sb.Append("tk-");
                    foreach (byte x in b) sb.Append(x.ToString("x2", CultureInfo.InvariantCulture));
                    return sb.ToString();
                }
            }
            catch { return "tk-" + Guid.NewGuid().ToString("N"); } // 兜底：随机键（仅失去重试幂等性）
        }
    }
}
