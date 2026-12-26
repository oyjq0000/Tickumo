using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ChinaClock
{
    // Expand in the DTSTART wall clock, not UTC: a 9am meeting stays at 9am over DST.
    // Only accept rules whose entire meaning can be represented here.
    internal sealed class IcsRule
    {
        private static readonly string[] Days = { "SU", "MO", "TU", "WE", "TH", "FR", "SA" };
        private readonly string _frequency;
        private readonly int _interval, _count, _weekStart;
        private readonly int[] _months, _monthDays, _positions;
        private readonly List<KeyValuePair<int, int>> _weekdays = new List<KeyValuePair<int, int>>();
        internal readonly string Until;

        internal IcsRule(string rule)
        {
            var parts = ICalendar.RuleParts(rule);
            _frequency = Take(parts, "FREQ", "");
            if (_frequency != "DAILY" && _frequency != "WEEKLY" && _frequency != "MONTHLY" && _frequency != "YEARLY")
                throw new NotSupportedException();
            _interval = Number(Take(parts, "INTERVAL", "1"), 1, 1000000);
            _count = Number(Take(parts, "COUNT", int.MaxValue.ToString(CultureInfo.InvariantCulture)), 1, int.MaxValue);
            Until = Take(parts, "UNTIL", null);
            _weekStart = Array.IndexOf(Days, Take(parts, "WKST", "MO"));
            _months = Numbers(Take(parts, "BYMONTH", ""), 1, 12);
            _monthDays = Numbers(Take(parts, "BYMONTHDAY", ""), -31, 31);
            _positions = Numbers(Take(parts, "BYSETPOS", ""), -366, 366);
            foreach (string token in Take(parts, "BYDAY", "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.Length < 2 || _weekdays.Count >= 64) throw new FormatException();
                int day = Array.IndexOf(Days, token.Substring(token.Length - 2));
                int nth = token.Length == 2 ? 0 : Number(token.Substring(0, token.Length - 2), -53, 53);
                if (day < 0 || (nth != 0 && _frequency != "MONTHLY" && _frequency != "YEARLY"))
                    throw new NotSupportedException();
                _weekdays.Add(new KeyValuePair<int, int>(day, nth));
            }
            if (parts.Count != 0 || _weekStart < 0 || (_frequency == "WEEKLY" && _monthDays.Length > 0))
                throw new NotSupportedException();
        }

        private static string Take(Dictionary<string, string> parts, string key, string fallback)
        {
            string value;
            if (!parts.TryGetValue(key, out value)) return fallback;
            parts.Remove(key);
            return value;
        }

        private static int Number(string value, int min, int max)
        {
            int n;
            if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n)
                || n == 0 || n < min || n > max) throw new FormatException();
            return n;
        }

        private static int[] Numbers(string value, int min, int max)
        {
            if (value.Length == 0) return new int[0];
            var values = value.Split(',');
            if (values.Length > 2 * max) throw new FormatException();
            return values.Select(v => Number(v, min, max)).ToArray();
        }

        private DateTime Period(DateTime d)
        {
            switch (_frequency)
            {
                case "WEEKLY": return d.Date.AddDays(-((int)d.DayOfWeek + 7 - _weekStart) % 7);
                case "MONTHLY": return new DateTime(d.Year, d.Month, 1);
                case "YEARLY": return new DateTime(d.Year, 1, 1);
                default: return d.Date;
            }
        }

        private bool Matches(DateTime d, DateTime start)
        {
            if (_months.Length > 0 && !_months.Contains(d.Month)) return false;
            if (_frequency == "YEARLY" && _months.Length == 0 && _weekdays.Count == 0
                && _monthDays.Length == 0 && d.Month != start.Month) return false;
            int days = DateTime.DaysInMonth(d.Year, d.Month);
            if (_monthDays.Length != 0 && !_monthDays.Contains(d.Day) && !_monthDays.Contains(d.Day - days - 1)) return false;
            if (_weekdays.Count == 0)
            {
                if (_frequency == "WEEKLY") return d.DayOfWeek == start.DayOfWeek;
                return _frequency == "DAILY" || _monthDays.Length > 0 || d.Day == start.Day;
            }
            bool year = _frequency == "YEARLY" && _months.Length == 0;
            int index = year ? d.DayOfYear : d.Day;
            int length = year ? (DateTime.IsLeapYear(d.Year) ? 366 : 365) : days;
            foreach (var wd in _weekdays)
                if (wd.Key == (int)d.DayOfWeek && (wd.Value == 0 || wd.Value == (index - 1) / 7 + 1
                    || wd.Value == -1 - (length - index) / 7)) return true;
            return false;
        }

        // COUNT includes skipped (EXDATE) occurrences. BYSETPOS is applied to
        // the complete period before clipping to the requested date range.
        internal IEnumerable<DateTime> Dates(DateTime start, DateTime from, DateTime end, Action spend)
        {
            DateTime first = Period(start);
            DateTime period = _count < int.MaxValue || from <= start ? first : Period(from);
            int seen = 0;
            while (period < end)
            {
                int index, days;
                switch (_frequency)
                {
                    case "YEARLY": index = period.Year - first.Year; days = DateTime.IsLeapYear(period.Year) ? 366 : 365; break;
                    case "MONTHLY": index = (period.Year - first.Year) * 12 + period.Month - first.Month;
                        days = DateTime.DaysInMonth(period.Year, period.Month); break;
                    case "WEEKLY": index = (period - first).Days / 7; days = 7; break;
                    default: index = (period - first).Days; days = 1; break;
                }
                spend();
                if (index % _interval == 0)
                {
                    var dates = new List<DateTime>();
                    for (int i = 0; i < days; i++)
                    {
                        spend();
                        DateTime date = period.AddDays(i);
                        if (Matches(date, start)) dates.Add(date.Add(start.TimeOfDay));
                    }
                    for (int i = 0; i < dates.Count; i++)
                    {
                        DateTime d = dates[i];
                        if (d < start || (_positions.Length > 0 && !_positions.Contains(i + 1)
                            && !_positions.Contains(i - dates.Count))) continue;
                        if (++seen > _count || d >= end) yield break;
                        if (d >= from) yield return d;
                    }
                }
                period = period.AddDays(days);
            }
        }
    }
}
