using System;
using System.Collections.Generic;
using System.Linq;

namespace ChinaClock
{
    internal static partial class ICalendar
    {
        internal sealed class Feed
        {
            internal string Name;
            internal int Skipped;
            internal readonly List<AgendaItem> Items = new List<AgendaItem>();
            private int _budget = 2000000;
            internal void Spend()
            {
                if (--_budget < 0 || Items.Count > 30000)
                    throw new System.IO.InvalidDataException("日历包含过多重复实例。");
            }
        }

        internal static Feed ReadFeed(string body, TimeZoneInfo zone, DateTime from, DateTime end)
        {
            var doc = new Document(body, true);
            var feed = new Feed { Name = Unescape(doc.Root.Value("X-WR-CALNAME") ?? doc.Root.Value("NAME") ?? "") };
            if (doc.Events.Count > 50000) throw new System.IO.InvalidDataException();
            foreach (var series in doc.Events.GroupBy(e => e.Value("UID"), StringComparer.Ordinal))
            {
                int before = feed.Items.Count;
                try
                {
                    var master = series.Where(e => !e.Has("RECURRENCE-ID")).OrderBy(Sequence).LastOrDefault();
                    if (master != null && Cancelled(master)) continue;
                    var overrides = new Dictionary<DateTime, Component>();
                    foreach (Component evt in series.Where(e => e.Has("RECURRENCE-ID")).OrderBy(Sequence))
                    {
                        ContentLine id = evt.Find("RECURRENCE-ID");
                        if (id.Parameter("RANGE") != null) throw new NotSupportedException();
                        overrides[InstanceKey(doc, DateValue.Read(id), zone)] = evt;
                    }
                    foreach (Component evt in overrides.Values)
                        if (!Cancelled(evt)) ExpandFeedEvent(doc, evt, zone, from, end, feed, null, master);
                    if (master != null) ExpandFeedEvent(doc, master, zone, from, end, feed, overrides, null);
                }
                catch (Exception error)
                {
                    if (!(error is UnsupportedTimeException || error is NotSupportedException || error is FormatException
                        || error is ArgumentOutOfRangeException || error is OverflowException)) throw;
                    // Never show a partial series with detached exceptions duplicated.
                    feed.Items.RemoveRange(before, feed.Items.Count - before);
                    feed.Skipped++;
                }
            }
            if (feed.Items.Count == 0 && feed.Skipped > 0) throw new NotSupportedException();
            feed.Items.Sort((a, b) => a.Date != b.Date ? a.Date.CompareTo(b.Date) : string.CompareOrdinal(a.Time, b.Time));
            return feed;
        }

        private static int Sequence(Component evt)
        {
            int seq;
            return int.TryParse(evt.Value("SEQUENCE"), out seq) ? seq : 0;
        }

        private static bool Cancelled(Component evt)
        {
            return string.Equals(evt.Value("STATUS"), "CANCELLED", StringComparison.OrdinalIgnoreCase);
        }

        private static DateTime InstanceKey(Document doc, DateValue value, TimeZoneInfo zone)
        {
            return value.AllDay ? value.Wall.Date : value.ToUtc(doc, zone, TimeSpan.Zero, TimeSpan.Zero);
        }

        private static void ExpandFeedEvent(Document doc, Component evt, TimeZoneInfo zone, DateTime from,
            DateTime end, Feed feed, Dictionary<DateTime, Component> overrides, Component master)
        {
            if (evt.Has("EXRULE")) throw new NotSupportedException();
            var timing = new EventTimes(doc, evt, zone);
            var start = timing.Start;
            string title = Unescape(evt.Value("SUMMARY") ?? (master == null ? "" : master.Value("SUMMARY")) ?? "")
                .Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ').Trim();
            if (title.Length == 0) title = "（无标题）";
            if (title.Length > 512) title = title.Substring(0, 512) + "…";

            var exclude = new HashSet<DateTime>();
            var starts = new HashSet<DateTime> { InstanceKey(doc, start, zone) };
            foreach (var p in evt.Properties)
            {
                if (p.Name != "EXDATE" && p.Name != "RDATE") continue;
                foreach (string v in p.Value.Split(','))
                {
                    feed.Spend();
                    DateValue extra = DateValue.Read(new ContentLine(p.Head + ":" + v));
                    if (extra.AllDay != start.AllDay) throw new FormatException();
                    (p.Name == "EXDATE" ? exclude : starts).Add(InstanceKey(doc, extra, zone));
                }
            }

            string rr = evt.Value("RRULE");
            if (rr != null)
            {
                var rule = new IcsRule(rr);
                DateValue until = rule.Until == null ? null : DateValue.Read(new ContentLine("UNTIL:" + rule.Until));
                // Include overlapping multi-day events and timezone offsets on both edges.
                int span = (timing.LastDay - timing.DisplayStart.Date).Days;
                DateTime lower = from.AddDays(-Math.Min(span, (from - DateTime.MinValue).Days - 2) - 2);
                foreach (DateTime date in rule.Dates(start.Wall, lower, end.AddDays(2), feed.Spend))
                {
                    DateTime key = start.AllDay ? date : start.ToUtc(doc, zone, date - start.Wall, TimeSpan.Zero);
                    if (until != null && (until.AllDay ? date.Date : until.Floating ? date : key) > until.Wall) break;
                    starts.Add(key);
                }
            }

            foreach (DateTime key in starts)
            {
                feed.Spend();
                if (exclude.Contains(key) || (overrides != null && overrides.ContainsKey(key))) continue;
                DateTime local = start.AllDay ? key : TimeZoneInfo.ConvertTimeFromUtc(key, zone);
                DateTime last = local.Date;
                if (start.AllDay) last = last.AddDays((timing.LastDay - timing.DisplayStart.Date).Days);
                else
                {
                    DateTime finish = TimeZoneInfo.ConvertTimeFromUtc(key.Add(timing.EndUtc - timing.StartUtc), zone);
                    if (finish > local) last = finish.TimeOfDay == TimeSpan.Zero ? finish.Date.AddDays(-1) : finish.Date;
                }
                if (last < from || local.Date >= end) continue;
                feed.Items.Add(new AgendaItem {
                    Date = local.Date, EndDate = last > local.Date ? last : DateTime.MinValue,
                    Time = start.AllDay ? null : local.ToString("HH:mm", Invariant), Text = title,
                    ReminderStartUtc = start.AllDay ? (DateTime?)null : key
                });
            }
        }
    }
}
