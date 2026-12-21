using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ChinaClock
{
    // Runs on the UI thread. Real deadlines use UTC; configured dates and times are in the main zone.
    internal sealed class ReminderSchedule
    {
        private readonly Func<DateTime, List<AgendaItem>> _occurrences;
        private readonly Func<DateTime, List<AgendaItem>> _advanceByDay;
        private readonly Action<List<ReminderNotice>> _notify;
        internal readonly ReminderJournal Journal;
        private readonly Dictionary<DateTime, List<Occurrence>> _days = new Dictionary<DateTime, List<Occurrence>>();
        private List<AgendaItem> _advance;
        private DateTime _cachedDate = DateTime.MinValue;
        private CalendarData.DayInfo _holidayStamp;
        private TimeZoneInfo _zone;
        private int _lead;
        private long _revision = -1;
        private string _binding;
        private DateTime? _lastCheckUtc;
        private DateTime? _nextDueUtc;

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
            Journal = new ReminderJournal(null);
            _notify = batch =>
            {
                var all = batch.Where(i => i.AllDay).ToList();
                foreach (var item in batch)
                    if (!item.AllDay) notify(item.Title, item.Text);
                    else if (item == all[0]) notify("今日日程 " + all.Count + " 项", Summary(all));
            };
        }

        internal ReminderSchedule(ReminderJournal journal, Action<List<ReminderNotice>> notify)
        {
            _occurrences = AgendaStore.ReadReminderOccurrences;
            _advanceByDay = AgendaStore.AdvanceDue;
            Journal = journal;
            _notify = notify;
        }

        internal static string Summary(List<ReminderNotice> rows)
        {
            string body = string.Join("\n", rows.Take(rows.Count > 4 ? 2 : 4).Select(i => i.Text));
            return Limit(body + (rows.Count > 4 ? "\n… 共 " + rows.Count + " 项" : ""), 200);
        }

        internal void Check(DateTime utcNow, TimeZoneInfo zone, int leadMinutes)
        {
            // 设置界面的分钟提前量至多 30。手写配置允许更长的窗口，超过一天用按天提醒。
            int lead = Math.Max(0, Math.Min(24 * 60, leadMinutes));
            DateTime today = TimeZoneInfo.ConvertTimeFromUtc(utcNow, zone).Date;
            DateTime yesterday = today.AddDays(-1);
            long revision = AgendaStore.Revision;
            string binding = AgendaReminderSource.CurrentKey();
            var holidayStamp = CalendarData.Get(today);
            bool refresh = _revision != revision || _binding != binding || !ReferenceEquals(holidayStamp, _holidayStamp)
                || _zone != zone || _lead != lead || _cachedDate != today;
            if (refresh)
            {
                _days.Clear();
                _advance = null;
                _nextDueUtc = null;
                _cachedDate = today;
                _holidayStamp = holidayStamp;
                _zone = zone;
                _lead = lead;
                _revision = revision;
                _binding = binding;
            }
            if (!refresh && !Journal.Due(utcNow) && _advance != null && _lastCheckUtc.HasValue && utcNow >= _lastCheckUtc.Value
                && utcNow.Ticks / TimeSpan.TicksPerMinute == _lastCheckUtc.Value.Ticks / TimeSpan.TicksPerMinute
                && (!_nextDueUtc.HasValue || utcNow < _nextDueUtc.Value))
                return;

            // 唤醒跨午夜时补查昨天本应触发的提醒，避免长时间休眠后补发陈旧日程。
            bool catchUp = _lastCheckUtc.HasValue && utcNow > _lastCheckUtc.Value
                && TimeZoneInfo.ConvertTimeFromUtc(_lastCheckUtc.Value, zone).Date < today;
            bool recentMidnight = !_lastCheckUtc.HasValue && TimeZoneInfo.ConvertTimeFromUtc(utcNow.AddHours(-1), zone).Date < today;
            bool yesterdayPending = Journal.HasPending(yesterday);
            DateTime from = catchUp || recentMidnight || yesterdayPending ? yesterday : today;
            DateTime through = TimeZoneInfo.ConvertTimeFromUtc(utcNow.AddMinutes(Math.Max(lead, 60)), zone).Date;
            if (through < today) through = today;
            if (through == today && Journal.HasPending(today.AddDays(1))) through = today.AddDays(1);
            for (DateTime date = from; date <= through; date = date.AddDays(1))
            {
                if (_days.ContainsKey(date)) continue;
                List<AgendaItem> items = _occurrences(date);
                if (items == null) return; // 文件暂时不可读，保留上次成功检查的时刻。
                var occurrences = new List<Occurrence>(items.Count);
                Dictionary<string, DateTime> firstStarts = null;
                foreach (AgendaItem item in items)
                {
                    DateTime? start = item.ReminderStartUtc;
                    string key = Key(item);
                    if (item.Time != null)
                    {
                        DateTime fallback;
                        bool hasFallback = TryStartUtc(date, item.Time, zone, out fallback);
                        if (!start.HasValue)
                        {
                            if (!hasFallback) continue;
                            start = fallback;
                        }
                        else if (!hasFallback || MinuteOf(start.Value) != MinuteOf(fallback)
                            || !UsesLocalKey(key, start.Value, ref firstStarts))
                        {
                            key += "\0" + start.Value.Ticks.ToString(CultureInfo.InvariantCulture);
                        }
                    }
                    occurrences.Add(new Occurrence
                    {
                        Item = item, StartUtc = start, Key = ReminderJournal.Identity(date, key)
                    });
                }
                _days.Add(date, occurrences);
            }

            if (_advance == null) _advance = _advanceByDay(today);
            var earlier = yesterdayPending ? _advanceByDay(yesterday) : null;
            if (yesterdayPending && earlier == null) return;
            // A worker can publish between loading two cached dates. Retry the whole set
            // next time rather than delivering a notice from a mixed revision.
            if (_advance == null || AgendaStore.Revision != revision || AgendaReminderSource.CurrentKey() != binding) return;

            _nextDueUtc = null;
            var batch = new List<ReminderNotice>();
            Journal.Begin(today);
            for (DateTime date = from; date <= through; date = date.AddDays(1))
            {
                foreach (Occurrence occurrence in _days[date])
                {
                    AgendaItem item = occurrence.Item;
                    bool delayed, timed = occurrence.StartUtc.HasValue;
                    DateTime start = occurrence.StartUtc.GetValueOrDefault();
                    bool ready = date == today;
                    if (timed)
                    {
                        DateTime due = start.AddMinutes(-(item.LeadMinutes >= 0 ? item.LeadMinutes : lead));
                        if (due > utcNow && (!_nextDueUtc.HasValue || due < _nextDueUtc.Value)) _nextDueUtc = due;
                        ready = due <= utcNow && (date >= today ||
                            (catchUp && due > _lastCheckUtc.Value) || (recentMidnight && due > utcNow.AddHours(-1)));
                    }
                    if (!Journal.Take(date, occurrence.Key, utcNow, ready, out delayed)) continue;
                    bool early = timed && utcNow < start && !delayed;
                    batch.Add(new ReminderNotice {
                        Day = date, Id = occurrence.Key, Time = item.Time, AllDay = !timed && !delayed,
                        Title = delayed ? "稍后提醒" : !timed ? "今日日程" : early ? "即将开始 " + item.Time : "日程提醒",
                        Text = Limit((early ? item.Time + " " : "") + item.Text, 180)
                    });
                }
            }
            if (earlier != null) AddAdvance(batch, earlier, yesterday, utcNow, false);
            AddAdvance(batch, _advance, today, utcNow, true);
            Journal.Complete();
            _lastCheckUtc = utcNow;
            if (batch.Count > 0) _notify(batch);
        }

        private void AddAdvance(List<ReminderNotice> batch, List<AgendaItem> items, DateTime day, DateTime utc, bool ready)
        {
            foreach (AgendaItem item in items)
            {
                string id = ReminderJournal.Identity(day, "advance|" + Key(item));
                bool delayed;
                if (Journal.Take(day, id, utc, ready, out delayed))
                    batch.Add(new ReminderNotice { Id = id, Day = item.Date,
                        Title = delayed ? "稍后提醒" : "提前提醒", Text = "（" + item.AdvanceDays + " 天后）" + item.Text });
            }
        }

        private static string Key(AgendaItem item)
        {
            return item.SourceLine == null ? AgendaStore.BuildLine(item) : AgendaStore.CanonicalLine(item.SourceLine);
        }

        private static long MinuteOf(DateTime utc) { return utc.Ticks / TimeSpan.TicksPerMinute; }

        // Keep the existing dedup key for the first instant that matches the manual wall time.
        // Additional instants with the same displayed minute have their own keys.
        private static bool UsesLocalKey(string key, DateTime start, ref Dictionary<string, DateTime> firstStarts)
        {
            if (firstStarts == null) firstStarts = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            DateTime first;
            if (firstStarts.TryGetValue(key, out first)) return start == first;
            firstStarts.Add(key, start);
            return true;
        }

        internal static bool TryStartUtc(DateTime date, string time, TimeZoneInfo zone, out DateTime start)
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
