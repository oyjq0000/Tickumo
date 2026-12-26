using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ChinaClock
{
    internal sealed class CalDavException : Exception
    {
        public readonly int StatusCode;

        public CalDavException(int statusCode, string message, Exception inner = null)
            : base(message, inner)
        {
            StatusCode = statusCode;
        }
    }

    internal sealed class CalDavCalendar
    {
        public string Url;
        public string Name;
        public bool CanWrite;

        public override string ToString() { return Name; }
    }

    internal sealed class CalDavResource
    {
        public string Href;
        public string ETag;
        public string Body;
    }

    internal sealed class CalDavClient
    {
        private static readonly XNamespace Dav = "DAV:";
        private static readonly XNamespace Cal = "urn:ietf:params:xml:ns:caldav";
        private static readonly Regex AppleShard = new Regex(@"\Ap[0-9]+-caldav\.icloud\.com\z", RegexOptions.CultureInvariant);
        private const int TimeoutMs = 15000;
        private const long XmlCharacterLimit = 32L * 1024 * 1024;
        private const string XmlType = "application/xml; charset=utf-8";
        private const string CalendarType = "text/calendar; charset=utf-8";

        private readonly Uri _endpoint;
        private readonly string _authorization;
        private Uri _calendarHome;

        public CalDavClient(string endpoint, string username, string password)
        {
            Uri uri;
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out uri) || !ValidUrl(uri))
                throw new CalDavException(0, "请输入 HTTPS CalDAV 地址（测试可使用本机回环 HTTP）。");
            if (string.IsNullOrWhiteSpace(username) || username.IndexOf(':') >= 0 || string.IsNullOrEmpty(password))
                throw new CalDavException(0, "请输入有效的 CalDAV 账号和密码。");
            _endpoint = uri;
            _authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(username + ":" + password));
        }

        public List<CalDavCalendar> Discover()
        {
            _calendarHome = null;
            try { return DiscoverFrom(_endpoint); }
            catch (CalDavException first)
            {
                // Reverse proxies often serve an ordinary HTML site at the origin. Try the
                // standard discovery path when the supplied path did not expose a DAV service.
                Uri wellKnown = new Uri(_endpoint, "/.well-known/caldav");
                if (SameLocation(_endpoint, wellKnown) || !TryWellKnown(first.StatusCode)) throw;
                try { return DiscoverFrom(wellKnown); }
                catch (CalDavException second)
                {
                    if (first.StatusCode == 401 && second.StatusCode != 401) throw first;
                    throw;
                }
            }
        }

        private static bool TryWellKnown(int status)
        {
            return status == 200 || status == 401 || status == 403 || status == 404 || status == 405 || status == 501;
        }

        private List<CalDavCalendar> DiscoverFrom(Uri endpoint)
        {
            DavReply reply = Find(endpoint, 0, Dav + "resourcetype", Dav + "displayname",
                Dav + "current-user-principal", Cal + "calendar-home-set", Cal + "supported-calendar-component-set",
                Dav + "current-user-privilege-set");
            DavRow service = SingleRow(reply);
            CalDavCalendar direct = CalendarFrom(service);
            if (direct != null) return new List<CalDavCalendar> { direct };

            Uri home = PropertyHref(service, Cal + "calendar-home-set");
            if (home == null)
            {
                XElement principalProperty;
                if (service.Properties.TryGetValue(Dav + "current-user-principal", out principalProperty) &&
                    principalProperty.Element(Dav + "unauthenticated") != null)
                    throw StatusError(401);
                Uri principal = PropertyHref(service, Dav + "current-user-principal");
                if (principal != null && !SameLocation(service.Href, principal))
                    home = PropertyHref(SingleRow(Find(principal, 0, Cal + "calendar-home-set")), Cal + "calendar-home-set");
            }
            if (home == null)
            {
                // A manually supplied home collection may omit principal/home metadata.
                XElement kind;
                if (service.Properties.TryGetValue(Dav + "resourcetype", out kind) && kind.Element(Dav + "collection") != null)
                    home = service.Href;
                else
                    throw new CalDavException(404, "未找到 CalDAV 日历目录，请检查服务地址或填写日历的完整 CalDAV 地址。");
            }

            reply = Find(AsCollection(home), 1, Dav + "resourcetype", Dav + "displayname",
                Cal + "supported-calendar-component-set", Dav + "current-user-privilege-set");
            var calendars = new List<CalDavCalendar>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (DavRow row in Rows(reply))
            {
                if (SameLocation(reply.Target, row.Href)) continue;
                CalDavCalendar calendar = CalendarFrom(row);
                if (calendar == null) continue;
                EnsureMember(reply.Target, row.Href, true);
                if (!seen.Add(PathKey(row.Href).TrimEnd('/'))) throw InvalidReply("日历链接重复。");
                calendars.Add(calendar);
            }
            _calendarHome = reply.Target;
            return calendars;
        }

        private static CalDavCalendar CalendarFrom(DavRow row)
        {
            XElement kind, components, privileges, displayName;
            if (!row.Properties.TryGetValue(Dav + "resourcetype", out kind) || kind.Element(Cal + "calendar") == null)
                return null;
            if (row.Properties.TryGetValue(Cal + "supported-calendar-component-set", out components))
            {
                bool events = false;
                foreach (XElement item in components.Elements(Cal + "comp"))
                    if (string.Equals((string)item.Attribute("name"), "VEVENT", StringComparison.OrdinalIgnoreCase)) events = true;
                if (!events) return null;
            }
            row.Properties.TryGetValue(Dav + "displayname", out displayName);
            string name = displayName == null ? "" : displayName.Value.Trim();
            return new CalDavCalendar
            {
                Url = AsCollection(row.Href).AbsoluteUri,
                Name = name.Length > 0 ? name : row.Href.AbsolutePath,
                CanWrite = !row.Properties.TryGetValue(Dav + "current-user-privilege-set", out privileges) || CanWrite(privileges)
            };
        }

        private static bool CanWrite(XElement privileges)
        {
            var allowed = new HashSet<XName>();
            foreach (XElement privilege in privileges.Elements(Dav + "privilege"))
                foreach (XElement operation in privilege.Elements()) allowed.Add(operation.Name);
            return allowed.Contains(Dav + "all") || allowed.Contains(Dav + "write") ||
                (allowed.Contains(Dav + "write-content") && allowed.Contains(Dav + "bind") && allowed.Contains(Dav + "unbind"));
        }

        public CalDavCalendar CreateCalendar(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new CalDavException(0, "请输入独立日历的名称。");
            if (_calendarHome == null) Discover();
            if (_calendarHome == null)
                throw new CalDavException(0, "当前地址指向单个日历，请使用账号服务地址发现日历目录。");

            Uri target = new Uri(AsCollection(_calendarHome), "tickumo-" + Guid.NewGuid().ToString("N") + "/");
            var body = new XElement(Cal + "mkcalendar",
                new XElement(Dav + "set", new XElement(Dav + "prop", new XElement(Dav + "displayname", name),
                    EventComponents())));
            Send(target, "MKCALENDAR", -1, XmlType, body.ToString(SaveOptions.DisableFormatting), null, true, false, 201);
            return new CalDavCalendar { Url = target.AbsoluteUri, Name = name, CanWrite = true };
        }

        public List<CalDavResource> ReadAll(string calendarUrl)
        {
            return Read(Absolute(calendarUrl), null);
        }

        public List<CalDavResource> ReadExpanded(string calendarUrl, DateTime fromUtc, DateTime toUtc)
        {
            if (fromUtc.Kind != DateTimeKind.Utc || toUtc.Kind != DateTimeKind.Utc || fromUtc >= toUtc)
                throw new CalDavException(0, "日历订阅时间范围需要有效的 UTC 起止时间。");
            var timeRange = new XElement(Cal + "time-range",
                new XAttribute("start", fromUtc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)),
                new XAttribute("end", toUtc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)));
            return Read(Absolute(calendarUrl), timeRange);
        }

        private List<CalDavResource> Read(Uri calendar, XElement timeRange)
        {
            calendar = AsCollection(calendar);
            var eventFilter = new XElement(Cal + "comp-filter", new XAttribute("name", "VEVENT"), timeRange);
            var calendarData = new XElement(Cal + "calendar-data");
            if (timeRange != null) calendarData.Add(new XElement(Cal + "expand", timeRange.Attributes()));
            var query = new XElement(Cal + "calendar-query",
                new XElement(Dav + "prop", new XElement(Dav + "getetag"), calendarData),
                new XElement(Cal + "filter", new XElement(Cal + "comp-filter", new XAttribute("name", "VCALENDAR"), eventFilter)));
            DavReply reply = Send(calendar, "REPORT", 1, XmlType, query.ToString(SaveOptions.DisableFormatting), null, false, true, 207);
            var result = new List<CalDavResource>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (DavRow row in Rows(reply))
            {
                EnsureMember(calendar, row.Href, false);
                if (!seen.Add(PathKey(row.Href))) throw InvalidReply("事件链接重复。");
                XElement data, tag;
                row.Properties.TryGetValue(Dav + "getetag", out tag);
                if (!row.Properties.TryGetValue(Cal + "calendar-data", out data) || data.HasElements || string.IsNullOrWhiteSpace(data.Value) ||
                    (timeRange == null && (tag == null || string.IsNullOrWhiteSpace(tag.Value))))
                    throw InvalidReply("事件数据或 ETag 不完整。");
                result.Add(new CalDavResource { Href = row.Href.AbsoluteUri, ETag = tag == null ? null : tag.Value.Trim(), Body = data.Value });
            }
            return result;
        }

        public void Create(string calendarUrl, string uid, string body)
        {
            if (string.IsNullOrWhiteSpace(uid) || uid.Length > 200 || uid.IndexOfAny(new[] { '/', '\\', '%' }) >= 0)
                throw new CalDavException(0, "无法以当前 UID 创建 CalDAV 事件。");
            Uri calendar = AsCollection(Absolute(calendarUrl));
            Uri target = new Uri(calendar, Uri.EscapeDataString(uid) + ".ics");
            EnsureMember(calendar, target, false);
            Send(target, "PUT", -1, CalendarType, body, null, true, false, 200, 201, 204);
        }

        public void Update(string calendarUrl, string href, string etag, string body)
        {
            Uri target = Absolute(href);
            EnsureMember(Absolute(calendarUrl), target, false);
            ValidateETag(etag);
            Send(target, "PUT", -1, CalendarType, body, etag, false, false, 200, 204);
        }

        public void Delete(string calendarUrl, string href, string etag)
        {
            Uri target = Absolute(href);
            EnsureMember(Absolute(calendarUrl), target, false);
            ValidateETag(etag);
            Send(target, "DELETE", -1, null, null, etag, false, false, 200, 204);
        }

        public static bool IsStrongETag(string tag)
        {
            if (tag == null || tag.Length < 2 || tag[0] != '"' || tag[tag.Length - 1] != '"') return false;
            for (int i = 1; i < tag.Length - 1; i++)
            {
                char c = tag[i];
                if (c < 0x21 || c == '"' || c == 0x7f || c > 0xff) return false;
            }
            return true;
        }

        private static void ValidateETag(string etag)
        {
            if (!IsStrongETag(etag)) throw new CalDavException(0, "事件缺少可用于并发保护的强 ETag，已停止写入。");
        }

        private static XElement EventComponents()
        {
            return new XElement(Cal + "supported-calendar-component-set", new XElement(Cal + "comp", new XAttribute("name", "VEVENT")));
        }

        private DavReply Find(Uri url, int depth, params XName[] properties)
        {
            var prop = new XElement(Dav + "prop");
            foreach (XName name in properties) prop.Add(new XElement(name));
            return Send(url, "PROPFIND", depth, XmlType,
                new XElement(Dav + "propfind", prop).ToString(SaveOptions.DisableFormatting), null, false, true, 207);
        }

        private sealed class DavReply
        {
            public Uri Target;
            public XElement Xml;
        }

        private sealed class DavRow
        {
            public Uri Href;
            public readonly Dictionary<XName, XElement> Properties = new Dictionary<XName, XElement>();
        }

        private DavRow SingleRow(DavReply reply)
        {
            DavRow answer = null;
            foreach (DavRow row in Rows(reply))
            {
                if (answer != null || !SameLocation(reply.Target, row.Href)) throw InvalidReply("日历目录响应不明确。");
                answer = row;
            }
            if (answer == null) throw InvalidReply("未收到日历目录信息。");
            return answer;
        }

        private IEnumerable<DavRow> Rows(DavReply reply)
        {
            if (reply.Xml == null || reply.Xml.Name != Dav + "multistatus" || reply.Xml.Element(Dav + "error") != null ||
                reply.Xml.Element(Dav + "sync-token") != null)
                throw InvalidReply("未收到完整的 WebDAV 多状态响应。");
            foreach (XElement response in reply.Xml.Elements(Dav + "response"))
            {
                XElement href = response.Element(Dav + "href");
                if (href == null || href.NextNode != null && HasNextHref(href)) throw InvalidReply("缺少唯一的资源链接。");
                var row = new DavRow { Href = Resolve(reply.Target, href.Value) };
                XElement resourceStatus = response.Element(Dav + "status");
                bool hasStatus = resourceStatus != null;
                if (hasStatus) ExpectSuccess(ParseStatus(resourceStatus));
                foreach (XElement result in response.Elements(Dav + "propstat"))
                {
                    hasStatus = true;
                    int code = ParseStatus(result.Element(Dav + "status"));
                    if (code == 404) continue; // Optional property is absent on this server.
                    ExpectSuccess(code);
                    XElement properties = result.Element(Dav + "prop");
                    if (properties == null) throw InvalidReply("资源属性缺失。");
                    foreach (XElement property in properties.Elements())
                    {
                        if (row.Properties.ContainsKey(property.Name)) throw InvalidReply("资源属性重复。");
                        row.Properties.Add(property.Name, property);
                    }
                }
                if (!hasStatus || response.Element(Dav + "error") != null) throw InvalidReply("资源状态不完整。");
                yield return row;
            }
        }

        private static bool HasNextHref(XElement href)
        {
            foreach (XElement next in href.ElementsAfterSelf(Dav + "href")) return true;
            return false;
        }

        private static int ParseStatus(XElement status)
        {
            if (status == null) throw InvalidReply("缺少 HTTP 状态行。");
            string[] parts = status.Value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            int code;
            if (parts.Length < 2 || !parts[0].StartsWith("HTTP/", StringComparison.Ordinal) || parts[1].Length != 3 ||
                !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out code))
                throw InvalidReply("HTTP 状态行无效。");
            return code;
        }

        private static void ExpectSuccess(int status)
        {
            if (status < 200 || status >= 300 || status == 206 || status == 207) throw StatusError(status);
        }

        private Uri PropertyHref(DavRow row, XName property)
        {
            XElement value;
            if (!row.Properties.TryGetValue(property, out value)) return null;
            XElement href = value.Element(Dav + "href");
            return href == null ? null : Resolve(AsCollection(row.Href), href.Value);
        }

        private DavReply Send(Uri url, string method, int depth, string type, string body, string etag,
            bool createOnly, bool readXml, params int[] expected)
        {
            byte[] bytes = body == null ? null : Encoding.UTF8.GetBytes(body);
            Uri target = url;
            for (int redirects = 0; redirects <= 5; redirects++)
            {
                CheckTrusted(target);
                try
                {
                    // Same TLS 1.2 compatibility as the existing Feishu and holiday clients.
                    if (target.Scheme == Uri.UriSchemeHttps) ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    var request = (HttpWebRequest)WebRequest.Create(target);
                    request.Method = method;
                    request.AllowAutoRedirect = false;
                    request.Timeout = TimeoutMs;
                    request.ReadWriteTimeout = TimeoutMs;
                    request.UserAgent = "Tickumo CalDAV";
                    request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                    request.Headers[HttpRequestHeader.Authorization] = _authorization;
                    if (target.IsLoopback) request.Proxy = null;
                    if (depth >= 0) request.Headers["Depth"] = depth.ToString(CultureInfo.InvariantCulture);
                    if (etag != null) request.Headers[HttpRequestHeader.IfMatch] = etag;
                    if (createOnly) request.Headers[HttpRequestHeader.IfNoneMatch] = "*";
                    if (readXml) request.Accept = "application/xml, text/xml";
                    if (bytes != null)
                    {
                        request.ContentType = type;
                        request.ContentLength = bytes.Length;
                        using (Stream upload = request.GetRequestStream()) upload.Write(bytes, 0, bytes.Length);
                    }

                    using (HttpWebResponse response = GetResponse(request))
                    {
                        int status = (int)response.StatusCode;
                        if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308)
                        {
                            if (!readXml) throw new CalDavException(status, "CalDAV 写入地址已重定向，请重新发现并选择日历。");
                            target = Resolve(target, response.Headers[HttpResponseHeader.Location]);
                            if (method == "REPORT" && !SameLocation(url, target))
                                throw new CalDavException(status, "CalDAV 日历地址已变更，请重新发现并选择日历。");
                            continue;
                        }
                        if (Array.IndexOf(expected, status) < 0) throw StatusError(status);
                        if (!readXml) return new DavReply { Target = target };
                        if (response.Headers[HttpResponseHeader.ContentRange] != null ||
                            Regex.IsMatch(response.Headers["Link"] ?? "", @"\brel\s*=\s*""?next\b", RegexOptions.IgnoreCase))
                            throw InvalidReply("服务器返回了未完成的分页结果。");
                        using (Stream stream = response.GetResponseStream())
                        using (XmlReader reader = XmlReader.Create(stream, new XmlReaderSettings
                        {
                            DtdProcessing = DtdProcessing.Prohibit,
                            XmlResolver = null,
                            MaxCharactersInDocument = XmlCharacterLimit
                        }))
                            return new DavReply { Target = target, Xml = XDocument.Load(reader).Root };
                    }
                }
                catch (WebException ex)
                {
                    using (var response = ex.Response as HttpWebResponse)
                    {
                        if (response != null) throw StatusError((int)response.StatusCode);
                    }
                    if (ex.Status == WebExceptionStatus.TrustFailure || ex.Status == WebExceptionStatus.SecureChannelFailure)
                        throw new CalDavException(0, "CalDAV HTTPS 证书或 TLS 连接验证失败。", ex);
                    throw new CalDavException(0, "CalDAV 网络连接失败或超时，请检查网络后重试。", ex);
                }
                catch (IOException ex) { throw new CalDavException(0, "CalDAV 连接中断或超时，请重试。", ex); }
                catch (XmlException ex) { throw new CalDavException(0, "CalDAV XML 响应无效、不完整或超出大小限制。", ex); }
            }
            throw new CalDavException(0, "CalDAV 地址重定向次数过多。");
        }

        private static HttpWebResponse GetResponse(HttpWebRequest request)
        {
            try { return (HttpWebResponse)request.GetResponse(); }
            catch (WebException ex)
            {
                var response = ex.Response as HttpWebResponse;
                if (response != null) return response;
                throw;
            }
        }

        private static CalDavException StatusError(int status)
        {
            switch (status)
            {
                case 401: return new CalDavException(status, "CalDAV 认证失败，请检查账号及应用专用密码。");
                case 403: return new CalDavException(status, "CalDAV 无权执行此操作，或服务器拒绝了日历请求（HTTP 403）。");
                case 404: return new CalDavException(status, "CalDAV 服务、日历或事件不存在（HTTP 404）。");
                case 409: return new CalDavException(status, "CalDAV 发生冲突，请重新同步后重试（HTTP 409）。");
                case 412: return new CalDavException(status, "CalDAV 事件已在远端变化，请重新同步（HTTP 412）。");
                case 429: return new CalDavException(status, "CalDAV 请求过于频繁，请稍后重试（HTTP 429）。");
                case 507: return new CalDavException(status, "CalDAV 响应超过服务器限制，已停止此轮同步（HTTP 507）。");
                default: return new CalDavException(status, "CalDAV 服务器返回意外的 HTTP 状态 " + status.ToString(CultureInfo.InvariantCulture) + "。");
            }
        }

        private static CalDavException InvalidReply(string detail)
        {
            return new CalDavException(0, "CalDAV 响应无效或不完整。" + detail);
        }

        private Uri Absolute(string value)
        {
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri)) throw InvalidReply("资源地址无效。");
            CheckTrusted(uri);
            return uri;
        }

        private Uri Resolve(Uri origin, string value)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(origin, value.Trim(), out uri))
                throw InvalidReply("资源链接或重定向地址无效。");
            CheckTrusted(uri);
            return uri;
        }

        private void CheckTrusted(Uri uri)
        {
            if (!ValidUrl(uri) || !SameService(_endpoint, uri))
                throw new CalDavException(0, "CalDAV 链接跳出已配置的服务范围，已停止请求。");
        }

        private static bool ValidUrl(Uri uri)
        {
            if (uri == null || !uri.IsAbsoluteUri || !string.IsNullOrEmpty(uri.UserInfo) ||
                !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
                (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))) return false;
            foreach (string part in uri.AbsolutePath.Split('/'))
            {
                string segment = Uri.UnescapeDataString(part);
                if (segment.IndexOfAny(new[] { '/', '\\' }) >= 0 || segment == "." || segment == "..") return false;
                foreach (char c in segment) if (char.IsControl(c)) return false;
            }
            return true;
        }

        private static bool IsAppleDav(Uri uri)
        {
            return uri.Scheme == Uri.UriSchemeHttps && uri.Port == 443 &&
                (uri.IdnHost == "caldav.icloud.com" || AppleShard.IsMatch(uri.IdnHost));
        }

        private static bool SameService(Uri left, Uri right)
        {
            return (left.Scheme == right.Scheme && left.Port == right.Port &&
                string.Equals(left.IdnHost, right.IdnHost, StringComparison.OrdinalIgnoreCase)) ||
                (IsAppleDav(left) && IsAppleDav(right));
        }

        private static string PathKey(Uri uri) { return Uri.UnescapeDataString(uri.AbsolutePath); }

        private static bool SameLocation(Uri left, Uri right)
        {
            return SameService(left, right) && string.Equals(PathKey(left).TrimEnd('/'), PathKey(right).TrimEnd('/'), StringComparison.Ordinal);
        }

        private static Uri AsCollection(Uri uri)
        {
            return uri.AbsolutePath.EndsWith("/", StringComparison.Ordinal) ? uri : new Uri(uri.AbsoluteUri + "/");
        }

        private static void EnsureMember(Uri calendar, Uri member, bool allowCollection)
        {
            string prefix = PathKey(AsCollection(calendar));
            string path = PathKey(member);
            if (allowCollection) path = path.TrimEnd('/');
            if (!SameService(calendar, member) || !path.StartsWith(prefix, StringComparison.Ordinal) ||
                path.Length <= prefix.Length || path.IndexOf('/', prefix.Length) >= 0)
                throw InvalidReply("资源链接不属于选定的日历目录。");
        }
    }
}
