using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ChinaClock
{
    // ============================ 日程备忘 ============================

    // 单条日程。三种来源（agenda.txt 每行一条）：
    //   2026-11-05|提交周报      一次性
    //   每年 05-20|结婚纪念日     公历每年重复
    //   农历 08-15|妈妈生日       农历每年重复
    // 内容开头可带 "HH:mm "（如 "15:00 例会"）→ 当天到点弹提醒（N1）
    internal sealed class AgendaItem
    {
        public DateTime Date;                       // 一次性日程的日期；重复日程=发生日（运行时填充）
        public int LunarMonth = -1, LunarDay = -1;  // 农历每年重复（正月=1，闰月不匹配）
        public int SolarMonth = -1, SolarDay = -1;  // 公历每年重复
        public string Text;
        public string Time;                         // 行首 HH:mm 或 null
        public bool Countdown;                      // 倒数日条目（"倒数 yyyy-MM-dd|名称"）：不入日程圆点，卡片/清单显示倒计时
        public int AdvanceDays;                     // 提前 N 天提醒（"提前 N 日期|内容"；0=不提前；带此前缀的条目经文件编辑）
        public DateTime EndDate;                    // 跨天日程的结束日（"开始 结束|内容"）；=MinValue 表示单日
        public int Seq;                             // 排序辅助（同日多条保持文件顺序）
        public string SourceLine;                   // 加载时的 agenda.txt 原始行（Trim 后）= 行级编辑身份；null=内存新建

        public bool Yearly { get { return LunarMonth > 0 || SolarMonth > 0; } }

        // 跨天日程（EndDate > Date）。编辑器不预填/不覆盖跨天条目（避免"编辑区间中某天
        // → 整段被复制成单日条目"），修改请直接编辑 agenda.txt
        public bool IsMultiDay { get { return EndDate > Date; } }

        public AgendaItem Copy(DateTime occur)
        {
            AgendaItem c = new AgendaItem();
            c.Date = occur;
            c.LunarMonth = LunarMonth; c.LunarDay = LunarDay;
            c.SolarMonth = SolarMonth; c.SolarDay = SolarDay;
            c.Text = Text; c.Time = Time;
            c.Countdown = Countdown;
            c.AdvanceDays = AdvanceDays; // 审查 T06：不复制会把"提前 3 天"的发生记录变成 0，提醒文本与去重键随之错误
            c.EndDate = EndDate;
            return c;
        }
    }

    internal static class AgendaStore
    {
        private static List<AgendaItem> _items;
        private static readonly Regex TimeRx = new Regex("^(\\d{1,2}:\\d{2})\\s*", RegexOptions.Compiled);
        // 提前 N 天前缀：中文 提前 / 英文 advance（大小写不敏感；英文别名供 AI/跨平台脚本生成，见 MCP bridge）
        private static readonly Regex AdvanceRx = new Regex("^(?:提前|advance)\\s*(\\d{1,2})\\s*",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // 剥离类型前缀并吞掉紧随的空白；忽略大小写（中文不受影响）。英文别名同义：
        // 倒数=countdown 农历=lunar 每年/公历=yearly/solar
        private static bool CutPrefix(ref string s, string p)
        {
            if (!s.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return false;
            s = s.Substring(p.Length).TrimStart();
            return true;
        }

        // 数据目录：CHINA_CLOCK_DATA_DIR 环境变量 > %APPDATA%\ChinaClock。
        // 环境变量供测试/便携场景把数据整体指到独立目录（审查 T15：交互测试脚本
        // 此前直写真实 %APPDATA% 数据，现统一走该入口 + 独立目录）
        public static readonly string DataDir = ResolveDataDir();
        public static readonly string FilePath = Path.Combine(DataDir, "agenda.txt");

        private static string ResolveDataDir()
        {
            try
            {
                string env = Environment.GetEnvironmentVariable("CHINA_CLOCK_DATA_DIR");
                if (!string.IsNullOrEmpty(env))
                {
                    // 规范化成绝对路径（审查 S07）：相对路径会随工作目录变化，
                    // 导致实例身份、MCP 导出与实际数据位置对不上
                    string s = env.Trim();
                    try { s = Path.GetFullPath(s); } catch { }
                    s = s.TrimEnd('\\', '/');
                    return s.Length > 0 ? s : env;
                }
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChinaClock");
        }

        public static void EnsureFile()
        {
            try
            {
                if (File.Exists(FilePath)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, new[]
                {
                    "# 日程备忘（每行一条）：",
                    "#   2026-11-05|提交周报        一次性日程",
                    "#   每年 05-20|结婚纪念日      公历每年重复",
                    "#   农历 08-15|妈妈生日        农历每年重复",
                    "#   倒数 2027-06-07|高考       倒数日（卡片/清单显示倒计时，当天弹提醒）",
                    "#   2026-01-01 2026-01-05|出差 跨天日程（区间内每天显示，可带时间提醒）",
                    "#   提前 3 2027-06-07|高考     提前 3 天弹提醒（也可加在 倒数/每年 前面）",
                    "# 内容开头可带时间：2026-11-05|15:00 例会 → 当天 15:00 弹提醒",
                });
            }
            catch { }
        }

        // 解析单行；格式不符返回 null（纯函数，自测覆盖）
        internal static AgendaItem ParseLine(string line)
        {
            if (line == null) return null;
            string t = line.Trim();
            int i = t.IndexOf('|');
            if (i <= 0) return null;
            string left = t.Substring(0, i).Trim();
            string text = t.Substring(i + 1).Trim();
            if (text.Length == 0) return null;

            AgendaItem it = new AgendaItem();
            // 提前 N 天提醒前缀（A7）：提前 3 2027-06-07|高考 / 提前 3 倒数 2027-06-07|高考；
            // 带此前缀的条目不从编辑器覆盖（防复制），改动请直接编辑 agenda.txt
            Match adv = AdvanceRx.Match(left);
            if (adv.Success) { it.AdvanceDays = int.Parse(adv.Groups[1].Value, CultureInfo.InvariantCulture); left = left.Substring(adv.Length).Trim(); }
            if (CutPrefix(ref left, "倒数") || CutPrefix(ref left, "countdown"))
            {
                // 倒数日：倒数 2027-06-07|高考 → 目标日提醒 + 卡片/清单显示倒计时
                DateTime cd;
                if (!DateTime.TryParseExact(left, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out cd)) return null;
                it.Countdown = true;
                it.Date = cd.Date;
            }
            else if (CutPrefix(ref left, "农历") || CutPrefix(ref left, "lunar"))
            {
                int dash = left.IndexOf('-');
                int m, d;
                if (dash <= 0 || !int.TryParse(left.Substring(0, dash), out m) || !int.TryParse(left.Substring(dash + 1), out d)) return null;
                if (m < 1 || m > 12 || d < 1 || d > 30) return null;
                it.LunarMonth = m; it.LunarDay = d;
            }
            else if (CutPrefix(ref left, "每年") || CutPrefix(ref left, "公历") || CutPrefix(ref left, "yearly") || CutPrefix(ref left, "solar"))
            {
                int dash = left.IndexOf('-');
                int m, d;
                if (dash <= 0 || !int.TryParse(left.Substring(0, dash), out m) || !int.TryParse(left.Substring(dash + 1), out d)) return null;
                // 审查 T10：完整校验月日组合——02-31/04-31 这类不存在的组合直接拒绝，
                // 否则带提前量时 new DateTime 抛异常会中断整轮提醒扫描。
                // 02-29 按约定接受（闰年生效，OccursOn 天然只在闰年命中）
                if (m < 1 || m > 12 || d < 1 || d > DateTime.DaysInMonth(2000, m)) return null; // 2000 闰年：2 月上限 29
                it.SolarMonth = m; it.SolarDay = d;
            }
            else
            {
                // 一次性：单日期，或 "开始 结束"（跨天区间，如 2026-01-01 2026-01-05）
                int sp = left.IndexOf(' ');
                string s1 = sp > 0 ? left.Substring(0, sp).Trim() : left;
                DateTime d0;
                if (!DateTime.TryParseExact(s1, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d0)) return null;
                it.Date = d0.Date;
                if (sp > 0)
                {
                    DateTime d2;
                    if (!DateTime.TryParseExact(left.Substring(sp + 1).Trim(), "yyyy-MM-dd",
                            CultureInfo.InvariantCulture, DateTimeStyles.None, out d2) || d2 < d0) return null;
                    it.EndDate = d2.Date;
                }
            }

            Match tm = TimeRx.Match(text);
            if (tm.Success)
            {
                it.Time = tm.Groups[1].Value;
                text = text.Substring(tm.Length).Trim();
                if (text.Length == 0) return null;
            }
            it.Text = text;
            return it;
        }

        // 读取失败标记（审查 T02）：文件被占用/IO 错误 ≠ 没有日程。置位后所有查询
        // 返回空、所有写路径拒绝执行，避免把读失败当成"本地全删"去覆盖或同步
        private static string _loadError;

        // 无法解析的行（审查 S04）：远端手机端半输入/非法日期的内容，同步时原样保留
        // 在文件里供用户查看与手工修复，但既不参与合并、也不参与删除推导
        private static List<string> _extraLines = new List<string>();

        // 最近一次读取失败原因；null=读取正常。供管理器/同步展示可读错误
        public static string LoadError { get { return _loadError; } }

        private static void EnsureLoaded()
        {
            if (_items != null) return;
            _items = new List<AgendaItem>();
            try
            {
                EnsureFile();
                int seq = 0;
                _extraLines = new List<string>();
                foreach (string raw in File.ReadAllLines(FilePath))
                {
                    AgendaItem it = ParseLine(raw);
                    if (it != null) { it.Seq = seq++; it.SourceLine = raw.Trim(); _items.Add(it); }
                    else
                    {
                        string t = raw.Trim();
                        if (t.Length > 0 && !t.StartsWith("#")) _extraLines.Add(t); // 审查 S04：待修复行
                    }
                }
                _loadError = null;
            }
            catch (Exception ex) { _items = null; _loadError = ex.Message; } // 保持未加载态，写路径据此拒绝
        }

        public static void Reload() { _items = null; }

        // 读取失败时 _items 保持 null（审查 R02）：所有查询经此统一取条目，
        // 失败返回空集而不是抛 NullReference/ArgumentNull 异常
        private static List<AgendaItem> ItemsOrNull()
        {
            EnsureLoaded();
            return _items;
        }

        // 外部变更检测（MCP bridge / 手编辑器直改 agenda.txt）：提醒扫描（15s）前比对
        // LastWriteTime，变了才重读——文件为中心的接入协议（见 README「MCP 接入」）不需要
        // 常驻 IPC；内部写入也会触发一次无害的即时重读
        private static DateTime _lastSeenWrite = DateTime.MinValue;
        public static bool CheckExternalChange()
        {
            try
            {
                DateTime w = File.GetLastWriteTimeUtc(FilePath);
                if (w == _lastSeenWrite) return false;
                _lastSeenWrite = w;
                Reload();
                return true;
            }
            catch { return false; }
        }

        // 某条日程是否发生在 d（农历条目不匹配闰月；倒数日不是日程，走 On/Upcoming 单独路径）。
        // 底层农历支持范围外的日期（审查 R07）：农历每年条目视为不发生，不抛越界异常
        private static bool OccursOn(AgendaItem it, DateTime d)
        {
            if (it.Countdown) return false;
            if (it.Yearly)
            {
                if (it.SolarMonth > 0) return d.Month == it.SolarMonth && d.Day == it.SolarDay;
                if (!CalendarData.InLunarRange(d)) return false;
                int ly, lm, ld; bool leap;
                CalendarData.LunarOf(d, out ly, out lm, out leap, out ld);
                return !leap && lm == it.LunarMonth && ld == it.LunarDay;
            }
            DateTime end = it.EndDate > it.Date ? it.EndDate : it.Date; // 跨天区间逐日发生
            return d >= it.Date && d <= end;
        }

        public static bool Has(DateTime d)
        {
            List<AgendaItem> items = ItemsOrNull();
            if (items == null) return false; // 读取失败（审查 R02）：不抛异常，按"无法确认"返回否
            foreach (AgendaItem it in items) if (OccursOn(it, d)) return true;
            return false;
        }

        // 行正文（时间前缀与解析对称）：编辑器预填 → 保存 往返不丢 HH:mm（此前
        // 解析时剥离 Time、保存只写 Text，编辑过一次带时间日程即永久丢提醒）
        private static string LineText(AgendaItem it)
        {
            return it.Time != null ? it.Time + " " + it.Text : it.Text;
        }

        // 某天全部日程文本（含农历/公历重复/跨天条目，带时间前缀），供悬停提示
        public static List<string> For(DateTime d)
        {
            List<AgendaItem> items = ItemsOrNull();
            List<string> list = new List<string>();
            if (items == null) return list; // 读取失败（审查 R02）：空集不抛
            foreach (AgendaItem it in items)
                if (OccursOn(it, d) && !it.Countdown) list.Add(LineText(it));
            return list;
        }

        // 编辑器预填版：跨天/倒数/提前提醒/每年重复条目不进编辑器（审查 T07：重复项
        // 预填后保存会被复制成单日条目，且删除/改名都作用不到原规则）。重复项改由
        // ForRecurring 以只读提示展示，编辑入口收敛到日程管理
        public static List<string> ForEditable(DateTime d)
        {
            List<AgendaItem> items = ItemsOrNull();
            List<string> list = new List<string>();
            if (items == null) return list;
            foreach (AgendaItem it in items)
                if (OccursOn(it, d) && !it.Yearly && !it.IsMultiDay && !it.Countdown && it.AdvanceDays == 0) list.Add(LineText(it));
            return list;
        }

        // 某天的重复类条目预览（每年/农历），供编辑器只读提示（不进可编辑文本框）
        public static List<string> ForRecurring(DateTime d)
        {
            List<AgendaItem> items = ItemsOrNull();
            List<string> list = new List<string>();
            if (items == null) return list;
            foreach (AgendaItem it in items)
                if (it.Yearly && OccursOn(it, d)) list.Add((it.LunarMonth > 0 ? "农历 " : "每年 ") + (it.LunarMonth > 0
                    ? it.LunarMonth.ToString("00-", CultureInfo.InvariantCulture) + it.LunarDay.ToString("00", CultureInfo.InvariantCulture)
                    : it.SolarMonth.ToString("00-", CultureInfo.InvariantCulture) + it.SolarDay.ToString("00", CultureInfo.InvariantCulture))
                    + "|" + LineText(it));
            return list;
        }

        // 某天全部条目（含重复；倒数日在目标当天也产生一条提醒），供提醒
        public static List<AgendaItem> On(DateTime d)
        {
            List<AgendaItem> items = ItemsOrNull();
            List<AgendaItem> list = new List<AgendaItem>();
            if (items == null) return list;
            foreach (AgendaItem it in items)
                if (it.Countdown ? it.Date == d.Date : OccursOn(it, d)) list.Add(it.Copy(d));
            return list;
        }

        // 最近一个未到的倒数日（供详情卡片胶囊）：无则返回 null
        public static AgendaItem NextCountdown(DateTime from)
        {
            List<AgendaItem> items = ItemsOrNull();
            if (items == null) return null;
            AgendaItem best = null;
            foreach (AgendaItem it in items)
                if (it.Countdown && it.Date >= from.Date && (best == null || it.Date < best.Date))
                    best = it;
            return best;
        }

        // 今天应触发"提前 N 天"提醒的条目（A7）。一次性/倒数按 Date，每年公历按下一次
        // MM-DD（02-29 用 TryNextSolarOccurrence 找下一个合法年）、农历每年先换算实际
        // 发生日再减提前量（审查 T06：此前农历直接跳过）。N=0 不参与；单条换算失败只跳过
        // 该条，不影响其余提醒
        public static List<AgendaItem> AdvanceDue(DateTime today)
        {
            EnsureLoaded();
            List<AgendaItem> list = new List<AgendaItem>();
            if (_items == null) return list; // 读取失败：不扫描也不抛
            foreach (AgendaItem it in _items)
            {
                if (it.AdvanceDays <= 0) continue;
                try
                {
                    DateTime occur;
                    if (it.SolarMonth > 0)
                    {
                        if (!TryNextSolarOccurrence(today, it.SolarMonth, it.SolarDay, out occur)) continue;
                    }
                    else if (it.LunarMonth > 0)
                    {
                        if (!TryNextLunarOccurrence(today, it.LunarMonth, it.LunarDay, out occur)) continue;
                    }
                    else occur = it.Date;
                    if (today == occur.AddDays(-it.AdvanceDays)) list.Add(it.Copy(occur));
                }
                catch { } // 单条坏数据不中断整批（审查 T10）
            }
            return list;
        }

        // 下一个未到的公历每年发生日（>= today）。02-29 在非闰年顺延到下一个闰年（最多 +8 年）
        internal static bool TryNextSolarOccurrence(DateTime today, int month, int day, out DateTime occur)
        {
            for (int y = today.Year; y <= today.Year + 8; y++)
            {
                if (day > DateTime.DaysInMonth(y, month)) continue;
                DateTime d = new DateTime(y, month, day);
                if (d >= today.Date) { occur = d; return true; }
            }
            occur = DateTime.MinValue;
            return false;
        }

        // 下一个未到的农历每年发生日（>= today）。
        // 审查 R04 两处修正：
        // 1. 从"今天所属的农历年"起扫（春节前 today 的农历年仍是上一年）——
        //    2027-01-19 查 腊月十五 应得 2027-01-22（农历丙午年腊月），此前按公历
        //    2027 年当农历年起点，直接漏掉春节前的所有提前提醒；
        // 2. 缓存键包含查询日——此前按公历年缓存，跨天后命中过期值只返回 false
        //    不重算，长期运行会漏掉下一年的提醒。当年该农历日不存在（如无三十）
        //    顺延下一个农历年
        internal static bool TryNextLunarOccurrence(DateTime today, int lunarMonth, int lunarDay, out DateTime occur)
        {
            long key = ((long)(today.Date - new DateTime(2000, 1, 1)).Days) * 10000L + lunarMonth * 100 + lunarDay;
            if (_lunarOccurCache.Count > 1000) _lunarOccurCache.Clear(); // 每日每条目一键，防无限增长
            DateTime hit;
            if (_lunarOccurCache.TryGetValue(key, out hit))
            {
                if (hit == DateTime.MinValue) { occur = DateTime.MinValue; return false; }
                occur = hit;
                return hit >= today.Date;
            }
            int lyNow, lmDummy, ldDummy; bool leapDummy;
            CalendarData.LunarOf(today, out lyNow, out lmDummy, out leapDummy, out ldDummy); // 今天所属农历年
            for (int y = lyNow; y <= lyNow + 3; y++)
            {
                bool ok;
                try { hit = CalendarData.LunarDate(y, lunarMonth, lunarDay); ok = true; }
                catch { ok = false; } // 该农历年此日不存在（廿九/三十差异）
                if (ok && hit >= today.Date) { _lunarOccurCache[key] = hit; occur = hit; return true; }
            }
            _lunarOccurCache[key] = DateTime.MinValue;
            occur = DateTime.MinValue;
            return false;
        }

        private static readonly Dictionary<long, DateTime> _lunarOccurCache = new Dictionary<long, DateTime>();

        // [from, from+days) 内的发生记录，按日期+文件顺序排序（近期日程列表 N2）。
        // 倒数日也进清单，文本后缀倒计时天数（from 之后）
        public static List<AgendaItem> Upcoming(DateTime from, int days)
        {
            List<AgendaItem> items = ItemsOrNull();
            List<AgendaItem> list = new List<AgendaItem>();
            if (items == null) return list; // 读取失败（审查 R02）
            int seq = 0;
            for (DateTime d = from.Date; d < from.Date.AddDays(days); d = d.AddDays(1))
                foreach (AgendaItem it in items)
                {
                    bool hit = it.Countdown ? it.Date == d.Date : OccursOn(it, d);
                    if (!hit) continue;
                    AgendaItem c = it.Copy(d);
                    if (it.Countdown)
                    {
                        int n = (int)(d - from.Date).TotalDays;
                        c.Text += n == 0 ? "（今天）" : "（还有 " + n + " 天）";
                    }
                    c.Seq = seq++;
                    list.Add(c);
                }
            list.Sort(delegate(AgendaItem a, AgendaItem b)
            {
                int c = a.Date.CompareTo(b.Date);
                return c != 0 ? c : a.Seq.CompareTo(b.Seq);
            });
            return list;
        }

        // 覆盖 d 当天的一次性日程（空列表=清除）；农历/每年重复/倒数日/跨天/提前提醒条目不受影响。
        // 全程持锁 + 行级合并（审查 R01/S01）：
        //   baseline = 打开编辑窗口时用户"看到过"的当天行（规范行集合）。
        //   保存时只删除"基线里有、用户改完里没有"的行——用户没见过的行（外部同期新增）
        //   一律保留，不再按"整天替换"把别人刚加的日程删掉。
        //   baseline=null 时退化为旧语义（整天替换，仅供无基线调用方）。
        // 返回 false=读锁失败/读取失败/写盘失败
        public static bool Set(DateTime d, List<string> texts, HashSet<string> baseline)
        {
            bool acquired;
            using (IDisposable lk = TryAcquireFileLock(out acquired))
            {
                if (!acquired) { _loadError = "agenda.txt 被其他写入方占用，未能获取写锁"; return false; }
                List<string> raw;
                try { raw = new List<string>(File.ReadAllLines(FilePath)); }
                catch (Exception ex) { _loadError = ex.Message; return false; }
                if (!File.Exists(FilePath) && raw.Count == 0) raw = HeaderLines();

                // 用户改完的目标集合（规范行）
                List<string> target = new List<string>();
                if (texts != null)
                    foreach (string t in texts)
                    {
                        // 与解析对称：行首 HH:mm 提取为 Time（否则保存后丢时间、提醒失效）
                        AgendaItem it = new AgendaItem(); it.Date = d.Date;
                        string s = t;
                        Match tm = TimeRx.Match(s);
                        if (tm.Success) { it.Time = tm.Groups[1].Value; s = s.Substring(tm.Length).Trim(); }
                        if (s.Length == 0) continue;
                        it.Text = s;
                        target.Add(BuildLine(it));
                    }
                var targetSet = new HashSet<string>(target);

                var next = new List<string>(raw);
                for (int i = next.Count - 1; i >= 0; i--)
                {
                    string t = next[i].Trim();
                    if (t.Length == 0 || t.StartsWith("#")) continue;
                    AgendaItem it = ParseLine(t);
                    if (it == null) continue;
                    if (!it.Yearly && !it.Countdown && it.AdvanceDays == 0
                        && !(it.EndDate > it.Date) && it.Date != d.Date) continue;
                    if (!it.Yearly && !it.Countdown && it.AdvanceDays == 0
                        && !(it.EndDate > it.Date) && it.Date == d.Date)
                    {
                        string canon = CanonicalLine(t);
                        if (baseline != null)
                        {
                            // 基线模式：只删"用户见过且现在不要了"的行；外部新增保留
                            if (baseline.Contains(canon) && !targetSet.Contains(canon)) next.RemoveAt(i);
                            else if (!baseline.Contains(canon) && !targetSet.Contains(canon))
                            {
                                // 用户没见过的新增行：保留原样，不动
                            }
                        }
                        else
                        {
                            // 无基线：整天替换（旧语义）
                            if (!targetSet.Contains(canon)) next.RemoveAt(i);
                        }
                    }
                }
                // 目标集合里还没在文件中的行（用户新增/改名后的新内容）→ 追加
                var present = new HashSet<string>();
                foreach (string l in next)
                {
                    string t = l.Trim();
                    if (t.Length == 0 || t.StartsWith("#")) continue;
                    AgendaItem it = ParseLine(t);
                    if (it == null) continue;
                    if (!it.Yearly && !it.Countdown && it.AdvanceDays == 0
                        && !(it.EndDate > it.Date) && it.Date == d.Date) present.Add(CanonicalLine(t));
                }
                foreach (string c in target)
                    if (!present.Contains(c)) { next.Add(c); present.Add(c); }

                if (!WriteLinesAtomic(next)) return false;
                Reload(); // 下次访问按新文件重载
                return true;
            }
        }

        // 打开编辑器时的基线：当天可编辑的一次性条目（规范行集合）
        public static HashSet<string> EditableBaseline(DateTime d)
        {
            var set = new HashSet<string>();
            List<AgendaItem> items = ItemsOrNull();
            if (items == null) return set;
            foreach (AgendaItem it in items)
                if (OccursOn(it, d) && !it.Yearly && !it.IsMultiDay && !it.Countdown && it.AdvanceDays == 0)
                    set.Add(BuildLine(it));
            return set;
        }

        // 全量替换有效日程（飞书同步引擎用，可能在后台线程调用）：
        // 先本地构建完整列表再一次性换引用，避免与 UI 线程枚举 _items 竞态。
        // 返回 false=读取失败（拒绝全量覆盖）或写盘失败（保留原文件）
        public static bool ReplaceAll(List<string> lines)
        {
            EnsureLoaded();
            if (_items == null) return false; // 读取失败（审查 T02）：不能拿空列表当新全集落盘
            var built = new List<AgendaItem>();
            var extra = new List<string>(); // 无法解析的行（审查 S04）：保留为待修复条目，不静默丢弃
            int seq = 0;
            foreach (string t in lines)
            {
                AgendaItem it = ParseLine(t);
                if (it != null) { it.Seq = seq++; it.SourceLine = t; built.Add(it); }
                else if (t != null && t.Trim().Length > 0 && !t.Trim().StartsWith("#")) extra.Add(t.Trim());
            }
            _items = built;
            _extraLines = extra;
            return WriteFile();
        }

        internal static void VerifySyncSnapshot(string[] raw)
        {
            if (!File.ReadAllLines(FilePath).SequenceEqual(raw))
                throw new InvalidOperationException("日程文件在同步期间被修改，稍后会重新对账。");
        }

        internal static bool ApplySyncChanges(string[] raw, List<string> remove, List<string> add)
        {
            bool acquired;
            using (TryAcquireFileLock(out acquired))
            {
                if (!acquired) throw new IOException("日程文件正在使用，请稍后重试。");
                VerifySyncSnapshot(raw);
                if (remove.Count == 0 && add.Count == 0) return false;
                var drop = new HashSet<string>(remove, StringComparer.Ordinal);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var next = new List<string>();
                foreach (string line in raw)
                {
                    string canonical = CanonicalLine(line);
                    if (drop.Contains(canonical)) continue;
                    next.Add(line);
                    seen.Add(canonical);
                }
                foreach (string line in add)
                    if (seen.Add(line)) next.Add(line);
                if (next.SequenceEqual(raw)) return false;
                if (!WriteLinesAtomic(next)) throw new IOException("未能写入日程文件。");
                Reload();
                return true;
            }
        }

        // 目录规范化：绝对路径 + 去掉尾部分隔符（Windows 上 "C:\A" 与 "C:\A\" 视为同一目录）
        internal static string NormalizeDir(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return dir;
            string s = dir.Trim();
            try { s = Path.GetFullPath(s); } catch { }
            s = s.TrimEnd('\\', '/');
            return s.Length == 0 ? dir : s;
        }

        // 当前有效日程行（Trim 后、非注释、可解析、去重）——同步身份与上传来源。
        // 返回 false=读取失败（审查 T02：调用方必须终止本轮同步，不得当作"本地为空"）
        public static bool TryValidLines(out List<string> lines)
        {
            try
            {
                lines = FilterLines(File.ReadAllLines(FilePath));
                return true;
            }
            catch (Exception ex)
            {
                lines = null;
                _loadError = ex.Message;
                return false;
            }
        }

        // 纯函数（--selftest 覆盖）：原始行 → 有效日程行（保序、去重、剔注释与非法行）
        internal static List<string> FilterLines(string[] raw)
        {
            var list = new List<string>();
            var seen = new HashSet<string>();
            if (raw != null)
                foreach (string r in raw)
                {
                    string t = r.Trim();
                    if (t.Length == 0 || t.StartsWith("#")) continue;
                    if (ParseLine(t) == null) continue;
                    if (seen.Add(t)) list.Add(t);
                }
            return list;
        }

        // 行的规范化身份（审查 R03 路径A）：yearly 5-20|x 与 每年 05-20|x 是同一条日程，
        // 本地落盘会规范化而远端保留原文——同步/快照统一按规范形比较，否则远端删除
        // 会在下轮被当作"本地新增"重新上传（删除复活）。无法解析的行保持原文
        internal static string CanonicalLine(string line)
        {
            string t = (line ?? "").Trim();
            if (t.Length == 0 || t.StartsWith("#")) return t;
            AgendaItem it = ParseLine(t);
            return it != null ? BuildLine(it) : t;
        }

        // 批量规范化 + 去重（保序）
        internal static List<string> CanonicalLines(List<string> lines)
        {
            var list = new List<string>();
            var seen = new HashSet<string>();
            if (lines != null)
                foreach (string s in lines)
                    if (seen.Add(CanonicalLine(s))) list.Add(CanonicalLine(s));
            return list;
        }

        // 供日程管理弹窗：全量条目副本（文件顺序）。读取失败（审查 R02）返回空集，
        // 由管理器用 LoadError 横幅提示，不再抛 ArgumentNullException
        internal static List<AgendaItem> AllItems()
        {
            List<AgendaItem> items = ItemsOrNull();
            return items != null ? new List<AgendaItem>(items) : new List<AgendaItem>();
        }

        // 供日程管理弹窗：行级合并保存（审查 T01/T14/R01）。不重建整文件——从磁盘最新
        // 内容出发，只替换/移除/追加被明确编辑的行，外部新增与注释/坏行原样保留。
        // edits：每项 = (原始行文本 null=本次新增, 当前条目 null=删除该原始行)
        // 返回错误文本（null=成功）。
        // 冲突确认在取锁之前完成（审查 R01：持锁弹窗等用户点击，会饿死其他写入口的
        // 2s 超时）；取锁后重读最新内容再合并——等待期间文件再变也按最新状态处理
        internal static string SaveManagerEdits(List<ManagerEdit> edits)
        {
            List<string> peek;
            try { peek = new List<string>(File.ReadAllLines(FilePath)); }
            catch (Exception ex) { return "读取日程文件失败，未保存：" + ex.Message; }
            List<string> earlyConflicts;
            MergeManagerEdits(peek, edits, out earlyConflicts);
            if (earlyConflicts.Count > 0 && (_confirmManagerConflict == null || !_confirmManagerConflict(earlyConflicts)))
                return "已取消保存。";

            bool acquired;
            using (IDisposable lk = TryAcquireFileLock(out acquired))
            {
                if (!acquired) return "agenda.txt 被其他写入方占用，未能获取写锁，未保存。";
                List<string> raw;
                try { raw = new List<string>(File.ReadAllLines(FilePath)); }
                catch (Exception ex) { return "读取日程文件失败，未保存：" + ex.Message; }

                // 用户已确认过冲突（或无冲突）：二次合并遇到新冲突按追加处理，不再弹窗
                List<string> conflicts;
                List<string> next = MergeManagerEdits(raw, edits, out conflicts);
                if (!WriteLinesAtomic(next)) return "写盘失败，原文件未改动。";
                Reload(); // 下次访问按新文件重载
                return null;
            }
        }

        // 供 UI 注入的冲突确认回调（避免存储层依赖 WinForms）：返回 true=继续（冲突行按新增追加）
        internal static Func<List<string>, bool> _confirmManagerConflict;

        // 管理器保存的行级变更
        internal sealed class ManagerEdit
        {
            public string OrigLine;  // agenda.txt 原始行（Trim 后）；null=本次新增
            public AgendaItem Item;  // 编辑后的条目；null=删除 OrigLine
        }

        // 纯函数（--selftest 覆盖）：把管理器行级变更合并进最新文件内容。
        // - 只动与 OrigLine 精确匹配的行（第一个命中），注释/坏行/外部新增不受影响
        // - 原始行已不存在 → 记入 conflicts（删除=无事可做跳过；编辑/新增按追加处理）
        // - 新增条目追加到文件末尾
        internal static List<string> MergeManagerEdits(List<string> raw, List<ManagerEdit> edits, out List<string> conflicts)
        {
            conflicts = new List<string>();
            List<string> next = new List<string>(raw != null ? raw : new List<string>());
            List<string> appends = new List<string>();
            if (edits != null)
                foreach (ManagerEdit ed in edits)
                {
                    if (ed == null || (ed.OrigLine == null && ed.Item == null)) continue;
                    int idx = -1;
                    if (ed.OrigLine != null)
                        for (int i = 0; i < next.Count; i++)
                            if (next[i].Trim() == ed.OrigLine) { idx = i; break; }

                    if (idx < 0)
                    {
                        // 原始行不在最新文件里：外部已删=目标消失；外部已改=不能盲改
                        if (ed.OrigLine != null && ed.Item == null) continue;             // 删除：外部已删，无事可做
                        if (ed.OrigLine != null) conflicts.Add(ed.OrigLine);              // 编辑：原始行被外部改动
                        if (ed.Item != null) appends.Add(BuildLine(ed.Item));             // 编辑冲突确认后/新增：追加
                        continue;
                    }
                    if (ed.Item == null) next.RemoveAt(idx);                              // 删除命中行
                    else next[idx] = BuildLine(ed.Item);                                  // 原地替换
                }
            next.AddRange(appends);
            return next;
        }

        // 跨进程文件锁（审查 T01/R01）：主程序与 MCP bridge 的读-改-写序列共用同一把
        // 命名互斥体，串行化对 agenda.txt 的写事务。strict：获取失败（超时/异常）返回
        // acquired=false，调用方必须中止——绝不 fail-open 无锁写盘
        internal static IDisposable TryAcquireFileLock(out bool acquired)
        {
            bool abandoned;
            IDisposable guard = AgendaFileLock.TryAcquire(out acquired, out abandoned);
            if (abandoned)
                _loadError = "上次写入方异常退出，已接管写锁（文件可能不完整，请核对 agenda.txt）";
            return guard;
        }

        // 单条日程 → 规范行（WriteFile 与日程管理弹窗的保存预览共用）
        // 日期一律 InvariantCulture（审查 T13：默认文化如 th-TH 会把 2027 写成佛历 2570）
        internal static string BuildLine(AgendaItem it)
        {
            string datePart;
            if (it.Countdown) datePart = "倒数 " + ItDate(it.Date);
            else if (it.Yearly)
                datePart = (it.LunarMonth > 0 ? "农历 " : "每年 ")
                    + (it.LunarMonth > 0 ? it.LunarMonth.ToString("00-", CultureInfo.InvariantCulture) + it.LunarDay.ToString("00", CultureInfo.InvariantCulture)
                                         : it.SolarMonth.ToString("00-", CultureInfo.InvariantCulture) + it.SolarDay.ToString("00", CultureInfo.InvariantCulture));
            else
                datePart = it.EndDate > it.Date
                    ? ItDate(it.Date) + " " + ItDate(it.EndDate)
                    : ItDate(it.Date);
            if (it.AdvanceDays > 0) datePart = "提前 " + it.AdvanceDays + " " + datePart;
            return datePart + "|" + LineText(it);
        }

        // yyyy-MM-dd（InvariantCulture，机器可读格式统一入口）
        internal static string ItDate(DateTime d)
        {
            return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        // 文件表头注释（EnsureFile / WriteFile / Set 新建共用）
        internal static List<string> HeaderLines()
        {
            return new List<string>
            {
                "# 日程备忘（每行一条）：",
                "#   2026-11-05|提交周报        一次性日程",
                "#   每年 05-20|结婚纪念日      公历每年重复",
                "#   农历 08-15|妈妈生日        农历每年重复",
                "#   倒数 2027-06-07|高考       倒数日（卡片/清单显示倒计时，当天弹提醒）",
                "#   2026-01-01 2026-01-05|出差 跨天日程（区间内每天显示，可带时间提醒）",
                "#   提前 3 2027-06-07|高考     提前 3 天弹提醒（也可加在 倒数/每年 前面）",
                "# 内容开头可带时间：2026-11-05|15:00 例会 → 当天 15:00 弹提醒",
            };
        }

        // canonical 全量写盘：倒数 → 每年（农历在前） → 一次性（按日期）；表头注释重生成。
        // 原子替换 + .bak 可恢复备份（审查 T01/T02）：先写同目录唯一临时文件，成功后
        // File.Replace（保留 .bak）；Replace 不可用时回退 备份拷贝+覆盖。返回 false=未落盘。
        // 仅同步 ReplaceAll 走本方法（行级保存走 SaveManagerEdits/Set 的事务）
        private static bool WriteFile()
        {
            List<string> lines = HeaderLines();
            foreach (AgendaItem it in _items) if (it.Countdown) lines.Add(BuildLine(it));
            foreach (AgendaItem it in _items) if (it.Yearly) lines.Add(BuildLine(it));
            List<AgendaItem> once = new List<AgendaItem>();
            foreach (AgendaItem it in _items) if (!it.Yearly && !it.Countdown) once.Add(it);
            once.Sort(delegate(AgendaItem a, AgendaItem b) { return a.Date.CompareTo(b.Date); });
            // 跨天条目写成 "开始 结束|内容"、提前条目带 "提前 N " 前缀（BuildLine 与日程管理弹窗的保存预览共用）
            foreach (AgendaItem it in once) lines.Add(BuildLine(it));
            // 待修复行（审查 S04）：无法解析的内容原样保留在文件末尾，用户可见可改
            foreach (string x in _extraLines) lines.Add(x);

            bool acquired;
            using (IDisposable lk = TryAcquireFileLock(out acquired))
            {
                if (!acquired) return false; // 拿不到锁按失败处理，保留原文件
                return WriteLinesAtomic(lines);
            }
        }

        // 原子写任意行集合（WriteFile 与管理器合并保存共用）：临时文件 + File.Replace +
        // .bak 备份；Replace 不支持时回退备份拷贝+覆盖。失败时不触碰原文件
        internal static bool WriteLinesAtomic(List<string> lines)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                string tmp = FilePath + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllLines(tmp, lines.ToArray(), new UTF8Encoding(false));
                string bak = FilePath + ".bak";
                try
                {
                    if (File.Exists(FilePath)) File.Replace(tmp, FilePath, bak);
                    else File.Move(tmp, FilePath);
                }
                catch (PlatformNotSupportedException) { FallBackCopy(tmp, bak); }
                catch (IOException) { FallBackCopy(tmp, bak); }
                try { _lastSeenWrite = File.GetLastWriteTimeUtc(FilePath); } catch { } // 自写后不必触发外部变更重读
                return true;
            }
            catch { return false; }
        }

        // File.Replace 不可用（POSIX/特殊文件系统）时的回退：旧内容先拷贝为 .bak 再覆盖
        private static void FallBackCopy(string tmp, string bak)
        {
            try { if (File.Exists(FilePath)) File.Copy(FilePath, bak, true); } catch { }
            File.Copy(tmp, FilePath, true);
            try { File.Delete(tmp); } catch { }
        }
    }
}
