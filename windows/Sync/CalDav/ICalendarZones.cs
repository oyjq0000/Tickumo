using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace ChinaClock
{
    // VTIMEZONE takes precedence over machine rules. The system ICU conversion is used for
    // bare IANA IDs and to publish portable TZIDs for newly authored wall-time recurrences.
    internal static class ICalendarZones
    {
        private const string Pattern = "yyyyMMdd'T'HHmmss";
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private static readonly string[] Weekdays = { "SU", "MO", "TU", "WE", "TH", "FR", "SA" };

        [DllImport("icu.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int ucal_getWindowsTimeZoneID(string id, int length, StringBuilder mapped, int capacity, ref int status);

        [DllImport("icu.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int ucal_getTimeZoneIDForWindowsID(string id, int length, IntPtr region,
            StringBuilder mapped, int capacity, ref int status);

        private static readonly Dictionary<string, string> CommonZones = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Etc/UTC", "UTC" }, { "Etc/GMT", "UTC" }, { "Asia/Shanghai", "China Standard Time" },
            { "Asia/Tokyo", "Tokyo Standard Time" }, { "Asia/Singapore", "Singapore Standard Time" },
            { "Asia/Bangkok", "SE Asia Standard Time" }, { "Asia/Dubai", "Arabian Standard Time" },
            { "Australia/Sydney", "AUS Eastern Standard Time" }, { "Europe/Moscow", "Russian Standard Time" },
            { "Europe/Samara", "Russia Time Zone 3" },
            { "Europe/London", "GMT Standard Time" }, { "Europe/Berlin", "W. Europe Standard Time" },
            { "America/New_York", "Eastern Standard Time" }, { "US/Eastern", "Eastern Standard Time" },
            { "America/Los_Angeles", "Pacific Standard Time" }, { "US/Pacific", "Pacific Standard Time" },
            { "America/Chicago", "Central Standard Time" }, { "America/Denver", "Mountain Standard Time" }
        };

        private static string IcuId(string id, bool toWindows)
        {
            try
            {
                var mapped = new StringBuilder(128);
                int status = 0;
                int length = toWindows ? ucal_getWindowsTimeZoneID(id, id.Length, mapped, mapped.Capacity, ref status)
                    : ucal_getTimeZoneIDForWindowsID(id, id.Length, IntPtr.Zero, mapped, mapped.Capacity, ref status);
                return status <= 0 && length > 0 && length < mapped.Capacity ? mapped.ToString() : null;
            }
            catch (DllNotFoundException) { return null; }
            catch (EntryPointNotFoundException) { return null; }
        }

        private static TimeZoneInfo FindWindowsZone(string id)
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { return null; }
            catch (InvalidTimeZoneException) { return null; }
        }

        internal static string WindowsId(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            if (id.IndexOf('/') < 0)
            {
                TimeZoneInfo direct = FindWindowsZone(id);
                if (direct != null) return direct.Id;
            }
            int tzfile = id.IndexOf("/Tzfile/", StringComparison.OrdinalIgnoreCase);
            if (tzfile >= 0) id = id.Substring(tzfile + "/Tzfile/".Length);
            string fallback;
            return IcuId(id, true) ?? (CommonZones.TryGetValue(id, out fallback) ? fallback : null);
        }

        internal static string IanaId(string windowsId)
        {
            if (string.IsNullOrEmpty(windowsId)) return windowsId;
            string iana = IcuId(windowsId, false);
            if (iana != null) return iana;
            foreach (KeyValuePair<string, string> pair in CommonZones)
                if (pair.Value == windowsId) return pair.Key;
            return windowsId;
        }

        internal static DateTime ToUtc(TimeZoneInfo zone, DateTime clock)
        {
            DateTime wall = DateTime.SpecifyKind(clock, DateTimeKind.Unspecified);
            TimeSpan offset;
            if (zone.IsAmbiguousTime(wall))
            {
                // RFC 5545 chooses the first of the two occurrences of an ambiguous wall time.
                TimeSpan[] offsets = zone.GetAmbiguousTimeOffsets(wall);
                offset = offsets[0] > offsets[1] ? offsets[0] : offsets[1];
            }
            else if (zone.IsInvalidTime(wall))
            {
                // A received value in the gap uses the offset before the gap. Locally authored
                // invalid times are rejected by the codec before it gets here.
                DateTime previous = wall;
                do { previous = previous.AddHours(-1); } while (zone.IsInvalidTime(previous));
                offset = zone.GetUtcOffset(previous);
            }
            else offset = zone.GetUtcOffset(wall);
            return DateTime.SpecifyKind(wall.Subtract(offset), DateTimeKind.Utc);
        }

        internal static CalendarZone FromSystem(string id)
        {
            string windowsId = WindowsId(id);
            TimeZoneInfo zone = windowsId == null ? null : FindWindowsZone(windowsId);
            if (zone == null) throw new ICalendar.UnsupportedTimeException("Windows 无法识别事件时区。");
            return new CalendarZone(zone, null);
        }

        internal static CalendarZone FromDefinition(ICalendar.Component component)
        {
            var observances = new List<Observance>();
            foreach (ICalendar.Component child in component.Children)
                if (child.Name == "STANDARD" || child.Name == "DAYLIGHT") observances.Add(new Observance(child));
            if (observances.Count == 0) throw new ICalendar.UnsupportedTimeException("CalDAV 时区缺少标准时或夏令时定义。");
            return new CalendarZone(null, observances);
        }

        internal sealed class CalendarZone
        {
            private readonly TimeZoneInfo _system;
            private readonly List<Observance> _observances;

            internal CalendarZone(TimeZoneInfo system, List<Observance> observances)
            {
                _system = system;
                _observances = observances;
            }

            public DateTime ToUtc(DateTime wall)
            {
                return _system != null ? ICalendarZones.ToUtc(_system, wall)
                    : DateTime.SpecifyKind(wall.Subtract(OffsetAt(wall, false)), DateTimeKind.Utc);
            }

            public DateTime FromUtc(DateTime utc)
            {
                return _system != null ? TimeZoneInfo.ConvertTimeFromUtc(utc, _system)
                    : DateTime.SpecifyKind(utc.Add(OffsetAt(utc, true)), DateTimeKind.Unspecified);
            }

            private TimeSpan OffsetAt(DateTime instant, bool utc)
            {
                DateTime earliest = DateTime.MaxValue;
                DateTime latest = DateTime.MinValue;
                TimeSpan beforeFirst = TimeSpan.Zero;
                TimeSpan afterLatest = TimeSpan.Zero;
                foreach (Observance rule in _observances)
                    foreach (DateTime change in rule.Near(instant.Year))
                    {
                        TimeSpan delta = rule.To - rule.From;
                        DateTime boundary = utc ? change.Subtract(rule.From) : change.Add(delta > TimeSpan.Zero ? delta : TimeSpan.Zero);
                        if (boundary < earliest) { earliest = boundary; beforeFirst = rule.From; }
                        if (boundary <= instant && boundary >= latest) { latest = boundary; afterLatest = rule.To; }
                    }
                return latest == DateTime.MinValue ? beforeFirst : afterLatest;
            }
        }

        internal sealed class Observance
        {
            public readonly TimeSpan From, To;
            private readonly DateTime _first, _until;
            private readonly List<DateTime> _dates = new List<DateTime>();
            private readonly int _month;
            private readonly int[] _days;
            private readonly int _ordinal;
            private readonly int _weekday = -1;

            internal Observance(ICalendar.Component data)
            {
                _first = ReadWall(data.Value("DTSTART"));
                From = ReadOffset(data.Value("TZOFFSETFROM"));
                To = ReadOffset(data.Value("TZOFFSETTO"));
                foreach (ICalendar.ContentLine line in data.Properties)
                    if (line.Name == "RDATE")
                        foreach (string date in line.Value.Split(',')) _dates.Add(ReadWall(date));
                if (data.Has("EXDATE", "EXRULE")) throw UnsupportedRule();
                string rrule = data.Value("RRULE");
                if (rrule == null) return;

                Dictionary<string, string> fields = ICalendar.RuleParts(rrule);
                string frequency;
                if (!fields.TryGetValue("FREQ", out frequency) || frequency != "YEARLY") throw UnsupportedRule();
                _month = _first.Month;
                _until = DateTime.MaxValue;
                foreach (KeyValuePair<string, string> field in fields)
                    switch (field.Key)
                    {
                        case "FREQ": break;
                        case "INTERVAL": if (field.Value != "1") throw UnsupportedRule(); break;
                        case "BYMONTH": _month = ReadNumber(field.Value, 1, 12); break;
                        case "BYMONTHDAY":
                            string[] raw = field.Value.Split(',');
                            _days = new int[raw.Length];
                            for (int i = 0; i < raw.Length; i++) _days[i] = ReadNumber(raw[i], -31, 31);
                            break;
                        case "BYDAY":
                            if (field.Value.Length < 2 || !fields.ContainsKey("BYMONTH")) throw UnsupportedRule();
                            string weekday = field.Value.Substring(field.Value.Length - 2);
                            _weekday = Array.IndexOf(Weekdays, weekday);
                            if (_weekday < 0) throw UnsupportedRule();
                            _ordinal = field.Value.Length == 2 ? 0 : ReadNumber(field.Value.Substring(0, field.Value.Length - 2), -5, 5);
                            break;
                        case "UNTIL":
                            bool utc = field.Value.EndsWith("Z", StringComparison.Ordinal);
                            _until = utc ? ReadWall(field.Value.Substring(0, field.Value.Length - 1)).Add(From) : ReadWall(field.Value);
                            break;
                        case "WKST": if (Array.IndexOf(Weekdays, field.Value) < 0) throw UnsupportedRule(); break;
                        default: throw UnsupportedRule();
                    }
            }

            internal IEnumerable<DateTime> Near(int year)
            {
                yield return _first;
                foreach (DateTime d in _dates) yield return d;
                if (_month == 0) yield break;
                int anchor = Math.Min(year, _until.Year);
                for (int y = Math.Max(_first.Year, anchor - 1); y <= Math.Min(_until.Year, anchor + 1); y++)
                {
                    int days = DateTime.DaysInMonth(y, _month);
                    for (int day = 1; day <= days; day++)
                    {
                        if (_days != null && Array.IndexOf(_days, day) < 0 && Array.IndexOf(_days, day - days - 1) < 0) continue;
                        if (_days == null && _weekday < 0 && day != _first.Day) continue;
                        DateTime transition = new DateTime(y, _month, day).Add(_first.TimeOfDay);
                        if (_weekday >= 0)
                        {
                            if ((int)transition.DayOfWeek != _weekday) continue;
                            if (_ordinal > 0 && (day - 1) / 7 + 1 != _ordinal) continue;
                            if (_ordinal < 0 && -((days - day) / 7 + 1) != _ordinal) continue;
                        }
                        if (transition >= _first && transition <= _until && transition != _first) yield return transition;
                    }
                }
            }

            private static DateTime ReadWall(string raw)
            {
                DateTime value;
                if (!DateTime.TryParseExact(raw, Pattern, Invariant, DateTimeStyles.None, out value)) throw UnsupportedRule();
                return value;
            }

            private static int ReadNumber(string raw, int min, int max)
            {
                int number;
                if (!int.TryParse(raw, NumberStyles.AllowLeadingSign, Invariant, out number) || number < min || number > max || number == 0)
                    throw UnsupportedRule();
                return number;
            }

            private static TimeSpan ReadOffset(string raw)
            {
                if (raw == null || (raw.Length != 5 && raw.Length != 7) || (raw[0] != '+' && raw[0] != '-')) throw UnsupportedRule();
                int hour, minute, second = 0;
                if (!int.TryParse(raw.Substring(1, 2), NumberStyles.None, Invariant, out hour) || hour > 23
                    || !int.TryParse(raw.Substring(3, 2), NumberStyles.None, Invariant, out minute) || minute > 59
                    || (raw.Length == 7 && (!int.TryParse(raw.Substring(5, 2), NumberStyles.None, Invariant, out second) || second > 59)))
                    throw UnsupportedRule();
                TimeSpan result = new TimeSpan(hour, minute, second);
                return raw[0] == '-' ? result.Negate() : result;
            }

            private static ICalendar.UnsupportedTimeException UnsupportedRule()
            {
                return new ICalendar.UnsupportedTimeException("事件使用了刻豆无法展开的时区规则。");
            }
        }

        internal static string WriteDefinition(TimeZoneInfo zone, int anchorYear, out string definition)
        {
            string id = IanaId(zone.Id);
            int year = Math.Max(2, anchorYear - 1);
            DateTime jan = new DateTime(year, 1, 1, 12, 0, 0);
            var sb = new StringBuilder();
            ICalendar.Fold(sb, "BEGIN:VTIMEZONE");
            ICalendar.Fold(sb, "TZID:" + ICalendar.Escape(id));
            if (!zone.SupportsDaylightSavingTime)
            {
                WriteObservance(sb, "STANDARD", new DateTime(year, 1, 1), zone.BaseUtcOffset, zone.BaseUtcOffset, null);
            }
            else
            {
                TimeZoneInfo.AdjustmentRule rule = StableRule(zone, ref year);
                if (rule == null) throw new ICalendar.UnsupportedTimeException("此主时区的夏令时规则无法安全写入每年日程。");
                jan = new DateTime(year, 1, 1, 12, 0, 0);
                TimeSpan standard = zone.GetUtcOffset(jan);
                if (zone.IsDaylightSavingTime(jan)) standard -= rule.DaylightDelta;
                if (rule.DaylightDelta == TimeSpan.Zero)
                    WriteObservance(sb, "STANDARD", jan.Date, standard, standard, null);
                else
                {
                    WriteObservance(sb, "DAYLIGHT", TransitionDate(year, rule.DaylightTransitionStart), standard,
                        standard + rule.DaylightDelta, TransitionRule(rule.DaylightTransitionStart));
                    WriteObservance(sb, "STANDARD", TransitionDate(year, rule.DaylightTransitionEnd), standard + rule.DaylightDelta,
                        standard, TransitionRule(rule.DaylightTransitionEnd));
                }
            }
            ICalendar.Fold(sb, "END:VTIMEZONE");
            definition = sb.ToString();
            return id;
        }

        private static TimeZoneInfo.AdjustmentRule StableRule(TimeZoneInfo zone, ref int year)
        {
            TimeZoneInfo.AdjustmentRule[] rules = zone.GetAdjustmentRules();
            if (rules.Length == 0) return null;
            TimeZoneInfo.AdjustmentRule last = rules[rules.Length - 1];
            if (last.DateEnd.Year != 9999 || last.DateStart > new DateTime(year + 1, 1, 1)) return null;
            year = Math.Max(year, last.DateStart.Year);
            return last;
        }

        private static void WriteObservance(StringBuilder sb, string kind, DateTime first, TimeSpan from, TimeSpan to, string rule)
        {
            ICalendar.Fold(sb, "BEGIN:" + kind);
            ICalendar.Fold(sb, "DTSTART:" + first.ToString(Pattern, Invariant));
            ICalendar.Fold(sb, "TZOFFSETFROM:" + OffsetText(from));
            ICalendar.Fold(sb, "TZOFFSETTO:" + OffsetText(to));
            if (rule != null) ICalendar.Fold(sb, "RRULE:" + rule);
            ICalendar.Fold(sb, "END:" + kind);
        }

        private static DateTime TransitionDate(int year, TimeZoneInfo.TransitionTime transition)
        {
            DateTime first = new DateTime(year, transition.Month, 1).Add(transition.TimeOfDay.TimeOfDay);
            if (transition.IsFixedDateRule)
                return first.AddDays(Math.Min(transition.Day, DateTime.DaysInMonth(year, transition.Month)) - 1);
            int offset = ((int)transition.DayOfWeek - (int)first.DayOfWeek + 7) % 7;
            int day = offset + (transition.Week - 1) * 7;
            if (day >= DateTime.DaysInMonth(year, transition.Month)) day -= 7;
            return first.AddDays(day);
        }

        private static string TransitionRule(TimeZoneInfo.TransitionTime transition)
        {
            string prefix = "FREQ=YEARLY;BYMONTH=" + transition.Month.ToString(Invariant);
            if (transition.IsFixedDateRule) return prefix + ";BYMONTHDAY=" + transition.Day.ToString(Invariant);
            int ordinal = transition.Week == 5 ? -1 : transition.Week;
            return prefix + ";BYDAY=" + ordinal.ToString(Invariant) + Weekdays[(int)transition.DayOfWeek];
        }

        private static string OffsetText(TimeSpan offset)
        {
            return (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hhmm", Invariant);
        }
    }
}
