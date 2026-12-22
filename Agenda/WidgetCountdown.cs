using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ChinaClock
{
    internal sealed class WidgetCountdown
    {
        internal DateTime Day;
        internal string Title, Id;

        // 保留旧版倒数日标识，普通事项使用整条规范规则，发生日不能参与年度规则的标识。
        internal static string Key(AgendaItem item)
        {
            var original = item.SourceLine == null ? item : AgendaStore.ParseLine(item.SourceLine) ?? item;
            string text = original.Countdown
                ? original.Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "|" + original.Text
                : "agenda|" + original.Build();
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "");
        }

        internal static void FollowEdits(IEnumerable<KeyValuePair<string, string>> changes)
        {
            var w = Settings.Widgets;
            if (w.Target.Length != 64 && w.Previous.Length != 64) return;
            string target = w.Target, previous = w.Previous;
            foreach (var change in changes)
            {
                var before = AgendaStore.ParseLine(change.Key);
                var after = AgendaStore.ParseLine(change.Value);
                if (before == null || after == null) continue;
                string old = Key(before);
                if (target == old) w.Target = Key(after);
                if (previous == old) w.Previous = Key(after);
            }
            if (target != w.Target || previous != w.Previous) Settings.Save();
        }

        internal static DateTime NextDay(AgendaItem item, DateTime today)
        {
            DateTime day;
            if (item.LunarMonth > 0)
                return CalendarData.InLunarRange(today) && AgendaStore.TryNextLunarOccurrence(today, item.LunarMonth, item.LunarDay, out day)
                    ? day : DateTime.MinValue;
            if (item.SolarMonth > 0)
                return AgendaStore.TryNextSolarOccurrence(today, item.SolarMonth, item.SolarDay, out day) ? day : DateTime.MinValue;
            if (item.Repeat == "") return item.Date;
            day = today > item.Date ? today : item.Date;
            for (int i = 0; i <= 366 && day < DateTime.MaxValue.Date; i++, day = day.AddDays(1))
                if (AgendaStore.OccursOn(item, day)) return day;
            return DateTime.MinValue;
        }

        internal static WidgetCountdown From(AgendaItem item, DateTime today)
        {
            if (item == null) return null;
            DateTime day = NextDay(item, today.Date);
            return day == DateTime.MinValue ? null : new WidgetCountdown { Day = day, Title = item.Text, Id = Key(item) };
        }

        internal static WidgetCountdown Resolve(DateTime today, string target)
        {
            if (target == "festival")
            {
                DateTime day;
                string name;
                if (!CalendarData.NextFestival(today.Date, out day, out name)) return null;
                if (name == "春节") name += " · " + CalendarData.Get(day).Animal + "年";
                return new WidgetCountdown { Day = day, Title = name, Id = target };
            }
            if (target == "next") return From(AgendaStore.NextCountdown(today), today);
            return From(AgendaStore.AllItems().FirstOrDefault(item => Key(item) == target), today);
        }

        internal static List<WidgetCountdown> Important(DateTime today, string target)
        {
            var rows = AgendaStore.AllItems().Where(i => i.Countdown || i.Yearly)
                .Select(i => From(i, today)).Where(r => r != null && r.Day >= today).ToList();
            var pinned = Resolve(today, target);
            if (pinned != null && pinned.Day >= today && !rows.Any(r => r.Id == pinned.Id))
                rows.Add(pinned);
            return rows.OrderBy(r => r.Day).Take(3).ToList();
        }

        internal string Distance(DateTime now)
        {
            int days = (Day.Date - now.Date).Days;
            return days == 0 ? "就在今天" : days > 0 ? "还有 " + days + " 天" : "已过 " + (-days) + " 天";
        }
    }
}
