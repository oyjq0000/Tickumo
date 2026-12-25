using System;
using System.IO;
using System.Linq;

namespace ChinaClock
{
    internal static class IcsTests
    {
        private static string Calendar(string events)
        {
            return "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nX-WR-CALNAME:课程\\,日历\r\n" + events + "END:VCALENDAR\r\n";
        }

        private static string Event(string id, string timing)
        {
            return "BEGIN:VEVENT\r\nUID:" + id + "\r\n" + timing + "\r\nEND:VEVENT\r\n";
        }

        internal static void Run(Action<string, bool, string> check)
        {
            try
            {
                var zone = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
                Func<string, ICalendar.Feed> read = body =>
                    ICalendar.ReadFeed(Calendar(body), zone, new DateTime(2026, 1, 1), new DateTime(2027, 1, 1));
                string two = Event("one", "DTSTART:20261216T163000Z\r\nSUMMARY:跨时\r\n 区")
                    + Event("two", "DTSTART;VALUE=DATE:20261221\r\nDTEND;VALUE=DATE:20261224\r\nSUMMARY:假期");
                var parsed = read(two);
                check("ICS 多 UID、折行、转义和 UTC 跨日", parsed.Name == "课程,日历" && parsed.Items.Count == 2
                    && parsed.Items[0].Text == "跨时区" && parsed.Items[0].Time == "00:30" && parsed.Items[0].Date.Day == 17, "");
                check("ICS 全天结束日不计入行程", parsed.Items[1].EndDate.Day == 23 && parsed.Items[1].Time == null, "");
                var eastern = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
                var overlap = new DateTime(2026, 11, 1);
                var repeated = ICalendar.ReadFeed(Calendar(Event("fall", "DTSTART:20261101T063000Z\r\nSUMMARY:第二次一点半")),
                    eastern, overlap, overlap.AddDays(1)).Items.Single().Copy(overlap);
                string tip = AgendaView.FormatTip(new[] { repeated }, new DateTime(2026, 11, 1, 6, 15, 0, DateTimeKind.Utc), eastern, 1);
                check("ICS 夏令时回拨后仍按真实起点计算倒计时", tip.Contains("01:30") && tip.Contains("15 分钟后"), tip);
                var today = new DateTime(2026, 12, 22);
                var preview = new IcsView(Calendar(two + Event("newyear", "DTSTART;VALUE=DATE:20270101")), zone, today);
                var upcoming = preview.Upcoming().ToList();
                check("ICS 预览按事件计数，跨天只列一次，今天起保留进行中的日程",
                    preview.Items.Count == 3 && preview.Days.Count == 5 && upcoming.Count == 2
                    && upcoming[0].Text == "假期" && upcoming[1].Date == new DateTime(2027, 1, 1), "");
                check("ICS 预览按筛选定位跨天日程，全部跳转到首日，今天起跳转到当天",
                    preview.DisplayDate(upcoming[0], false) == today.AddDays(-1)
                    && preview.DisplayDate(upcoming[0], true) == today
                    && preview.DisplayDate(upcoming[1], true) == upcoming[1].Date, "");
                var span = new IcsView(Calendar(Event("long", "DTSTART;VALUE=DATE:20260101\r\nDTEND;VALUE=DATE:20261225")), zone, today);
                check("ICS 超长日程始终跳到可见范围内", span.Items.Count == 1
                    && span.DisplayDate(span.Items[0], false) == span.FirstDate && span.Days.ContainsKey(span.FirstDate), "");
                var past = new IcsView(Calendar(two), zone, new DateTime(2026, 12, 24));
                check("ICS 只有历史日程时仍可查看全部", !past.Upcoming().Any() && past.Items.Count == 2, "");
                bool rejected = false;
                try { ICalendar.ReadOccurrences(Calendar(two), zone); } catch (FormatException) { rejected = true; }
                check("CalDAV 单资源继续拒绝混合 UID", rejected, "");
                string weekly = Event("s", "DTSTART;TZID=Asia/Shanghai:20260105T093000\r\nSUMMARY:晨会\r\n"
                    + "RRULE:FREQ=WEEKLY;BYDAY=MO,WE;COUNT=6\r\nEXDATE;TZID=Asia/Shanghai:20260107T093000\r\n"
                    + "RDATE;TZID=Asia/Shanghai:20260123T093000")
                    + Event("s", "RECURRENCE-ID:20260112T013000Z\r\nDTSTART:20260113T020000Z")
                    + Event("s", "RECURRENCE-ID;TZID=Asia/Shanghai:20260114T093000\r\nSTATUS:CANCELLED");
                var moved = read(weekly).Items;
                check("ICS 周例会跳过例外、保留加场、取消与单次改期", string.Join(",", moved.Select(i => i.Date.Day)) == "5,13,19,21,23"
                    && moved[1].Time == "10:00" && moved[1].Text == "晨会", "");
                var dst = read(Event("us", "DTSTART;TZID=America/New_York:20260302T090000\r\nRRULE:FREQ=WEEKLY;COUNT=2")).Items;
                check("ICS 按源时区重复并跨夏令时转换", dst.Count == 2 && dst[0].Time == "22:00" && dst[1].Time == "21:00", "");
                var monthly = read(Event("m", "DTSTART;VALUE=DATE:20260130\r\nRRULE:FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1;COUNT=3")).Items;
                check("ICS 每月最后一个工作日", monthly.Count == 3 && monthly[1].Date == new DateTime(2026, 2, 27), "");
                var yearly = read(Event("y", "DTSTART;VALUE=DATE:19800511\r\nRRULE:FREQ=YEARLY;BYMONTH=5;BYDAY=2SU")).Items;
                check("ICS 跨多年按月和序数星期重复", yearly.Count == 1 && yearly[0].Date == new DateTime(2026, 5, 10), "");
                var daily = read(Event("d", "DTSTART:20260101T043000Z\r\nRRULE:FREQ=DAILY;INTERVAL=2;UNTIL=20260105T043000Z")).Items;
                check("ICS 每隔一天且包含截止时刻", daily.Count == 3 && daily[2].Date.Day == 5, "");
                var mixed = read(two + Event("h", "DTSTART:20260903T010000Z\r\nRRULE:FREQ=HOURLY"));
                check("ICS 跳过不支持的规则并记录提示", mixed.Skipped == 1 && mixed.Items.Count == 2, "");
                check("ICS 空日历可订阅", read("").Items.Count == 0, "");
                check("ICS webcal 转为 HTTPS 并保留编码", IcsClient.Address("webcal://example.org/a%23b?c=A%2BB").AbsoluteUri
                    == "https://example.org/a%23b?c=A%2BB", "");
                int blocked = 0;
                foreach (string url in new[] { "file:///C:/private.ics", "http://example.org/abc", "https://a:b@example.org/", "https://example.org/#x" })
                    try { IcsClient.Address(url); } catch (ArgumentException) { blocked++; }
                check("ICS 拒绝本地文件、明文外网、内嵌凭据及片段", blocked == 4, "");
            }
            catch (Exception ex) { check("ICS 日历订阅", false, ex.ToString()); }
        }

        internal static void CheckTransport(string endpoint, string path, Action<string, bool> check)
        {
            var uri = new Uri(endpoint + "private-feed.ics");
            var source = new IcsSource(path, uri, "", 2);
            var zone = TimeZoneInfo.Utc;
            source.Accept(source.Prepare(false, zone));
            string cache = File.ReadAllText(path);
            check("ICS 通过 HTTP 回环读取，链接和缓存加密保存", source.Name == "测试订阅" && source.View.Count == 1
                && !cache.Contains("private-feed") && !cache.Contains("测试订阅") && !cache.Contains("VEVENT"));
            var loaded = IcsSource.ReadHeader(path);
            loaded.Accept(loaded.Prepare(true, zone));
            check("ICS 离线启动可还原日程和颜色", loaded.Url == uri && loaded.ColorIndex == 2 && loaded.View.Count == 1);
            bool failed = false;
            try
            {
                var broken = new IcsSource(path, new Uri(endpoint + "invalid-feed.ics"), "bad", 0);
                broken.Accept(broken.Prepare(false, zone));
            }
            catch (FormatException) { failed = true; }
            check("ICS 返回网页时保留有效订阅缓存", failed && File.ReadAllText(path) == cache);
        }
    }
}
