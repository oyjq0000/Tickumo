using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ChinaClock
{
    // The fields written to one agenda.txt line by both executables.
    internal class AgendaLine
    {
        internal static readonly Regex TimePrefix = new Regex("^(\\d{1,2}:\\d{2})\\s*", RegexOptions.Compiled);
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        public DateTime Date;                       // 具体日期；重复日程可在运行时填入发生日
        public int LunarMonth = -1, LunarDay = -1;  // 农历每年重复
        public int SolarMonth = -1, SolarDay = -1;  // 公历每年重复
        public string Text;
        public string Time;                         // H:mm / HH:mm；null 表示全天
        public bool Countdown;
        public int AdvanceDays;                     // 0 表示不提前
        public DateTime EndDate;                    // 跨天结束日；MinValue 表示单日

        // Local calendar rules. A negative lead follows the global reminder setting.
        internal int LeadMinutes = -1;
        internal string Repeat = "";
        internal bool LocalRule { get { return Repeat.Length != 0 || LeadMinutes >= 0; } }
        public bool Yearly { get { return LunarMonth > 0 || SolarMonth > 0; } }
        public bool IsMultiDay { get { return EndDate > Date; } }

        // 提前 N 天前缀：中文 提前 / 英文 advance（大小写不敏感；英文别名供 AI/跨平台脚本生成，见 MCP bridge）
        private static readonly Regex AdvanceRx = new Regex("^(?:提前|advance)\\s*([0-9]{1,2})\\s*",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // 剥离类型前缀并吞掉紧随的空白；忽略大小写（中文不受影响）。英文别名同义：
        // 倒数=countdown 农历=lunar 每年/公历=yearly/solar
        private static bool CutPrefix(ref string s, string p)
        {
            if (!s.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return false;
            s = s.Substring(p.Length).TrimStart();
            return true;
        }

        private static readonly char[] InvalidLineChars = { '\r', '\n', '\0' };

        internal static bool IsSingleLine(string value)
        {
            return value != null && value.IndexOfAny(InvalidLineChars) < 0;
        }

        // 解析单行，格式不符返回 null。
        internal static T Parse<T>(string line, bool allowLocalRules) where T : AgendaLine, new()
        {
            if (!IsSingleLine(line)) return null;
            string t = line.Trim();
            int i = t.IndexOf('|');
            if (i <= 0) return null;
            string left = t.Substring(0, i).Trim();
            string text = t.Substring(i + 1).Trim();
            if (text.Length == 0) return null;

            var it = new T();
            // 分钟和本地重复规则只能由桌面端管理。
            if (CutPrefix(ref left, "分钟 "))
            {
                int space = left.IndexOf(' ');
                if (space <= 0 || !int.TryParse(left.Substring(0, space), NumberStyles.None,
                    Invariant, out it.LeadMinutes) || it.LeadMinutes > 60) return null;
                left = left.Substring(space + 1).Trim();
            }
            if (CutPrefix(ref left, "每天 ")) it.Repeat = "每天";
            else if (CutPrefix(ref left, "每周 ")) it.Repeat = "每周";
            else if (CutPrefix(ref left, "工作日 ")) it.Repeat = "工作日";
            if (!allowLocalRules && it.LocalRule) return null;
            Match adv = AdvanceRx.Match(left);
            if (adv.Success)
            {
                if (!int.TryParse(adv.Groups[1].Value, NumberStyles.None, Invariant, out it.AdvanceDays)) return null;
                left = left.Substring(adv.Length).Trim();
            }
            if (CutPrefix(ref left, "倒数") || CutPrefix(ref left, "countdown"))
            {
                // 倒数日：倒数 2027-06-07|高考 → 目标日提醒 + 卡片/清单显示倒计时
                DateTime cd;
                if (!DateTime.TryParseExact(left, "yyyy-MM-dd", Invariant, DateTimeStyles.None, out cd)) return null;
                it.Countdown = true;
                it.Date = cd.Date;
            }
            else if (CutPrefix(ref left, "农历") || CutPrefix(ref left, "lunar"))
            {
                int dash = left.IndexOf('-');
                int m, d;
                if (dash <= 0 || !int.TryParse(left.Substring(0, dash).Trim(), NumberStyles.None, Invariant, out m)
                    || !int.TryParse(left.Substring(dash + 1).Trim(), NumberStyles.None, Invariant, out d)) return null;
                if (m < 1 || m > 12 || d < 1 || d > 30) return null;
                it.LunarMonth = m; it.LunarDay = d;
            }
            else if (CutPrefix(ref left, "每年") || CutPrefix(ref left, "公历") || CutPrefix(ref left, "yearly") || CutPrefix(ref left, "solar"))
            {
                int dash = left.IndexOf('-');
                int m, d;
                if (dash <= 0 || !int.TryParse(left.Substring(0, dash).Trim(), NumberStyles.None, Invariant, out m)
                    || !int.TryParse(left.Substring(dash + 1).Trim(), NumberStyles.None, Invariant, out d)) return null;
                // 审查 T10：完整校验月日组合——02-31/04-31 这类不存在的组合直接拒绝，
                // 否则带提前量时 new DateTime 抛异常会中断整轮提醒扫描。
                // 02-29 按约定接受（闰年生效，OccursOn 天然只在闰年命中）
                if (!IsValidSolarDay(m, d)) return null;
                it.SolarMonth = m; it.SolarDay = d;
            }
            else
            {
                // 一次性：单日期，或 "开始 结束"（跨天区间，如 2026-01-01 2026-01-05）
                int sp = left.IndexOf(' ');
                string s1 = sp > 0 ? left.Substring(0, sp).Trim() : left;
                DateTime d0;
                if (!DateTime.TryParseExact(s1, "yyyy-MM-dd", Invariant, DateTimeStyles.None, out d0)) return null;
                it.Date = d0.Date;
                if (sp > 0)
                {
                    DateTime d2;
                    if (!DateTime.TryParseExact(left.Substring(sp + 1).Trim(), "yyyy-MM-dd",
                            Invariant, DateTimeStyles.None, out d2) || d2 < d0) return null;
                    it.EndDate = d2.Date;
                }
            }

            Match tm = TimePrefix.Match(text);
            if (tm.Success)
            {
                it.Time = tm.Groups[1].Value;
                DateTime clock;
                if (!DateTime.TryParseExact(it.Time, "H:mm", Invariant, DateTimeStyles.None, out clock)) return null;
                text = text.Substring(tm.Length).Trim();
                if (text.Length == 0) return null;
            }
            if ((it.LeadMinutes >= 0 && it.Time == null) ||
                (it.Repeat.Length > 0 && (it.Yearly || it.Countdown || it.IsMultiDay))) return null;
            it.Text = text;
            return it;
        }

        internal bool SameDateRule(AgendaLine other)
        {
            if (Repeat != other.Repeat || LeadMinutes != other.LeadMinutes || Countdown != other.Countdown || Yearly != other.Yearly) return false;
            if (Yearly)
            {
                if (LunarMonth > 0) return LunarMonth == other.LunarMonth && LunarDay == other.LunarDay;
                return other.LunarMonth <= 0 && SolarMonth == other.SolarMonth && SolarDay == other.SolarDay;
            }
            return Date.Date == other.Date.Date && IsMultiDay == other.IsMultiDay
                && (!IsMultiDay || EndDate.Date == other.EndDate.Date);
        }

        internal static bool IsValidSolarDay(int month, int day)
        {
            return month >= 1 && month <= 12 && day >= 1 && day <= DateTime.DaysInMonth(2000, month);
        }

        internal string Build()
        {
            const string dateFormat = "yyyy-MM-dd";
            string datePart;
            if (Countdown) datePart = "倒数 " + Date.ToString(dateFormat, Invariant);
            else if (LunarMonth > 0) datePart = "农历 " + LunarMonth.ToString("00-", Invariant) + LunarDay.ToString("00", Invariant);
            else if (SolarMonth > 0) datePart = "每年 " + SolarMonth.ToString("00-", Invariant) + SolarDay.ToString("00", Invariant);
            else
            {
                datePart = Date.ToString(dateFormat, Invariant);
                if (IsMultiDay) datePart += " " + EndDate.ToString(dateFormat, Invariant);
            }
            if (AdvanceDays > 0) datePart = "提前 " + AdvanceDays.ToString(Invariant) + " " + datePart;
            if (Repeat.Length != 0) datePart = Repeat + " " + datePart;
            if (LeadMinutes >= 0) datePart = "分钟 " + LeadMinutes.ToString(Invariant) + " " + datePart;
            return datePart + "|" + (Time == null ? Text : Time + " " + Text);
        }

        internal bool TryBuild(Func<string, AgendaLine> parse, out string line, out string error)
        {
            line = null;
            if (string.IsNullOrWhiteSpace(Text) || !IsSingleLine(Text))
            {
                error = "日程标题不能为空，也不能含有换行或空字符。";
                return false;
            }
            if (Time == null && TimePrefix.IsMatch(Text.TrimStart()))
            {
                error = "全天标题不能以时间开头，请调整标题或设置提醒时间。";
                return false;
            }

            string candidate = Build();
            AgendaLine read = parse(candidate);
            if (read == null || Text != read.Text || Time != read.Time || AdvanceDays != read.AdvanceDays
                || !SameDateRule(read) || (read.LunarMonth <= 0 && read.SolarMonth > 0 && !IsValidSolarDay(read.SolarMonth, read.SolarDay)))
            {
                error = "当前日程格式无法原样保存这些字段，请检查标题、日期和时间。";
                return false;
            }
            line = candidate;
            error = null;
            return true;
        }
    }
}
