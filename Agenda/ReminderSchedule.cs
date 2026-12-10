using System;
using System.Collections.Generic;
using System.Globalization;

namespace ChinaClock
{
    // Runs on the UI thread. Real deadlines use UTC; configured dates and times are in the main zone.
    internal sealed class ReminderSchedule
    {
        private readonly Func<DateTime, List<AgendaItem>> _occurrences;
        private readonly Func<DateTime, List<AgendaItem>> _advanceByDay;
        private readonly Action<string, string> _notify;
        private readonly Dictionary<DateTime, List<Occurrence>> _days = new Dictionary<DateTime, List<Occurrence>>();
        private readonly Dictionary<DateTime, HashSet<string>> _notified = new Dictionary<DateTime, HashSet<string>>();
        private List<AgendaItem> _advance;
        private DateTime _cachedDate = DateTime.MinValue;
        private TimeZoneInfo _zone;
        private int _lead;
        private DateTime? _lastCheckUtc;

        private struct Occurrence
        {
            internal AgendaItem Item;
            internal DateTime? StartUtc;
            internal string Key;
        }

        internal ReminderSchedule(Func<DateTime, List<AgendaItem>> occurrences,
            Func<DateTime, List<AgendaItem>> advanceByDay, Action<string, string> notify)
        {
            _occurrences = occurrences;
            _advanceByDay = advanceByDay;
            _notify = notify;
        }

        internal void Check(DateTime utcNow, TimeZoneInfo zone, int leadMinutes, bool agendaChanged)
        {
            // 设置界面的分钟提前量至多 30。手写配置允许更长的窗口，超过一天用按天提醒。
            int lead = Math.Max(0, Math.Min(24 * 60, leadMinutes));
            DateTime today = TimeZoneInfo.ConvertTimeFromUtc(utcNow, zone).Date;
            DateTime yesterday = today.AddDays(-1);
            bool refresh = agendaChanged || _zone != zone || _lead != lead || _cachedDate != today;
            if (refresh)
            {
                _days.Clear();
                _advance = null;
                _cachedDate = today;
                _zone = zone;
                _lead = lead;
                foreach (DateTime date in new List<DateTime>(_notified.Keys))
                    if (date < yesterday || date > today.AddDays(2)) _notified.Remove(date);
            }
            if (!refresh && _lastCheckUtc.HasValue && utcNow >= _lastCheckUtc.Value
                && utcNow.Ticks / TimeSpan.TicksPerMinute == _lastCheckUtc.Value.Ticks / TimeSpan.TicksPerMinute)
                return;

            // 唤醒跨午夜时补查昨天本应触发的提醒，避免长时间休眠后补发陈旧日程。
            bool catchUp = _lastCheckUtc.HasValue && utcNow > _lastCheckUtc.Value
                && TimeZoneInfo.ConvertTimeFromUtc(_lastCheckUtc.Value, zone).Date < today;
            DateTime from = catchUp ? yesterday : today;
            DateTime through = TimeZoneInfo.ConvertTimeFromUtc(utcNow.AddMinutes(lead), zone).Date;
            if (through < today) through = today;
            for (DateTime date = from; date <= through; date = date.AddDays(1))
            {
                if (_days.ContainsKey(date)) continue;
                List<AgendaItem> items = _occurrences(date);
                if (items == null) return; // 文件暂时不可读，保留上次成功检查的时刻。
                var occurrences = new List<Occurrence>(items.Count);
                foreach (AgendaItem item in items)
                {
                    DateTime start = DateTime.MinValue;
                    if (item.Time != null && !TryStartUtc(date, item.Time, zone, out start)) continue;
                    occurrences.Add(new Occurrence
                    {
                        Item = item, StartUtc = item.Time == null ? (DateTime?)null : start, Key = Key(item)
                    });
                }
                _days.Add(date, occurrences);
            }

            var allDay = new List<string>();
            for (DateTime date = from; date <= through; date = date.AddDays(1))
            {
                foreach (Occurrence occurrence in _days[date])
                {
                    AgendaItem item = occurrence.Item;
                    if (!occurrence.StartUtc.HasValue)
                    {
                        if (date == today && Mark(date, occurrence.Key)) allDay.Add(item.Text);
                        continue;
                    }
                    DateTime start = occurrence.StartUtc.Value;
                    DateTime due = start.AddMinutes(-lead);
                    if (due > utcNow || (date < today && due <= _lastCheckUtc.Value)
                        || !Mark(date, occurrence.Key)) continue;
                    bool early = utcNow < start;
                    string text = (early ? item.Time + " " : "") + item.Text;
                    _notify(early ? "即将开始 " + item.Time : "日程提醒", Limit(text, 180));
                }
            }

            if (allDay.Count > 0)
            {
                string text = allDay.Count <= 4 ? string.Join("\n", allDay.ToArray())
                    : allDay[0] + "\n" + allDay[1] + "\n… 共 " + allDay.Count + " 项";
                _notify("今日日程 " + allDay.Count + " 项", Limit(text, 200));
            }

            if (_advance == null) _advance = _advanceByDay(today);
            foreach (AgendaItem item in _advance)
                if (Mark(today, "advance|" + Key(item)))
                    _notify("提前提醒", "（" + item.AdvanceDays + " 天后）" + item.Text);
            _lastCheckUtc = utcNow;
        }

        private bool Mark(DateTime date, string key)
        {
            HashSet<string> entries;
            if (!_notified.TryGetValue(date, out entries))
            {
                entries = new HashSet<string>(StringComparer.Ordinal);
                _notified.Add(date, entries);
            }
            return entries.Add(key);
        }

        private static string Key(AgendaItem item)
        {
            return item.SourceLine == null ? AgendaStore.BuildLine(item) : AgendaStore.CanonicalLine(item.SourceLine);
        }

        private static bool TryStartUtc(DateTime date, string time, TimeZoneInfo zone, out DateTime start)
        {
            start = DateTime.MinValue;
            DateTime parsed;
            if (!DateTime.TryParseExact(time, "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                return false;
            DateTime wall = DateTime.SpecifyKind(date.Add(parsed.TimeOfDay), DateTimeKind.Unspecified);
            // 跳过的本地时刻在跳转后的第一个有效分钟补发；重叠时刻选第一次出现。
            while (zone.IsInvalidTime(wall)) wall = wall.AddMinutes(1);
            if (zone.IsAmbiguousTime(wall))
            {
                TimeSpan[] offsets = zone.GetAmbiguousTimeOffsets(wall);
                TimeSpan first = offsets[0] > offsets[1] ? offsets[0] : offsets[1];
                start = new DateTimeOffset(wall, first).UtcDateTime;
            }
            else start = TimeZoneInfo.ConvertTimeToUtc(wall, zone);
            return true;
        }

        private static string Limit(string s, int max)
        {
            return s.Length <= max ? s : s.Substring(0, max);
        }
    }
}
