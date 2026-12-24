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

        // C1：Windows 时区 Id → IANA 时区 Id（含跟随系统时区）。
        // 事件的 timezone 字段影响客户端展示与 FREQ=YEARLY 重复锚定日；未知 Id
        // 回退 Asia/Shanghai（默认主时区）
        public static string IanaTz(string windowsId)
        {
            windowsId = (windowsId ?? "").Trim();
            switch (windowsId)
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
                case "Russian Standard Time": return "Europe/Moscow";
                case "Russia Time Zone 3": return "Europe/Samara";
                default:
                    string mapped = ICalendarZones.IanaId(windowsId);
                    return mapped == windowsId ? "Asia/Shanghai" : mapped;
            }
        }

        private static string _token = "";
        private static string _tokenCredentials = "";
        private static DateTime _tokenExpiresUtc = DateTime.MinValue;
        private const int MaxResponseBytes = 8 * 1024 * 1024;
        private const int MaxErrorBytes = 64 * 1024;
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
                req.AllowAutoRedirect = false;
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
                using (Stream input = resp.GetResponseStream())
                {
                    status = (int)resp.StatusCode;
                    LastStatus = status;
                    string text = Json.ReadLimited(input, MaxResponseBytes);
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
                    try
                    {
                        using (er)
                        using (Stream input = er.GetResponseStream())
                        {
                            string error = Json.ReadLimited(input, MaxErrorBytes);
                            LastBizCode = PeekBizCode(error);
                            string message = Json.Str(Json.Obj(Json.Parse(error)), "msg");
                            LastError = string.IsNullOrWhiteSpace(message) ? "飞书请求失败，HTTP " + status
                                : FeishuSync.OneLineLimit(message, 320);
                        }
                    }
                    catch (Exception)
                    {
                        // An incomplete error body cannot establish deletion of a calendar or event.
                        LastStatus = status = LastBizCode = 0;
                        LastError = "飞书错误响应无法完整读取，请稍后重试。";
                    }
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
                return c > 0 && c <= int.MaxValue && c == Math.Truncate(c) ? (int)c : 0;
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
            string appId, secret;
            lock (CalendarSync.SelectionGate)
            {
                appId = Settings.FeishuAppId;
                secret = Settings.FeishuSecret;
            }
            string credentials = CalendarSyncState.Fingerprint(new[] { appId, secret });
            lock (_lock)
            {
                if (!force && _tokenCredentials == credentials && _token.Length > 0 && DateTime.UtcNow < _tokenExpiresUtc)
                    return _token;
                return GetTokenWith(appId, secret);
            }
        }

        // Connect uses the candidate token explicitly until the credentials are saved.
        // Ordinary requests reuse a token only for its app and secret version.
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
                _tokenCredentials = CalendarSyncState.Fingerprint(new[] { appId, secretPlain });
                double exp = Json.Num(d, "expire", 7200);
                _tokenExpiresUtc = DateTime.UtcNow.AddSeconds(Math.Max(0, Math.Min(exp, 7200) - 300));
                return _token;
            }
        }

        // 连接未完成时清理候选应用的令牌，后续同步按已保存的凭据重新鉴权。
        public static void InvalidateToken()
        {
            lock (_lock)
            {
                _token = "";
                _tokenCredentials = "";
                _tokenExpiresUtc = DateTime.MinValue;
            }
        }

        // R4：进程内是否存在有效 token 缓存（自测/诊断用）
        internal static bool HasCachedToken
        {
            get { lock (_lock) { return _token.Length > 0 && DateTime.UtcNow < _tokenExpiresUtc; } }
        }

        private static bool CodeOk(Dictionary<string, object> d) { return d != null && (int)Json.Num(d, "code", -1) == 0; }

        // 创建共享日历（应用身份，要求应用已添加「机器人」能力）→ calendar_id。
        // 真实响应包裹在 data.calendar 下（文档口径）：{"code":0,"data":{"calendar":{"calendar_id":..}}}
        public static string CalCreate(string name, string candidateToken = null)
        {
            string tk = candidateToken ?? GetToken(false);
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
                if (d != null && (int)Json.Num(d, "code", -1) == 0)
                    LastError = "创建日历失败，响应缺少日历 ID。";
                return null;
            }
            return calId;
        }

        // 把用户加为日历成员（writer=编辑者，手机端可直接增删改日程）。
        // 重复授权（成员已存在）按成功处理——Repair 的 best-effort 重授权不误报
        public static bool CalAclAdd(string calId, string openId, string candidateToken = null)
        {
            string tk = candidateToken ?? GetToken(false);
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
            string resp = HttpJson(EventCollection(calId) + "?idempotency_key=" + Uri.EscapeDataString(idemKey),
                "POST", body, tk, out st);
            var d = Json.Obj(Json.Parse(resp));
            var data = d != null ? Json.Obj(Json.Val(d, "data")) : null;
            var ev = data != null ? Json.Obj(Json.Val(data, "event")) : null;
            string evId = ev != null ? Json.Str(ev, "event_id") : null;
            if (!CodeOk(d) || !ValidEventId(evId))
            {
                LastError = Describe(d, "创建日程");
                if (d != null && (int)Json.Num(d, "code", -1) == 0)
                    LastError += "（响应缺少日程 ID）";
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
            string resp = HttpJson(EventResource(calId, eventId), "PATCH", body, tk, out st);
            if (CodeOk(Json.Obj(Json.Parse(resp)))) return true;
            LastError = Describe(Json.Obj(Json.Parse(resp)), "更新日程");
            return false;
        }

        // 只把日程级的已删除响应视为幂等成功。日历级错误需要重新确认日历。
        public static bool EventDelete(string calId, string eventId)
        {
            string tk = GetToken(false);
            if (tk == null) return false;
            int st;
            string resp = HttpJson(EventResource(calId, eventId), "DELETE", null, tk, out st);
            var response = Json.Obj(Json.Parse(resp));
            if (CodeOk(response) || IsEventGone(LastBizCode)) return true;
            LastError = Describe(response, "删除日程");
            return false;
        }

        private static string EventCollection(string calId)
        {
            return "https://open.feishu.cn/open-apis/calendar/v4/calendars/" + Uri.EscapeDataString(calId) + "/events";
        }

        private static string EventResource(string calId, string eventId)
        {
            return EventCollection(calId) + "/" + Uri.EscapeDataString(eventId);
        }

        internal static string EventPageUrl(string calId, string token)
        {
            return EventCollection(calId) + "?page_size=500&anchor_time=1" +
                (token == null ? "" : "&page_token=" + Uri.EscapeDataString(token));
        }

        internal static bool IsEventGone(int businessCode)
        {
            return businessCode == 193001 || businessCode == 193003;
        }

        // An absent list item can be outside the anchor's scope. Only this resource lookup
        // can confirm its deletion. Calendar-level 404 and permission failures stop the round.
        internal static bool TryGetEvent(string calId, string eventId, out Dictionary<string, object> evt)
        {
            evt = null;
            string token = GetToken(false);
            if (token == null) return false;
            int status;
            string response = HttpJson(EventResource(calId, eventId), "GET", null, token, out status);
            var envelope = Json.Obj(Json.Parse(response));
            if (!ReadEventLookup(envelope, LastBizCode, eventId, out evt))
            {
                LastError = Describe(envelope, "核对远端日程");
                return false;
            }
            return true;
        }

        internal static bool ReadEventLookup(Dictionary<string, object> envelope, int businessCode, string eventId,
            out Dictionary<string, object> evt)
        {
            evt = null;
            if (IsEventGone(businessCode)) return true;
            var found = Json.Obj(Json.Val(Json.Obj(Json.Val(envelope, "data")), "event"));
            if (Json.Num(envelope, "code", -1) != 0 || Json.Str(found, "event_id") != eventId) return false;
            evt = found;
            return true;
        }

        internal static bool TryCheckNoInvitees(string calId, string eventId, out bool safe)
        {
            safe = false;
            string token = GetToken(false);
            if (token == null) return false;
            int status;
            string response = HttpJson(EventResource(calId, eventId) + "/attendees?page_size=10", "GET", null, token, out status);
            var d = Json.Obj(Json.Parse(response));
            if (ReadInviteeProtection(d, out safe, LastBizCode)) return true;
            LastError = Describe(d, "核对日程参与人");
            return false;
        }

        internal static bool ReadInviteeProtection(Dictionary<string, object> d, out bool safe, int businessCode = 0)
        {
            safe = false;
            // Being unable to inspect this event's attendees protects that event.
            // A resource GET still has to confirm that it exists and has not changed.
            if (businessCode == 194001 || businessCode == 193002 || IsEventGone(businessCode)) return true;
            var data = Json.Obj(Json.Val(d, "data"));
            var attendees = Json.Arr(Json.Val(data, "items"));
            object more = Json.Val(data, "has_more");
            if (Json.Num(d, "code", -1) != 0 || attendees == null || !(more is bool)) return false;
            // An additional page or missing organizer flag is sufficient to protect the event.
            if ((bool)more || attendees.Count > 1) return true;
            safe = attendees.Count == 0 || object.Equals(Json.Val(Json.Obj(attendees[0]), "is_organizer"), true);
            return true;
        }

        // anchor_time enables paging. start_time/end_time return a capped one-shot list.
        // https://open.feishu.cn/document/server-docs/calendar-v4/calendar-event/list
        public static bool EventsList(string calId, List<string> ids, List<Dictionary<string, object>> events,
            string candidateToken = null)
        {
            ids.Clear();
            events.Clear();
            string tk = candidateToken ?? GetToken(false);
            if (tk == null) return false;
            string problem;
            bool complete = ReadEventPages(delegate(string pageToken)
            {
                int status;
                return HttpJson(EventPageUrl(calId, pageToken), "GET", null, tk, out status);
            }, ids, events, out problem);
            if (!complete) LastError = problem ?? Describe(null, "读取日历日程");
            return complete;
        }

        internal static bool ReadEventPages(Func<string, string> fetch, List<string> ids,
            List<Dictionary<string, object>> events, out string problem)
        {
            ids.Clear();
            events.Clear();
            problem = null;
            string pageToken = null;
            var seenTokens = new HashSet<string>(StringComparer.Ordinal);
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var collectedIds = new List<string>();
            var collectedEvents = new List<Dictionary<string, object>>();
            const int MaxPages = 100;
            for (int page = 0; page < MaxPages; page++)
            {
                string response = fetch(pageToken);
                if (response == null) return false;
                var d = Json.Obj(Json.Parse(response));
                if (Json.Num(d, "code", -1) != 0) { problem = Describe(d, "读取日历日程"); return false; }
                var data = Json.Obj(Json.Val(d, "data"));
                List<object> items = Json.Arr(Json.Val(data, "items"));
                object more = Json.Val(data, "has_more");
                if (items == null || !(more is bool))
                {
                    problem = "飞书日历返回缺少日程列表或明确的分页状态，已暂停同步。";
                    return false;
                }
                foreach (object o in items)
                {
                    var ev = Json.Obj(o);
                    string eid = Json.Str(ev, "event_id");
                    if (!ValidEventId(eid) || !seenIds.Add(eid))
                    {
                        problem = "飞书日历返回无效或重复的日程 ID，已暂停同步。";
                        return false;
                    }
                    collectedIds.Add(eid);
                    collectedEvents.Add(ev);
                }
                if (!(bool)more)
                {
                    ids.AddRange(collectedIds);
                    events.AddRange(collectedEvents);
                    return true;
                }
                pageToken = Json.Str(data, "page_token");
                if (string.IsNullOrWhiteSpace(pageToken) || pageToken.Length > 4096 || !seenTokens.Add(pageToken))
                {
                    problem = "飞书日历返回无效或重复的分页游标，已暂停同步。";
                    return false;
                }
            }
            problem = "飞书日历分页超出 " + MaxPages + " 页，已暂停同步。";
            return false;
        }

        private static bool ValidEventId(string id)
        {
            return !string.IsNullOrWhiteSpace(id) && id.Length <= 1024 && id.Trim() == id && id.IndexOfAny(new[] { '\r', '\n', '\t' }) < 0;
        }

        // 日历可读性探测（Connect 复用/Repair 检查）。失败原因在 LastError
        public static bool CalProbe(string calId, string candidateToken = null)
        {
            List<string> ids = new List<string>();
            List<Dictionary<string, object>> evs = new List<Dictionary<string, object>>();
            return EventsList(calId, ids, evs, candidateToken);
        }

        // 手机号 → open_id（租户内查找；个人版租户即本人）。未匹配返回 null 并置 LastError
        public static string UserIdByMobile(string mobile, string candidateToken = null)
        {
            string tk = candidateToken ?? GetToken(false);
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
