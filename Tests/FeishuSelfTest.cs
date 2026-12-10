using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace ChinaClock
{
    internal static class FeishuSelfTest
    {
        private const string Prefix = "https://open.feishu.cn/open-apis/";
        private const string Calendar = "fixture-calendar";
        private const string ApiRoot = "/open-apis/calendar/v4/calendars";
        private const string Auth = "/open-apis/auth/v3/tenant_access_token/internal";
        private const string Contact = "/open-apis/contact/v3/users/batch_get_id";

        internal static void Run()
        {
            var report = new List<string>();
            const string dataKey = "CHINA_CLOCK_DATA_DIR";
            string original = Environment.GetEnvironmentVariable(dataKey);
            string directory = Path.Combine(Path.GetTempPath(), "tickumo-feishu-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(directory);
                Environment.SetEnvironmentVariable(dataKey, directory);
                AgendaFileLock.IsolateSelfTest();
                RunScenarios(directory, report);
                report.Add("RESULT: ALL PASS (" + report.Count.ToString(CultureInfo.InvariantCulture) + " checks)");
            }
            catch (Exception ex)
            {
                report.Add("[FAIL] " + ex);
                Environment.ExitCode = 1;
            }
            finally
            {
                Environment.SetEnvironmentVariable(dataKey, original);
                try { Directory.Delete(directory, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "feishu-selftest-result.txt"), report, new UTF8Encoding(false));
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunScenarios(string directory, List<string> report)
        {
            Expect(string.Equals(directory, AgendaStore.DataDir, StringComparison.OrdinalIgnoreCase), "自测日程目录隔离");
            Settings.MainTzId = "UTC";
            using (var server = new Fixture())
            {
                Expect(WebRequest.RegisterPrefix(Prefix, server), "注册回环飞书端点");
                TestDeleteGuard(server, report);
                TestManagerIdentity(server, report);
                TestSettingsPersistence(server, report);
                TestCredentialSwitch(server, report);
                TestFoldReminders(server, report);
                server.VerifyHealthy();
            }
        }

        private static void TestDeleteGuard(Fixture server, List<string> report)
        {
            foreach (int count in new[] { 1, 5, 6 })
            {
                Reset(server);
                string[] rows = Enumerable.Range(1, count).Select(n => "2030-06-08|09:00 Original " + n).ToArray();
                WriteAgenda(rows);
                Sync();
                byte[] baseline = File.ReadAllBytes(FeishuSync.CalStatePath);
                server.ClearRequests();

                File.Delete(AgendaStore.FilePath);
                FeishuOutcome missing = FeishuSync.SyncNow();
                bool changed, fatal;
                File.WriteAllBytes(AgendaStore.FilePath, new byte[0]);
                FeishuSync.SyncOnce(out changed, out fatal, true);
                FeishuOutcome empty = FeishuSync.SyncNow();
                WriteAgenda("# comment-only");
                FeishuOutcome comments = FeishuSync.SyncNow();
                WriteAgenda("农历 08-15|仅本地");
                FeishuOutcome lunar = FeishuSync.SyncNow();
                Check(report, "飞书 " + count + " 条映射：缺少、零字节、纯注释或仅农历文件均保留远端和映射",
                    !missing.Ok && missing.GuardApproval == null && fatal && !changed
                    && empty.GuardApproval != null && comments.GuardApproval != null && lunar.GuardApproval != null
                    && server.Writes().Length == 0 && baseline.SequenceEqual(File.ReadAllBytes(FeishuSync.CalStatePath)));

                if (count != 1) continue;
                WriteAgenda(rows);
                Expect(AgendaStore.SaveManagerEdits(new List<AgendaStore.ManagerEdit> {
                    new AgendaStore.ManagerEdit { OrigLine = rows[0] }
                }) == null, "管理器删除最后一条日程");
                FeishuOutcome guard = FeishuSync.SyncNow();
                Expect(guard.GuardApproval != null && server.Writes().Length == 0, guard.Message);

                File.WriteAllText(AgendaStore.FilePath, "", Encoding.UTF8);
                FeishuOutcome bytesChanged = FeishuSync.SyncNow(guard.GuardApproval);
                Expect(bytesChanged.GuardApproval != null && bytesChanged.GuardApproval != guard.GuardApproval, bytesChanged.Message);
                File.SetLastWriteTimeUtc(AgendaStore.FilePath, File.GetLastWriteTimeUtc(AgendaStore.FilePath).AddSeconds(2));
                FeishuOutcome recreated = FeishuSync.SyncNow(bytesChanged.GuardApproval);
                Expect(recreated.GuardApproval != null && recreated.GuardApproval != bytesChanged.GuardApproval, recreated.Message);
                string id = server.EventIds(Calendar).Single();
                server.SetField(Calendar, id, "app_link", "presentation-only");
                server.SetField(Calendar, id, "description", "[刻豆]同步\nRemote note");
                FeishuOutcome editedRemote = FeishuSync.SyncNow(recreated.GuardApproval);
                Check(report, "飞书删除确认绑定原始字节、文件版本及远端版本，失效时没有删除请求",
                    editedRemote.GuardApproval != null && editedRemote.GuardApproval != recreated.GuardApproval
                    && server.Writes().Length == 0 && baseline.SequenceEqual(File.ReadAllBytes(FeishuSync.CalStatePath)));
                server.SetField(Calendar, id, "description", "[刻豆]同步");
                guard = FeishuSync.SyncNow();
                Expect(guard.GuardApproval != null, guard.Message);
                Sync(guard.GuardApproval);
                Check(report, "飞书确认仍对应最后一条明确删除时，只删除该 ID 一次",
                    server.Writes().Count(r => r.Method == "DELETE" && r.Path.EndsWith("/" + id)) == 1
                    && server.EventIds(Calendar).Length == 0 && FeishuSync.LoadCalStateFrom(FeishuSync.CalStatePath, Calendar).Count == 0);
            }
        }

        private static void TestManagerIdentity(Fixture server, List<string> report)
        {
            Reset(server);
            const string original = "2030-06-08|09:00 Original";
            const string replacement = "2030-06-08|09:00 Replacement";
            const string rename = "2030-06-08|09:00 Manager rename";
            const string next = "2030-06-08|09:00 Pending edit";
            string id = server.Seed(Calendar, original);
            server.SetField(Calendar, id, "description", "notes");
            server.SetField(Calendar, id, "location", new Dictionary<string, object> { { "name", "Room" } });
            server.SetField(Calendar, id, "attendees", new List<object> { new Dictionary<string, object> { { "is_organizer", false } } });
            WriteAgenda(original);
            Sync();
            server.ClearRequests();

            Expect(AgendaStore.SaveManagerEdits(new List<AgendaStore.ManagerEdit> {
                new AgendaStore.ManagerEdit { OrigLine = original },
                new AgendaStore.ManagerEdit { Item = AgendaStore.ParseLine(replacement) }
            }) == null, "在同一次管理器保存中删除并新增");
            Sync();
            var writes = server.Writes();
            Check(report, "飞书同时间的删除加新增只发送独立 POST，保留原远端 ID 和元数据",
                writes.Length == 1 && writes[0].Method == "POST" && server.EventIds(Calendar).Length == 2
                && server.EventField(Calendar, id, "summary") as string == "Original" && File.ReadAllLines(AgendaStore.FilePath).Contains(original));
            server.ClearRequests();
            Edit(original, rename);
            Sync();
            var patch = server.Writes().Single();
            var payload = Json.Obj(Json.Parse(patch.Body));
            Check(report, "飞书真实管理器改名 PATCH 原 ID，只提交标题并保留附加属性",
                patch.Method == "PATCH" && patch.Path.EndsWith("/" + id) && payload.Count == 2
                && Json.Str(payload, "summary") == "Manager rename" && payload.ContainsKey("need_notification")
                && server.EventField(Calendar, id, "description") as string == "notes"
                && Json.Str(Json.Obj(server.EventField(Calendar, id, "location")), "name") == "Room"
                && Json.Arr(server.EventField(Calendar, id, "attendees")).Count == 1);

            server.ClearRequests();
            Edit(rename, next);
            server.BeforeDetail = delegate { WriteAgenda(replacement, "2030-06-08|09:00 Outside replacement"); };
            FeishuOutcome changedOutside = FeishuSync.SyncNow();
            Check(report, "飞书请求远端详情时本地被替换，旧编辑证据失效且零 PATCH 或 DELETE",
                !changedOutside.Ok && server.Writes().Length == 0
                && server.EventField(Calendar, id, "summary") as string == "Manager rename");
        }

        private static void TestSettingsPersistence(Fixture server, List<string> report)
        {
            Reset(server);
            WriteAgenda("2030-06-08|09:00 Configuration fixture");
            Sync();
            byte[] settings = File.ReadAllBytes(Settings.FilePath), state = File.ReadAllBytes(FeishuSync.CalStatePath);
            string problem;
            using (new FileStream(Settings.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                bool paused = CalendarSync.SetFeishuAutomatic(false, out problem);
                FeishuOutcome disconnected = FeishuSync.Disconnect();
                Settings.Load();
                Check(report, "settings.ini 无法替换时暂停和断开明确失败，重读仍启用且保留凭据、令牌和映射",
                    !paused && problem.Contains("settings.ini") && !disconnected.Ok && disconnected.Message.Contains("settings.ini")
                    && Settings.FeishuEnabled && Settings.FeishuAppId == "app-a" && Settings.FeishuCalId == Calendar
                    && FeishuApi.HasCachedToken && settings.SequenceEqual(File.ReadAllBytes(Settings.FilePath))
                    && state.SequenceEqual(File.ReadAllBytes(FeishuSync.CalStatePath)));
            }

            server.ClearRequests();
            string automatic = "pending";
            var queued = new ManualResetEventSlim(false);
            var worker = new Thread(delegate()
            {
                bool changed, fatal;
                queued.Set();
                automatic = FeishuSync.SyncOnce(out changed, out fatal, true);
            }) { IsBackground = true };
            lock (CalendarSync.WriteGate)
            {
                worker.Start();
                Expect(queued.Wait(5000), "队列自动同步开始");
                Expect(CalendarSync.SetFeishuAutomatic(false, out problem), problem);
            }
            Expect(worker.Join(5000), "队列自动同步退出");
            queued.Dispose();
            Settings.Load();
            bool noQueuedRequests = server.Requests().Length == 0;
            Sync();
            FeishuOutcome off = FeishuSync.Disconnect();
            Settings.Load();
            Check(report, "成功持久化暂停会取消已排队的自动同步，手动同步仍可用，成功断开才清状态",
                automatic == null && noQueuedRequests && server.Requests().Length > 0 && off.Ok && !Settings.FeishuEnabled
                && Settings.FeishuCalId == "" && Settings.FeishuSecretEnc == "" && !FeishuApi.HasCachedToken
                && !File.Exists(FeishuSync.CalStatePath));
        }

        private static void TestCredentialSwitch(Fixture server, List<string> report)
        {
            Reset(server);
            WriteAgenda("# empty fixture");
            Sync();
            const string calendarB = "fixture-b";
            server.ClearRequests();
            ImportCredential("app-b", "secret-b", calendarB);
            bool invalidated = !FeishuApi.HasCachedToken && CalendarSync.WritesPaused;
            Expect(CalendarSync.ResumeAfterRestore(), "确认恢复应用 B");
            Sync();
            Check(report, "同进程备份导入 A 到 B 后，首个鉴权及日历请求使用 B 及其令牌",
                invalidated && HasIdentity(server.Requests(), "app-b", "secret-b", ApiRoot + "/" + calendarB + "/events"));

            server.ClearRequests();
            ImportCredential("app-b", "rotated-b", calendarB);
            invalidated = !FeishuApi.HasCachedToken;
            Expect(CalendarSync.ResumeAfterRestore(), "确认恢复轮换凭据");
            Sync();
            Check(report, "同一应用换 Secret 后，已缓存旧令牌不会用于日历请求",
                invalidated && HasIdentity(server.Requests(), "app-b", "rotated-b", ApiRoot + "/" + calendarB + "/events"));

            server.ClearRequests();
            FeishuOutcome connection = FeishuSync.Connect("app-c", "secret-c", "123456789", false);
            var trace = server.Requests();
            Check(report, "候选连接先鉴权，再用同一候选令牌探测日历、查询用户、授权与首轮同步",
                connection.Ok && HasIdentity(trace, "app-c", "secret-c", ApiRoot + "/" + calendarB + "/events")
                && trace.Any(r => RequestPath(r) == ApiRoot + "/" + calendarB + "/acls")
                && trace.Any(r => RequestPath(r) == Contact) && Settings.FeishuAppId == "app-c");

            ImportCredential("app-legacy", null, null);
            bool cleared = !FeishuApi.HasCachedToken && !Settings.FeishuEnabled && Settings.FeishuSecretEnc == "" && Settings.FeishuCalId == "";
            Settings.Load();
            Check(report, "部分旧版备份省略飞书凭据或绑定时，运行状态和重读均无旧值",
                cleared && !Settings.FeishuEnabled && Settings.FeishuAppId == "app-legacy"
                && Settings.FeishuSecretEnc == "" && Settings.FeishuOpenId == "" && Settings.FeishuCalId == "");
        }

        private static void TestFoldReminders(Fixture server, List<string> report)
        {
            Reset(server);
            Settings.CalDav = CalDavProfile.Empty;
            Settings.MainTzFollowSystem = false;
            TimeZoneInfo pacific = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
            Settings.MainTzId = pacific.Id;
            const string line = "2027-11-07|01:30 飞书回拨";
            WriteAgenda(line);
            AgendaStore.RecordRestore();
            string firstId = server.Seed(Calendar, "2027-11-07|08:30 飞书回拨");
            server.Seed(Calendar, "2027-11-07|09:30 飞书回拨");
            var first = new DateTime(2027, 11, 7, 8, 30, 0, DateTimeKind.Utc);
            var second = first.AddHours(1);
            server.SetField(Calendar, firstId, "start_time", new Dictionary<string, object>
            {
                { "timestamp", new DateTimeOffset(first.AddSeconds(20)).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) },
                { "timezone", "America/Los_Angeles" }
            });

            var notices = new List<string>();
            ReminderSchedule schedule = ReminderAuditTests.Schedule(notices);
            schedule.Check(first, pacific, 0);
            Sync();
            schedule.Check(first.AddSeconds(30), pacific, 0);
            bool firstOnly = notices.Count == 1;
            schedule.Check(second, pacific, 0);
            Check(report, "R12 飞书两个 ID 保留两个回拨时刻，首次的秒级信息不会重复手输提醒",
                firstOnly && notices.Count == 2 && server.Writes().Length == 0
                && AgendaStore.On(first.Date).Count == 1 && File.ReadAllLines(AgendaStore.FilePath).SequenceEqual(new[] { line }));

            AgendaStore.Reload();
            notices.Clear();
            schedule = ReminderAuditTests.Schedule(notices);
            schedule.Check(first, pacific, 0);
            schedule.Check(first.AddSeconds(15), pacific, 0);
            bool quiet = notices.Count == 0;
            schedule.Check(first.AddSeconds(20), pacific, 0);
            bool firstExact = notices.Count == 1;
            schedule.Check(second.AddSeconds(-1), pacific, 0);
            schedule.Check(second, pacific, 0);
            Check(report, "R12 从磁盘重读飞书同步记录，在 08:30:20Z 与 09:30Z 分别提醒",
                quiet && firstExact && notices.SequenceEqual(new[] { "飞书回拨", "飞书回拨" }));
        }

        private static bool HasIdentity(FixtureHttpRequest[] requests, string appId, string secret, string path)
        {
            var auth = requests.Where(r => RequestPath(r) == Auth).ToArray();
            if (auth.Length != 1 || requests.Length <= 1 || requests[0] != auth[0]) return false;
            var candidate = Json.Obj(Json.Parse(auth[0].Body));
            return Json.Str(candidate, "app_id") == appId && Json.Str(candidate, "app_secret") == secret
                && requests.Skip(1).All(r => r.Header("Authorization") == "Bearer " + Token(appId, secret))
                && requests.Any(r => RequestPath(r) == path);
        }

        private static void ImportCredential(string appId, string secret, string calendar)
        {
            var settings = new List<string> { "# ChinaClock 配置备份 v1", "[settings]", "FeishuAppId=" + appId };
            if (secret != null)
            {
                settings.Add("FeishuSecretEnc=" + DpCred.Protect(secret));
                settings.Add("FeishuCalId=" + calendar);
                settings.Add("FeishuEnabled=True");
            }
            string path = Path.Combine(AgendaStore.DataDir, "fixture-backup.txt");
            File.WriteAllLines(path, settings, LocalDataFile.Utf8);
            ConfigBundle.Import(ConfigBundle.Preview(path), false);
        }

        private static void Reset(Fixture server)
        {
            server.Reset();
            File.Delete(FeishuSync.CalStatePath);
            Settings.FeishuEnabled = true;
            Settings.FeishuAppId = "app-a";
            Settings.FeishuSecretEnc = DpCred.Protect("secret-a");
            Settings.FeishuCalId = Calendar;
            Settings.FeishuOpenId = "fixture-user";
            Settings.CalendarSyncPausedAfterRestore = false;
            Settings.Save();
            FeishuApi.InvalidateToken();
        }

        private static void WriteAgenda(params string[] rows)
        {
            File.WriteAllLines(AgendaStore.FilePath, rows, LocalDataFile.Utf8);
            AgendaStore.Reload();
        }

        private static void Edit(string source, string target)
        {
            Expect(AgendaStore.SaveManagerEdits(new List<AgendaStore.ManagerEdit> {
                new AgendaStore.ManagerEdit { OrigLine = source, Item = AgendaStore.ParseLine(target) }
            }) == null, "管理器编辑 " + source);
        }

        private static void Sync(string approval = null)
        {
            FeishuOutcome result = FeishuSync.SyncNow(approval);
            Expect(result.Ok, result.Message);
        }

        private static string RequestPath(FixtureHttpRequest request) { return request.Path.Split('?')[0]; }
        private static string Token(string app, string secret) { return "fixture-" + app + "-" + secret; }

        private static void Expect(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
        }

        private static void Check(List<string> report, string description, bool condition)
        {
            Expect(condition, description);
            report.Add("[PASS] " + description);
        }

        private sealed class Fixture : IDisposable, IWebRequestCreate
        {
            private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly object _gate = new object();
            private readonly Dictionary<string, Dictionary<string, object>> _events = new Dictionary<string, Dictionary<string, object>>();
            private readonly List<FixtureHttpRequest> _requests = new List<FixtureHttpRequest>();
            private readonly Thread _thread;
            private readonly string _endpoint;
            private volatile bool _stopping;
            private volatile Exception _error;
            private int _nextId;
            public volatile Action BeforeDetail;

            public Fixture()
            {
                _listener.Start();
                _endpoint = "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
                _thread = new Thread(Serve) { IsBackground = true };
                _thread.Start();
            }

            public WebRequest Create(Uri url)
            {
                Expect(url.AbsoluteUri.StartsWith(Prefix, StringComparison.Ordinal), "非回环域名请求");
                HttpWebRequest request = WebRequest.CreateHttp(_endpoint + url.PathAndQuery);
                request.Proxy = null;
                return request;
            }

            public void Reset() { lock (_gate) { _events.Clear(); _requests.Clear(); BeforeDetail = null; } }
            public void ClearRequests() { lock (_gate) _requests.Clear(); }
            public FixtureHttpRequest[] Requests() { lock (_gate) return _requests.ToArray(); }
            public FixtureHttpRequest[] Writes() { return Requests().Where(r => RequestPath(r) != Auth && r.Method != "GET").ToArray(); }
            public string[] EventIds(string calendar)
            {
                lock (_gate) return _events.Keys.Where(key => key.StartsWith(calendar + "/", StringComparison.Ordinal))
                    .Select(key => key.Substring(calendar.Length + 1)).ToArray();
            }

            public void SetField(string calendar, string id, string field, object value)
            {
                lock (_gate) _events[calendar + "/" + id][field] = value;
            }

            public object EventField(string calendar, string id, string field)
            {
                lock (_gate) return _events[calendar + "/" + id][field];
            }

            public string Seed(string calendar, string line)
            {
                string body = FeishuCalMap.LineToEventBody(line, TimeZoneInfo.Utc, DateTime.UtcNow.Date);
                lock (_gate) return Add(calendar, body);
            }

            private string Add(string calendar, string body)
            {
                string id = "event-" + (++_nextId).ToString(CultureInfo.InvariantCulture);
                var item = Json.Obj(Json.Parse(body));
                item["event_id"] = id;
                item["organizer_calendar_id"] = calendar;
                _events.Add(calendar + "/" + id, item);
                return id;
            }

            public void VerifyHealthy()
            {
                if (_error != null) throw new InvalidOperationException("飞书回环服务异常。", _error);
            }

            public void Dispose()
            {
                _stopping = true;
                _listener.Stop();
                _thread.Join(5000);
            }

            private void Serve()
            {
                try
                {
                    while (!_stopping)
                        using (TcpClient client = _listener.AcceptTcpClient())
                        using (NetworkStream stream = client.GetStream())
                        {
                            client.ReceiveTimeout = client.SendTimeout = 4000;
                            var request = FixtureHttpRequest.Read(stream);
                            lock (_gate)
                            {
                                _requests.Add(request);
                                ServeRequest(stream, request);
                            }
                        }
                }
                catch (Exception ex) { if (!_stopping) _error = ex; }
            }

            private void ServeRequest(NetworkStream stream, FixtureHttpRequest request)
            {
                string path = RequestPath(request), method = request.Method;
                if (path == Auth && method == "POST")
                {
                    var payload = Json.Obj(Json.Parse(request.Body));
                    Reply(stream, "{\"code\":0,\"expire\":7200,\"tenant_access_token\":"
                        + Json.Encode(Token(Json.Str(payload, "app_id"), Json.Str(payload, "app_secret"))) + "}");
                    return;
                }
                Expect(request.Header("Authorization").StartsWith("Bearer fixture-", StringComparison.Ordinal), "缺少回环令牌");
                if (path == Contact && method == "POST")
                {
                    Reply(stream, "{\"code\":0,\"data\":{\"user_list\":[{\"user_id\":\"fixture-user\"}]}}");
                    return;
                }
                Expect(path.StartsWith(ApiRoot + "/", StringComparison.Ordinal), "未知 API " + path);
                string[] parts = path.Substring(ApiRoot.Length + 1).Split('/');
                string calendar = parts[0];
                if (parts.Length == 2 && parts[1] == "acls" && method == "POST") { Reply(stream, "{\"code\":0}"); return; }
                Expect(parts[1] == "events", "未知日历 API " + path);
                if (parts.Length == 2 && method == "GET")
                {
                    Expect(request.Path.Contains("anchor_time=1"), "缺少日程分页锚点");
                    var items = EventIds(calendar).Select(id => Encode(_events[calendar + "/" + id]));
                    Reply(stream, "{\"code\":0,\"data\":{\"has_more\":false,\"items\":[" + string.Join(",", items) + "]}}");
                    return;
                }
                string key = calendar + "/" + (parts.Length == 2 ? Add(calendar, request.Body) : parts[2]);
                Dictionary<string, object> item;
                if (!_events.TryGetValue(key, out item)) { Reply(stream, "{\"code\":193001}", 404); return; }
                if (parts.Length == 4 && parts[3] == "attendees" && method == "GET")
                {
                    Reply(stream, "{\"code\":0,\"data\":{\"items\":[],\"has_more\":false}}");
                    return;
                }
                if (method == "DELETE")
                {
                    _events.Remove(key);
                    Reply(stream, "{\"code\":0}");
                    return;
                }
                if (method == "PATCH")
                    foreach (var field in Json.Obj(Json.Parse(request.Body))) item[field.Key] = field.Value;
                if (method == "GET" && BeforeDetail != null)
                {
                    Action callback = BeforeDetail;
                    BeforeDetail = null;
                    callback();
                }
                Reply(stream, "{\"code\":0,\"data\":{\"event\":" + Encode(item) + "}}");
            }

            private static string Encode(object value)
            {
                var dict = Json.Obj(value);
                if (dict != null) return "{" + string.Join(",", dict.Select(row => Json.Encode(row.Key) + ":" + Encode(row.Value))) + "}";
                var list = Json.Arr(value);
                if (list != null) return "[" + string.Join(",", list.Select(Encode)) + "]";
                if (value == null) return "null";
                if (value is bool) return (bool)value ? "true" : "false";
                if (value is string) return Json.Encode((string)value);
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            }

            private static void Reply(NetworkStream stream, string json, int status = 200)
            {
                byte[] body = Encoding.UTF8.GetBytes(json);
                byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 " + status.ToString(CultureInfo.InvariantCulture)
                    + " Fixture\r\nConnection: close\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: "
                    + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n");
                stream.Write(header, 0, header.Length);
                stream.Write(body, 0, body.Length);
            }
        }
    }
}
