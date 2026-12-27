using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ChinaClock
{
    // 只排列用于显示的发生记录，原文件、编辑基线和提醒队列保持各自顺序。
    internal static class AgendaView
    {
        internal static int Minute(AgendaItem item)
        {
            DateTime time;
            return !item.Continuation && item.Time != null
                && DateTime.TryParseExact(item.Time, "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time)
                ? time.Hour * 60 + time.Minute : -1;
        }

        internal static List<AgendaItem> Sort(IEnumerable<AgendaItem> items)
        {
            // LINQ 的稳定排序保留同一时刻的来源顺序，全天及跨天续日放在定时项后。
            return items.OrderBy(i => i.Date).ThenBy(i =>
            {
                int minute = Minute(i);
                return minute < 0 ? 1440 : minute;
            }).ToList();
        }

        private static IEnumerable<AgendaItem> Subscriptions(DateTime day)
        {
            return CalDavSubscription.On(day).Concat(IcsSubscriptions.On(day));
        }

        internal static List<AgendaItem> Day(DateTime day)
        {
            return Sort(AgendaStore.On(day.Date).Concat(Subscriptions(day.Date)));
        }

        internal static List<AgendaItem> Upcoming(DateTime day, int days)
        {
            var rows = AgendaStore.Upcoming(day.Date, days);
            if (!Settings.CalDav.HasSubscription && !Settings.CalDav.Writes && !IcsSubscriptions.Any) return rows;
            for (int i = 0; i < days; i++) rows.AddRange(Subscriptions(day.Date.AddDays(i)));
            return Sort(rows);
        }

        internal static string RowText(AgendaItem item)
        {
            return (item.Continuation ? "跨天 · " : item.Time == null ? "" : item.Time + " ") + item.Text;
        }

        internal static string NextTip(DateTime now, DateTime utc, int mode)
        {
            if (mode == 0) return "";
            var local = AgendaStore.ReadReminderOccurrences(now.Date) ?? new List<AgendaItem>();
            return FormatTip(local.Concat(Subscriptions(now.Date)), utc, MainClock.Zone, mode);
        }

        internal sealed class NextEvent
        {
            internal AgendaItem Item;
            internal string Time;
            internal string Title { get { return Item.Text; } }
            internal int Count;
            internal long Minutes;

            internal string Remaining { get { return FormatRemaining(false); } }
            internal string CompactRemaining { get { return FormatRemaining(true); } }

            private string FormatRemaining(bool compact)
            {
                if (Minutes == 0) return "现在开始";
                string space = compact ? "" : " ";
                if (Minutes < 60) return Minutes + space + "分钟后";
                string hours = Minutes / 60 + space + "小时";
                if (Minutes % 60 == 0) return hours + "后";
                return hours + space + Minutes % 60 + (compact ? "分后" : " 分钟后");
            }
        }

        internal static NextEvent NextForWidget(DateTime utc)
        {
            DateTime day = MainClock.ConvertFromUtc(utc).Date;
            var local = AgendaStore.ReadReminderOccurrences(day) ?? new List<AgendaItem>();
            return FindNext(local.Concat(Subscriptions(day)), utc, MainClock.Zone);
        }

        internal static NextEvent FindNext(IEnumerable<AgendaItem> rows, DateTime utc, TimeZoneInfo zone)
        {
            DateTime today = TimeZoneInfo.ConvertTimeFromUtc(utc, zone).Date;
            long minute = utc.Ticks / TimeSpan.TicksPerMinute, next = long.MaxValue;
            int count = 0;
            AgendaItem first = null;
            foreach (var item in rows)
            {
                if (item.Date.Date != today || item.Time == null || item.Continuation) continue;
                DateTime start;
                if (item.ReminderStartUtc.HasValue) start = item.ReminderStartUtc.Value;
                else if (!ReminderSchedule.TryStartUtc(today, item.Time, zone, out start)) continue;
                long candidate = start.Ticks / TimeSpan.TicksPerMinute;
                if (candidate < minute || candidate > next) continue;
                if (candidate < next)
                {
                    next = candidate;
                    count = 0;
                    first = item;
                }
                count++;
            }
            if (count == 0) return null;
            DateTime wall = TimeZoneInfo.ConvertTimeFromUtc(new DateTime(next * TimeSpan.TicksPerMinute, DateTimeKind.Utc), zone);
            return new NextEvent { Time = wall.ToString("HH:mm", CultureInfo.InvariantCulture), Count = count, Item = first, Minutes = next - minute };
        }

        internal static string FormatTip(IEnumerable<AgendaItem> rows, DateTime utc, TimeZoneInfo zone, int mode)
        {
            if (mode == 0) return "";
            NextEvent item = FindNext(rows, utc, zone);
            if (item == null) return "";
            string title = item.Title;
            string info = "下一项  " + item.Time;
            if (mode == 2 && !string.IsNullOrWhiteSpace(title))
            {
                var text = new StringInfo(title.Replace('\r', ' ').Replace('\n', ' ').Trim());
                info += " " + (text.LengthInTextElements > 18 ? text.SubstringByTextElements(0, 18) + "…" : text.String);
            }
            if (item.Count > 1) info += "（共 " + item.Count + " 项）";
            return info + " · " + item.Remaining;
        }
    }
}
