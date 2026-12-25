using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ChinaClock
{
    internal static class AgendaRuleOptions
    {
        internal static readonly int[] Leads = { -1, 0, 5, 10, 15, 30, 60 };
        internal static readonly string[] LeadLabels = { "提醒跟随设置", "准时提醒", "提前 5 分钟", "提前 10 分钟",
            "提前 15 分钟", "提前 30 分钟", "提前 60 分钟" };
    }

    // 编辑框和保存共用同一份解析结果。相对时间只在修改输入时计算。
    internal sealed class QuickAgenda
    {
        internal readonly List<AgendaItem> Items = new List<AgendaItem>();
        internal readonly List<int> LineNumbers = new List<int>();
        internal string Error;
        internal int ErrorLine;

        private const string Number = @"(?:[0-9]{1,3}|[零〇一二两三四五六七八九十]{1,3})";
        private static readonly Regex Relative = new Regex(@"^(?:(?<n>[0-9]+|[零〇一二两三四五六七八九十]{1,3})\s*(?<unit>分钟|小时)|半小时)后", RegexOptions.Compiled);
        private static readonly Regex DatePrefix = new Regex(@"^(?:今天|明天|后天|大后天|(?<next>下)?(?:周|星期)(?<dow>[一二三四五六日天]))", RegexOptions.Compiled);
        private static readonly Regex Clock = new Regex(
            @"^(?<period>凌晨|早上|上午|中午|下午|晚上)?\s*(?:(?<hour>[0-9]{1,2}):(?<minute>[0-9]{2})(?![0-9:])|(?<hour>" +
            Number + @")点(?!心|点)(?:钟|(?<half>半)|(?<minute>" + Number + @")分|(?<minute>[0-9]{2})(?![0-9号楼人月日年组次张]))?)", RegexOptions.Compiled);
        private static readonly Regex InvalidClock = new Regex(@"^(?:凌晨|早上|上午|中午|下午|晚上)?\s*[0-9]{1,2}\s*:(?:\s*[0-9]|$)", RegexOptions.Compiled);
        // 行内出现时段词或带分钟的时间（如 下午3点、9点30分、15:00）却没有被行首消费，说明日期写法无法识别，报错而不是静默存成全天。
        private static readonly Regex LooseClock = new Regex(
            @"(?:凌晨|早上|上午|中午|下午|晚上)\s*(?:[0-9]{1,2}:[0-9]{2}|" + Number + @"点(?:半|" + Number + @"分)?)"
            + @"|[0-9]{1,2}:[0-9]{2}|" + Number + @"点(?:半|" + Number + @"分)", RegexOptions.Compiled);

        internal static QuickAgenda Parse(DateTime day, IList<string> lines, HashSet<string> baseline, DateTime utc, TimeZoneInfo zone, bool recognize = true)
        {
            var draft = new QuickAgenda();
            if (lines == null) return draft;
            DateTime today = TimeZoneInfo.ConvertTimeFromUtc(utc, zone).Date;
            for (int i = 0; i < lines.Count; i++)
            {
                string row = (lines[i] ?? "").Trim();
                if (row.Length == 0) continue;
                if (!AgendaLine.IsSingleLine(row))
                {
                    draft.ErrorLine = i + 1;
                    draft.Error = "第 " + (i + 1) + " 行不能含有换行或空字符。";
                    break;
                }
                AgendaItem item = AgendaStore.ParseLine(AgendaStore.ItDate(day) + "|" + row);
                // 历史全天标题（如“明天 15:00 开会”）在未修改时按原样保留。
                if (!recognize)
                {
                    if (AgendaLine.TimePrefix.IsMatch(row))
                    {
                        draft.ErrorLine = i + 1;
                        draft.Error = "第 " + (i + 1) + " 行以 HH:mm 开头，请开启识别或在标题前加文字。";
                        break;
                    }
                    item = new AgendaItem { Date = day.Date, Text = row };
                }
                else if (item == null || baseline == null || !baseline.Contains(AgendaStore.BuildLine(item)))
                {
                    string reason = ParseRow(day.Date, today, row, utc, zone, out item);
                    if (reason != null)
                    {
                        draft.ErrorLine = i + 1;
                        draft.Error = "第 " + (i + 1) + " 行" + reason;
                        break;
                    }
                }
                draft.Items.Add(item);
                draft.LineNumbers.Add(i + 1);
            }
            return draft;
        }

        private static string ParseRow(DateTime day, DateTime today, string row, DateTime utc, TimeZoneInfo zone, out AgendaItem item)
        {
            const string bad = "的提醒时间无效，请使用 24 小时制，例如 09:30。";
            item = null;
            // 只折叠用于识别前缀的等长字符，原文标题不改。
            char[] chars = row.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (chars[i] == '：') chars[i] = ':';
                else if (chars[i] >= '０' && chars[i] <= '９') chars[i] = (char)(chars[i] - '０' + '0');
            }
            string input = new string(chars);
            int consumed = 0;
            string time = null;
            Match relative = Relative.Match(input);
            if (relative.Success)
            {
                int n = relative.Groups["n"].Success ? ReadNumber(relative.Groups["n"].Value) : 30;
                if (n <= 0) return bad;
                DateTime start, targetUtc;
                try
                {
                    targetUtc = utc.AddMinutes(n * (relative.Groups["unit"].Value == "小时" ? 60.0 : 1.0));
                    start = TimeZoneInfo.ConvertTimeFromUtc(targetUtc, zone);
                }
                catch (ArgumentOutOfRangeException) { return bad; }
                day = start.Date;
                time = start.ToString("HH:mm", CultureInfo.InvariantCulture);
                // 本地日程只存到分钟。回拨后第二次出现的同一时刻无法按原意还原。
                DateTime restored;
                if (!ReminderSchedule.TryStartUtc(day, time, zone, out restored) ||
                    restored.Ticks / TimeSpan.TicksPerMinute != targetUtc.Ticks / TimeSpan.TicksPerMinute)
                    return "的目标时间在夏令时回拨后重复出现，保存后会提前提醒。请改选回拨结束后的非重复时段。";
                consumed = relative.Length;
            }
            else
            {
                Match date = DatePrefix.Match(input);
                string rest = input.Substring(date.Length).TrimStart();
                Match clock = Clock.Match(rest);
                if (!clock.Success && InvalidClock.IsMatch(rest)) return bad;
                // 没有时间时，只有独立的日期词才代表全天，避免误拆“明天会更好”。
                if (date.Success && (clock.Success || rest.Length == 0 || char.IsWhiteSpace(input[date.Length])))
                {
                    string dow = date.Groups["dow"].Value;
                    if (dow.Length > 0)
                    {
                        int index = "一二三四五六日".IndexOf(dow == "天" ? "日" : dow, StringComparison.Ordinal);
                        // 下周X 指下一个日历周的 X；周X、星期X 取包括今天在内最近的一天。
                        day = date.Groups["next"].Success
                            ? today.AddDays(7 - ((int)today.DayOfWeek + 6) % 7 + index)
                            : today.AddDays((index + 1 - (int)today.DayOfWeek + 7) % 7);
                    }
                    else day = today.AddDays(date.Value == "明天" ? 1 : date.Value == "后天" ? 2 : date.Value == "大后天" ? 3 : 0);
                    consumed = input.Length - rest.Length;
                }
                if (clock.Success)
                {
                    int h = ReadNumber(clock.Groups["hour"].Value);
                    int m = clock.Groups["half"].Success ? 30 : ReadNumber(clock.Groups["minute"].Value);
                    string period = clock.Groups["period"].Value;
                    if (h < 0 || h > 23 || m < 0 || m > 59 || (period.Length > 0 && (h > 12 || h == 0 && period != "凌晨"))) return bad;
                    if (period == "晚上" && h == 12)
                    {
                        day = day.AddDays(1);
                        h = 0;
                    }
                    else if (period == "中午" && h >= 3 && h <= 10)
                        return "的中午只用于 11 点、12 点和下午 1、2 点，其他时间请改用 24 小时制，例如 15:30。";
                    else if (period == "下午" || period == "晚上" || (period == "中午" && h < 11))
                    {
                        if (h < 12) h += 12;
                    }
                    else if (period == "凌晨" && h == 12) h = 0;
                    if (zone.IsInvalidTime(DateTime.SpecifyKind(day.AddHours(h).AddMinutes(m), DateTimeKind.Unspecified))) return bad;
                    time = new DateTime(1, 1, 1, h, m, 0).ToString("HH:mm", CultureInfo.InvariantCulture);
                    consumed = input.Length - rest.Length + clock.Length;
                }
                // 日期和时间都没识别出来，但行内带着可识别的时间：不允许静默存成当天的全天日程。
                else if (consumed == 0 && LooseClock.IsMatch(input))
                    return "的日期或时间写法未能识别，为避免时间丢失请改写，例如：明天下午3点开会。";
            }
            string title = row.Substring(consumed).Trim();
            if (title.Length == 0) return "缺少日程内容，请在时间后填写内容，或清空该行以删除。";
            item = new AgendaItem { Date = day, Time = time, Text = title };
            return null;
        }

        private static int ReadNumber(string value)
        {
            if (value.Length == 0) return 0;
            int number;
            if (int.TryParse(value, out number)) return number;
            value = value.Replace('两', '二').Replace('〇', '零');
            const string digits = "零一二三四五六七八九";
            int pos = value.IndexOf('十');
            if (pos < 0) return value.Length == 1 ? digits.IndexOf(value[0]) : -1;
            if (pos > 1 || value.Length > pos + 2 || pos != value.LastIndexOf('十')) return -1;
            return (pos == 0 ? 1 : digits.IndexOf(value[0])) * 10 + (pos == value.Length - 1 ? 0 : digits.IndexOf(value[pos + 1]));
        }
    }
}
