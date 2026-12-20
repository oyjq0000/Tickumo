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
            if (string.IsNullOrWhiteSpace(Text) || Text.IndexOf('\r') >= 0 || Text.IndexOf('\n') >= 0)
            {
                error = "日程标题不能为空或包含换行。";
                return false;
            }
            if (Time == null && TimePrefix.IsMatch(Text.TrimStart()))
            {
                error = "全天标题不能以时间开头，请调整标题或设置提醒时间。";
                return false;
            }

            string candidate = Build();
            AgendaLine read = parse(candidate);
            // The bridge can read legacy invalid annual dates. New writes must also be readable by the app.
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
