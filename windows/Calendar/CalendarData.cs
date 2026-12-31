using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ChinaClock
{
    // ============================ 历法数据 ============================

    // 农历（.NET 内置 ChineseLunisolarCalendar，1901-2100）+ 节气日期表
    // + 干支纪年/月/日 + 节日 + 法定假日 + holidays.txt 自定义 休/班
    internal static class CalendarData
    {
        private static readonly ChineseLunisolarCalendar Lunar = new ChineseLunisolarCalendar();
        // 干支三表供 Almanac（黄历）复用（F1）
        internal static readonly string[] Stems = { "甲", "乙", "丙", "丁", "戊", "己", "庚", "辛", "壬", "癸" };
        internal static readonly string[] Branches = { "子", "丑", "寅", "卯", "辰", "巳", "午", "未", "申", "酉", "戌", "亥" };
        internal static readonly string[] Animals = { "鼠", "牛", "虎", "兔", "龙", "蛇", "马", "羊", "猴", "鸡", "狗", "猪" };
        private static readonly string[] LunarMonths = { "正月", "二月", "三月", "四月", "五月", "六月", "七月", "八月", "九月", "十月", "冬月", "腊月" };
        private static readonly string[] LunarDays = {
            "初一","初二","初三","初四","初五","初六","初七","初八","初九","初十",
            "十一","十二","十三","十四","十五","十六","十七","十八","十九","二十",
            "廿一","廿二","廿三","廿四","廿五","廿六","廿七","廿八","廿九","三十" };

        // 节气按小寒到冬至排序。常量公式仅为日期表范围外的旧调用保留。
        private static readonly string[] TermNames = {
            "小寒","大寒","立春","雨水","惊蛰","春分","清明","谷雨",
            "立夏","小满","芒种","夏至","小暑","大暑","立秋","处暑",
            "白露","秋分","寒露","霜降","立冬","小雪","大雪","冬至" };
        private static readonly double[] TermC = {
            5.4055,20.12,3.87,18.73,5.63,20.646,4.81,20.1,
            5.52,21.04,5.678,21.37,7.108,22.83,7.5,23.13,
            7.646,23.042,8.318,23.438,7.438,22.36,7.18,21.94 };
        private static readonly int[] TermMonth = { 1,1,2,2,3,3,4,4,5,5,6,6,7,7,8,8,9,9,10,10,11,11,12,12 };

        private static readonly Dictionary<int, DateTime> _cnyCache = new Dictionary<int, DateTime>();
        private static readonly Dictionary<int, DateTime[]> _termYearCache = new Dictionary<int, DateTime[]>();
        private static readonly object HolidayDataGate = new object();
        private static Dictionary<DateTime, string> _overrides = new Dictionary<DateTime, string>();
        private static bool _overridesLoaded;
        private static Dictionary<DateTime, string> _online; // holiday-cn 在线假日数据（B1）

        public sealed class DayInfo
        {
            public string LunarText;      // 农历日短格式（网格小字）：廿四 / 十月（初一显示月名）
            public string LunarFullText;  // 农历日完整格式（面板头部）：九月廿四
            public string TermName;       // 节气名或 null
            public string Festival;       // 节日名或 null
            public string OtherFestival;  // 公历与农历节日同日时，留给详情和悬停提示
            public bool WeekendOnly;       // 自然周末，不含法定假日、调休或手动指定的休息日
            public bool StatutoryRest;    // 法定假日
            public string Badge;          // "休"/"班"/null（含 holidays.txt 覆盖）
            // 仅改变日历角标，保留休班配置、日期计算及同步使用的原值。
            public string DisplayBadge { get { return Badge == "休" && !WeekendOnly ? "假" : Badge; } }
            public string GanZhiYear, GanZhiMonth, GanZhiDay, Animal;
            public string LunarYearText { get { return string.IsNullOrEmpty(Animal) ? "" : GanZhiYear + Animal + "年"; } }
            public string LunarDateText { get { return string.IsNullOrEmpty(Animal) ? "" : LunarYearText + " " + LunarFullText; } }
        }

        // DayInfo 日期缓存：Get 每次含多次农历换算，月历每帧逐格调用（滚动动画 60fps）必须缓存；
        // 覆盖数据/在线假日变更时由 ReloadOverrides/SetOnlineData 清空
        private static readonly Dictionary<DateTime, DayInfo> _diCache = new Dictionary<DateTime, DayInfo>();

        public static DayInfo Get(DateTime d)
        {
            lock (HolidayDataGate) return GetCore(d.Date);
        }

        private static DayInfo GetCore(DateTime d)
        {
            DayInfo cached;
            if (_diCache.TryGetValue(d, out cached)) return cached;
            DayInfo di = new DayInfo();
            int ly, lm, ld; bool leap;
            // 越界防护（审查 T10）：网格灰显邻月日期可能落在底层农历支持范围之外
            //（如查看 1901-01 时的 1900-12 格、2100-12 后段），降级显示而不抛异常
            if (!InLunarRange(d))
            {
                di.TermName = null;
                di.Festival = SolarFestivalName(d);
                bool weekend10 = d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday;
                di.WeekendOnly = weekend10;
                di.Badge = weekend10 ? "休" : null;
                di.LunarText = "";
                di.LunarFullText = "";
                _diCache[d] = di;
                return di;
            }
            ToLunar(d, out ly, out lm, out leap, out ld);
            // 仅初一（含闰月初一）展示月名，其余展示日名（审查 T08：此前闰月整月
            // 固定显示"闰X月"，看不到对应日名）
            di.LunarText = ld == 1 ? (leap ? "闰" : "") + LunarMonths[lm - 1] : LunarDays[ld - 1];
            di.LunarFullText = (leap ? "闰" : "") + LunarMonths[lm - 1] + LunarDays[ld - 1];
            di.TermName = TermOfDay(d);
            string solar = SolarFestivalName(d), lunar = LunarFestivalName(d, ly, lm, leap, ld);
            // 2 月 14 日可能恰逢除夕或春节，网格优先显示农历换年的节点。
            bool newYear = lunar == "春节" || lunar == "除夕";
            di.Festival = newYear ? lunar : solar ?? lunar;
            if (solar != null && lunar != null) di.OtherFestival = newYear ? solar : lunar;
            di.StatutoryRest = IsStatutoryRest(d);

            int gz = Mod((int)(d - new DateTime(1949, 10, 1)).Days, 60); // 1949-10-01 = 甲子日
            di.GanZhiDay = Stems[gz % 10] + Branches[gz % 12];
            di.GanZhiYear = Stems[Mod(ly - 4, 10)] + Branches[Mod(ly - 4, 12)];
            di.Animal = Animals[Mod(ly - 4, 12)];
            di.GanZhiMonth = GanZhiMonthName(d);

            string ov = OverrideFor(d);
            // 角标优先级：holidays.txt 手动配置 > 在线假日数据(B1) > 法定假日 > 普通周末（周末也是休息日）
            bool weekend = d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday;
            di.WeekendOnly = weekend && !di.StatutoryRest && ov == null;
            di.Badge = ov ?? (di.StatutoryRest || weekend ? "休" : null);
            _diCache[d] = di;
            return di;
        }

        // ---- 农历 ----

        // .NET 农历月份是含闰月的序号（闰 m 月自身占 lm 序号位）：闰月当天 month==lm，
        // 也要归一到真实月号 m（审查 T08：此前只在 month>lm 时减一，闰六月被显示成"闰七月"）
        private static void ToLunar(DateTime d, out int year, out int month, out bool leap, out int day)
        {
            year = Lunar.GetYear(d);
            month = Lunar.GetMonth(d);
            day = Lunar.GetDayOfMonth(d);
            int lm = Lunar.GetLeapMonth(year); // 闰月的“月序号”(1~13)，0=无闰月
            leap = lm != 0 && month == lm;
            if (lm != 0 && month >= lm) month--;
        }

        // 日期是否在底层农历支持范围内（1901-02-19 ~ 2100-12-14 附近，以实例常量为准）
        internal static bool InLunarRange(DateTime d)
        {
            return d >= Lunar.MinSupportedDateTime.Date && d <= Lunar.MaxSupportedDateTime.Date;
        }

        // 农历 lunarYear 年 m 月 day 日对应的公历日期（不支持闰月查询）
        public static DateTime LunarDate(int lunarYear, int m, int day)
        {
            DateTime d = CnyDate(lunarYear);
            DateTime hi = Lunar.MaxSupportedDateTime.Date;
            for (int i = 0; i < 400; i++)
            {
                if (d > hi) break; // 扫描越过底层支持上限（2100 农历年尾），按未找到处理
                int yy, mm, dd; bool leap;
                ToLunar(d, out yy, out mm, out leap, out dd);
                if (yy > lunarYear) break;
                if (yy == lunarYear && mm == m && dd == day && !leap) return d;
                d = d.AddDays(1);
            }
            throw new Exception("未找到农历日期 " + lunarYear + "-" + m + "-" + day);
        }

        // lunarYear 年正月初一（春节）公历日期
        public static DateTime CnyDate(int lunarYear)
        {
            lock (HolidayDataGate) return CnyDateCore(lunarYear);
        }

        private static DateTime CnyDateCore(int lunarYear)
        {
            DateTime hit;
            if (_cnyCache.TryGetValue(lunarYear, out hit)) return hit;
            DateTime d = new DateTime(lunarYear, 1, 15);
            // 1901 年的正月初一也是底层日历的第一天，不能从 1 月 15 日开始换算。
            if (d < Lunar.MinSupportedDateTime.Date) d = Lunar.MinSupportedDateTime.Date;
            DateTime hi = Lunar.MaxSupportedDateTime.Date;
            while (d <= new DateTime(lunarYear, 3, 10))
            {
                if (d > hi) break; // 超出底层支持范围（如 2101 春节），按未找到处理（审查 T10）
                int y, m, day; bool leap;
                ToLunar(d, out y, out m, out leap, out day);
                if (y == lunarYear && m == 1 && day == 1 && !leap) { _cnyCache[lunarYear] = d; return d; }
                d = d.AddDays(1);
            }
            throw new Exception("未找到春节 " + lunarYear);
        }

        // 公历月可能横跨两个农历年。春节在当月 1 日时，全月已是新的生肖年。
        internal static string MonthYearText(DateTime month, bool compact)
        {
            if (month.Year < 1901 || month.Year > 2100) return "";
            DateTime first = new DateTime(month.Year, month.Month, 1);
            if (first.Month <= 2)
            {
                DateTime start = CnyDate(first.Year);
                if (start.Month == first.Month && start.Day > 1)
                {
                    string since = start.ToString("M月d日", CultureInfo.InvariantCulture) + "起为";
                    return since + (compact ? Get(start).Animal + "年" : Get(start).LunarYearText);
                }
            }
            return Get(first).LunarYearText;
        }

        // ---- 节气 ----

        public static DateTime TermDate(int year, string termName)
        {
            int idx = Array.IndexOf(TermNames, termName);
            if (idx < 0) throw new ArgumentException("未知节气。", "termName");
            int day;
            if (!SolarTermDates.TryGetDay(year, idx, out day))
            {
                int y = year % 100;
                day = (int)(y * 0.2422 + TermC[idx]) - y / 4;
            }
            return new DateTime(year, TermMonth[idx], day);
        }

        private static string TermOfDay(DateTime d)
        {
            DateTime[] arr;
            if (!_termYearCache.TryGetValue(d.Year, out arr))
            {
                arr = new DateTime[24];
                for (int i = 0; i < 24; i++) arr[i] = TermDate(d.Year, TermNames[i]);
                _termYearCache[d.Year] = arr;
            }
            for (int i = 0; i < 24; i++)
                if (arr[i] == d.Date) return TermNames[i];
            return null;
        }

        // ---- 干支 ----

        // 干支月以节气为界（寅月从立春起），月干按“五虎遁”由年干推得；
        // 仅推算月干时以立春分年，日历的干支年和生肖均按农历正月初一切换。
        public static string GanZhiMonthName(DateTime d)
        {
            // 12 节：小寒、立春、惊蛰、清明、立夏、芒种、小暑、立秋、白露、寒露、立冬、大雪
            string[] jie = { "小寒", "立春", "惊蛰", "清明", "立夏", "芒种", "小暑", "立秋", "白露", "寒露", "立冬", "大雪" };
            int[] jieMonthIndex = { 11, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 }; // 寅=0
            DateTime best = DateTime.MinValue;
            int jieIdx = -1;
            for (int y = d.Year - 1; y <= d.Year; y++)
                for (int i = 0; i < 12; i++)
                {
                    DateTime t = TermDate(y, jie[i]);
                    if (t <= d.Date && t > best) { best = t; jieIdx = i; }
                }
            int m = jieMonthIndex[jieIdx];
            int gzYear = d.Date >= TermDate(d.Year, "立春") ? d.Year : d.Year - 1;
            int ystem = Mod(gzYear - 4, 10);
            int first = (ystem % 5) * 2 + 2; // 五虎遁：甲己→丙寅、乙庚→戊寅、丙辛→庚寅…
            int stem = (first + m) % 10;
            int branch = (2 + m) % 12;
            return Stems[stem] + Branches[branch];
        }

        // ---- 节日 ----

        private static string SolarFestivalName(DateTime d)
        {
            switch (d.Month * 100 + d.Day)
            {
                case 101: return "元旦";
                case 214: return "情人节";
                case 308: return "妇女节";
                case 312: return "植树节";
                case 401: return "愚人节";
                case 501: return "劳动节";
                case 504: return "青年节";
                case 601: return "儿童节";
                case 701: return "建党节";
                case 801: return "建军节";
                case 910: return "教师节";
                case 1001: return "国庆节";
                case 1031: return "万圣节";
                case 1224: return "平安夜";
                case 1225: return "圣诞节";
            }
            if (d.Month == 5 && d.DayOfWeek == DayOfWeek.Sunday && (d.Day - 1) / 7 == 1) return "母亲节";
            if (d.Month == 6 && d.DayOfWeek == DayOfWeek.Sunday && (d.Day - 1) / 7 == 2) return "父亲节";
            try { if (d.Date == TermDate(d.Year, "清明").AddDays(-1)) return "寒食"; } catch { }
            if (d.Month == 11 && d.DayOfWeek == DayOfWeek.Thursday && (d.Day - 1) / 7 == 3) return "感恩节";
            return null;
        }

        private static string LunarFestivalName(DateTime d, int y, int m, bool leap, int day)
        {
            if (leap) return null;
            if (m == 1 && day == 1) return "春节";
            if (m == 1 && day == 7) return "人日";
            if (m == 1 && day == 15) return "元宵";
            if (m == 2 && day == 2) return "龙抬头";
            if (m == 3 && day == 3) return "上巳";
            if (m == 5 && day == 5) return "端午";
            if (m == 7 && day == 7) return "七夕";
            if (m == 7 && day == 15) return "中元";
            if (m == 8 && day == 15) return "中秋";
            if (m == 9 && day == 9) return "重阳";
            if (m == 12 && day == 8) return "腊八";
            if (m == 12 && day == 23) return "小年";
            if (m == 12 && day >= 29 && y < 2100 && d.Date == CnyDate(y + 1).AddDays(-1)) return "除夕";
            return null;
        }

        // ---- 法定假日（基础规则与年度调休分离，审查 T11）----
        // 基础法定休日由《全国年节及纪念日放假办法》（2025 年起施行）直接规定，对所有
        // 生效年份恒定：元旦1、春节4(除夕+初一~初三)、清明1、劳动节2(5.1~5.2)、
        // 端午1、中秋1、国庆3(10.1~10.3)，共 13 天。这类日期不随年度安排变化，
        // 不再设上限年（此前硬编码 2025..2026 导致 2027 元旦等被漏标）。
        // 每年单定的只有"调休"（补班/连休安排）——请用 holidays.txt 或在线数据补充，
        // 两者优先级都高于本基础规则（见 Get 的角标逻辑）。
        private const int StatutoryKnownFromYear = 2025; // 新放假办法施行年（此前年份按旧办法，不标注）
        public static bool IsStatutoryRest(DateTime d)
        {
            if (d.Year < StatutoryKnownFromYear) return false;
            if (!InLunarRange(d)) return false; // 底层农历范围外无法换算（审查 T10）
            if (d.Month == 1 && d.Day == 1) return true;    // 元旦
            if (d.Month == 5 && d.Day <= 2) return true;    // 劳动节（5.1~5.2）
            if (d.Month == 10 && d.Day <= 3) return true;   // 国庆（10.1~10.3）
            if (d.Date == TermDate(d.Year, "清明")) return true; // 清明
            int y, m, day; bool leap;
            ToLunar(d, out y, out m, out leap, out day);
            if (leap) return false;
            if (m == 1 && day >= 1 && day <= 3) return true;     // 春节
            try { if (d.Date == CnyDate(y + 1).AddDays(-1)) return true; } catch { } // 除夕（y+1 越界时跳过）
            if (m == 5 && day == 5) return true;                 // 端午
            if (m == 8 && day == 15) return true;                // 中秋
            return false;
        }

        // ---- holidays.txt 自定义 休/班 ----

        public static string OverrideFilePath
        {
            get
            {
                return Path.Combine(AgendaStore.DataDir, "holidays.txt");
            }
        }

        public static void EnsureOverrideFile()
        {
            HolidayOverrides.EnsureFile(OverrideFilePath);
        }

        private static void LoadOverrides()
        {
            try { _overrides = HolidayOverrides.Read(OverrideFilePath).Days; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (DecoderFallbackException) { }
            _overridesLoaded = true;
        }

        private static string OverrideFor(DateTime d)
        {
            if (!_overridesLoaded) LoadOverrides();
            string s;
            if (_overrides.TryGetValue(d.Date, out s)) return s;                    // 手动配置最高
            if (_online != null && _online.TryGetValue(d.Date, out s)) return s;    // 在线数据次之
            return null;
        }

        // holiday-cn 拉取的数据注入日历（B1/N4）：角标 + 节日名
        private static Dictionary<DateTime, string> _onlineNames;
        public static void SetOnlineData(Dictionary<DateTime, string> badges, Dictionary<DateTime, string> names)
        {
            lock (HolidayDataGate)
            {
                _online = badges == null ? null : new Dictionary<DateTime, string>(badges);
                _onlineNames = names == null ? null : new Dictionary<DateTime, string>(names);
                _diCache.Clear();
            }
        }

        // 某天农历（N3：农历生日判定用）。正月=1
        public static void LunarOf(DateTime d, out int y, out int m, out bool leap, out int day)
        {
            ToLunar(d, out y, out m, out leap, out day);
        }

        // 最近一个法定/传统节日（含 today 当天）。从 ClockForm 迁来供时钟提示与
        // 日历详情卡片共用（F1）。仅统计有固定日期的节日，不含普通周末。
        public static bool NextFestival(DateTime today, out DateTime date, out string name)
        {
            DateTime best = DateTime.MaxValue; string bestName = null;
            for (int y = today.Year; y <= today.Year + 1; y++)
            {
                AddCand(ref best, ref bestName, new DateTime(y, 1, 1), "元旦", today);
                AddCand(ref best, ref bestName, TermDate(y, "清明"), "清明", today);
                AddCand(ref best, ref bestName, new DateTime(y, 5, 1), "劳动节", today);
                AddCand(ref best, ref bestName, new DateTime(y, 10, 1), "国庆节", today);
                try
                {
                    AddCand(ref best, ref bestName, LunarDate(y, 1, 1), "春节", today);
                    AddCand(ref best, ref bestName, LunarDate(y, 1, 15), "元宵", today);
                    AddCand(ref best, ref bestName, LunarDate(y, 5, 5), "端午", today);
                    AddCand(ref best, ref bestName, LunarDate(y, 8, 15), "中秋", today);
                    AddCand(ref best, ref bestName, LunarDate(y, 9, 9), "重阳", today);
                }
                catch { }
            }
            if (best == DateTime.MaxValue) { date = today; name = null; return false; }
            date = best; name = bestName; return true;
        }

        private static void AddCand(ref DateTime best, ref string bestName, DateTime d, string n, DateTime today)
        {
            if (d.Date < today || d >= best) return;
            best = d; bestName = n;
        }

        // ---- 应季/天文维度（F5 本土化扩展，通行口径）----

        // 最近一个节气（含 today 当天）。供悬停提示"距 立冬 还有 N 天"
        public static bool NextTerm(DateTime today, out DateTime date, out string name)
        {
            DateTime best = DateTime.MaxValue; string bestName = null;
            for (int y = today.Year; y <= today.Year + 1; y++)
                foreach (string tn in TermNames)
                {
                    DateTime t = TermDate(y, tn);
                    if (t >= today && t < best) { best = t; bestName = tn; }
                }
            if (best == DateTime.MaxValue) { date = today; name = null; return false; }
            date = best; name = bestName; return true;
        }

        // 数九：冬至起九九八十一天；上一年的九九可能延续到 1 月/2 月上旬，查跨两年
        private static readonly string[] JiuNames = { "一九", "二九", "三九", "四九", "五九", "六九", "七九", "八九", "九九" };
        public static string ShuJiu(DateTime d)
        {
            for (int y = d.Year - 1; y <= d.Year; y++)
            {
                DateTime ws;
                try { ws = TermDate(y, "冬至"); } catch { continue; }
                int off = (int)(d.Date - ws).TotalDays;
                if (off >= 0 && off < 81) return JiuNames[off / 9] + " 第" + (off % 9 + 1) + "天";
            }
            return null;
        }

        // 三伏：初伏=夏至起第3个庚日、中伏=初伏满10天起（至末伏前，可能20天）、
        // 末伏=立秋起第1个庚日、每伏10天。锚点校验：2025 初伏=07-20（国务院口径一致）
        private static bool IsGengDay(DateTime d)
        {
            int gz = Mod((int)(d.Date - new DateTime(1949, 10, 1)).Days, 60); // 1949-10-01 = 甲子日
            return gz % 10 == 6; // 庚
        }

        private static DateTime NthGengAfter(DateTime start, int n)
        {
            DateTime d = start.Date;
            for (int i = 0; i < 70; i++, d = d.AddDays(1))
                if (IsGengDay(d) && --n == 0) return d;
            return start.Date;
        }

        public static string SanFu(DateTime d)
        {
            DateTime xz;
            try { xz = TermDate(d.Year, "夏至"); } catch { return null; }
            DateTime chu = NthGengAfter(xz, 3);
            DateTime mo;
            try { mo = NthGengAfter(TermDate(d.Year, "立秋"), 1); } catch { return null; }
            DateTime zhong = chu.AddDays(10);
            if (d.Date >= chu && d < zhong) return "初伏 第" + ((int)(d - chu).Days + 1) + "天";
            if (d.Date >= zhong && d < mo) return "中伏 第" + ((int)(d - zhong).Days + 1) + "天";
            if (d.Date >= mo && d < mo.AddDays(10)) return "末伏 第" + ((int)(d - mo).Days + 1) + "天";
            return null;
        }

        // 七十二候：每节气三候、自节气日起每候约 5 天（通行物候口径，顺序与 TermNames 一致）
        private static readonly string[][] HouTable = {
            new[]{ "雁北乡", "鹊始巢", "雉始雊" },       // 小寒
            new[]{ "鸡始乳", "征鸟厉疾", "水泽腹坚" },   // 大寒
            new[]{ "东风解冻", "蛰虫始振", "鱼陟负冰" }, // 立春
            new[]{ "獭祭鱼", "候雁北", "草木萌动" },     // 雨水
            new[]{ "桃始华", "仓庚鸣", "鹰化为鸠" },     // 惊蛰
            new[]{ "玄鸟至", "雷乃发声", "始电" },       // 春分
            new[]{ "桐始华", "田鼠化为鴽", "虹始见" },   // 清明
            new[]{ "萍始生", "鸣鸠拂其羽", "戴胜降于桑" }, // 谷雨
            new[]{ "蝼蝈鸣", "蚯蚓出", "王瓜生" },       // 立夏
            new[]{ "苦菜秀", "靡草死", "麦秋至" },       // 小满
            new[]{ "螳螂生", "鵙始鸣", "反舌无声" },     // 芒种
            new[]{ "鹿角解", "蜩始鸣", "半夏生" },       // 夏至
            new[]{ "温风至", "蟋蟀居壁", "鹰始鸷" },     // 小暑
            new[]{ "腐草为萤", "土润溽暑", "大雨时行" }, // 大暑
            new[]{ "凉风至", "白露降", "寒蝉鸣" },       // 立秋
            new[]{ "鹰乃祭鸟", "天地始肃", "禾乃登" },   // 处暑
            new[]{ "鸿雁来", "玄鸟归", "群鸟养羞" },     // 白露
            new[]{ "雷始收声", "蛰虫坯户", "水始涸" },   // 秋分
            new[]{ "鸿雁来宾", "雀入大水为蛤", "菊有黄华" }, // 寒露
            new[]{ "豺乃祭兽", "草木黄落", "蛰虫咸俯" }, // 霜降
            new[]{ "水始冰", "地始冻", "雉入大水为蜃" }, // 立冬
            new[]{ "虹藏不见", "天气上腾", "闭塞成冬" }, // 小雪
            new[]{ "鹖鴠不鸣", "虎始交", "荔挺出" },     // 大雪
            new[]{ "蚯蚓结", "麋角解", "水泉动" },       // 冬至
        };

        public static string Hou(DateTime d)
        {
            for (int y = d.Year - 1; y <= d.Year; y++)
            {
                DateTime[] arr;
                try
                {
                    arr = new DateTime[24];
                    for (int i = 0; i < 24; i++) arr[i] = TermDate(y, TermNames[i]);
                }
                catch { continue; }
                for (int i = 0; i < 24; i++)
                {
                    DateTime start = arr[i];
                    DateTime end;
                    try { end = i < 23 ? arr[i + 1] : TermDate(y + 1, TermNames[0]); }
                    catch { continue; }
                    if (d >= start && d < end)
                    {
                        int seg = Math.Min(2, (int)((d.Date - start).Days / 5));
                        return HouTable[i][seg];
                    }
                }
            }
            return null;
        }

        // 月相：按农历日的近似口径（朔/上弦/望/下弦 + 盈亏），天文精确时刻有数小时级偏差
        public static string MoonPhase(DateTime d)
        {
            // 审查 R07：底层农历支持范围外的日期直接调用 LunarOf 会抛越界
            if (!InLunarRange(d)) return null;
            int ly, lm, ld; bool leap;
            LunarOf(d, out ly, out lm, out leap, out ld);
            if (ld == 1) return "新月（朔）";
            if (ld == 30) return "晦月";
            if (ld <= 6) return "娥眉月";
            if (ld <= 8) return "上弦月";
            if (ld <= 14) return "盈凸月";
            if (ld <= 16) return "满月（望）";
            if (ld <= 21) return "亏凸月";
            if (ld <= 23) return "下弦月";
            return "残月";
        }

        // ---- 二十八星宿（F6）：每日一宿循环。锚点：1986-05-29（癸酉日）= 斗木獬
        // （lunar 系列库文档示例值，与既有干支日链一致校核）。四象：0-6 东方苍龙、
        // 7-13 北方玄武、14-20 西方白虎、21-27 南方朱雀
        private static readonly string[] XiuNames = { "角", "亢", "氐", "房", "心", "尾", "箕", "斗", "牛", "女", "虚", "危", "室", "壁", "奎", "娄", "胃", "昴", "毕", "觜", "参", "井", "鬼", "柳", "星", "张", "翼", "轸" };
        private static readonly string[] XiuAnimals = { "木蛟", "金龙", "土貉", "日兔", "月狐", "火虎", "水豹", "木獬", "金牛", "土蝠", "日鼠", "月燕", "火猪", "水貐", "木狼", "金狗", "土雉", "日鸡", "月乌", "火猴", "水猿", "木犴", "金羊", "土獐", "日马", "月鹿", "火蛇", "水蚓" };
        private static readonly string[] XiuRegions = { "东方苍龙", "北方玄武", "西方白虎", "南方朱雀" };
        private static readonly DateTime XiuAnchor = new DateTime(1986, 5, 29); // 斗（下标 7）

        private static int XiuIndex(DateTime d)
        {
            return Mod((int)(d.Date - XiuAnchor).Days + 7, 28);
        }

        // 值宿名（如 毕月乌）
        public static string Xiu(DateTime d)
        {
            int i = XiuIndex(d);
            return XiuNames[i] + XiuAnimals[i];
        }

        // 所属四象（如 西方白虎）
        public static string XiuRegion(DateTime d)
        {
            return XiuRegions[XiuIndex(d) / 7];
        }

        // 每日一言（古典名句，"名句|作者"，按日期确定性轮换）
        private static readonly string[] Quotes = {
            "岁月不居，时节如流|孔融",
            "逝者如斯夫，不舍昼夜|孔子",
            "一寸光阴一寸金，寸金难买寸光阴|王贞白",
            "盛年不重来，一日难再晨|陶渊明",
            "莫等闲，白了少年头，空悲切|岳飞",
            "少壮不努力，老大徒伤悲|《长歌行》",
            "黑发不知勤学早，白首方悔读书迟|颜真卿",
            "明日复明日，明日何其多|钱福",
            "人间有味是清欢|苏轼",
            "采菊东篱下，悠然见南山|陶渊明",
            "海内存知己，天涯若比邻|王勃",
            "会当凌绝顶，一览众山小|杜甫",
            "大鹏一日同风起，扶摇直上九万里|李白",
            "长风破浪会有时，直挂云帆济沧海|李白",
            "沉舟侧畔千帆过，病树前头万木春|刘禹锡",
            "山重水复疑无路，柳暗花明又一村|陆游",
            "纸上得来终觉浅，绝知此事要躬行|陆游",
            "问渠那得清如许，为有源头活水来|朱熹",
            "不畏浮云遮望眼，自缘身在最高层|王安石",
            "欲穷千里目，更上一层楼|王之涣",
            "随风潜入夜，润物细无声|杜甫",
            "谁言寸草心，报得三春晖|孟郊",
            "独在异乡为异客，每逢佳节倍思亲|王维",
            "但愿人长久，千里共婵娟|苏轼",
            "海上生明月，天涯共此时|张九龄",
            "露从今夜白，月是故乡明|杜甫",
            "春风又绿江南岸，明月何时照我还|王安石",
            "等闲识得东风面，万紫千红总是春|朱熹",
            "最是一年春好处，绝胜烟柳满皇都|韩愈",
            "接天莲叶无穷碧，映日荷花别样红|杨万里",
            "小荷才露尖尖角，早有蜻蜓立上头|杨万里",
            "停车坐爱枫林晚，霜叶红于二月花|杜牧",
            "忽如一夜春风来，千树万树梨花开|岑参",
            "晚来天欲雪，能饮一杯无|白居易",
            "柴门闻犬吠，风雪夜归人|刘长卿",
            "千磨万击还坚劲，任尔东西南北风|郑燮",
            "粉骨碎身浑不怕，要留清白在人间|于谦",
            "天生我材必有用，千金散尽还复来|李白",
            "老骥伏枥，志在千里|曹操",
            "路漫漫其修远兮，吾将上下而求索|屈原",
            "天行健，君子以自强不息|《周易》",
            "静以修身，俭以养德|诸葛亮",
            "博观而约取，厚积而薄发|苏轼",
            "业精于勤，荒于嬉|韩愈",
            "读书破万卷，下笔如有神|杜甫",
            "知之者不如好之者，好之者不如乐之者|孔子",
            "千里之行，始于足下|老子",
            "不积跬步，无以至千里|荀子",
        };

        public static string DailyQuote(DateTime d)
        {
            if (Quotes.Length == 0) return null;
            string q = Quotes[Mod((d.DayOfYear - 1) + Mod(d.Year, Quotes.Length), Quotes.Length)];
            int bar = q.LastIndexOf('|');
            if (bar <= 0) return q;
            return "「" + q.Substring(0, bar) + "」—— " + q.Substring(bar + 1);
        }

        // 角标原因（N4）：在线数据携带的节日名 > 当天节日 > 内置法定名 > 周末/补班
        public static string BadgeReason(DateTime d, string badge, string festival)
        {
            if (badge == null) return null;
            string n;
            lock (HolidayDataGate)
                if (_onlineNames != null && _onlineNames.TryGetValue(d.Date, out n) && !string.IsNullOrEmpty(n)) return n;
            if (festival != null) return festival;
            if (badge == "休")
            {
                string s = StatutoryName(d);
                if (s != null) return s;
                if (d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday) return "周末";
            }
            return badge == "班" ? "调休补班" : null;
        }

        // 内置法定假日对应的节日名（仅对 IsStatutoryRest=true 的日子有意义）。
        // 审查 S06：范围上界附近（如 2100-05-02）不能去查"下一年春节"——那会越过
        // 底层农历支持上限抛"未找到春节 2101"。先按固定日期覆盖，再查农历节日，
        // 且下一年查询一律带范围保护
        private static string StatutoryName(DateTime d)
        {
            if (!IsStatutoryRest(d)) return null;
            if (d.Month == 1 && d.Day == 1) return "元旦";
            if (d.Month == 5 && d.Day <= 2) return "劳动节";       // 5.1~5.2 都是法定休息
            if (d.Month == 10 && d.Day <= 3) return "国庆节";      // 10.1~10.3 都是法定休息
            if (d.Date == TermDate(d.Year, "清明")) return "清明";
            int y, m, day; bool leap;
            ToLunar(d, out y, out m, out leap, out day);
            if (leap) return null;
            if (m == 1 && day >= 1 && day <= 3) return "春节";
            try
            {
                // 除夕 = 下一农历年正月初一的前一天；下一年越界时跳过（审查 S06）
                if (d.Date == CnyDate(y + 1).AddDays(-1)) return "除夕";
            }
            catch { }
            if (m == 5 && day == 5) return "端午";
            if (m == 8 && day == 15) return "中秋";
            return null;
        }

        // ISO-8601 周数（周一为一周起始、含首个周四的周为第 1 周）
        public static int IsoWeek(DateTime d)
        {
            // The Thursday determines the ISO year, including the final days of December.
            DateTime thursday = d.Date.AddDays(3 - ((int)d.DayOfWeek + 6) % 7);
            return (thursday.DayOfYear - 1) / 7 + 1;
        }

        // 解析 holiday-cn（NateScarlet/holiday-cn）年度 JSON：
        // {"days":[{"name":"元旦","date":"2027-01-01","isOffDay":true},...]}
        // 名称写入 names（N4 悬停提示用）
        public static Dictionary<DateTime, string> ParseHolidayCn(string json, Dictionary<DateTime, string> names, int? expectedYear = null)
        {
            var dict = new Dictionary<DateTime, string>();
            var root = Json.Obj(Json.Parse(json));
            var days = Json.Arr(Json.Val(root, "days"));
            if (days == null || (expectedYear.HasValue && Json.Num(root, "year", 0) != expectedYear.Value)) return dict;
            var parsedNames = new Dictionary<DateTime, string>();
            foreach (object row in days)
            {
                var item = Json.Obj(row);
                string name = Json.Str(item, "name");
                object off = Json.Val(item, "isOffDay");
                DateTime d;
                if (name == null || !(off is bool) || !DateTime.TryParseExact(Json.Str(item, "date"), "yyyy-MM-dd",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                    return new Dictionary<DateTime, string>();
                if (expectedYear.HasValue && d.Year != expectedYear.Value) continue;
                dict[d.Date] = (bool)off ? "休" : "班";
                parsedNames[d.Date] = name.Replace('\r', ' ').Replace('\n', ' ');
            }
            if (names != null)
                foreach (KeyValuePair<DateTime, string> name in parsedNames) names[name.Key] = name.Value;
            return dict;
        }

        // 面板每次打开时刷新一次配置文件
        public static void ReloadOverrides()
        {
            lock (HolidayDataGate)
            {
                _overridesLoaded = false;
                _diCache.Clear();
            }
        }

        private static int Mod(int a, int b)
        {
            int r = a % b;
            return r < 0 ? r + b : r;
        }
    }
}
