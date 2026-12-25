using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ChinaClock
{
    internal static class FeishuAuditTests
    {
        internal static void Run(Action<string, bool, string> check)
        {
            const string remote = "permission\r\nMainTzId=UTC\nprivate-marker\0";
            bool summaries = Enum.GetNames(typeof(FeishuErrorKind)).All(kind =>
            {
                string safe = FeishuSync.StoredError(remote, kind);
                return safe.Length > 0 && safe.Length <= 64 && safe == FeishuSync.StoredError(safe, kind)
                    && !safe.Any(char.IsControl) && !safe.Contains("private-marker") && !safe.Contains("MainTzId");
            });
            check("飞书各类错误只持久化短单行摘要，兼容仅提供历史错误文本的权限分类",
                summaries && FeishuSync.StoredError(remote, "").Contains("权限") && FeishuSync.StoredError("", "") == "", "");
            TestPagination(check);
            TestMoves(check);
            TestDeleteProtection(check);
            TestHeldDeletesAndUnreadable(check);
            TestAnnualAndRecovery(check);
        }

        private static Dictionary<string, object> Obj(string json)
        {
            return Json.Obj(Json.Parse(json));
        }

        private static void TestPagination(Action<string, bool, string> check)
        {
            const string cursor = "next +/%";
            string first = Page(true, cursor, Enumerable.Range(0, 500).Select(i => "evt-" + i));
            string last = Page(false, null, new[] { "evt-500" });
            var ids = new List<string>();
            var events = new List<Dictionary<string, object>>();
            var requested = new List<string>();
            string error;
            bool complete = FeishuApi.ReadEventPages(token =>
            {
                requested.Add(token);
                return token == null ? first : last;
            }, ids, events, out error);
            string endpoint = FeishuApi.EventPageUrl("cal@fixture", cursor);
            check("飞书分页读取 501 条日程，按 anchor_time 和原样游标完成",
                complete && ids.Count == 501 && events.Count == 501 && requested.SequenceEqual(new[] { null, cursor })
                && endpoint.Contains("anchor_time=1") && endpoint.Contains(Uri.EscapeDataString(cursor))
                && !endpoint.Contains("start_time") && !endpoint.Contains("end_time") && !endpoint.Contains("sync_token"), error);

            string[][] invalid =
            {
                new[] { "{\"code\":0,\"data\":{\"has_more\":false}}" },
                new[] { "{\"code\":0,\"data\":{\"items\":[]}}" },
                new[] { "{\"code\":0,\"data\":{\"items\":[],\"has_more\":\"false\"}}" },
                new[] { "{\"code\":0,\"data\":{\"items\":[{}],\"has_more\":false}}" },
                new[] { first, null },
                new[] { first, "{\"code\":0,\"data\":{\"items\":[" },
                new[] { Page(true, null, new[] { "e" }) },
                new[] { Page(true, cursor, new[] { "e" }), Page(true, cursor, new[] { "f" }) },
                new[] { Page(true, cursor, new[] { "e" }), Page(false, null, new[] { "e" }) }
            };
            bool rejected = true;
            foreach (string[] pages in invalid)
            {
                int index = 0;
                bool accepted = FeishuApi.ReadEventPages(token => index < pages.Length ? pages[index++] : null, ids, events, out error);
                rejected &= !accepted && ids.Count == 0 && events.Count == 0;
            }
            check("飞书残缺响应、页状态错误、游标异常及重复 ID 均不输出部分列表", rejected, "");

            Dictionary<string, object> item;
            bool absence = FeishuApi.ReadEventLookup(null, 193001, "e", out item) && item == null
                && FeishuApi.ReadEventLookup(null, 193003, "e", out item) && item == null
                && !FeishuApi.ReadEventLookup(null, 0, "e", out item) // generic HTTP 404 without business code
                && !FeishuApi.ReadEventLookup(null, 191000, "e", out item)
                && !FeishuApi.ReadEventLookup(null, 193002, "e", out item)
                && FeishuApi.ReadEventLookup(Obj("{\"code\":0,\"data\":{\"event\":{\"event_id\":\"e\"}}}"), 0, "e", out item)
                && item != null;
            check("飞书列表外事件以资源级查询区分仍存在、日程删除与日历/权限异常", absence, "");

            bool safe;
            bool noInvitees = FeishuApi.ReadInviteeProtection(Obj("{\"code\":0,\"data\":{\"items\":[],\"has_more\":false}}"), out safe) && safe
                && FeishuApi.ReadInviteeProtection(Obj("{\"code\":0,\"data\":{\"items\":[{\"is_organizer\":true}],\"has_more\":false}}"), out safe) && safe
                && FeishuApi.ReadInviteeProtection(Obj("{\"code\":0,\"data\":{\"items\":[{\"is_organizer\":false}],\"has_more\":false}}"), out safe) && !safe
                && FeishuApi.ReadInviteeProtection(Obj("{\"code\":0,\"data\":{\"items\":[],\"has_more\":true}}"), out safe) && !safe
                && !FeishuApi.ReadInviteeProtection(Obj("{\"code\":0,\"data\":{\"items\":[]}}"), out safe)
                && FeishuApi.ReadInviteeProtection(null, out safe, 194001) && !safe
                && FeishuApi.ReadInviteeProtection(null, out safe, 193002) && !safe
                && !FeishuApi.ReadInviteeProtection(null, out safe, 190004);
            check("飞书删除前需完整确认只有组织者或无参与人", noInvitees, "");
        }

        private static string Page(bool more, string token, IEnumerable<string> ids)
        {
            return "{\"code\":0,\"data\":{\"has_more\":" + (more ? "true" : "false")
                + ",\"page_token\":" + Json.Encode(token) + ",\"items\":["
                + string.Join(",", ids.Select(id => "{\"event_id\":" + Json.Encode(id) + "}")) + "]}}";
        }

        private static void TestMoves(Action<string, bool, string> check)
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
            var today = new DateTime(2027, 1, 1);
            const string gap = "2027-03-14|02:30 跳时";
            const string fold = "2027-11-07|01:30 回拨";
            var folded = Obj(FeishuCalMap.LineToEventBody(fold, zone, today));
            var foldStart = Json.Obj(Json.Val(folded, "start_time"));
            long expectedFold = EpochSeconds(new DateTime(2027, 11, 7, 8, 30, 0, DateTimeKind.Utc));
            check("飞书夏令时空档保留本地，回拨选较早 UTC 实例，可完整回读",
                FeishuCalMap.LineToEventBody(gap, zone, today) == null && Json.Str(foldStart, "timestamp") == expectedFold.ToString(CultureInfo.InvariantCulture)
                && FeishuCalMap.EventToLine(folded, zone, today) == fold, "");

            const string span = "2027-03-13 2027-03-15|9:00 跨跳时出差";
            var spanning = Obj(FeishuCalMap.LineToEventBody(span, zone, today));
            check("飞书带时间跨天日程跨夏令时仍保留含端区间和提醒时间",
                FeishuCalMap.EventToLine(spanning, zone, today) == span, "");
            var oldSpan = Obj(FeishuCalMap.LineToEventBody("2027-03-13|9:00 跨跳时出差", zone, today));
            oldSpan["description"] = "[刻豆]时宽1";
            string oldProjection = FeishuCalMap.EventToLine(oldSpan, zone, today);
            check("飞书旧版一小时截断形状可识别，带新同步标记的主动缩短不按旧故障处理",
                FeishuCalMap.LikelyLegacyShortSpan(oldSpan, span, oldProjection)
                && !FeishuCalMap.LikelyLegacyShortSpan(Obj(FeishuCalMap.LineToEventBody(oldProjection, zone, today)), span, oldProjection), "");
            bool allHours = true;
            foreach (string time in new[] { "09:00", "23:00", "23:30" })
            {
                string prior = "2030-01-10 2030-01-12|" + time + " 出差";
                var old = Obj(FeishuCalMap.LineToEventBody("2030-01-10|" + time + " 出差", TimeZoneInfo.Utc, today));
                var from = Json.Obj(Json.Val(old, "start_time"));
                long end = long.Parse(Json.Str(from, "timestamp"), CultureInfo.InvariantCulture) + 3600;
                Json.Obj(Json.Val(old, "end_time"))["timestamp"] = end.ToString(CultureInfo.InvariantCulture);
                old["description"] = "旧版附注";
                string current = FeishuCalMap.EventToLine(old, TimeZoneInfo.Utc, today);
                allHours &= FeishuCalMap.LikelyLegacyShortSpan(old, prior, current)
                    && AgendaStore.ParseLine(current).IsMultiDay == (time == "23:30");
                old["description"] = "说明\r\n[刻豆]同步\r\n保留的用户备注";
                allHours &= !FeishuCalMap.LikelyLegacyShortSpan(old, prior, current);
            }
            check("飞书旧版 09:00、23:00、23:30 一小时截断保护跨午夜，保留带备注的新标记事件", allHours, "");

            const string original = "2027-01-10|09:00 会议";
            long begin = EpochSeconds(new DateTime(2027, 1, 10, 9, 0, 0, DateTimeKind.Utc));
            var rich = Obj(FeishuCalMap.LineToEventBody(original, TimeZoneInfo.Utc, today));
            Json.Obj(Json.Val(rich, "end_time"))["timestamp"] = (begin + 7200).ToString(CultureInfo.InvariantCulture);
            rich["description"] = "手机端补充的富文本";
            rich["location"] = new Dictionary<string, object> { { "name", "会议室" } };
            rich["reminders"] = new List<object> { new Dictionary<string, object> { { "minutes", 7d } } };
            var rename = Obj(FeishuCalMap.LineToPatchBody(rich, original, "2027-01-10|09:00 新标题", TimeZoneInfo.Utc, today));
            var move = Obj(FeishuCalMap.LineToPatchBody(rich, original, "2027-01-10|10:00 会议", TimeZoneInfo.Utc, today));
            check("飞书纯改名不发送时间或附加字段，改开始时间保留原两小时时长",
                rename != null && rename.Count == 2 && Json.Str(rename, "summary") == "新标题"
                && move != null && move.Count == 3 && !move.ContainsKey("summary")
                && Json.Str(Json.Obj(Json.Val(move, "start_time")), "timestamp") == (begin + 3600).ToString(CultureInfo.InvariantCulture)
                && Json.Str(Json.Obj(Json.Val(move, "end_time")), "timestamp") == (begin + 10800).ToString(CultureInfo.InvariantCulture)
                && !FeishuCalMap.CanDelete(rich), "");

            var remote = new List<CalendarReconciler.RemoteEvent> {
                new CalendarReconciler.RemoteEvent { Id = "e1", Line = original },
                new CalendarReconciler.RemoteEvent { Id = "e2", Line = original }
            };
            var baseline = new Dictionary<string, string> { { "e1", original }, { "e2", original } };
            var plan = CalendarReconciler.Reconcile(new List<string> { "2027-01-10|09:00 新标题" }, remote, baseline);
            check("飞书两个远端 ID 投影同一行时，不能猜测改名目标或删除任一事件",
                plan.PatchIds.Count == 0 && plan.DeleteIds.Count == 0 && plan.CreateLines.Count == 1
                && plan.NewState.Count == 2 && plan.AddLocal.Contains(original), "");
        }

        private static void TestDeleteProtection(Action<string, bool, string> check)
        {
            const string standard = "{\"event_id\":\"series\",\"organizer_calendar_id\":\"cal\",\"summary\":\"Event\","
                + "\"start_time\":{\"date\":\"2030-12-25\"},\"end_time\":{\"date\":\"2030-12-25\"},"
                + "\"color\":-1,\"visibility\":\"default\",\"free_busy_status\":\"busy\",\"attendee_ability\":\"none\"}";
            var ordinary = Obj(standard);
            var detailed = Obj(standard);
            detailed["source"] = "calendar";
            bool samePlainEvent = FeishuCalMap.CanDelete(ordinary) && FeishuCalMap.CanDelete(detailed)
                && FeishuCalMap.SameDeleteTarget(ordinary, detailed);
            Json.Obj(Json.Val(detailed, "end_time"))["date"] = "2030-12-26";
            bool changedTime = !FeishuCalMap.SameDeleteTarget(ordinary, detailed);
            var custom = Obj(standard);
            custom["color"] = -11034625d;
            var customField = Obj(standard);
            customField["new_vendor_metadata"] = "keep";
            var master = Obj(standard);
            master["recurrence"] = "FREQ=YEARLY";
            var child = Obj(standard);
            child["recurring_event_id"] = "series";
            check("飞书保留重复主事件、例外、自定义颜色和未知属性，且识别删前时段变化",
                samePlainEvent && changedTime && !FeishuCalMap.CanDelete(master) && !FeishuCalMap.CanDelete(child)
                && !FeishuCalMap.CanDelete(custom) && !FeishuCalMap.CanDelete(customField), "");
        }

        // D2: a local deletion withheld only because of unrelated new rows in the same round
        // must be counted for the status text, without expanding remote deletion.
        // D1: a remote resource that cannot be parsed stays a protected placeholder:
        // local rows and state are kept as-is, nothing is deleted or re-imported.
        private static void TestHeldDeletesAndUnreadable(Action<string, bool, string> check)
        {
            const string original = "2027-02-01|08:00 原日程";
            const string fresh = "2027-02-01|09:00 同轮新增";
            const string locallyDeleted = "2027-02-02|08:00 已在本地删除";
            var remoteRows = new List<CalendarReconciler.RemoteEvent> {
                new CalendarReconciler.RemoteEvent { Id = "e1", Line = original } };
            var baseline = new Dictionary<string, string> { { "e1", original } };
            var pure = CalendarReconciler.Reconcile(new List<string>(), remoteRows, baseline);
            var held = CalendarReconciler.Reconcile(new List<string> { fresh }, remoteRows, baseline);
            check("本地删除遇同轮无关新增时暂缓传播并计数提示，不撤销远端数据",
                pure.DeleteIds.Count == 1 && pure.HeldLocalDeletes == 0
                && held.DeleteIds.Count == 0 && held.HeldLocalDeletes == 1
                && held.AddLocal.Contains(original) && held.NewState["e1"] == original
                && held.CreateLines.Contains(fresh), "");

            var deferred = CalendarReconciler.Reconcile(new List<string> { original },
                new List<CalendarReconciler.RemoteEvent> { new CalendarReconciler.RemoteEvent { Id = "e3", Line = "", Unreadable = true } },
                new Dictionary<string, string> { { "e3", locallyDeleted } });
            var mixed = CalendarReconciler.Reconcile(new List<string> { original },
                new List<CalendarReconciler.RemoteEvent> {
                    new CalendarReconciler.RemoteEvent { Id = "e1", Line = original },
                    new CalendarReconciler.RemoteEvent { Id = "e2", Line = "", Unreadable = true } },
                baseline);
            check("无法解析的远端资源按受保护占位保留：状态与本地行不动，不导入也不删除",
                deferred.NewState["e3"] == locallyDeleted && deferred.DeleteIds.Count == 0
                && deferred.AddLocal.Count == 0 && deferred.RemoveLocal.Count == 0
                && mixed.NewState["e1"] == original && mixed.NewState["e2"] == ""
                && mixed.CreateLines.Count == 0 && mixed.PatchIds.Count == 0, "");
        }

        private static void TestAnnualAndRecovery(Action<string, bool, string> check)
        {
            const string annual = "每年 12-25|年度活动";
            var before = new DateTime(2029, 12, 26);
            var body = Obj(FeishuCalMap.LineToEventBody(annual, TimeZoneInfo.Utc, before));
            string ownership = Json.Str(body, "description");
            body["description"] = "服务端创建";
            bool future = FeishuCalMap.EventToLine(body, TimeZoneInfo.Utc, before) == ""
                && FeishuCalMap.EventToLine(body, TimeZoneInfo.Utc, new DateTime(2030, 12, 25)) == annual;
            body["description"] = ownership;
            check("飞书外部未来年度系列到首个 DTSTART 才导入，自建年度行仍无损往返",
                future && FeishuCalMap.EventToLine(body, TimeZoneInfo.Utc, before) == annual, "");
            var samara = TimeZoneInfo.FindSystemTimeZoneById("Russia Time Zone 3");
            const string timedAnnual = "每年 12-25|09:00 年度活动";
            var timed = Obj(FeishuCalMap.LineToEventBody(timedAnnual, samara, before));
            check("现有 UTC+4 时区配置的飞书定时年历正确映射萨马拉",
                Json.Str(Json.Obj(Json.Val(timed, "start_time")), "timezone") == "Europe/Samara"
                && FeishuCalMap.EventToLine(timed, samara, before) == timedAnnual, "");

            const string ordinary = "2029-12-26|离线新增";
            var posted = Obj(FeishuCalMap.LineToEventBody(ordinary, TimeZoneInfo.Utc, before));
            posted["organizer_calendar_id"] = "calendar";
            string line = FeishuCalMap.EventToLine(posted, TimeZoneInfo.Utc, before);
            var local = new List<string> { ordinary };
            var snapshot = new List<CalendarReconciler.RemoteEvent> { new CalendarReconciler.RemoteEvent { Id = "e", Line = line } };
            var first = CalendarReconciler.Reconcile(local, snapshot, new Dictionary<string, string>());
            var second = CalendarReconciler.Reconcile(local, snapshot, first.NewState);
            check("飞书首次回读认领已成功的 POST 和属主，连续两轮均零额外远端写入",
                FeishuCalMap.HasOwnershipMarker(posted, "calendar") && FeishuCalMap.CanDelete(posted)
                && first.CreateLines.Count + first.PatchIds.Count + first.DeleteIds.Count == 0
                && second.CreateLines.Count + second.PatchIds.Count + second.DeleteIds.Count == 0, "");
        }

        private static long EpochSeconds(DateTime utc)
        {
            return (long)(utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }
    }
}
