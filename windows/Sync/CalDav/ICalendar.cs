using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ChinaClock
{
    internal sealed class ICalendarEvent
    {
        public string Uid;
        public string Line = "";
        public DateTime? StartUtc;
        public bool CanWrite;
        public bool CanDelete;
    }

    // Project only the parts of VEVENT the agenda can express. Keep the complete resource as
    // the basis of every PUT, so reminders, notes, locations and extension properties survive.
    internal static partial class ICalendar
    {
        private const string DatePattern = "yyyyMMdd";
        private const string TimePattern = "yyyyMMdd'T'HHmmss";
        private const string Owner = "X-TICKUMO-AGENDA";
        private const string Advance = "X-TICKUMO-ADVANCE-DAYS";
        private const string Countdown = "X-TICKUMO-COUNTDOWN";
        private const string HourWidth = "X-TICKUMO-HOUR-WIDTH";
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        internal static ICalendarEvent Parse(string body, TimeZoneInfo zone, DateTime? utcNow = null)
        {
            var doc = new Document(body);
            Component evt = doc.Events[0];
            var result = new ICalendarEvent { Uid = doc.Uid };
            if (doc.Events.Count != 1 || evt.Has("RECURRENCE-ID")) return result;
            DateTime today = TimeZoneInfo.ConvertTimeFromUtc(utcNow ?? DateTime.UtcNow, zone).Date;
            AgendaItem item = Project(doc, evt, zone, true, today);
            if (item == null) return result;
            string line = AgendaStore.BuildLine(item);
            AgendaItem check = AgendaStore.ParseLine(line);
            if (check == null || check.Text != item.Text || check.Time != item.Time) return result;
            result.Line = line;
            result.StartUtc = item.ReminderStartUtc;
            result.CanWrite = result.CanDelete = !evt.Has("ATTENDEE", "ORGANIZER") && !doc.Root.Has("METHOD");
            return result;
        }

        internal static List<AgendaItem> ReadOccurrences(string expandedBody, TimeZoneInfo zone, ISet<string> only = null)
        {
            var doc = new Document(expandedBody);
            var items = new List<AgendaItem>();
            if (only != null && !only.Contains(doc.Uid)) return items;
            foreach (Component evt in doc.Events)
            {
                if (evt.Has("RRULE", "RDATE", "EXDATE", "EXRULE") &&
                    !string.Equals(evt.Value("STATUS"), "CANCELLED", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("CalDAV 服务未展开重复日程，保留已有订阅缓存。");
                AgendaItem item = Project(doc, evt, zone, false);
                if (item != null) items.Add(item);
            }
            return items;
        }

        internal static string Create(string uid, string line, TimeZoneInfo zone, DateTime utcNow)
        {
            AgendaItem item = AgendaStore.ParseLine(line);
            if (item == null || item.LocalRule || item.LunarMonth > 0) return null;
            if (string.IsNullOrWhiteSpace(uid) || uid.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                throw new ArgumentException("CalDAV UID 无效。", "uid");

            DateTime day = item.Yearly ? NextOccurrence(item, TimeZoneInfo.ConvertTimeFromUtc(utcNow, zone)) : item.Date;
            if (day == DateTime.MinValue) return null;
            try
            {
                string zoneDefinition;
                List<string> times = NewTiming(item, day, zone, out zoneDefinition);
                var body = new StringBuilder();
                AddLines(body, "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Tickumo//Calendar Sync//EN");
                if (zoneDefinition != null) body.Append(zoneDefinition);
                AddLines(body, "BEGIN:VEVENT", "UID:" + Escape(uid), "DTSTAMP:" + FormatUtc(utcNow),
                    "SUMMARY:" + Escape(item.Text), Owner + ":1");
                foreach (string property in times) Fold(body, property);
                if (item.AdvanceDays > 0) Fold(body, Advance + ":" + item.AdvanceDays.ToString(Invariant));
                if (item.Countdown) Fold(body, Countdown + ":1");
                if (item.Time != null && item.Time.Length == 4) Fold(body, HourWidth + ":1");
                AddLines(body, "END:VEVENT", "END:VCALENDAR");
                string result = body.ToString();
                return Parse(result, zone, utcNow).Line == AgendaStore.BuildLine(item) ? result : null;
            }
            catch (UnsupportedTimeException) { return null; }
            catch (ArgumentOutOfRangeException) { return null; }
        }

        internal static string Update(string body, string line, TimeZoneInfo zone, DateTime utcNow)
        {
            var doc = new Document(body);
            Component evt = doc.Events[0];
            AgendaItem item = AgendaStore.ParseLine(line);
            if (doc.Events.Count != 1 || evt.Has("RECURRENCE-ID", "ATTENDEE", "ORGANIZER")
                || doc.Root.Has("METHOD") || item == null || item.LocalRule || item.LunarMonth > 0)
                throw new InvalidOperationException("此 CalDAV 事件不支持从刻豆编辑。");
            DateTime today = TimeZoneInfo.ConvertTimeFromUtc(utcNow, zone).Date;
            AgendaItem old = Project(doc, evt, zone, true, today);
            if (old == null) throw new InvalidOperationException("此 CalDAV 事件不支持从刻豆编辑。");

            var edit = new EventEdit(doc, evt);
            bool sameDay = old.Yearly == item.Yearly && (old.Yearly
                ? old.SolarMonth == item.SolarMonth && old.SolarDay == item.SolarDay
                : old.Date == item.Date);
            bool startChanged = !sameDay || !SameMinute(old.Time, item.Time);
            if (startChanged || DaysAfterStart(old) != DaysAfterStart(item))
                EditTiming(edit, item, old, startChanged, zone);
            if (old.Text != item.Text) edit.SetValue("SUMMARY", Escape(item.Text));
            if (old.AdvanceDays != item.AdvanceDays)
                edit.SetValue(Advance, item.AdvanceDays > 0 ? item.AdvanceDays.ToString(Invariant) : null);
            if (old.Countdown != item.Countdown) edit.SetValue(Countdown, item.Countdown ? "1" : null);
            if (old.Time != item.Time) edit.SetValue(HourWidth, item.Time != null && item.Time.Length == 4 ? "1" : null);
            edit.SetValue("DTSTAMP", FormatUtc(utcNow));
            if (evt.Has("LAST-MODIFIED")) edit.SetValue("LAST-MODIFIED", FormatUtc(utcNow));

            string result = edit.Write();
            // Moving a start can change the last displayed day when the source has a real duration.
            // If the requested row and duration cannot coexist, leave the source event untouched.
            if (Parse(result, zone, utcNow).Line != AgendaStore.BuildLine(item))
                throw new InvalidOperationException("日期或时间修改与远端事件的时长或时区不兼容。");
            return result;
        }

        private static AgendaItem Project(Document doc, Component evt, TimeZoneInfo displayZone, bool allowAnnual,
            DateTime? today = null)
        {
            if (string.Equals(evt.Value("STATUS"), "CANCELLED", StringComparison.OrdinalIgnoreCase)) return null;
            string text = Unescape(evt.Value("SUMMARY") ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim();
            if (text.Length == 0 || evt.Has("RDATE", "EXDATE", "EXRULE")) return null;
            string rrule = evt.Value("RRULE");
            if (rrule != null && !allowAnnual) return null;

            try
            {
                var times = new EventTimes(doc, evt, displayZone);
                bool annual = rrule != null;
                if (annual && (times.LastDay > times.DisplayStart.Date || !SimpleAnnual(rrule, times.Start.Wall)
                    || !times.CanProjectAnnual())) return null;
                // A remote series that has not started keeps its start boundary
                // in the read-only expansion. Tickumo's own annual rows have
                // no start year; their authored DTSTART is a server anchor.
                if (annual && today.HasValue && times.DisplayStart.Date > today.Value && evt.Value(Owner) != "1")
                    return null;
                bool countdown = evt.Value(Countdown) == "1";
                if (countdown && (annual || times.LastDay > times.DisplayStart.Date)) return null;
                int advance;
                if (!int.TryParse(evt.Value(Advance), NumberStyles.None, Invariant, out advance) || advance > 99)
                    advance = 0;
                var item = new AgendaItem { Date = times.DisplayStart.Date, Text = text, AdvanceDays = advance, Countdown = countdown };
                if (!times.Start.AllDay)
                {
                    string pattern = evt.Value(HourWidth) == "1" ? "H:mm" : "HH:mm";
                    item.Time = times.DisplayStart.ToString(pattern, Invariant);
                    if (!times.Start.Floating) item.ReminderStartUtc = times.StartUtc;
                }
                if (annual) { item.SolarMonth = item.Date.Month; item.SolarDay = item.Date.Day; }
                if (times.LastDay > item.Date) item.EndDate = times.LastDay;
                return item;
            }
            catch (UnsupportedTimeException) { return null; }
        }

        private static bool SimpleAnnual(string rule, DateTime anchor)
        {
            Dictionary<string, string> parts = RuleParts(rule);
            string frequency;
            if (!parts.TryGetValue("FREQ", out frequency) || frequency != "YEARLY") return false;
            foreach (KeyValuePair<string, string> part in parts)
            {
                int value;
                if (part.Key == "FREQ") continue;
                if (!int.TryParse(part.Value, NumberStyles.None, Invariant, out value)) return false;
                if (part.Key == "INTERVAL" && value == 1) continue;
                if (part.Key == "BYMONTH" && value == anchor.Month) continue;
                if (part.Key == "BYMONTHDAY" && value == anchor.Day) continue;
                return false;
            }
            return true;
        }

        private static DateTime NextOccurrence(AgendaItem item, DateTime onOrAfter)
        {
            DateTime occurrence;
            return AgendaStore.TryNextSolarOccurrence(onOrAfter.Date, item.SolarMonth, item.SolarDay, out occurrence)
                ? occurrence : DateTime.MinValue;
        }

        private static int DaysAfterStart(AgendaItem item)
        {
            return item.EndDate > item.Date ? (item.EndDate - item.Date).Days : 0;
        }

        private static bool SameMinute(string a, string b)
        {
            return a == b || (a != null && b != null && a.TrimStart('0') == b.TrimStart('0'));
        }

        private static DateTime LocalStart(AgendaItem item, DateTime day)
        {
            if (item.Time == null) return day;
            DateTime hour;
            if (!DateTime.TryParseExact(item.Time, "H:mm", Invariant, DateTimeStyles.None, out hour))
                throw new UnsupportedTimeException("日程开始时间无效。");
            return day.Add(hour.TimeOfDay);
        }

        private static List<string> NewTiming(AgendaItem item, DateTime day, TimeZoneInfo zone, out string zoneDefinition)
        {
            zoneDefinition = null;
            var fields = new List<string>();
            int span = DaysAfterStart(item);
            if (item.Time == null)
            {
                fields.Add("DTSTART;VALUE=DATE:" + day.ToString(DatePattern, Invariant));
                fields.Add("DTEND;VALUE=DATE:" + day.AddDays(span + 1).ToString(DatePattern, Invariant));
            }
            else
            {
                DateTime wall = LocalStart(item, day);
                if (zone.IsInvalidTime(wall)) throw new UnsupportedTimeException("日程开始时间在夏令时跳过的时段内。");
                DateTime utc = ICalendarZones.ToUtc(zone, wall);
                DateTime stop = ICalendarZones.ToUtc(zone, day.AddDays(span + 1));
                DateTime end = span == 0 && utc.AddHours(1) < stop ? utc.AddHours(1) : stop;
                if (item.Yearly && zone != TimeZoneInfo.Utc)
                {
                    string tzid = ICalendarZones.WriteDefinition(zone, wall.Year, out zoneDefinition);
                    string prefix = ";TZID=" + QuoteParameter(tzid) + ":";
                    fields.Add("DTSTART" + prefix + wall.ToString(TimePattern, Invariant));
                    // UTC identifies the exact end even if it falls in the second repeated DST hour.
                    fields.Add("DTEND:" + FormatUtc(end));
                }
                else
                {
                    fields.Add("DTSTART:" + FormatUtc(utc));
                    fields.Add("DTEND:" + FormatUtc(end));
                }
            }
            if (item.Yearly) fields.Add("RRULE:FREQ=YEARLY");
            return fields;
        }

        private static void EditTiming(EventEdit edit, AgendaItem item, AgendaItem old, bool startChanged, TimeZoneInfo zone)
        {
            var prev = new EventTimes(edit.Doc, edit.Event, zone);
            DateTime day = item.Yearly ? NextOccurrence(item, new DateTime(old.Date.Year, 1, 1)) : item.Date;
            if (day == DateTime.MinValue) throw new UnsupportedTimeException("重复日程开始日期无效。");
            DateTime wall = LocalStart(item, day);
            bool newAllDay = item.Time == null;
            bool rangeChanged = DaysAfterStart(old) != DaysAfterStart(item);
            if (prev.Start.AllDay != newAllDay || (!newAllDay && !old.Yearly && item.Yearly))
            {
                string zoneDefinition;
                List<string> fields = NewTiming(item, day, zone, out zoneDefinition);
                var startField = new ContentLine(fields[0]);
                edit.SetDate("DTSTART", startField);
                if (prev.Start.AllDay == newAllDay && !rangeChanged)
                {
                    // A newly recurring timed event retains its exact existing duration and endpoint
                    // convention (DTEND, DURATION or zero duration with neither property).
                    if (prev.End != null)
                    {
                        DateTime utc = ICalendarZones.ToUtc(zone, wall);
                        edit.SetValue("DTEND", prev.End.WithUtc(edit.Doc, zone, utc.Add(prev.EndUtc - prev.StartUtc)));
                    }
                }
                else
                {
                    edit.SetDate("DTEND", new ContentLine(fields[1]));
                    edit.SetValue("DURATION", null);
                }
                edit.SetValue("RRULE", item.Yearly ? "FREQ=YEARLY" : null);
                string tzid = startField.Parameter("TZID");
                if (zoneDefinition != null && !edit.Doc.HasZoneDefinition(tzid)) edit.TimeZoneDefinition = zoneDefinition;
                return;
            }

            if (item.Yearly != old.Yearly || (item.Yearly && (old.SolarMonth != item.SolarMonth || old.SolarDay != item.SolarDay)))
                edit.SetValue("RRULE", item.Yearly ? "FREQ=YEARLY" : null);

            if (newAllDay)
            {
                if (startChanged) edit.SetValue("DTSTART", day.ToString(DatePattern, Invariant));
                if (prev.Duration != null)
                {
                    if (rangeChanged) edit.SetValue("DURATION", "P" + (DaysAfterStart(item) + 1).ToString(Invariant) + "D");
                }
                else if (prev.End != null || rangeChanged)
                {
                    DateTime endDay = day.AddDays(DaysAfterStart(item) + 1);
                    if (prev.End != null) edit.SetValue("DTEND", endDay.ToString(DatePattern, Invariant));
                    else edit.Add("DTEND;VALUE=DATE:" + endDay.ToString(DatePattern, Invariant));
                }
                return;
            }

            if (zone.IsInvalidTime(wall)) throw new UnsupportedTimeException("日程开始时间在夏令时跳过的时段内。");
            DateTime start = startChanged ? ICalendarZones.ToUtc(zone, wall.AddSeconds(prev.DisplayStart.Second)) : prev.StartUtc;
            if (startChanged) edit.SetValue("DTSTART", prev.Start.WithUtc(edit.Doc, zone, start));
            if (rangeChanged)
            {
                DateTime lastDay = day.AddDays(DaysAfterStart(item));
                DateTime endWall = prev.DisplayEnd.TimeOfDay == TimeSpan.Zero ? lastDay.AddDays(1) : lastDay.Add(prev.DisplayEnd.TimeOfDay);
                DateTime end = ICalendarZones.ToUtc(zone, endWall);
                if (end <= start) end = ICalendarZones.ToUtc(zone, lastDay.AddDays(1));
                edit.SetValue("DURATION", null);
                if (prev.End != null) edit.SetValue("DTEND", prev.End.WithUtc(edit.Doc, zone, end));
                else edit.Add("DTEND:" + FormatUtc(end));
            }
            else if (prev.End != null && startChanged)
            {
                // Keep the remote event's elapsed duration, original TZID and end's other parameters.
                DateTime end = start.Add(prev.EndUtc - prev.StartUtc);
                edit.SetValue("DTEND", prev.End.WithUtc(edit.Doc, zone, end));
            }
        }

        private sealed class EventTimes
        {
            public readonly DateValue Start, End;
            public readonly string Duration;
            public readonly DateTime StartUtc, EndUtc, DisplayStart, DisplayEnd, LastDay;
            private readonly Document _doc;
            private readonly TimeZoneInfo _zone;

            public EventTimes(Document doc, Component evt, TimeZoneInfo zone)
            {
                _doc = doc;
                _zone = zone;
                Start = DateValue.Read(evt.Find("DTSTART"));
                End = DateValue.Read(evt.Find("DTEND"));
                Duration = evt.Value("DURATION");
                if (Start == null || (End != null && (End.AllDay != Start.AllDay || Duration != null)))
                    throw new FormatException("CalDAV 事件的起止时间无效。");
                if (Start.AllDay)
                {
                    DisplayStart = Start.Wall;
                    DisplayEnd = End != null ? End.Wall : DisplayStart.AddDays(Duration != null ? ReadDuration(Duration, true).Days : 1);
                    if (DisplayEnd <= DisplayStart) throw new FormatException("CalDAV 全天事件结束日期无效。");
                }
                else
                {
                    StartUtc = Start.ToUtc(doc, zone, TimeSpan.Zero, TimeSpan.Zero);
                    DateTime durationBase = StartUtc;
                    if (Duration != null)
                    {
                        DurationParts duration = ReadDuration(Duration, false);
                        // A calendar day may be 23 or 25 hours across a daylight-saving transition.
                        durationBase = Start.ToUtc(doc, zone, TimeSpan.FromDays(duration.Days), duration.Elapsed);
                    }
                    EndUtc = End != null ? End.ToUtc(doc, zone, TimeSpan.Zero, TimeSpan.Zero) : durationBase;
                    if (EndUtc < StartUtc || ((End != null || Duration != null) && EndUtc == StartUtc))
                        throw new FormatException("CalDAV 事件结束时间无效。");
                    DisplayStart = Start.Floating ? Start.Wall : TimeZoneInfo.ConvertTimeFromUtc(StartUtc, zone);
                    DisplayEnd = End != null && End.Floating ? End.Wall : TimeZoneInfo.ConvertTimeFromUtc(EndUtc, zone);
                }
                LastDay = DisplayEnd > DisplayStart && DisplayEnd.TimeOfDay == TimeSpan.Zero
                    ? DisplayEnd.Date.AddDays(-1) : DisplayEnd.Date;
                if (LastDay < DisplayStart.Date) LastDay = DisplayStart.Date;
            }

            public bool CanProjectAnnual()
            {
                if (Start.AllDay || Start.Floating) return true;
                if (Start.ZoneId == null && _zone.SupportsDaylightSavingTime) return false;
                if (Start.ZoneId != null && !string.Equals(ICalendarZones.WindowsId(Start.ZoneId), _zone.Id, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (DisplayStart.Month != Start.Wall.Month || DisplayStart.Day != Start.Wall.Day) return false;
                // Check the next cycle of weekday and leap-day combinations before projecting a TZID series.
                for (int y = Start.Wall.Year; y < Math.Min(9999, Start.Wall.Year + 28); y++)
                {
                    if (Start.Wall.Day > DateTime.DaysInMonth(y, Start.Wall.Month)) continue;
                    DateTime wall = new DateTime(y, Start.Wall.Month, Start.Wall.Day).Add(Start.Wall.TimeOfDay);
                    if (Start.ZoneId != null && _zone.IsInvalidTime(wall)) return false;
                    DateTime utc = Start.ToUtc(_doc, _zone, wall - Start.Wall, TimeSpan.Zero);
                    DateTime display = TimeZoneInfo.ConvertTimeFromUtc(utc, _zone);
                    if (display.Month != DisplayStart.Month || display.Day != DisplayStart.Day
                        || display.TimeOfDay != DisplayStart.TimeOfDay) return false;
                }
                return true;
            }
        }

        private struct DurationParts
        {
            public double Days;
            public TimeSpan Elapsed;
        }

        private static DurationParts ReadDuration(string value, bool allDay)
        {
            Match m = Regex.Match(value, @"^\+?P(?:(?<weeks>\d+)W|(?:(?<days>\d+)D)?(?:T(?=\d)(?:(?<hours>\d+)H)?(?:(?<mins>\d+)M)?(?:(?<secs>\d+)S)?)?)$",
                RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            if (!m.Success || (allDay && value.IndexOf('T') >= 0)) throw new FormatException("CalDAV 事件时长无效。");
            double days = Units(m, "weeks") * 7.0 + Units(m, "days");
            TimeSpan elapsed = TimeSpan.FromHours(Units(m, "hours"))
                .Add(TimeSpan.FromMinutes(Units(m, "mins"))).Add(TimeSpan.FromSeconds(Units(m, "secs")));
            if (days == 0 && elapsed == TimeSpan.Zero) throw new FormatException("CalDAV 事件时长无效。");
            return new DurationParts { Days = days, Elapsed = elapsed };
        }

        private static double Units(Match match, string name)
        {
            return match.Groups[name].Success ? double.Parse(match.Groups[name].Value, Invariant) : 0;
        }

        private sealed class DateValue
        {
            public DateTime Wall;
            public bool AllDay, Floating;
            public string ZoneId;

            public static DateValue Read(ContentLine line)
            {
                if (line == null) return null;
                string value = line.Value;
                string type = line.Parameter("VALUE");
                string zone = line.Parameter("TZID");
                bool date = string.Equals(type, "DATE", StringComparison.OrdinalIgnoreCase) || (type == null && value.Length == 8);
                bool utc = value.EndsWith("Z", StringComparison.OrdinalIgnoreCase);
                if (type != null && !date && !string.Equals(type, "DATE-TIME", StringComparison.OrdinalIgnoreCase))
                    throw new UnsupportedTimeException("无法识别 CalDAV 的时间格式。");
                DateTime wall;
                string clock = utc ? value.Substring(0, value.Length - 1) : value;
                // DateTime has no leap-second representation. RFC 5545 allows using second 59.
                if (!date && clock.Length == 15 && clock.EndsWith("60", StringComparison.Ordinal))
                    clock = clock.Substring(0, 13) + "59";
                if (!DateTime.TryParseExact(clock, date ? DatePattern : TimePattern, Invariant, DateTimeStyles.None, out wall)
                    || ((date || utc) && zone != null) || (date && utc))
                    throw new FormatException("CalDAV 事件时间无效。");
                return new DateValue { Wall = wall, AllDay = date, Floating = !date && !utc && zone == null, ZoneId = zone };
            }

            public DateTime ToUtc(Document doc, TimeZoneInfo displayZone, TimeSpan days, TimeSpan elapsed)
            {
                DateTime wall = Wall.Add(days);
                DateTime utc = ZoneId != null ? doc.Zone(ZoneId).ToUtc(wall) : Floating
                    ? ICalendarZones.ToUtc(displayZone, wall) : DateTime.SpecifyKind(wall, DateTimeKind.Utc);
                return utc.Add(elapsed);
            }

            public string WithUtc(Document doc, TimeZoneInfo displayZone, DateTime utc)
            {
                if (ZoneId == null && !Floating) return FormatUtc(utc);
                ICalendarZones.CalendarZone eventZone = ZoneId != null ? doc.Zone(ZoneId) : null;
                DateTime wall = eventZone != null ? eventZone.FromUtc(utc) : TimeZoneInfo.ConvertTimeFromUtc(utc, displayZone);
                DateTime reconstructed = eventZone != null ? eventZone.ToUtc(wall) : ICalendarZones.ToUtc(displayZone, wall);
                if (reconstructed != utc)
                    throw new UnsupportedTimeException("保留远端时区格式时无法准确表示夏令时重复时段。");
                return wall.ToString(TimePattern, Invariant);
            }
        }

        private sealed class EventEdit
        {
            public readonly Document Doc;
            public readonly Component Event;
            public string TimeZoneDefinition;
            private readonly Dictionary<ContentLine, string> _changes = new Dictionary<ContentLine, string>();
            private readonly List<string> _added = new List<string>();

            public EventEdit(Document doc, Component evt) { Doc = doc; Event = evt; }

            public void Add(string raw) { _added.Add(raw); }

            public void SetDate(string name, ContentLine replacement)
            {
                ContentLine original = Event.Find(name);
                if (original == null) { Add(replacement.Raw); return; }
                var p = new StringBuilder(replacement.Head);
                foreach (string parameter in original.Parameters())
                {
                    if (parameter.StartsWith("VALUE=", StringComparison.OrdinalIgnoreCase)
                        || parameter.StartsWith("TZID=", StringComparison.OrdinalIgnoreCase)) continue;
                    p.Append(';').Append(parameter);
                }
                _changes[original] = p.Append(':').Append(replacement.Value).ToString();
            }

            public void SetValue(string name, string value)
            {
                ContentLine line = Event.Find(name);
                if (line != null) _changes[line] = value == null ? null : line.Head + ":" + value;
                else if (value != null) Add(name + ":" + value);
            }

            public string Write()
            {
                var sb = new StringBuilder();
                for (int i = 0; i < Doc.Lines.Count; i++)
                {
                    if (i == Event.Start && TimeZoneDefinition != null) sb.Append(TimeZoneDefinition);
                    if (i == Event.End)
                        foreach (string p in _added) Fold(sb, p);
                    ContentLine line = Doc.Lines[i];
                    string replacement;
                    if (!_changes.TryGetValue(line, out replacement)) replacement = line.Raw;
                    if (replacement != null) Fold(sb, replacement);
                }
                return sb.ToString();
            }
        }

        internal sealed class Document
        {
            public readonly List<ContentLine> Lines = new List<ContentLine>();
            public readonly List<Component> Events = new List<Component>();
            public readonly Component Root;
            public readonly string Uid;
            private readonly Dictionary<string, ICalendarZones.CalendarZone> _zones = new Dictionary<string, ICalendarZones.CalendarZone>();

            // A subscription contains many independent UIDs. A CalDAV resource must
            // still contain exactly one series, including any detached instances.
            public Document(string source, bool subscription = false)
            {
                var stack = new Stack<Component>();
                foreach (string raw in Unfold(source))
                {
                    var line = new ContentLine(raw);
                    if (line.Name == "BEGIN")
                    {
                        var component = new Component(line.Value.ToUpperInvariant(), Lines.Count);
                        if (stack.Count == 0)
                        {
                            if (Root != null || component.Name != "VCALENDAR") throw new FormatException("CalDAV 响应不是单个 VCALENDAR。");
                            Root = component;
                        }
                        else stack.Peek().Children.Add(component);
                        stack.Push(component);
                        if (stack.Count > 8) throw new FormatException("CalDAV 事件组件嵌套过深。");
                    }
                    else
                    {
                        if (stack.Count == 0) throw new FormatException("CalDAV 事件组件缺失。");
                        Component current = stack.Peek();
                        if (line.Name == "END")
                        {
                            if (!string.Equals(current.Name, line.Value, StringComparison.OrdinalIgnoreCase)) throw new FormatException("CalDAV 事件组件未正确结束。");
                            current.End = Lines.Count;
                            stack.Pop();
                        }
                        else current.Properties.Add(line);
                    }
                    Lines.Add(line);
                }
                if (stack.Count != 0 || Root == null) throw new FormatException("CalDAV 事件内容不完整。");
                foreach (Component child in Root.Children)
                {
                    if (child.Name != "VEVENT") continue;
                    string uid = Unescape(child.Value("UID") ?? "");
                    if (string.IsNullOrWhiteSpace(uid) || uid.IndexOfAny(new[] { '\n', '\r', '\0' }) >= 0 || (!subscription && Uid != null && Uid != uid))
                        throw new FormatException("CalDAV 事件 UID 缺失或不一致。");
                    Uid = uid;
                    Events.Add(child);
                }
                if (Uid == null && (!subscription || Root.Value("VERSION") != "2.0"))
                    throw new FormatException("CalDAV 日历响应没有 VEVENT。");
            }

            public ICalendarZones.CalendarZone Zone(string id)
            {
                ICalendarZones.CalendarZone zone;
                if (_zones.TryGetValue(id, out zone)) return zone;
                foreach (Component component in Root.Children)
                {
                    if (component.Name != "VTIMEZONE" || Unescape(component.Value("TZID") ?? "") != id) continue;
                    if (zone != null) throw new FormatException("CalDAV 时区定义重复。");
                    zone = ICalendarZones.FromDefinition(component);
                }
                if (zone == null) zone = ICalendarZones.FromSystem(id);
                _zones.Add(id, zone);
                return zone;
            }

            public bool HasZoneDefinition(string id)
            {
                foreach (Component component in Root.Children)
                    if (component.Name == "VTIMEZONE" && Unescape(component.Value("TZID") ?? "") == id) return true;
                return false;
            }
        }

        internal sealed class Component
        {
            public readonly string Name;
            public readonly int Start;
            public int End;
            public readonly List<Component> Children = new List<Component>();
            public readonly List<ContentLine> Properties = new List<ContentLine>();

            public Component(string name, int start) { Name = name; Start = start; }

            public ContentLine Find(string name)
            {
                ContentLine found = null;
                foreach (ContentLine p in Properties)
                {
                    if (p.Name != name) continue;
                    if (found != null) throw new FormatException("CalDAV 属性重复：" + name);
                    found = p;
                }
                return found;
            }

            public string Value(string name)
            {
                ContentLine line = Find(name);
                return line != null ? line.Value : null;
            }

            public bool Has(params string[] names)
            {
                foreach (ContentLine p in Properties)
                    if (Array.IndexOf(names, p.Name) >= 0) return true;
                return false;
            }
        }

        internal sealed class ContentLine
        {
            public readonly string Raw, Name, Head, Value;

            public ContentLine(string raw)
            {
                Raw = raw;
                int colon = Separator(raw, 0, ':');
                if (colon < 1) throw new FormatException("CalDAV 内容行缺少属性值。");
                Head = raw.Substring(0, colon);
                Value = raw.Substring(colon + 1);
                int semi = Head.IndexOf(';');
                Name = (semi < 0 ? Head : Head.Substring(0, semi)).ToUpperInvariant();
            }

            public string Parameter(string key)
            {
                foreach (string parameter in Parameters())
                {
                    int equals = parameter.IndexOf('=');
                    if (equals > 0 && string.Equals(key, parameter.Substring(0, equals), StringComparison.OrdinalIgnoreCase))
                        return UnescapeParameter(parameter.Substring(equals + 1).Trim('"'));
                }
                return null;
            }

            public IEnumerable<string> Parameters()
            {
                int pos = Head.IndexOf(';');
                while (pos >= 0)
                {
                    int end = Separator(Head, pos + 1, ';');
                    if (end < 0) end = Head.Length;
                    yield return Head.Substring(pos + 1, end - pos - 1);
                    pos = end < Head.Length ? end : -1;
                }
            }

            private static int Separator(string raw, int start, char ch)
            {
                bool quoted = false;
                for (int i = start; i < raw.Length; i++)
                {
                    if (raw[i] == '"') quoted = !quoted;
                    else if (!quoted && raw[i] == ch) return i;
                }
                return -1;
            }
        }

        internal sealed class UnsupportedTimeException : InvalidOperationException
        {
            public UnsupportedTimeException(string message) : base(message) { }
        }

        private static IEnumerable<string> Unfold(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) throw new FormatException("CalDAV 事件内容为空。");
            string[] lines = body.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            StringBuilder logical = null;
            foreach (string line in lines)
            {
                if (line.Length == 0) continue;
                if (line[0] == ' ' || line[0] == '\t')
                {
                    if (logical == null) throw new FormatException("CalDAV 事件内容行折叠无效。");
                    logical.Append(line, 1, line.Length - 1);
                }
                else
                {
                    if (logical != null) yield return logical.ToString();
                    logical = new StringBuilder(line);
                }
            }
            if (logical != null) yield return logical.ToString();
        }

        private static void AddLines(StringBuilder sb, params string[] lines)
        {
            foreach (string p in lines) Fold(sb, p);
        }

        internal static void Fold(StringBuilder sb, string line)
        {
            int bytes = 0;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                bool pair = char.IsSurrogatePair(line, i);
                int size = pair ? 4 : c <= 0x7F ? 1 : c <= 0x7FF ? 2 : 3;
                if (bytes + size > 75)
                {
                    sb.Append("\r\n ");
                    bytes = 1;
                }
                sb.Append(c);
                if (pair) sb.Append(line[++i]);
                bytes += size;
            }
            sb.Append("\r\n");
        }

        internal static Dictionary<string, string> RuleParts(string rule)
        {
            var parts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string part in rule.ToUpperInvariant().Split(';'))
            {
                int i = part.IndexOf('=');
                if (i <= 0 || i == part.Length - 1 || parts.ContainsKey(part.Substring(0, i)))
                    throw new FormatException("CalDAV 重复规则无效。");
                parts.Add(part.Substring(0, i), part.Substring(i + 1));
            }
            return parts;
        }

        internal static string QuoteParameter(string text)
        {
            string escaped = text.Replace("^", "^^").Replace("\"", "^'");
            return escaped.IndexOfAny(new[] { ':', ';', ',' }) >= 0 ? "\"" + escaped + "\"" : escaped;
        }

        private static string UnescapeParameter(string text)
        {
            if (text.IndexOf('^') < 0) return text;
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] != '^' || i + 1 == text.Length) { sb.Append(text[i]); continue; }
                char next = text[i + 1];
                if (next == '^') { sb.Append('^'); i++; }
                else if (next == '\'') { sb.Append('"'); i++; }
                else if (next == 'n') { sb.Append('\n'); i++; }
                else sb.Append('^');
            }
            return sb.ToString();
        }

        internal static string Escape(string text)
        {
            return text.Replace("\\", "\\\\").Replace("\r\n", "\\n").Replace("\r", "\\n")
                .Replace("\n", "\\n").Replace(";", "\\;").Replace(",", "\\,");
        }

        internal static string Unescape(string text)
        {
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] != '\\' || i + 1 == text.Length) { sb.Append(text[i]); continue; }
                char next = text[i + 1];
                if (next == 'n' || next == 'N') { sb.Append('\n'); i++; }
                else if (next == '\\' || next == ';' || next == ',') { sb.Append(next); i++; }
                else sb.Append('\\');
            }
            return sb.ToString();
        }

        // A resource the parser rejected usually still names its item. Scan the raw body
        // leniently so the sync status can point the user at the offending UID or summary.
        internal static string DescribeUnreadable(string body)
        {
            string uid = null, summary = null;
            if (!string.IsNullOrEmpty(body))
            {
                string line = null;
                foreach (string raw in body.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
                {
                    if (raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t'))
                    {
                        if (line != null) line += raw.Substring(1);
                        continue;
                    }
                    if (line != null) ScanUnreadableLabel(line, ref uid, ref summary);
                    line = raw;
                }
                if (line != null) ScanUnreadableLabel(line, ref uid, ref summary);
            }
            if (uid != null) return "UID: " + uid;
            if (summary != null) return "SUMMARY「" + summary + "」";
            return null;
        }

        private static void ScanUnreadableLabel(string line, ref string uid, ref string summary)
        {
            int colon = line.IndexOf(':');
            if (colon <= 0) return;
            string name = line.Substring(0, colon);
            int semi = name.IndexOf(';');
            if (semi >= 0) name = name.Substring(0, semi);
            name = name.Trim().ToUpperInvariant();
            if (name != "UID" && name != "SUMMARY") return;
            string value = Unescape(line.Substring(colon + 1)).Trim();
            foreach (char c in value)
                if (c < ' ') return;
            if (value.Length == 0) return;
            if (value.Length > 100) value = value.Substring(0, 100) + "…";
            if (name == "UID") { if (uid == null) uid = value; }
            else if (summary == null) summary = value;
        }

        private static string FormatUtc(DateTime value) { return value.ToString(TimePattern, Invariant) + "Z"; }
    }
}
