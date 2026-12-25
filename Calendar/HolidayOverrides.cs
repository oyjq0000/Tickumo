using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace ChinaClock
{
    internal static class HolidayOverrides
    {
        internal static readonly object Gate = new object();
        private static readonly string[] Header = {
            "# 节假日自定义配置（每年国务院公布调休安排后，在此补充即可）",
            "# 内置规则已自动标注法定假日（元旦/春节/清明/五一/端午/中秋/国庆），无需在此重复。",
            "# 格式：每行一条，以 休 或 班 开头，后跟日期，可带结束日期表示范围：",
            "#   休 2026-10-01 2026-10-08",
            "#   班 2026-09-27"
        };

        internal sealed class Snapshot
        {
            internal readonly byte[] Bytes;
            internal readonly List<string> Lines = new List<string>();
            internal readonly Dictionary<DateTime, string> Days = new Dictionary<DateTime, string>();

            internal Snapshot(byte[] bytes)
            {
                Bytes = bytes;
                using (var reader = new StringReader(LocalDataFile.ReadText(bytes)))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        Lines.Add(line);
                        string badge;
                        DateTime start, end;
                        if (!ReadRange(line, out badge, out start, out end)) continue;
                        for (DateTime day = start; ; day = day.AddDays(1))
                        {
                            Days[day] = badge;
                            if (day == end) break;
                        }
                    }
                }
            }

            internal string Badge(DateTime day)
            {
                string badge;
                return Days.TryGetValue(day.Date, out badge) ? badge : null;
            }
        }

        internal static Snapshot Read(string path) { return new Snapshot(LocalDataFile.ReadOptional(path)); }

        internal static void EnsureFile(string path)
        {
            lock (Gate)
            {
                if (LocalDataFile.ReadOptional(path) != null) return;
                LocalDataFile.Replace(path, Text(Header), null);
            }
        }

        // Apply just the displayed day's change to the latest file. A concurrent edit on
        // that date must be shown before the user can act on it.
        internal static bool TrySet(string path, Snapshot shown, DateTime date, string badge, out Snapshot latest)
        {
            if (shown == null) throw new InvalidOperationException("请先重新读取节假日配置。");
            date = date.Date;
            lock (Gate)
            {
                latest = Read(path);
                string current = latest.Badge(date);
                if (shown.Badge(date) != current) return false;
                if (current == badge) return true;
                var lines = new List<string>();
                if (latest.Bytes == null) lines.AddRange(Header);
                foreach (string line in latest.Lines)
                {
                    string oldBadge;
                    DateTime start, end;
                    if (!ReadRange(line, out oldBadge, out start, out end) || date < start || date > end)
                    {
                        lines.Add(line);
                        continue;
                    }
                    if (start < date) lines.Add(FormatRange(oldBadge, start, date.AddDays(-1)));
                    if (date < end) lines.Add(FormatRange(oldBadge, date.AddDays(1), end));
                }
                if (badge != null) lines.Add(FormatRange(badge, date, date));
                string content = Text(lines);
                LocalDataFile.Replace(path, content, latest.Bytes, path + ".bak");
                latest = new Snapshot(LocalDataFile.Utf8.GetBytes(content));
                return true;
            }
        }

        internal static bool ReadRange(string raw, out string badge, out DateTime start, out DateTime end)
        {
            badge = null;
            start = end = DateTime.MinValue;
            string[] parts = raw.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || (parts[0] != "休" && parts[0] != "班") || !ReadDate(parts[1], out start))
                return false;
            if (parts.Length < 3 || !ReadDate(parts[2], out end)) end = start;
            if (end < start || end > start.AddYears(10)) return false;
            badge = parts[0];
            start = start.Date;
            end = end.Date;
            return true;
        }

        private static bool ReadDate(string text, out DateTime date)
        {
            // Only ISO dates. The locale-dependent fallback once turned "班 09/27"
            // into a silent override of the current year.
            return DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
        }

        private static string FormatRange(string badge, DateTime first, DateTime last)
        {
            string line = badge + " " + first.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return last == first ? line : line + " " + last.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private static string Text(IEnumerable<string> lines) { return string.Join(Environment.NewLine, lines) + Environment.NewLine; }
    }
}
