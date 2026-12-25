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
using System.Xml.Linq;

namespace ChinaClock
{
    internal static class CalDavSelfTest
    {
        private const string Account = "fixture";
        private const string Password = "loopback-test-password";
        private const string LocalEvent = "2030-05-06 2030-05-08|刻豆跨天日程";
        private const string RichEvent = "2030-05-08|10:00 外部日程";
        private static readonly string[] LocalOnly = { "# 日程注释", "", "等待修正的原始行", "农历 08-15|仅本地日程" };

        public static void Run()
        {
            var report = new List<string>();
            string directory = Path.Combine(Path.GetTempPath(), "tickumo-caldav-test-" + Guid.NewGuid().ToString("N"));
            string original = Environment.GetEnvironmentVariable("CHINA_CLOCK_DATA_DIR");
            try
            {
                Directory.CreateDirectory(directory);
                Environment.SetEnvironmentVariable("CHINA_CLOCK_DATA_DIR", directory);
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
                Environment.SetEnvironmentVariable("CHINA_CLOCK_DATA_DIR", original);
                try { Directory.Delete(directory, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "caldav-selftest-result.txt"), report, new UTF8Encoding(false));
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunScenarios(string directory, List<string> report)
        {
            if (!string.Equals(directory, AgendaStore.DataDir, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("自测日程目录隔离失败。");
            using (var service = new DavFixture())
            {
                IcsTests.CheckTransport(service.Endpoint, Path.Combine(directory, "fixture-ics.dat"),
                    (name, passed) => Check(report, name, passed));
                var client = new CalDavClient(service.Endpoint, Account, Password);
                List<CalDavCalendar> calendars = client.Discover();
                Check(report, "从 well-known 发现账号日历及只读权限",
                    calendars.Count == 1 && calendars[0].Url == service.Subscription && !calendars[0].CanWrite);
                CalDavCalendar calendar = client.CreateCalendar(Brand.DisplayName);
                Check(report, "新建独立日历并通过完整地址发现",
                    client.Discover().Any(c => c.Url == calendar.Url && c.Name == Brand.DisplayName && c.CanWrite)
                    && new CalDavClient(calendar.Url, Account, Password).Discover().Single().Url == calendar.Url);

                string state = Path.Combine(directory, "fixture-state.txt");
                string binding = CalendarSyncState.Fingerprint(new[] { Account, calendar.Url });
                var adapter = new CalDavAdapter(client, calendar.Url, TimeZoneInfo.Utc);
                Func<string, Dictionary<string, CalendarSyncEntry>> sync = approval =>
                {
                    bool changed;
                    Dictionary<string, CalendarSyncEntry> entries;
                    CalendarSyncRound.Run(adapter, state, binding, approval, out changed, out entries);
                    return entries;
                };

                WriteAgenda(new[] { LocalEvent });
                string originalAgenda = File.ReadAllText(AgendaStore.FilePath);
                var badAuth = new CalDavAdapter(new CalDavClient(service.Endpoint, Account, "wrong"), calendar.Url, TimeZoneInfo.Utc);
                var unauthorized = Expect<CalDavException>(delegate
                {
                    bool changed;
                    Dictionary<string, CalendarSyncEntry> entries;
                    CalendarSyncRound.Run(badAuth, state, binding, null, out changed, out entries);
                });
                Check(report, "认证失败保留原始日程且不建立对账状态", unauthorized.StatusCode == 401 && !File.Exists(state)
                    && File.ReadAllText(AgendaStore.FilePath) == originalAgenda && service.WriteCount == 0);

                service.SetEvent("rich.ics", RichBody("初始地址"));
                Dictionary<string, CalendarSyncEntry> snapshot = sync(null);
                string uploadId = snapshot.Single(row => row.Value.Line == LocalEvent).Key;
                List<CalDavResource> wire = client.ReadAll(calendar.Url);
                string upload = wire.Single(row => ICalendar.Parse(row.Body, TimeZoneInfo.Utc).Uid == uploadId).Body;
                Check(report, "首轮对账导入远端并上传跨天全天日程，保留注释和本地条目",
                    AgendaEquals(LocalEvent, RichEvent) && snapshot.Count == 2 && service.WriteCount == 1
                    && upload.Contains("DTSTART;VALUE=DATE:20300506") && upload.Contains("DTEND;VALUE=DATE:20300509"));
                string baseline = File.ReadAllText(state);
                var duplicate = Expect<CalDavException>(() => client.Create(calendar.Url, uploadId, upload));
                sync(null);
                Check(report, "同 UID 条件创建和重复同步保持幂等", duplicate.StatusCode == 412
                    && service.WriteCount == 1 && File.ReadAllText(state) == baseline && AgendaEquals(LocalEvent, RichEvent));

                const string pending = "2030-05-12|断网期间新日程";
                WriteAgenda(new[] { LocalEvent, RichEvent, pending });
                service.Offline = true;
                var offline = Expect<CalDavException>(() => sync(null));
                Check(report, "连接中断保留离线编辑及旧对账状态", offline.StatusCode == 0 && File.ReadAllText(state) == baseline
                    && AgendaEquals(LocalEvent, RichEvent, pending) && service.WriteCount == 1);
                service.Offline = false;
                service.DropNextReportAfterWrite = true;
                var partialWrite = Expect<CalDavException>(() => sync(null));
                int afterWrite = service.WriteCount;
                bool heldState = File.ReadAllText(state) == baseline;
                service.RestoreReports();
                sync(null);
                Check(report, "恢复联网后一次 PUT 生效，后续读取中断可重试且不会重复上传",
                    partialWrite.StatusCode == 0 && heldState && afterWrite == 2 && service.WriteCount == afterWrite
                    && AgendaEquals(LocalEvent, RichEvent, pending) && CalendarSyncState.Read(state, binding).Count == 3);

                const string moved = "2030-05-09|11:15 外部日程";
                EditAgenda(calendar.Url, RichEvent, moved);
                Check(report, "其他日历不能继承本次改期记录",
                    AgendaEditEvidence.Read(AgendaSyncSnapshot.Read(), "another-calendar").Count == 0);
                sync(null);
                string movedBody = service.GetEvent("rich.ics");
                Check(report, "本地改时通过 If-Match 更新同一 UID，保留地点、提醒及时长",
                    movedBody.Contains("UID:rich@fixture") && movedBody.Contains("LOCATION:初始地址") && movedBody.Contains("BEGIN:VALARM")
                    && movedBody.Contains("DTSTART:20300509T111500Z") && movedBody.Contains("DTEND:20300509T124500Z"));

                const string conflict = "2030-05-10|12:00 外部日程";
                EditAgenda(calendar.Url, moved, conflict);
                service.RaceOnPut("rich.ics", movedBody.Replace("LOCATION:初始地址", "LOCATION:远端改址"));
                baseline = File.ReadAllText(state);
                var stale = Expect<CalDavException>(() => sync(null));
                Check(report, "远端并发修改导致 412，保留本地编辑与远端属性", stale.StatusCode == 412
                    && AgendaEquals(LocalEvent, conflict, pending) && File.ReadAllText(state) == baseline
                    && service.GetEvent("rich.ics").Contains("LOCATION:远端改址"));
                snapshot = sync(null);
                Check(report, "冲突恢复后两版均保留且远端时刻未被覆盖", snapshot.Count == 4
                    && snapshot["rich@fixture"].Line == moved && AgendaEquals(LocalEvent, conflict, pending, moved));

                service.SetEvent("rich.ics", service.GetEvent("rich.ics").Replace("LOCATION:远端改址", "LOCATION:再次改址"));
                WriteAgenda(new[] { LocalEvent, conflict, pending });
                int beforeDelete = service.WriteCount;
                sync(null);
                Check(report, "对账间隔里的隐藏属性更新优先于本地删除", AgendaEquals(LocalEvent, conflict, pending, moved)
                    && service.WriteCount == beforeDelete && service.GetEvent("rich.ics").Contains("LOCATION:再次改址"));
                WriteAgenda(new[] { LocalEvent, conflict, moved });
                var deletion = Expect<CalendarDeleteGuardException>(() => sync(null));
                bool guarded = service.WriteCount == beforeDelete;
                sync(deletion.Approval);
                sync(null);
                Check(report, "有未解析行时确认单条删除，随后按 ETag 传播到远端", guarded && service.WriteCount == beforeDelete + 1
                    && AgendaEquals(LocalEvent, conflict, moved)
                    && !client.ReadAll(calendar.Url).Any(row => row.Body.Contains("SUMMARY:断网期间新日程")));

                baseline = File.ReadAllText(state);
                service.IncompleteNextReport = true;
                var incomplete = Expect<CalDavException>(() => sync(null));
                Check(report, "HTTP 207 内部 507 的部分列表不可作为删除凭据", incomplete.StatusCode == 507
                    && File.ReadAllText(state) == baseline && AgendaEquals(LocalEvent, conflict, moved));
                service.HideNextReport = true;
                var guard = Expect<CalendarDeleteGuardException>(() => sync(null));
                service.HideNextReport = true;
                Expect<InvalidOperationException>(() => sync(guard.Approval));
                Check(report, "空列表触发保护，确认后的两次快照有差异仍不删除", File.ReadAllText(state) == baseline
                    && AgendaEquals(LocalEvent, conflict, moved));
                service.ClearEvents();
                guard = Expect<CalendarDeleteGuardException>(() => sync(null));
                snapshot = sync(guard.Approval);
                Check(report, "明确确认并复核一致的整历删除只移除受管理日程", snapshot.Count == 0 && AgendaEquals());

                service.SetEvent("rich.ics", RichBody("旧地点"));
                sync(null);
                string untouched = service.GetEvent("rich.ics");
                WriteAgenda(new[] { moved });
                snapshot = sync(null);
                Check(report, "同名另建缺少编辑记录时保留原 UID 及附属信息，另建独立事件",
                    snapshot.Count == 2 && snapshot["rich@fixture"].Line == RichEvent
                    && service.GetEvent("rich.ics") == untouched && AgendaEquals(RichEvent, moved)
                    && client.ReadAll(calendar.Url).Count(row => row.Body.Contains("LOCATION:旧地点")) == 1);
                EditAgenda(calendar.Url, RichEvent, conflict);
                snapshot = sync(null);
                Check(report, "多条同标题日程只更新管理器明确编辑的一条",
                    snapshot.Count == 2 && snapshot["rich@fixture"].Line == conflict && AgendaEquals(moved, conflict));
                service.ClearEvents();
                guard = Expect<CalendarDeleteGuardException>(() => sync(null));
                sync(guard.Approval);

                const string countdown = "倒数 2030-05-15|服务端转换";
                WriteAgenda(new[] { countdown });
                baseline = File.ReadAllText(state);
                int beforeTransform = service.WriteCount;
                service.StripNextCountdown = true;
                Expect<InvalidOperationException>(() => sync(null));
                Expect<InvalidOperationException>(() => sync(null));
                Check(report, "远端剥离倒数日属性时保留本地行，重试不创建第二个 UID", service.WriteCount == beforeTransform + 1
                    && File.ReadAllText(state) == baseline && AgendaEquals(countdown) && client.ReadAll(calendar.Url).Count == 1);
                service.ClearEvents();
                WriteAgenda(new string[0]);

                TestEmptyAgendaGuard(service, client, calendar, directory, report);
                TestUnreadableAndHeldDelete(service, client, calendar, directory, report);
                TestWriterZone(service, client, calendar, report);
                TestSubscription(service, client, calendar, report);
                TestTimeZones(report);
                TestFutureYearly(report);
                TestFoldReminders(service, client, report);
                TestOfflineManagerReminderEdits(service, client, report);
                service.VerifyHealthy();
            }
        }

        private static void TestEmptyAgendaGuard(DavFixture service, CalDavClient client, CalDavCalendar calendar,
            string directory, List<string> report)
        {
            string state = Path.Combine(directory, "empty-agenda-guard-state.txt");
            const string row = "2030-06-08|最后一条";
            File.WriteAllLines(AgendaStore.FilePath, new[] { row });
            Func<string, Dictionary<string, CalendarSyncEntry>> sync = approval =>
            {
                bool changed;
                Dictionary<string, CalendarSyncEntry> current;
                CalendarSyncRound.Run(new CalDavAdapter(client, calendar.Url, TimeZoneInfo.Utc), state, "fixture-guard",
                    approval, out changed, out current, "UTC");
                return current;
            };
            string id = sync(null).Single().Key;
            byte[] baseline = File.ReadAllBytes(state);
            int writes = service.WriteCount;
            File.Delete(AgendaStore.FilePath);
            Expect<InvalidOperationException>(() => sync(null));
            File.WriteAllBytes(AgendaStore.FilePath, new byte[0]);
            var guard = Expect<CalendarDeleteGuardException>(() => sync(null));
            bool copyPreserved = ReminderAuditTests.CopyOverAgendaWithoutChangingBytesOrWriteTime();
            var copied = Expect<CalendarDeleteGuardException>(() => sync(guard.Approval));
            Check(report, "R01 同字节同写入时间的文件复制使原确认失效，远端和映射不变",
                copyPreserved && guard.Approval != copied.Approval && service.WriteCount == writes
                && baseline.SequenceEqual(File.ReadAllBytes(state)));
            File.WriteAllText(AgendaStore.FilePath, "", Encoding.UTF8);
            var refreshed = Expect<CalendarDeleteGuardException>(() => sync(copied.Approval));
            string href = client.ReadAll(calendar.Url).Single().Href;
            string file = href.Substring(href.LastIndexOf('/') + 1);
            service.SetEvent(file, service.GetEvent(file).Replace("END:VEVENT", "DESCRIPTION:Added note\r\nEND:VEVENT"));
            var remote = Expect<CalendarDeleteGuardException>(() => sync(refreshed.Approval));
            Check(report, "CalDAV 缺少日程及字节、远端 ETag 变化不动映射，旧确认无法删除",
                guard.Approval != refreshed.Approval && refreshed.Approval != remote.Approval
                && service.WriteCount == writes && baseline.SequenceEqual(File.ReadAllBytes(state)));
            File.WriteAllLines(AgendaStore.FilePath, new[] { row });
            sync(null);
            Check(report, "CalDAV 过期确认失效后原日程及远端属性仍保留",
                service.WriteCount == writes && ICalendar.Parse(service.GetEvent(file), TimeZoneInfo.Utc).Uid == id
                && service.GetEvent(file).Contains("DESCRIPTION:Added note"));
            service.ClearEvents();
            WriteAgenda(new string[0]);
        }

        // D1: a single malformed remote resource must not abort the round or be treated as
        // deleted - it stays as a protected, read-only placeholder and the status names it.
        // D2: a local deletion withheld because of unrelated new rows in the same round must
        // be stated in the result message instead of silently re-imported.
        private static void TestUnreadableAndHeldDelete(DavFixture service, CalDavClient client, CalDavCalendar calendar,
            string directory, List<string> report)
        {
            service.Offline = false;
            string state = Path.Combine(directory, "unreadable-state.txt");
            string binding = CalendarSyncState.Fingerprint(new[] { Account, calendar.Url });
            const string ordinary = "2030-07-01|10:00 普通日程";
            const string simpleLine = "2030-07-05|08:00 简单日程";
            const string added = "2030-07-02|09:00 同轮新增";
            const string fixedLine = "2030-07-01|10:00 恢复事件";
            string simple = CalendarBody("BEGIN:VEVENT", "UID:simple@fixture", "DTSTAMP:20300701T000000Z",
                "SUMMARY:简单日程", "DTSTART:20300705T080000Z", "DTEND:20300705T090000Z", "END:VEVENT");
            // Missing DTSTART: EventTimes rejects it with FormatException.
            string broken = CalendarBody("BEGIN:VEVENT", "UID:broken@fixture", "DTSTAMP:20300701T000000Z",
                "SUMMARY:缺开始时间", "DTEND:20300701T110000Z", "END:VEVENT");
            // No UID: the document itself is rejected, only the summary can identify it.
            string noUid = CalendarBody("BEGIN:VEVENT", "DTSTAMP:20300701T000000Z",
                "SUMMARY:无标识事件", "DTSTART:20300703T080000Z", "DTEND:20300703T090000Z", "END:VEVENT");
            string duplicate = CalendarBody("BEGIN:VEVENT", "UID:dup@fixture", "DTSTAMP:20300701T000000Z",
                "SUMMARY:重复", "DTSTART:20300704T080000Z", "DTEND:20300704T090000Z", "END:VEVENT");
            string fixedBody = CalendarBody("BEGIN:VEVENT", "UID:broken@fixture", "DTSTAMP:20300701T000000Z",
                "SUMMARY:恢复事件", "DTSTART:20300701T100000Z", "DTEND:20300701T110000Z", "END:VEVENT");
            var adapter = new CalDavAdapter(client, calendar.Url, TimeZoneInfo.Utc);
            Dictionary<string, CalendarSyncEntry> entries = null;
            string message = "";
            Func<string, string> sync = delegate(string approval)
            {
                bool changed;
                return CalendarSyncRound.Run(adapter, state, binding, approval, out changed, out entries);
            };
            WriteAgenda(new[] { ordinary });
            int writes = service.WriteCount;

            service.SetEvent("dup1.ics", duplicate);
            service.SetEvent("dup2.ics", duplicate);
            InvalidOperationException paused = Expect<InvalidOperationException>(() => message = sync(null));
            Check(report, "远端重复 UID 仍整体暂停并保留专用提示", paused.Message.Contains("重复 UID")
                && paused.Message.Contains("已暂停同步") && !File.Exists(state) && AgendaEquals(ordinary));

            service.SetEvent("dup1.ics", RichBody("保留地址"));
            service.SetEvent("dup2.ics", simple);
            service.SetEvent("broken.ics", broken);
            service.SetEvent("nouid.ics", noUid);
            message = sync(null);
            List<CalDavResource> wire = client.ReadAll(calendar.Url);
            Check(report, "缺 DTSTART 或 UID 的资源不中止整轮，其余事件正常同步且本地行不减",
                message.Contains("已同步") && message.Contains("2 条日程无法读取")
                && message.Contains("UID: broken@fixture") && message.Contains("SUMMARY「无标识事件」")
                && AgendaEquals(ordinary, RichEvent, simpleLine) && service.WriteCount == writes + 1
                && wire.Any(row => row.Body.Contains("UID:broken@fixture")) && wire.Any(row => row.Href.EndsWith("nouid.ics", StringComparison.Ordinal))
                && entries["broken@fixture"].Line.Length == 0 && !entries["broken@fixture"].CanDelete
                && !entries["broken@fixture"].CanUpdate && entries["broken@fixture"].Unreadable
                && entries.Keys.Any(key => key.StartsWith("\0unreadable:", StringComparison.Ordinal)));
            Check(report, "坏资源进入映射状态为空行占位，普通事件保持受管",
                CalendarSyncState.Read(state, binding).Count == 5
                && entries["broken@fixture"].Revision.Length > 0);

            message = sync(null);
            Check(report, "坏资源第二轮保持只读占位且提示稳定，无新增远端写入",
                message.Contains("无法读取") && service.WriteCount == writes + 1
                && AgendaEquals(ordinary, RichEvent, simpleLine)
                && CalendarSyncState.Read(state, binding).Count == 5);

            // D2: delete a synced row locally while adding an unrelated row in the same round.
            WriteAgenda(new[] { ordinary, simpleLine, added });
            message = sync(null);
            wire = client.ReadAll(calendar.Url);
            Check(report, "本地删除遇同轮新增被暂缓：结果明确提示，远端保留，行重新导回",
                message.Contains("1 条本地删除未同步，已保留，请核对") && message.Contains("无法读取")
                && AgendaEquals(ordinary, RichEvent, simpleLine, added) && service.WriteCount == writes + 2
                && wire.Any(row => row.Body.Contains("SUMMARY:外部日程")));

            // With no new rows in the round, the withheld deletion propagates through the
            // normal guarded flow while the unreadable resources are never touched.
            WriteAgenda(new[] { ordinary });
            var guard = Expect<CalendarDeleteGuardException>(() => message = sync(null));
            message = sync(guard.Approval);
            wire = client.ReadAll(calendar.Url);
            Check(report, "确认后暂缓的删除照常传播，无法读取的资源原样保留",
                message.Contains("删除 3 条远端日程") && message.Contains("无法读取")
                && AgendaEquals(ordinary) && wire.Count == 3
                && wire.Any(row => row.Href.EndsWith("broken.ics", StringComparison.Ordinal))
                && wire.Any(row => row.Href.EndsWith("nouid.ics", StringComparison.Ordinal)));

            // Once the source event is fixed, the placeholder returns to normal management.
            service.SetEvent("broken.ics", fixedBody);
            message = sync(null);
            Check(report, "坏资源修复后照常导入，剩余坏资源继续单独提示",
                message.Contains("1 条日程无法读取") && message.Contains("SUMMARY「无标识事件」")
                && AgendaEquals(ordinary, fixedLine) && entries["broken@fixture"].Line == fixedLine
                && !entries["broken@fixture"].Unreadable);
            service.ClearEvents();
            WriteAgenda(new string[0]);
        }

        private static void TestTimeZones(List<string> report)
        {
            string original = CalendarBody("BEGIN:VEVENT", "UID:dst@fixture", "DTSTAMP:20260301T000000Z", "SUMMARY:夏令时",
                "DTSTART;TZID=America/New_York:20260308T013000", "DTEND;TZID=America/New_York:20260308T033000", "END:VEVENT");
            var utc = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
            string moved = ICalendar.Update(original, "2026-03-08|07:00 夏令时", TimeZoneInfo.Utc, utc);
            Check(report, "跨夏令时事件投影正确，更新仍保留 TZID 和实际时长",
                ICalendar.Parse(original, TimeZoneInfo.Utc).Line == "2026-03-08|06:30 夏令时"
                && moved.Contains("DTSTART;TZID=America/New_York:20260308T030000")
                && moved.Contains("DTEND;TZID=America/New_York:20260308T040000"));
        }

        private static void TestWriterZone(DavFixture service, CalDavClient client, CalDavCalendar calendar, List<string> report)
        {
            string originalZone = Settings.MainTzId;
            var zoneProfile = new CalDavProfile(service.Endpoint, Account, DpCred.Protect(Password),
                service.Subscription, calendar.Url, "China Standard Time");
            Settings.MainTzId = "China Standard Time";
            zoneProfile = CalDavSync.SaveProfile(zoneProfile);
            Settings.MainTzId = "UTC";
            const string pending = "2030-05-09|10:00 固定时区";
            WriteAgenda(new[] { pending });
            int writes = service.WriteCount;
            var paused = CalDavSync.SyncNow(null);
            Check(report, "更换主时区时双向暂停，独立订阅仍可刷新",
                paused.Message.Contains("主时区已与绑定时区") && paused.Message.Contains("订阅已刷新")
                && service.WriteCount == writes && AgendaEquals(pending) && !File.Exists(zoneProfile.StatePath));

            Settings.MainTzId = "China Standard Time";
            Settings.CalendarSyncPausedAfterRestore = true;
            var afterRestore = CalDavSync.SyncNow(null);
            Check(report, "恢复备份暂停标记阻止 CalDAV 写入，保留现有设置和日程",
                afterRestore.Message.Contains(CalendarSync.RestorePaused) && service.WriteCount == writes
                && Settings.CalDav.WriteUrl == calendar.Url && AgendaEquals(pending));

            var stale = new CalDavProfile(zoneProfile.Endpoint, zoneProfile.Account, zoneProfile.PasswordEnc,
                zoneProfile.SubscriptionUrl, zoneProfile.WriteUrl, zoneProfile.WriteZoneId);
            var denied = CalDavSync.SyncNow(null, stale, true);
            Check(report, "设置改变后旧窗口的确认不能解除恢复暂停", denied.Message.Contains("服务已更改")
                && CalendarSync.WritesPaused && service.WriteCount == writes);
            CalDavSync.SyncNow(null, zoneProfile, true);
            var item = client.ReadAll(calendar.Url).Single();
            Check(report, "恢复绑定时区并确认恢复后，上传时刻与刻豆提醒一致",
                item.Body.Contains("DTSTART:20300509T020000Z") && AgendaEquals(pending) && !CalendarSync.WritesPaused
                && service.WriteCount == writes + 1);
            CalDavSync.SaveProfile(new CalDavProfile(service.Endpoint, Account, zoneProfile.PasswordEnc, "", "", ""));
            Settings.MainTzId = "Tokyo Standard Time";
            var alternate = new CalDavProfile(service.Endpoint, Account, zoneProfile.PasswordEnc, "", service.Endpoint + "other/", "");
            CalDavProfile tokyo = CalDavSync.SaveProfile(alternate);
            Settings.Load();
            bool newPin = Settings.CalDav.WriteZoneId == "Tokyo Standard Time" && CalDavSync.WriteBlock(Settings.CalDav) == null;
            CalDavProfile beijing = CalDavSync.SaveProfile(zoneProfile);
            Settings.MainTzId = "UTC";
            CalDavProfile tokyoAgain = CalDavSync.SaveProfile(alternate);
            Check(report, "相同账号首次绑定新日历采用东京，重新绑定分别恢复各自北京和东京时区",
                newPin && tokyo.WriteZoneId == "Tokyo Standard Time" && beijing.WriteZoneId == "China Standard Time"
                && tokyoAgain.WriteZoneId == "Tokyo Standard Time");
            service.ClearEvents();
            Settings.MainTzId = originalZone;
            WriteAgenda(new string[0]);
        }

        private static void TestFutureYearly(List<string> report)
        {
            var now = new DateTime(2026, 12, 26, 0, 0, 0, DateTimeKind.Utc);
            string yearly = CalendarBody("BEGIN:VEVENT", "UID:future@fixture", "DTSTAMP:20260101T000000Z",
                "SUMMARY:未来开始", "DTSTART;VALUE=DATE:20301225", "RRULE:FREQ=YEARLY", "END:VEVENT");
            string expanded = yearly.Replace("RRULE:FREQ=YEARLY", "RECURRENCE-ID;VALUE=DATE:20301225");
            ICalendarEvent future = ICalendar.Parse(yearly, TimeZoneInfo.Utc, now);
            Check(report, "未来开始的远端年度重复保持只读，可展示服务端展开的正确起始日",
                future.Line.Length == 0 && !future.CanWrite
                && ICalendar.ReadOccurrences(expanded, TimeZoneInfo.Utc).Single().Date == new DateTime(2030, 12, 25));

            const string local = "每年 12-25|本地年历";
            string body = ICalendar.Create("local@fixture", local, TimeZoneInfo.Utc, now);
            Check(report, "刻豆的年度日程可从下一次发生日锚定，往返仍保持本地语义",
                body != null && body.Contains("DTSTART;VALUE=DATE:20271225")
                && ICalendar.Parse(body, TimeZoneInfo.Utc, now).Line == local);
        }

        private static void TestSubscription(DavFixture service, CalDavClient client, CalDavCalendar calendar, List<string> report)
        {
            string secret = DpCred.Protect(Password);
            var writer = new CalDavProfile(service.Endpoint, Account, secret, "", calendar.Url, "UTC");
            Settings.FeishuEnabled = true;
            Expect<InvalidOperationException>(() => CalDavSync.SaveProfile(writer));
            var subscription = new CalDavProfile(service.Endpoint, Account, secret, service.Subscription, "", "");
            CalDavSync.SaveProfile(subscription);
            Check(report, "飞书启用时拒绝第二个双向服务，但允许只读订阅，密码由 DPAPI 保存",
                Settings.FeishuEnabled && Settings.CalDav.SameAs(subscription) && secret != Password && DpCred.Unprotect(secret) == Password
                && !File.ReadAllText(Settings.FilePath).Contains(Password));

            TimeZoneInfo zone = MainClock.Zone;
            int writes = service.WriteCount;
            service.ExpandedReportSeen = false;
            CalDavSubscription.Refresh(client, subscription, zone);
            DateTime first = service.FirstOccurrence;
            Check(report, "只读订阅通过 REPORT expand 获取两次重复实例，全天跨天事件不写入本地日程",
                service.ExpandedReportSeen && CalDavSubscription.Has(first.AddDays(1))
                && CalDavSubscription.On(first.AddDays(7)).Single().Text == "每周订阅（订阅）"
                && AgendaEquals() && service.WriteCount == writes);
            service.Offline = true;
            Expect<CalDavException>(() => CalDavSubscription.Refresh(client, subscription, zone));
            CalDavSubscription.Load(subscription, zone);
            Check(report, "离线重载订阅缓存仍能显示重复实例", CalDavSubscription.Has(first) && CalDavSubscription.Has(first.AddDays(7)));
        }

        private static void TestFoldReminders(DavFixture service, CalDavClient client, List<string> report)
        {
            service.Offline = false;
            Settings.FeishuEnabled = false;
            Settings.MainTzFollowSystem = false;
            TimeZoneInfo pacific = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
            Settings.MainTzId = pacific.Id;
            CalDavCalendar calendar = client.CreateCalendar(Brand.DisplayName);
            var profile = CalDavSync.SaveProfile(new CalDavProfile(service.Endpoint, Account, DpCred.Protect(Password),
                "", calendar.Url, pacific.Id));
            const string fold = "2027-11-07|01:30 回拨实例", seconds = "2027-11-07|01:31 精确秒";
            WriteAgenda(new[] { seconds, fold });
            AgendaStore.RecordRestore();
            byte[] original = File.ReadAllBytes(AgendaStore.FilePath);
            service.SetEvent("first.ics", FoldBody("first", "回拨实例", "083000", "083500"));
            service.SetEvent("second.ics", FoldBody("second", "回拨实例", "093000", "093500"));
            service.SetEvent("seconds.ics", FoldBody("seconds", "精确秒", "093120", "093600"));

            var notices = new List<string>();
            ReminderSchedule schedule = ReminderAuditTests.Schedule(notices);
            var first = new DateTime(2027, 11, 7, 8, 30, 0, DateTimeKind.Utc);
            var second = first.AddHours(1);
            schedule.Check(first, pacific, 0); // A manual fallback already used the first occurrence.
            long before = AgendaStore.Revision;
            CalDavRunResult synced = CalDavSync.SyncNow(null);
            schedule.Check(first.AddSeconds(10), pacific, 0);
            schedule.Check(second.AddSeconds(-1), pacific, 0);
            bool firstOnly = notices.SequenceEqual(new[] { "回拨实例" });
            schedule.Check(second, pacific, 0);
            Check(report, "R12 CalDAV 两个 UID 共用一行，已发的首次 01:30 不重发，第二次按 UTC 提醒",
                firstOnly && notices.SequenceEqual(new[] { "回拨实例", "回拨实例" })
                && synced.Message.Contains("已同步") && AgendaStore.Revision > before
                && File.ReadAllBytes(AgendaStore.FilePath).SequenceEqual(original)
                && File.Exists(profile.StatePath + ".reminder-times") && AgendaStore.On(first.Date).Count == 2);
            schedule.Check(second.AddMinutes(1), pacific, 0);
            schedule.Check(second.AddMinutes(1).AddSeconds(15), pacific, 0);
            bool quiet = notices.Count == 2;
            schedule.Check(second.AddMinutes(1).AddSeconds(30), pacific, 0);
            Check(report, "R12 同一分钟内按远端秒级起点触发，不在分钟开始时提前",
                quiet && notices.SequenceEqual(new[] { "回拨实例", "回拨实例", "精确秒" }));

            service.Offline = true;
            DateTime tomorrow = first.Date.AddDays(1);
            bool saved = AgendaStore.Set(tomorrow, new List<string> { "11:00 离线编辑" }, AgendaStore.EditableBaseline(tomorrow));
            AgendaStore.Reload();
            notices.Clear();
            schedule = ReminderAuditTests.Schedule(notices);
            schedule.Check(first.AddSeconds(-1), pacific, 0);
            bool beforeFirst = notices.Count == 0;
            schedule.Check(first, pacific, 0);
            bool afterFirst = notices.Count == 1;
            schedule.Check(second, pacific, 0);
            Check(report, "R12 离线编辑无关行后重读，保留两个已验证时刻",
                saved && beforeFirst && afterFirst && notices.SequenceEqual(new[] { "回拨实例", "回拨实例" }));

            var unbound = new List<string>();
            schedule = ReminderAuditTests.Schedule(unbound);
            schedule.Check(first, pacific, 0);
            Settings.CalDav = CalDavProfile.Empty;
            schedule.Check(second, pacific, 0);
            Check(report, "R12 已缓存的第二实例在解绑后不再使用，仅保留本地行的第一次提醒",
                unbound.Count(text => text == "回拨实例") == 1);
            Settings.CalDav = profile;

            // A backup restore can replace the file and preserve its exact payload and write time.
            string provenance = AgendaSyncSnapshot.Read().Fingerprint;
            bool copied = ReminderAuditTests.CopyOverAgendaWithoutChangingBytesOrWriteTime();
            bool external = AgendaStore.CheckExternalChange();
            notices.Clear();
            schedule = ReminderAuditTests.Schedule(notices);
            schedule.Check(first, pacific, 0);
            schedule.Check(second, pacific, 0);
            Check(report, "R12 外部复制保留同样字节和写入时间时，旧来源记录仍失效",
                external && copied && AgendaSyncSnapshot.Read().Fingerprint != provenance
                && notices.Count(text => text == "回拨实例") == 1);
        }

        private static void TestOfflineManagerReminderEdits(DavFixture service, CalDavClient client, List<string> report)
        {
            service.Offline = false;
            service.ClearEvents();
            TimeZoneInfo pacific = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
            Settings.MainTzFollowSystem = false;
            Settings.MainTzId = pacific.Id;
            CalDavCalendar calendar = client.CreateCalendar(Brand.DisplayName);
            var profile = CalDavSync.SaveProfile(new CalDavProfile(service.Endpoint, Account, DpCred.Protect(Password), "", calendar.Url, pacific.Id));
            const string single = "2027-11-07|01:30 第二次", shared = "2027-11-07|01:30 两个实例";
            const string singleRenamed = "2027-11-07|01:30 第二次已改名", sharedRenamed = "2027-11-07|01:30 两个实例已改名";
            WriteAgenda(new[] { single, shared });
            service.SetEvent("single.ics", FoldBody("single", "第二次", "093000", "093500"));
            service.SetEvent("first.ics", FoldBody("first", "两个实例", "083000", "083500"));
            service.SetEvent("second.ics", FoldBody("second", "两个实例", "093000", "093500"));
            CalDavRunResult synced = CalDavSync.SyncNow(null);
            if (!synced.Message.Contains("已同步") || !File.Exists(profile.StatePath + ".reminder-times"))
                throw new InvalidOperationException("离线改名场景初始化失败：" + synced.Message);
            service.Offline = true;
            string error = AgendaStore.SaveManagerEdits(new List<AgendaStore.ManagerEdit>
            {
                new AgendaStore.ManagerEdit { OrigLine = single, Item = AgendaStore.ParseLine(singleRenamed) },
                new AgendaStore.ManagerEdit { OrigLine = shared, Item = AgendaStore.ParseLine(sharedRenamed) }
            });
            AgendaStore.Reload();
            var notices = new List<string>();
            ReminderSchedule schedule = ReminderAuditTests.Schedule(notices);
            var first = new DateTime(2027, 11, 7, 8, 30, 0, DateTimeKind.Utc);
            var second = first.AddHours(1);
            schedule.Check(first, pacific, 0);
            string[] atFirst = notices.ToArray();
            schedule.Check(second.AddSeconds(-1), pacific, 0);
            bool quiet = notices.SequenceEqual(atFirst);
            schedule.Check(second, pacific, 0);
            schedule.Check(second.AddSeconds(15), pacific, 0);
            Check(report, "离线改名后重读，仅对应第二次 01:30 的事件在 09:30Z 提醒一次"
                + "（第一次通知：" + string.Join(", ", atFirst) + "，全部：" + string.Join(", ", notices) + "）",
                error == null && quiet && AgendaEquals(singleRenamed, sharedRenamed)
                && !atFirst.Contains("第二次已改名") && notices.Count(text => text == "第二次已改名") == 1);
            Check(report, "一个本地行对应两个远端起点时，管理器改名保留完整时刻集合",
                atFirst.Count(text => text == "两个实例已改名") == 1 && notices.Count(text => text == "两个实例已改名") == 2);

            const string retimed = "2027-11-07|01:45 第二次已改名";
            string retimeError = AgendaStore.SaveManagerEdits(new List<AgendaStore.ManagerEdit>
            {
                new AgendaStore.ManagerEdit { OrigLine = singleRenamed, Item = AgendaStore.ParseLine(retimed) }
            });
            string resetError = AgendaStore.SaveManagerEdits(new List<AgendaStore.ManagerEdit>
            {
                new AgendaStore.ManagerEdit { OrigLine = retimed, Item = AgendaStore.ParseLine(singleRenamed) }
            });
            AgendaStore.Reload();
            notices.Clear();
            schedule = ReminderAuditTests.Schedule(notices);
            schedule.Check(first, pacific, 0);
            bool usedLocal = notices.Count(text => text == "第二次已改名") == 1;
            schedule.Check(second, pacific, 0);
            Check(report, "实际改时后再改回原时间，重新使用本地时刻，其他事件仍保留远端起点",
                retimeError == null && resetError == null && usedLocal && notices.Count(text => text == "第二次已改名") == 1
                && notices.Count(text => text == "两个实例已改名") == 2);
        }

        private static string FoldBody(string id, string title, string start, string end)
        {
            return CalendarBody("BEGIN:VEVENT", "UID:" + id + "@fixture", "DTSTAMP:20270101T000000Z", "SUMMARY:" + title,
                "DTSTART:20271107T" + start + "Z", "DTEND:20271107T" + end + "Z", "END:VEVENT");
        }

        private static void EditAgenda(string url, string from, string to)
        {
            CalDavProfile previous = Settings.CalDav;
            try
            {
                Settings.CalDav = new CalDavProfile(url, Account, "fixture", "", url, "UTC");
                string error = AgendaStore.SaveManagerEdits(new List<AgendaStore.ManagerEdit> {
                    new AgendaStore.ManagerEdit { OrigLine = from, Item = AgendaStore.ParseLine(to) }
                }, true);
                if (error != null) throw new InvalidOperationException(error);
            }
            finally { Settings.CalDav = previous; }
        }

        private static void WriteAgenda(IEnumerable<string> lines)
        {
            File.WriteAllLines(AgendaStore.FilePath, LocalOnly.Concat(lines), new UTF8Encoding(false));
            AgendaStore.Reload();
        }

        private static bool AgendaEquals(params string[] lines)
        {
            string[] raw = File.ReadAllLines(AgendaStore.FilePath);
            return raw.Take(LocalOnly.Length).SequenceEqual(LocalOnly) && raw.Skip(LocalOnly.Length).OrderBy(row => row, StringComparer.Ordinal)
                .SequenceEqual(lines.OrderBy(row => row, StringComparer.Ordinal));
        }

        private static T Expect<T>(Action call) where T : Exception
        {
            try { call(); }
            catch (T ex)
            {
                if (ex.GetType() == typeof(T)) return ex;
                throw;
            }
            throw new InvalidOperationException("自测未捕获预期异常 " + typeof(T).Name);
        }

        private static void Check(List<string> report, string label, bool condition)
        {
            if (!condition) throw new InvalidOperationException(label);
            report.Add("[PASS] " + label);
        }

        private static string CalendarBody(params string[] lines)
        {
            return "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Tickumo//CalDAV Self Test//EN\r\n"
                + string.Join("\r\n", lines) + "\r\nEND:VCALENDAR\r\n";
        }

        private static string RichBody(string location)
        {
            return CalendarBody("BEGIN:VEVENT", "UID:rich@fixture", "DTSTAMP:20300501T000000Z", "SUMMARY:外部日程",
                "DTSTART:20300508T100000Z", "DTEND:20300508T113000Z", "LOCATION:" + location,
                "BEGIN:VALARM", "ACTION:DISPLAY", "DESCRIPTION:提醒", "TRIGGER:-PT15M", "END:VALARM", "END:VEVENT");
        }

        private sealed class DavFixture : IDisposable
        {
            private static readonly XNamespace D = "DAV:";
            private static readonly XNamespace C = "urn:ietf:params:xml:ns:caldav";
            private const string Home = "/calendars/fixture/";
            private const string Sub = Home + "subscribed/";
            private static readonly string Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Account + ":" + Password));
            private readonly Dictionary<string, CalDavResource> _events = new Dictionary<string, CalDavResource>();
            private readonly object _gate = new object();
            private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly Thread _thread;
            private string _calendar;
            private string _racePath, _raceBody;
            private int _etag, _writes;
            private volatile Exception _error;
            private volatile bool _stopping, _dropReport;
            public volatile bool Offline, DropNextReportAfterWrite, IncompleteNextReport, HideNextReport, ExpandedReportSeen, StripNextCountdown;
            public readonly DateTime FirstOccurrence = DateTime.UtcNow.Date;
            public readonly string Endpoint;
            public string Subscription { get { return Endpoint.TrimEnd('/') + Sub; } }
            public int WriteCount { get { lock (_gate) return _writes; } }

            public DavFixture()
            {
                _listener.Start();
                Endpoint = "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture) + "/";
                _thread = new Thread(Serve) { IsBackground = true };
                _thread.Start();
            }

            public void SetEvent(string file, string body) { lock (_gate) Record(_calendar + file, body); }
            public string GetEvent(string file) { lock (_gate) return _events[_calendar + file].Body; }
            public void ClearEvents() { lock (_gate) _events.Clear(); }
            public void RestoreReports() { _dropReport = false; }
            public void RaceOnPut(string file, string body) { lock (_gate) { _racePath = _calendar + file; _raceBody = body; } }

            public void VerifyHealthy()
            {
                if (_error != null) throw new InvalidOperationException("自测 CalDAV 服务异常。", _error);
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
                    {
                        using (TcpClient connection = _listener.AcceptTcpClient())
                        {
                            if (Offline) continue;
                            connection.ReceiveTimeout = connection.SendTimeout = 4000;
                            using (NetworkStream stream = connection.GetStream())
                            {
                                FixtureHttpRequest request = FixtureHttpRequest.Read(stream);
                                lock (_gate) Handle(stream, request);
                            }
                        }
                    }
                }
                catch (SocketException ex) { if (!_stopping) _error = ex; }
                catch (Exception ex) { _error = ex; }
            }

            private void Handle(NetworkStream stream, FixtureHttpRequest request)
            {
                if (request.Method == "GET" && string.IsNullOrEmpty(request.Header("Authorization")))
                {
                    if (request.Path == "/private-feed.ics")
                        Reply(stream, 200, CalendarBody("X-WR-CALNAME:测试订阅", "BEGIN:VEVENT", "UID:read-only",
                            "DTSTART;VALUE=DATE:" + FirstOccurrence.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
                            "SUMMARY:测试日程", "END:VEVENT"));
                    else Reply(stream, 200, "<html>Login</html>");
                    return;
                }
                if (request.Header("Authorization") != Authorization)
                {
                    Reply(stream, 401, extra: "WWW-Authenticate: Basic realm=\"Tickumo selftest\"\r\n");
                    return;
                }
                switch (request.Method)
                {
                    case "PROPFIND": Find(stream, request.Path); break;
                    case "MKCALENDAR":
                        if (!request.Path.StartsWith(Home, StringComparison.Ordinal) || !request.Body.Contains(Brand.DisplayName))
                            throw new InvalidDataException("MKCALENDAR 请求路径或显示名称有误。");
                        _calendar = request.Path;
                        Reply(stream, 201);
                        break;
                    case "REPORT":
                        if (_dropReport) return;
                        Report(stream, request);
                        break;
                    case "PUT":
                        if (_racePath == request.Path) { Record(_racePath, _raceBody); _racePath = _raceBody = null; }
                        Change(stream, request);
                        break;
                    case "DELETE": Change(stream, request); break;
                    default: Reply(stream, 405); break;
                }
            }

            private void Change(NetworkStream stream, FixtureHttpRequest request)
            {
                if (_calendar == null || !request.Path.StartsWith(_calendar, StringComparison.Ordinal)) { Reply(stream, 403); return; }
                CalDavResource existing;
                _events.TryGetValue(request.Path, out existing);
                bool create = request.Method == "PUT" && request.Header("If-None-Match") == "*";
                if (create ? existing != null : existing == null || request.Header("If-Match") != existing.ETag)
                {
                    Reply(stream, 412);
                    return;
                }
                if (request.Method == "DELETE") _events.Remove(request.Path);
                else
                {
                    string body = request.Body;
                    if (StripNextCountdown)
                    {
                        StripNextCountdown = false;
                        body = body.Replace("X-TICKUMO-COUNTDOWN:1\r\n", "");
                    }
                    Record(request.Path, body);
                }
                _writes++;
                if (DropNextReportAfterWrite) { DropNextReportAfterWrite = false; _dropReport = true; }
                Reply(stream, create ? 201 : 204);
            }

            private void Record(string path, string body)
            {
                _events[path] = new CalDavResource { Href = path, ETag = "\"rev-" + (++_etag).ToString(CultureInfo.InvariantCulture) + "\"", Body = body };
            }

            private void Find(NetworkStream stream, string path)
            {
                switch (path)
                {
                    case "/.well-known/caldav": Reply(stream, 301, extra: "Location: /dav/\r\n"); return;
                    case "/dav/": Multi(stream, Row(path, new XElement(D + "current-user-principal", new XElement(D + "href", "/principal/")))); return;
                    case "/principal/": Multi(stream, Row(path, new XElement(C + "calendar-home-set", new XElement(D + "href", Home)))); return;
                    case Home:
                        Multi(stream, Row(path, new XElement(D + "resourcetype", new XElement(D + "collection"))),
                            CalendarRow(Sub, "已订阅", false), _calendar == null ? null : CalendarRow(_calendar, Brand.DisplayName, true));
                        return;
                    case Sub: Multi(stream, CalendarRow(Sub, "已订阅", false)); return;
                }
                if (path == _calendar) Multi(stream, CalendarRow(path, Brand.DisplayName, true));
                else Reply(stream, 404);
            }

            private static XElement CalendarRow(string path, string name, bool write)
            {
                return Row(path, new XElement(D + "resourcetype", new XElement(D + "collection"), new XElement(C + "calendar")),
                    new XElement(D + "displayname", name), new XElement(D + "current-user-privilege-set",
                        new XElement(D + "privilege", new XElement(D + (write ? "write" : "read")))));
            }

            private void Report(NetworkStream stream, FixtureHttpRequest request)
            {
                if (request.Path == Sub)
                {
                    XElement query = XElement.Parse(request.Body);
                    if (query.Descendants(C + "expand").Count() != 1 || query.Descendants(C + "time-range").Count() != 1)
                        throw new InvalidDataException("订阅缺少有界的服务器端展开请求。");
                    ExpandedReportSeen = true;
                    string first = FormatDate(FirstOccurrence), next = FormatDate(FirstOccurrence.AddDays(7));
                    string body = CalendarBody("BEGIN:VEVENT", "UID:weekly@fixture", "DTSTAMP:20250101T000000Z", "SUMMARY:每周订阅", "DTSTART;VALUE=DATE:" + first,
                        "DTEND;VALUE=DATE:" + FormatDate(FirstOccurrence.AddDays(2)), "END:VEVENT", "BEGIN:VEVENT", "UID:weekly@fixture",
                        "DTSTAMP:20250101T000000Z", "SUMMARY:每周订阅", "RECURRENCE-ID;VALUE=DATE:" + next, "DTSTART;VALUE=DATE:" + next, "END:VEVENT");
                    Multi(stream, Row(Sub + "weekly.ics", new XElement(C + "calendar-data", body)));
                    return;
                }
                if (request.Path != _calendar) { Reply(stream, 404); return; }
                if (HideNextReport) { HideNextReport = false; Multi(stream); return; }
                IEnumerable<XElement> rows = _events.Values.Select(item => Row(item.Href,
                    new XElement(D + "getetag", item.ETag), new XElement(C + "calendar-data", item.Body)));
                if (IncompleteNextReport)
                {
                    IncompleteNextReport = false;
                    rows = rows.Take(1).Concat(new[] { new XElement(D + "response", new XElement(D + "href", _calendar),
                        new XElement(D + "status", "HTTP/1.1 507 Insufficient Storage")) });
                }
                Multi(stream, rows.ToArray());
            }

            private static string FormatDate(DateTime day) { return day.ToString("yyyyMMdd", CultureInfo.InvariantCulture); }

            private static XElement Row(string path, params XElement[] properties)
            {
                return new XElement(D + "response", new XElement(D + "href", path), new XElement(D + "propstat",
                    new XElement(D + "prop", properties), new XElement(D + "status", "HTTP/1.1 200 OK")));
            }

            private static void Multi(NetworkStream stream, params XElement[] rows)
            {
                Reply(stream, 207, new XElement(D + "multistatus", rows).ToString(SaveOptions.DisableFormatting));
            }

            private static void Reply(NetworkStream stream, int status, string xml = "", string extra = "")
            {
                byte[] body = Encoding.UTF8.GetBytes(xml);
                byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 " + status.ToString(CultureInfo.InvariantCulture)
                    + " Fixture\r\nConnection: close\r\nContent-Type: application/xml; charset=utf-8\r\nContent-Length: "
                    + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" + extra + "\r\n");
                stream.Write(header, 0, header.Length);
                if (body.Length > 0) stream.Write(body, 0, body.Length);
            }
        }
    }
}
