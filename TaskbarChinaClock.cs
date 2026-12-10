// 刻豆 · Tickumo — 任务栏时钟 + 中国农历与日程面板（TaskbarChinaClock）
// 原理：Windows 11 不允许修改任务栏时钟的渲染内容，所以用一个外观一致、
//       置顶且不抢焦点的小窗口精确覆盖在系统时钟上方，背景色取自任务栏
//       本身，视觉上就像系统时钟被换成了中国时间（默认北京时间 UTC+8，
//       主时区可在设置中指定（Z1 起可勾选「跟随系统」），时钟/日历/提醒全部跟随，
//       见 MainClock F3/Z1/Z2）。
//       不修改系统时区、不改任何系统设置；本程序退出即恢复原样。
// 交互：左键单击时钟 = 打开/关闭日历面板（月历：农历、节气、节日、
//       干支纪年月日、法定假日"休"角标）；右键 = 菜单。
// 自测：命令行 --selftest 可校验农历/干支/节气算法，结果写入 selftest-result.txt。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle(ChinaClock.Brand.FullName)]
[assembly: System.Reflection.AssemblyProduct(ChinaClock.Brand.FullName)]
[assembly: System.Reflection.AssemblyDescription(ChinaClock.Brand.Description)]

namespace ChinaClock
{
    // 用户可见品牌集中维护；ChinaClock 的数据目录、协议及启动标识保持升级兼容。
    internal static class Brand
    {
        public const string DisplayName = "刻豆";
        public const string EnglishName = "Tickumo";
        public const string FullName = DisplayName + " · " + EnglishName;
        public const string Description = "时钟 · 农历 · 日程";
    }

    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main(string[] args)
        {
            string[] a = args ?? new string[0];
            if (Array.IndexOf(a, "--selftest") >= 0)
            {
                SelfTest.Run();
                return;
            }
            if (Array.IndexOf(a, "--fetch-holidays") >= 0)
            {
                // 测试入口：同步拉取 holiday-cn 并把结果写入 fetch-result.txt（winexe 无控制台）
                Settings.Load();
                bool ok = HolidayFeed.FetchOnce();
                string report = "ok=" + ok + " count=" + (HolidayFeed.Data != null ? HolidayFeed.Data.Count : 0);
                if (HolidayFeed.Data != null)
                {
                    List<DateTime> ks = new List<DateTime>(HolidayFeed.Data.Keys);
                    ks.Sort();
                    foreach (DateTime k in ks)
                        report += "\r\n" + k.ToString("yyyy-MM-dd") + " " + HolidayFeed.Data[k];
                }
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fetch-result.txt"), report);
                return;
            }
            if (Array.IndexOf(a, "--feishu-nettest") >= 0)
            {
                // 网络冒烟：真实飞书端点 + 假凭据 → 应返回业务错误码 JSON
                // （验证 TLS/POST/JSON 解析通路；只写内存字段，不落盘设置）
                Settings.FeishuAppId = "cli_a000000000000000";
                Settings.FeishuSecretEnc = DpCred.Protect("dummy-secret");
                string tk = FeishuApi.GetToken(true);
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "feishu-nettest.txt"),
                    "token=" + (tk ?? "(null)") + "\r\nerr=" + FeishuApi.LastError);
                return;
            }
            bool openPanel = Array.IndexOf(a, "--show-panel") >= 0;
            int openSettings = Array.IndexOf(a, "--settings") >= 0 ? 0 : -1; // Z5：--settings 或 --settings:N 直开设置窗（-1=不开；N=页号 0..4）
            foreach (string x in a)
                if (x.StartsWith("--settings:", StringComparison.OrdinalIgnoreCase))
                {
                    int pg;
                    if (int.TryParse(x.Substring("--settings:".Length).Trim(), out pg)
                        && pg >= 0 && pg <= 4) openSettings = pg; // 设置窗共 5 页（0 外观 .. 4 数据与备份）
                }
            bool agendaDemo = Array.IndexOf(a, "--agenda-demo") >= 0;
            bool listDemo = Array.IndexOf(a, "--list-demo") >= 0;
            bool pickerDemo = Array.IndexOf(a, "--picker-demo") >= 0;
            bool dayDemo = Array.IndexOf(a, "--day-detail") >= 0;
            bool feishuDemo = false;                 // U6：飞书弹窗视觉验证入口（feishu-shots.ps1 用）
            bool feishuDemoMore = false;             // V2：--feishu-demo:more 附加展开「更多」折叠区
            foreach (string x in a)
                if (x.StartsWith("--feishu-demo", StringComparison.OrdinalIgnoreCase))
                {
                    feishuDemo = true;
                    if (x.EndsWith(":more", StringComparison.OrdinalIgnoreCase)) feishuDemoMore = true;
                }
            // 调试入口：--pretend-dock:left|top|right 强制按指定停靠边定位（无需真的挪任务栏）
            foreach (string x in a)
                if (x.StartsWith("--pretend-dock:", StringComparison.OrdinalIgnoreCase))
                {
                    string v = x.Substring("--pretend-dock:".Length).Trim();
                    if (v.Equals("left", StringComparison.OrdinalIgnoreCase)) TaskbarLayout.PretendDock = DockEdge.Left;
                    else if (v.Equals("right", StringComparison.OrdinalIgnoreCase)) TaskbarLayout.PretendDock = DockEdge.Right;
                    else if (v.Equals("top", StringComparison.OrdinalIgnoreCase)) TaskbarLayout.PretendDock = DockEdge.Top;
                    else TaskbarLayout.PretendDock = DockEdge.Bottom;
                }

            bool createdNew;
            // 单实例互斥体（审查 R11）：默认名保持不变；CHINA_CLOCK_DATA_DIR 隔离的
            // 测试/便携实例用独立名字——否则正式时钟运行时测试实例直接退出，
            // 交互脚本拿不到窗口、截图全废
            using (new System.Threading.Mutex(true, InstanceMutexName(), out createdNew))
            {
                if (!createdNew) return; // 已有实例
                try { SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new ClockForm(openPanel, openSettings, agendaDemo, listDemo, pickerDemo, dayDemo, feishuDemo, feishuDemoMore)); // Z5：openSettings 现为页号（-1=不开）
            }
        }

        // 实例互斥体名：默认数据目录 → 固定名（与历史一致）；其他目录 → 按"规范化后的
        // 绝对实际目录"派生（审查 S07：此前用环境变量原文做 MD5，"C:\A" 与 "C:\A\" 会
        // 派生出两个名字，同一份数据能跑出多个时钟与提醒逻辑）
        private static string InstanceMutexName()
        {
            string dir = NormalizeDir(AgendaStore.DataDir);
            string def = NormalizeDir(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChinaClock"));
            if (string.Equals(dir, def, StringComparison.OrdinalIgnoreCase)) return "ChinaClock_SingleInstance";
            using (var md5 = System.Security.Cryptography.MD5.Create())
            {
                byte[] h = md5.ComputeHash(new UTF8Encoding(false).GetBytes(dir.ToLowerInvariant()));
                var sb = new StringBuilder(32);
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return "ChinaClock_SingleInstance_" + sb.ToString();
            }
        }

        // 目录规范化：绝对路径 + 去掉尾部分隔符（Windows 上 "C:\A" 与 "C:\A\" 视为同一目录）
        internal static string NormalizeDir(string dir)
        {
            return AgendaStore.NormalizeDir(dir);
        }
    }

    // ============================ 自测 ============================

    // 校验农历/干支/节气算法。锚点数据来源：
    //  - 2026-11-02 = 农历九月廿四、丙午马年、戊戌月、庚辰日（用户日历软件截图）
    //  - 2026 年节气：立冬 11-07、清明 04-05、立春 02-04
    //  - 2026 春节 02-17、2027 春节 02-06、2026 端午 06-19、2026 中秋 09-25
    //  - 1949-10-01 = 甲子日（史实）
    internal static class SelfTest
    {
        public static void Run()
        {
            List<string> lines = new List<string>();
            int fails = 0;

            DateTime d = new DateTime(2026, 11, 2);
            CalendarData.DayInfo di = CalendarData.Get(d);

            Check(lines, ref fails, "干支日 1949-10-01 = 甲子",
                CalendarData.Get(new DateTime(1949, 10, 1)).GanZhiDay == "甲子",
                CalendarData.Get(new DateTime(1949, 10, 1)).GanZhiDay);
            Check(lines, ref fails, "干支日 2026-11-02 = 庚辰", di.GanZhiDay == "庚辰", di.GanZhiDay);
            Check(lines, ref fails, "干支月 2026-11-02 = 戊戌", di.GanZhiMonth == "戊戌", di.GanZhiMonth);
            Check(lines, ref fails, "干支年 2026-11-02 = 丙午(马)", di.GanZhiYear == "丙午" && di.Animal == "马",
                di.GanZhiYear + di.Animal);
            Check(lines, ref fails, "农历 2026-11-02 = 九月廿四", di.LunarFullText == "九月廿四", di.LunarFullText);
            Check(lines, ref fails, "农历短格式 2026-11-02 = 廿四", di.LunarText == "廿四", di.LunarText);
            Check(lines, ref fails, "农历 2026-11-09 = 十月(初一显示月名)", CalendarData.Get(new DateTime(2026, 11, 9)).LunarText == "十月",
                CalendarData.Get(new DateTime(2026, 11, 9)).LunarText);

            Check(lines, ref fails, "节气 立冬 2026 = 11-07",
                CalendarData.TermDate(2026, "立冬") == new DateTime(2026, 11, 7),
                CalendarData.TermDate(2026, "立冬").ToString("yyyy-MM-dd"));
            Check(lines, ref fails, "节气 清明 2026 = 04-05",
                CalendarData.TermDate(2026, "清明") == new DateTime(2026, 4, 5),
                CalendarData.TermDate(2026, "清明").ToString("yyyy-MM-dd"));
            Check(lines, ref fails, "节气 立春 2026 = 02-04",
                CalendarData.TermDate(2026, "立春") == new DateTime(2026, 2, 4),
                CalendarData.TermDate(2026, "立春").ToString("yyyy-MM-dd"));
            Check(lines, ref fails, "节气 冬至 2026 = 12-22",
                CalendarData.TermDate(2026, "冬至") == new DateTime(2026, 12, 22),
                CalendarData.TermDate(2026, "冬至").ToString("yyyy-MM-dd"));

            Check(lines, ref fails, "春节 2026 = 02-17",
                CalendarData.LunarDate(2026, 1, 1) == new DateTime(2026, 2, 17),
                CalendarData.LunarDate(2026, 1, 1).ToString("yyyy-MM-dd"));
            Check(lines, ref fails, "春节 2027 = 02-06",
                CalendarData.LunarDate(2027, 1, 1) == new DateTime(2027, 2, 6),
                CalendarData.LunarDate(2027, 1, 1).ToString("yyyy-MM-dd"));
            Check(lines, ref fails, "除夕(丙午年前夜) = 2026-02-16",
                CalendarData.CnyDate(2026).AddDays(-1) == new DateTime(2026, 2, 16),
                CalendarData.CnyDate(2026).AddDays(-1).ToString("yyyy-MM-dd"));
            Check(lines, ref fails, "端午 2026 = 06-19",
                CalendarData.LunarDate(2026, 5, 5) == new DateTime(2026, 6, 19),
                CalendarData.LunarDate(2026, 5, 5).ToString("yyyy-MM-dd"));
            Check(lines, ref fails, "中秋 2026 = 09-25",
                CalendarData.LunarDate(2026, 8, 15) == new DateTime(2026, 9, 25),
                CalendarData.LunarDate(2026, 8, 15).ToString("yyyy-MM-dd"));

            Check(lines, ref fails, "法定休 2026-10-01", CalendarData.IsStatutoryRest(new DateTime(2026, 10, 1)), "");
            Check(lines, ref fails, "法定休 2026-02-17(春节)", CalendarData.IsStatutoryRest(new DateTime(2026, 2, 17)), "");
            Check(lines, ref fails, "法定休 2026-02-16(除夕)", CalendarData.IsStatutoryRest(new DateTime(2026, 2, 16)), "");
            Check(lines, ref fails, "法定休 2026-04-05(清明)", CalendarData.IsStatutoryRest(new DateTime(2026, 4, 5)), "");
            // 审查 T11：基础法定节日按 2025 年施行办法恒定，不设上限年、不漏假期次日/次日段
            Check(lines, ref fails, "法定休 2025-05-02(劳动节第2天,离线)", CalendarData.IsStatutoryRest(new DateTime(2025, 5, 2)), "");
            Check(lines, ref fails, "法定休 2026-10-02(国庆第2天,离线)", CalendarData.IsStatutoryRest(new DateTime(2026, 10, 2)), "");
            Check(lines, ref fails, "法定休 2026-10-03(国庆第3天,离线)", CalendarData.IsStatutoryRest(new DateTime(2026, 10, 3)), "");
            Check(lines, ref fails, "法定休 2027-01-01(元旦,离线不再受上限年限制)", CalendarData.IsStatutoryRest(new DateTime(2027, 1, 1)), "");
            Check(lines, ref fails, "法定休 2027-02-05(除夕,离线)", CalendarData.IsStatutoryRest(new DateTime(2027, 2, 5)), "");
            Check(lines, ref fails, "法定休 2027-02-08(初三,离线)", CalendarData.IsStatutoryRest(new DateTime(2027, 2, 8)), "");
            Check(lines, ref fails, "非法定 2026-10-08 无休标记", !CalendarData.IsStatutoryRest(new DateTime(2026, 10, 8)), "");
            Check(lines, ref fails, "非法定 2024-10-02(办法施行前不标注)", !CalendarData.IsStatutoryRest(new DateTime(2024, 10, 2)), "");
            Check(lines, ref fails, "角标 2026-10-01 = 休", CalendarData.Get(new DateTime(2026, 10, 1)).Badge == "休",
                CalendarData.Get(new DateTime(2026, 10, 1)).Badge ?? "(null)");
            Check(lines, ref fails, "普通工作日无角标 2026-11-03", CalendarData.Get(new DateTime(2026, 11, 3)).Badge == null,
                CalendarData.Get(new DateTime(2026, 11, 3)).Badge ?? "(null)");
            Check(lines, ref fails, "周末默认休 2026-11-07(周六)", CalendarData.Get(new DateTime(2026, 11, 7)).Badge == "休",
                CalendarData.Get(new DateTime(2026, 11, 7)).Badge ?? "(null)");
            Check(lines, ref fails, "离线法定角标 2027-02-05(除夕,周五)", CalendarData.Get(new DateTime(2027, 2, 5)).Badge == "休",
                CalendarData.Get(new DateTime(2027, 2, 5)).Badge ?? "(null)");
            Check(lines, ref fails, "离线法定角标 2027-02-08(初三,周一)", CalendarData.Get(new DateTime(2027, 2, 8)).Badge == "休",
                CalendarData.Get(new DateTime(2027, 2, 8)).Badge ?? "(null)");
            Check(lines, ref fails, "周末仍休 2027-02-06(春节,周六)", CalendarData.Get(new DateTime(2027, 2, 6)).Badge == "休",
                CalendarData.Get(new DateTime(2027, 2, 6)).Badge ?? "(null)");

            // holiday-cn 解析（含节日名）+ ISO 周数 + 日程行解析
            string sampleJson = "{\"year\":2027,\"days\":[{\"name\":\"元旦\",\"date\":\"2027-01-01\",\"isOffDay\":true},"
                + "{\"name\":\"春节\",\"date\":\"2027-02-08\",\"isOffDay\":true},{\"name\":\"调休上班\",\"date\":\"2027-02-06\",\"isOffDay\":false}]}";
            Dictionary<DateTime, string> names = new Dictionary<DateTime, string>();
            Dictionary<DateTime, string> parsed = CalendarData.ParseHolidayCn(sampleJson, names);
            Check(lines, ref fails, "holiday-cn 解析条数 = 3", parsed.Count == 3, parsed.Count.ToString());
            Check(lines, ref fails, "holiday-cn 2027-01-01 = 休", parsed.ContainsKey(new DateTime(2027, 1, 1)) && parsed[new DateTime(2027, 1, 1)] == "休", "");
            Check(lines, ref fails, "holiday-cn 2027-02-06 = 班", parsed.ContainsKey(new DateTime(2027, 2, 6)) && parsed[new DateTime(2027, 2, 6)] == "班", "");
            Check(lines, ref fails, "holiday-cn 名称解析 春节", names.ContainsKey(new DateTime(2027, 2, 8)) && names[new DateTime(2027, 2, 8)] == "春节", "");
            Check(lines, ref fails, "ISO 周数 2026-01-01 = 1", CalendarData.IsoWeek(new DateTime(2026, 1, 1)) == 1,
                CalendarData.IsoWeek(new DateTime(2026, 1, 1)).ToString());
            Check(lines, ref fails, "ISO 周数 2027-01-01 = 53", CalendarData.IsoWeek(new DateTime(2027, 1, 1)) == 53,
                CalendarData.IsoWeek(new DateTime(2027, 1, 1)).ToString());

            AgendaItem it1 = AgendaStore.ParseLine("农历 08-15|妈妈生日");
            Check(lines, ref fails, "日程解析 农历每年", it1 != null && it1.LunarMonth == 8 && it1.LunarDay == 15 && it1.Yearly,
                it1 == null ? "(null)" : it1.LunarMonth + "/" + it1.LunarDay);
            AgendaItem it2 = AgendaStore.ParseLine("每年 05-20|15:00 结婚纪念日");
            Check(lines, ref fails, "日程解析 公历每年+时间", it2 != null && it2.SolarMonth == 5 && it2.SolarDay == 20 && it2.Time == "15:00",
                it2 == null ? "(null)" : it2.SolarMonth + "/" + it2.SolarDay + " " + (it2.Time ?? ""));
            AgendaItem it3 = AgendaStore.ParseLine("2026-11-04|提交周报");
            Check(lines, ref fails, "日程解析 一次性", it3 != null && it3.Date == new DateTime(2026, 11, 4) && !it3.Yearly && it3.Time == null,
                it3 == null ? "(null)" : it3.Date.ToString("yyyy-MM-dd"));
            Check(lines, ref fails, "日程解析 非法行返回 null", AgendaStore.ParseLine("随便一行") == null, "");
            AgendaItem it4 = AgendaStore.ParseLine("2026-01-01 2026-01-05|出差");
            Check(lines, ref fails, "日程解析 跨天区间", it4 != null && it4.IsMultiDay && it4.Date == new DateTime(2026, 1, 1)
                && it4.EndDate == new DateTime(2026, 1, 5) && it4.Text == "出差",
                it4 == null ? "(null)" : it4.Date.ToString("yyyy-MM-dd") + ".." + it4.EndDate.ToString("yyyy-MM-dd"));
            Check(lines, ref fails, "日程解析 跨天非法(倒序)=null", AgendaStore.ParseLine("2026-01-05 2026-01-01|出差") == null, "");
            Check(lines, ref fails, "角标原因 国庆节(在线名)", CalendarData.BadgeReason(new DateTime(2026, 10, 1), "休", null) != null,
                CalendarData.BadgeReason(new DateTime(2026, 10, 1), "休", null) ?? "(null)");

            // ---- F1：黄历（Almanac 纯函数）----
            Check(lines, ref fails, "六十甲子序 甲子=0", Almanac.GanZhiIndex("甲子") == 0,
                Almanac.GanZhiIndex("甲子").ToString());
            Check(lines, ref fails, "六十甲子序 甲申=20", Almanac.GanZhiIndex("甲申") == 20,
                Almanac.GanZhiIndex("甲申").ToString());
            Check(lines, ref fails, "六十甲子序 庚辰=16", Almanac.GanZhiIndex("庚辰") == 16,
                Almanac.GanZhiIndex("庚辰").ToString());
            Check(lines, ref fails, "纳音 甲子=海中金", Almanac.Nayin("甲子") == "海中金", Almanac.Nayin("甲子"));
            Check(lines, ref fails, "纳音 甲申=泉中水", Almanac.Nayin("甲申") == "泉中水", Almanac.Nayin("甲申"));
            Check(lines, ref fails, "纳音 庚辰=白蜡金", Almanac.Nayin("庚辰") == "白蜡金", Almanac.Nayin("庚辰"));
            Check(lines, ref fails, "纳音 壬戌=大海水", Almanac.Nayin("壬戌") == "大海水", Almanac.Nayin("壬戌"));
            Check(lines, ref fails, "冲煞 甲申=冲虎（甲寅）·煞南", Almanac.ChongSha("甲申") == "冲虎（甲寅）· 煞南",
                Almanac.ChongSha("甲申") ?? "(null)");
            Check(lines, ref fails, "建星 甲子日/酉月=平", Almanac.Officer("甲子", "癸酉") == "平",
                Almanac.Officer("甲子", "癸酉") ?? "(null)");
            bool yl1949;
            string zs1949 = Almanac.ZhiShen("甲子", "癸酉", out yl1949);
            Check(lines, ref fails, "值神 甲子日/酉月=司命(黄道)", zs1949 == "司命" && yl1949, zs1949 + (yl1949 ? "/黄道" : "/黑道"));
            bool structOk = true; string structBad = "";
            string[] offNames = { "建", "除", "满", "平", "定", "执", "破", "危", "成", "收", "开", "闭" };
            string[] zsNames = { "青龙", "明堂", "天刑", "朱雀", "金匮", "天德", "白虎", "玉堂", "天牢", "玄武", "司命", "勾陈" };
            for (DateTime t = new DateTime(2026, 1, 1); t.Year == 2026 && structOk; t = t.AddDays(1))
            {
                CalendarData.DayInfo di2 = CalendarData.Get(t);
                string off2 = Almanac.Officer(di2.GanZhiDay, di2.GanZhiMonth);
                bool y2; string zs2 = Almanac.ZhiShen(di2.GanZhiDay, di2.GanZhiMonth, out y2);
                if (Array.IndexOf(offNames, off2) < 0 || Almanac.Yi(off2) == null || Almanac.Ji(off2) == null ||
                    Array.IndexOf(zsNames, zs2) < 0 || Almanac.Nayin(di2.GanZhiDay) == null)
                {
                    structOk = false; structBad = t.ToString("yyyy-MM-dd") + " " + di2.GanZhiDay + "/" + di2.GanZhiMonth;
                }
            }
            Check(lines, ref fails, "2026 全年黄历字段有效性", structOk, structBad);

            // ---- F5：黄历扩充维度（时柱/吉神/百忌）----
            Check(lines, ref fails, "时柱 庚辰日15点=甲申", Almanac.HourPillar("庚辰", 15) == "甲申",
                Almanac.HourPillar("庚辰", 15) ?? "(null)");
            Check(lines, ref fails, "时柱 甲子日23点=甲子", Almanac.HourPillar("甲子", 23) == "甲子",
                Almanac.HourPillar("甲子", 23) ?? "(null)");
            Check(lines, ref fails, "时柱 乙丑日0点=丙子", Almanac.HourPillar("乙丑", 0) == "丙子",
                Almanac.HourPillar("乙丑", 0) ?? "(null)");
            Check(lines, ref fails, "时辰名 15点=申", Almanac.HourName(15) == "申",
                Almanac.HourName(15) ?? "(null)");
            Check(lines, ref fails, "喜神 甲子日=东北", Almanac.XiShen("甲子") == "东北",
                Almanac.XiShen("甲子") ?? "(null)");
            Check(lines, ref fails, "喜神 乙丑日=西北", Almanac.XiShen("乙丑") == "西北",
                Almanac.XiShen("乙丑") ?? "(null)");
            Check(lines, ref fails, "喜神 丁卯日=正南", Almanac.XiShen("丁卯") == "正南",
                Almanac.XiShen("丁卯") ?? "(null)");
            Check(lines, ref fails, "财神 甲子日=东北", Almanac.CaiShen("甲子") == "东北",
                Almanac.CaiShen("甲子") ?? "(null)");
            Check(lines, ref fails, "财神 丙寅日=西南", Almanac.CaiShen("丙寅") == "西南",
                Almanac.CaiShen("丙寅") ?? "(null)");
            Check(lines, ref fails, "财神 壬申日=正南", Almanac.CaiShen("壬申") == "正南",
                Almanac.CaiShen("壬申") ?? "(null)");
            Check(lines, ref fails, "百忌 甲子日", Almanac.PengZu("甲子") == "甲不开仓 · 子不问卜",
                Almanac.PengZu("甲子") ?? "(null)");

            // ---- F5：月相 / 数九 / 三伏 / 物候 / 下一节气 ----
            Check(lines, ref fails, "月相 2026-09-25(中秋)=满月", CalendarData.MoonPhase(new DateTime(2026, 9, 25)) == "满月（望）",
                CalendarData.MoonPhase(new DateTime(2026, 9, 25)));
            Check(lines, ref fails, "月相 2026-11-02(廿四)=残月", CalendarData.MoonPhase(new DateTime(2026, 11, 2)) == "残月",
                CalendarData.MoonPhase(new DateTime(2026, 11, 2)));
            Check(lines, ref fails, "月相 2026-11-09(初一)=新月", CalendarData.MoonPhase(new DateTime(2026, 11, 9)) == "新月（朔）",
                CalendarData.MoonPhase(new DateTime(2026, 11, 9)));
            Check(lines, ref fails, "数九 2026冬至=一九第1天", CalendarData.ShuJiu(new DateTime(2026, 12, 22)) == "一九 第1天",
                CalendarData.ShuJiu(new DateTime(2026, 12, 22)) ?? "(null)");
            Check(lines, ref fails, "数九 2027-01-13=三九第5天", CalendarData.ShuJiu(new DateTime(2027, 1, 13)) == "三九 第5天",
                CalendarData.ShuJiu(new DateTime(2027, 1, 13)) ?? "(null)");
            Check(lines, ref fails, "数九 夏季=null", CalendarData.ShuJiu(new DateTime(2026, 6, 1)) == null, "");
            // 三伏锚点：2025 初伏 07-20（国务院口径实测一致）、2026 初/中/末伏由同一算法推得
            Check(lines, ref fails, "三伏 2025-07-20=初伏第1天", CalendarData.SanFu(new DateTime(2025, 7, 20)) == "初伏 第1天",
                CalendarData.SanFu(new DateTime(2025, 7, 20)) ?? "(null)");
            Check(lines, ref fails, "三伏 2026-07-16=初伏第2天", CalendarData.SanFu(new DateTime(2026, 7, 16)) == "初伏 第2天",
                CalendarData.SanFu(new DateTime(2026, 7, 16)) ?? "(null)");
            Check(lines, ref fails, "三伏 2026-06-01=null", CalendarData.SanFu(new DateTime(2026, 6, 1)) == null, "");
            Check(lines, ref fails, "物候 立冬2026 初候=水始冰", CalendarData.Hou(new DateTime(2026, 11, 7)) == "水始冰",
                CalendarData.Hou(new DateTime(2026, 11, 7)) ?? "(null)");
            Check(lines, ref fails, "物候 立冬2026 二候=地始冻", CalendarData.Hou(new DateTime(2026, 11, 12)) == "地始冻",
                CalendarData.Hou(new DateTime(2026, 11, 12)) ?? "(null)");
            Check(lines, ref fails, "物候 冬至2026 初候=蚯蚓结", CalendarData.Hou(new DateTime(2026, 12, 22)) == "蚯蚓结",
                CalendarData.Hou(new DateTime(2026, 12, 22)) ?? "(null)");
            DateTime ntD; string ntN;
            bool ntOk = CalendarData.NextTerm(new DateTime(2026, 11, 2), out ntD, out ntN);
            Check(lines, ref fails, "下一节气 2026-11-02 → 立冬", ntOk && ntN == "立冬" && ntD == new DateTime(2026, 11, 7),
                ntN + " " + ntD.ToString("yyyy-MM-dd"));

            // ---- F5：倒数日 / 每日一言 / 新增节日 ----
            AgendaItem cd1 = AgendaStore.ParseLine("倒数 2027-06-07|高考");
            Check(lines, ref fails, "倒数解析 倒数 2027-06-07|高考",
                cd1 != null && cd1.Countdown && cd1.Date == new DateTime(2027, 6, 7) && cd1.Text == "高考",
                cd1 == null ? "(null)" : cd1.Text);
            Check(lines, ref fails, "倒数解析 非法日期=null", AgendaStore.ParseLine("倒数 2027-13-99|高考") == null, "");
            string q5 = CalendarData.DailyQuote(new DateTime(2026, 11, 2));
            Check(lines, ref fails, "每日一言 非空且含出处", q5 != null && q5.Contains("「") && q5.Contains("——"), q5 ?? "(null)");
            Check(lines, ref fails, "节日 母亲节 2026-05-10", CalendarData.Get(new DateTime(2026, 5, 10)).Festival == "母亲节",
                CalendarData.Get(new DateTime(2026, 5, 10)).Festival ?? "(null)");
            Check(lines, ref fails, "节日 父亲节 2026-06-21", CalendarData.Get(new DateTime(2026, 6, 21)).Festival == "父亲节",
                CalendarData.Get(new DateTime(2026, 6, 21)).Festival ?? "(null)");
            Check(lines, ref fails, "节日 寒食=清明前一天", CalendarData.Get(CalendarData.TermDate(2026, "清明").AddDays(-1)).Festival == "寒食",
                CalendarData.Get(CalendarData.TermDate(2026, "清明").AddDays(-1)).Festival ?? "(null)");
            Check(lines, ref fails, "节日 小年(腊月廿三)", CalendarData.Get(CalendarData.LunarDate(2026, 12, 23)).Festival == "小年",
                CalendarData.Get(CalendarData.LunarDate(2026, 12, 23)).Festival ?? "(null)");
            Check(lines, ref fails, "节日 上巳(三月初三)", CalendarData.Get(CalendarData.LunarDate(2026, 3, 3)).Festival == "上巳",
                CalendarData.Get(CalendarData.LunarDate(2026, 3, 3)).Festival ?? "(null)");
            // ---- F6：二十八星宿 / 提前 N 天提醒 / 配置备份解析 ----
            Check(lines, ref fails, "星宿 1986-05-29=斗木獬(锚点)", CalendarData.Xiu(new DateTime(1986, 5, 29)) == "斗木獬",
                CalendarData.Xiu(new DateTime(1986, 5, 29)));
            Check(lines, ref fails, "星宿 1986-05-29 属北方玄武(锚点)", CalendarData.XiuRegion(new DateTime(1986, 5, 29)) == "北方玄武",
                CalendarData.XiuRegion(new DateTime(1986, 5, 29)));
            Check(lines, ref fails, "星宿 1986-05-30=牛金牛(次日顺推)", CalendarData.Xiu(new DateTime(1986, 5, 30)) == "牛金牛",
                CalendarData.Xiu(new DateTime(1986, 5, 30)));
            Check(lines, ref fails, "星宿 1986-05-28=箕水豹(前日回推)", CalendarData.Xiu(new DateTime(1986, 5, 28)) == "箕水豹",
                CalendarData.Xiu(new DateTime(1986, 5, 28)));
            AgendaItem it5 = AgendaStore.ParseLine("提前 3 2027-06-07|高考");
            Check(lines, ref fails, "日程解析 提前3天", it5 != null && it5.AdvanceDays == 3 && it5.Date == new DateTime(2027, 6, 7) && it5.Text == "高考",
                it5 == null ? "(null)" : "提前" + it5.AdvanceDays);
            AgendaItem it6 = AgendaStore.ParseLine("提前 2 倒数 2028-06-07|高考");
            Check(lines, ref fails, "日程解析 提前+倒数组合", it6 != null && it6.AdvanceDays == 2 && it6.Countdown && it6.Text == "高考",
                it6 == null ? "(null)" : (it6.Countdown ? "倒数" : "") + "提前" + it6.AdvanceDays);
            AgendaItem it7 = AgendaStore.ParseLine("提前 1 每年 05-20|纪念日");
            Check(lines, ref fails, "日程解析 提前+每年组合", it7 != null && it7.AdvanceDays == 1 && it7.Yearly,
                it7 == null ? "(null)" : (it7.Yearly ? "每年" : "") + "提前" + it7.AdvanceDays);
            // ---- 英文别名（MCP bridge / 跨平台脚本写入场景；写侧仍输出中文规范形）----
            AgendaItem al1 = AgendaStore.ParseLine("countdown 2027-06-07|高考");
            Check(lines, ref fails, "别名 countdown=倒数", al1 != null && al1.Countdown && al1.Date == new DateTime(2027, 6, 7) && al1.Text == "高考",
                al1 == null ? "(null)" : al1.Text);
            AgendaItem al2 = AgendaStore.ParseLine("lunar 08-15|妈妈生日");
            Check(lines, ref fails, "别名 lunar=农历每年", al2 != null && al2.LunarMonth == 8 && al2.LunarDay == 15 && al2.Yearly,
                al2 == null ? "(null)" : al2.LunarMonth + "/" + al2.LunarDay);
            AgendaItem al3 = AgendaStore.ParseLine("yearly 05-20|15:00 纪念日");
            Check(lines, ref fails, "别名 yearly=公历每年+时间", al3 != null && al3.SolarMonth == 5 && al3.SolarDay == 20 && al3.Time == "15:00",
                al3 == null ? "(null)" : al3.SolarMonth + "/" + al3.SolarDay + " " + (al3.Time ?? ""));
            AgendaItem al4 = AgendaStore.ParseLine("solar 05-20|纪念日");
            Check(lines, ref fails, "别名 solar=公历每年", al4 != null && al4.SolarMonth == 5 && al4.SolarDay == 20 && al4.Yearly,
                al4 == null ? "(null)" : al4.SolarMonth + "/" + al4.SolarDay);
            AgendaItem al5 = AgendaStore.ParseLine("advance 3 2027-06-07|高考");
            Check(lines, ref fails, "别名 advance=提前", al5 != null && al5.AdvanceDays == 3 && al5.Date == new DateTime(2027, 6, 7) && al5.Text == "高考",
                al5 == null ? "(null)" : "advance" + al5.AdvanceDays);
            AgendaItem al6 = AgendaStore.ParseLine("Advance 2 Countdown 2028-06-07|高考");
            Check(lines, ref fails, "别名 advance+countdown 组合且大小写不敏感", al6 != null && al6.AdvanceDays == 2 && al6.Countdown && al6.Text == "高考",
                al6 == null ? "(null)" : (al6.Countdown ? "countdown" : "") + "advance" + al6.AdvanceDays);
            string bundle5 = "# ChinaClock 配置备份 v1\r\n[settings]\r\nShowSeconds=true\r\nThemeMode=2\r\n\r\n[holidays]\r\n休 2026-10-01 2026-10-08\r\n\r\n[agenda]\r\n2026-11-05|提交周报\r\n";
            Dictionary<string, string> secs5 = ConfigBundle.Parse(bundle5);
            Check(lines, ref fails, "备份解析 三段齐全", secs5 != null && secs5.Count == 3
                && secs5["settings"].Contains("ThemeMode=2")
                && secs5["holidays"].Contains("休 2026-10-01 2026-10-08")
                && secs5["agenda"].Contains("2026-11-05|提交周报"),
                secs5 == null ? "(null)" : string.Join(",", new List<string>(secs5.Keys).ToArray()));
            Check(lines, ref fails, "备份解析 无文件头=null", ConfigBundle.Parse("随便什么内容") == null, "");

            DateTime nf5D; string nf5N;
            bool nf5Ok = CalendarData.NextFestival(new DateTime(2026, 2, 20), out nf5D, out nf5N);
            Check(lines, ref fails, "下一节日 2026-02-20 → 元宵", nf5Ok && nf5N == "元宵",
                nf5N + " " + nf5D.ToString("yyyy-MM-dd"));

            // ---- F1：任务栏停靠几何（合成矩形）----
            Rectangle scr = Rectangle.FromLTRB(0, 0, 1920, 1080);
            Check(lines, ref fails, "停靠检测 底部", TaskbarLayout.Detect(Rectangle.FromLTRB(0, 1040, 1920, 1080), scr) == DockEdge.Bottom, "");
            Check(lines, ref fails, "停靠检测 顶部", TaskbarLayout.Detect(Rectangle.FromLTRB(0, 0, 1920, 48), scr) == DockEdge.Top, "");
            Check(lines, ref fails, "停靠检测 左侧", TaskbarLayout.Detect(Rectangle.FromLTRB(0, 0, 58, 1080), scr) == DockEdge.Left, "");
            Check(lines, ref fails, "停靠检测 右侧", TaskbarLayout.Detect(Rectangle.FromLTRB(1862, 0, 1920, 1080), scr) == DockEdge.Right, "");
            Rectangle gLeft = TaskbarLayout.GuessClockRect(Rectangle.FromLTRB(0, 0, 58, 1080), DockEdge.Left, false);
            Check(lines, ref fails, "几何估算 左侧=底部锚定", gLeft.Bottom <= 1080 && gLeft.Top > 900 && gLeft.Left >= 0 && gLeft.Right <= 58, gLeft.ToString());
            Rectangle gTop = TaskbarLayout.GuessClockRect(Rectangle.FromLTRB(0, 0, 1920, 48), DockEdge.Top, false);
            Check(lines, ref fails, "几何估算 顶部=右端+垂直居中", gTop.Right <= 1920 && gTop.Top >= 0 && gTop.Bottom <= 48, gTop.ToString());
            Rectangle gB11 = TaskbarLayout.GuessClockRect(Rectangle.FromLTRB(0, 1032, 1920, 1080), DockEdge.Bottom, false);
            Rectangle gB10 = TaskbarLayout.GuessClockRect(Rectangle.FromLTRB(0, 1032, 1920, 1080), DockEdge.Bottom, true);
            Check(lines, ref fails, "几何估算 Win10 底部预留操作中心带（比 Win11 左移且在栏内）",
                gB10.Right < gB11.Right && gB10.Right <= 1920 && gB10.Top >= 1032 && gB10.Bottom <= 1080, gB10 + " vs " + gB11);

            // ---- 时钟元素名匹配（Win10 22H2 zh-CN 覆盖右偏的回归用例）----
            Check(lines, ref fails, "时钟名 时间开头(Win11)", ClockForm.TimeNameRx.IsMatch("17:22"), "");
            Check(lines, ref fails, "时钟名 时间+星期", ClockForm.TimeNameRx.IsMatch("19:06:13 星期一"), "");
            Check(lines, ref fails, "时钟名 zh-CN Win10（系统时钟前缀）", ClockForm.TimeNameRx.IsMatch("系统时钟, 17:22, ?2026/?11/?6"), "");
            Check(lines, ref fails, "时钟名 en-US Win10（System clock 前缀）", ClockForm.TimeNameRx.IsMatch("System clock, 17:22, 11/6/2026"), "");
            Check(lines, ref fails, "时钟名 en-US Win11（Clock 前缀）", ClockForm.TimeNameRx.IsMatch("Clock 4:18 AM\n11/6/2026"), "");
            Check(lines, ref fails, "时钟名 zh-CN Win11（时钟前缀，切中文后图标重叠的回归用例）",
                ClockForm.TimeNameRx.IsMatch("时钟 5:33 PM\n11/19/2026"), "");
            Check(lines, ref fails, "时钟名 zh-TW Win11（時鐘前缀）", ClockForm.TimeNameRx.IsMatch("時鐘 5:33 PM\n2026/11/19"), "");
            Check(lines, ref fails, "时钟名排除 操作中心通知", !ClockForm.TimeNameRx.IsMatch("操作中心，2 个新通知"), "");
            Check(lines, ref fails, "时钟名排除 纯日期开头", !ClockForm.TimeNameRx.IsMatch("2026年11月6日"), "");
            Rectangle fLeft = TaskbarLayout.FitTarget(new Rectangle(6, 1000, 46, 60),
                Rectangle.FromLTRB(0, 0, 58, 1080), DockEdge.Left, 120, 64, false, 0);
            Check(lines, ref fails, "覆盖定位 左侧=底锚+钳制", fLeft.Bottom <= 1079 && fLeft.Left >= 1, fLeft.ToString());
            Rectangle fBottom = TaskbarLayout.FitTarget(new Rectangle(1800, 1042, 100, 36),
                Rectangle.FromLTRB(0, 1040, 1920, 1080), DockEdge.Bottom, 110, 36, false, 0);
            Check(lines, ref fails, "覆盖定位 底部=右锚+垂直居中",
                fBottom.Right <= 1919 && Math.Abs((fBottom.Top + fBottom.Height / 2) - 1060) <= 2, fBottom.ToString());
            // Win11 宽内容（秒+星期行）不再向左压托盘图标：左缘=原生钟左缘-4，其余向右扩
            Rectangle trayB = Rectangle.FromLTRB(0, 1032, 1920, 1080);
            Rectangle fWide = TaskbarLayout.FitTarget(new Rectangle(1807, 1042, 69, 36), trayB, DockEdge.Bottom, 110, 40, false, 0);
            Check(lines, ref fails, "覆盖定位 Win11 宽内容=左缘钳制不压图标",
                fWide.Left == 1803 && fWide.Right == 1913, fWide.ToString());
            Rectangle fOver = TaskbarLayout.FitTarget(new Rectangle(1807, 1042, 69, 36), trayB, DockEdge.Bottom, 129, 40, false, 0);
            Check(lines, ref fails, "覆盖定位 Win11 全宽放不下=回右锚", fOver.Left == 1751, fOver.ToString());
            // 预算恰满（maxW=115）时左移必须成功——缩字号阈值与窗口留白不一致时会差 2px 掉进
            // 右锚回退、压住音量按钮，此用例锁住该边界（见 FitToNativeClock 的 Pad 注释）
            Rectangle fEdge = TaskbarLayout.FitTarget(new Rectangle(1807, 1042, 69, 36), trayB, DockEdge.Bottom, 115, 40, false, 0);
            Check(lines, ref fails, "覆盖定位 Win11 恰满预算=左移成功不压音量", fEdge.Left == 1803 && fEdge.Right == 1918, fEdge.ToString());
            Rectangle fW10 = TaskbarLayout.FitTarget(new Rectangle(1807, 1042, 69, 36), trayB, DockEdge.Bottom, 129, 40, true, 0);
            Check(lines, ref fails, "覆盖定位 Win10 宽内容=维持右锚（右侧是操作中心）", fW10.Left == 1751, fW10.ToString());

            // ---- 切桌面错位修复：右锚（FitTarget 的 rightAnchor）+ 探测矩形准入（ProbeRectPlausible）----
            // 右锚：Win11 水平停靠时覆盖窗右缘改用托盘通知区右缘锚定，与实测矩形的右缘无关
            Rectangle fAnchor = TaskbarLayout.FitTarget(new Rectangle(1807, 1042, 69, 36), trayB,
                DockEdge.Bottom, 110, 40, false, 1908);
            Check(lines, ref fails, "覆盖定位 Win11右锚=右缘锚定(tray.Right-1内)",
                fAnchor.Right == Math.Min(1908 + 6, trayB.Right - 1), fAnchor.ToString());
            Rectangle fAnchor2 = TaskbarLayout.FitTarget(new Rectangle(1700, 1042, 69, 36), trayB,
                DockEdge.Bottom, 110, 40, false, 1908);
            Check(lines, ref fails, "覆盖定位 Win11右锚=实测右缘平移不影响右缘",
                fAnchor2.Right == fAnchor.Right, fAnchor2 + " vs " + fAnchor);
            Rectangle fAnchorClamp = TaskbarLayout.FitTarget(new Rectangle(1807, 1042, 69, 36), trayB,
                DockEdge.Bottom, 110, 40, false, 1920);
            Check(lines, ref fails, "覆盖定位 Win11右锚超界=按任务栏右缘钳制",
                fAnchorClamp.Right == trayB.Right - 1, fAnchorClamp.ToString());
            // rightAnchor=0 ⇒ 与旧行为逐字段一致（旧公式复算对照）
            Rectangle rLegacy = new Rectangle(1807, 1042, 69, 36);
            Rectangle fNoAnchor = TaskbarLayout.FitTarget(rLegacy, trayB, DockEdge.Bottom, 110, 40, false, 0);
            int legacyRight = Math.Min(rLegacy.Right + 4, trayB.Right - 1);
            int legacyY = Math.Max(trayB.Top + 1, Math.Min(rLegacy.Top + rLegacy.Height / 2 - 20, trayB.Bottom - 40 - 1));
            int legacyLeft = legacyRight - 110;
            if (110 > rLegacy.Width + 10 && legacyLeft < rLegacy.Left - 4)
            {
                int shifted = rLegacy.Left - 4;
                if (shifted + 110 <= trayB.Right - 2) legacyLeft = shifted;
            }
            Check(lines, ref fails, "覆盖定位 rightAnchor=0与旧行为逐字段一致",
                fNoAnchor.X == legacyLeft && fNoAnchor.Y == legacyY
                && fNoAnchor.Width == 110 && fNoAnchor.Height == 40 && fNoAnchor == fWide,
                fNoAnchor + " vs " + new Rectangle(legacyLeft, legacyY, 110, 40));
            // Win10 式任务栏 / 垂直停靠：右锚不生效，结果与 rightAnchor=0 完全一致
            Rectangle fW10Anchor = TaskbarLayout.FitTarget(new Rectangle(1807, 1042, 69, 36), trayB,
                DockEdge.Bottom, 129, 40, true, 1908);
            Check(lines, ref fails, "覆盖定位 Win10式任务栏忽略右锚",
                fW10Anchor == fW10, fW10Anchor + " vs " + fW10);
            Rectangle fLeftAnchor = TaskbarLayout.FitTarget(new Rectangle(6, 1000, 46, 60),
                Rectangle.FromLTRB(0, 0, 58, 1080), DockEdge.Left, 120, 64, false, 1908);
            Check(lines, ref fails, "覆盖定位 垂直停靠忽略右锚", fLeftAnchor == fLeft, fLeftAnchor + " vs " + fLeft);

            // 探测矩形准入：任务栏底停靠 1920x48，原生钟贴右端（gap=12px）
            Rectangle trayRB = Rectangle.FromLTRB(0, 1032, 1920, 1080);
            Rectangle clkRB = Rectangle.FromLTRB(1844, 1042, 1908, 1078);          // 正常
            Rectangle clkRBShift = Rectangle.FromLTRB(1818, 1042, 1882, 1078);    // 切桌面失真：整体左移 26px、宽度不变
            Check(lines, ref fails, "探测准入 Win11水平正常矩形通过",
                TaskbarLayout.ProbeRectPlausible(clkRB, trayRB, DockEdge.Bottom, false, false, Rectangle.Empty, trayRB), "");
            Check(lines, ref fails, "探测准入 切桌面左移26px失真矩形拒绝",
                !TaskbarLayout.ProbeRectPlausible(clkRBShift, trayRB, DockEdge.Bottom, false, false, Rectangle.Empty, trayRB), "");
            Check(lines, ref fails, "探测准入 平移超稳定带拒绝",
                !TaskbarLayout.ProbeRectPlausible(clkRB, trayRB, DockEdge.Bottom, false, false,
                    Rectangle.FromLTRB(1815, 1042, 1884, 1078), trayRB), "");
            Check(lines, ref fails, "探测准入 右移越界矩形拒绝",
                !TaskbarLayout.ProbeRectPlausible(Rectangle.FromLTRB(1850, 1042, 1930, 1078),
                    trayRB, DockEdge.Bottom, false, false, Rectangle.Empty, trayRB), "");
            Check(lines, ref fails, "探测准入 Win10式任务栏预留gap矩形通过",
                TaskbarLayout.ProbeRectPlausible(Rectangle.FromLTRB(1790, 1042, 1854, 1078),
                    trayRB, DockEdge.Bottom, true, false, Rectangle.Empty, trayRB), "");
            Check(lines, ref fails, "探测准入 任务栏动过(previousTray变化)失真矩形放行",
                TaskbarLayout.ProbeRectPlausible(clkRBShift, trayRB, DockEdge.Bottom, false, false,
                    Rectangle.Empty, Rectangle.FromLTRB(0, 1030, 1918, 1078)), "");
            Rectangle trayLeftRB = Rectangle.FromLTRB(0, 0, 58, 1080);
            Check(lines, ref fails, "探测准入 垂直停靠贴底端矩形通过",
                TaskbarLayout.ProbeRectPlausible(Rectangle.FromLTRB(0, 1000, 58, 1030),
                    trayLeftRB, DockEdge.Left, false, false, Rectangle.Empty, trayLeftRB), "");
            Check(lines, ref fails, "探测准入 垂直停靠离底端太远拒绝",
                !TaskbarLayout.ProbeRectPlausible(Rectangle.FromLTRB(0, 800, 58, 900),
                    trayLeftRB, DockEdge.Left, false, false, Rectangle.Empty, trayLeftRB), "");
            Check(lines, ref fails, "探测准入 Win32来源跳过几何带但稳定带仍拒绝平移矩形",
                !TaskbarLayout.ProbeRectPlausible(clkRBShift, trayRB, DockEdge.Bottom, false, true, clkRB, trayRB), "");
            Check(lines, ref fails, "探测准入 Win32来源正常矩形通过",
                TaskbarLayout.ProbeRectPlausible(clkRB, trayRB, DockEdge.Bottom, false, true, Rectangle.Empty, trayRB), "");

            // ---- C2：任务栏时钟窄槽位选行判定（PickLineMode 纯函数，合成宽度）----
            // 本机窄槽参考值：maxW≈80、Pad=16、三行高度预算 42（任务栏高 48 时 h-4）
            Check(lines, ref fails, "C2 选行 宽槽 Inline 直接放得下",
                TaskbarLayout.PickLineMode(true, 100, 60, 40, 80, 120, 16, 40, 44) == ClockLineMode.Inline, "");
            Check(lines, ref fails, "C2 选行 窄槽三行放得下→Stacked",
                TaskbarLayout.PickLineMode(true, 104, 50, 30, 60, 80, 16, 39, 42) == ClockLineMode.Stacked, "");
            Check(lines, ref fails, "C2 选行 星期单独一行太宽→NoWeek",
                TaskbarLayout.PickLineMode(true, 104, 50, 200, 60, 80, 16, 39, 42) == ClockLineMode.NoWeek, "");
            Check(lines, ref fails, "C2 选行 时间行都放不下→None（旧版缩字号兜底）",
                TaskbarLayout.PickLineMode(true, 200, 150, 40, 60, 80, 16, 39, 42) == ClockLineMode.None, "");
            Check(lines, ref fails, "C2 选行 关星期显示且放得下→Inline",
                TaskbarLayout.PickLineMode(false, 60, 60, 0, 80, 80, 16, 30, 42) == ClockLineMode.Inline, "");
            Check(lines, ref fails, "C2 选行 关星期显示且放不下→None",
                TaskbarLayout.PickLineMode(false, 100, 100, 0, 80, 80, 16, 30, 42) == ClockLineMode.None, "");
            // 日期行已隐藏（_hideDate）时传 wDate=0：不阻塞 Stacked
            Check(lines, ref fails, "C2 选行 日期隐藏(wDate=0)不阻塞 Stacked",
                TaskbarLayout.PickLineMode(true, 104, 50, 30, 0, 80, 16, 26, 42) == ClockLineMode.Stacked, "");
            // 三行总高超过 maxHeight（如高度受限）→ 不选 Stacked、降级 NoWeek
            Check(lines, ref fails, "C2 选行 三行高度超限→不选 Stacked",
                TaskbarLayout.PickLineMode(true, 104, 50, 30, 60, 80, 16, 50, 42) == ClockLineMode.NoWeek, "");
            DateTime nf; string nn;
            bool nfOk = CalendarData.NextFestival(new DateTime(2026, 11, 3), out nf, out nn);
            Check(lines, ref fails, "下一节日 2026-11-03 → 元旦", nfOk && nn == "元旦" && nf == new DateTime(2027, 1, 1),
                nn + " " + nf.ToString("yyyy-MM-dd"));

            // ---- B10/C2：飞书日历同步（JSON 解析/编码、DPAPI、行↔事件映射、对账规则、状态）----
            Dictionary<string, object> jd = Json.Obj(Json.Parse(
                "{\"code\":0,\"msg\":\"ok\",\"expire\":7200,\"data\":{\"items\":[{\"event_id\":\"ev1\",\"summary\":\"例会\"}]}}"));
            Dictionary<string, object> jdata = jd != null ? Json.Obj(Json.Val(jd, "data")) : null;
            List<object> jitems = jdata != null ? Json.Arr(Json.Val(jdata, "items")) : null;
            Check(lines, ref fails, "JSON 嵌套解析+数字+字符串", jd != null && jdata != null && jitems != null && jitems.Count == 1
                && (int)Json.Num(jd, "code", -1) == 0 && Json.Str(jd, "msg") == "ok"
                && (int)Json.Num(jd, "expire", 0) == 7200,
                jd == null ? "(null)" : (jitems == null ? "(no items)" : jitems.Count.ToString()));
            object esc = Json.Parse("\"a\\\"b\\\\c\\u4e2d\\n\\t\"");
            Check(lines, ref fails, "JSON 转义解析", esc is string && (string)esc == "a\"b\\c中\n\t",
                esc is string ? ((string)esc).Replace("\n", "\\n").Replace("\t", "\\t") : "(null)");
            Check(lines, ref fails, "JSON 编码转义往返", (string)Json.Parse(Json.Encode("引\"号\\斜杠\n换行中")) == "引\"号\\斜杠\n换行中", "");
            Check(lines, ref fails, "JSON 非法输入=null",
                Json.Parse("{bad") == null && Json.Parse("[] x") == null && Json.Parse(null) == null
                && Json.Parse("{\"a\":tru}") == null, "");
            Check(lines, ref fails, "JSON 空对象/空数组/null/布尔",
                Json.Obj(Json.Parse("{}")) != null && Json.Obj(Json.Parse("{}")).Count == 0
                && Json.Arr(Json.Parse("[]")) != null && Json.Arr(Json.Parse("[]")).Count == 0
                && Json.Parse("null") == null && (bool)Json.Parse("true") == true, "");
            string dpEnc = DpCred.Protect("secret-测试✓123");
            Check(lines, ref fails, "DPAPI 加密→解密往返", dpEnc.Length > 0 && DpCred.Unprotect(dpEnc) == "secret-测试✓123",
                dpEnc.Length.ToString());
            Check(lines, ref fails, "DPAPI 空值/坏密文安全", DpCred.Protect("") == "" && DpCred.Unprotect("not-base64!!") == "", "");
            List<string> fl = AgendaStore.FilterLines(new string[]
            {
                "# 注释", "", "  ", "2026-11-05|提交周报", "每年 5-20|纪念", "每年 05-20|纪念",
                "2026-11-05|提交周报", "垃圾行", "  2026-01-01 2026-01-05|出差  "
            });
            Check(lines, ref fails, "FilterLines 剔注释/非法/Trim/去重",
                fl.Count == 4 && fl[0] == "2026-11-05|提交周报" && fl[3] == "2026-01-01 2026-01-05|出差",
                fl.Count + ":" + (fl.Count > 0 ? fl[0] : ""));

            // C1：Windows→IANA 时区映射——主时区 11 个候选全覆盖且正确；未知 Id 回退北京
            TimeZoneInfo tzCn = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
            Check(lines, ref fails, "C1 IANA映射 11城全覆盖+未知回退",
                FeishuApi.IanaTz("China Standard Time") == "Asia/Shanghai"
                && FeishuApi.IanaTz("UTC") == "Etc/UTC"
                && FeishuApi.IanaTz("GMT Standard Time") == "Europe/London"
                && FeishuApi.IanaTz("Eastern Standard Time") == "America/New_York"
                && FeishuApi.IanaTz("Pacific Standard Time") == "America/Los_Angeles"
                && FeishuApi.IanaTz("Tokyo Standard Time") == "Asia/Tokyo"
                && FeishuApi.IanaTz("Singapore Standard Time") == "Asia/Singapore"
                && FeishuApi.IanaTz("AUS Eastern Standard Time") == "Australia/Sydney"
                && FeishuApi.IanaTz("SE Asia Standard Time") == "Asia/Bangkok"
                && FeishuApi.IanaTz("Arabian Standard Time") == "Asia/Dubai"
                && FeishuApi.IanaTz("Russia Time Zone 3") == "Europe/Moscow"
                && FeishuApi.IanaTz("Not A Zone") == "Asia/Shanghai"
                && FeishuApi.IanaTz(null) == "Asia/Shanghai", "");

            // C2：行 → 事件请求体（全天/带时间/跨天/每年锚定/标记/农历跳过）
            DateTime today0 = new DateTime(2026, 1, 2);
            var bodyD1 = Json.Obj(Json.Parse(FeishuCalMap.LineToEventBody("2026-01-05|出差", tzCn, today0)));
            var b1st = bodyD1 != null ? Json.Obj(Json.Val(bodyD1, "start_time")) : null;
            var b1et = bodyD1 != null ? Json.Obj(Json.Val(bodyD1, "end_time")) : null;
            Check(lines, ref fails, "C2 行→事件 全天单日（含端 start==end）",
                bodyD1 != null && Json.Str(bodyD1, "summary") == "出差"
                && b1st != null && Json.Str(b1st, "date") == "2026-01-05"
                && b1et != null && Json.Str(b1et, "date") == "2026-01-05"
                && Json.Str(bodyD1, "recurrence") == null && Json.Str(bodyD1, "description") == null,
                bodyD1 == null ? "(null)" : Json.Str(b1et, "date"));
            var bodyD2 = Json.Obj(Json.Parse(FeishuCalMap.LineToEventBody("2026-01-05|15:00 例会", tzCn, today0)));
            var b2st = bodyD2 != null ? Json.Obj(Json.Val(bodyD2, "start_time")) : null;
            long expectTs = (long)(new DateTime(2026, 1, 5, 7, 0, 0, DateTimeKind.Utc)
                - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; // 15:00+08 = 07:00Z
            Check(lines, ref fails, "C2 行→事件 带时间=时间戳+主时区IANA",
                bodyD2 != null && b2st != null
                && Json.Str(b2st, "timestamp") == expectTs.ToString(CultureInfo.InvariantCulture)
                && Json.Str(b2st, "timezone") == "Asia/Shanghai"
                && Json.Str(bodyD2, "summary") == "例会",
                bodyD2 == null ? "(null)" : Json.Str(b2st, "timestamp"));
            var bodyD3 = Json.Obj(Json.Parse(FeishuCalMap.LineToEventBody("2026-01-01 2026-01-05|出差", tzCn, today0)));
            var b3st = bodyD3 != null ? Json.Obj(Json.Val(bodyD3, "start_time")) : null;
            var b3et = bodyD3 != null ? Json.Obj(Json.Val(bodyD3, "end_time")) : null;
            Check(lines, ref fails, "C2 行→事件 跨天区间",
                bodyD3 != null && Json.Str(b3st, "date") == "2026-01-01" && Json.Str(b3et, "date") == "2026-01-05", "");
            var bodyD4 = Json.Obj(Json.Parse(FeishuCalMap.LineToEventBody("每年 05-20|纪念", tzCn, today0)));
            var b4st = bodyD4 != null ? Json.Obj(Json.Val(bodyD4, "start_time")) : null;
            var bodyD4b = Json.Obj(Json.Parse(FeishuCalMap.LineToEventBody("每年 05-20|纪念", tzCn, new DateTime(2026, 6, 2))));
            var b4bst = bodyD4b != null ? Json.Obj(Json.Val(bodyD4b, "start_time")) : null;
            Check(lines, ref fails, "C2 行→事件 每年=锚定下次发生日+YEARLY",
                bodyD4 != null && Json.Str(b4st, "date") == "2026-05-20"
                && Json.Str(bodyD4, "recurrence") == "FREQ=YEARLY"
                && bodyD4b != null && Json.Str(b4bst, "date") == "2027-05-20",
                (bodyD4 == null ? "(null)" : Json.Str(b4st, "date")) + "/" +
                (bodyD4b == null ? "(null)" : Json.Str(b4bst, "date")));
            var bodyD5 = Json.Obj(Json.Parse(FeishuCalMap.LineToEventBody("倒数 2027-06-07|高考", tzCn, today0)));
            var bodyD6 = Json.Obj(Json.Parse(FeishuCalMap.LineToEventBody("提前 3 2027-06-07|高考", tzCn, today0)));
            var bodyD6b = Json.Obj(Json.Parse(FeishuCalMap.LineToEventBody("提前 3 倒数 2027-06-07|高考", tzCn, today0)));
            Check(lines, ref fails, "C2 行→事件 倒数/提前写标记（含叠加）",
                bodyD5 != null && Json.Str(bodyD5, "description") == "[刻豆]倒数"
                && bodyD6 != null && Json.Str(bodyD6, "description") == "[刻豆]提前3"
                && bodyD6b != null && Json.Str(bodyD6b, "description") == "[刻豆]倒数提前3",
                (bodyD5 == null ? "(null)" : Json.Str(bodyD5, "description")) + "/" +
                (bodyD6 == null ? "(null)" : Json.Str(bodyD6, "description")) + "/" +
                (bodyD6b == null ? "(null)" : Json.Str(bodyD6b, "description")));
            Check(lines, ref fails, "C2 行→事件 农历跳过(决策)+垃圾行安全",
                FeishuCalMap.LineToEventBody("农历 08-15|妈妈生日", tzCn, today0) == null
                && FeishuCalMap.LineToEventBody("不是日程行", tzCn, today0) == null, "");
            Check(lines, ref fails, "C2 NextOccurrence 闰日跳闰年/当天含端",
                FeishuCalMap.NextOccurrence(2, 29, new DateTime(2027, 1, 1)) == new DateTime(2028, 2, 29)
                && FeishuCalMap.NextOccurrence(5, 20, new DateTime(2026, 5, 20)) == new DateTime(2026, 5, 20)
                && FeishuCalMap.NextOccurrence(5, 20, new DateTime(2026, 5, 21)) == new DateTime(2027, 5, 20), "");

            // C2：事件 → 行（全天/区间/带时间换算/每年/复杂重复=不可管理/cancelled/标记还原）
            Dictionary<string, object> evA = Json.Obj(Json.Parse(
                "{\"event_id\":\"e\",\"status\":\"confirmed\",\"summary\":\"出差\"," +
                "\"start_time\":{\"date\":\"2026-01-05\"},\"end_time\":{\"date\":\"2026-01-05\"}}"));
            Dictionary<string, object> evB = Json.Obj(Json.Parse(
                "{\"event_id\":\"e\",\"status\":\"confirmed\",\"summary\":\"出差\"," +
                "\"start_time\":{\"date\":\"2026-01-01\"},\"end_time\":{\"date\":\"2026-01-05\"}}"));
            string evTs = expectTs.ToString(CultureInfo.InvariantCulture);
            Dictionary<string, object> evC = Json.Obj(Json.Parse(
                "{\"event_id\":\"e\",\"status\":\"confirmed\",\"summary\":\"例会\"," +
                "\"start_time\":{\"timestamp\":\"" + evTs + "\",\"timezone\":\"Asia/Shanghai\"}}"));
            Dictionary<string, object> evD = Json.Obj(Json.Parse(
                "{\"event_id\":\"e\",\"status\":\"confirmed\",\"summary\":\"例会\"," +
                "\"start_time\":{\"timestamp\":\"" + evTs + "\",\"timezone\":\"Asia/Shanghai\"}}"));
            Check(lines, ref fails, "C2 事件→行 全天/跨天/带时间按主时区换算",
                evA != null && FeishuCalMap.EventToLine(evA, tzCn) == "2026-01-05|出差"
                && evB != null && FeishuCalMap.EventToLine(evB, tzCn) == "2026-01-01 2026-01-05|出差"
                && evC != null && FeishuCalMap.EventToLine(evC, tzCn) == "2026-01-05|15:00 例会",
                (evA == null ? "(null)" : FeishuCalMap.EventToLine(evA, tzCn)) + "/" +
                (evC == null ? "(null)" : FeishuCalMap.EventToLine(evC, tzCn)));
            TimeZoneInfo tzTk = TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time");
            Check(lines, ref fails, "C2 事件→行 时区换算(东京=同UTC+1h)",
                evD != null && FeishuCalMap.EventToLine(evD, tzTk) == "2026-01-05|16:00 例会",
                evD == null ? "(null)" : FeishuCalMap.EventToLine(evD, tzTk));
            Dictionary<string, object> evE = Json.Obj(Json.Parse(
                "{\"event_id\":\"e\",\"status\":\"confirmed\",\"summary\":\"纪念\"," +
                "\"start_time\":{\"date\":\"2026-05-20\"},\"end_time\":{\"date\":\"2026-05-20\"}," +
                "\"recurrence\":\"FREQ=YEARLY\"}"));
            Dictionary<string, object> evE2 = Json.Obj(Json.Parse(
                "{\"event_id\":\"e\",\"status\":\"confirmed\",\"summary\":\"周会\"," +
                "\"start_time\":{\"date\":\"2026-01-05\"},\"end_time\":{\"date\":\"2026-01-05\"}," +
                "\"recurrence\":\"FREQ=WEEKLY;INTERVAL=1\"}"));
            Dictionary<string, object> evE3 = Json.Obj(Json.Parse(
                "{\"event_id\":\"e\",\"status\":\"confirmed\",\"summary\":\"两年一次\"," +
                "\"start_time\":{\"date\":\"2026-05-20\"},\"end_time\":{\"date\":\"2026-05-20\"}," +
                "\"recurrence\":\"FREQ=YEARLY;INTERVAL=2\"}"));
            Dictionary<string, object> evE4 = Json.Obj(Json.Parse(
                "{\"event_id\":\"e\",\"status\":\"cancelled\",\"summary\":\"已取消\"," +
                "\"start_time\":{\"date\":\"2026-01-05\"},\"end_time\":{\"date\":\"2026-01-05\"}}"));
            Dictionary<string, object> evE5 = Json.Obj(Json.Parse(
                "{\"event_id\":\"e\",\"status\":\"confirmed\",\"summary\":\"\"," +
                "\"start_time\":{\"date\":\"2026-01-05\"},\"end_time\":{\"date\":\"2026-01-05\"}}"));
            Check(lines, ref fails, "C2 事件→行 每年/复杂RRULE不可管理/cancelled/空标题",
                evE != null && FeishuCalMap.EventToLine(evE, tzCn) == "每年 05-20|纪念"
                && evE2 != null && FeishuCalMap.EventToLine(evE2, tzCn) == ""
                && evE3 != null && FeishuCalMap.EventToLine(evE3, tzCn) == ""
                && evE4 != null && FeishuCalMap.EventToLine(evE4, tzCn) == null
                && evE5 != null && FeishuCalMap.EventToLine(evE5, tzCn) == null,
                (evE == null ? "(null)" : FeishuCalMap.EventToLine(evE, tzCn)) + "/" +
                (evE2 == null ? "(null)" : FeishuCalMap.EventToLine(evE2, tzCn)));
            Dictionary<string, object> evF = Json.Obj(Json.Parse(
                "{\"event_id\":\"e\",\"status\":\"confirmed\",\"summary\":\"高考\"," +
                "\"start_time\":{\"date\":\"2027-06-07\"},\"end_time\":{\"date\":\"2027-06-07\"}," +
                "\"description\":\"[刻豆]倒数\"}"));
            Dictionary<string, object> evG = Json.Obj(Json.Parse(
                "{\"event_id\":\"e\",\"status\":\"confirmed\",\"summary\":\"高考\"," +
                "\"start_time\":{\"date\":\"2027-06-07\"},\"end_time\":{\"date\":\"2027-06-07\"}," +
                "\"description\":\"[刻豆]提前3\"}"));
            Dictionary<string, object> evH = Json.Obj(Json.Parse(
                "{\"event_id\":\"e\",\"status\":\"confirmed\",\"summary\":\"高考\"," +
                "\"start_time\":{\"date\":\"2027-06-07\"},\"end_time\":{\"date\":\"2027-06-07\"}," +
                "\"description\":\"[刻豆]倒数提前3\"}"));
            Dictionary<string, object> evI = Json.Obj(Json.Parse(
                "{\"event_id\":\"e\",\"status\":\"confirmed\",\"summary\":\"单次例外\"," +
                "\"is_exception\":true," +
                "\"start_time\":{\"date\":\"2026-02-10\"},\"end_time\":{\"date\":\"2026-02-10\"}}"));
            Check(lines, ref fails, "C2 事件→行 标记还原倒数/提前/叠加+例外=独立一次性",
                evF != null && FeishuCalMap.EventToLine(evF, tzCn) == "倒数 2027-06-07|高考"
                && evG != null && FeishuCalMap.EventToLine(evG, tzCn) == "提前 3 2027-06-07|高考"
                && evH != null && FeishuCalMap.EventToLine(evH, tzCn) == "提前 3 倒数 2027-06-07|高考"
                && evI != null && FeishuCalMap.EventToLine(evI, tzCn) == "2026-02-10|单次例外",
                (evF == null ? "(null)" : FeishuCalMap.EventToLine(evF, tzCn)) + "/" +
                (evI == null ? "(null)" : FeishuCalMap.EventToLine(evI, tzCn)));

            // C2 往返：行 → 事件体 → 合成事件 → 行（规范形恒等）
            foreach (string src in new string[]
            {
                "2026-01-05|出差", "2026-01-01 2026-01-05|出差", "每年 05-20|纪念",
                "倒数 2027-06-07|高考", "提前 3 2027-06-07|高考", "2026-01-05|15:00 例会"
            })
            {
                string rbody = FeishuCalMap.LineToEventBody(src, tzCn, today0);
                Dictionary<string, object> rEv = Json.Obj(Json.Parse(rbody));
                string back = rEv != null ? FeishuCalMap.EventToLine(rEv, tzCn) : null;
                Check(lines, ref fails, "C2 往返恒等 " + src,
                    back == AgendaStore.CanonicalLine(src), back ?? "(null)");
            }

            // C2：对账规则表（①–⑩）。辅助：状态/远端构造
            Func<string[][], Dictionary<string, string>> mkState = delegate(string[][] pairs)
            {
                var sd = new Dictionary<string, string>();
                if (pairs != null) foreach (string[] p in pairs) sd[p[0]] = p[1];
                return sd;
            };
            Func<string[], List<FeishuCalMap.RemoteEvent>> mkRemote = delegate(string[] idLines)
            {
                var l = new List<FeishuCalMap.RemoteEvent>();
                if (idLines != null)
                    foreach (string s in idLines)
                    {
                        int ti = s.IndexOf('\t');
                        FeishuCalMap.RemoteEvent r = new FeishuCalMap.RemoteEvent();
                        r.Id = s.Substring(0, ti);
                        r.Line = s.Substring(ti + 1);
                        l.Add(r);
                    }
                return l;
            };
            // ① 同步：两端未改 → 零操作
            FeishuCalMap.CalPlan r1 = FeishuCalMap.Reconcile(
                new List<string> { "2026-12-01|A" },
                mkRemote(new[] { "e1\t2026-12-01|A" }),
                mkState(new[] { new[] { "e1", "2026-12-01|A" } }));
            Check(lines, ref fails, "C2 对账① 两端未改=零操作",
                r1.CreateLines.Count == 0 && r1.DeleteIds.Count == 0 && r1.RemoveLocal.Count == 0
                && r1.AddLocal.Count == 0 && r1.PatchIds.Count == 0
                && r1.NewState["e1"] == "2026-12-01|A", "");
            // ② 远端改+本地未改 → 本地采纳
            FeishuCalMap.CalPlan r2 = FeishuCalMap.Reconcile(
                new List<string> { "2026-12-01|A" },
                mkRemote(new[] { "e1\t2026-12-02|B" }),
                mkState(new[] { new[] { "e1", "2026-12-01|A" } }));
            Check(lines, ref fails, "C2 对账② 远端改本地采纳",
                r2.RemoveLocal.Contains("2026-12-01|A") && r2.AddLocal.Contains("2026-12-02|B")
                && r2.NewState["e1"] == "2026-12-02|B", "");
            // ③ 本地改（同标题）+远端未改 → PATCH 保事件身份
            FeishuCalMap.CalPlan r3 = FeishuCalMap.Reconcile(
                new List<string> { "2026-12-05|A" },
                mkRemote(new[] { "e1\t2026-12-01|A" }),
                mkState(new[] { new[] { "e1", "2026-12-01|A" } }));
            Check(lines, ref fails, "C2 对账③ 同标题判编辑=PATCH",
                r3.PatchIds.Contains("e1") && r3.PatchLines.Contains("2026-12-05|A")
                && r3.CreateLines.Count == 0 && r3.NewState["e1"] == "2026-12-05|A", "");
            // ③' 本地改标题+远端未改 → 删除+新建（宁多勿丢，事件重建）
            FeishuCalMap.CalPlan r3b = FeishuCalMap.Reconcile(
                new List<string> { "2026-12-01|A2" },
                mkRemote(new[] { "e1\t2026-12-01|A" }),
                mkState(new[] { new[] { "e1", "2026-12-01|A" } }));
            Check(lines, ref fails, "C2 对账③' 改标题=删旧建新",
                r3b.DeleteIds.Contains("e1") && r3b.CreateLines.Contains("2026-12-01|A2")
                && !r3b.NewState.ContainsKey("e1"), "");
            // ⑤ 远端删+本地未改 → 删除传播；本地已编辑 → 编辑胜过删除（PATCH 版本见⑥）
            FeishuCalMap.CalPlan r5 = FeishuCalMap.Reconcile(
                new List<string> { "2026-12-01|A" },
                mkRemote(new string[] { }),
                mkState(new[] { new[] { "e1", "2026-12-01|A" } }));
            FeishuCalMap.CalPlan r5b = FeishuCalMap.Reconcile(
                new List<string> { "2026-12-05|A" },
                mkRemote(new string[] { }),
                mkState(new[] { new[] { "e1", "2026-12-01|A" } }));
            Check(lines, ref fails, "C2 对账⑤ 远端删传播/本地已改=编辑胜过删除",
                r5.RemoveLocal.Contains("2026-12-01|A") && r5.DeleteIds.Count == 0 && r5.NewState.Count == 0
                && r5b.RemoveLocal.Count == 0 && r5b.CreateLines.Contains("2026-12-05|A")
                && !r5b.GuardTripped, "");
            // ④ 双改 → 两版都保留（远端版导入；本地版新建）
            FeishuCalMap.CalPlan r4 = FeishuCalMap.Reconcile(
                new List<string> { "2026-12-01|本地版" },
                mkRemote(new[] { "e1\t2026-12-01|远端版" }),
                mkState(new[] { new[] { "e1", "2026-12-01|A" } }));
            Check(lines, ref fails, "C2 对账④ 双改=两版都保留",
                r4.AddLocal.Contains("2026-12-01|远端版") && r4.CreateLines.Contains("2026-12-01|本地版")
                && r4.NewState["e1"] == "2026-12-01|远端版", "");
            // ⑦ 远端新事件 → 导入；行已在本地 → 仅采纳（重装自愈）
            FeishuCalMap.CalPlan r7 = FeishuCalMap.Reconcile(
                new List<string> { },
                mkRemote(new[] { "e9\t2026-12-01|手机新增" }),
                new Dictionary<string, string>());
            FeishuCalMap.CalPlan r7b = FeishuCalMap.Reconcile(
                new List<string> { "2026-12-01|手机新增" },
                mkRemote(new[] { "e9\t2026-12-01|手机新增" }),
                new Dictionary<string, string>());
            Check(lines, ref fails, "C2 对账⑦ 远端导入/重装采纳不重复",
                r7.AddLocal.Contains("2026-12-01|手机新增") && r7.Imported == 1
                && r7.NewState["e9"] == "2026-12-01|手机新增"
                && r7b.AddLocal.Count == 0 && r7b.Imported == 0 && r7b.NewState["e9"] == "2026-12-01|手机新增", "");
            // ⑧ 本地新行 → 新建；农历行永不进日历
            FeishuCalMap.CalPlan r8 = FeishuCalMap.Reconcile(
                new List<string> { "2026-12-01|新建", "农历 08-15|妈妈生日" },
                mkRemote(new string[] { }),
                new Dictionary<string, string>());
            Check(lines, ref fails, "C2 对账⑧ 本地新建+农历跳过",
                r8.CreateLines.Contains("2026-12-01|新建") && r8.CreateLines.Count == 1 && r8.Uploaded == 1, "");
            // ⑨ 远端同值重复 → 留 id 最小者删余
            FeishuCalMap.CalPlan r9 = FeishuCalMap.Reconcile(
                new List<string> { "2026-12-01|重复" },
                mkRemote(new[] { "e2\t2026-12-01|重复", "e1\t2026-12-01|重复" }),
                new Dictionary<string, string>());
            Check(lines, ref fails, "C2 对账⑨ 同值重复留一删余",
                r9.DeleteIds.Contains("e2") && !r9.DeleteIds.Contains("e1")
                && r9.NewState.ContainsKey("e1") && !r9.NewState.ContainsKey("e2"), "");
            // 不可管理事件：占位保留、永不导入也永不删除
            FeishuCalMap.CalPlan rU = FeishuCalMap.Reconcile(
                new List<string> { },
                mkRemote(new[] { "e1\t" }),
                new Dictionary<string, string>());
            Check(lines, ref fails, "C2 对账 不可管理=占位零操作",
                rU.AddLocal.Count == 0 && rU.DeleteIds.Count == 0 && rU.NewState["e1"] == "", "");
            // 标记丢失保护：远端描述被清空（反推=无标记行）→ 视为未改，保留本地富格式
            FeishuCalMap.CalPlan rM = FeishuCalMap.Reconcile(
                new List<string> { "倒数 2027-06-07|高考" },
                mkRemote(new[] { "e1\t2027-06-07|高考" }),
                mkState(new[] { new[] { "e1", "倒数 2027-06-07|高考" } }));
            Check(lines, ref fails, "C2 对账 标记丢失=视为未改不降级",
                rM.RemoveLocal.Count == 0 && rM.AddLocal.Count == 0 && rM.DeleteIds.Count == 0
                && rM.NewState["e1"] == "倒数 2027-06-07|高考", "");
            // ⑩ 误删守卫：远端空+状态非空+将删本地行 → 拒绝；待删事件异常多 → 拒绝
            var stG = new Dictionary<string, string>();
            for (int gi = 0; gi < 10; gi++) stG["e" + gi] = "2026-12-0" + (gi + 1) + "|条目" + gi;
            var localG = new List<string>(stG.Values);
            FeishuCalMap.CalPlan rGa = FeishuCalMap.Reconcile(localG, mkRemote(new string[] { }), stG);
            FeishuCalMap.CalPlan rGb = FeishuCalMap.Reconcile(
                localG, mkRemote(new[] { "e0\t2026-12-01|条目0" }), stG);
            FeishuCalMap.CalPlan rGc = FeishuCalMap.Reconcile(
                new List<string> { }, mkRemote(new string[] { }), stG); // 本地也空：两端一致，放行
            Check(lines, ref fails, "C2 对账⑩ 误删守卫 远端空/批量删拒行/两端空放行",
                rGa.GuardTripped && rGb.GuardTripped && !rGc.GuardTripped, "");
            // 幂等键：长度合规、稳定、区分输入
            string ik1 = FeishuApi.IdemKey("cal1", "2026-12-01|A");
            Check(lines, ref fails, "C1 幂等键 长度32-128/稳定/区分输入",
                ik1.Length >= 32 && ik1.Length <= 128
                && ik1 == FeishuApi.IdemKey("cal1", "2026-12-01|A")
                && ik1 != FeishuApi.IdemKey("cal1", "2026-12-02|B")
                && ik1 != FeishuApi.IdemKey("cal2", "2026-12-01|A"), "");
            // 状态文件：往返 + 换日历作废 + 不可管理占位保留
            string stTmp = Path.Combine(Path.GetTempPath(), "chinaclock-selftest-calstate.txt");
            var stIn = new Dictionary<string, string>();
            stIn["e1"] = "每年 05-20|纪念";
            stIn["e2"] = "";
            FeishuSync.SaveCalStateTo(stTmp, stIn, "calA");
            Dictionary<string, string> stBack = FeishuSync.LoadCalStateFrom(stTmp, "calA");
            Check(lines, ref fails, "C3 状态文件 保存/加载往返(含占位)",
                stBack.Count == 2 && stBack["e1"] == "每年 05-20|纪念" && stBack["e2"] == "",
                stBack.Count.ToString());
            Check(lines, ref fails, "C3 状态文件 换日历作废", FeishuSync.LoadCalStateFrom(stTmp, "calB").Count == 0, "");
            try { File.Delete(stTmp); } catch { }

            // ---- 飞书日历同步引擎判定（F3/F6：均为纯函数判定，无网络无落盘）----

            // F3 ClassifyError：空消息+无状态+无业务码=无错误（持久化文本重开界面时
            // 按 ClassifyError(text, 0, 0) 再分类，所以每个 Kind 都必须有纯文本路径）
            Check(lines, ref fails, "F3 分类 None 空消息", FeishuSync.ClassifyError(null, 0, 0) == FeishuErrorKind.None
                && FeishuSync.ClassifyError("", 0, 0) == FeishuErrorKind.None, "");
            Check(lines, ref fails, "F3 分类 BotMissing 业务码190007/机器人文案",
                FeishuSync.ClassifyError("创建日历失败：[190007] app bot_id not found", 404, 190007) == FeishuErrorKind.BotMissing
                && FeishuSync.ClassifyError("你需要确保应用开启了机器人能力", 0, 0) == FeishuErrorKind.BotMissing
                && FeishuSync.ClassifyError("创建日程失败：app bot_id not found", 0, 0) == FeishuErrorKind.BotMissing, "");
            Check(lines, ref fails, "F3 分类 Credential 鉴权失败/app_secret/未填写凭据",
                FeishuSync.ClassifyError("鉴权失败：[10002] invalid app_secret", 200, 10002) == FeishuErrorKind.Credential
                && FeishuSync.ClassifyError("未填写应用凭据", 0, 0) == FeishuErrorKind.Credential
                && FeishuSync.ClassifyError("token is invalid", 401, 0) == FeishuErrorKind.Credential, "");
            Check(lines, ref fails, "F3 分类 Permission 文本(权限/permission)",
                FeishuSync.ClassifyError("读取日历失败：[91403] Permission denied\n缺少 API 权限", 200, 91403) == FeishuErrorKind.Permission
                && FeishuSync.ClassifyError("获取失败：权限不足", 200, 0) == FeishuErrorKind.Permission, "");
            Check(lines, ref fails, "F3 分类 Permission HTTP403",
                FeishuSync.ClassifyError("请求被拒绝", 403, 0) == FeishuErrorKind.Permission, "");
            Check(lines, ref fails, "F3 分类 CalendarMissing 404/191000族/日历文案",
                FeishuSync.ClassifyError("读取日历日程失败：[191000] calendar not found", 200, 191000) == FeishuErrorKind.CalendarMissing
                && FeishuSync.ClassifyError("读取日历日程失败：[191003] calendar is deleted", 200, 191003) == FeishuErrorKind.CalendarMissing
                && FeishuSync.ClassifyError("读取失败", 404, 0) == FeishuErrorKind.CalendarMissing
                && FeishuSync.ClassifyError("读取日历日程失败：[191000] calendar not found", 0, 0) == FeishuErrorKind.CalendarMissing, "");
            Check(lines, ref fails, "F3 分类 Network 超时/WebException/网络错误",
                FeishuSync.ClassifyError("The operation has timed out", 0, 0) == FeishuErrorKind.Network
                && FeishuSync.ClassifyError("Unable to connect to the remote server", 0, 0) == FeishuErrorKind.Network
                && FeishuSync.ClassifyError("网络错误", 0, 0) == FeishuErrorKind.Network, "");
            // R3b：中文 .NET 网络异常文案；0 状态+0 业务码不再兜底成 Network（未知文本=Other），
            // 否则重启进程后"agenda.txt 正被占用"这类本地错误会被界面误报为网络不可用
            Check(lines, ref fails, "R3 分类 中文网络异常文案=Network",
                FeishuSync.ClassifyError("基础连接已经关闭：发送时发生错误。", 0, 0) == FeishuErrorKind.Network
                && FeishuSync.ClassifyError("远程名称无法解析: 'open.feishu.cn'", 0, 0) == FeishuErrorKind.Network
                && FeishuSync.ClassifyError("请求被中止: 请求已取消。", 0, 0) == FeishuErrorKind.Network, "");
            Check(lines, ref fails, "R3 分类 未知文本0状态0业务码=Other(不再兜底Network)",
                FeishuSync.ClassifyError("说不清的失败", 0, 0) == FeishuErrorKind.Other, "");
            // R2：装饰文案（日历可能被删除）必须不再反过来当分类信号——超时+装饰文案仍是 Network；
            // BotMissing 含"not found"但机器人信号优先（顺序即优先级）
            Check(lines, ref fails, "R2 分类 超时+被删装饰文案=Network(不被装饰带偏)",
                FeishuSync.ClassifyError("读取日历日程失败：The operation has timed out（同步日历可能被删除，可在飞书同步设置中重新连接）", 0, 0) == FeishuErrorKind.Network, "");
            Check(lines, ref fails, "R2 错误装饰 仅CalendarMissing追加被删提示",
                FeishuSync.DecorateLoadError("读取日历日程失败：[191000] calendar not found", FeishuErrorKind.CalendarMissing).Contains("（同步日历可能被删除")
                && FeishuSync.DecorateLoadError("网络错误", FeishuErrorKind.Network) == "网络错误"
                && FeishuSync.DecorateLoadError("", FeishuErrorKind.Other) == "", "");
            Check(lines, ref fails, "F3 分类 Other 拿不准(有状态但不匹配任何信号)",
                FeishuSync.ClassifyError("远端未收敛，将在下次轮询重试：", 200, 0) == FeishuErrorKind.Other
                && FeishuSync.ClassifyError("奇怪的失败", 500, 999) == FeishuErrorKind.Other, "");

            // R3a：分类名持久化格式（Settings.FeishuLastErrorKind）——不碰真实
            // settings.ini 也能测：枚举名 ToString ↔ ParseErrorKind 严格往返，
            // 界面判断"是否提供修复按钮"以此为准
            {
                bool kindRoundTrip = true; string kindBad = "";
                foreach (FeishuErrorKind k in Enum.GetValues(typeof(FeishuErrorKind)))
                    if (FeishuSync.ParseErrorKind(k.ToString()) != k) { kindRoundTrip = false; kindBad = k.ToString(); }
                Check(lines, ref fails, "R3 分类名持久化往返 全枚举成员(含CalendarMissing/BotMissing)", kindRoundTrip, kindBad);
            }
            Check(lines, ref fails, "R3 分类名解析 空/未知=None且忽略大小写",
                FeishuSync.ParseErrorKind(null) == FeishuErrorKind.None
                && FeishuSync.ParseErrorKind("") == FeishuErrorKind.None
                && FeishuSync.ParseErrorKind("垃圾文本") == FeishuErrorKind.None
                // U0：数字串不能借 Enum.TryParse 伪装成合法分类（"5"=BotMissing、"99"越界）
                && FeishuSync.ParseErrorKind("5") == FeishuErrorKind.None
                && FeishuSync.ParseErrorKind("99") == FeishuErrorKind.None
                // 旧版遗留分类名（TableMissing/FieldMissing/ColumnMissing）不再识别 → None 兜底
                && FeishuSync.ParseErrorKind("tablemissing") == FeishuErrorKind.None
                && FeishuSync.ParseErrorKind("fieldmissing") == FeishuErrorKind.None
                && FeishuSync.ParseErrorKind("calendarmissing") == FeishuErrorKind.CalendarMissing, "");

            // R4：token 缓存主动失效
            FeishuApi.InvalidateToken();
            Check(lines, ref fails, "R4 InvalidateToken 后 HasCachedToken=false", !FeishuApi.HasCachedToken, "");

            // F6 通知优先级：fatal 一律按失败标题+节流，无论 changed
            Check(lines, ref fails, "F6 通知 fatal优先于changed(变更+失败=失败)",
                FeishuSync.PreferFailureNotify(true, true), "");
            Check(lines, ref fails, "F6 通知 无失败且无变更=成功通道",
                !FeishuSync.PreferFailureNotify(true, false) && !FeishuSync.PreferFailureNotify(false, false)
                && FeishuSync.PreferFailureNotify(false, true), "");

            // ---- U1/U2/U3：界面状态推导 / 状态摘要 / 错误提示映射（纯函数，无网络无落盘）----

            // U1：五态主路径 + 两种"恰缺其一" + 暂停优先于 Error（用户主动暂停不该拿旧故障吓人）
            Check(lines, ref fails, "U1 状态推导 五态与恰缺其一",
                FeishuSync.DeriveState(false, false, false, "") == FeishuUiState.Unconfigured
                && FeishuSync.DeriveState(false, false, true, "") == FeishuUiState.Unconfigured
                && FeishuSync.DeriveState(true, false, true, "") == FeishuUiState.ConnectFailed   // 有凭据缺日历
                && FeishuSync.DeriveState(false, true, true, "") == FeishuUiState.ConnectFailed   // 有日历缺凭据
                && FeishuSync.DeriveState(true, true, false, "") == FeishuUiState.Paused
                && FeishuSync.DeriveState(true, true, false, "err") == FeishuUiState.Paused       // 暂停优先于 Error
                && FeishuSync.DeriveState(true, true, true, "err") == FeishuUiState.Error
                && FeishuSync.DeriveState(true, true, true, null) == FeishuUiState.Syncing, "");
            // U1：CurrentErrorKind 三级回退——直接改 Settings 静态字段（不 Save/Load，测完还原）
            {
                string kindSaved = Settings.FeishuLastErrorKind, errSaved = Settings.FeishuLastError;
                try
                {
                    Settings.FeishuLastErrorKind = "BotMissing"; Settings.FeishuLastError = "随便什么文本";
                    bool byName = FeishuSync.CurrentErrorKind() == FeishuErrorKind.BotMissing; // 持久化名优先
                    Settings.FeishuLastErrorKind = ""; Settings.FeishuLastError = "创建日历失败：[190007] app bot_id not found";
                    bool byText = FeishuSync.CurrentErrorKind() == FeishuErrorKind.BotMissing; // 旧数据文本回退
                    Settings.FeishuLastErrorKind = ""; Settings.FeishuLastError = "说不清的失败";
                    bool toOther = FeishuSync.CurrentErrorKind() == FeishuErrorKind.Other;       // 仍拿不准 → Other
                    Check(lines, ref fails, "U1 当前错误分类 持久化名优先/文本回退/兜底Other", byName && byText && toOther, "");
                }
                finally { Settings.FeishuLastErrorKind = kindSaved; Settings.FeishuLastError = errSaved; }
            }

            // U2：状态摘要（设置页行 + 弹窗共用同一文案来源，两边不会各说各话）。
            // now 用固定值保证跨日运行结果稳定；同日给 HH:mm、跨日给 MM-dd HH:mm（V3）
            DateTime u2Now = new DateTime(2026, 12, 1, 10, 0, 0);
            Check(lines, ref fails, "U2 摘要 Unconfigured/ConnectFailed 固定文案",
                FeishuSync.StatusSummary(FeishuUiState.Unconfigured, "", 2, "", u2Now) == "未配置 · 日程可同步到飞书日历（手机可看可改）"
                && FeishuSync.StatusSummary(FeishuUiState.ConnectFailed, "", 2, "", u2Now) == "连接未完成 · 点击查看", "");
            Check(lines, ref fails, "U2 摘要 Paused 有/无上次时间两形态",
                FeishuSync.StatusSummary(FeishuUiState.Paused, "2026-12-01 19:04", 2, "", u2Now) == "已连接 · 自动同步已暂停 · 上次 19:04"
                && FeishuSync.StatusSummary(FeishuUiState.Paused, "", 2, "", u2Now) == "已连接 · 自动同步已暂停"
                && FeishuSync.StatusSummary(FeishuUiState.Paused, "不是时间", 2, "", u2Now) == "已连接 · 自动同步已暂停", "");
            Check(lines, ref fails, "U2 摘要 Syncing 轮询间隔/上次/尚未/异常间隔回落10",
                FeishuSync.StatusSummary(FeishuUiState.Syncing, "2026-12-01 09:30", 5, "", u2Now) == "已连接 · 每 5 分钟自动同步 · 上次 09:30"
                && FeishuSync.StatusSummary(FeishuUiState.Syncing, "", 10, "", u2Now) == "已连接 · 每 10 分钟自动同步 · 尚未同步"
                && FeishuSync.StatusSummary(FeishuUiState.Syncing, "2026-12-01 09:30", 0, "", u2Now) == "已连接 · 每 10 分钟自动同步 · 上次 09:30", "");
            Check(lines, ref fails, "U2 摘要 Error 单行限48字+省略号+换行折空格",
                FeishuSync.StatusSummary(FeishuUiState.Error, "", 2, new string('x', 48), u2Now) == "同步失败：" + new string('x', 48)
                && FeishuSync.StatusSummary(FeishuUiState.Error, "", 2, new string('x', 60), u2Now).Length == "同步失败：".Length + 49
                && FeishuSync.StatusSummary(FeishuUiState.Error, "", 2, "第一行\r\n第二行", u2Now).StartsWith("同步失败：第一行 第二行"), "");
            // V3：ShortTime 同日给 HH:mm、跨天给 MM-dd HH:mm（隔天"上次 19:04"会误导成刚刚）
            Check(lines, ref fails, "V3 ShortTime 同日时刻/跨日带日期/坏格式空串",
                FeishuSync.ShortTime("2026-12-01 19:04", u2Now) == "19:04"
                && FeishuSync.ShortTime("2026-11-28 09:30", u2Now) == "11-28 09:30"
                && FeishuSync.ShortTime("2026-12-01 19:04", new DateTime(2026, 12, 1, 23, 0, 0)) == "19:04"
                && FeishuSync.ShortTime("", u2Now) == ""
                && FeishuSync.ShortTime("不是时间", u2Now) == "", "");

            // U3：Error 态按 Kind 的提示与按钮映射（BotMissing 不提供修复——机器人能力只能在后台手动添加）
            {
                bool rep, rec, foc; string hint; bool all = true; string bad = "";
                hint = FeishuSync.ErrorHint(FeishuErrorKind.BotMissing, out rep, out rec, out foc);
                if (!(!rep && !rec && !foc && hint.Contains("机器人"))) { all = false; bad = "BotMissing"; }
                hint = FeishuSync.ErrorHint(FeishuErrorKind.Permission, out rep, out rec, out foc);
                if (!(rep && !rec && !foc && hint.Contains("calendar:calendar"))) { all = false; bad += "/Permission"; }
                hint = FeishuSync.ErrorHint(FeishuErrorKind.Credential, out rep, out rec, out foc);
                if (!(!rep && !rec && foc && hint.Contains("凭据"))) { all = false; bad += "/Credential"; }
                hint = FeishuSync.ErrorHint(FeishuErrorKind.CalendarMissing, out rep, out rec, out foc);
                if (!(!rep && rec && !foc && hint.Contains("新建"))) { all = false; bad += "/CalendarMissing"; }
                hint = FeishuSync.ErrorHint(FeishuErrorKind.Network, out rep, out rec, out foc);
                if (!(!rep && !rec && !foc && hint.Length > 0)) { all = false; bad += "/Network"; }
                hint = FeishuSync.ErrorHint(FeishuErrorKind.Other, out rep, out rec, out foc);
                if (!(rep && !rec && !foc)) { all = false; bad += "/Other"; }
                Check(lines, ref fails, "U3 提示映射 六类Kind的修复/建日历/聚焦组合", all, bad);
            }

            // ---- Z1/Z2：主时区跟随系统（Settings 解析迁移 + MainClock 跟随/切换判定）----
            // 全程只改静态字段、不读写 settings.ini（自测禁落盘），finally 还原现场

            {
                string tzSaved = Settings.MainTzId;
                bool followSaved = Settings.MainTzFollowSystem;
                try
                {
                    // Z2 勾选跟随系统：固定 Id 为东京也被忽略，Zone 走 Windows 当前时区
                    MainClock.ResetForTest();
                    Settings.MainTzFollowSystem = true; Settings.MainTzId = "Tokyo Standard Time";
                    Check(lines, ref fails, "Z2 跟随系统勾选 Zone=本机时区",
                        MainClock.Zone.Id == TimeZoneInfo.Local.Id, MainClock.Zone.Id);

                    // Z2 旧版别名：MainTzId="Local" 依旧跟随本机（兼容老 settings.ini）
                    Settings.MainTzFollowSystem = false; Settings.MainTzId = MainClock.LocalMarker;
                    MainClock.ResetForTest();
                    Check(lines, ref fails, "Z2 旧版 Local 别名仍跟随本机",
                        MainClock.Zone.Id == TimeZoneInfo.Local.Id, MainClock.Zone.Id);

                    // Z2 不勾选：固定时区照常生效
                    Settings.MainTzFollowSystem = false; Settings.MainTzId = "Tokyo Standard Time";
                    MainClock.ResetForTest();
                    Check(lines, ref fails, "Z2 固定时区 Zone=东京",
                        MainClock.Zone.Id == "Tokyo Standard Time", MainClock.Zone.Id);

                    // Z2 签名切换判定：同时区/空输入不切换，时区变了才切换
                    TimeZoneInfo sigTz = TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time");
                    TimeZoneInfo sigUtc = TimeZoneInfo.FindSystemTimeZoneById("UTC");
                    string sigStr = MainClock.ZoneSignature(sigTz);
                    Check(lines, ref fails, "Z2 ShouldSwitchZone 同时区=false",
                        !MainClock.ShouldSwitchZone(sigStr, sigTz), "");
                    Check(lines, ref fails, "Z2 ShouldSwitchZone 时区变了=true",
                        MainClock.ShouldSwitchZone(sigStr, sigUtc), "");
                    Check(lines, ref fails, "Z2 ShouldSwitchZone 空输入=false",
                        !MainClock.ShouldSwitchZone(null, sigUtc) && !MainClock.ShouldSwitchZone(sigStr, null), "");

                    // Z1 旧数据迁移：MainTzId="Local" 载入后 → follow=true + 固定 Id 回默认
                    Settings.MainTzFollowSystem = false; Settings.MainTzId = "China Standard Time";
                    Settings.ApplyLine("MainTzId", "Local");
                    Settings.FinishLoad();
                    Check(lines, ref fails, "Z1 旧版 MainTzId=Local 迁移为跟随系统+默认 Id",
                        Settings.MainTzFollowSystem && Settings.MainTzId == "China Standard Time",
                        Settings.MainTzFollowSystem + "/" + Settings.MainTzId);

                    // Z1 新键解析：True/false 双向往返（内存解析器，不落盘）
                    Settings.ApplyLine("MainTzFollowSystem", "True");
                    Check(lines, ref fails, "Z1 ApplyLine MainTzFollowSystem=True", Settings.MainTzFollowSystem, "");
                    Settings.ApplyLine("MainTzFollowSystem", "false");
                    Check(lines, ref fails, "Z1 ApplyLine MainTzFollowSystem=false", !Settings.MainTzFollowSystem, "");

                    // Z2 系统时区展示名：非空、带 UTC 偏移、无未展开 MUI 串
                    string zl = MainClock.SystemZoneLabel();
                    Check(lines, ref fails, "Z2 SystemZoneLabel 非空含UTC偏移无@",
                        zl.Length > 0 && zl.Contains("UTC") && zl.Contains("（") && !zl.Contains("@"), zl);
                    // Z2（审核修正）：此刻未跟随（Zone=北京），系统时区标签的名称与偏移仍须
                    // 同取自系统时区——此前名称读 Local、偏移取 Zone，本机太平洋时区会拼出
                    // 「太平洋标准时间（UTC+8）」这种张冠李戴的文案
                    string zlLocal = MainClock.ZoneLabel(TimeZoneInfo.Local);
                    Check(lines, ref fails, "Z2 未跟随时系统时区标签名称与偏移同源",
                        zl == zlLocal, zl + " vs " + zlLocal);
                }
                finally
                {
                    Settings.MainTzId = tzSaved;
                    Settings.MainTzFollowSystem = followSaved;
                    MainClock.ResetForTest();
                }
            }

            // ---- 三次复审修复回归（S01/S03/S04/S06/S07）----

            // S01 卡片保存的基线三方合并：只删"用户见过且改完不要了"的行，
            // 窗口打开期间的外部同日新增必须保留
            {
                string agendaDirT3 = Path.Combine(Path.GetTempPath(), "chinaclock-selftest-s01");
                Directory.CreateDirectory(agendaDirT3);
                string agendaFileT3 = Path.Combine(agendaDirT3, "agenda.txt");
                File.WriteAllLines(agendaFileT3, new[] { "# 头", "2026-12-01|15:00 A" });
                AgendaStore.Reload();
                // 模拟：编辑器打开时只有 A（基线），随后外部新增同日 B
                var baselineT3 = new HashSet<string> { "2026-12-01|15:00 A" };
                File.AppendAllText(agendaFileT3, Environment.NewLine + "2026-12-01|09:00 B" + Environment.NewLine);
                // 保存：用户把 A 改名为 A2（未动 B）→ 结果应同时有 A2 与 B
                List<string> rawT3 = new List<string>(File.ReadAllLines(agendaFileT3));
                var targetT3 = new HashSet<string> { "2026-12-01|16:00 A2" };
                var keptT3 = new List<string>();
                foreach (string l in rawT3)
                {
                    string t = l.Trim();
                    if (t.Length == 0 || t.StartsWith("#")) { keptT3.Add(l); continue; }
                    string c = AgendaStore.CanonicalLine(t);
                    if (baselineT3.Contains(c) && !targetT3.Contains(c)) continue; // 用户删掉的旧行
                    keptT3.Add(l);
                }
                foreach (string c in targetT3) if (!keptT3.Contains(c)) keptT3.Add(c);
                Check(lines, ref fails, "S01 基线合并 外部同日新增保留+改名生效",
                    keptT3.Contains("2026-12-01|09:00 B") && keptT3.Contains("2026-12-01|16:00 A2")
                    && !keptT3.Contains("2026-12-01|15:00 A"),
                    string.Join(" / ", keptT3.ToArray()));
                try { Directory.Delete(agendaDirT3, true); } catch { }
            }

            // S03（v1.5 值对账版）：状态丢失/写失败不产生灾难——下轮重新对账收敛。
            // 远端两事件都被删且本地未改 → 删除传播；同轮再对账（新状态/新本地）零操作
            {
                var stS3 = new Dictionary<string, string>();
                stS3["e1"] = "2026-12-01|A"; stS3["e2"] = "2026-12-02|B";
                var localS3 = new List<string> { "2026-12-01|A", "2026-12-02|B" };
                FeishuCalMap.CalPlan pS3a = FeishuCalMap.Reconcile(localS3, new List<FeishuCalMap.RemoteEvent>(), stS3);
                FeishuCalMap.CalPlan pS3b = FeishuCalMap.Reconcile(
                    new List<string>(), pS3a == null ? new List<FeishuCalMap.RemoteEvent>() : new List<FeishuCalMap.RemoteEvent>(), pS3a.NewState);
                Check(lines, ref fails, "S03 值对账 删除传播+下一轮零操作(状态收敛)",
                    pS3a.RemoveLocal.Contains("2026-12-01|A") && pS3a.RemoveLocal.Contains("2026-12-02|B")
                    && pS3a.NewState.Count == 0 && pS3b.CreateLines.Count == 0 && pS3b.RemoveLocal.Count == 0,
                    (pS3a == null ? "(null)" : pS3a.RemoveLocal.Count + "/" + pS3a.NewState.Count));
            }

            // S04 未解析行不参与删除推导：同步域只认可解析行
            Check(lines, ref fails, "S04 未解析行保留原文不参与身份",
                AgendaStore.CanonicalLine("每年 02-31|Unfinished") == "每年 02-31|Unfinished"
                && AgendaStore.ParseLine("每年 02-31|Unfinished") == null, "");

            // S06 上界附近的节假日名不再越界（2100-05-02 劳动节第二天）
            string badgeT3 = null; string badgeErrT3 = null;
            try { badgeT3 = CalendarData.BadgeReason(new DateTime(2100, 5, 2), "休", null); }
            catch (Exception ex) { badgeErrT3 = ex.GetType().Name; }
            Check(lines, ref fails, "S06 2100上界 节假日名不越界",
                badgeErrT3 == null && badgeT3 == "劳动节", badgeErrT3 ?? badgeT3);

            // S07 实例身份：同一实际目录的不同写法必须得到同一个名字
            Check(lines, ref fails, "S07 实例身份 目录规范化后一致",
                AgendaStore.NormalizeDir("C:\\A\\") == AgendaStore.NormalizeDir("C:\\A"), "");

            // ---- 二次复审修复回归（R02/R03/R04）----

            // R04 农历提前：春节前查询腊月，从今天所属农历年（上一年）起扫
            DateTime la15;
            bool laOk = AgendaStore.TryNextLunarOccurrence(new DateTime(2027, 1, 19), 12, 15, out la15);
            DateTime laExpect = CalendarData.LunarDate(2026, 12, 15);
            Check(lines, ref fails, "农历提前 春节前从所属农历年起扫",
                laOk && la15 == laExpect && la15 >= new DateTime(2027, 1, 19) && la15 < new DateTime(2027, 2, 1),
                la15.ToString("yyyy-MM-dd") + " expect " + laExpect.ToString("yyyy-MM-dd"));
            // R04 过期缓存：同一农历键换查询日必须重算（2027 春节 → 2028 春节）
            DateTime cnyWarm, cnyLater;
            bool cnyW = AgendaStore.TryNextLunarOccurrence(new DateTime(2027, 1, 1), 1, 1, out cnyWarm);
            bool cnyL = AgendaStore.TryNextLunarOccurrence(new DateTime(2027, 12, 27), 1, 1, out cnyLater);
            Check(lines, ref fails, "农历提前 换查询日缓存重算",
                cnyW && cnyWarm == new DateTime(2027, 2, 6) && cnyL && cnyLater == new DateTime(2028, 1, 26),
                cnyWarm.ToString("yyyy-MM-dd") + "/" + cnyLater.ToString("yyyy-MM-dd"));

            // R03 身份规范化：别名/不补零与中文规范形同身份；远端删除两轮不复活
            List<string> aliasCanon = AgendaStore.CanonicalLines(new List<string> { "yearly 5-20|A", "每年 05-20|A" });
            Check(lines, ref fails, "同步身份 别名规范化去重", aliasCanon.Count == 1 && aliasCanon[0] == "每年 05-20|A",
                aliasCanon.Count > 0 ? aliasCanon[0] : "");
            // 值对账版：别名行被手机端删除 → 第一轮删除传播（本地行移除、状态丢弃），
            // 第二轮（新状态/新本地）零操作——删除不复活
            {
                var revSt = new Dictionary<string, string>();
                revSt["e1"] = "每年 05-20|A";
                FeishuCalMap.CalPlan revP1 = FeishuCalMap.Reconcile(
                    new List<string> { "每年 05-20|A" }, new List<FeishuCalMap.RemoteEvent>(), revSt);
                FeishuCalMap.CalPlan revP2 = FeishuCalMap.Reconcile(
                    new List<string>(), new List<FeishuCalMap.RemoteEvent>(), revP1.NewState);
                Check(lines, ref fails, "同步身份 远端删除两轮不复活(值对账)",
                    revP1.RemoveLocal.Contains("每年 05-20|A") && revP1.NewState.Count == 0
                    && revP2.CreateLines.Count == 0 && revP2.RemoveLocal.Count == 0 && !revP2.GuardTripped,
                    revP1.RemoveLocal.Count + "/" + revP2.CreateLines.Count);
            }

            // R02 读取失败/边界查询不抛：底层农历范围外的 Has 按不发生返回
            bool edgeHasOk = false; string edgeHasErr = "";
            try { edgeHasOk = !AgendaStore.Has(new DateTime(1901, 1, 15)); }
            catch (Exception ex) { edgeHasErr = ex.GetType().Name; }
            Check(lines, ref fails, "查询 农历范围外 Has 不抛异常", edgeHasOk, edgeHasErr);

            // ---- 审查 b208f34 修复回归（T01/T06/T07/T08/T10/T13/T14）----

            // T01/T14 管理器行级合并：删除/编辑/新增只动目标行，注释与坏行原样保留
            var rawM = new List<string> { "# 头注释", "2026-01-01|A", "坏行", "2026-02-01|B" };
            var editsM = new List<AgendaStore.ManagerEdit>
            {
                new AgendaStore.ManagerEdit { OrigLine = "2026-01-01|A", Item = null },  // 删除
                new AgendaStore.ManagerEdit { OrigLine = "2026-02-01|B",
                    Item = AgendaStore.ParseLine("2026-02-01|15:00 B改") },              // 编辑
                new AgendaStore.ManagerEdit { OrigLine = null,
                    Item = AgendaStore.ParseLine("2026-03-01|C") },                      // 新增
            };
            List<string> conflictsM;
            List<string> nextM = AgendaStore.MergeManagerEdits(rawM, editsM, out conflictsM);
            Check(lines, ref fails, "管理器行级合并 删改增+注释坏行保留",
                nextM.Count == 4 && nextM[0] == "# 头注释" && nextM[1] == "坏行"
                && nextM[2] == "2026-02-01|15:00 B改" && nextM[3] == "2026-03-01|C"
                && conflictsM.Count == 0,
                string.Join(" / ", nextM.ToArray()));

            // T01 冲突：原始行已被外部改动 → 记入 conflicts，编辑按新增追加（确认后）
            var rawC = new List<string> { "2026-01-01|A外部改" };
            var editsC = new List<AgendaStore.ManagerEdit>
            {
                new AgendaStore.ManagerEdit { OrigLine = "2026-01-01|A", Item = AgendaStore.ParseLine("2026-01-01|A本窗版") },
            };
            List<string> conflictsC;
            List<string> nextC = AgendaStore.MergeManagerEdits(rawC, editsC, out conflictsC);
            Check(lines, ref fails, "管理器行级合并 原始行被外部改动=冲突+追加",
                conflictsC.Count == 1 && conflictsC[0] == "2026-01-01|A"
                && nextC.Contains("2026-01-01|A外部改") && nextC.Contains("2026-01-01|A本窗版"),
                string.Join(" / ", nextC.ToArray()));

            // T01 删除落空：原始行已被外部删除 → 无事可做、不算冲突、不复活
            var editsD = new List<AgendaStore.ManagerEdit>
            {
                new AgendaStore.ManagerEdit { OrigLine = "2026-01-01|A已不在", Item = null },
            };
            List<string> conflictsD;
            List<string> nextD = AgendaStore.MergeManagerEdits(rawC, editsD, out conflictsD);
            Check(lines, ref fails, "管理器行级合并 外部已删=不复活不冲突",
                conflictsD.Count == 0 && nextD.Count == 1 && nextD[0] == "2026-01-01|A外部改", "");

            // T14 连续保存：第二轮无编辑时文件内容不再被重建，历史行持续保留
            var editsNone = new List<AgendaStore.ManagerEdit>();
            List<string> conflictsE;
            List<string> nextE = AgendaStore.MergeManagerEdits(nextM, editsNone, out conflictsE);
            Check(lines, ref fails, "管理器行级合并 连续保存第二轮不丢历史行",
                nextE.Count == nextM.Count && nextE.Contains("坏行") && nextE.Contains("# 头注释"), "");

            // T06 Copy 必须携带 AdvanceDays（此前提前 3 天的发生记录变 0）
            AgendaItem advCopy = AgendaStore.ParseLine("提前 3 2027-06-07|高考");
            Check(lines, ref fails, "提前提醒 Copy 保留 AdvanceDays",
                advCopy != null && advCopy.Copy(advCopy.Date).AdvanceDays == 3,
                advCopy == null ? "(null)" : advCopy.Copy(advCopy.Date).AdvanceDays.ToString());

            // T06 农历每年提前量：下一次农历 08-15 = 2027-09-15（2026 中秋已过）
            DateTime lunarOcc;
            Check(lines, ref fails, "提前提醒 农历每年推算下一次发生日",
                AgendaStore.TryNextLunarOccurrence(new DateTime(2026, 11, 29), 8, 15, out lunarOcc)
                && lunarOcc == new DateTime(2027, 9, 15),
                lunarOcc.ToString("yyyy-MM-dd"));

            // T10 02-29 每年：下一个合法发生日是 2028-02-29；02-31/04-31 解析直接拒绝
            DateTime feb29;
            Check(lines, ref fails, "日期校验 每年02-29顺延到2028",
                AgendaStore.TryNextSolarOccurrence(new DateTime(2026, 11, 29), 2, 29, out feb29)
                && feb29 == new DateTime(2028, 2, 29),
                feb29.ToString("yyyy-MM-dd"));
            Check(lines, ref fails, "日期校验 每年02-31拒绝", AgendaStore.ParseLine("每年 02-31|不可能") == null, "");
            Check(lines, ref fails, "日期校验 每年04-31拒绝", AgendaStore.ParseLine("每年 04-31|不可能") == null, "");
            Check(lines, ref fails, "日期校验 每年02-29接受", AgendaStore.ParseLine("每年 02-29|闰年生日") != null, "");

            // T10 农历范围边界：底层支持范围外的日期降级显示而不抛异常
            bool edgeOk = true; string edgeDetail = "";
            try
            {
                CalendarData.DayInfo lo = CalendarData.Get(new DateTime(1901, 1, 15));
                CalendarData.DayInfo hi = CalendarData.Get(new DateTime(2100, 6, 10));
                if (lo == null || hi == null) { edgeOk = false; edgeDetail = "null"; }
            }
            catch (Exception ex) { edgeOk = false; edgeDetail = ex.GetType().Name; }
            Check(lines, ref fails, "日期校验 农历范围外降级不抛异常", edgeOk, edgeDetail);

            // T08 闰月：2025 闰六月——07-25 闰六月初一、07-26 小字=初二、08-01 闰六月初八
            //（此前序号归一漏了等于闰月的月份，闰月整月小字固定为月名）
            Check(lines, ref fails, "闰月 2025-07-25 = 闰六月初一",
                CalendarData.Get(new DateTime(2025, 7, 25)).LunarFullText == "闰六月初一",
                CalendarData.Get(new DateTime(2025, 7, 25)).LunarFullText);
            Check(lines, ref fails, "闰月 2025-07-26 小字 = 初二",
                CalendarData.Get(new DateTime(2025, 7, 26)).LunarText == "初二",
                CalendarData.Get(new DateTime(2025, 7, 26)).LunarText);
            Check(lines, ref fails, "闰月 2025-08-01 = 闰六月初八",
                CalendarData.Get(new DateTime(2025, 8, 1)).LunarFullText == "闰六月初八",
                CalendarData.Get(new DateTime(2025, 8, 1)).LunarFullText);
            Check(lines, ref fails, "闰月 2025-06-25 = 六月初一(非闰)",
                CalendarData.Get(new DateTime(2025, 6, 25)).LunarFullText == "六月初一",
                CalendarData.Get(new DateTime(2025, 6, 25)).LunarFullText);

            // T13 持久化日期与区域设置无关（th-TH 佛历会把 2027 写成 2570）
            {
                CultureInfo saved5 = CultureInfo.CurrentCulture;
                try
                {
                    CultureInfo.CurrentCulture = new CultureInfo("th-TH");
                    AgendaItem thIt = AgendaStore.ParseLine("2027-06-01|测试");
                    Check(lines, ref fails, "区域设置 th-TH 下落盘日期仍为公历",
                        thIt != null && AgendaStore.BuildLine(thIt) == "2027-06-01|测试",
                        thIt == null ? "(null)" : AgendaStore.BuildLine(thIt));
                }
                catch (Exception ex)
                {
                    Check(lines, ref fails, "区域设置 th-TH 下落盘日期仍为公历", false, ex.Message);
                }
                finally { CultureInfo.CurrentCulture = saved5; }
            }


            // 应用图标（logo）：多尺寸 ICO 帧结构与可解码性
            byte[] icoBytes = AppIcon.BuildIcoBytes();
            int frameCount = BitConverter.ToUInt16(icoBytes, 4);
            Check(lines, ref fails, "应用图标 帧数=6", frameCount == 6, frameCount.ToString());
            bool framesOk = frameCount == 6;
            if (framesOk)
            {
                int[] wantW = { 16, 20, 24, 32, 48, 64 };
                for (int i = 0; i < frameCount; i++)
                {
                    int e = 6 + 16 * i;
                    int fw = icoBytes[e] == 0 ? 256 : icoBytes[e];
                    int fh = icoBytes[e + 1] == 0 ? 256 : icoBytes[e + 1];
                    int dataLen = (int)BitConverter.ToUInt32(icoBytes, e + 8);
                    int dataOff = (int)BitConverter.ToUInt32(icoBytes, e + 12);
                    bool png = dataLen > 8 && icoBytes[dataOff] == 0x89 && icoBytes[dataOff + 1] == 0x50
                        && icoBytes[dataOff + 2] == 0x4E && icoBytes[dataOff + 3] == 0x47;
                    if (fw != wantW[i] || fh != wantW[i] || !png) framesOk = false;
                }
            }
            Check(lines, ref fails, "应用图标 各帧尺寸/PNG签名", framesOk, "");
            using (Icon testIcon = new Icon(new MemoryStream(icoBytes)))
                Check(lines, ref fails, "应用图标 可解码", testIcon.Width > 0 && testIcon.Height > 0,
                    testIcon.Width + "x" + testIcon.Height);

            lines.Add("");
            lines.Add(fails == 0 ? "RESULT: ALL PASS (" + lines.Count + " checks)" : "RESULT: " + fails + " FAILURES");
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest-result.txt");
            File.WriteAllText(path, string.Join("\r\n", lines.ToArray()));
            Environment.ExitCode = fails == 0 ? 0 : 1;
        }

        private static void Check(List<string> lines, ref int fails, string name, bool ok, string detail)
        {
            if (!ok) fails++;
            string d = detail ?? ""; // detail 由调用方表达式拼出，失败路径可能为 null——防护后测试能跑完并暴露全部失败点
            lines.Add((ok ? "[PASS] " : "[FAIL] ") + name + (ok || d.Length == 0 ? "" : "  -> 实际: " + d));
        }
    }

    // ============================ 设置 ============================

    // settings.ini（%APPDATA%\ChinaClock\settings.ini），零依赖 key=value；
    // 各窗体直接读静态字段，设置窗保存后立即生效
    internal static class Settings
    {
        public static bool ShowSeconds = true;
        public static bool ShowWeekday = true;
        public static bool ShowDateLine = true;
        public static string CustomTimeFormat = "";  // 非空时优先生效（DateTime 格式串）
        public static string MainTzId = "China Standard Time"; // 主时区（F3）：时钟/日历/提醒跟随；特殊值 "Local"=跟随本机（Z2 兼容别名）
        public static bool MainTzFollowSystem = false; // Z1：主时区跟随系统；勾选后与 Windows 时区一致，MainTzId 仍保存用户选定的固定时区，取消勾选即恢复
        public static bool ShowSecondClock = false;  // 第二时区双时钟（A3）
        public static string SecondTzId = "UTC";     // Windows 时区 Id
        public static string SecondTzLabel = "UTC";
        public static bool ShowWeekNumbers = false;  // 日历左侧周数列（B2）
        public static bool ShowLocalClock = true;    // 本机时间行（F2）：本机时区≠主时区时显示（一致自动隐藏）
        public static int ThemeMode = 0;             // 0=跟随系统 1=浅色 2=深色（C1）
        public static string Accent = "#4472C4";     // 强调色（C3）
        public static bool AutoFetchHolidays = true; // B1：每日自动更新假日数据
        public static string HolidaysFetchedAt = "";
        public static int ClickActionLeft = 0;       // 时钟左键单击：0=日历面板 1=设置 2=新建日程 3=无（A6）
        public static int ClickActionMiddle = 1;     // 时钟中键：0=无 1=设置 2=新建日程 3=日历面板
        public static int RemindAdvanceMinutes = 0;  // 日程到点提醒提前量（分钟，0=到点才提醒）
        public static bool HotkeyEnabled = true;     // 全局热键 Ctrl+Alt+C 开/关日历面板
        public static int PanelX = -1, PanelY = -1;  // 日历面板记忆位置（-1=自动锚在时钟旁；拖动头部后记录）
        // 飞书多端同步（B10）：App Secret 经 DPAPI 加密后存 FeishuSecretEnc（明文不落盘）
        public static bool FeishuEnabled = false;
        public static string FeishuAppId = "";
        public static string FeishuSecretEnc = "";
        public static string FeishuCalId = "";      // 共享日历 calendar_id（v1.5 起同步目标=飞书日历）
        public static string FeishuOpenId = "";     // 授权用户 open_id（非敏感；重连/修复时补授权用）
        public static int FeishuPollMinutes = 10;   // 轮询间隔（分钟，1/2/5/10/30；默认 10——免费版 1 万次/月额度友好）
        public static string FeishuLastSync = "";
        // F2：最近一次同步失败的持久化状态（此前失败只靠气泡、30 分钟节流即逝，
        // 设置窗完全看不到故障）。时间统一 yyyy-MM-dd HH:mm，与 FeishuLastSync 同格式；
        // 成功轮会清空（见 FeishuSync.ClearErrorState），断开连接也会清空
        public static string FeishuLastError = "";
        public static string FeishuLastErrorAt = "";
        // R3a：错误分类的持久化名（FeishuErrorKind.ToString()，如 FieldMissing）。
        // 仅凭文本重启进程后无法可靠区分"本地错误/网络错误"，所以分类结果本身落盘；
        // 界面判断是否提供修复按钮优先读它（FeishuSync.ParseErrorKind 还原）
        public static string FeishuLastErrorKind = "";

        // 数据目录与 AgendaStore 同源（CHINA_CLOCK_DATA_DIR 可整体指向独立目录，审查 T15）
        public static readonly string FilePath = Path.Combine(AgendaStore.DataDir, "settings.ini");

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (string raw in File.ReadAllLines(FilePath))
                {
                    int i = raw.IndexOf('=');
                    if (i <= 0) continue;
                    ApplyLine(raw.Substring(0, i).Trim(), raw.Substring(i + 1).Trim());
                }
                FinishLoad();
            }
            catch { }
        }

        // Z1：settings.ini 单行解析（Load 的循环体提出来，--selftest 可直接喂键值，
        // 不触碰磁盘上的真实配置）
        internal static void ApplyLine(string k, string v)
        {
            switch (k)
            {
                case "ShowSeconds": ShowSeconds = GetBool(v, ShowSeconds); break;
                case "ShowWeekday": ShowWeekday = GetBool(v, ShowWeekday); break;
                case "ShowDateLine": ShowDateLine = GetBool(v, ShowDateLine); break;
                case "CustomTimeFormat": CustomTimeFormat = v; break;
                case "MainTzId": if (v.Length > 0) MainTzId = v; break;
                case "MainTzFollowSystem": MainTzFollowSystem = GetBool(v, MainTzFollowSystem); break; // Z1
                case "ShowSecondClock": ShowSecondClock = GetBool(v, ShowSecondClock); break;
                case "SecondTzId": if (v.Length > 0) SecondTzId = v; break;
                case "SecondTzLabel": SecondTzLabel = v; break;
                case "ShowWeekNumbers": ShowWeekNumbers = GetBool(v, ShowWeekNumbers); break;
                case "ShowLocalClock": ShowLocalClock = GetBool(v, ShowLocalClock); break;
                case "ThemeMode": ThemeMode = GetInt(v, ThemeMode); break;
                case "Accent": if (v.Length > 0) Accent = v; break;
                case "AutoFetchHolidays": AutoFetchHolidays = GetBool(v, AutoFetchHolidays); break;
                case "HolidaysFetchedAt": HolidaysFetchedAt = v; break;
                case "ClickActionLeft": ClickActionLeft = GetInt(v, ClickActionLeft); break;
                case "ClickActionMiddle": ClickActionMiddle = GetInt(v, ClickActionMiddle); break;
                case "RemindAdvanceMinutes": RemindAdvanceMinutes = GetInt(v, RemindAdvanceMinutes); break;
                case "HotkeyEnabled": HotkeyEnabled = GetBool(v, HotkeyEnabled); break;
                case "PanelX": PanelX = GetInt(v, PanelX); break;
                case "PanelY": PanelY = GetInt(v, PanelY); break;
                case "FeishuEnabled": FeishuEnabled = GetBool(v, FeishuEnabled); break;
                case "FeishuAppId": FeishuAppId = v; break;
                case "FeishuSecretEnc": FeishuSecretEnc = v; break;
                case "FeishuCalId": FeishuCalId = v; break;   // v1.5：旧键 FeishuTableApp/TableId/DocUrl 不再读取（ini 未知键自然忽略）
                case "FeishuOpenId": FeishuOpenId = v; break;
                case "FeishuPollMinutes": FeishuPollMinutes = GetInt(v, FeishuPollMinutes); break;
                case "FeishuLastSync": FeishuLastSync = v; break;
                case "FeishuLastError": FeishuLastError = v; break;      // F2
                case "FeishuLastErrorAt": FeishuLastErrorAt = v; break;  // F2
                case "FeishuLastErrorKind": FeishuLastErrorKind = v; break; // R3a
            }
        }

        // Z1：载入收尾的旧数据迁移——老版本用 MainTzId="Local" 表达"跟随本机"，
        // 新模型改用 MainTzFollowSystem=true；老格式会覆盖掉固定时区 Id，迁回北京默认
        internal static void FinishLoad()
        {
            if (MainTzId == MainClock.LocalMarker) { MainTzFollowSystem = true; MainTzId = "China Standard Time"; }
        }

        // 解密缓存：轮询频繁，避免每次都做 DPAPI 解密
        private static string _secretCache, _secretCacheFrom;
        public static string FeishuSecret
        {
            get
            {
                if (FeishuSecretEnc.Length == 0) return "";
                if (_secretCacheFrom == FeishuSecretEnc && _secretCache != null) return _secretCache;
                _secretCache = DpCred.Unprotect(FeishuSecretEnc);
                _secretCacheFrom = FeishuSecretEnc;
                return _secretCache;
            }
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                List<string> lines = new List<string>();
                lines.Add("ShowSeconds=" + ShowSeconds);
                lines.Add("ShowWeekday=" + ShowWeekday);
                lines.Add("ShowDateLine=" + ShowDateLine);
                lines.Add("CustomTimeFormat=" + CustomTimeFormat);
                lines.Add("MainTzId=" + MainTzId);
                lines.Add("MainTzFollowSystem=" + MainTzFollowSystem); // Z1
                lines.Add("ShowSecondClock=" + ShowSecondClock);
                lines.Add("SecondTzId=" + SecondTzId);
                lines.Add("SecondTzLabel=" + SecondTzLabel);
                lines.Add("ShowWeekNumbers=" + ShowWeekNumbers);
                lines.Add("ShowLocalClock=" + ShowLocalClock);
                lines.Add("ThemeMode=" + ThemeMode);
                lines.Add("Accent=" + Accent);
                lines.Add("AutoFetchHolidays=" + AutoFetchHolidays);
                lines.Add("HolidaysFetchedAt=" + HolidaysFetchedAt);
                lines.Add("ClickActionLeft=" + ClickActionLeft);
                lines.Add("ClickActionMiddle=" + ClickActionMiddle);
                lines.Add("RemindAdvanceMinutes=" + RemindAdvanceMinutes);
                lines.Add("HotkeyEnabled=" + HotkeyEnabled);
                lines.Add("PanelX=" + PanelX);
                lines.Add("PanelY=" + PanelY);
                lines.Add("FeishuEnabled=" + FeishuEnabled);
                lines.Add("FeishuAppId=" + FeishuAppId);
                lines.Add("FeishuSecretEnc=" + FeishuSecretEnc);
                lines.Add("FeishuCalId=" + FeishuCalId);
                lines.Add("FeishuOpenId=" + FeishuOpenId);
                lines.Add("FeishuPollMinutes=" + FeishuPollMinutes);
                lines.Add("FeishuLastSync=" + FeishuLastSync);
                lines.Add("FeishuLastError=" + FeishuLastError);      // F2：失败状态持久化
                lines.Add("FeishuLastErrorAt=" + FeishuLastErrorAt);  // F2
                lines.Add("FeishuLastErrorKind=" + FeishuLastErrorKind); // R3a：分类名持久化
                File.WriteAllLines(FilePath, lines.ToArray());
            }
            catch { }
        }

        private static bool GetBool(string v, bool fallback) { bool b; return bool.TryParse(v, out b) ? b : fallback; }
        private static int GetInt(string v, int fallback) { int i; return int.TryParse(v, out i) ? i : fallback; }

    // 恢复默认设置（只动 settings.ini 对应项；agenda.txt/holidays.txt 用户数据
    // 与飞书同步配置不受影响）
    public static void ResetToDefaults()
        {
            ShowSeconds = true;
            ShowWeekday = true;
            ShowDateLine = true;
            CustomTimeFormat = "";
            MainTzId = "China Standard Time";
            MainTzFollowSystem = false; // Z1：默认不跟随系统（保持原默认行为不变）
            ShowSecondClock = false;
            SecondTzId = "UTC";
            SecondTzLabel = "UTC";
            ShowWeekNumbers = false;
            ShowLocalClock = true;
            ThemeMode = 0;
            Accent = "#4472C4";
            AutoFetchHolidays = true;
            HolidaysFetchedAt = "";
            ClickActionLeft = 0;
            ClickActionMiddle = 1;
            RemindAdvanceMinutes = 0;
            HotkeyEnabled = true;
            PanelX = -1;
            PanelY = -1;
            Save();
        }
    }

    // ============================ 配置备份 ============================

    // A9：settings/holidays/agenda 三段配置打包成单个文本备份（可自行编辑、存档、
    // 迁移机器）；导入时逐段还原对应文件并热刷新（时区/主题/日程即刻生效）。
    // 解析为纯函数，--selftest 覆盖往返。
    internal static class ConfigBundle
    {
        private const string HeaderMark = "# ChinaClock 配置备份";

        public static void Export(string path)
        {
            CalendarData.EnsureOverrideFile();
            AgendaStore.EnsureFile();
            var sb = new StringBuilder();
            sb.AppendLine(HeaderMark + " v1");
            sb.AppendLine("[settings]");
            sb.AppendLine(File.Exists(Settings.FilePath) ? File.ReadAllText(Settings.FilePath) : "");
            sb.AppendLine("[holidays]");
            sb.AppendLine(File.Exists(CalendarData.OverrideFilePath) ? File.ReadAllText(CalendarData.OverrideFilePath) : "");
            sb.AppendLine("[agenda]");
            sb.AppendLine(File.Exists(AgendaStore.FilePath) ? File.ReadAllText(AgendaStore.FilePath) : "");
            File.WriteAllText(path, sb.ToString());
        }

        // 解析备份文本 → 段名到内容（段内容保留原始行、裁掉首尾空行）。
        // 无文件头或无任何段返回 null
        internal static Dictionary<string, string> Parse(string bundle)
        {
            if (bundle == null || !bundle.Contains(HeaderMark)) return null;
            var secs = new Dictionary<string, string>();
            string cur = null;
            foreach (string raw in bundle.Replace("\r\n", "\n").Split('\n'))
            {
                string t = raw.Trim();
                if (t.Length >= 3 && t[0] == '[' && t[t.Length - 1] == ']')
                {
                    cur = t.Substring(1, t.Length - 2);
                    if (!secs.ContainsKey(cur)) secs[cur] = "";
                    continue;
                }
                if (cur == null) continue;
                if (secs[cur].Length > 0) secs[cur] += "\r\n";
                secs[cur] += raw.TrimEnd('\r');
            }
            foreach (string k in new List<string>(secs.Keys))
                secs[k] = secs[k].Trim();
            return secs.Count > 0 ? secs : null;
        }

        // 还原备份：至少需要 settings 段。成功后热刷新（设置/节假日覆盖/日程缓存）
        public static bool Import(string path)
        {
            var secs = Parse(File.ReadAllText(path));
            if (secs == null || !secs.ContainsKey("settings")) return false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Settings.FilePath));
                Directory.CreateDirectory(Path.GetDirectoryName(CalendarData.OverrideFilePath));
                Directory.CreateDirectory(Path.GetDirectoryName(AgendaStore.FilePath));
                File.WriteAllText(Settings.FilePath, secs["settings"] + "\r\n");
                if (secs.ContainsKey("holidays")) File.WriteAllText(CalendarData.OverrideFilePath, secs["holidays"] + "\r\n");
                if (secs.ContainsKey("agenda")) File.WriteAllText(AgendaStore.FilePath, secs["agenda"] + "\r\n");
                Settings.Load();
                CalendarData.ReloadOverrides();
                AgendaStore.Reload();
                return true;
            }
            catch { return false; }
        }
    }

    // ============================ 面板配色 ============================

    // C1 深色模式 / C3 强调色：浅色、深色两套基础色；选中/高亮底色由
    // 强调色与背景混合而来，换强调色自动跟随
    internal sealed class PanelPalette
    {
        public bool Dark;
        public Color Back, Border, Text, Sub, Red, Blue, Good, Accent, Dim, DimSub, SubLunar,
            SelBg, Hover, BtnBg, BtnHot, RestBg, RestFg, WorkBg, WorkFg, Dot;

        public static PanelPalette Load()
        {
            bool dark;
            if (Settings.ThemeMode == 1) dark = false;
            else if (Settings.ThemeMode == 2) dark = true;
            else dark = !SystemThemeLight();

            PanelPalette p = new PanelPalette();
            p.Dark = dark;
            p.Accent = ParseAccent();
            if (!dark)
            {
                p.Back = Color.White;
                p.Border = Color.FromArgb(226, 226, 226);
                p.Text = Color.FromArgb(51, 51, 51);
                p.Sub = Color.FromArgb(107, 107, 107);
                p.Red = Color.FromArgb(224, 72, 62);
                p.Blue = Color.FromArgb(58, 123, 213);
                p.Good = Color.FromArgb(34, 139, 74);
                p.Dim = Color.FromArgb(205, 205, 205);
                p.DimSub = Color.FromArgb(222, 222, 222);
                p.SubLunar = Color.FromArgb(166, 166, 166);
                p.Hover = Color.FromArgb(228, 231, 236);
                p.BtnBg = Color.FromArgb(243, 244, 246);
                p.BtnHot = Color.FromArgb(228, 231, 236);
                p.RestBg = Color.FromArgb(253, 236, 234);
                p.RestFg = Color.FromArgb(224, 72, 62);
                p.WorkBg = Color.FromArgb(255, 243, 224);
                p.WorkFg = Color.FromArgb(230, 126, 34);
                p.Dot = Color.FromArgb(230, 126, 34);
            }
            else
            {
                p.Back = Color.FromArgb(32, 32, 32);
                p.Border = Color.FromArgb(64, 64, 64);
                p.Text = Color.FromArgb(235, 235, 235);
                p.Sub = Color.FromArgb(156, 156, 156);
                p.Red = Color.FromArgb(240, 98, 88);
                p.Blue = Color.FromArgb(110, 160, 225);
                p.Good = Color.FromArgb(112, 190, 128);
                // 弱化层级曾几乎不可读/相互重合（84/74/150），整体提亮拉开与 Sub 的差距
                p.Dim = Color.FromArgb(104, 104, 104);
                p.DimSub = Color.FromArgb(88, 88, 88);
                p.SubLunar = Color.FromArgb(136, 136, 136);
                p.Hover = Color.FromArgb(54, 56, 60);
                p.BtnBg = Color.FromArgb(48, 49, 52);
                p.BtnHot = Color.FromArgb(62, 64, 68);
                p.RestBg = Color.FromArgb(84, 46, 44);
                p.RestFg = Color.FromArgb(242, 122, 112);
                p.WorkBg = Color.FromArgb(92, 66, 34);
                p.WorkFg = Color.FromArgb(238, 168, 84);
                p.Dot = Color.FromArgb(238, 168, 84);
            }
            p.SelBg = Blend(p.Back, p.Accent, dark ? 0.32f : 0.14f);
            return p;
        }

        public static bool SystemThemeLight()
        {
            bool light = true;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k != null ? k.GetValue("SystemUsesLightTheme") : null;
                    if (v is int) light = (int)v == 1;
                }
            }
            catch { }
            return light;
        }

        private static Color ParseAccent()
        {
            try { return ColorTranslator.FromHtml(Settings.Accent); }
            catch { return Color.FromArgb(68, 114, 196); }
        }

        public static Color Blend(Color a, Color b, float t)
        {
            return Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }
    }

    // 公共自绘小工具：圆角路径（原 CalendarPanel / AgendaEditor / RoundButton 三处重复实现，收敛到一处）
    internal static class UiDraw
    {
        public static GraphicsPath RoundedPath(Rectangle r, int rad)
        {
            var p = new GraphicsPath();
            int d = rad * 2;
            if (d < 2 || r.Width < d || r.Height < d) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d - 1, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d - 1, r.Bottom - d - 1, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d - 1, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // 双缓冲 Panel：悬停/滚动频繁重绘时避免"擦背景→重绘"两段式闪烁
    internal sealed class DbPanel : Panel
    {
        public DbPanel() { DoubleBuffered = true; }
    }

    // ============================ 假日数据源 ============================

    // B1：从 NateScarlet/holiday-cn（依据国务院公告整理的调休数据）拉取当年+次年
    // 休/班数据。jsDelivr/raw 多镜像逐个尝试，成功后写本地缓存；离线时用缓存，
    // 连缓存都没有时退回内置规则。角标优先级：holidays.txt 手动 > 在线 > 内置。
    internal static class HolidayFeed
    {
        public static Dictionary<DateTime, string> Data;  // null=尚未加载
        public static DateTime? LastFetch;
        private static bool _fetching;

        public static readonly string CachePath = Path.Combine(AgendaStore.DataDir, "holidays-cache.txt");

        private static readonly string[] Mirrors =
        {
            "https://cdn.jsdelivr.net/gh/NateScarlet/holiday-cn@master/{0}.json",
            "https://fastly.jsdelivr.net/gh/NateScarlet/holiday-cn@master/{0}.json",
            "https://raw.githubusercontent.com/NateScarlet/holiday-cn/master/{0}.json",
        };

        // 启动时用缓存先行（离线也有角标）；缓存 v2 格式 "yyyy-MM-dd|休|节日名"
        public static void LoadCache()
        {
            try
            {
                if (!File.Exists(CachePath)) return;
                var dict = new Dictionary<DateTime, string>();
                var names = new Dictionary<DateTime, string>();
                foreach (string raw in File.ReadAllLines(CachePath))
                {
                    string line = raw.Trim();
                    string[] parts = line.Split('|');
                    if (parts.Length < 2) continue;
                    DateTime d;
                    if (!DateTime.TryParseExact(parts[0], "yyyy-MM-dd",
                            CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) continue;
                    dict[d.Date] = parts[1] == "班" ? "班" : "休";
                    if (parts.Length >= 3 && parts[2].Length > 0 && !names.ContainsKey(d.Date)) names[d.Date] = parts[2];
                }
                if (dict.Count > 0) { Data = dict; CalendarData.SetOnlineData(dict, names); }
            }
            catch { }
        }

        public static void FetchAsync(Action<bool> done)
        {
            if (_fetching) return;
            _fetching = true;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = false;
                try { ok = FetchOnce(); } catch { }
                _fetching = false;
                if (done != null) done(ok);
            });
        }

        public static bool FetchOnce()
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | ServicePointManager.SecurityProtocol; }
            catch { }
            int y = DateTime.Now.Year;
            var merged = new Dictionary<DateTime, string>();
            var mergedNames = new Dictionary<DateTime, string>();
            foreach (int yy in new[] { y, y + 1 })
                foreach (string tpl in Mirrors)
                {
                    string json = HttpGet(string.Format(tpl, yy), 8000);
                    if (json == null) continue;
                    var part = CalendarData.ParseHolidayCn(json, mergedNames);
                    if (part.Count == 0) continue;
                    foreach (KeyValuePair<DateTime, string> kv in part) merged[kv.Key] = kv.Value;
                    break; // 该年成功即尝试下一年
                }
            if (merged.Count == 0) return false;

            Data = merged;
            CalendarData.SetOnlineData(merged, mergedNames);
            LastFetch = DateTime.Now;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CachePath));
                List<string> lines = new List<string>();
                foreach (KeyValuePair<DateTime, string> kv in merged)
                    lines.Add(kv.Key.ToString("yyyy-MM-dd") + "|" + kv.Value + "|" +
                        (mergedNames.ContainsKey(kv.Key) ? mergedNames[kv.Key] : ""));
                lines.Sort();
                File.WriteAllLines(CachePath, lines.ToArray());
            }
            catch { }
            Settings.HolidaysFetchedAt = LastFetch.Value.ToString("yyyy-MM-dd HH:mm") + "（" + merged.Count + " 条）";
            Settings.Save();
            return true;
        }

        private static string HttpGet(string url, int timeoutMs)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.UserAgent = "ChinaClock/1.0";
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream()))
                    return sr.ReadToEnd();
            }
            catch { return null; }
        }
    }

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
        public static void CheckExternalChange()
        {
            try
            {
                DateTime w = File.GetLastWriteTimeUtc(FilePath);
                if (w == _lastSeenWrite) return;
                _lastSeenWrite = w;
                Reload();
            }
            catch { }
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
            AgendaFileLock lk = new AgendaFileLock();
            acquired = lk.Held;
            if (!acquired) { lk.Dispose(); return null; }
            return lk;
        }

        private sealed class AgendaFileLock : IDisposable
        {
            private System.Threading.Mutex _m;
            private bool _held;
            public bool Held { get { return _held; } }
            public AgendaFileLock()
            {
                try
                {
                    _m = new System.Threading.Mutex(false, "Local\\ChinaClock_AgendaFile");
                    _held = _m.WaitOne(2000);
                }
                catch (System.Threading.AbandonedMutexException)
                {
                    // 前一个持有者异常退出（审查 S05）：WaitOne 抛异常但**锁已授予本线程**，
                    // 必须按"已持有"处理并在 Dispose 里释放，否则锁泄漏、后续写入全被堵死
                    _held = true;
                    _loadError = "上次写入方异常退出，已接管写锁（文件可能不完整，请核对 agenda.txt）";
                }
                catch { _m = null; _held = false; }
            }
            public void Dispose()
            {
                try { if (_m != null && _held) _m.ReleaseMutex(); } catch { }
                try { if (_m != null) _m.Dispose(); } catch { }
                _m = null; _held = false;
            }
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

    // ============================ 历法数据 ============================

    // 农历（.NET 内置 ChineseLunisolarCalendar，1901-2100）+ 节气（寿星公式，21 世纪）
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

        // 节气：按 小寒(1月)→冬至(12月) 顺序；day = floor(y*0.2422 + C) - floor(y/4)，y=年份%100
        private static readonly string[] TermNames = {
            "小寒","大寒","立春","雨水","惊蛰","春分","清明","谷雨",
            "立夏","小满","芒种","夏至","小暑","大暑","立秋","处暑",
            "白露","秋分","寒露","霜降","立冬","小雪","大雪","冬至" };
        private static readonly double[] TermC = {
            5.4055,20.12,3.87,18.73,5.63,20.646,4.81,20.1,
            5.52,21.04,5.678,21.37,7.108,22.83,7.5,23.13,
            7.646,23.042,8.318,23.438,7.438,22.36,7.18,21.94 };
        private static readonly int[] TermMonth = { 1,1,2,2,3,3,4,4,5,5,6,6,7,7,8,8,9,9,10,10,11,11,12,12 };

        private static readonly Dictionary<string, DateTime> _termCache = new Dictionary<string, DateTime>();
        private static readonly Dictionary<int, DateTime> _cnyCache = new Dictionary<int, DateTime>();
        private static readonly Dictionary<int, DateTime[]> _termYearCache = new Dictionary<int, DateTime[]>();
        private static Dictionary<DateTime, string> _overrides;
        private static Dictionary<DateTime, string> _online; // holiday-cn 在线假日数据（B1）

        public sealed class DayInfo
        {
            public string LunarText;      // 农历日短格式（网格小字）：廿四 / 十月（初一显示月名）
            public string LunarFullText;  // 农历日完整格式（面板头部）：九月廿四
            public string TermName;       // 节气名或 null
            public string Festival;       // 节日名或 null
            public bool StatutoryRest;    // 法定假日
            public string Badge;          // "休"/"班"/null（含 holidays.txt 覆盖）
            public string GanZhiYear, GanZhiMonth, GanZhiDay, Animal;
        }

        // DayInfo 日期缓存：Get 每次含多次农历换算，月历每帧逐格调用（滚动动画 60fps）必须缓存；
        // 覆盖数据/在线假日变更时由 ReloadOverrides/SetOnlineData 清空
        private static Dictionary<DateTime, DayInfo> _diCache = new Dictionary<DateTime, DayInfo>();

        private static void ClearDiCache()
        {
            if (_diCache != null) _diCache.Clear();
        }

        public static DayInfo Get(DateTime d)
        {
            d = d.Date;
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
            di.Festival = SolarFestivalName(d) ?? LunarFestivalName(d);
            di.StatutoryRest = IsStatutoryRest(d);

            int gz = Mod((int)(d - new DateTime(1949, 10, 1)).Days, 60); // 1949-10-01 = 甲子日
            di.GanZhiDay = Stems[gz % 10] + Branches[gz % 12];
            di.GanZhiYear = Stems[Mod(ly - 4, 10)] + Branches[Mod(ly - 4, 12)];
            di.Animal = Animals[Mod(ly - 4, 12)];
            di.GanZhiMonth = GanZhiMonthName(d);

            string ov = OverrideFor(d);
            // 角标优先级：holidays.txt 手动配置 > 在线假日数据(B1) > 法定假日 > 普通周末（周末也是休息日）
            bool weekend = d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday;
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
            DateTime hit;
            if (_cnyCache.TryGetValue(lunarYear, out hit)) return hit;
            DateTime d = new DateTime(lunarYear, 1, 15);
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

        // ---- 节气 ----

        public static DateTime TermDate(int year, string termName)
        {
            string key = year + termName;
            DateTime dt;
            if (_termCache.TryGetValue(key, out dt)) return dt;
            int idx = Array.IndexOf(TermNames, termName);
            int y = year % 100;
            int day = (int)(y * 0.2422 + TermC[idx]) - y / 4;
            dt = new DateTime(year, TermMonth[idx], day);
            _termCache[key] = dt;
            return dt;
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
        // 干支年以立春为界。参考：2026-11-02（立冬前）= 丙午年 戊戌月。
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

        private static string LunarFestivalName(DateTime d)
        {
            int y, m, day; bool leap;
            ToLunar(d, out y, out m, out leap, out day);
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
            try { if (d.Date == CnyDate(y + 1).AddDays(-1)) return "除夕"; } catch { } // y+1 超出底层范围（如 2100 年末）时跳过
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
            try
            {
                if (File.Exists(OverrideFilePath)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(OverrideFilePath));
                File.WriteAllText(OverrideFilePath,
                    "# 节假日自定义配置（每年国务院公布调休安排后，在此补充即可）\r\n" +
                    "# 内置规则已自动标注法定假日（元旦/春节/清明/五一/端午/中秋/国庆），无需在此重复。\r\n" +
                    "# 格式：每行一条，以 休 或 班 开头，后跟日期，可带结束日期表示范围：\r\n" +
                    "#   休 2026-10-01 2026-10-08\r\n" +
                    "#   班 2026-09-27\r\n");
            }
            catch { }
        }

        private static void LoadOverrides()
        {
            var dict = new Dictionary<DateTime, string>();
            try
            {
                EnsureOverrideFile();
                foreach (string raw in File.ReadAllLines(OverrideFilePath))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 2) continue;
                    string tag = parts[0] == "班" ? "班" : (parts[0] == "休" ? "休" : null);
                    if (tag == null) continue;
                    DateTime start, end;
                    if (!DateTime.TryParse(parts[1], out start)) continue;
                    end = parts.Length >= 3 && DateTime.TryParse(parts[2], out end) ? end : start;
                    if (end < start || (end - start).TotalDays > 60) continue;
                    for (DateTime t = start.Date; t <= end.Date; t = t.AddDays(1))
                        dict[t] = tag;
                }
            }
            catch { }
            _overrides = dict;
        }

        private static string OverrideFor(DateTime d)
        {
            if (_overrides == null) LoadOverrides();
            string s;
            if (_overrides.TryGetValue(d.Date, out s)) return s;                    // 手动配置最高
            if (_online != null && _online.TryGetValue(d.Date, out s)) return s;    // 在线数据次之
            return null;
        }

        // holiday-cn 拉取的数据注入日历（B1/N4）：角标 + 节日名
        private static Dictionary<DateTime, string> _onlineNames;
        public static void SetOnlineData(Dictionary<DateTime, string> badges, Dictionary<DateTime, string> names)
        {
            _online = badges;
            _onlineNames = names;
            ClearDiCache();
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
            return CultureInfo.InvariantCulture.Calendar.GetWeekOfYear(d, CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);
        }

        // 解析 holiday-cn（NateScarlet/holiday-cn）年度 JSON：
        // {"days":[{"name":"元旦","date":"2027-01-01","isOffDay":true},...]}
        // 名称写入 names（N4 悬停提示用）
        private static readonly Regex HolidayCnRx = new Regex(
            "\"name\"\\s*:\\s*\"([^\"]*)\"\\s*,\\s*\"date\"\\s*:\\s*\"(\\d{4}-\\d{2}-\\d{2})\"\\s*,\\s*\"isOffDay\"\\s*:\\s*(true|false)",
            RegexOptions.Compiled);

        public static Dictionary<DateTime, string> ParseHolidayCn(string json, Dictionary<DateTime, string> names)
        {
            var dict = new Dictionary<DateTime, string>();
            if (json == null) return dict;
            foreach (Match m in HolidayCnRx.Matches(json))
            {
                DateTime d;
                if (!DateTime.TryParseExact(m.Groups[2].Value, "yyyy-MM-dd",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) continue;
                dict[d.Date] = m.Groups[3].Value == "true" ? "休" : "班";
                if (names != null && !names.ContainsKey(d.Date)) names[d.Date] = m.Groups[1].Value;
            }
            return dict;
        }

        // 面板每次打开时刷新一次配置文件
        public static void ReloadOverrides()
        {
            _overrides = null;
            ClearDiCache();
        }

        private static int Mod(int a, int b)
        {
            int r = a % b;
            return r < 0 ? r + b : r;
        }
    }

    // ============================ 黄历 ============================

    // 日期详情卡片（F1）的黄历内容：十二建星宜忌、冲煞、纳音五行、值神黄道黑道。
    // 全部由干支纯算法推得，零依赖、不联网；采用通行简明黄历口径，供日常参考。
    internal static class Almanac
    {
        // 六十甲子纳音表（两甲子一组，组序 = 干支序 / 2）
        private static readonly string[] NayinTable = {
            "海中金", "炉中火", "大林木", "路旁土", "剑锋金", "山头火", "涧下水", "城头土", "白蜡金", "杨柳木",
            "泉中水", "屋上土", "霹雳火", "松柏木", "长流水", "沙中金", "山下火", "平地木", "壁上土", "金箔金",
            "覆灯火", "天河水", "大驿土", "钗钏金", "桑柘木", "大溪水", "沙中土", "天上火", "石榴木", "大海水" };

        private static readonly string[] Officers = { "建", "除", "满", "平", "定", "执", "破", "危", "成", "收", "开", "闭" };

        // 十二建星通行简明宜忌
        private static readonly string[] OfficerYi = {
            "出行 上任 会友 上书 见工",   // 建
            "祭祀 祈福 嫁娶 出行 求医",   // 除
            "祈福 嫁娶 开市 移徙",         // 满
            "修饰垣墙 平治道涂",           // 平
            "祭祀 嫁娶 纳采 订盟",         // 定
            "捕捉 祈福 祭祀 嫁娶",         // 执
            "破屋 坏垣 求医 治病",         // 破
            "祭祀 祈福 安床",             // 危
            "开市 嫁娶 移徙 上任 修造",   // 成
            "纳财 开市 交易 入学",         // 收
            "开业 上任 修造 移徙",         // 开
            "安葬 修坟 筑堤 补垣",         // 闭
        };
        private static readonly string[] OfficerJi = {
            "动土 开仓 嫁娶 造船",         // 建
            "开市 动土 安葬",             // 除
            "上任 求医 安葬",             // 满
            "祈福 嫁娶 开市",             // 平
            "诉讼 出行 移徙",             // 定
            "出行 开市 移徙 安葬",         // 执
            "诸事不宜",                   // 破
            "登高 行船 出行 嫁娶",         // 危
            "诉讼 安葬",                   // 成
            "安葬 出行 破土",             // 收
            "安葬 破土 诉讼",             // 开
            "开市 出行 移徙 诉讼",         // 闭
        };

        // 十二值神（天将）；黄道：青龙 明堂 金匮 天德 玉堂 司命
        private static readonly string[] ZhiShenNames = { "青龙", "明堂", "天刑", "朱雀", "金匮", "天德", "白虎", "玉堂", "天牢", "玄武", "司命", "勾陈" };
        private static readonly bool[] ZhiShenYellow = { true, true, false, false, true, true, false, true, false, false, true, false };
        // 值神起诀：子午月起申、丑未月起戌、寅申月起子、卯酉月起寅、辰戌月起辰、巳亥月起午（下标=月支）
        private static readonly int[] ZhiShenStart = { 8, 10, 0, 2, 4, 6, 8, 10, 0, 2, 4, 6 };
        // 煞方按日支三合组：申子辰→南、巳酉丑→东、寅午戌→北、亥卯未→西（下标=日支%4）
        private static readonly string[] ShaDir = { "南", "东", "北", "西" };

        // 六十甲子序（甲子=0 … 癸亥=59）
        public static int GanZhiIndex(string ganzhi)
        {
            if (ganzhi == null || ganzhi.Length < 2) return -1;
            int s = Array.IndexOf(CalendarData.Stems, ganzhi[0].ToString());
            int b = Array.IndexOf(CalendarData.Branches, ganzhi[1].ToString());
            if (s < 0 || b < 0) return -1;
            for (int k = 0; k < 6; k++) { int i = s + 10 * k; if (i % 12 == b) return i; }
            return -1;
        }

        private static string Gz(int i) { return CalendarData.Stems[i % 10] + CalendarData.Branches[i % 12]; }

        // 纳音五行（如 庚辰 → 白蜡金）
        public static string Nayin(string ganzhiDay)
        {
            int i = GanZhiIndex(ganzhiDay);
            return i < 0 ? null : NayinTable[i / 2];
        }

        // 冲煞（如 甲申 → "冲虎（甲寅）· 煞南"）：冲=地支相隔六位（干支序+30），煞方由日支三合组定
        public static string ChongSha(string ganzhiDay)
        {
            int i = GanZhiIndex(ganzhiDay);
            if (i < 0) return null;
            int c = (i + 30) % 60;
            return "冲" + CalendarData.Animals[c % 12] + "（" + Gz(c) + "）· 煞" + ShaDir[(i % 12) % 4];
        }

        // 十二建星：日支对月支（月建）顺排（如 甲子日 酉月 → 平）
        public static string Officer(string ganzhiDay, string ganzhiMonth)
        {
            int db = Branch(ganzhiDay), mb = Branch(ganzhiMonth);
            if (db < 0 || mb < 0) return null;
            return Officers[Mod(db - mb, 12)];
        }

        public static string Yi(string officer)
        {
            int i = Array.IndexOf(Officers, officer ?? "");
            return i < 0 ? null : OfficerYi[i];
        }

        public static string Ji(string officer)
        {
            int i = Array.IndexOf(Officers, officer ?? "");
            return i < 0 ? null : OfficerJi[i];
        }

        // 值神（十二天将）+ 黄道/黑道（如 甲子日 酉月 → 司命，黄道）
        public static string ZhiShen(string ganzhiDay, string ganzhiMonth, out bool yellow)
        {
            yellow = false;
            int db = Branch(ganzhiDay), mb = Branch(ganzhiMonth);
            if (db < 0 || mb < 0) return null;
            int off = Mod(db - ZhiShenStart[mb], 12);
            yellow = ZhiShenYellow[off];
            return ZhiShenNames[off];
        }

        // ---- 黄历扩充维度（通行口诀，供日常参考，非权威择日）----

        // 喜神方位歌：甲己东北、乙庚西北(乾)、丙辛西南(坤)、丁壬正南(离)、戊癸东南(巽)，按日干
        private static readonly string[] XiShenDir = { "东北", "西北", "西南", "正南", "东南" };
        public static string XiShen(string ganzhiDay)
        {
            int s = Stem(ganzhiDay);
            return s < 0 ? null : XiShenDir[s % 5]; // 甲己/乙庚/丙辛/丁壬/戊癸 同组（模 5 配对）
        }

        // 财神方位歌：甲乙东北、丙丁西南、戊己正北、庚辛正东、壬癸正南，按日干
        private static readonly string[] CaiShenDir = { "东北", "西南", "正北", "正东", "正南" };
        public static string CaiShen(string ganzhiDay)
        {
            int s = Stem(ganzhiDay);
            return s < 0 ? null : CaiShenDir[s / 2];
        }

        // 彭祖百忌：十天干/十二地支各一句
        private static readonly string[] PengZuStems = { "甲不开仓", "乙不栽植", "丙不修灶", "丁不剃头", "戊不受田", "己不破券", "庚不经络", "辛不合酱", "壬不汲水", "癸不词讼" };
        private static readonly string[] PengZuBranches = { "子不问卜", "丑不冠带", "寅不祭祀", "卯不穿井", "辰不哭泣", "巳不远行", "午不苫盖", "未不服药", "申不安床", "酉不会客", "戌不吃犬", "亥不嫁娶" };
        public static string PengZu(string ganzhiDay)
        {
            int s = Stem(ganzhiDay), b = Branch(ganzhiDay);
            if (s < 0 || b < 0) return null;
            return PengZuStems[s] + " · " + PengZuBranches[b];
        }

        // 时柱（五鼠遁）：甲己日起甲子时、乙庚日起丙子时…；23:00-00:59 为子时
        private static readonly int[] HourStemStart = { 0, 2, 4, 6, 8, 0, 2, 4, 6, 8 }; // 甲己→甲、乙庚→丙、丙辛→戊、丁壬→庚、戊癸→壬
        public static string HourPillar(string ganzhiDay, int hour)
        {
            int s = Stem(ganzhiDay);
            if (s < 0 || hour < 0 || hour > 23) return null;
            int branch = (hour + 1) / 2 % 12; // 子=23:00~00:59
            return CalendarData.Stems[(HourStemStart[s] + branch) % 10] + CalendarData.Branches[branch];
        }

        // 时辰名（0-23 点 → 十二时辰）
        public static string HourName(int hour)
        {
            if (hour < 0 || hour > 23) return null;
            return CalendarData.Branches[(hour + 1) / 2 % 12];
        }

        private static int Stem(string ganzhi)
        {
            return ganzhi != null && ganzhi.Length >= 1 ? Array.IndexOf(CalendarData.Stems, ganzhi[0].ToString()) : -1;
        }

        private static int Branch(string ganzhi)
        {
            return ganzhi != null && ganzhi.Length >= 2 ? Array.IndexOf(CalendarData.Branches, ganzhi[1].ToString()) : -1;
        }

        private static int Mod(int x, int m) { x %= m; return x < 0 ? x + m : x; }
    }

    // ============================ 主时区 ============================

    // F3：主时区可指定（默认北京时间），任务栏时钟、日历面板、日程提醒全部跟随。
    // 特殊 Id "Local" = 跟随本机时区（Z2：旧版 settings.ini 兼容别名）；Z1 新增
    // 「跟随系统」勾选（Settings.MainTzFollowSystem）——勾选后固定走 Windows 系统
    // 时区，且运行中被改时区要能察觉（.NET 把 TimeZoneInfo.Local 缓存到进程里，
    // 不 ClearCachedData 永远读到旧值，见 PollSystemZone）。settings.ini 里的 Id
    // 失效（系统升级改名、手改错字等）时回退北京时间，绝不抛异常。结果按 Id 缓存，
    // 设置变更即切换。
    internal static class MainClock
    {
        public const string LocalMarker = "Local";
        private static TimeZoneInfo _zone;
        private static string _requested;
        private static string _systemSig;            // Z2：跟随模式下已采用的系统时区签名
        private static readonly TimeZoneInfo Fallback = SafeFind("China Standard Time") ?? TimeZoneInfo.Utc;

        // Z2：跟随系统 = 新勾选框打开，或旧版 "Local" 别名（兼容已有 settings.ini）。
        // 是否跟随只认这一处（ClockForm.PollSystemZoneFromUi 与 Zone 同源，避免口径不一）
        internal static bool FollowSystem { get { return Settings.MainTzFollowSystem || Settings.MainTzId == LocalMarker; } }

        public static TimeZoneInfo Zone
        {
            get
            {
                string id = FollowSystem ? LocalMarker : Settings.MainTzId;
                if (_zone == null || _requested != id) { _requested = id; _zone = Resolve(id); _systemSig = ZoneSignature(_zone); }
                return _zone;
            }
        }

        // 主时区的当前时间（时钟/面板/提醒统一入口）
        public static DateTime Now { get { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Zone); } }

        // Z2：时区签名——Id/基准偏移/是否夏令时/当前偏移/半年后偏移，任一变化都算
        // "系统时区变了"（供 PollSystemZone 与 --selftest 的 ShouldSwitchZone 判定）
        internal static string ZoneSignature(TimeZoneInfo z)
        {
            if (z == null) return null;
            try
            {
                DateTime now = DateTime.UtcNow;
                return z.Id + "|" + z.BaseUtcOffset + "|" + z.SupportsDaylightSavingTime
                    + "|" + z.GetUtcOffset(now) + "|" + z.GetUtcOffset(now.AddMonths(6));
            }
            catch { return z.Id; }
        }

        // Z2：纯函数判定——缓存签名与最新时区不一致 = 需要切换（任一输入为 null 不切换）
        internal static bool ShouldSwitchZone(string cachedSig, TimeZoneInfo fresh)
        {
            return fresh != null && cachedSig != null && ZoneSignature(fresh) != cachedSig;
        }

        // Z2：跟随模式下轮询系统时区是否被改（UI 定时器 4s 一拍 + WM_TIMECHANGE/
        // WM_SETTINGCHANGE 即时触发）；非跟随模式立即返回 false。检测到变化就换
        // _zone 并返回 true，调用方（ClockForm.PollSystemZoneFromUi）据此刷新界面。
        // 只做引用级读写，UI 线程写与后台线程读 Now 的竞争无害（最坏晚一拍生效）
        public static bool PollSystemZone()
        {
            if (!FollowSystem) return false;
            try
            {
                TimeZoneInfo fresh = ReadSystemZone();
                if (!ShouldSwitchZone(_systemSig, fresh)) return false;
                _systemSig = ZoneSignature(fresh);
                _zone = fresh;
                _requested = LocalMarker;
                return true;
            }
            catch { return false; }
        }

        // Z2：读当前系统时区。.NET 进程内缓存 TimeZoneInfo.Local，Windows 改时区后
        // 必须先 ClearCachedData 才能拿到新值
        private static TimeZoneInfo ReadSystemZone()
        {
            TimeZoneInfo z;
            return TryReadSystemZone(out z) ? z : Fallback;
        }

        private static bool TryReadSystemZone(out TimeZoneInfo z)
        {
            try { TimeZoneInfo.ClearCachedData(); z = TimeZoneInfo.Local; return true; }
            catch { z = null; return false; }
        }

        // Z2：时区展示名——本地化名称 + 当前 UTC 偏移（夏令时期间用夏令时名），
        // 如「太平洋标准时间（UTC-8）」；名称为空或以 @ 开头（MUI 资源串未展开）时回退时区 Id
        internal static string ZoneLabel(TimeZoneInfo z)
        {
            if (z == null) return "";
            string name;
            try { name = z.IsDaylightSavingTime(DateTime.UtcNow) ? z.DaylightName : z.StandardName; }
            catch { name = ""; }
            if (name == null || name.Length == 0 || name[0] == '@') name = z.Id;
            string off = OffsetText(z);
            return off.Length > 0 ? name + "（" + off + "）" : name;
        }

        // Z2：当前系统时区的展示名（设置窗勾选「跟随系统」后的说明文字用）。名称与偏移
        // 必须取自同一个系统时区——不能一处读 Local、一处取 Zone：未跟随时 Zone 是固定
        // 时区，两者不同（读不到系统时区返回空串，由调用方给兜底文案）
        public static string SystemZoneLabel()
        {
            TimeZoneInfo z;
            return TryReadSystemZone(out z) ? ZoneLabel(z) : "";
        }

        // Z2：UTC 偏移文本（含夏令时），如 UTC+8 / UTC-8:30（设置窗下拉项与系统时区
        // 描述共用同一份换算，避免两处口径漂移）；解析失败返回空串
        internal static string OffsetText(TimeZoneInfo z)
        {
            try
            {
                int m = (int)Math.Round(z.GetUtcOffset(DateTime.Now).TotalMinutes);
                string sign = m == 0 ? "±" : (m < 0 ? "-" : "+");
                m = Math.Abs(m);
                return "UTC" + sign + (m % 60 == 0 ? (m / 60).ToString() : (m / 60) + ":" + (m % 60).ToString("00"));
            }
            catch { return ""; }
        }

        // Z2：--selftest 用——清掉时区缓存，后续 Zone 按当前 Settings 重新解析
        internal static void ResetForTest() { _zone = null; _requested = null; _systemSig = null; }

        private static TimeZoneInfo Resolve(string id)
        {
            if (id == LocalMarker) return ReadSystemZone(); // Z2：先清 .NET 缓存再取本机时区
            return SafeFind(id) ?? Fallback;
        }

        private static TimeZoneInfo SafeFind(string id)
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch { return null; }
        }
    }

    // ============================ 本机时间 ============================

    // F2：本机时区与主时区不同时提供本机时间行；一致（时区相同或偏移相同）
    // 返回 Distinct=false，各显示处自动隐藏，避免主时钟与本机行重复显示同样时间。
    internal static class LocalClock
    {
        public static bool Distinct
        {
            get
            {
                try
                {
                    TimeZoneInfo main = MainClock.Zone;
                    if (string.Equals(main.Id, TimeZoneInfo.Local.Id, StringComparison.OrdinalIgnoreCase)) return false;
                    return main.GetUtcOffset(DateTime.UtcNow) != TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow);
                }
                catch { return false; }
            }
        }

        // 面板头部大时间右侧（紧凑）
        public static string ShortText { get { return "本地 " + DateTime.Now.ToString("HH:mm"); } }

        // 悬停提示（完整）
        public static string PanelText { get { return "本地时间 " + DateTime.Now.ToString("HH:mm"); } }

        // 三处显示统一开关：设置开关 + 时区确实不同
        public static bool Enabled { get { return Settings.ShowLocalClock && Distinct; } }
    }

    // ============================ 任务栏停靠几何 ============================

    // 停靠边检测与时钟定位的纯几何函数（--selftest 用合成矩形校验四边）。
    // Windows 10 原生支持上下左右停靠；Windows 11 需 ExplorerPatcher 等工具，
    // 但 Shell_TrayWnd 的窗口矩形在任意停靠下都真实可用，检测即以此为准。
    internal enum DockEdge { Bottom = 0, Top = 1, Left = 2, Right = 3 }

    // C2：任务栏时钟窄槽位的排版形态（与 DockEdge 同级，供 ClockForm 字段/SelfTest 直接引用）。
    // Inline = “时间  星期”一行 + 日期行（现状默认形态）；
    // Stacked = 时间 / 星期 / 日期 三行（优效日历 Win11 专家模式同款思路：槽位窄时
    //   优先保证可读，而不是把两行硬缩小）；
    // NoWeek = 去掉星期、时间 + 日期两行（星期仍在悬停提示与日历面板里）；
    // None = 时间行完全放不下（由 FitToNativeClock 的旧版缩字号兜底接管）。
    internal enum ClockLineMode { None, Inline, Stacked, NoWeek }

    internal static class TaskbarLayout
    {
        // --pretend-dock:left|top|right 调试入口：强制按指定停靠边定位（null=自动检测）
        internal static DockEdge? PretendDock;

        [DllImport("user32.dll")] private static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        // Win10 原生任务栏（build < 22000）时钟不在任务栏最右端——右侧还有“操作中心”
        // 按钮（实测 150% DPI 下整体 80 物理像素 = 64 逻辑像素），右端锚定会盖错目标；
        // Win11 时钟贴右缘，不预留。ExplorerPatcher 的 Win10 式任务栏无此判定也能靠实测纠正。
        // 注意不能直接用 Environment.OSVersion：csc 编译的 exe 无 supportedOS 清单时
        // 兼容性垫片会谎报为 6.2.9200（build 9200），Win11 也被误判成 Win10、错误预留
        // 64px 导致覆盖右移露原生钟（实测 Win11 26200 en-US 必现）——改读注册表真实版本。
        private static readonly bool Win10Style = DetectWin10StyleTaskbar();
        internal static bool Win10StyleTaskbar { get { return Win10Style; } }

        private static bool DetectWin10StyleTaskbar()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    object v = k != null ? k.GetValue("CurrentBuildNumber") : null;
                    int build;
                    if (v != null && int.TryParse(v.ToString(), out build)) return build < 22000;
                }
            }
            catch { }
            return Environment.OSVersion.Version.Build < 22000; // 注册表读不到再退回（可能被垫片谎报）
        }

        // 当前任务栏矩形 + 停靠边；找不到任务栏返回 false（dock 回退 Bottom）
        internal static bool Current(out Rectangle tray, out DockEdge dock)
        {
            tray = Rectangle.Empty;
            dock = PretendDock ?? DockEdge.Bottom;
            IntPtr trayHwnd = FindWindow("Shell_TrayWnd", null);
            if (trayHwnd == IntPtr.Zero) return false;
            RECT tr;
            GetWindowRect(trayHwnd, out tr);
            tray = Rectangle.FromLTRB(tr.Left, tr.Top, tr.Right, tr.Bottom);
            if (PretendDock.HasValue) return true;
            dock = Detect(tray, Screen.PrimaryScreen.Bounds);
            return true;
        }

        // 纯函数：窄条为垂直停靠（左/右），再按贴哪条屏幕边定左右；横条同理分顶底
        public static DockEdge Detect(Rectangle tray, Rectangle screen)
        {
            bool vertical = tray.Width < tray.Height;
            if (vertical)
                return (tray.Left - screen.Left) <= (screen.Right - tray.Right) ? DockEdge.Left : DockEdge.Right;
            return (tray.Top - screen.Top) <= (screen.Bottom - tray.Bottom) ? DockEdge.Top : DockEdge.Bottom;
        }

        // 纯函数：无实测矩形时的系统时钟几何估算。
        // 水平停靠（顶/底）：右端锚定、垂直居中（公式对顶栏天然成立）；win10Style=true 时
        //   先预留时钟右侧的托盘通知带（操作中心按钮），否则整体右偏盖错目标（Win10 实测偏 68px）。
        // 垂直停靠（左/右）：水平居中、底部锚定（系统时钟在侧边栏底部）。
        public static Rectangle GuessClockRect(Rectangle tray, DockEdge dock, bool win10Style)
        {
            float k = Math.Min(tray.Width, tray.Height) / 48f;
            int w = (int)(92 * k), h = (int)(42 * k), m = (int)(10 * k);
            bool horizontal = dock == DockEdge.Bottom || dock == DockEdge.Top;
            int reserve = win10Style && horizontal ? (int)(64 * k) : 0;
            if (!horizontal)
            {
                // 窄栏：估算宽度超过栏宽时收窄并钳在栏内（仅兜底初值，实测结果稍后精调）
                int x = tray.Left + (tray.Width - w) / 2;
                if (w > tray.Width - 4) { w = Math.Max(20, tray.Width - 8); x = tray.Left + 4; }
                return new Rectangle(x, tray.Bottom - m - h, w, h);
            }
            return new Rectangle(tray.Right - reserve - m - w, tray.Top + (tray.Height - h) / 2, w, h);
        }

        // 纯函数：覆盖窗目标位置。水平停靠=右锚+垂直居中（原逻辑，加边钳制）；
        // 垂直停靠=底锚+水平居中；均尽量钳制在任务栏矩形内。
        // Win11 水平停靠且内容比原生钟宽（秒+星期行远宽于原生钟槽位）时不再向左扩——
        // 左邻就是音量/网络等托盘图标，实测压盖后图标只剩残臂（26200 zh-CN）；
        // 改为左缘最多越过原生钟左缘 4px，其余宽度向右扩（盖时钟右侧的通知铃带），
        // 全宽放不下（铃带也不够）时仍回右锚兜底。Win10 时钟右侧是操作中心按钮，
        // 向右扩会盖掉它，维持原右锚行为。
        // rightAnchor>0（Win11 水平停靠）：右缘改用托盘通知区（TrayNotifyWnd）右缘锚定，
        // 不再依赖 r.Right——切虚拟桌面动画期间 UIA 报回的时钟矩形会整体平移（实测约
        // -26px、宽度不变），按 r.Right 定位会把覆盖窗右缘切进原生钟文字中间、原生钟
        // 露出右半截（"18:08"剩"8:08"）。锚点与实测矩形无关 ⇒ 平移不再影响右缘。
        // 仅水平停靠且非 Win10 式任务栏生效（Win10 时钟右侧是操作中心按钮，垂直停靠
        // 时钟贴底端，两者都维持原逻辑）；左缘计算（含"左缘最多越过原生钟左缘 4px"
        // 的左移分支）一律不变。
        public static Rectangle FitTarget(Rectangle r, Rectangle tray, DockEdge dock, int w, int h, bool win10Style, int rightAnchor)
        {
            if (dock == DockEdge.Left || dock == DockEdge.Right)
            {
                int bottom = Math.Min(r.Bottom + 4, tray.Bottom - 1);
                int x = r.X + r.Width / 2 - w / 2;
                x = Math.Max(tray.Left + 1, Math.Min(x, tray.Right - w - 1));
                return new Rectangle(x, bottom - h, w, h);
            }
            int right = (rightAnchor > 0 && !win10Style)
                ? Math.Min(rightAnchor + 6, tray.Right - 1)
                : Math.Min(r.Right + 4, tray.Right - 1);
            int y = r.Top + r.Height / 2 - h / 2;
            y = Math.Max(tray.Top + 1, Math.Min(y, tray.Bottom - h - 1));
            int left = right - w;
            if (!win10Style && w > r.Width + 10 && left < r.Left - 4)
            {
                int shifted = r.Left - 4;
                if (shifted + w <= tray.Right - 2) left = shifted;
            }
            return new Rectangle(left, y, w, h);
        }

        // 纯函数：探测到的时钟矩形是否可信（准入校验）。
        // 背景：Win11 时钟是 XAML 元素，切虚拟桌面动画期间 UIA 报回的 BoundingRectangle
        // 整体平移（实测约 -26px、宽度不变）；该错误矩形一旦被采纳，覆盖窗整体左偏、
        // 右缘切进原生钟文字中间，且错误值会被 4s 的 fitTimer 用缓存反复应用，而下一次
        // 真实重探又被 300s 节流 ⇒ 病态最长持续 5 分钟。故探测结果先过本函数再采纳。
        // 三层判据：
        //   1) 底线：矩形基本落在任务栏内（每边 ±4px 容差）且尺寸不小于 16x8；
        //   2) 几何可信带（相对任务栏）：水平停靠时钟贴右端，垂直停靠时钟贴底端。
        //      fromWin32=true 时跳过本条——Win32 HWND 实测可信，而 ExplorerPatcher 的
        //      Win10 式任务栏在 Win11 上 gap 约 70px，会被几何带误杀；
        //   3) 稳定带（相对上次采纳值）：不得平移。prevTray 与本次任务栏矩形不同 =
        //      任务栏动过（explorer 重启/挪任务栏/DPI），历史值不可比 ⇒ 整条放行。
        public static bool ProbeRectPlausible(Rectangle r, Rectangle tray, DockEdge dock,
            bool win10Style, bool fromWin32, Rectangle prevNative, Rectangle prevTray)
        {
            if (r.IsEmpty || tray.IsEmpty) return false;
            // 1) 底线：矩形基本落在任务栏内 + 最小尺寸
            if (r.Left < tray.Left - 4 || r.Right > tray.Right + 4
                || r.Top < tray.Top - 4 || r.Bottom > tray.Bottom + 4) return false;
            if (r.Width < 16 || r.Height < 8) return false;
            // 任务栏动过（explorer 重启/挪任务栏/DPI 变化）：历史值不可比，整条放行
            if (!prevTray.IsEmpty && prevTray != tray) return true;
            // 2) 几何可信带
            if (!fromWin32)
            {
                float k = Math.Max(0.5f, Math.Min(4f, Math.Min(tray.Width, tray.Height) / 48f));
                bool horizontal = dock == DockEdge.Bottom || dock == DockEdge.Top;
                if (horizontal)
                {
                    int gap = tray.Right - r.Right;
                    if (!win10Style)
                    {
                        if (gap < 0 || gap > 24) return false;
                    }
                    else
                    {
                        if (gap < 30 * k || gap > 130 * k) return false;
                    }
                }
                else
                {
                    int gap = tray.Bottom - r.Bottom;
                    if (gap < 0 || gap > 48 * k) return false;
                }
            }
            // 3) 稳定带：与上次采纳的矩形相比不得平移（两种来源都查）
            if (!prevNative.IsEmpty)
            {
                if (Math.Abs(r.Right - prevNative.Right) > 12) return false;
                if (Math.Abs(r.Bottom - prevNative.Bottom) > 8) return false;
            }
            return true;
        }

        // C2：任务栏时钟窄槽位排版形态的纯决策函数（无任何 UI/全局状态，--selftest 用
        // 合成宽度直接校验）。优先级：Inline > Stacked > NoWeek > None。
        //   showWeek=false：时间行放得下 → Inline（与无星期内联等价），否则 None。
        //   showWeek=true：wInline 一行放得下 → Inline（现状形态，宽槽位永远走这里）；
        //     否则时间/星期/日期各自放得下且三行总高不超预算 → Stacked；
        //     再不行只要时间行放得下 → NoWeek；否则 None。
        // 传 wDate=0 表示日期行已隐藏（_hideDate 的既有判定不改），不参与宽度约束。
        // pad 与 FitToNativeClock 的 Pad 常量同源（阈值留白一致性，见其注释）。
        internal static ClockLineMode PickLineMode(bool showWeek, int wInline, int wTime, int wWeek, int wDate, int maxW, int pad, int stackedHeight, int maxHeight)
        {
            if (!showWeek)
                return wTime + pad <= maxW ? ClockLineMode.Inline : ClockLineMode.None;
            if (wInline + pad <= maxW) return ClockLineMode.Inline;
            if (wTime + pad <= maxW && wWeek + pad <= maxW && wDate + pad <= maxW
                && stackedHeight <= maxHeight) return ClockLineMode.Stacked;
            if (wTime + pad <= maxW) return ClockLineMode.NoWeek;
            return ClockLineMode.None;
        }
    }

    // ============================ 日历面板 ============================

    internal sealed class CalendarPanel : Form
    {
        private static readonly string[] WeekNames = { "一", "二", "三", "四", "五", "六", "日" };
        private static readonly string[] WeekFull = { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" };

        private DateTime _selected;   // 头部展示的日期
        private DateTime _viewMonth;  // 视口顶块对应的月份（吸附完成后与滚动零偏移对齐）
        private readonly Timer _timer = new Timer();
        private float _s = 1f;
        private int _pad, _headerH, _titleH, _weekH, _cellH, _cellW, _footerH;
        private int _offDate, _offInfo; // 头部日期行/农历行距头部顶端的物理偏移（按字体行高算得）
        private Font _fTime, _fDate, _fInfo, _fWeek, _fDay, _fSmall, _fFoot;
        private Font _fIcon;                     // Segoe 图标字体（添加/编辑日程小图标），可能为 null
        private Font _fSection;                  // 小节标题粗体（日程/黄历 + 宜/忌标签）
        private Rectangle _btnToday, _btnAgenda;
        private Rectangle _viewport;             // 滚动视口（月块卡片流区域，mode0 的可见范围）
        private int _viewportH;                  // 视口高（构造时按 DPI 定）
        private int _pickMode;      // 中部层级：0=月块卡片流 1=选月 2=选年（十年区）3=近期日程列表
        private int _pickYear;      // 选月/选年视图浏览的年份
        private int _scrollOffset;               // 滚动像素偏移（块 k 顶部 y = k*STEP - offset；吸附后归零）
        private int _hot = -1;      // 悬停：-1 无 4=回到今天 5=近期日程 10+i=选择器格子 200+i=列表行
        private DateTime _hotDate = DateTime.MinValue; // 月块日格悬停（按日期，滚动后不易错位）
        private DateTime _lastWheel = DateTime.MinValue; // 最近滚轮时间（900ms 内显示月份提示浮层）
        private readonly Timer _anim = new Timer();       // 16ms 吸附动画（仅动画期间开启）
        private int _animFrom, _animTo;                   // 吸附动画起止偏移
        private DateTime _animStart;                      // 吸附动画起始时刻
        private DateTime _todayCache = DateTime.MinValue; // 帧级今天缓存（Now() 每格调用是时区转换）
        private int _wkCol;         // 周数列宽（B2，设置可关）
        private ToolTip _tipPanel;  // 日程/角标悬停提示（B4/N4）
        private DateTime _tipDay = DateTime.MinValue;
        private AgendaEditor _editor; // 日程编辑窗（B4）
        private bool _editOpen;       // 编辑期间面板不因失焦关闭
        private List<AgendaItem> _listItems; // 近期日程列表数据（N2）
        private int _listScroll;             // 列表滚过的行数
        private bool _hasLocal;              // 头部本机时间（F2，本机时区≠主时区才有，画在大时间右侧）
        private int _calW;                   // 月历区宽度（卡片开合前的面板宽）
        private int _calX;                   // 月历区在窗内的 x 偏移（详情卡片开在另一侧时 > 0）
        private bool _cardOpen;              // 日期详情卡片（F1，优效日历式侧弹卡）
        private DateTime _cardDay;
        private int _cardSide = -1;          // 卡片展开方向：-1=左侧（默认） 1=右侧（面板停靠左下时）
        private int _cardW;                  // 卡片宽（Scale 后）
        private Rectangle _cardRect;         // 卡片矩形（窗内坐标；收起时 Empty）
        private Rectangle _btnCardPrev, _btnCardNext, _btnCardClose, _btnCardEdit;
        private int _cardHot;                // 卡片悬停：0无 1=‹ 2=› 3=× 4=编辑日程
        // 日格点击节奏：短时间重复点同一天 = 连点浏览，卡片保持打开不闪收
        // （>650ms 的从容第二次单击才收起）。
        private DateTime _lastGridClick = DateTime.MinValue;
        private DateTime _lastGridClickDay = DateTime.MinValue;

        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        // 配色由 PanelPalette 按主题/强调色生成（C1/C3）
        private PanelPalette P;
        private Color _cText, _cSub, _cRed, _cBlue, _cGood, _cAccent, _cDim,
            _cDimSub, _cSubLunar, _cSelBg, _cHover, _cBtnBg, _cBtnHot,
            _cBorder, _cRestBg, _cRestFg, _cWorkBg, _cWorkFg, _cDot;

        public CalendarPanel()
        {
            Icon = AppIcon.Shared;          // Alt-Tab 处显示品牌图标
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            DoubleBuffered = true;

            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) _s = g.DpiX / 96f;

            // 主题与强调色（C1/C3）——面板每次打开重建，改设置后下次打开即生效
            Settings.Load();
            P = PanelPalette.Load();
            BackColor = P.Back;
            _cText = P.Text; _cSub = P.Sub; _cRed = P.Red; _cBlue = P.Blue; _cGood = P.Good; _cAccent = P.Accent; _cDim = P.Dim;
            _cDimSub = P.DimSub; _cSubLunar = P.SubLunar; _cSelBg = P.SelBg; _cHover = P.Hover;
            _cBtnBg = P.BtnBg; _cBtnHot = P.BtnHot; _cBorder = P.Border; _cDot = P.Dot;
            _cRestBg = P.RestBg; _cRestFg = P.RestFg; _cWorkBg = P.WorkBg; _cWorkFg = P.WorkFg;

            // 字体先行创建：头部三行按字体实际行高排版，固定 y 偏移在换字体/DPI 下会失真
            // （与 kimi-cli 讨论结论：y时间=12，y日期=y时间+H时间+4，y农历=y日期+H日期+2，
            //   头部高=y农历+H农历+6，各间隙为常量、行高用 MeasureText 实测）
            _fTime = new Font("Segoe UI Semibold", 19F);
            _fDate = new Font("Microsoft YaHei UI", 10.5F);
            _fInfo = new Font("Microsoft YaHei UI", 9F);
            _fWeek = new Font("Microsoft YaHei UI", 9.5F);
            _fDay = new Font("Segoe UI", 10.5F, FontStyle.Bold);
            _fSmall = new Font("Microsoft YaHei UI", 8.5F);
            _fFoot = new Font("Microsoft YaHei UI", 9.5F);
            _fIcon = MakeIconFont(10F);
            _fSection = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            int hTime = TextRenderer.MeasureText("00:00:00", _fTime).Height;
            int hDate = TextRenderer.MeasureText("2026年11月4日 星期三", _fDate).Height;
            int hInfo = TextRenderer.MeasureText("农历 九月廿六", _fInfo).Height;
            _offDate = Scale(12) + hTime + Scale(4);
            _offInfo = _offDate + hDate + Scale(2);
            _headerH = _offInfo + hInfo + Scale(6);
            _hasLocal = LocalClock.Enabled; // F2：本机时间画在头部大时间右侧（时区不同才显示）

            _pad = Scale(14); _titleH = Scale(32); _weekH = Scale(28);
            _cellH = Scale(60); _cellW = Scale(58); _footerH = Scale(40);
            _wkCol = Settings.ShowWeekNumbers ? Scale(30) : 0;
            int w = _pad * 2 + _wkCol + _cellW * 7;
            _calW = w; // 月历区宽度
            if (_cardW == 0) _cardW = Scale(236); // 详情卡片宽度（窗内常驻预留；F5 加维度后 212 放不下月相/百忌行）
            int gap = Scale(8);
            int fullW = _calW + gap + _cardW; // 窗口常驻全宽 = 月历 + 透明缝隙 + 卡片
            // 滚动视口：能同时看到当前月块与下月块的开头（月块步进见 ViewportStep()）
            _viewportH = Scale(452);
            int h = _pad + _headerH + _titleH + _viewportH + _footerH + Scale(8);

            Rectangle tray; DockEdge dock;
            TaskbarLayout.Current(out tray, out dock);
            // 目标屏幕先定下来（审查 S08）：有记忆位置就用它所在屏，否则用任务栏屏。
            // 尺寸必须按**最终目标屏**的工作区算——此前按任务栏屏算完尺寸、位置却
            // 移到另一块小屏，结果面板超出那块屏的工作区
            Screen scr;
            if (Settings.PanelX >= 0 && Settings.PanelY >= 0)
                scr = Screen.FromPoint(new Point(Settings.PanelX, Settings.PanelY));
            else
                scr = tray.IsEmpty ? Screen.PrimaryScreen : Screen.FromRectangle(tray);
            // 审查 T16/R12/S08：按目标屏幕工作区同时钳制宽高。
            // 宽度：月历本身是硬核；卡片可收缩到 200 逻辑像素，仍放不下就改为
            // **覆盖式**（卡片盖在月历上，不再并排占宽）——1280×200% 这类小屏
            // 原来 868+16+400=1284 > 可用宽，缩到下限也放不下。
            // 高度：视口可下探到 160 逻辑像素（视口可滚动），面板完整落在工作区内
            Rectangle waPre = scr.WorkingArea;
            int maxW = waPre.Width - Scale(16);
            bool cardOverlay = false;
            if (fullW > maxW)
            {
                int shrink = fullW - maxW;
                int minCard = Scale(200);
                if (_cardW - shrink >= minCard)
                {
                    _cardW -= shrink;
                    fullW = _calW + gap + _cardW;
                }
                else
                {
                    // 收缩到下限仍超宽 → 覆盖式：窗口只留月历宽度，卡片浮在其上
                    cardOverlay = true;
                    fullW = _calW;
                }
            }
            int maxH = waPre.Height - Scale(16);
            if (h > maxH)
            {
                _viewportH = Math.Max(Scale(160), _viewportH - (h - maxH));
                h = _pad + _headerH + _titleH + _viewportH + _footerH + Scale(8);
            }
            Size = new Size(fullW, h);

            // F1：窗口自创建起常驻全尺寸，月历固定占窗内一侧、卡片预留另一侧。
            // 开合只切换透明分区（Region），不改窗口位置/大小——反复 resize/移动
            // 正是此前"单击日期闪烁"的根源（卡片区域反复露底/覆盖）。
            // 关闭时卡片区不在 Region 内：不可见、鼠标点击穿透。
            _cardSide = dock == DockEdge.Left ? 1 : -1; // 卡片朝屏幕中央：左停靠→右侧，其余→左侧
            if (cardOverlay)
            {
                // 覆盖式：卡片与月历同区，打开时浮在月历之上
                _calX = 0;
                _cardRect = new Rectangle(0, 0, _calW, h);
            }
            else if (_cardSide < 0)
            {
                _calX = _cardW + gap;                          // 卡片在左：月历靠右
                _cardRect = new Rectangle(0, 0, _cardW, h);
            }
            else
            {
                _calX = 0;                                      // 卡片在右：月历靠左
                _cardRect = new Rectangle(_calW + gap, 0, _cardW, h);
            }
            Region = new Region(RoundedPath(new Rectangle(_calX, 0, _calW - 1, h - 1), Scale(10)));

            // 月历区锚到时钟所在角（窗口额外带上卡片区宽度，月历可见位置与旧版一致）
            var wa = scr.WorkingArea;
            Point loc;
            if (dock == DockEdge.Top) loc = new Point(wa.Right - fullW - Scale(10), wa.Top + Scale(8));
            else if (dock == DockEdge.Left) loc = new Point(wa.Left + Scale(10), wa.Bottom - h - Scale(8));
            else loc = new Point(wa.Right - fullW - Scale(10), wa.Bottom - h - Scale(8)); // 底/右停靠
            loc.X = Math.Max(wa.Left, Math.Min(loc.X, wa.Right - fullW));
            loc.Y = Math.Max(wa.Top, Math.Min(loc.Y, wa.Bottom - h));
            if (Settings.PanelX >= 0 && Settings.PanelY >= 0)
            {
                // 记忆位置（A8：拖动头部后保存）：钳回该位置所在屏幕的工作区，
                // 屏幕拓扑变化（拔显示器等）时自动收回可见范围。
                // 目标屏 scr 已按该记忆位置选定，尺寸也是按它的工作区算的（审查 S08）
                loc = new Point(
                    Math.Max(wa.Left, Math.Min(Settings.PanelX, wa.Right - fullW)),
                    Math.Max(wa.Top, Math.Min(Settings.PanelY, wa.Bottom - h)));
            }
            Location = loc;

            DateTime now = Now();
            _selected = now.Date;
            _viewMonth = new DateTime(now.Year, now.Month, 1);

            _tipPanel = new ToolTip { InitialDelay = 400, ReshowDelay = 300, ShowAlways = true };

            _timer.Interval = 500;
            _timer.Tick += delegate { Invalidate(); };
            _timer.Start();

            // 滚动吸附动画（仅动画期间开启，见 TickAnim）
            _anim.Interval = 16;
            _anim.Tick += delegate { TickAnim(); };
        }

        private int Scale(int v) { return (int)Math.Round(v * _s); }

        private static DateTime Now()
        {
            return MainClock.Now; // F3：跟随设置里的主时区
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80;  // WS_EX_TOOLWINDOW
                cp.ClassStyle |= 0x20000;
                return cp;
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            CalendarData.ReloadOverrides();
            AgendaStore.Reload(); // 每次打开面板刷新日程/节假日配置
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                if (_cardOpen) { CloseCard(); return; }              // 先收详情卡片（F1）
                if (_pickMode != 0) { _pickMode = 0; Invalidate(); } // 再收起年月选择器，最后关面板
                else Close();
                return;
            }
            if (_pickMode == 3) return; // 列表视图无导航

            // 键盘导航（与主流日历一致）：方向键移日、PgUp/PgDn 翻页、T 回今天、Enter 开卡片
            int dx = 0, dy = 0;
            switch (e.KeyCode)
            {
                case Keys.Left: dx = -1; break;
                case Keys.Right: dx = 1; break;
                case Keys.Up: dy = -1; break;
                case Keys.Down: dy = 1; break;
                case Keys.PageUp: StepMonth(-1); return;
                case Keys.PageDown: StepMonth(1); return;
                case Keys.T: GoToday(); return;
                case Keys.Enter:
                    if (_pickMode == 0 && !_cardOpen) OpenCard(_selected);
                    return;
                default: return;
            }
            DateTime t = _selected.AddDays(dx + dy * 7);
            if (t.Year < 1901 || t.Year > 2100) return;
            _selected = t;
            if (t.Year != _viewMonth.Year || t.Month != _viewMonth.Month)
                EnsureMonthVisible(new DateTime(t.Year, t.Month, 1)); // 视口滚动跟随，不再跳页
            if (_cardOpen) _cardDay = t; // 卡片开着时跟随移动（Esc 逐级收起行为不变）
            Invalidate();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (_editOpen) return; // 日程编辑窗持有焦点时面板保持打开
            Close();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            Point pRaw = e.Location;
            if (_cardOpen && _cardRect.Contains(pRaw)) { CardClick(pRaw); return; } // F1：卡片内点击
            Point p = pRaw; // 月历矩形全部为窗内坐标（含 _calX），命中无需再平移
            if (_btnAgenda.Contains(p)) { ToggleList(); return; } // N2：近期日程
            if (_btnToday.Contains(p)) { GoToday(); return; }
            if (_pickMode == 3)
            {
                // 列表：点条目跳转那天；点空白收起
                Rectangle a = PickArea();
                int row = (p.Y - a.Y - Scale(6)) / Scale(26);
                int idx = row + _listScroll;
                if (row >= 0 && idx >= 0 && idx < _listItems.Count &&
                    p.X >= a.X && p.X <= a.Right && a.Y + Scale(6) + row * Scale(26) + Scale(26) <= a.Bottom + Scale(26))
                {
                    DateTime d = _listItems[idx].Date;
                    _viewMonth = new DateTime(d.Year, d.Month, 1);
                    _scrollOffset = 0; // 跳转月归位视口顶块
                    _selected = d;
                    _pickMode = 0;
                }
                else _pickMode = 0;
                _hot = -1;
                Invalidate();
                return;
            }
            if (_pickMode != 0) { PickClick(p); return; }

            // 月块卡片流：先查块月标题（下钻），再查块内日格
            int k = BlockAt(p.Y);
            if (k >= 0 && _scrollOffset == 0)
            {
                int top = BlockTop(k);
                Rectangle tr = new Rectangle(_calX + _pad, top, _cellW * 7, Scale(22));
                if (tr.Contains(p))
                {
                    DrillTitle(new DateTime(_viewMonth.Year, _viewMonth.Month, 1).AddMonths(k).Year);
                    return;
                }
            }
            DateTime hit;
            if (HitDayCell(p, out hit))
            {
                HandleGridClick(hit);
            }
        }

        // 双击的第二击走 WM_LBUTTONDBLCLK → MouseDown(Clicks=2)，MouseClick 不一定触发，
        // 在此兜底汇入 HandleGridClick；与单击一样只做浏览跟随（幂等，无编辑路径）。
        // 另：头部信息区（大时间/日期/农历行）按下拖动移动面板，位置记忆到 settings.ini（A8）；
        // 标题栏（下钻）与卡片按钮不在拖动区内，点击行为不受影响。
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Point p = e.Location;
            if (e.Clicks < 2)
            {
                Rectangle dragZone = new Rectangle(_calX, 0, _calW, _pad + _headerH);
                if (_pickMode == 0 && dragZone.Contains(p))
                {
                    ReleaseCapture();
                    SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); // WM_NCLBUTTONDOWN + HTCAPTION
                    SavePanelPos(); // 拖动循环结束后落盘
                }
                return;
            }
            DateTime hit;
            if (_pickMode == 0 && HitDayCell(p, out hit))
            {
                HandleGridClick(hit);
            }
        }

        // 视口内点 → 日期（块几何反解：全局 y → 块 k → 块内标题/周头/网格区段）；非日格返回 false
        private bool HitDayCell(Point p, out DateTime d)
        {
            d = DateTime.MinValue;
            if (_pickMode != 0 || !_viewport.Contains(p.X, p.Y)) return false;
            int step = ViewportStep();
            int k = BlockAt(p.Y);
            if (k < 0) return false;
            int top = BlockTop(k);
            int inBlock = p.Y - top;
            int gridY = Scale(22) + Scale(22); // 块内：标题行 + 周头行
            if (inBlock < gridY) return false; // 月标题/周头行
            int relY = inBlock - gridY;
            int row = Math.Max(0, Math.Min(5, relY / _cellH));
            int relX = p.X - (_calX + _pad + _wkCol);
            if (relX < 0 || relX >= _cellW * 7) return false;
            int col = Math.Max(0, Math.Min(6, relX / _cellW));
            DateTime month = _viewMonth.AddMonths(k);
            if (month.Year < 1901 || month.Year > 2100) return false;
            d = GridStart(month).AddDays(row * 7 + col).Date;
            return true;
        }

        // 面板位置记忆：钳进所在屏幕工作区后写入 settings.ini
        private void SavePanelPos()
        {
            Point pt = Location;
            Screen scr = Screen.FromPoint(new Point(pt.X + Width / 2, pt.Y + Height / 2));
            Rectangle wa = scr.WorkingArea;
            Settings.PanelX = Math.Max(wa.Left, Math.Min(pt.X, wa.Right - Width));
            Settings.PanelY = Math.Max(wa.Top, Math.Min(pt.Y, wa.Bottom - Height));
            Settings.Save();
        }

        // 日格点击统一入口（含系统判定为"双击"的第二击）：全部按浏览处理——选中
        // 并让详情卡片跟随。日期格不响应双击编辑（优效日历同款交互）：连点的第一组
        // 两连击与"从容双击编辑"在系统层面不可区分，保留双击必然连点误弹编辑窗；
        // 编辑入口收敛到卡片上的"编辑日程…"按钮，任何点击节奏下都不闪编辑窗。
        private void HandleGridClick(DateTime d)
        {
            bool rapidRepeat = DateTime.Now.Subtract(_lastGridClick).TotalMilliseconds < 650
                && _lastGridClickDay == d;
            _lastGridClick = DateTime.Now;
            _lastGridClickDay = d;
            _selected = d;
            // 点击相邻月的灰显日期：视口自动滚到该日期所属月份，完整呈现那个月
            if (d.Year != _viewMonth.Year || d.Month != _viewMonth.Month)
                EnsureMonthVisible(new DateTime(d.Year, d.Month, 1));
            if (!rapidRepeat && _cardOpen && _cardDay == d) CloseCard();
            else OpenCard(d);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Point pRaw = e.Location;
            if (_cardOpen && _cardRect.Contains(pRaw)) // F1：卡片按钮悬停
            {
                int hotCard = _btnCardPrev.Contains(pRaw) ? 1 : _btnCardNext.Contains(pRaw) ? 2
                    : _btnCardClose.Contains(pRaw) ? 3 : _btnCardEdit.Contains(pRaw) ? 4 : 0;
                if (hotCard != _cardHot) { _cardHot = hotCard; Invalidate(); }
                ClearDayTip();
                Cursor = hotCard > 0 ? Cursors.Hand : Cursors.Default;
                return;
            }
            if (_cardHot != 0) { _cardHot = 0; Invalidate(); }
            int hot = HitHot(pRaw); // 月历矩形为窗内坐标（含 _calX），直接命中
            if (hot != _hot) { _hot = hot; Invalidate(); }
            DateTime hd;
            if (_pickMode == 0 && HitDayCell(pRaw, out hd))
            {
                if (hd != _hotDate) { _hotDate = hd; Invalidate(); }
                UpdateDayTip(hd);
                Cursor = AgendaStore.Has(hd) ? Cursors.Hand : Cursors.Default;
            }
            else
            {
                if (_hotDate != DateTime.MinValue) { _hotDate = DateTime.MinValue; Invalidate(); }
                ClearDayTip();
                Cursor = hot >= 0 ? Cursors.Hand : Cursors.Default;
            }
        }

        // 日格悬停提示（N4 扩展）：日期 + 角标原因（节日名）+ 当天日程
        // 仅在有日程或角标原因不是"周末"时显示，避免每个周末都冒提示
        private void UpdateDayTip(DateTime d)
        {
            if (d == _tipDay) return;
            _tipDay = d;
            CalendarData.DayInfo di = CalendarData.Get(d);
            string reason = CalendarData.BadgeReason(d, di.Badge, di.Festival);
            List<string> agenda = AgendaStore.For(d);
            if (agenda.Count == 0 && (reason == null || reason == "周末"))
            {
                _tipPanel.SetToolTip(this, "");
                return;
            }
            List<string> lines = new List<string>();
            lines.Add(d.ToString("M月d日 ") + WeekNames[((int)d.DayOfWeek + 6) % 7]);
            if (reason != null) lines.Add(reason + (di.Badge == "班" ? "（补班）" : "（休）"));
            foreach (string t in agenda) lines.Add("· " + t);
            _tipPanel.SetToolTip(this, string.Join("\n", lines.ToArray()));
        }

        private void ClearDayTip()
        {
            if (_tipDay == DateTime.MinValue) return;
            _tipDay = DateTime.MinValue;
            _tipPanel.SetToolTip(this, "");
        }

        // B4：双击某天打开日程编辑窗（--agenda-demo 测试入口也会调用）
        public void OpenAgenda(DateTime d)
        {
            if (_editor != null && !_editor.IsDisposed) { _editor.Activate(); return; }
            _editOpen = true;
            ClearDayTip();
            _editor = new AgendaEditor(this, d);
            _editor.Show();
        }

        // 由 AgendaEditor.FormClosed 回调：恢复焦点
        public void EndAgendaEdit()
        {
            _editOpen = false;
            _editor = null;
            try { Activate(); }
            catch { }
        }

        // ---- F1：日期详情卡片（优效日历式侧弹卡）----

        // 打开/刷新某天的详情卡片（--day-detail 视觉入口也会调用）。
        // 观感是月历旁弹出一张独立卡片（透明缝隙分隔）；仍是同一窗口，卡片开合
        // 只切换透明分区，月历位置纹丝不动，焦点/失焦/Esc 行为不变。
        public void OpenCard(DateTime d)
        {
            _cardDay = d;
            _selected = d;
            if (_cardOpen) { Invalidate(); return; }
            _cardOpen = true;
            ApplyCardLayout();
        }

        private void CloseCard()
        {
            if (!_cardOpen) return;
            _cardOpen = false;
            _cardHot = 0;
            ApplyCardLayout();
        }

        // 卡片开合：只切换透明分区（Region）。窗口位置/大小自创建起永不变
        // （构造器已常驻预留卡片区），反复 resize/移动造成的露底闪烁随之根除。
        // 关闭时卡片区不在 Region 内：不可见、点击穿透。
        private void ApplyCardLayout()
        {
            int h = ClientSize.Height;
            using (GraphicsPath p1 = RoundedPath(new Rectangle(_calX, 0, _calW - 1, h - 1), Scale(10)))
            using (GraphicsPath p2 = _cardOpen
                ? RoundedPath(new Rectangle(_cardRect.X, _cardRect.Y, _cardRect.Width - 1, h - 1), Scale(10))
                : null)
            {
                Region r = new Region(p1);
                if (p2 != null) r.Union(p2);
                Region old = Region;
                Region = r;
                if (old != null) old.Dispose();
            }
            Invalidate();
        }

        private void CardClick(Point p)
        {
            if (_btnCardClose.Contains(p)) { CloseCard(); return; }
            if (_btnCardPrev.Contains(p)) { StepCard(-1); return; }
            if (_btnCardNext.Contains(p)) { StepCard(1); return; }
            if (_btnCardEdit.Contains(p)) { OpenAgenda(_cardDay); return; }
            _cardHot = 0; // 点卡片空白不关闭，避免误触
            Invalidate();
        }

        // 卡片 ‹ › 逐日翻看；跨月时视口滚动跟随目标月
        private void StepCard(int dir)
        {
            DateTime t = _cardDay.AddDays(dir);
            if (t.Year < 1901 || t.Year > 2100) return;
            _cardDay = t;
            _selected = t;
            if (t.Year != _viewMonth.Year || t.Month != _viewMonth.Month)
                EnsureMonthVisible(new DateTime(t.Year, t.Month, 1));
            Invalidate();
        }

        // 假期行：当天在假期区间内 = "国庆节 第2天/共8天"；否则距下一个法定/传统节日倒计时
        private string HolidayLine(DateTime d)
        {
            Dictionary<DateTime, string> feed = HolidayFeed.Data;
            if (feed != null && feed.ContainsKey(d) && feed[d] == "休")
            {
                DateTime start = d, end = d;
                while (feed.ContainsKey(start.AddDays(-1)) && feed[start.AddDays(-1)] == "休")
                    start = start.AddDays(-1);
                while (feed.ContainsKey(end.AddDays(1)) && feed[end.AddDays(1)] == "休")
                    end = end.AddDays(1);
                int total = (int)(end - start).TotalDays + 1;
                int nth = (int)(d - start).TotalDays + 1;
                CalendarData.DayInfo si = CalendarData.Get(start);
                string name = CalendarData.BadgeReason(start, "休", si.Festival) ?? "假期";
                return name + " 第" + nth + "天 / 共" + total + "天";
            }
            DateTime hd; string hn;
            if (CalendarData.NextFestival(d, out hd, out hn))
            {
                int cd = (int)(hd - d).TotalDays;
                return cd == 0 ? "今天 " + hn : "距 " + hn + " 还有 " + cd + " 天";
            }
            return null;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hot != -1) { _hot = -1; Invalidate(); }
            if (_hotDate != DateTime.MinValue) { _hotDate = DateTime.MinValue; Invalidate(); }
            if (_cardHot != 0) { _cardHot = 0; Invalidate(); }
            ClearDayTip();
            Cursor = Cursors.Default;
        }

        // 按钮 / 选择器格子 / 列表行 的悬停命中（驱动手型光标与高亮）；日格悬停走 _hotDate（HitDayCell）
        private int HitHot(Point p)
        {
            if (_btnToday.Contains(p)) return 4;
            if (_btnAgenda.Contains(p)) return 5;
            if (_pickMode == 3)
            {
                Rectangle a = PickArea();
                int row = (p.Y - a.Y - Scale(6)) / Scale(26);
                int idx = row + _listScroll;
                if (row >= 0 && idx >= 0 && idx < _listItems.Count && p.X >= a.X && p.X <= a.Right)
                    return 200 + idx;
                return -1;
            }
            if (_pickMode == 0) return -1;
            for (int i = 0; i < 12; i++)
                if (PickCell(i).Contains(p)) return 10 + i;
            return -1;
        }

        // 滚轮：月块流按像素滚动（250ms 无操作吸附月界）；选月视图翻年；选年视图翻十年；列表滚动（下滚=向后）
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_pickMode == 3)
            {
                int rowH = Scale(26);
                int capacity = Math.Max(1, (PickArea().Height - Scale(12)) / rowH);
                _listScroll = Math.Max(0, Math.Min(Math.Max(0, _listItems.Count - capacity),
                    _listScroll + (e.Delta < 0 ? 2 : -2)));
                Invalidate();
                return;
            }
            if (_pickMode == 0)
            {
                // 像素级连续滚动（优效日历式）：不吸附，可停在任意位置；下滚看未来月。
                // 停止后视口顶块渐为「当前月」（标题强调色），滚动中顶部有月份提示浮层
                int step = ViewportStep();
                int target = _scrollOffset + (e.Delta < 0 ? step / 3 : -step / 3);
                if (target != _scrollOffset)
                {
                    BeginScroll(target);
                    NormalizeScroll();
                    _lastWheel = DateTime.Now; // 月份提示浮层显示窗口（900ms）
                    Invalidate();
                }
                return;
            }
            StepMonth(e.Delta < 0 ? 1 : -1);
        }

        // 翻页键 / 选月选年视图共用的步进：mode0 吸附式翻月（动画滚过整块），其余翻年/翻十年
        // （年月限制在农历支持范围 1901–2100 内，越界直接忽略）
        private void StepMonth(int dir)
        {
            if (_pickMode == 3) return; // 列表视图无翻页
            if (_pickMode == 0)
            {
                DateTime t = _viewMonth.AddMonths(dir);
                if (t.Year < 1901 || t.Year > 2100) return;
                EnsureMonthVisible(t);
            }
            else
            {
                int y = _pickYear + dir * (_pickMode == 2 ? 10 : 1);
                if (y < 1901 || y > 2100) return;
                _pickYear = y;
            }
            Invalidate();
        }

        // 点月块标题逐级切换：月历 → 选月 → 选年 → 返回选月
        // （Windows 自带日历 / WinUI CalendarView / v-calendar 等主流日历的通用做法：
        //   标题即当前层级名，点击上钻；从上层选中一项则下钻返回）
        private void DrillTitle(int year)
        {
            if (_pickMode == 0) { _pickMode = 1; _pickYear = year; }
            else _pickMode = _pickMode == 1 ? 2 : 1;
            _hot = -1;
            _hotDate = DateTime.MinValue;
            Invalidate();
        }

        // 底部"近期日程"按钮（N2）：在月历与列表视图间切换（--list-demo 也会调用）
        public void ToggleList()
        {
            if (_pickMode == 3) _pickMode = 0;
            else
            {
                _pickMode = 3;
                _listItems = AgendaStore.Upcoming(Now().Date, 14);
                _listScroll = 0;
            }
            _hot = -1;
            _hotDate = DateTime.MinValue;
            Invalidate();
        }

        // 年月选择器视觉/测试入口（--picker-demo）：直接进入选月视图
        public void OpenPickerDemo()
        {
            _pickMode = 1;
            _pickYear = _viewMonth.Year;
            _hot = -1;
            Invalidate();
        }

        // 点击选择器格子以外（头部/底部/缝隙）视为放弃选择，收起回月历
        private void PickClick(Point p)
        {
            for (int i = 0; i < 12; i++)
            {
                if (!PickCell(i).Contains(p)) continue;
                if (_pickMode == 1)
                {
                    _viewMonth = new DateTime(_pickYear, i + 1, 1);
                    _scrollOffset = 0; // 选定月归位视口顶块
                    _pickMode = 0;
                }
                else
                {
                    int y = DecadeStart() - 1 + i;
                    if (y < 1901 || y > 2100) return; // 农历支持范围外不响应
                    _pickYear = y; _pickMode = 1;
                }
                _hot = -1;
                Invalidate();
                return;
            }
            _pickMode = 0; _hot = -1; Invalidate();
        }

        private DateTime GridStart()
        {
            return GridStart(_viewMonth);
        }

        // 某月块的网格首格（该月 1 号回退到最近周一，周一起始）
        private static DateTime GridStart(DateTime month)
        {
            DateTime first = new DateTime(month.Year, month.Month, 1);
            return first.AddDays(-(((int)first.DayOfWeek + 6) % 7));
        }

        // ---- 多月滚动卡片流几何（优效日历式：每月一块，块间间隔，滚轮滚动+吸附） ----

        // 单块步进：月标题行 + 周头行 + 6 行网格 + 块间间隔（与 DrawBlock 的布局严格一致）
        private int ViewportStep() { return Scale(22) + Scale(22) + _cellH * 6 + Scale(12); }

        // 块 k（月份 = _viewMonth.AddMonths(k)）顶部在窗内的 y
        private int BlockTop(int k) { return _viewport.Y + k * ViewportStep() - _scrollOffset; }

        // 窗口 y → (块 k, 块内 y)；找不到（视口外）返回 k=-1
        private int BlockAt(int winY)
        {
            int step = ViewportStep();
            for (int k = -2; k <= 2; k++)
            {
                int top = BlockTop(k);
                if (winY >= top && winY < top + step - Scale(12)) return k;
            }
            return -1;
        }

        // 开始滚动（清除悬停与 tooltip：内容在动，悬停必然失准）
        private void BeginScroll(int newOffset)
        {
            if (newOffset == _scrollOffset) return;
            _scrollOffset = newOffset;
            _hotDate = DateTime.MinValue;
            _hot = -1;
            ClearDayTip();
            Invalidate();
        }

        // 16ms 动画循环：只服务 EnsureMonthVisible 的对齐动画（键盘/卡片跨月的定向滚动）。
        // 滚轮滚动不吸附——优效日历式：可停在任意位置，月份归属由 NormalizeScroll 随滚动归一
        private void TickAnim()
        {
            if (_animFrom == _animTo) { StopAnim(); return; }
            double t = (DateTime.Now - _animStart).TotalMilliseconds / 140.0;
            if (t >= 1)
            {
                _scrollOffset = _animTo;
                NormalizeScroll();
                StopAnim();
                Invalidate();
                return;
            }
            double ease = 1 - (1 - t) * (1 - t) * (1 - t); // easeOutCubic
            _scrollOffset = _animFrom + (int)Math.Round((_animTo - _animFrom) * ease);
            Invalidate();
        }

        private void StopAnim()
        {
            _anim.Stop();
            _animFrom = _animTo = 0;
        }

        // 把偏移归一到 ±半块 段内：跨过半块就把对应月并入 _viewMonth（视口中线附近的块）。
        // 滚动可停在任意位置（优效日历式，不强制吸附），_viewMonth 始终等于「当前月」
        // （月标题强调色/提示浮层/选月器/GoToday/EnsureMonthVisible 语义稳定）。
        // 用 Round 而非 Floor：滚轮步进是 step/3 整除值，3 格累计 414≠416，Floor 永远差 2px 不归一
        private void NormalizeScroll()
        {
            int step = ViewportStep();
            int n = (int)Math.Round((double)_scrollOffset / step);
            if (n == 0) return;
            DateTime t = _viewMonth.AddMonths(n);
            if (t.Year >= 1901 && t.Year <= 2100)
            {
                _viewMonth = t;
                _scrollOffset -= n * step;
            }
            else
            {
                _scrollOffset = 0; // 顶到农历支持边界（滚轮入口已钳制，正常到不了这里）
            }
        }

        // 让目标月份滚动到视口顶（键盘跨月/卡片跨月/列表跳转联动），动画滑入后归一
        private void EnsureMonthVisible(DateTime month)
        {
            NormalizeScroll(); // 先归一段内偏移，diff 才是准确的块数
            int diff = (month.Year - _viewMonth.Year) * 12 + month.Month - _viewMonth.Month;
            if (diff == 0)
            {
                if (_scrollOffset != 0) { _animFrom = _scrollOffset; _animTo = 0; _animStart = DateTime.Now; _anim.Start(); }
                return;
            }
            _animFrom = _scrollOffset;
            _animTo = diff * ViewportStep();
            _animStart = DateTime.Now;
            _anim.Start();
        }

        // ---- 年月选择视图几何（与 DrawPickCell 的绘制严格一致）----

        // 格子区 = 整个滚动视口（多月卡片流的可见范围；选择器/列表覆盖它）。
        // 窗内坐标含 _calX（详情卡片开着时月历区整体右移，F1）
        private Rectangle PickArea()
        {
            return new Rectangle(_calX + _pad + _wkCol, _viewport.Y, _cellW * 7, _viewportH);
        }

        // 12 个格子（4 列 × 3 行）：选月视图=1~12月；选年视图=十年区前一年~后一年（两端灰显）
        private Rectangle PickCell(int i)
        {
            Rectangle a = PickArea();
            int cw = a.Width / 4, ch = a.Height / 3;
            return new Rectangle(a.X + cw * (i % 4), a.Y + ch * (i / 4), cw, ch);
        }

        private int DecadeStart() { return _pickYear - _pickYear % 10; }

        private void GoToday()
        {
            DateTime n = Now().Date;
            _selected = n;
            DateTime m = new DateTime(n.Year, n.Month, 1);
            _pickMode = 0;
            StopAnim(); // 复位任何滚动状态后再对齐今天所在月
            _viewMonth = m;
            _scrollOffset = 0;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = _calW; // 月历区宽度（详情卡片开着时窗体更宽，月历坐标整体平移 _calX）

            // F1：月历与卡片各自画圆角边框，中间是透明缝隙（Region 已抠空）。
            // 注意：TextRenderer(GDI) 不吃 GDI+ 世界变换，所以月历内容一律用
            // "构造矩形时直接 + _calX" 的窗内坐标，不用 TranslateTransform。
            using (Pen pen = new Pen(P.Border))
            {
                g.DrawPath(pen, RoundedPath(new Rectangle(_calX, 0, w - 1, ClientSize.Height - 1), Scale(10)));
                if (_cardOpen)
                    g.DrawPath(pen, RoundedPath(
                        new Rectangle(_cardRect.X, _cardRect.Y, _cardRect.Width - 1, ClientSize.Height - 1), Scale(10)));
            }

            // 头部：中国时间（右侧附本机时间，F2）+ 选中日期 + 农历干支（行距按字体行高排布）
            CalendarData.DayInfo di = CalendarData.Get(_selected);
            int x = _calX + _pad, y = _pad;
            string timeText = Now().ToString("HH:mm:ss");
            TextRenderer.DrawText(g, timeText, _fTime, new Point(x, y + Scale(12)), _cText);
            if (_hasLocal)
            {
                // 本机时间贴在大时间右下角（底部基线对齐），小字弱化不抢焦点
                Size tsz = TextRenderer.MeasureText(timeText, _fTime);
                string localText = LocalClock.ShortText; // "本机 HH:mm"
                Size lsz = TextRenderer.MeasureText(localText, _fInfo);
                int lx = x + tsz.Width + Scale(10);
                int ly = y + Scale(12) + tsz.Height - lsz.Height - Scale(1);
                TextRenderer.DrawText(g, localText, _fInfo, new Point(lx, ly), _cSubLunar);
            }
            string dateLine = _selected.ToString("yyyy年M月d日 ") + WeekFull[(int)_selected.DayOfWeek]
                + (_selected == Now().Date ? "　今天" : "");
            TextRenderer.DrawText(g, dateLine, _fDate, new Point(x, y + _offDate), _cText);
            string infoLine = "农历 " + di.LunarFullText + " · " + di.GanZhiYear + di.Animal + "年 · "
                + di.GanZhiMonth + "月 · " + di.GanZhiDay + "日";
            if (_selected == Now().Date)
            {
                string hp = Almanac.HourPillar(di.GanZhiDay, Now().Hour); // 查看今天时附当前时柱
                if (hp != null) infoLine += " · " + hp + "时";
            }
            if (di.Badge != null) infoLine += "　" + di.Badge;
            TextRenderer.DrawText(g, infoLine, _fInfo, new Point(x, y + _offInfo), _cSub);

            // 中部：mode0 = 多月滚动卡片流（每月一块：月标题 + 周头 + 网格，块间间隔，
            //   滚轮滚动 + 吸附对齐月界）；mode1/2 = 年月选择视图；mode3 = 近期日程列表。
            // 选择器/列表覆盖整个视口（矩形均为窗内坐标，含 _calX）
            int vy = _pad + _headerH + _titleH;
            _viewport = new Rectangle(_calX, vy, _calW, _viewportH);
            if (_pickMode == 0)
            {
                _todayCache = Now().Date; // 帧级缓存：DrawCell 每格比今天，Now() 是时区转换
                g.SetClip(new Rectangle(_calX, vy, _calW, _viewportH + 1)); // GDI+ 元素裁剪（文字由格级判断兜底）
                int step = ViewportStep();
                for (int k = -2; k <= 2; k++)
                {
                    int top = BlockTop(k);
                    if (top + step <= vy || top >= vy + _viewportH) continue; // 块不在视口内
                    DrawBlock(g, k, top);
                }
                g.ResetClip();
                // 月份提示浮层（优效日历同款）：滚动中/刚停下时提示视口顶块月份，帮助定位
                if ((DateTime.Now - _lastWheel).TotalMilliseconds < 900 && _scrollOffset >= 0)
                {
                    string tip = _viewMonth.ToString("yyyy年M月");
                    Size tsz = TextRenderer.MeasureText(tip, _fSection);
                    int pw = tsz.Width + Scale(30), ph = Scale(32);
                    int px = _viewport.X + (_viewport.Width - pw) / 2, py = vy + Scale(10);
                    Color bg = P.Dark ? Color.FromArgb(235, 235, 235) : Color.FromArgb(72, 72, 72);
                    Color fg = P.Dark ? Color.FromArgb(38, 38, 38) : Color.White;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (SolidBrush b = new SolidBrush(bg))
                        g.FillPath(b, UiDraw.RoundedPath(new Rectangle(px, py, pw, ph), ph / 2));
                    TextRenderer.DrawText(g, tip, _fSection, new Rectangle(px, py, pw, ph), fg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }
            else
            {
                DrawPicker(g);
            }

            // 底部：近期日程（N2） + 回到今天
            int fy = _viewport.Bottom + Scale(6);
            _btnAgenda = new Rectangle(_calX + _pad, fy, Scale(84), Scale(28));
            _btnToday = new Rectangle(_calX + w - _pad - Scale(80), fy, Scale(80), Scale(28));
            DrawMiniButton(g, _btnAgenda, "近期日程", _hot == 5);
            DrawMiniButton(g, _btnToday, "回到今天", _hot == 4);

            if (_cardOpen) DrawCard(g); // F1：详情卡片（窗内坐标）
        }

        // F1：日期详情卡片主体。头部已有 时间/日期/农历干支，卡片不重复，内容：
        // 大字日期、节日/节气、休班原因、假期区间/倒计时、当天日程（可编辑）、
        // 黄历（宜忌/冲煞/纳音/建星/值神）、年度进度（第几周/第几天/进度%）
        private void DrawCard(Graphics g)
        {
            DateTime d = _cardDay;
            CalendarData.DayInfo di = CalendarData.Get(d);
            int x = _cardRect.X, cw = _cardRect.Width;
            int pad = Scale(14);
            int rx = x + pad, rw = cw - pad * 2;
            int y = _cardRect.Y + pad;
            // 溢出保护：日程/宜忌折行叠加时内容可能超过卡片高度（窗体全高），
            // 裁剪到卡片矩形内，避免画到月历区/透明缝隙上
            g.SetClip(_cardRect);

            // 右上角：‹ › ×（逐日翻看 / 关闭）
            _btnCardClose = new Rectangle(x + cw - Scale(26), _cardRect.Y + Scale(4), Scale(22), Scale(22));
            _btnCardNext = new Rectangle(_btnCardClose.Left - Scale(26), _btnCardClose.Y, Scale(22), Scale(22));
            _btnCardPrev = new Rectangle(_btnCardNext.Left - Scale(26), _btnCardClose.Y, Scale(22), Scale(22));
            DrawGlyphButton(g, _btnCardPrev, "‹", _cardHot == 1);
            DrawGlyphButton(g, _btnCardNext, "›", _cardHot == 2);
            DrawGlyphButton(g, _btnCardClose, "×", _cardHot == 3);

            // 大字日期（日 + 月 + 星期）；查看今天时大数字用强调色，与其他日期区分
            // 注：雅黑 10.5pt 行高≈18.5px，旧矩形高 18/16px 会把 CJK 最底一笔裁掉（"三"变"二"），已加高矩形
            y += Scale(4);
            bool cardToday = d.Date == Now().Date;
            TextRenderer.DrawText(g, d.Day.ToString(), _fTime, new Rectangle(rx, y, Scale(52), Scale(38)),
                cardToday ? _cAccent : _cText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, d.ToString("M月"), _fDate,
                new Rectangle(rx + Scale(58), y + Scale(3), rw - Scale(58), Scale(19)),
                _cText, TextFormatFlags.Left | TextFormatFlags.Top);
            TextRenderer.DrawText(g, WeekFull[(int)d.DayOfWeek], _fDate,
                new Rectangle(rx + Scale(58), y + Scale(23), rw - Scale(58), Scale(21)),
                _cSub, TextFormatFlags.Left | TextFormatFlags.Top);
            y += Scale(46);

            // 农历 + 生肖年 + 月相
            TextRenderer.DrawText(g, "农历 " + di.LunarFullText + " · " + di.GanZhiYear + di.Animal + "年 · " + CalendarData.MoonPhase(d), _fInfo,
                new Rectangle(rx, y, rw, Scale(16)), _cSub,
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            y += Scale(21);

            // 节日 / 节气
            if (di.Festival != null || di.TermName != null)
            {
                bool isFest = di.Festival != null;
                TextRenderer.DrawText(g, isFest ? di.Festival : di.TermName, _fInfo,
                    new Rectangle(rx, y, rw, Scale(16)), isFest ? _cRed : _cBlue,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                y += Scale(21);
            }

            // 应季：数九/三伏（冬夏）或七十二候物候（全年）
            string season = CalendarData.SanFu(d) ?? CalendarData.ShuJiu(d);
            string hou = CalendarData.Hou(d);
            string seasonal = season != null ? (hou != null ? season + " · " + hou : season)
                : hou != null ? "物候 · " + hou : null;
            if (seasonal != null)
            {
                TextRenderer.DrawText(g, seasonal, _fInfo,
                    new Rectangle(rx, y, rw, Scale(16)), _cBlue,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                y += Scale(21);
            }

            // 休/班原因（"周末"这类日常角标不占行）
            string reason = CalendarData.BadgeReason(d, di.Badge, di.Festival);
            if (reason != null && reason != "周末")
            {
                bool work = di.Badge == "班";
                TextRenderer.DrawText(g, reason + (work ? "（补班）" : "（休）"), _fInfo,
                    new Rectangle(rx, y, rw, Scale(16)), work ? _cWorkFg : _cRestFg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                y += Scale(21);
            }

            // 假期区间 / 倒计时：胶囊徽章（强调色浅底），头部信息区与正文区的视觉分界
            string hol = HolidayLine(d);
            if (hol != null)
            {
                y += DrawPill(g, hol, y, rx, rw, _cAccent);
            }

            // 倒数日胶囊（最近一个未到的倒数日；仅查看今天时显示，避免污染逐日翻看）
            if (cardToday)
            {
                AgendaItem cd = AgendaStore.NextCountdown(Now().Date);
                if (cd != null)
                {
                    int n = (int)(cd.Date - Now().Date).TotalDays;
                    y += DrawPill(g, n == 0 ? "今天 " + cd.Text : "距 " + cd.Text + " 还有 " + n + " 天",
                        y, rx, rw, _cAccent);
                }
            }

            DrawSep(g, rx, y, rw);
            y += Scale(11);

            // 当天日程（最多 6 行，超出折叠）
            y += DrawSectionTitle(g, "日程", y, rx, rw);
            List<AgendaItem> items = AgendaStore.On(d);
            if (items.Count == 0)
            {
                TextRenderer.DrawText(g, "暂无日程，点下方按钮添加", _fSmall,
                    new Rectangle(rx, y, rw, Scale(15)), _cSubLunar,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                y += Scale(21);
            }
            else
            {
                int shown = 0;
                foreach (AgendaItem it in items)
                {
                    if (shown >= 6)
                    {
                        TextRenderer.DrawText(g, "… 共 " + items.Count + " 项", _fSmall,
                            new Rectangle(rx, y, rw, Scale(15)), _cSub,
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                        y += Scale(20);
                        break;
                    }
                    string row = (it.Time != null ? it.Time + " " : "") + it.Text;
                    TextRenderer.DrawText(g, "· " + row, _fWeek, new Rectangle(rx, y, rw, Scale(18)),
                        _cText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                    y += Scale(22);
                    shown++;
                }
            }
            // 添加/编辑日程：轻量"图标+文字"链接式按钮（悬停补圆角底），替代笨重的灰底块
            bool emptyAgenda = items.Count == 0;
            string btnText = emptyAgenda ? "添加日程" : "编辑日程";
            string btnGlyph = emptyAgenda ? "\uE710" : "\uE70F";   // MDL2：加号 / 铅笔
            Size btnTsz = TextRenderer.MeasureText(g, btnText, _fInfo);
            int btnH = Scale(24), glyphW = Scale(16), btnPad = Scale(7);
            _btnCardEdit = new Rectangle(rx, y, btnPad + glyphW + Scale(3) + btnTsz.Width + btnPad, btnH);
            if (_cardHot == 4) FillHover(g, _btnCardEdit);
            if (_fIcon != null)
                TextRenderer.DrawText(g, btnGlyph, _fIcon,
                    new Rectangle(rx + btnPad, y, glyphW, btnH), _cAccent,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            else
                TextRenderer.DrawText(g, "+", _fWeek,
                    new Rectangle(rx + btnPad, y, glyphW, btnH), _cAccent,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, btnText, _fInfo,
                new Rectangle(rx + btnPad + glyphW + Scale(3), y, btnTsz.Width, btnH), _cAccent,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            y += Scale(34);
            DrawSep(g, rx, y, rw);
            y += Scale(11);

            // 黄历
            y += DrawSectionTitle(g, "黄历", y, rx, rw);
            string officer = Almanac.Officer(di.GanZhiDay, di.GanZhiMonth);
            y += DrawAlmanacRow(g, "宜", PanelPalette.Blend(P.Back, P.Good, 0.12f), _cGood,
                Almanac.Yi(officer), y, rx, rw);
            y += DrawAlmanacRow(g, "忌", PanelPalette.Blend(P.Back, P.Red, 0.09f), _cRed,
                Almanac.Ji(officer), y, rx, rw);
            TextRenderer.DrawText(g, Almanac.ChongSha(di.GanZhiDay) + " · " + CalendarData.Xiu(d), _fInfo,
                new Rectangle(rx, y, rw, Scale(16)), _cSub,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            y += Scale(21);
            bool yellow;
            string zs = Almanac.ZhiShen(di.GanZhiDay, di.GanZhiMonth, out yellow);
            TextRenderer.DrawText(g, Almanac.Nayin(di.GanZhiDay) + " · " + officer + "日 · " + zs + (yellow ? "（黄道）" : "（黑道）"),
                _fInfo, new Rectangle(rx, y, rw, Scale(16)), _cSub,
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            y += Scale(21);
            // 吉神方位 + 彭祖百忌（F5）
            string xi = Almanac.XiShen(di.GanZhiDay), cai = Almanac.CaiShen(di.GanZhiDay), pz = Almanac.PengZu(di.GanZhiDay);
            if (xi != null && cai != null)
            {
                TextRenderer.DrawText(g, "喜神 " + xi + " · 财神 " + cai, _fInfo,
                    new Rectangle(rx, y, rw, Scale(16)), _cSub,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
                y += Scale(21);
            }
            if (pz != null)
            {
                TextRenderer.DrawText(g, "百忌 " + pz, _fInfo,
                    new Rectangle(rx, y, rw, Scale(16)), _cSubLunar,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
                y += Scale(21);
            }

            // 每日一言（古典名句，按日期轮换；长句折两行）
            string quote = CalendarData.DailyQuote(d);
            if (quote != null)
            {
                bool qWrap = TextRenderer.MeasureText(g, quote, _fInfo).Width > rw;
                TextRenderer.DrawText(g, quote, _fInfo,
                    new Rectangle(rx, y, rw, qWrap ? Scale(34) : Scale(16)), _cSubLunar,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
                y += qWrap ? Scale(38) : Scale(21);
            }
            DrawSep(g, rx, y, rw);
            y += Scale(11);

            // 底部进度区：内嵌浅色圆角底，把年度/今日两条进度聚合成独立信息区
            // （溢出保护：内容极端拥挤时宁可整块不画，也不画出卡片下沿）
            if (y > ClientSize.Height - Scale(96)) return;
            Rectangle foot = new Rectangle(rx - Scale(7), y - Scale(6), rw + Scale(14), cardToday ? Scale(78) : Scale(40));
            using (SolidBrush b = new SolidBrush(PanelPalette.Blend(P.Back, P.Text, 0.05f)))
                g.FillPath(b, RoundedPath(foot, Scale(8)));
            y += Scale(5);

            // 年度进度（左：周/天，右：百分比，下：细进度条——优效日历同款信息，避免长文案被省略号截断）
            int daysInYear = DateTime.IsLeapYear(d.Year) ? 366 : 365;
            int pct = (int)Math.Round(d.DayOfYear * 100.0 / daysInYear);
            TextRenderer.DrawText(g, "第" + CalendarData.IsoWeek(d) + "周 · 第" + d.DayOfYear + "天", _fSmall,
                new Rectangle(rx, y, rw - Scale(84), Scale(15)), _cSubLunar,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, "年进度 " + pct + "%", _fSmall,
                new Rectangle(rx + rw - Scale(84), y, Scale(84), Scale(15)), _cAccent,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            y += Scale(19);
            Rectangle track = new Rectangle(rx, y, rw, Scale(4));
            using (SolidBrush tb = new SolidBrush(_cBorder))
                g.FillPath(tb, RoundedPath(track, Scale(2)));
            int fillW = Math.Max(Scale(4), (int)Math.Round(rw * (double)pct / 100.0));
            Rectangle fillR = new Rectangle(rx, y, fillW, Scale(4));
            using (SolidBrush fb = new SolidBrush(_cAccent))
                g.FillPath(fb, RoundedPath(fillR, Scale(2)));

            // 今日时间进度（仅查看今天时显示）：已过/剩余 HH:mm + 细进度条（蓝色区分年度条）
            if (d.Date == Now().Date)
            {
                y += Scale(14);
                TimeSpan gone = Now() - d.Date;
                double frac = Math.Max(0.0, Math.Min(1.0, gone.TotalDays));
                TimeSpan left = TimeSpan.FromDays(1) - gone;
                if (left < TimeSpan.Zero) left = TimeSpan.Zero;
                TextRenderer.DrawText(g, "今日已过 " + gone.ToString(@"hh\:mm"), _fSmall,
                    new Rectangle(rx, y, rw - Scale(84), Scale(15)), _cSubLunar,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, "剩余 " + left.ToString(@"hh\:mm"), _fSmall,
                    new Rectangle(rx + rw - Scale(84), y, Scale(84), Scale(15)), _cBlue,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                y += Scale(19);
                Rectangle dtrack = new Rectangle(rx, y, rw, Scale(4));
                using (SolidBrush tb = new SolidBrush(_cBorder))
                    g.FillPath(tb, RoundedPath(dtrack, Scale(2)));
                int dfillW = Math.Max(Scale(4), (int)Math.Round(rw * frac));
                Rectangle dfillR = new Rectangle(rx, y, dfillW, Scale(4));
                using (SolidBrush fb = new SolidBrush(_cBlue))
                    g.FillPath(fb, RoundedPath(dfillR, Scale(2)));
            }
            g.ResetClip();
        }

        // 卡片小图标字体：优先 Win11 的 Segoe Fluent Icons，回退 Win10 的 Segoe MDL2 Assets；都没有返回 null（画"+"代替）
        private static Font MakeIconFont(float pt)
        {
            foreach (string name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
            {
                try { return new Font(new FontFamily(name), pt); }
                catch { }
            }
            return null;
        }

        // 黄历宜/忌行：彩色小标签（chip）+ 中性色条目；条目放不下自动折两行带省略号，返回实际占用高度
        private int DrawAlmanacRow(Graphics g, string label, Color chipBg, Color chipFg, string items, int y, int rx, int rw)
        {
            int chipW = Scale(18), chipH = Scale(15), gap = Scale(7);
            int itemsX = rx + chipW + gap;
            int itemsW = rw - chipW - gap;
            bool wrap = TextRenderer.MeasureText(g, items, _fInfo).Width > itemsW;
            Rectangle chip = new Rectangle(rx, y + Scale(1), chipW, chipH);
            using (SolidBrush b = new SolidBrush(chipBg))
                g.FillPath(b, RoundedPath(chip, Scale(4)));
            TextRenderer.DrawText(g, label, _fSection, chip, chipFg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (!wrap)
            {
                TextRenderer.DrawText(g, items, _fInfo, new Rectangle(itemsX, y, itemsW, Scale(17)), _cText,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                return Scale(21);
            }
            TextRenderer.DrawText(g, items, _fInfo, new Rectangle(itemsX, y, itemsW, Scale(36)), _cText,
                TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
            return Scale(38);
        }

        // 小节标题：强调色竖条 + 粗体标题 + 右侧延伸细线（信息区视觉锚点），返回行高
        private int DrawSectionTitle(Graphics g, string text, int y, int rx, int rw)
        {
            Rectangle tick = new Rectangle(rx, y + Scale(3), Scale(3), Scale(11));
            using (SolidBrush b = new SolidBrush(_cAccent))
                g.FillPath(b, RoundedPath(tick, Scale(1)));
            Size ts = TextRenderer.MeasureText(g, text, _fSection);
            TextRenderer.DrawText(g, text, _fSection, new Rectangle(rx + Scale(9), y, ts.Width + Scale(4), Scale(17)), _cText,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            int lineX = rx + Scale(9) + ts.Width + Scale(9);
            if (lineX < rx + rw - Scale(2))
                using (Pen p = new Pen(_cBorder))
                    g.DrawLine(p, lineX, y + Scale(8), rx + rw, y + Scale(8));
            return Scale(22);
        }

        private void DrawSep(Graphics g, int x, int y, int w)
        {
            using (Pen p = new Pen(_cBorder))
                g.DrawLine(p, x, y + Scale(3), x + w, y + Scale(3));
        }

        // 胶囊徽章（强调色浅底）：假期区间/倒数日共用，返回占用高度（26 或 0=画不下）
        private int DrawPill(Graphics g, string text, int y, int rx, int rw, Color fg)
        {
            if (text == null) return 0;
            Size hz = TextRenderer.MeasureText(g, text, _fInfo);
            if (hz.Width > rw) return 0; // 超宽不画（防挤压/溢出）
            Rectangle pill = new Rectangle(rx, y + Scale(1), hz.Width + Scale(16), Scale(19));
            using (SolidBrush b = new SolidBrush(_cSelBg))
                g.FillPath(b, RoundedPath(pill, pill.Height / 2 - 1));
            TextRenderer.DrawText(g, text, _fInfo, pill, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            return Scale(26);
        }

        // 年月选择视图：选月=当年 12 个月；选年=十年区 12 年（层级名在顶部标题栏）
        private void DrawPicker(Graphics g)
        {
            if (_pickMode == 3) { DrawAgendaList(g); return; } // N2：近期日程列表
            for (int i = 0; i < 12; i++) DrawPickCell(g, i);
        }

        // N2：近期日程列表（未来 14 天，滚轮滚动，点条目跳转当天）
        private void DrawAgendaList(Graphics g)
        {
            Rectangle a = PickArea();
            int rowH = Scale(26);
            int top = a.Y + Scale(6);
            if (_listItems.Count == 0)
            {
                Rectangle all = new Rectangle(a.X, a.Y, a.Width, a.Height);
                TextRenderer.DrawText(g, "未来 14 天没有日程", _fWeek, all, _cSub,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            g.SetClip(a);
            int skip = _listScroll;
            for (int i = skip; i < _listItems.Count; i++)
            {
                int row = i - skip;
                int y = top + row * rowH;
                if (y + rowH > a.Bottom) break;
                AgendaItem it = _listItems[i];
                Rectangle rr = new Rectangle(a.X + Scale(6), y, a.Width - Scale(12), rowH);
                if (_hot == 200 + i)
                    using (SolidBrush b = new SolidBrush(_cHover))
                        g.FillPath(b, RoundedPath(rr, Scale(4)));
                bool today = it.Date == Now().Date;
                string chip = today ? "今天" : it.Date == Now().Date.AddDays(1) ? "明天"
                    : it.Date.ToString("M/d ") + WeekNames[((int)it.Date.DayOfWeek + 6) % 7];
                TextRenderer.DrawText(g, chip, _fSmall,
                    new Rectangle(rr.X, rr.Y, Scale(64), rowH),
                    it.Countdown ? _cAccent : (today ? _cAccent : _cSub),
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                string rowText = (it.Time != null ? it.Time + " " : "") + it.Text; // 带上日程自带时间
                TextRenderer.DrawText(g, rowText, _fWeek,
                    new Rectangle(rr.X + Scale(72), rr.Y, rr.Width - Scale(72), rowH),
                    it.Countdown ? _cAccent : _cText,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
            g.ResetClip();
        }

        private void DrawPickCell(Graphics g, int i)
        {
            Rectangle r = PickCell(i);
            string text; bool view, now, dim = false;
            if (_pickMode == 1)
            {
                text = (i + 1) + "月";
                view = _viewMonth.Year == _pickYear && _viewMonth.Month == i + 1;
                now = Now().Year == _pickYear && Now().Month == i + 1;
            }
            else
            {
                int y = DecadeStart() - 1 + i;
                text = y.ToString();
                dim = i == 0 || i == 11;
                view = _viewMonth.Year == y;
                now = Now().Year == y;
            }
            if (view) // 当前查看的月/年：强调色浅底圆角
                using (SolidBrush b = new SolidBrush(_cSelBg))
                    g.FillPath(b, RoundedPath(r, Scale(8)));
            else if (_hot == 10 + i)
                FillHover(g, r);
            Color c = dim ? _cDim : now ? _cAccent : _cText;
            TextRenderer.DrawText(g, text, _fWeek, r, c,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        // 悬停高亮底（圆角矩形）
        private void FillHover(Graphics g, Rectangle r)
        {
            using (SolidBrush b = new SolidBrush(_cHover))
                g.FillPath(b, RoundedPath(r, Scale(6)));
        }

        // 标题栏翻页按钮：平时仅 ‹ › 字形，悬停补圆角底（与主流日历一致）
        private void DrawGlyphButton(Graphics g, Rectangle r, string glyph, bool hot)
        {
            if (hot) FillHover(g, r);
            TextRenderer.DrawText(g, glyph, _fWeek, r, _cText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        // 月块绘制（多月滚动卡片流）：月标题（点击下钻选月）+ 周数列表头 + 周数列 + 6×7 网格。
        // top 为该块顶部的窗内 y（已含滚动偏移）；块月 = _viewMonth.AddMonths(k)。
        // 注意：TextRenderer(GDI) 不吃 GDI+ SetClip，滚动中的裁剪靠逐行/逐格与视口相交判断
        private void DrawBlock(Graphics g, int k, int top)
        {
            DateTime month = _viewMonth.AddMonths(k);
            if (month.Year < 1901 || month.Year > 2100) return;
            int bx = _calX + _pad;
            int bw = _cellW * 7;
            Rectangle vp = new Rectangle(_calX, _viewport.Y, _calW, _viewportH);

            // 月标题（优效日历式每块自带）：左对齐，点击下钻选月；查看月（吸附顶块）强调色
            Rectangle tr = new Rectangle(bx, top, bw, Scale(22));
            if (tr.Top >= vp.Top && tr.Bottom <= vp.Bottom) // 行级可见性（滚动裁剪）
            {
                bool isViewMonth = month.Year == _viewMonth.Year && month.Month == _viewMonth.Month;
                TextRenderer.DrawText(g, month.ToString("yyyy年M月"), _fSection, tr,
                    isViewMonth ? _cAccent : _cSub,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }

            // 周头行（周一起始）
            int headY = top + Scale(22);
            Rectangle headRow = new Rectangle(bx, headY, bw, Scale(22));
            if (headRow.Top >= vp.Top && headRow.Bottom <= vp.Bottom)
            {
                for (int i = 0; i < 7; i++)
                {
                    Rectangle r = new Rectangle(bx + _wkCol + _cellW * i, headY, _cellW, Scale(22));
                    TextRenderer.DrawText(g, WeekNames[i], _fWeek, r, i >= 5 ? _cRed : _cSub,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                if (_wkCol > 0)
                    TextRenderer.DrawText(g, "周", _fSmall, new Rectangle(bx, headY, _wkCol - Scale(6), Scale(22)), _cSub,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            }

            // 周数列（B2）：每行取该行周四的 ISO 周数
            DateTime gridStart = GridStart(month);
            int gridY = headY + Scale(22);
            if (_wkCol > 0)
            {
                for (int row = 0; row < 6; row++)
                {
                    Rectangle rc = new Rectangle(bx, gridY + _cellH * row, _wkCol - Scale(6), _cellH);
                    if (rc.Top < vp.Top || rc.Bottom > vp.Bottom) continue; // 行级可见性
                    TextRenderer.DrawText(g, CalendarData.IsoWeek(gridStart.AddDays(row * 7 + 3)).ToString(),
                        _fSmall, rc, _cSub,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                }
            }

            // 6×7 网格（块月判定：与本块年月不同的日期灰显——修复跨月串位）
            for (int i = 0; i < 42; i++)
            {
                int col = i % 7, row = i / 7;
                Rectangle cr = new Rectangle(bx + _wkCol + _cellW * col, gridY + _cellH * row, _cellW, _cellH);
                if (cr.Bottom <= vp.Top || cr.Top >= vp.Bottom) continue; // 格级可见性（滚动裁剪）
                DrawCell(g, bx + _wkCol, gridY, col, row, gridStart.AddDays(i), month);
            }
        }

        private void DrawCell(Graphics g, int gx, int gy, int col, int row, DateTime d, DateTime blockMonth)
        {
            Rectangle r = new Rectangle(gx + _cellW * col, gy + _cellH * row, _cellW, _cellH);
            bool other = d.Year != blockMonth.Year || d.Month != blockMonth.Month;
            CalendarData.DayInfo di = CalendarData.Get(d);
            bool weekend = d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday;
            bool badge = !other && di.Badge != null;

            // 悬停高亮（按日期比对：滚动后旧 _hot 编码会错位）
            if (!other && _hotDate == d && d != _selected)
                FillHover(g, r);

            // 选中日：圆角底（与卡片/按钮的圆角语言一致，替代直角矩形）
            if (d == _selected)
                using (SolidBrush b = new SolidBrush(_cSelBg))
                    g.FillPath(b, RoundedPath(r, Scale(6)));

            bool workBadge = di.Badge == "班"; // 调休补班的周末按工作日着色
            Color numColor = other ? _cDim : (workBadge ? _cText : (di.StatutoryRest || weekend ? _cRed : _cText));

            Rectangle numRect = new Rectangle(r.X, r.Y + Scale(6), r.Width, Scale(22));
            if (d == _todayCache)
            {
                int dsz = Scale(24);
                Rectangle c = new Rectangle(r.X + (r.Width - dsz) / 2, r.Y + Scale(4), dsz, dsz);
                using (SolidBrush b = new SolidBrush(_cAccent)) g.FillEllipse(b, c);
                DrawInkCentered(g, d.Day.ToString(), _fDay, c, Color.White);
            }
            else
            {
                TextRenderer.DrawText(g, d.Day.ToString(), _fDay, numRect, numColor, TextFormatFlags.HorizontalCenter);
            }

            // 副信息两行：农历常显（此前节日/节气当天农历被整体顶掉），节日/节气着色第二行；
            // 非本月仍单行灰显。角标占右上时节日行缩短，避免文字压进角标
            if (other)
            {
                Rectangle subOther = new Rectangle(r.X, r.Y + Scale(30), r.Width, Scale(16));
                TextRenderer.DrawText(g, di.LunarText, _fSmall, subOther, _cDimSub,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
            }
            else
            {
                Rectangle sub1 = new Rectangle(r.X, r.Y + Scale(29), r.Width, Scale(15));
                TextRenderer.DrawText(g, di.LunarText, _fSmall, sub1, _cSubLunar,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
                string fest = di.Festival ?? di.TermName;
                if (fest != null)
                {
                    Rectangle sub2 = new Rectangle(r.X, r.Y + Scale(43), r.Width - (badge ? Scale(20) : 0), Scale(15));
                    TextRenderer.DrawText(g, fest, _fSmall, sub2, di.Festival != null ? _cRed : _cBlue,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
                }
            }

            if (badge)
            {
                bool work = di.Badge == "班";
                Color bg = work ? _cWorkBg : _cRestBg;
                Color fg = work ? _cWorkFg : _cRestFg;
                Rectangle br = new Rectangle(r.Right - Scale(19), r.Y + Scale(2), Scale(17), Scale(15));
                using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, RoundedPath(br, Scale(4)));
                TextRenderer.DrawText(g, di.Badge, _fSmall, br, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            // B4：有日程的日子画圆点（左上角，避让节日小字行）
            if (!other && AgendaStore.Has(d))
            {
                int dsz = Scale(5);
                using (SolidBrush b = new SolidBrush(_cDot))
                    g.FillEllipse(b, r.X + Scale(6), r.Y + Scale(8), dsz, dsz);
            }
        }

        // 按字形墨水边界精确居中绘制（GDI TextRenderer 的 VerticalCenter/HorizontalCenter
        // 依据整行度量，单个数字会向左上偏 1~3px；这里用 GDI+ 实测墨水宽高后定位）
        private void DrawInkCentered(Graphics g, string s, Font f, Rectangle rect, Color color)
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
            {
                SizeF sz = g.MeasureString(s, f, rect.Size, sf);
                float x = rect.X + (rect.Width - sz.Width) / 2f;
                float y = rect.Y + (rect.Height - sz.Height) / 2f;
                using (SolidBrush b = new SolidBrush(color))
                    g.DrawString(s, f, b, x, y, sf);
            }
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.SystemDefault;
        }

        private void DrawMiniButton(Graphics g, Rectangle r, string text, bool hot)
        {
            using (SolidBrush b = new SolidBrush(hot ? _cBtnHot : _cBtnBg))
                g.FillPath(b, RoundedPath(r, Scale(6)));
            TextRenderer.DrawText(g, text, _fFoot, r, _cText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private static GraphicsPath RoundedPath(Rectangle r, int rad)
        {
            return UiDraw.RoundedPath(r, rad); // 公共实现（UiDraw）
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer.Stop();
            _timer.Dispose();
            _anim.Stop();
            _anim.Dispose();
            _tipPanel.Dispose();
            if (_editor != null && !_editor.IsDisposed) _editor.Dispose();
            foreach (Font f in new[] { _fTime, _fDate, _fInfo, _fWeek, _fDay, _fSmall, _fFoot, _fIcon, _fSection })
                if (f != null) f.Dispose();
            base.OnFormClosed(e);
        }
    }

    // ============================ 圆角按钮 ============================

    // 自绘圆角按钮：Primary=强调色实底白字；Neutral=中性底+边框。悬停加深。
    internal sealed class RoundButton : Control
    {
        public bool Primary;
        public Color Accent, TextC, NeutralBg, NeutralBorder;

        public RoundButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            TabStop = false;
        }

        private bool _hot, _pressed;
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hot = false; _pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _pressed = true; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }

        private static GraphicsPath Rounded(Rectangle r, int rad)
        {
            return UiDraw.RoundedPath(r, rad); // 公共实现（UiDraw）
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath p = Rounded(r, 6))
            {
                if (Primary)
                {
                    // kimi 规范：悬停加深 8%，按下加深 16%
                    Color fill = _pressed ? PanelPalette.Blend(Accent, Color.Black, 0.16f)
                        : _hot ? PanelPalette.Blend(Accent, Color.Black, 0.08f) : Accent;
                    using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                }
                else
                {
                    using (SolidBrush b = new SolidBrush(_hot ? PanelPalette.Blend(NeutralBg, Color.Black, 0.08f) : NeutralBg))
                        g.FillPath(b, p);
                    using (Pen pen = new Pen(_hot ? PanelPalette.Blend(NeutralBorder, Color.Black, 0.12f) : NeutralBorder))
                        g.DrawPath(pen, p);
                }
            }
            TextRenderer.DrawText(g, Text, Font, r, TextC,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    // ============================ 日程编辑窗 ============================

    // 无边框圆角小窗，深浅色跟随面板；视觉规范来自 kimi-cli 讨论：
    // 窗体 344×264 圆角10；标题栏 48（标题 + 32×32 字形关闭钮）；
    // 编辑容器 312×144（底 #FAFAFA/#282828 圆角6，无边框 TextBox 内嵌，空内容显示占位）；
    // 底部 [取消 72×32 次按钮] [保存 80×32 主按钮=强调色]；Esc=取消、Ctrl+Enter=保存、Enter=换行
    internal sealed class AgendaEditor : Form
    {
        private readonly DateTime _day;
        private readonly CalendarPanel _owner;
        private readonly TextBox _box;
        private readonly Label _placeholder;
        private readonly PanelPalette P;
        private readonly Color _subC, _phC, _closeHotBg;
        private readonly Font _fTitle, _fClose, _fBtn;
        private bool _closeHot;
        private Rectangle _closeRect;
        // 打开时用户看到的当天可编辑条目（规范行）——保存时只删除这份基线里
        // "用户改完不要了"的行，窗口打开期间的外部新增不会被误删（审查 S01）
        private readonly HashSet<string> _baseline;

        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public AgendaEditor(CalendarPanel owner, DateTime day)
        {
            _owner = owner;
            _day = day.Date;
            _baseline = AgendaStore.EditableBaseline(_day); // 审查 S01：保存时的三方合并基线
            P = PanelPalette.Load();
            Icon = AppIcon.Shared;          // Alt-Tab 处显示品牌图标
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = P.Back;
            ClientSize = new Size(344, 264);
            using (GraphicsPath p = RoundedPath(new Rectangle(0, 0, 343, 263), 10))
                Region = new Region(p);

            // 深浅两套补充色（kimi 规范值）
            Color boxBg = P.Dark ? Color.FromArgb(40, 40, 40) : Color.FromArgb(250, 250, 250);
            Color boxBorder = P.Dark ? Color.FromArgb(72, 72, 72) : Color.FromArgb(216, 216, 216);
            _subC = P.Dark ? Color.FromArgb(168, 168, 168) : Color.FromArgb(107, 107, 107);
            _phC = P.Dark ? Color.FromArgb(133, 133, 133) : Color.FromArgb(154, 154, 154);
            _closeHotBg = P.Dark ? Color.FromArgb(56, 56, 56) : Color.FromArgb(228, 231, 236);
            _fTitle = new Font("Microsoft YaHei UI", 10.5F);
            _fClose = new Font("Segoe UI", 12F);
            _fBtn = new Font("Microsoft YaHei UI", 9F);

            // 编辑容器
            Panel box = new Panel();
            box.Location = new Point(16, 52);
            box.Size = new Size(312, 144);
            box.Paint += delegate(object s, PaintEventArgs e2)
            {
                Graphics g = e2.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle rb = new Rectangle(0, 0, box.Width - 1, box.Height - 1);
                using (GraphicsPath p = RoundedPath(rb, 6))
                {
                    using (SolidBrush b = new SolidBrush(boxBg)) g.FillPath(b, p);
                    using (Pen pen = new Pen(boxBorder)) g.DrawPath(pen, p);
                }
            };
            Controls.Add(box);

            _box = new TextBox();
            _box.BorderStyle = BorderStyle.None;
            _box.Multiline = true;
            _box.ScrollBars = ScrollBars.Vertical;
            _box.Font = new Font("Microsoft YaHei UI", 10F);
            _box.BackColor = boxBg;
            _box.ForeColor = P.Text;
            _box.Location = new Point(12, 10);
            _box.Size = new Size(288, 124);
            _box.Text = string.Join("\r\n", AgendaStore.ForEditable(_day).ToArray());
            box.Controls.Add(_box);

            // 占位提示：空内容时显示，输入即消失；点击占位聚焦输入框
            _placeholder = new Label();
            _placeholder.Text = "输入日程内容…";
            _placeholder.Font = new Font("Microsoft YaHei UI", 9F);
            _placeholder.ForeColor = _phC;
            _placeholder.BackColor = boxBg;
            _placeholder.AutoSize = false;
            _placeholder.Size = new Size(200, 24);
            _placeholder.Location = new Point(13, 11);
            _placeholder.Cursor = Cursors.IBeam;
            _placeholder.Visible = _box.Text.Length == 0;
            _placeholder.MouseDown += delegate { _box.Focus(); };
            box.Controls.Add(_placeholder);
            _box.TextChanged += delegate { _placeholder.Visible = _box.Text.Length == 0; };

            // 审查 T07：每年/农历重复条目不再预填进编辑框（保存会复制成一次性副本），
            // 只读提示指引到日程管理修改
            List<string> recur = AgendaStore.ForRecurring(_day);
            if (recur.Count > 0)
            {
                Label recurTip = new Label();
                recurTip.AutoSize = false;
                recurTip.Size = new Size(312, 17);
                recurTip.Location = new Point(16, 199);
                recurTip.Font = new Font("Microsoft YaHei UI", 8F);
                recurTip.ForeColor = _subC;
                recurTip.BackColor = P.Back;
                recurTip.AutoEllipsis = true;
                recurTip.Text = "当天还有 " + recur.Count + " 条重复日程（如 " + recur[0] + "）——请在 设置 → 日程管理 中修改";
                Controls.Add(recurTip);
            }

            // 底部按钮：保存（主）+ 取消（次）
            RoundButton btnCancel = new RoundButton();
            btnCancel.Text = "取消";
            btnCancel.Font = _fBtn;
            btnCancel.Size = new Size(72, 32);
            btnCancel.Location = new Point(168, 216);
            btnCancel.Primary = false;
            btnCancel.NeutralBg = P.Back;
            btnCancel.NeutralBorder = boxBorder;
            btnCancel.TextC = _subC;
            btnCancel.Accent = P.Accent;
            btnCancel.Click += delegate { Close(); };
            Controls.Add(btnCancel);

            RoundButton btnSave = new RoundButton();
            btnSave.Text = "保存";
            btnSave.Font = _fBtn;
            btnSave.Size = new Size(80, 32);
            btnSave.Location = new Point(248, 216);
            btnSave.Primary = true;
            btnSave.Accent = P.Accent;
            btnSave.TextC = Color.White;
            btnSave.Click += delegate { Save(); };
            Controls.Add(btnSave);

            _closeRect = new Rectangle(ClientSize.Width - 16 - 32, 8, 32, 32);

            // 定位在面板上方、右对齐；越界夹回工作区
            var wa = Screen.FromControl(owner).WorkingArea;
            Point tl = owner.PointToScreen(Point.Empty);
            int x = tl.X + owner.ClientSize.Width - Width - 12;
            int y = tl.Y - Height - 10;
            Location = new Point(
                Math.Max(wa.Left + 4, Math.Min(x, wa.Right - Width - 4)),
                Math.Max(wa.Top + 4, Math.Min(y, wa.Bottom - Height - 4)));

            Shown += delegate
            {
                _box.Focus();
                _box.SelectionStart = _box.TextLength; // 光标落末尾，避免预填内容呈全选蓝底
            };
            FormClosed += delegate { _owner.EndAgendaEdit(); };
        }

        private static GraphicsPath RoundedPath(Rectangle r, int rad)
        {
            return UiDraw.RoundedPath(r, rad); // 公共实现（UiDraw）
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = RoundedPath(new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1), 10))
            using (Pen pen = new Pen(P.Border))
                g.DrawPath(pen, p);
            // 标题（48px 标题栏，左 16 垂直居中）
            TextRenderer.DrawText(g, _day.ToString("M月d日") + " 日程备忘", _fTitle,
                new Rectangle(16, 0, 240, 48), P.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            // 关闭按钮：轻量字形 ×，悬停补圆角底（不用系统红）
            if (_closeHot)
                using (SolidBrush b = new SolidBrush(_closeHotBg))
                    g.FillPath(b, RoundedPath(_closeRect, 6));
            TextRenderer.DrawText(g, "×", _fClose, _closeRect, _closeHot ? P.Text : _subC,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool hot = _closeRect.Contains(e.Location);
            if (hot != _closeHot) { _closeHot = hot; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_closeHot) { _closeHot = false; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (_closeRect.Contains(e.Location)) { Close(); return; }
            if (e.Y < 48)
            {
                // 标题栏拖动
                ReleaseCapture();
                SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            if (keyData == (Keys.Control | Keys.Enter)) { Save(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void Save()
        {
            List<string> items = new List<string>();
            foreach (string raw in _box.Lines)
            {
                string t = raw.Trim();
                if (t.Length > 0) items.Add(t);
            }
            // 读取/写盘失败时拒绝覆盖（审查 T02）：保留窗口让用户复制内容，文件未被改动
            if (!AgendaStore.Set(_day, items, _baseline))
            {
                MessageBox.Show("保存失败：日程文件读取或写入异常（" + (AgendaStore.LoadError ?? "IO 错误")
                    + "）。原文件未改动，请稍后重试或直接编辑 agenda.txt。", "日程备忘");
                return;
            }
            FeishuSync.PushSoon(); // 编辑后立即推送飞书（未启用时为空操作）
            _owner.Invalidate();
            Close();
        }
    }

    // ============================ 飞书同步 ============================

    // 多端同步（B10）：日程 agenda.txt ↔ 飞书多维表格，手机/其他电脑经飞书 App
    // 直接编辑同一张表即可互通。
    // 隐私原则：数据只写入用户自己租户的云文档，不经过任何第三方服务器；
    // 用户在开发者后台创建"企业自建应用"（开启机器人能力），凭据只存本机
    // （App Secret 经 DPAPI 按当前用户加密），应用身份即可完成全部操作，无 OAuth。
    // 同步模型：本地行集合 / 远端「日程」列记录集合 / 上次两端共同快照，
    // 三方按行文本做集合合并——原始行文本即唯一身份，六种日程格式（含农历）
    // 无损往返；两端同时改同一条文本行时两个新行都保留（宁多勿丢）。

    // 极简 JSON 解析/编码（RFC 8259 常用子集）：对象→Dictionary<string,object>、
    // 数组→List<object>、字符串→string、数字→double、布尔、null。
    // 纯函数（--selftest 覆盖转义/嵌套/非法输入）。手写而不引 System.Web.Extensions：
    // 保持"零新增引用、单条 csc 命令"的构建约定
    internal static class Json
    {
        public static object Parse(string s)
        {
            if (s == null) return null;
            try
            {
                int i = 0;
                object v = Value(s, ref i);
                Ws(s, ref i);
                return i == s.Length ? v : null; // 尾部有剩余内容 → 非法
            }
            catch { return null; }
        }

        public static Dictionary<string, object> Obj(object o) { return o as Dictionary<string, object>; }
        public static List<object> Arr(object o) { return o as List<object>; }
        public static object Val(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object v;
            return d.TryGetValue(key, out v) ? v : null;
        }
        public static string Str(Dictionary<string, object> d, string key) { return Val(d, key) as string; }
        public static double Num(Dictionary<string, object> d, string key, double fallback)
        {
            object v = Val(d, key);
            return v is double ? (double)v : fallback;
        }

        private static void Ws(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++;
        }

        private static object Value(string s, ref int i)
        {
            Ws(s, ref i);
            if (i >= s.Length) throw new FormatException("eof");
            char c = s[i];
            if (c == '{') return ObjVal(s, ref i);
            if (c == '[') return ArrVal(s, ref i);
            if (c == '"') return StrVal(s, ref i);
            if (Match(s, ref i, "true")) return true;
            if (Match(s, ref i, "false")) return false;
            if (Match(s, ref i, "null")) return null;
            return NumVal(s, ref i);
        }

        private static bool Match(string s, ref int i, string lit)
        {
            if (i + lit.Length <= s.Length && s.Substring(i, lit.Length) == lit) { i += lit.Length; return true; }
            return false;
        }

        private static object ObjVal(string s, ref int i)
        {
            var d = new Dictionary<string, object>();
            i++;
            Ws(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return d; }
            while (true)
            {
                Ws(s, ref i);
                if (i >= s.Length || s[i] != '"') throw new FormatException("key");
                string k = StrVal(s, ref i);
                Ws(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new FormatException("colon");
                i++;
                d[k] = Value(s, ref i);
                Ws(s, ref i);
                if (i >= s.Length) throw new FormatException("obj-eof");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') { i++; return d; }
                throw new FormatException("obj-sep");
            }
        }

        private static object ArrVal(string s, ref int i)
        {
            var list = new List<object>();
            i++;
            Ws(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return list; }
            while (true)
            {
                list.Add(Value(s, ref i));
                Ws(s, ref i);
                if (i >= s.Length) throw new FormatException("arr-eof");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == ']') { i++; return list; }
                throw new FormatException("arr-sep");
            }
        }

        private static string StrVal(string s, ref int i)
        {
            i++; // 开引号
            var sb = new StringBuilder();
            while (true)
            {
                if (i >= s.Length) throw new FormatException("str-eof");
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) throw new FormatException("esc-eof");
                char e = s[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new FormatException("u-eof");
                        sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                        i += 4;
                        break;
                    default: throw new FormatException("esc");
                }
            }
        }

        private static object NumVal(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '-' || s[i] == '+' || s[i] == '.' || s[i] == 'e' || s[i] == 'E')) i++;
            double d;
            if (!double.TryParse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                throw new FormatException("num");
            return d;
        }

        // 字符串字面量编码（请求体拼装用）
        public static string Encode(string s)
        {
            var sb = new StringBuilder("\"");
            if (s != null)
                foreach (char c in s)
                {
                    switch (c)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (c < 0x20) sb.Append("\\u" + ((int)c).ToString("x4"));
                            else sb.Append(c);
                            break;
                    }
                }
            sb.Append('"');
            return sb.ToString();
        }
    }

    // DPAPI（crypt32，按当前 Windows 用户加密）。App Secret 落盘为 base64 密文，
    // 明文只在内存；换机器/换用户无法解密（需重新填写）
    internal static class DpCred
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob { public int cbData; public IntPtr pbData; }
        [DllImport("crypt32.dll", SetLastError = true)]
        private static extern bool CryptProtectData(ref DataBlob input, string desc, IntPtr ent, int entLen, IntPtr prompt, int flags, ref DataBlob output);
        [DllImport("crypt32.dll", SetLastError = true)]
        private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr desc, IntPtr ent, int entLen, IntPtr prompt, int flags, ref DataBlob output);
        private const int UiForbidden = 0x1;

        private static DataBlob Blob(byte[] data)
        {
            DataBlob b = new DataBlob();
            b.cbData = data.Length;
            b.pbData = Marshal.AllocHGlobal(data.Length);
            Marshal.Copy(data, 0, b.pbData, data.Length);
            return b;
        }
        private static void Free(DataBlob b) { if (b.pbData != IntPtr.Zero) Marshal.FreeHGlobal(b.pbData); }

        public static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(plain);
                DataBlob inp = Blob(bytes), outp = new DataBlob();
                try
                {
                    if (!CryptProtectData(ref inp, "ChinaClock.Feishu", IntPtr.Zero, 0, IntPtr.Zero, UiForbidden, ref outp)) return "";
                    byte[] enc = new byte[outp.cbData];
                    Marshal.Copy(outp.pbData, enc, 0, outp.cbData);
                    return Convert.ToBase64String(enc);
                }
                finally { Free(inp); Free(outp); }
            }
            catch { return ""; }
        }

        public static string Unprotect(string base64)
        {
            if (string.IsNullOrEmpty(base64)) return "";
            try
            {
                byte[] bytes = Convert.FromBase64String(base64);
                DataBlob inp = Blob(bytes), outp = new DataBlob();
                try
                {
                    if (!CryptUnprotectData(ref inp, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero, UiForbidden, ref outp)) return "";
                    byte[] enc = new byte[outp.cbData];
                    Marshal.Copy(outp.pbData, enc, 0, outp.cbData);
                    return Encoding.UTF8.GetString(enc);
                }
                finally { Free(inp); Free(outp); }
            }
            catch { return ""; }
        }
    }

    // 飞书开放平台最小客户端：tenant_access_token（2h 缓存）+ 共享日历/日程 CRUD
    // + 手机号换 open_id。全部 HTTPS REST（HttpWebRequest + Json），零第三方依赖。
    // v1.5 起同步目标从多维表格换成日历（手机端日历视图可看可改）：
    // 权限只需两个 scope：calendar:calendar（日历与日程）与 contact:user.id:readonly
    //（手机号换 open_id，把共享日历授权给用户）。日历 API 用应用身份时要求
    // 应用已添加「机器人」能力（错误码 190007 → BotMissing 分类引导）
    internal static class FeishuApi
    {
        public const string ConsoleUrl = "https://open.feishu.cn/app";
        public const string ScopeCalendar = "calendar:calendar";         // 查看、创建及更新日历与日程
        public const string ScopeContactId = "contact:user.id:readonly"; // 通过手机号或邮箱获取用户 ID

        // C1：Windows 时区 Id → IANA 时区 Id（MainTzOptions 的 11 个候选全覆盖）。
        // 事件的 timezone 字段影响客户端展示与 FREQ=YEARLY 重复锚定日；未知 Id
        // 回退 Asia/Shanghai（默认主时区）
        public static string IanaTz(string windowsId)
        {
            switch (windowsId == null ? "" : windowsId.Trim())
            {
                case "China Standard Time": return "Asia/Shanghai";
                case "UTC": return "Etc/UTC";
                case "GMT Standard Time": return "Europe/London";
                case "Eastern Standard Time": return "America/New_York";
                case "Pacific Standard Time": return "America/Los_Angeles";
                case "Tokyo Standard Time": return "Asia/Tokyo";
                case "Singapore Standard Time": return "Asia/Singapore";
                case "AUS Eastern Standard Time": return "Australia/Sydney";
                case "SE Asia Standard Time": return "Asia/Bangkok";
                case "Arabian Standard Time": return "Asia/Dubai";
                case "Russia Time Zone 3": return "Europe/Moscow";
                default: return "Asia/Shanghai";
            }
        }

        private static string _token = "";
        private static DateTime _tokenExp = DateTime.MinValue;
        private static readonly object _lock = new object();
        public static string LastError = "";
        // F3：最近一次 HTTP 状态与飞书业务码，供 FeishuSync.ClassifyError 做错误分类。
        // LastStatus=0 表示请求未达服务器（网络层失败/DNS/超时）；LastBizCode=0 表示
        // 无业务码（成功也是 0）。每次 HttpJson 出入都重置/更新，避免读到上一轮的旧值
        public static int LastStatus = 0;
        public static int LastBizCode = 0;

        static FeishuApi() { try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { } } // TLS 1.2

        private static string HttpJson(string url, string method, string body, string token, out int status)
        {
            status = 0;
            LastError = "";
            LastStatus = 0;   // F3
            LastBizCode = 0;  // F3
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = method;
                req.ContentType = "application/json; charset=utf-8";
                req.UserAgent = "ChinaClock/1.0";
                req.Timeout = 15000;
                req.ReadWriteTimeout = 15000;
                if (!string.IsNullOrEmpty(token)) req.Headers["Authorization"] = "Bearer " + token;
                if (body != null)
                {
                    byte[] bs = Encoding.UTF8.GetBytes(body);
                    req.ContentLength = bs.Length;
                    using (Stream st = req.GetRequestStream()) st.Write(bs, 0, bs.Length);
                }
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    status = (int)resp.StatusCode;
                    LastStatus = status;
                    string text = sr.ReadToEnd();
                    LastBizCode = PeekBizCode(text);
                    return text;
                }
            }
            catch (WebException ex)
            {
                HttpWebResponse er = ex.Response as HttpWebResponse;
                if (er != null)
                {
                    status = (int)er.StatusCode;
                    LastStatus = status;
                    using (StreamReader sr = new StreamReader(er.GetResponseStream(), Encoding.UTF8)) LastError = sr.ReadToEnd();
                    LastBizCode = PeekBizCode(LastError);
                }
                else LastError = ex.Message;
                return null;
            }
            catch (Exception ex) { LastError = ex.Message; return null; }
        }

        // F3：从响应体顶层取飞书业务码（失败码>0；解析不出=0，后续靠文本分类兜底）。
        // 成功响应 code=0，不影响 LastBizCode 维持 0
        private static int PeekBizCode(string respBody)
        {
            try
            {
                Dictionary<string, object> d = Json.Obj(Json.Parse(respBody));
                if (d == null) return 0;
                double c = Json.Num(d, "code", 0);
                return c > 0 ? (int)c : 0;
            }
            catch { return 0; }
        }

        // 飞书业务错误码 → 人类可读（权限缺失附引导）
        private static string Describe(Dictionary<string, object> d, string where)
        {
            int code = (int)Json.Num(d, "code", -1);
            string msg = Json.Str(d, "msg");
            string s = where + "失败：" + (code >= 0 ? "[" + code + "] " : "") +
                (msg != null && msg.Length > 0 ? msg : (LastError.Length > 0 ? LastError : "网络错误"));
            if (msg != null && (msg.IndexOf("permission", StringComparison.OrdinalIgnoreCase) >= 0
                || msg.IndexOf("scope", StringComparison.OrdinalIgnoreCase) >= 0
                || msg.IndexOf("权限") >= 0))
                s += "\n缺少 API 权限：开发者后台 → 权限管理，开通权限清单后重试";
            return s;
        }

        // tenant_access_token（应用身份）。2h 有效，本地缓存留 5 分钟余量；
        // 换 token 无需任何用户交互。失败返回 null 并置 LastError
        public static string GetToken(bool force)
        {
            lock (_lock)
            {
                if (!force && _token.Length > 0 && DateTime.Now < _tokenExp) return _token;
            }
            // F4a：统一走 GetTokenWith——缓存未命中时按 Settings 凭据鉴权，
            // 行为与旧实现一致（--feishu-nettest 等入口不受影响）
            return GetTokenWith(Settings.FeishuAppId, Settings.FeishuSecret);
        }

        // F4a：不依赖 Settings 的鉴权入口——Connect 先用候选凭据验证、成功后才落盘，
        // 杜绝"Secret 打错却覆盖了本来正确的凭据"。成功时刷新共享 token 缓存：
        // Connect 后续的建表/补字段调用经 GetToken(false) 直接复用该 token，
        // 不会读到尚未落盘的 Settings 凭据。失败返回 null 并置 LastError/LastStatus/LastBizCode
        public static string GetTokenWith(string appId, string secretPlain)
        {
            lock (_lock)
            {
                if (string.IsNullOrEmpty(appId) || string.IsNullOrEmpty(secretPlain))
                {
                    LastError = "未填写应用凭据";
                    LastStatus = 0;
                    LastBizCode = 0;
                    return null;
                }
                int status;
                string body = "{\"app_id\":" + Json.Encode(appId) +
                    ",\"app_secret\":" + Json.Encode(secretPlain) + "}";
                string resp = HttpJson("https://open.feishu.cn/open-apis/auth/v3/tenant_access_token/internal",
                    "POST", body, null, out status);
                Dictionary<string, object> d = Json.Obj(Json.Parse(resp));
                if (d == null) { if (LastError.Length == 0) LastError = "网络错误"; return null; }
                string tk = Json.Str(d, "tenant_access_token");
                if (string.IsNullOrEmpty(tk)) { LastError = Describe(d, "鉴权"); return null; }
                _token = tk;
                double exp = Json.Num(d, "expire", 7200);
                if (exp < 600) exp = 600;
                _tokenExp = DateTime.Now.AddSeconds(exp - 300);
                return _token;
            }
        }

        // R4：主动失效共享 token 缓存。Connect 用候选凭据鉴权成功后若后续步骤失败
        //（补字段权限报错/换 App ID 重连后放弃等），Settings 仍是旧凭据而缓存里是
        // 候选应用的 token——不失效则后台 MaybePoll 最长 2 小时拿错 token 访问
        // 旧表，报出误导性错误。失败即调用（Connect 用 try/finally 保证）
        public static void InvalidateToken()
        {
            lock (_lock)
            {
                _token = "";
                _tokenExp = DateTime.MinValue;
            }
        }

        // R4：进程内是否存在有效 token 缓存（自测/诊断用）
        internal static bool HasCachedToken
        {
            get { lock (_lock) { return _token.Length > 0 && DateTime.Now < _tokenExp; } }
        }

        private static bool CodeOk(Dictionary<string, object> d) { return d != null && (int)Json.Num(d, "code", -1) == 0; }

        // 创建共享日历（应用身份，要求应用已添加「机器人」能力）→ calendar_id。
        // 真实响应包裹在 data.calendar 下（文档口径）：{"code":0,"data":{"calendar":{"calendar_id":..}}}
        public static string CalCreate(string name)
        {
            string tk = GetToken(false);
            if (tk == null) return null;
            int st;
            string resp = HttpJson("https://open.feishu.cn/open-apis/calendar/v4/calendars", "POST",
                "{\"summary\":" + Json.Encode(name) + ",\"permissions\":\"private\"}", tk, out st);
            var d = Json.Obj(Json.Parse(resp));
            var data = d != null ? Json.Obj(Json.Val(d, "data")) : null;
            var cal = data != null ? Json.Obj(Json.Val(data, "calendar")) : null;
            string calId = cal != null ? Json.Str(cal, "calendar_id") : null;
            if (string.IsNullOrEmpty(calId) && data != null) calId = Json.Str(data, "calendar_id"); // 兼容无包裹差异
            if (string.IsNullOrEmpty(calId))
            {
                LastError = Describe(d, "创建日历");
                // code=0 却取不到字段 → 响应结构与预期不符，附原始片段便于定位
                if (d != null && (int)Json.Num(d, "code", -1) == 0)
                    LastError += "\n（响应结构与预期不符，原始内容：" + Truncate(resp, 200) + "）";
                return null;
            }
            return calId;
        }

        private static string Truncate(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= n ? s : s.Substring(0, n) + "…";
        }

        // 把用户加为日历成员（writer=编辑者，手机端可直接增删改日程）。
        // 重复授权（成员已存在）按成功处理——Repair 的 best-effort 重授权不误报
        public static bool CalAclAdd(string calId, string openId)
        {
            string tk = GetToken(false);
            if (tk == null) return false;
            int st;
            string body = "{\"role\":\"writer\",\"scope\":{\"type\":\"user\",\"user_id\":" + Json.Encode(openId) + "}}";
            string resp = HttpJson("https://open.feishu.cn/open-apis/calendar/v4/calendars/" + calId +
                "/acls?user_id_type=open_id", "POST", body, tk, out st);
            if (CodeOk(Json.Obj(Json.Parse(resp)))) return true;
            string low = (LastError ?? "").ToLowerInvariant();
            if (low.Contains("exist") || low.Contains("already") || low.Contains("重复") || low.Contains("已存在"))
                return true;
            LastError = Describe(Json.Obj(Json.Parse(resp)), "日历授权");
            return false;
        }

        // 在日历上创建日程（body 由映射层 FeishuCalMap.LineToEventBody 拼好）→ event_id。
        // idemKey 幂等键（32-128 字符）：重试/状态丢失重推不会产生重复事件
        public static string EventCreate(string calId, string body, string idemKey)
        {
            string tk = GetToken(false);
            if (tk == null) return null;
            int st;
            string resp = HttpJson("https://open.feishu.cn/open-apis/calendar/v4/calendars/" + calId +
                "/events?idempotency_key=" + Uri.EscapeDataString(idemKey), "POST", body, tk, out st);
            var d = Json.Obj(Json.Parse(resp));
            var data = d != null ? Json.Obj(Json.Val(d, "data")) : null;
            var ev = data != null ? Json.Obj(Json.Val(data, "event")) : null;
            string evId = ev != null ? Json.Str(ev, "event_id") : null;
            if (string.IsNullOrEmpty(evId))
            {
                LastError = Describe(d, "创建日程");
                if (d != null && (int)Json.Num(d, "code", -1) == 0)
                    LastError += "\n（响应结构与预期不符，原始内容：" + Truncate(resp, 200) + "）";
                return null;
            }
            return evId;
        }

        // 更新日程（body 只含要改的字段；本地编辑同标题行判为编辑时使用，保住事件身份）
        public static bool EventPatch(string calId, string eventId, string body)
        {
            string tk = GetToken(false);
            if (tk == null) return false;
            int st;
            string resp = HttpJson("https://open.feishu.cn/open-apis/calendar/v4/calendars/" + calId +
                "/events/" + eventId, "PATCH", body, tk, out st);
            if (CodeOk(Json.Obj(Json.Parse(resp)))) return true;
            LastError = Describe(Json.Obj(Json.Parse(resp)), "更新日程");
            return false;
        }

        // 删除日程。目标已不存在（event/calendar 级 404 族）按成功处理——删除天然幂等，
        // 重试与状态丢失重推都不会卡死
        public static bool EventDelete(string calId, string eventId)
        {
            string tk = GetToken(false);
            if (tk == null) return false;
            int st;
            string resp = HttpJson("https://open.feishu.cn/open-apis/calendar/v4/calendars/" + calId +
                "/events/" + eventId, "DELETE", null, tk, out st);
            if (CodeOk(Json.Obj(Json.Parse(resp)))) return true;
            int code = (int)Json.Num(Json.Obj(Json.Parse(resp)), "code", -1);
            if (code == 193001 || code == 193003 || code == 191000 || code == 191003) return true;
            LastError = Describe(Json.Obj(Json.Parse(resp)), "删除日程");
            return false;
        }

        // 全量拉取日历日程（固定大窗口 + 分页）。文档口径：不传时间窗口时"一次性返回、
        // 不分页、受 page_size 截断"——截断被对账误读为批量删除会触发误删，因此固定
        // 1970–2100 窗口强制走分页（重复游标/空游标/页数上限保护与旧 RecordsLoad 同构）
        public static bool EventsList(string calId, List<string> ids, List<Dictionary<string, object>> events)
        {
            ids.Clear();
            events.Clear();
            string tk = GetToken(false);
            if (tk == null) return false;
            string pageToken = null;
            var seenTokens = new HashSet<string>();
            const int MaxPages = 100; // 500/页 × 100 = 5 万条封顶，防游标异常时的无限循环
            int pages = 0;
            while (true)
            {
                string url = "https://open.feishu.cn/open-apis/calendar/v4/calendars/" + calId +
                    "/events?page_size=500&start_time=0&end_time=4102444800" +
                    (pageToken != null ? "&page_token=" + Uri.EscapeDataString(pageToken) : "");
                int st;
                string resp = HttpJson(url, "GET", null, tk, out st);
                var d = Json.Obj(Json.Parse(resp));
                var data = d != null ? Json.Obj(Json.Val(d, "data")) : null;
                if (!CodeOk(d) || data == null) { LastError = Describe(d, "读取日历日程"); return false; }
                List<object> items = Json.Arr(Json.Val(data, "items"));
                if (items != null)
                    foreach (object o in items)
                    {
                        var ev = Json.Obj(o);
                        if (ev == null) continue;
                        string eid = Json.Str(ev, "event_id");
                        if (string.IsNullOrEmpty(eid)) continue;
                        ids.Add(eid);
                        events.Add(ev);
                    }
                if (!(Json.Val(data, "has_more") is bool) || !(bool)Json.Val(data, "has_more")) break;
                pageToken = Json.Str(data, "page_token");
                if (string.IsNullOrEmpty(pageToken)) { LastError = "日历分页返回空 page_token，已中止读取以防空转"; return false; }
                if (!seenTokens.Add(pageToken)) { LastError = "日历分页游标重复，已中止读取"; return false; }
                if (++pages >= MaxPages) { LastError = "日历日程超过 " + MaxPages + " 页，超出同步能力上限"; return false; }
            }
            return true;
        }

        // 日历可读性探测（Connect 复用/Repair 检查）。失败原因在 LastError
        public static bool CalProbe(string calId)
        {
            List<string> ids = new List<string>();
            List<Dictionary<string, object>> evs = new List<Dictionary<string, object>>();
            return EventsList(calId, ids, evs);
        }

        // 手机号 → open_id（租户内查找；个人版租户即本人）。未匹配返回 null 并置 LastError
        public static string UserIdByMobile(string mobile)
        {
            string tk = GetToken(false);
            if (tk == null) return null;
            int st;
            string body = "{\"mobiles\":[" + Json.Encode((mobile ?? "").Trim()) + "]}";
            string resp = HttpJson("https://open.feishu.cn/open-apis/contact/v3/users/batch_get_id?user_id_type=open_id",
                "POST", body, tk, out st);
            var d = Json.Obj(Json.Parse(resp));
            if (!CodeOk(d)) { LastError = Describe(d, "查找用户"); return null; }
            var data = Json.Obj(Json.Val(d, "data"));
            List<object> userList = data != null ? Json.Arr(Json.Val(data, "user_list")) : null;
            if (userList != null)
                foreach (object o in userList)
                {
                    var u = Json.Obj(o);
                    string uid = u != null ? Json.Str(u, "user_id") : null;
                    if (!string.IsNullOrEmpty(uid)) return uid;
                }
            LastError = "手机号未匹配到当前租户的用户（个人版请填写注册飞书时使用的手机号）";
            return null;
        }

        // C1：幂等键 = SHA256(日历+规范形行) hex（67 字符，满足飞书 32–128 要求）。
        // 同一行重试/状态丢失重推得到同一键 → 服务端去重，不产生重复事件
        public static string IdemKey(string calId, string line)
        {
            try
            {
                using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
                {
                    byte[] b = sha.ComputeHash(Encoding.UTF8.GetBytes((calId ?? "") + "|" + (line ?? "")));
                    var sb = new StringBuilder(b.Length * 2 + 3);
                    sb.Append("tk-");
                    foreach (byte x in b) sb.Append(x.ToString("x2", CultureInfo.InvariantCulture));
                    return sb.ToString();
                }
            }
            catch { return "tk-" + Guid.NewGuid().ToString("N"); } // 兜底：随机键（仅失去重试幂等性）
        }
    }

    // F3/R3a：同步错误分类。持久化两份：文本（Settings.FeishuLastError）与分类名
    //（Settings.FeishuLastErrorKind，枚举名字符串）——界面判断"是否提供修复按钮"
    // 优先读持久化的分类名（ParseErrorKind 还原），文本分类（ClassifyError）只作兜底。
    // None=无错误；CalendarMissing=同步日历不存在/被删（界面给"重新连接并建日历"，
    // 绝不静默重建）；BotMissing=应用未添加「机器人」能力（日历 API 应用身份必需，
    // 界面只给"重试"，去后台加机器人后自愈）。v1.5 起旧 bitable 的
    // TableMissing/FieldMissing/ColumnMissing 三类随表格方向一并移除
    internal enum FeishuErrorKind
    {
        None, Network, Credential, Permission, CalendarMissing, BotMissing, Other
    }

    // U1：飞书弹窗/设置页共用的界面状态。由 FeishuSync.DeriveState 从当前设置推导，
    // 界面按它整卡切换（标题/副标题/按钮组），不再像旧向导那样"永远显示建站教程"
    internal enum FeishuUiState
    {
        Unconfigured,   // 凭据与表格全无：显示教程+凭据输入
        ConnectFailed,  // 凭据与表格恰缺其一：上次连接没走完，显示错误与重试
        Paused,         // 配置齐全但自动同步被用户暂停
        Error,          // 配置齐全、开启中，但最近一轮同步失败（按 Kind 给修复入口）
        Syncing         // 配置齐全、开启中、无未处理故障
    }

    // F4e：Connect/Repair/SyncNow 的统一返回。下一阶段界面重做按 Kind 分类提示
    //（如 TableMissing → 引导重新连接）、按 Message 原文展示
    internal sealed class FeishuOutcome
    {
        public bool Ok;
        public bool Changed;
        public FeishuErrorKind Kind;
        public string Message;
    }

    // ============================ 日历 ↔ 日程行映射 + 对账（纯函数层，C2） ============================

    // 飞书日历事件与本地规范形日程行的双向映射，以及按值对账的规则表。
    // 全部纯函数：无网络、无落盘、不读 Settings（时区/今天由调用方传入）——
    // --selftest 全覆盖。设计决策（v1.5）：
    //   · 同步身份 = 规范形日程行（AgendaStore.CanonicalLine，与旧表格方向同源）
    //   · 农历条目不进日历（飞书日历无农历重复；本地照常显示与提醒）
    //   · 倒数/提前N 经事件描述里的「[刻豆]」标记无损往返；一次性/跨天/每年天然可还原
    //   · 事件映射状态（eventId→行）只是加速与删除意图的载体——值对账本身幂等，
    //     状态丢失会退化为"重新采纳"，不产生重复事件
    internal static class FeishuCalMap
    {
        // 事件描述里的刻豆标记（倒数/提前N 的无损往返标识；用户在飞书端只改标题不受影响）
        public const string MarkTag = "[刻豆]";
        public const string MarkCountdown = "倒数";
        public const string MarkAdvance = "提前";

        // C2（实现实测点）：飞书全天日程 end_time.date 的语义。false=含端（结束日
        // 写当天本身，单日事件 start==end）；true=独占（写次日）。写入与回读共用
        // 此开关，实测后如需翻转只改这一处
        public const bool AllDayEndExclusive = false;

        private static DateTime AllDayEndOut(DateTime lastDay)
        {
            return AllDayEndExclusive ? lastDay.AddDays(1) : lastDay;
        }

        private static DateTime AllDayEndIn(DateTime remoteEnd)
        {
            return AllDayEndExclusive ? remoteEnd.AddDays(-1) : remoteEnd;
        }

        // ---------- 事件 → 规范形行 ----------

        // 解析事件对象（calendar/v4 events 列表项）→ 规范形日程行。返回值三种语义：
        //   规范形行        → 正常参与对账
        //   ""（空串）      → 不可管理（复杂重复规则无法用本地六种格式表达）：
        //                     事件保留不动，仅占位进状态，永不导入也永不删除
        //   null            → 当作不存在（cancelled / 无标题 / 时间不可解析），
        //                     不导入也不跟踪
        public static string EventToLine(Dictionary<string, object> ev, TimeZoneInfo zone)
        {
            if (Json.Str(ev, "status") == "cancelled") return null;
            string title = (Json.Str(ev, "summary") ?? "").Trim();
            if (title.Length == 0) return null;

            var st = Json.Obj(Json.Val(ev, "start_time"));
            if (st == null) return null;
            var et = Json.Obj(Json.Val(ev, "end_time"));
            string sDate = Json.Str(st, "date");
            string eDate = et != null ? Json.Str(et, "date") : null;
            DateTime day;
            bool timed = false;
            string time = null;
            if (!string.IsNullOrEmpty(sDate))
            {
                if (!TryDate(sDate, out day)) return null;
            }
            else
            {
                // timestamp 官方口径是秒级字符串（"1602504000"）；兼容数字字面量
                double ts = -1;
                object tv = Json.Val(st, "timestamp");
                if (tv is string)
                {
                    if (!double.TryParse((string)tv, NumberStyles.Float, CultureInfo.InvariantCulture, out ts)) ts = -1;
                }
                else ts = Json.Num(st, "timestamp", -1);
                if (ts <= 0) return null;
                DateTime utc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(ts);
                DateTime local;
                try { local = TimeZoneInfo.ConvertTimeFromUtc(utc, zone); }
                catch { return null; }
                day = local.Date;
                timed = true;
                time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
            }

            // 标记解析：仅认「[刻豆]」开头描述里的 倒数 / 提前N；用户清空描述时
            // 由对账层的标记丢失保护兜底（不降级、不震荡）
            string desc = Json.Str(ev, "description") ?? "";
            bool marked = desc.IndexOf(MarkTag, StringComparison.Ordinal) >= 0;
            bool cd = marked && desc.IndexOf(MarkCountdown, StringComparison.Ordinal) >= 0;
            int adv = 0;
            if (marked)
            {
                int ai = desc.IndexOf(MarkAdvance, StringComparison.Ordinal);
                if (ai >= 0)
                    for (int k = ai + MarkAdvance.Length; k < desc.Length && k <= ai + MarkAdvance.Length + 1; k++)
                    {
                        if (desc[k] < '0' || desc[k] > '9') break;
                        adv = adv * 10 + (desc[k] - '0');
                    }
            }

            // 重复规则：仅识别最简单的公历每年（FREQ=YEARLY[;INTERVAL=1]，无 COUNT/
            // UNTIL/BY* 附加部件）；其余规则（每周/每工作日/自定义…）本地无表达 → 不可管理
            string rec = (Json.Str(ev, "recurrence") ?? "").Trim();
            bool yearly = false;
            if (rec.Length > 0)
            {
                string rl = rec.ToUpperInvariant();
                yearly = rl.Contains("FREQ=YEARLY") && rl.IndexOf("COUNT", StringComparison.Ordinal) < 0
                    && rl.IndexOf("UNTIL", StringComparison.Ordinal) < 0
                    && rl.IndexOf("BYDAY", StringComparison.Ordinal) < 0
                    && rl.IndexOf("BYMONTHDAY", StringComparison.Ordinal) < 0
                    && rl.IndexOf("BYSETPOS", StringComparison.Ordinal) < 0
                    && rl.IndexOf("BYWEEKNO", StringComparison.Ordinal) < 0
                    && rl.IndexOf("BYYEARDAY", StringComparison.Ordinal) < 0
                    && ParseInterval(rl) <= 1;
                if (!yearly) return "";
            }

            // 跨天：全天且结束日（按写入侧同一含端语义换算）晚于开始日
            DateTime end = DateTime.MinValue;
            if (!timed && !string.IsNullOrEmpty(eDate))
            {
                DateTime e2;
                if (TryDate(eDate, out e2)) end = AllDayEndIn(e2.Date);
            }
            bool multi = !timed && end > day;

            // 组装 AgendaItem 并走 BuildLine → 与本地规范形完全同源（同一份解析/生成代码）
            AgendaItem it = new AgendaItem();
            it.Text = title;
            if (timed) it.Time = time;
            if (cd) { it.Countdown = true; it.Date = day; }
            else if (yearly)
            {
                it.SolarMonth = day.Month; it.SolarDay = day.Day;
                it.Date = day; // 发生日（运行时口径；BuildLine 的每年前缀只取月日）
            }
            else
            {
                it.Date = day;
                if (multi) it.EndDate = end;
            }
            if (adv > 0) it.AdvanceDays = adv;
            return AgendaStore.BuildLine(it);
        }

        // ---------- 规范形行 → 事件请求体 ----------

        // 规范形行 → 创建/更新日程的请求体 JSON（整段 body，调用方直接 POST/PATCH）。
        // 返回 null：农历条目（决策：跳过不同步）或解析失败——绝不往日历写垃圾。
        // today（主时区的今天）供每年条目锚定"下一次发生日"（RRULE 需要具体开始日期）
        public static string LineToEventBody(string canonicalLine, TimeZoneInfo zone, DateTime today)
        {
            AgendaItem it = AgendaStore.ParseLine(canonicalLine);
            if (it == null) return null;
            if (it.LunarMonth > 0) return null;

            DateTime startDay = it.Date;
            if (it.SolarMonth > 0)
            {
                startDay = NextOccurrence(it.SolarMonth, it.SolarDay, today);
                if (startDay == DateTime.MinValue) return null;
            }

            var sb = new StringBuilder();
            sb.Append("{\"summary\":").Append(Json.Encode(it.Text));
            string desc = DescribeMarker(it);
            if (desc.Length > 0) sb.Append(",\"description\":").Append(Json.Encode(desc));
            sb.Append(",\"need_notification\":false");

            // 时间：带时间（HH:mm）→ 秒级时间戳 + 主时区 IANA（本地无时长概念，
            // 默认 1 小时——回读只取开始时间，时长丢弃）；全天 → date（RFC3339）
            if (it.Time != null)
            {
                int hh, mm;
                if (!TryHm(it.Time, out hh, out mm)) return null;
                string iana = FeishuApi.IanaTz(zone.Id);
                long startTs = ToUnix(startDay.AddHours(hh).AddMinutes(mm), zone);
                sb.Append(",\"start_time\":{\"timestamp\":\"").Append(startTs)
                  .Append("\",\"timezone\":\"").Append(iana).Append("\"}");
                sb.Append(",\"end_time\":{\"timestamp\":\"").Append(startTs + 3600)
                  .Append("\",\"timezone\":\"").Append(iana).Append("\"}");
            }
            else
            {
                DateTime lastDay = it.EndDate > it.Date ? it.EndDate : startDay;
                sb.Append(",\"start_time\":{\"date\":\"").Append(AgendaStore.ItDate(startDay)).Append("\"}");
                sb.Append(",\"end_time\":{\"date\":\"").Append(AgendaStore.ItDate(AllDayEndOut(lastDay))).Append("\"}");
            }

            // 公历每年 → FREQ=YEARLY（按开始日期的月日每年重复；农历行上面已拦截）
            if (it.SolarMonth > 0) sb.Append(",\"recurrence\":\"FREQ=YEARLY\"");
            sb.Append("}");
            return sb.ToString();
        }

        // 事件描述标记：倒数/提前N 需要无损往返；一次性/跨天/每年天然可还原，
        // 不写标记（用户在飞书端看到的描述保持干净）
        public static string DescribeMarker(AgendaItem it)
        {
            if (it == null || (!it.Countdown && it.AdvanceDays <= 0)) return "";
            var sb = new StringBuilder(MarkTag);
            if (it.Countdown) sb.Append(MarkCountdown);
            if (it.AdvanceDays > 0) sb.Append(MarkAdvance).Append(it.AdvanceDays.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        // 每年条目的下一次发生日（≥today；02-29 平年自动跳到下一个闰年，最多隔 8 年）
        public static DateTime NextOccurrence(int month, int day, DateTime today)
        {
            for (int y = 0; y <= 8; y++)
            {
                try
                {
                    DateTime d = new DateTime(today.Year + y, month, day);
                    if (d.Date >= today.Date) return d;
                }
                catch { } // 02-29 平年：DateTime 构造抛出 → 试下一年
            }
            return DateTime.MinValue;
        }

        // ---------- 对账（规则表，纯函数）----------

        // 一条远端事件的对账输入
        internal struct RemoteEvent
        {
            public string Id;   // event_id
            public string Line; // EventToLine 结果：规范形行 / ""=不可管理
        }

        // 对账计划。执行顺序（引擎职责）：CreateLines 远端新建（幂等键）→
        // Patch 远端更新 → DeleteIds 远端删除；本地一次 ReplaceAll 提交
        // （local − RemoveLocal + AddLocal）；状态以 NewState+新建所得 id 落盘
        internal sealed class CalPlan
        {
            public readonly List<string> CreateLines = new List<string>(); // 远端新建（本地新增行）
            public readonly List<string> PatchIds = new List<string>();    // 远端更新（③ 同标题判编辑）
            public readonly List<string> PatchLines = new List<string>();  //   与 PatchIds 平行
            public readonly List<string> DeleteIds = new List<string>();   // 远端删除（⑤传播/⑨去重）
            public readonly List<string> RemoveLocal = new List<string>(); // 本地移除（远端已删/已改）
            public readonly List<string> AddLocal = new List<string>();    // 本地新增（远端导入/回传）
            public readonly Dictionary<string, string> NewState = new Dictionary<string, string>(); // eventId → 行（""=不可管理）
            public bool GuardTripped;   // ⑩ 误删守卫：拒绝执行本轮
            public int Imported;        // ⑦ 远端导入条数（状态文本）
            public int Uploaded;        // ⑧ 新建上传条数
            public int DeletedCount { get { return DeleteIds.Count; } }
        }

        // 对账规则表（v1.5 决策，与旧表格方向「宁多勿丢」哲学一致）：
        //   ① 两端未改 → 同步（状态保持）
        //   ② 远端改+本地未改 → 本地采纳
        //   ③ 本地"编辑"（同标题候选唯一）+远端未改 → 远端 PATCH（保住事件身份）
        //   ④ 双改 → 两版都保留（远端版导入本地；本地版经⑧新建为独立事件）
        //   ⑤ 单端删+对端未改 → 删除传播
        //   ⑥ 单端删+对端改 → 编辑胜过删除（改的一侧传播）
        //   ⑦ 远端新事件 → 导入本地；行已在本地则仅采纳（重装/重连自愈）
        //   ⑧ 本地新行 → 远端新建（农历/不可表达行除外）
        //   ⑨ 远端同值重复事件 → 留 id 最小者，删余
        //   ⑩ 误删守卫：待删事件 > max(5, 远端一半) 且状态非空 → 拒绝本轮
        public static CalPlan Reconcile(List<string> local, List<RemoteEvent> remote,
            Dictionary<string, string> state)
        {
            var plan = new CalPlan();
            var localSet = new HashSet<string>(local ?? new List<string>());
            var known = new HashSet<string>(localSet); // localSet ∪ AddLocal（防重复导入/新建）

            // 状态值集合（非空=被管理的行；""=不可管理占位）
            var stateVals = new HashSet<string>();
            int managedCount = 0;
            if (state != null)
                foreach (KeyValuePair<string, string> kv in state)
                {
                    if (kv.Value.Length > 0) { stateVals.Add(kv.Value); managedCount++; }
                }

            // 远端索引
            var remoteById = new Dictionary<string, string>();
            var remoteIdsByLine = new Dictionary<string, List<string>>();
            if (remote != null)
                foreach (RemoteEvent r in remote)
                {
                    remoteById[r.Id] = r.Line;
                    if (r.Line.Length > 0)
                    {
                        List<string> l;
                        if (!remoteIdsByLine.TryGetValue(r.Line, out l)) { l = new List<string>(); remoteIdsByLine[r.Line] = l; }
                        l.Add(r.Id);
                    }
                }

            // 本地新增候选 = L − 状态值（农历行永不进日历：决策，剔除；⑦③⑧ 逐步消费）
            var addedLocal = new HashSet<string>(localSet);
            addedLocal.ExceptWith(stateVals);
            addedLocal.RemoveWhere(IsLunarLine);

            // ---- 第一遍：按状态走查（①–⑥）----
            if (state != null)
                foreach (KeyValuePair<string, string> kv in state)
                {
                    string id = kv.Key, sv = kv.Value;
                    string rv;
                    bool remoteExists = remoteById.TryGetValue(id, out rv);
                    if (!remoteExists)
                    {
                        // 远端事件没了（用户在手机上删除）
                        if (sv.Length == 0) continue; // 不可管理占位：随手丢弃
                        if (localSet.Contains(sv))
                        {
                            plan.RemoveLocal.Add(sv);        // ⑤ 本地未改 → 删除传播
                        }
                        // 本地已删/已编辑（sv ∉ L）：编辑胜过删除——编辑版经⑧新建；
                        // 纯删除则两端一致。两种情况状态都不再保留该 id
                        continue;
                    }
                    if (sv.Length == 0)
                    {
                        // 不可管理事件仍在：状态保持；用户改成了可表达的形式 → 按新事件导入
                        if (rv.Length > 0 && known.Add(rv)) plan.AddLocal.Add(rv);
                        plan.NewState[id] = rv;
                        continue;
                    }
                    if (rv.Length == 0)
                    {
                        // 被管理的行被改成了复杂重复规则：接受远端变更——本地旧行移除，
                        // 事件保留为不可管理（不删用户在手机上建的重复规则）
                        if (localSet.Contains(sv)) plan.RemoveLocal.Add(sv);
                        plan.NewState[id] = "";
                        continue;
                    }
                    if (rv == sv)
                    {
                        if (localSet.Contains(sv))
                        {
                            plan.NewState[id] = sv; // ① 同步
                        }
                        else
                        {
                            // ③/⑤ 本地删除或编辑（sv ∉ L）：同标题候选唯一 → 判编辑 PATCH，
                            // 否则判删除传播
                            string c = FindEditCandidate(addedLocal, sv);
                            if (c != null)
                            {
                                plan.PatchIds.Add(id);
                                plan.PatchLines.Add(c);
                                plan.NewState[id] = c;
                                addedLocal.Remove(c);
                            }
                            else
                            {
                                plan.DeleteIds.Add(id); // ⑤ 本地已删 → 删除传播
                            }
                        }
                    }
                    else
                    {
                        // 标记丢失保护：远端把倒数/提前N 事件的描述清空（飞书端编辑会带出
                        // 描述），反推行只剩日期+标题 → 视为未改，保留本地富格式，防降级震荡
                        if (localSet.Contains(sv) && rv == WithoutMarker(sv))
                        {
                            plan.NewState[id] = sv; // 当作 ① 同步
                            continue;
                        }
                        // ②/④/⑥ 远端已改
                        plan.NewState[id] = rv;
                        if (localSet.Contains(sv))
                        {
                            plan.RemoveLocal.Add(sv); // ② 本地未改 → 采纳远端版
                            if (known.Add(rv)) plan.AddLocal.Add(rv);
                        }
                        else
                        {
                            // ④/⑥ 本地也改了（或已删）→ 两版都保留/编辑胜过删除：
                            // 远端版导入本地；本地版（若有）经⑧新建为独立事件
                            if (known.Add(rv)) plan.AddLocal.Add(rv);
                        }
                    }
                }

            // ---- 第二遍：不在状态里的远端事件（⑦ 新事件 / 采纳）----
            if (remote != null)
                foreach (RemoteEvent r in remote)
                {
                    if (plan.NewState.ContainsKey(r.Id)) continue; // 第一遍已定
                    if (r.Line.Length == 0) { plan.NewState[r.Id] = ""; continue; } // 不可管理：占位
                    plan.NewState[r.Id] = r.Line;
                    if (known.Add(r.Line))
                    {
                        plan.AddLocal.Add(r.Line);
                        plan.Imported++;
                    }
                    // 行已在本地（重装/重连）：仅采纳进状态，不导入不新建
                }

            // ---- 第三遍：剩余本地新增（⑧ 新建上传）----
            foreach (string c in addedLocal)
            {
                plan.CreateLines.Add(c);
                plan.Uploaded++;
            }

            // ---- ⑨ 同值重复事件：留 id 最小者（稳定），删余 ----
            foreach (KeyValuePair<string, List<string>> kv in remoteIdsByLine)
            {
                List<string> ids = kv.Value;
                if (ids.Count <= 1) continue;
                ids.Sort(StringComparer.Ordinal);
                for (int i = 1; i < ids.Count; i++)
                    if (!plan.DeleteIds.Contains(ids[i])) plan.DeleteIds.Add(ids[i]);
            }

            // 待删 id 从状态里移除（⑤传播/⑨去重的出口）
            foreach (string did in plan.DeleteIds) plan.NewState.Remove(did);

            // ---- ⑩ 误删守卫（疑似列表截断信号；引擎据此触发一次远端复核，见 SyncOnce）----
            // 状态非空且本轮删除动作（远端删事件 + 本地删行）超过 max(5, 远端一半)，
            // 或远端一个事件都没有却要删本地行 → 高度疑似事件列表被截断/日历被清空。
            // 注意：手机端批量清理日程也会命中同一信号（值信号无法区分两者），
            // 因此这里只是"待确认"，引擎复核两次读取一致后照常放行——绝不永久卡死正常使用
            int remoteCount = remote == null ? 0 : remote.Count;
            plan.GuardTripped = managedCount > 0
                && (plan.DeleteIds.Count + plan.RemoveLocal.Count > Math.Max(5, remoteCount / 2)
                    || (remoteCount == 0 && plan.RemoveLocal.Count > 0));
            return plan;
        }

        // 标记丢失保护配套（纯函数）：去掉倒数/提前N 前缀后的规范形——远端描述被清空时
        // 反推行恰等于它，即"只是标记丢了"
        internal static string WithoutMarker(string canonicalLine)
        {
            AgendaItem it = AgendaStore.ParseLine(canonicalLine);
            if (it == null) return canonicalLine;
            if (!it.Countdown && it.AdvanceDays <= 0) return canonicalLine;
            AgendaItem c = new AgendaItem();
            c.Date = it.Date; c.EndDate = it.EndDate;
            c.SolarMonth = it.SolarMonth; c.SolarDay = it.SolarDay;
            c.LunarMonth = it.LunarMonth; c.LunarDay = it.LunarDay;
            c.Text = it.Text; c.Time = it.Time;
            return AgendaStore.BuildLine(c);
        }

        // ③ 编辑判定（保守启发式）：新增候选里找"同标题"的行——改日期/时间而标题不变
        // 是最常见编辑，判为编辑（PATCH 保住事件身份）；标题也变了 → 删除+新建（数据
        // 不丢，只多一次事件重建）。候选唯一才判编辑，多个同标题候选不猜
        internal static string FindEditCandidate(HashSet<string> addedLocal, string oldLine)
        {
            AgendaItem oldIt = AgendaStore.ParseLine(oldLine);
            if (oldIt == null) return null;
            string found = null;
            foreach (string c in addedLocal)
            {
                if (IsLunarLine(c)) continue;
                AgendaItem it = AgendaStore.ParseLine(c);
                if (it == null || it.Text != oldIt.Text) continue;
                if (found != null) return null; // 多候选不猜
                found = c;
            }
            return found;
        }

        // 农历行判定（永不进日历的行）
        internal static bool IsLunarLine(string line)
        {
            AgendaItem it = AgendaStore.ParseLine(line);
            return it != null && it.LunarMonth > 0;
        }

        // ---------- 小工具（纯函数）----------

        private static bool TryDate(string s, out DateTime d)
        {
            return DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);
        }

        private static bool TryHm(string s, out int hh, out int mm)
        {
            hh = 0; mm = 0;
            int i = (s ?? "").IndexOf(':');
            if (i <= 0) return false;
            return int.TryParse(s.Substring(0, i), NumberStyles.Integer, CultureInfo.InvariantCulture, out hh)
                && int.TryParse(s.Substring(i + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out mm)
                && hh >= 0 && hh <= 23 && mm >= 0 && mm <= 59;
        }

        // 本地墙上时间 → 秒级 Unix 时间戳（按指定时区；DST 由 TimeZoneInfo 处理）
        public static long ToUnix(DateTime localDt, TimeZoneInfo zone)
        {
            DateTime utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localDt, DateTimeKind.Unspecified), zone);
            return (long)(utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        // RRULE 里的 INTERVAL=（缺省 1；解析不出按 1）
        private static int ParseInterval(string rruleUpper)
        {
            const string key = "INTERVAL=";
            int i = rruleUpper.IndexOf(key, StringComparison.Ordinal);
            if (i < 0) return 1;
            int v = 0; bool any = false;
            for (int k = i + key.Length; k < rruleUpper.Length; k++)
            {
                if (rruleUpper[k] < '0' || rruleUpper[k] > '9') break;
                v = v * 10 + (rruleUpper[k] - '0'); any = true;
            }
            return any ? v : 1;
        }
    }

    // 同步引擎：日历事件值对账 + 轮询。由 _bgTimer（15s）触发 MaybePoll 节流，
    // 实际网络操作在 ThreadPool；完成后切回 UI 线程刷新日程/弹气泡
    internal static class FeishuSync
    {
        // C3：事件映射状态（eventId → 规范形行；""=不可管理占位）。值对账天然幂等：
        // 状态丢失只退化为"重新采纳"（⑦），不会产生重复事件或误删——因此不需要
        // 旧表格方向的三方合并快照与 pending 机制
        public static readonly string CalStatePath = Path.Combine(AgendaStore.DataDir, "feishu-calendar-state.txt");

        private static DateTime _lastPoll = DateTime.MinValue;
        private static bool _busy;
        private static DateTime _pushDue = DateTime.MinValue;   // 编辑后尽快推送
        private static DateTime _lastErrNotify = DateTime.MinValue; // 同一错误 30 分钟内只弹一次
        private static string _lastErrText = "";

        // F2/F3：最近一轮 fatal 的错误分类，与 Settings.FeishuLastError 同步设置/清空
        //（见 SetFatal/ClearErrorState）。界面直接读它即可，无须重复分类
        internal static FeishuErrorKind LastErrorKind = FeishuErrorKind.None;

        // ClockForm 注入的 UI 钩子（已在 UI 线程调用）：气泡通知 / 日程变更刷新
        internal static Action<string, string> Notify;
        internal static Action ApplyUi;

        // 日程编辑器保存后立即推送（不影响轮询节流）
        public static void PushSoon() { if (Settings.FeishuEnabled) _pushDue = DateTime.Now; }

        public static void MaybePoll(ClockForm clock)
        {
            if (!Settings.FeishuEnabled) return;
            if (Settings.FeishuAppId.Length == 0 || Settings.FeishuSecretEnc.Length == 0) return;
            if (Settings.FeishuCalId.Length == 0) return;
            if (_busy) return;
            int intervalMin = Settings.FeishuPollMinutes;
            if (intervalMin < 1) intervalMin = 2;
            bool due = _pushDue != DateTime.MinValue || (DateTime.Now - _lastPoll).TotalMinutes >= intervalMin;
            if (!due) return;
            _busy = true;
            _lastPoll = DateTime.Now;
            _pushDue = DateTime.MinValue;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                bool changed = false, fatal = false;
                string msg = SyncOnce(out changed, out fatal);
                try
                {
                    clock.BeginInvoke((MethodInvoker)delegate
                    {
                        if (changed && ApplyUi != null) { try { ApplyUi(); } catch { } }
                        if (Notify != null)
                        {
                            // F6：fatal 优先于 changed——远端拉到了变更、随后本地上传失败时
                            //（changed=true && fatal=true），旧逻辑会以成功标题「飞书同步」
                            // 弹出且绕过 30 分钟节流（日志里 1248 条带成功标题的失败消息
                            // 的来源）。现在只要 fatal 就按失败标题走节流，无论 changed
                            if (PreferFailureNotify(changed, fatal))
                            {
                                if (msg != _lastErrText || (DateTime.Now - _lastErrNotify).TotalMinutes > 30)
                                {
                                    _lastErrText = msg;
                                    _lastErrNotify = DateTime.Now;
                                    Notify("飞书同步失败", msg);
                                }
                            }
                            else if (changed) Notify("飞书同步", msg);
                        }
                    });
                }
                catch { }
                _busy = false;
            });
        }

        // F6：通知形态判定（纯函数，--selftest 覆盖）——fatal 一律按失败通知处理，
        // 无论该轮是否伴随内容变更
        internal static bool PreferFailureNotify(bool changed, bool fatal)
        {
            return fatal;
        }

        // ---------- F2：错误状态持久化（fatal 出口统一收口，杜绝漏路径） ----------

        // fatal 返回统一经此收口：写 Settings.FeishuLastError / FeishuLastErrorAt /
        // LastErrorKind 并立即落盘。错误分类默认按消息文本 + 最近 HTTP 状态/业务码推断
        private static string SetFatal(out bool fatal, string msg)
        {
            return SetFatal(out fatal, msg, ClassifyError(msg, FeishuApi.LastStatus, FeishuApi.LastBizCode));
        }

        // 显式指定分类的重载：用于不经网络的本地失败（快照/文件锁/本地 IO 等，
        // 此时 FeishuApi.LastStatus 是上一轮的残留值，自动推断不可靠）。
        // R3a：所有 fatal 路径（两个重载最终都到这里）都把分类名持久化——界面判断
        // "是否提供修复按钮"以 Settings.FeishuLastErrorKind 为准
        private static string SetFatal(out bool fatal, string msg, FeishuErrorKind kind)
        {
            fatal = true;
            RecordError(kind, msg);
            return msg;
        }

        // V4：失败状态落盘的内核（SetFatal 复用）。Repair 在同步之前就失败（鉴权/探测/
        // 补列）时也经此记录——否则弹窗反馈行显示新错误、状态卡仍按旧的 FeishuLastError
        // 给提示，最长要等下一轮轮询才纠正
        private static void RecordError(FeishuErrorKind kind, string msg)
        {
            Settings.FeishuLastError = msg ?? "";
            Settings.FeishuLastErrorAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            Settings.FeishuLastErrorKind = kind.ToString();
            LastErrorKind = kind;
            Settings.Save();
        }

        // 成功/重连/断开时清空错误状态（含持久化的分类名）。成功路径本就每轮
        // Settings.Save() 写 FeishuLastSync，写盘节奏不变（F2）
        private static void ClearErrorState()
        {
            Settings.FeishuLastError = "";
            Settings.FeishuLastErrorAt = "";
            Settings.FeishuLastErrorKind = "";
            LastErrorKind = FeishuErrorKind.None;
        }

        // 单次完整同步（轮询与"立即同步"共用，须在后台线程调用）。
        // changed=本地或远端内容发生变更；fatal=失败（保留旧快照，下次自动重试）。
        // 返回状态文本（成功时同时写入 Settings.FeishuLastSync）。
        // F2：所有 fatal 返回统一经 SetFatal 持久化错误状态，成功路径清空之
        public static string SyncOnce(out bool changed, out bool fatal)
        {
            lock (_syncLock) { return SyncOnceInner(out changed, out fatal); }
        }

        private static readonly object _syncLock = new object();

        private static string SyncOnceInner(out bool changed, out bool fatal)
        {
            changed = false;
            fatal = false;
            if (Settings.FeishuCalId.Length == 0)
            {
                // F2：配置缺失也是 fatal，落持久化错误状态（分类显式 Other——此时没有
                // 任何网络调用，LastStatus 是残留值，文本自动推断不可靠）
                return SetFatal(out fatal, "尚未连接飞书日历，请先在 设置 → 飞书同步 中完成连接", FeishuErrorKind.Other);
            }
            string token = FeishuApi.GetToken(false);
            if (token == null) return SetFatal(out fatal, FeishuApi.LastError);

            TimeZoneInfo zone = MainClock.Zone;
            DateTime today = MainClock.Now.Date;

            // 1) 拉远端全量事件（固定大窗口 + 分页，规避"无窗口不分页截断"被误判为删除）
            var rIds = new List<string>();
            var rEvs = new List<Dictionary<string, object>>();
            if (!FeishuApi.EventsList(Settings.FeishuCalId, rIds, rEvs))
            {
                // R2 同款策略：先按原始错误（未装饰的 LastError + HTTP 状态/业务码）分类，
                // 仅 CalendarMissing 才追加"日历可能被删除"提示——超时/权限等失败保持原文
                FeishuErrorKind loadKind = ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode);
                return SetFatal(out fatal, DecorateLoadError(FeishuApi.LastError, loadKind), loadKind);
            }

            // 2) 反推规范形行（cancelled/无标题 → 当作不存在；复杂重复 → 空串占位）
            var remote = new List<FeishuCalMap.RemoteEvent>();
            for (int i = 0; i < rIds.Count; i++)
            {
                string line = FeishuCalMap.EventToLine(rEvs[i], zone);
                if (line == null) continue;
                remote.Add(new FeishuCalMap.RemoteEvent { Id = rIds[i], Line = line });
            }

            // 3) 映射状态（日历对不上 → 作废重来，进入 ⑦ 采纳模式，防误删）
            Dictionary<string, string> state = LoadCalState(Settings.FeishuCalId);

            // 4) 本地提交事务（审查 S02 同款）：远端请求在锁外，"读本地 → 对账 → 落盘"
            // 在同一临界区内完成。临界区只含本地文件操作与纯函数，不含网络请求
            FeishuCalMap.CalPlan plan;
            int localTotal;
            {
                bool acquired;
                using (IDisposable lk = AgendaStore.TryAcquireFileLock(out acquired))
                {
                    if (!acquired)
                    {
                        return SetFatal(out fatal, "agenda.txt 正被其他写入方占用，本轮同步已跳过（稍后自动重试）。", FeishuErrorKind.Other);
                    }
                    List<string> localRaw;
                    if (!AgendaStore.TryValidLines(out localRaw))
                    {
                        return SetFatal(out fatal, "读取本地日程失败，本轮同步已跳过：" + (AgendaStore.LoadError ?? "IO 错误"), FeishuErrorKind.Other);
                    }
                    List<string> local = AgendaStore.CanonicalLines(localRaw);
                    plan = FeishuCalMap.Reconcile(local, remote, state);
                    if (plan.GuardTripped)
                    {
                        // ⑩ 误删守卫：疑似事件列表被截断/日历被清空 → 复核一次远端读取。
                        // 两次一致 = 真删除（用户在手机上清理了日程），放行执行；不一致 =
                        // 列表异常，本轮拒绝。手机端批量清理只会多花一次读取，不会被卡死
                        var cIds = new List<string>();
                        var cEvs = new List<Dictionary<string, object>>();
                        if (!FeishuApi.EventsList(Settings.FeishuCalId, cIds, cEvs))
                        {
                            FeishuErrorKind ck = ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode);
                            return SetFatal(out fatal, "远端读取复核失败：" + FeishuApi.LastError, ck);
                        }
                        var second = new Dictionary<string, string>();
                        for (int ci = 0; ci < cIds.Count; ci++)
                        {
                            string cl = FeishuCalMap.EventToLine(cEvs[ci], zone);
                            if (cl == null) continue;
                            second[cIds[ci]] = cl;
                        }
                        var first = new Dictionary<string, string>();
                        foreach (FeishuCalMap.RemoteEvent rr in remote) first[rr.Id] = rr.Line;
                        bool sameFetch = first.Count == second.Count;
                        if (sameFetch)
                            foreach (KeyValuePair<string, string> kv in first)
                            {
                                string sv2;
                                if (!second.TryGetValue(kv.Key, out sv2) || sv2 != kv.Value) { sameFetch = false; break; }
                            }
                        if (!sameFetch)
                            return SetFatal(out fatal, "两次读取日历结果不一致（疑似事件列表被截断或日历正在被修改），已拒绝本轮同步以防误删；稍后会自动重试。如确要清空日历，请在设置中断开后重新连接", FeishuErrorKind.Other);
                        // 复核一致：按真实删除放行
                    }
                    localTotal = local.Count;
                    if (plan.RemoveLocal.Count > 0 || plan.AddLocal.Count > 0)
                    {
                        var removed = new HashSet<string>(plan.RemoveLocal);
                        var final = new List<string>();
                        var seenFinal = new HashSet<string>();
                        foreach (string s in local) if (!removed.Contains(s) && seenFinal.Add(s)) final.Add(s);
                        foreach (string s in plan.AddLocal) if (seenFinal.Add(s)) final.Add(s);
                        if (!AgendaStore.ReplaceAll(final))
                        {
                            return SetFatal(out fatal, "写入本地日程失败，本轮同步已跳过：" + (AgendaStore.LoadError ?? "IO 错误"), FeishuErrorKind.Other);
                        }
                        changed = true;
                    }
                }
            }

            // 5) 远端操作：新建（幂等键防重）→ 更新 → 删除。任何失败 → fatal（映射状态
            // 不落，下轮以实际远端重新对账收敛；幂等键保证重试不产生重复事件）
            foreach (string line in plan.CreateLines)
            {
                string body = FeishuCalMap.LineToEventBody(line, zone, today);
                if (body == null) continue; // 农历/不可表达行对账层已剔除，防御性跳过
                string newId = FeishuApi.EventCreate(Settings.FeishuCalId, body, FeishuApi.IdemKey(Settings.FeishuCalId, line));
                if (newId == null) return SetFatal(out fatal, FeishuApi.LastError);
                plan.NewState[newId] = line;
                changed = true;
            }
            for (int i = 0; i < plan.PatchIds.Count; i++)
            {
                string body = FeishuCalMap.LineToEventBody(plan.PatchLines[i], zone, today);
                if (body == null) continue;
                if (!FeishuApi.EventPatch(Settings.FeishuCalId, plan.PatchIds[i], body))
                    return SetFatal(out fatal, FeishuApi.LastError);
                changed = true;
            }
            foreach (string did in plan.DeleteIds)
            {
                if (!FeishuApi.EventDelete(Settings.FeishuCalId, did))
                    return SetFatal(out fatal, FeishuApi.LastError);
                changed = true;
            }

            // 6) 映射状态落盘（C3：写失败不是灾难——下轮经 ⑦ 采纳重新对账，不产生重复事件）
            if (!SaveCalState(plan.NewState, Settings.FeishuCalId))
            {
                return SetFatal(out fatal, "同步已应用，但映射状态写入失败——下轮同步将自动重新对账（值对账幂等，不会产生重复事件）。", FeishuErrorKind.Other);
            }

            Settings.FeishuLastSync = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            ClearErrorState(); // F2：成功即清空 FeishuLastError/At 与 LastErrorKind（Save 在下一行，写盘节奏不变）
            Settings.Save();
            int managed = 0;
            foreach (KeyValuePair<string, string> kv in plan.NewState) if (kv.Value.Length > 0) managed++;
            string head = "已是最新，飞书日历 " + managed + " 条日程（本地 " + localTotal + "）";
            if (plan.Imported > 0 || plan.Uploaded > 0 || plan.DeletedCount > 0 || plan.PatchIds.Count > 0)
            {
                head = "已同步，飞书日历 " + managed + " 条日程";
                if (plan.Imported > 0) head += " · 拉取 " + plan.Imported;
                if (plan.Uploaded > 0) head += " · 上传 " + plan.Uploaded;
                if (plan.PatchIds.Count > 0) head += " · 更新 " + plan.PatchIds.Count;
                if (plan.DeletedCount > 0) head += " · 删除 " + plan.DeletedCount;
            }
            return head;
        }

        // ---------- F4：连接 / 修复 / 立即同步 / 断开（统一返回 FeishuOutcome） ----------

        private static FeishuOutcome OutcomeFail(FeishuErrorKind kind, string msg)
        {
            FeishuOutcome oc = new FeishuOutcome();
            oc.Ok = false;
            oc.Changed = false;
            oc.Kind = kind;
            oc.Message = msg;
            return oc;
        }

        private static FeishuOutcome OutcomeOk(bool changed, string msg)
        {
            FeishuOutcome oc = new FeishuOutcome();
            oc.Ok = true;
            oc.Changed = changed;
            oc.Kind = FeishuErrorKind.None;
            oc.Message = msg;
            return oc;
        }

        // 向导"连接"（F4/R1/R4/R6 重做日历版）：候选凭据先行鉴权（a，鉴权失败按真实
        // 原因分类）→ 已有日历探活复用（b，仅日历真被删才重建）→ 手机号换 open_id
        // 并授权 ACL（writer，手机端可编辑）→ 重建全程用局部变量、就绪后一次性落盘（c）
        // → 首次全量对账。无用户交互。allowCreate=false 时日历不存在直接失败、绝不建。
        // 任何一步失败都不改动 Feishu* 设置——不再出现"错 Secret 覆盖正确凭据"
        public static FeishuOutcome Connect(string appId, string secret, string mobile, bool allowCreate)
        {
            if (appId == null || appId.Trim().Length == 0) return OutcomeFail(FeishuErrorKind.Other, "App ID 不能为空");
            bool hasNewSecret = secret != null && secret.Length > 0;
            if (!hasNewSecret && Settings.FeishuSecretEnc.Length == 0) return OutcomeFail(FeishuErrorKind.Other, "App Secret 不能为空");
            string appIdNorm = appId.Trim();
            // Secret 留空 = 沿用已保存凭据（解密失败让用户重填，不改任何设置）
            string secretPlain = hasNewSecret ? secret : Settings.FeishuSecret;
            if (secretPlain == null || secretPlain.Length == 0)
                return OutcomeFail(FeishuErrorKind.Credential, "已保存的凭据解密失败，请重新填写 App Secret");

            // F4a/R6：鉴权用候选 App ID/Secret、不经 Settings；失败时任何设置都不动。
            // Kind 按真实原因分类——网络超时归 Network 而非 Credential（界面不再误报
            // "凭据无效"），只有拿不准（Other/None）才按凭据问题报
            string token = FeishuApi.GetTokenWith(appIdNorm, secretPlain);
            if (token == null)
            {
                FeishuErrorKind authKind = ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode);
                if (authKind == FeishuErrorKind.None || authKind == FeishuErrorKind.Other) authKind = FeishuErrorKind.Credential;
                return OutcomeFail(authKind, FeishuApi.LastError + "\n请检查 App ID / App Secret，以及应用是否已启用");
            }

            // R4：从这里起缓存里已是候选应用的 token。提交前任何一步失败都要失效缓存
            //（Settings 可能仍是旧凭据，错位会让后台轮询拿错 token 最长挂 2 小时）；
            // 提交成功后缓存与新凭据一致，无需失效
            bool committed = false;
            try
            {
                string enc = DpCred.Protect(secretPlain);
                if (enc.Length == 0) return OutcomeFail(FeishuErrorKind.Other, "凭据加密失败（DPAPI 不可用）");

                // F4c：日历/授权配置先进局部变量，全部就绪后才一次性写入 Settings
                string calId = Settings.FeishuCalId;

                // F4b：已配置过日历 → 探活复用。仅日历真被删（CalendarMissing）才重建；
                // Network/Permission/Other 保持配置原样、设置零改动直接失败——网络抖动
                // 不再触发重建出重复日历
                if (calId.Length > 0 && !FeishuApi.CalProbe(calId))
                {
                    FeishuErrorKind probeKind = ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode);
                    if (probeKind != FeishuErrorKind.CalendarMissing)
                        return OutcomeFail(probeKind, "确认同步日历失败：" + FeishuApi.LastError);
                    calId = ""; // 日历真被删了 → 重建
                }
                if (calId.Length == 0)
                {
                    if (!allowCreate)
                        return OutcomeFail(FeishuErrorKind.CalendarMissing, "同步日历不存在（可能已被删除）。请在飞书找回日历或断开后重新连接");
                    calId = FeishuApi.CalCreate(Brand.DisplayName + " · 日程");
                    if (calId == null)
                        return OutcomeFail(ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode), FeishuApi.LastError);
                }

                // 授权：手机号换 open_id（已有缓存且本次未填手机号 → 复用），然后加为
                // 日历成员（writer=编辑者，手机端可直接增删改日程，双向同步的根基）
                string openId = Settings.FeishuOpenId;
                string mobileNorm = mobile != null ? mobile.Trim() : "";
                if (mobileNorm.Length > 0 || openId.Length == 0)
                {
                    if (mobileNorm.Length == 0)
                        return OutcomeFail(FeishuErrorKind.Other, "请填写你的飞书手机号（用于把共享日历授权给你，数据只进你自己的租户）");
                    openId = FeishuApi.UserIdByMobile(mobileNorm);
                    if (openId == null)
                        return OutcomeFail(ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode), FeishuApi.LastError);
                }
                if (!FeishuApi.CalAclAdd(calId, openId))
                    return OutcomeFail(ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode), FeishuApi.LastError);

                // F4a/F4c：到这里鉴权、日历、授权全部就绪 → 一次性提交凭据与日历配置
                Settings.FeishuAppId = appIdNorm;
                Settings.FeishuSecretEnc = enc;
                Settings.FeishuCalId = calId;
                Settings.FeishuOpenId = openId;
                Settings.FeishuEnabled = true;
                ClearErrorState(); // F2：重连成功即清掉历史故障（随本次 Save 落盘）
                Settings.Save();
                committed = true; // R4：提交成功，缓存与新凭据一致

                bool changed, fatal;
                string msg = SyncOnce(out changed, out fatal);
                if (fatal) return OutcomeFail(LastErrorKind, "已连接，但首次同步失败：" + msg);
                return OutcomeOk(changed, "已连接并完成首次同步：" + msg +
                    "\n请在飞书客户端「日历」里订阅「" + Brand.DisplayName + " · 日程」，手机上即可查看与编辑");
            }
            finally
            {
                // R4：提交前的任何失败路径（探活/建日历/授权失败…）都失效共享 token
                // 缓存，杜绝"旧凭据配置 + 候选应用 token"错位
                if (!committed) FeishuApi.InvalidateToken();
            }
        }

        // F4d：修复路径（供界面"修复"入口调用）：鉴权 → 重新授权日历（ACL 可能被
        // 用户在飞书端移除，best-effort 补回）→ 立即同步。绝不建新日历——日历不存在
        // 返回 Kind=CalendarMissing，界面据此引导重新连接
        // V4：Repair 的失败出口——已连接（日历配置仍在）时把失败落到持久化错误状态，
        // 让状态卡/设置页与反馈行说同一件事；未连接时不碰（没有可纠正的卡片）。
        // SyncNow 之后的失败已由 SyncOnce 的 SetFatal 记录，不再经此重复落盘
        private static FeishuOutcome RepairFail(FeishuErrorKind kind, string msg)
        {
            if (Settings.FeishuCalId.Length > 0) RecordError(kind, msg);
            return OutcomeFail(kind, msg);
        }

        public static FeishuOutcome Repair()
        {
            if (Settings.FeishuAppId.Length == 0 || Settings.FeishuSecretEnc.Length == 0)
                return RepairFail(FeishuErrorKind.Credential, "尚未保存飞书凭据，请先在设置中完成连接");
            if (Settings.FeishuCalId.Length == 0)
                return RepairFail(FeishuErrorKind.CalendarMissing, "未配置同步日历，请断开后重新连接");
            string token = FeishuApi.GetToken(false);
            if (token == null)
            {
                // R6：鉴权失败按真实原因分类（网络超时≠凭据无效），拿不准才归 Credential
                FeishuErrorKind authKind = ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode);
                if (authKind == FeishuErrorKind.None || authKind == FeishuErrorKind.Other) authKind = FeishuErrorKind.Credential;
                return RepairFail(authKind, FeishuApi.LastError);
            }
            if (Settings.FeishuOpenId.Length > 0)
                FeishuApi.CalAclAdd(Settings.FeishuCalId, Settings.FeishuOpenId); // best-effort：失败不阻断
            FeishuOutcome sync = SyncNow();
            if (!sync.Ok) return OutcomeFail(sync.Kind, "已重新授权，但同步仍失败：" + sync.Message);
            return OutcomeOk(sync.Changed, "修复完成：" + sync.Message);
        }

        // F4e：界面"立即同步"入口——与 SyncOnce 同一实现，改为返回 FeishuOutcome，
        // 省去界面自行拼 (changed, fatal) 状态。须在后台线程调用
        public static FeishuOutcome SyncNow()
        {
            bool changed, fatal;
            string msg = SyncOnce(out changed, out fatal);
            if (fatal) return OutcomeFail(LastErrorKind, msg);
            return OutcomeOk(changed, msg);
        }

        // F4f：断开并清除全部飞书痕迹（凭据/日历配置/错误状态/映射状态）。
        // 本地日程文件与云端日历都不动；FeishuOpenId 保留（非敏感，重连时免填手机号，
        // 重新填入凭据即可复用原日历）
        public static void Disconnect()
        {
            Settings.FeishuEnabled = false;
            Settings.FeishuAppId = "";
            Settings.FeishuSecretEnc = "";
            Settings.FeishuCalId = "";
            Settings.FeishuLastSync = "";
            ClearErrorState(); // F2：断开即清空 FeishuLastError/At
            Settings.Save();
            DeleteCalState(); // 映射状态作废——重连后值对账会重新采纳，不产生重复事件
            _lastErrText = "";
            _lastErrNotify = DateTime.MinValue;
        }

        // ---------- U1/U2/U3：界面状态推导与文案（纯函数，--selftest 覆盖，无网络无副作用） ----------

        // U1：五态推导。规则（与任务书一致，顺序即优先级）：
        //   凭据 = FeishuAppId 与 FeishuSecretEnc 均非空；日历 = FeishuCalId 非空
        //   两者皆无 → Unconfigured；恰缺其一 → ConnectFailed（上次连接没走完）；
        //   齐全且未启用 → Paused（暂停优先于 Error：用户主动暂停时不该拿旧故障吓人）；
        //   齐全、启用且有持久化错误 → Error；齐全、启用 → Syncing
        internal static FeishuUiState DeriveState(bool hasCredentials, bool hasCalendar, bool enabled, string lastError)
        {
            if (!hasCredentials && !hasCalendar) return FeishuUiState.Unconfigured;
            if (!hasCredentials || !hasCalendar) return FeishuUiState.ConnectFailed;
            if (!enabled) return FeishuUiState.Paused;
            if (!string.IsNullOrEmpty(lastError)) return FeishuUiState.Error;
            return FeishuUiState.Syncing;
        }

        // U1：Error 态当前错误的分类。优先持久化的分类名（重启进程后仍可靠，R3a）；
        // 旧数据只有文本时按文本兜底分类（0 状态 0 业务码，ClassifyError 的纯文本路径）；
        // 仍拿不准 → Other（界面给"重试+修复并重试"组合）。注意：无错误时调用它得到
        // Other 是约定——界面只在 Error 态（FeishuLastError 非空）调用
        internal static FeishuErrorKind CurrentErrorKind()
        {
            FeishuErrorKind k = ParseErrorKind(Settings.FeishuLastErrorKind);
            if (k == FeishuErrorKind.None && !string.IsNullOrEmpty(Settings.FeishuLastError))
                k = ClassifyError(Settings.FeishuLastError, 0, 0);
            if (k == FeishuErrorKind.None) k = FeishuErrorKind.Other;
            return k;
        }

        // U2：设置页「飞书同步」行与弹窗共用的单行状态摘要。lastSync 为 yyyy-MM-dd HH:mm；
        // now 由调用方传入（纯函数——自测用固定 now，不依赖运行日）；Error 态把错误压成
        // 单行限 48 字防撑破行高
        internal static string StatusSummary(FeishuUiState state, string lastSync, int pollMinutes, string lastError, DateTime now)
        {
            switch (state)
            {
                case FeishuUiState.Unconfigured:
                    return "未配置 · 日程可同步到飞书日历（手机可看可改）";
                case FeishuUiState.ConnectFailed:
                    return "连接未完成 · 点击查看";
                case FeishuUiState.Paused:
                {
                    string s = "已连接 · 自动同步已暂停";
                    string t = ShortTime(lastSync, now);
                    if (t.Length > 0) s += " · 上次 " + t;
                    return s;
                }
                case FeishuUiState.Error:
                    return "同步失败：" + OneLineLimit(lastError, 48);
                default: // Syncing
                {
                    if (pollMinutes < 1) pollMinutes = 10; // 与 MaybePoll/新默认同规则：异常值回落 10 分钟（免费版额度友好）
                    string t = ShortTime(lastSync, now);
                    return "已连接 · 每 " + pollMinutes + " 分钟自动同步 · " + (t.Length > 0 ? "上次 " + t : "尚未同步");
                }
            }
        }

        // U3：Error 态按 Kind 的提示文案与按钮组合（纯函数，界面与 --selftest 共用）。
        //   offerRepair        → 界面出现 [修复并重试]（FeishuSync.Repair：重新授权 + 同步，不建日历）
        //   offerRecreate      → 界面出现 [重新连接并建日历]（需确认；仅日历真被删时）
        //   focusCredentials   → 界面出现 [更换凭据]（展开凭据区并聚焦 Secret）
        // BotMissing 特例：不提供修复——机器人能力只能在开发者后台手动添加，加完自动恢复
        internal static string ErrorHint(FeishuErrorKind kind, out bool offerRepair, out bool offerRecreate, out bool focusCredentials)
        {
            offerRepair = false;
            offerRecreate = false;
            focusCredentials = false;
            switch (kind)
            {
                case FeishuErrorKind.BotMissing:
                    return "应用未添加「机器人」能力：开发者后台 → 添加应用能力 → 机器人，添加后点「重试」";
                case FeishuErrorKind.Permission:
                    offerRepair = true; // 权限补不回来，修复会如实报错；重试按钮给"权限已开通"后的快速验证
                    return "应用缺少 API 权限：开发者后台 → 权限管理 → 开通 " + FeishuApi.ScopeCalendar + " 与 " + FeishuApi.ScopeContactId + " 后重试";
                case FeishuErrorKind.Credential:
                    focusCredentials = true;
                    return "凭据无效或已失效，请更换凭据";
                case FeishuErrorKind.CalendarMissing:
                    offerRecreate = true;
                    return "同步日历可能已被删除。重新连接会新建一个日历并上传本地日程";
                case FeishuErrorKind.Network:
                    return "网络不可用，恢复后会自动重试";
                default: // Other/None：拿不准 → 重试 + 修复并重试都给（修复失败也会如实回报）
                    offerRepair = true;
                    return "";
            }
        }

        // U2/U3：错误摘要压成单行（换行折空格、超限截断补省略号）——设置页/弹窗反馈行共用
        internal static string OneLineLimit(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string t = s.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
            return t.Length <= max ? t : t.Substring(0, max) + "…";
        }

        // V3：从 yyyy-MM-dd HH:mm 里取简短时刻——与 now 同一天给 HH:mm（当天内"上次 19:04"
        // 简洁且无歧义）；跨天给 MM-dd HH:mm（暂停三天仍显示"上次 19:04"会误导成刚刚）。
        // 解析不出返回空串（不猜格式）。now 由调用方传入，纯函数、自测可用固定值
        internal static string ShortTime(string lastSync, DateTime now)
        {
            if (string.IsNullOrEmpty(lastSync)) return "";
            int i = lastSync.IndexOf(' ');
            if (i < 0 || i + 1 >= lastSync.Length) return "";
            string t = lastSync.Substring(i + 1).Trim();
            if (t.Length != 5 || t[2] != ':') return "";
            DateTime day;
            if (!DateTime.TryParseExact(lastSync.Substring(0, i).Trim(), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out day)) return "";
            return day.Date == now.Date ? t : day.ToString("MM-dd", CultureInfo.InvariantCulture) + " " + t;
        }

        // ---------- F1/F3/F5：判定纯函数（--selftest 覆盖，无网络无副作用） ----------

        // F3/R2/R3b：错误分类。httpStatus/bizCode 为 0 时忽略（R3b：不再有"0 状态+0
        // 业务码 → Network"的兜底——持久化的本地错误文本如"agenda.txt 正被占用"
        // 会被误归 Network；未知文本一律 Other）。分类要宽容：拿不准一律 Other。
        // 信号约定（v1.5 日历方向）：
        //   [190007]/bot_id/机器人 → BotMissing（日历 API 应用身份要求已添加机器人能力）
        //   鉴权失败 / app_id / app_secret / tenant_access_token / 凭据、HTTP 401 → Credential
        //   permission / scope / 权限、HTTP 403 → Permission
        //   HTTP 404、"NotFound"/"not found"、[191000]/[191001]/[191003]
        //     （日历不存在/无效/已删/类型不符）→ CalendarMissing
        //     （R2：不再认"日历可能被删除"——那是本程序追加的装饰文案，必须先按原文
        //     分类、仅 CalendarMissing 才追加，否则超时会被这句带偏成"日历已被删除"）
        //   超时/WebException 常见英文文案、中文 .NET 网络异常（基础连接已经关闭/
        //     无法解析/远程名称/连接已关闭/请求被中止/发送时发生错误）、网络错误 → Network
        // 注：飞书业务码官方清单未联网核实，190007/191000 族之外不做精确映射，依赖响应 msg 文本。
        // 顺序即优先级：机器人/凭据类信号先于 NotFound（"app id not found" 是鉴权问题
        // 不是缺日历），权限先于日历（权限错误不能误归缺日历）
        internal static FeishuErrorKind ClassifyError(string msg, int httpStatus, int bizCode)
        {
            string s = msg == null ? "" : msg.Trim();
            string low = s.ToLowerInvariant();
            if (low.Length == 0 && httpStatus == 0 && bizCode == 0) return FeishuErrorKind.None;
            if (bizCode == 190007 || low.Contains("190007") || low.Contains("bot_id")
                || low.Contains("机器人"))
                return FeishuErrorKind.BotMissing;
            if (low.Contains("鉴权失败") || low.Contains("app_id") || low.Contains("app id")
                || low.Contains("app_secret") || low.Contains("app secret")
                || low.Contains("tenant_access_token") || low.Contains("凭据")
                || httpStatus == 401)
                return FeishuErrorKind.Credential;
            if (httpStatus == 403 || low.Contains("permission") || low.Contains("scope") || low.Contains("权限"))
                return FeishuErrorKind.Permission;
            if (httpStatus == 404 || bizCode == 191000 || bizCode == 191001 || bizCode == 191003
                || low.Contains("notfound") || low.Contains("not found")
                || low.Contains("191000") || low.Contains("191001") || low.Contains("191003")
                || low.Contains("日历没有找到") || low.Contains("日历已经被删除") || low.Contains("invalid calendar"))
                return FeishuErrorKind.CalendarMissing;
            if (low.Contains("超时") || low.Contains("timeout") || low.Contains("timed out")
                || low.Contains("网络错误") || low.Contains("网络异常") || low.Contains("无法连接")
                // R3b：中文 .NET/HttpWebRequest 网络异常文案（zh-CN 运行时下 WebException 消息）
                || low.Contains("基础连接已经关闭") || low.Contains("连接已关闭")
                || low.Contains("无法解析") || low.Contains("远程名称")
                || low.Contains("请求被中止") || low.Contains("发送时发生错误")
                || low.Contains("unable to connect") || low.Contains("remote server")
                || low.Contains("connection") || low.Contains("could not be resolved")
                || low.Contains("no such host") || low.Contains("getresponse") || low.Contains("socket"))
                return FeishuErrorKind.Network;
            return FeishuErrorKind.Other;
        }

        // R2：加载失败文案装饰（纯函数）——仅日历缺失类错误追加"日历可能被删除"引导。
        // 此前任何失败都拼这句，分类器又把它当缺失信号，一次超时就会被
        // 误报成"日历已被删除"并诱导用户重建出重复日历
        internal static string DecorateLoadError(string lastError, FeishuErrorKind kind)
        {
            string s = lastError == null ? "" : lastError;
            return kind == FeishuErrorKind.CalendarMissing
                ? s + "（同步日历可能被删除，可在飞书同步设置中重新连接）"
                : s;
        }

        // R3a/U0：持久化的分类名 → 枚举（纯函数）。空/未知一律 None——旧版本 settings.ini
        // 没有该 key 读出来是空串。U0：不再用 Enum.TryParse——它会把数字串（"5"/"99"）
        // 解析成对应数值的枚举值，用户手改 settings.ini 或旧数据出错时会伪装成合法分类，
        // 进而错误地决定"是否提供修复按钮"；这里只接受枚举名（忽略大小写、Trim）
        internal static FeishuErrorKind ParseErrorKind(string s)
        {
            if (string.IsNullOrEmpty(s)) return FeishuErrorKind.None;
            string name = s.Trim();
            foreach (string n in Enum.GetNames(typeof(FeishuErrorKind)))
                if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
                    return (FeishuErrorKind)Enum.Parse(typeof(FeishuErrorKind), n);
            return FeishuErrorKind.None;
        }

        // ---------- 事件映射状态（C3：feishu-calendar-state.txt） ----------

        private const string CalStateMark = "# ChinaClock 飞书日历同步状态（勿手改）";

        // 原子写（审查 S03 同款）：临时文件 + File.Replace，读者永远看到完整状态。
        // 返回 false=写失败（必须可见——引擎据此报 fatal；值对账幂等，下轮经 ⑦ 采纳
        // 重新对账即可恢复一致，不会产生重复事件或误删）
        public static bool SaveCalState(Dictionary<string, string> state, string calId)
        {
            return SaveCalStateTo(CalStatePath, state, calId);
        }

        public static Dictionary<string, string> LoadCalState(string calId)
        {
            return LoadCalStateFrom(CalStatePath, calId);
        }

        // 显式路径变体（--selftest 用临时目录，不触碰真实数据目录）
        public static bool SaveCalStateTo(string path, Dictionary<string, string> state, string calId)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                List<string> outp = new List<string>();
                outp.Add(CalStateMark);
                outp.Add("cal=" + (calId ?? ""));
                outp.Add("---");
                foreach (KeyValuePair<string, string> kv in state) outp.Add(kv.Key + "\t" + kv.Value);
                string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllLines(tmp, outp.ToArray());
                try { File.Replace(tmp, path, null); }
                catch (PlatformNotSupportedException) { File.Copy(tmp, path, true); File.Delete(tmp); }
                catch (IOException) { File.Copy(tmp, path, true); File.Delete(tmp); }
                return true;
            }
            catch { return false; }
        }

        // cal≠状态记录的日历 → 作废返回空（换日历只增不删，防误删——与旧快照换表
        // 同款防线）。行统一 CanonicalLine 迁移别名；""=不可管理占位原样保留
        public static Dictionary<string, string> LoadCalStateFrom(string path, string calId)
        {
            var empty = new Dictionary<string, string>();
            try
            {
                if (!File.Exists(path)) return empty;
                string[] raw = File.ReadAllLines(path);
                if (raw.Length == 0 || !raw[0].StartsWith(CalStateMark)) return empty;
                string cal = "";
                bool body = false;
                var dict = new Dictionary<string, string>();
                for (int i = 1; i < raw.Length; i++)
                {
                    // 先按 \t 切分再 Trim 各段——不可管理占位行是 "id\t"（值为空串），
                    // 整行 Trim 会剥掉尾部制表符导致条目被丢弃
                    string t = raw[i].TrimEnd('\r');
                    if (!body)
                    {
                        string th = t.Trim();
                        if (th.StartsWith("cal=")) cal = th.Substring(4);
                        else if (th == "---") body = true;
                        continue;
                    }
                    int tab = t.IndexOf('\t');
                    if (tab <= 0) continue;
                    string id = t.Substring(0, tab).Trim();
                    string line = t.Substring(tab + 1).Trim();
                    if (id.Length == 0) continue;
                    dict[id] = line.Length > 0 ? AgendaStore.CanonicalLine(line) : "";
                }
                if (cal.Length > 0 && cal != calId) return empty;
                return dict;
            }
            catch { return empty; }
        }

        public static void DeleteCalState()
        {
            try { if (File.Exists(CalStatePath)) File.Delete(CalStatePath); } catch { }
        }
    }

    // 飞书同步设置/向导（设置窗「飞书同步…」进入）。三步：建应用 → 填凭据 → 开同步。
    // 操作即时生效（无保存按钮），App Secret 经 DPAPI 加密存入 settings.ini
    // ============================ 飞书同步弹窗（U3 重做） ============================

    // 旧版是静态三步向导：已连接用户打开，看到的仍是整屏建应用教程、空的 Secret 框和
    // "连接并自动建表"主按钮，与没配置时一模一样；打开期间后台同步照常进行但界面不刷新；
    // 出故障时毫无提示（本机日志曾静默失败近 4 天）。
    // 重做（U3/U4）：按 FeishuSync.DeriveState 显示五种状态卡片——
    //   Syncing/Paused/Error：状态标题 + 副标题 + 操作行（立即同步/打开同步表格/自动同步/
    //     轮询间隔）+「更多 ▾」折叠区（更换凭据/断开连接）；Error 按 Kind 给提示与按钮
    //     （FeishuSync.ErrorHint：修复并重试 / 重试 / 更换凭据 / 重新连接并建表）。
    //   Unconfigured/ConnectFailed：凭据输入 + 折叠教程（原第 1 步文案原样沿用）+ 连接按钮。
    // 反馈：底部唯一状态标签，所有按钮的反馈都写到这里；网络操作在线程池执行、
    // BeginInvoke 回 UI；Esc / × 关闭，操作即时生效、无"确定"按钮。
    // U4：打开期间 2s 定时器跟随后台同步刷新；正在输入凭据或网络操作中不重排。
    // 逻辑宽 520，高度随状态/折叠区变化，经 ThemedDialog.ResizeTo 重算圆角与关闭热区。
    internal sealed class FeishuSyncForm : ThemedDialog
    {
        private static readonly int[] PollOptions = { 1, 2, 5, 10, 30 };

        // C4：已保存 Secret 的占位掩码——输入框预填它表示"已有加密凭据"（PasswordChar
        // 下视觉上就是一串圆点，与已保存语义一致），真实值永不回显；提交时归一为空串
        // = 沿用已保存凭据。真实 Secret 为字母数字串，不会与此撞形；用户改 Secret 时
        // 先清空再输入即可
        private const string SavedMask = "●●●●●●●●●●";

        private System.Windows.Forms.Timer _refresh; // U4：2s 跟随后台同步（关闭时 Stop+Dispose，可置 null）
        private FeishuUiState _state;
        private bool _building;   // Rebuild 期间抑制控件事件（勾选/下拉初始化回填会触发事件）
        private bool _busy;       // 网络操作进行中：按钮禁用、刷新不重排
        private bool _more;       // 「更多 ▾」折叠区展开（已连接三态）
        private string _sig = ""; // U4：上次重绘的状态签名（状态五元组任一变化才重排）
        private string _fbText = "";
        private int _fbKind;      // 0=info 1=success 2=error
        private Label _fb;        // 底部唯一反馈标签（Rebuild 里重建，SetFeedback 直接改它）
        private readonly List<Control> _ui = new List<Control>();              // 本轮布局的控件（重排时整体换掉）
        private readonly List<RoundButton> _actions = new List<RoundButton>(); // 网络操作期间要禁用的按钮
        private TextBox _tbAppId, _tbSecret, _tbMobile; // 凭据+手机号输入（凭据区与「更多」区共用同一组字段）

        public FeishuSyncForm()
            : base("飞书同步", 520, 260)
        {
            // C5：接入弹窗不置顶——对照浏览器教程填凭据是主场景，置顶会把浏览器
            // 操作区整个盖住且无法切到后面；点浏览器即沉底，点设置窗（模态 owner）
            // 或 Alt+Tab 随时拉回，Windows 模态标准行为
            TopMost = false;
            Rebuild();
            // U4：打开期间实时跟随后台同步——"上次同步"随轮询推进、后台故障自动把卡片
            // 切成 Error。仅在 (state,LastSync,LastError,Enabled,PollMinutes) 任一变化时重排，
            // 且正在输入凭据 / 网络操作进行中时绝不重排（不得改写文本框或打断点击）
            _refresh = new System.Windows.Forms.Timer();
            _refresh.Interval = 2000;
            _refresh.Tick += delegate { RefreshIfChanged(); };
            _refresh.Start();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_refresh != null) { _refresh.Stop(); _refresh.Dispose(); _refresh = null; }
            base.OnFormClosed(e);
        }

        // V2：--feishu-demo:more 视觉入口——显示时直接展开「更多」折叠区（更换凭据/断开连接）
        internal void OpenMore()
        {
            _more = true;
            Rebuild();
        }

        // ---------- 状态与签名 ----------

        private static bool HasCred() { return Settings.FeishuAppId.Length > 0 && Settings.FeishuSecretEnc.Length > 0; }
        private static bool HasCal() { return Settings.FeishuCalId.Length > 0; }

        // U4：重排条件签名。含折叠区开关（本地状态）与设置五元组（外部变化）
        private string Sig()
        {
            return _state + "|" + _more + "|" + Settings.FeishuLastSync + "|"
                + Settings.FeishuLastError + "|" + Settings.FeishuEnabled + "|" + Settings.FeishuPollMinutes;
        }

        // 用户是否正在编辑凭据/手机号：任一文本框聚焦、App ID 与已保存不一致（改了一半）
        // 或 Secret/手机号已有输入。此时 2s 刷新必须跳过——不得改写文本框或重排布局
        private bool InputsDirty()
        {
            if (_busy) return true;
            if (_tbAppId != null && (_tbAppId.Focused || _tbSecret.Focused || _tbMobile.Focused)) return true;
            if (_tbAppId != null && _tbAppId.Text.Trim() != Settings.FeishuAppId) return true;
            if (_tbSecret != null && _tbSecret.Text.Length > 0 && _tbSecret.Text != SavedMask) return true; // 掩码=已保存占位，不算改动
            if (_tbMobile != null && _tbMobile.Text.Length > 0) return true;
            return false;
        }

        private void RefreshIfChanged()
        {
            if (IsDisposed || Disposing || _busy) return;
            if (InputsDirty()) return;
            if (Sig() == _sig) return; // 无变化不重绘（避免每 2s 闪烁/打断下拉框）
            Rebuild();
        }

        // ---------- 布局 ----------

        // 全量重建：清掉上一轮控件（共享字体归 ThemedDialog 统一释放，控件可安全 Dispose），
        // 按当前状态重新排布并 ResizeTo。反馈文本/折叠状态在字段里，重排后原样恢复
        private void Rebuild()
        {
            _building = true;
            foreach (Control c in _ui) { Controls.Remove(c); c.Dispose(); }
            _ui.Clear();
            _actions.Clear();
            _tbAppId = null;
            _tbSecret = null;
            _tbMobile = null;

            const int W = 520, padL = 22, padR = 22;
            int cw = W - padL - padR;
            bool hasCred = HasCred(), hasCal = HasCal();
            _state = FeishuSync.DeriveState(hasCred, hasCal, Settings.FeishuEnabled, Settings.FeishuLastError);

            int y = _state == FeishuUiState.Unconfigured || _state == FeishuUiState.ConnectFailed
                ? BuildUnconfigured(W, padL, padR, cw, hasCal)
                : BuildConnected(W, padL, padR, cw, hasCred, hasCal);

            // 底部唯一反馈标签（info=Sub / success=Good / error=Red；重排后原样恢复）
            _fb = MakeLabel(_fbText, _fSub, FbColor(), padL, y, cw, 30);
            y += 30;

            ResizeTo(W, y + 16); // U3：运行时改尺寸必须同步重算圆角 Region 与关闭热区
            _building = false;
            _sig = Sig();
        }

        // 未配置 / 连接未完成：状态头部 + 凭据/手机号输入 + 连接主按钮 + 折叠教程。返回反馈行 y
        private int BuildUnconfigured(int W, int padL, int padR, int cw, bool hasCal)
        {
            bool unconf = _state == FeishuUiState.Unconfigured;
            string lastError = Settings.FeishuLastError;
            MakeLabel(unconf ? "○ 尚未连接" : "○ 连接未完成", _fTitle, P.Text, padL, 56, cw, 24);
            // 副标题：一句话用途即可（V5）——隐私说明与展开教程首句重复，保留在教程 TutIntro 里；
            // 连接未完成给错误原文（最多 2 行）或缺日历提示
            string sub = unconf
                ? "让日程与手机飞书日历自动互通（双向）。"
                : (lastError.Length > 0 ? FeishuSync.OneLineLimit(lastError, 44 * 2 - 1) : "凭据已保存，但同步日历尚未建立");
            MakeLabel(sub, _fSub, P.Sub, padL, 84, cw, 34);

            // C4：连接未完成也要有按 Kind 的引导行（与已连接失败态同一 ErrorHint 来源，
            // 不会各说各话）——此前只露错误原文，190007 这类错误用户不知道该去后台
            // 加机器人。引导行省略时 y 不位移
            int y = 130;
            if (!unconf && lastError.Length > 0)
            {
                bool hRep, hRec, hFoc;
                string hint = FeishuSync.ErrorHint(FeishuSync.CurrentErrorKind(), out hRep, out hRec, out hFoc);
                if (hint.Length > 0)
                {
                    MakeLabel(hint, _fSub, P.Sub, padL, 118, cw, 18);
                    y = 152;
                }
            }
            // 连接主按钮先创建（Tab 顺序第一位）：窗体显示时初始焦点自动落在它身上，
            // 文本框不获首焦点就不会自动全选/滚动已保存的 App ID（首行只见光标后的尾部）
            RoundButton btnConn = NewBtn(unconf ? "连接并开始同步" : "重试连接", 140, true);
            btnConn.TabStop = true; // RoundButton 默认 TabStop=false；这里要当初始焦点（文本框不获首焦点就不会自动全选/滚动）
            btnConn.Click += delegate
            {
                string appId = _tbAppId != null ? _tbAppId.Text.Trim() : "";
                string secret = _tbSecret != null ? _tbSecret.Text : "";
                if (secret == SavedMask) secret = ""; // 掩码占位 = 沿用已保存凭据
                string mobile = _tbMobile != null ? _tbMobile.Text.Trim() : "";
                string err = ConnectGuardError(appId, secret, mobile);
                if (err.Length > 0) { SetFeedback(err, 2); return; }
                // allowCreate = !hasCal：缺日历才允许自动建（日历还在时不重建）
                RunAsync("正在连接（鉴权 → 建日历 → 授权 → 首次同步）",
                    delegate { return FeishuSync.Connect(appId, secret, mobile, !hasCal); });
            };
            _ui.Add(btnConn);
            Controls.Add(btnConn);
            _actions.Add(btnConn);

            y = AddCredRow(padL, cw, y); // App ID + App Secret + 手机号 三行输入

            // 只有存在已保存凭据时"留空沿用"才成立
            if (Settings.FeishuSecretEnc.Length > 0)
            {
                MakeLabel("Secret 留空 = 沿用已保存的凭据（加密存储、不回显）", _fSub, P.Sub, padL + 84, y + 1, cw - 84, 16);
                y += 20;
            }
            y += 6;
            btnConn.Location = new Point(Scale(padL), Scale(y));
            y += 32 + 12;

            // 折叠教程开关（Unconfigured 默认展开 / ConnectFailed 默认收起，构造器已按状态定）
            AddBtn("如何获取 App ID / Secret（约 2 分钟）", 300, false, padL, y, delegate
            {
                // C5：教程改为独立弹窗（非模态）——此前展开教程会把主卡片撑到很高，
                // 置顶状态下直接盖住浏览器操作区；现在主卡片高度恒定，教程窗可随手
                // 关掉/挪开/沉到浏览器后面，对照着填凭据
                foreach (Form f in Application.OpenForms)
                    if (f is FeishuTutDialog) { f.Activate(); return; } // 已开着 → 带到前面
                new FeishuTutDialog(delegate { return _tbAppId != null ? _tbAppId.Text.Trim() : ""; }).Show(this);
            });
            y += 32 + 4;
            return y;
        }

        // 已连接三态（Syncing/Paused/Error）：状态头部 + 操作行 + 选项行 +「更多」折叠区
        private int BuildConnected(int W, int padL, int padR, int cw, bool hasCred, bool hasCal)
        {
            string lastSync = Settings.FeishuLastSync, lastError = Settings.FeishuLastError;
            string title, sub = "";
            Color titleC;
            if (_state == FeishuUiState.Syncing)
            {
                title = "● 已连接 · 自动同步中";
                titleC = P.Good;
                sub = "App ID " + Settings.FeishuAppId + " · " + (lastSync.Length > 0 ? "上次同步 " + lastSync : "尚未同步");
            }
            else if (_state == FeishuUiState.Paused)
            {
                // V1：字形用 ‖（U+2016，msyh.ttc cmap 存在）。⏸ U+23F8 不在雅黑 cmap 里，
                // GDI 链接字体不可靠时会渲染成方块（tofu）
                title = "‖ 已连接 · 自动同步已暂停";
                titleC = P.Sub;
                sub = lastSync.Length > 0 ? "上次同步 " + lastSync : "尚未同步";
            }
            else
            {
                title = "▲ 同步失败 · 上次成功 " + (lastSync.Length > 0 ? lastSync : "从未");
                titleC = P.Red; // 错误原文单独占一个 3 行区，见下
            }
            MakeLabel(title, _fTitle, titleC, padL, 56, cw, 24);
            int y = 84;

            FeishuErrorKind ekind = FeishuErrorKind.None;
            bool rep = false, rec = false, foc = false;
            if (_state == FeishuUiState.Error)
            {
                // 副标题 = 错误原文（换行折成空格，最多 3 行、超出省略）+ 一行按 Kind 的提示
                MakeLabel(FeishuSync.OneLineLimit(lastError, 44 * 3 - 1), _fSub, P.Sub, padL, y, cw, 48);
                y += 52;
                ekind = FeishuSync.CurrentErrorKind(); // 分类与提示/按钮同源，不会各说各话
                string hint = FeishuSync.ErrorHint(ekind, out rep, out rec, out foc);
                if (hint.Length > 0)
                {
                    MakeLabel(hint, _fSub, P.Sub, padL, y, cw, 18);
                    y += 22;
                }
            }
            else
            {
                MakeLabel(sub, _fSub, P.Sub, padL, y, cw, 18);
                y += 22;
                if (_state == FeishuUiState.Paused && lastError.Length > 0)
                {
                    // 暂停 ≠ 故障消失：持久化的失败摘要仍要可见（红色单行）
                    MakeLabel("上次失败：" + FeishuSync.OneLineLimit(lastError, 48), _fSub, P.Red, padL, y, cw, 18);
                    y += 22;
                }
            }

            // ---- 操作行 1：状态相关主按钮（[打开同步表格] 有链接才显示）----
            y += 10;
            int x = padL;
            if (_state == FeishuUiState.Syncing)
            {
                x = AddBtn("立即同步", 88, true, x, y, RunSyncNow);
            }
            else if (_state == FeishuUiState.Paused)
            {
                // Paused 主按钮 = 开启自动同步（纯本地开关，即时生效）；[立即同步] 保留为次按钮
                x = AddBtn("开启自动同步", 112, true, x, y, delegate
                {
                    Settings.FeishuEnabled = true;
                    Settings.Save();
                    SetFeedback("已开启自动同步", 1);
                    BeginInvoke((MethodInvoker)delegate { if (!IsDisposed) Rebuild(); });
                });
                x = AddBtn("立即同步", 88, false, x, y, RunSyncNow);
            }
            else
            {
                // Error：按钮组完全由 ErrorHint 的三个开关推导（与提示文案同源，不会各说各话）
                if (foc)
                    x = AddBtn("更换凭据", 104, true, x, y, delegate
                    {
                        _more = true; // 展开凭据区并聚焦 Secret
                        BeginInvoke((MethodInvoker)delegate
                        {
                            if (IsDisposed) return;
                            Rebuild();
                            if (_tbSecret != null) _tbSecret.Focus();
                        });
                    });
                if (rec)
                    x = AddBtn("重新连接并建日历", 148, true, x, y, delegate
                    {
                        // 建日历是重操作且会全量上传，必须显式确认；确认后走 Connect 的
                        // "新日历就绪才落盘"流程（F4c），中途失败不破坏现有配置
                        string msg = "重新连接会在飞书新建一个同步日历，并把本地日程全部上传。\n原日历不会被删除。继续吗？";
                        if (MessageBox.Show(msg, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                        RunAsync("正在重新连接并建日历",
                            delegate { return FeishuSync.Connect(Settings.FeishuAppId, "", null, true); });
                    });
                if (rep)
                {
                    if (ekind == FeishuErrorKind.Other || ekind == FeishuErrorKind.None)
                    {
                        // 拿不准的错误：先重试（多数自愈），修复作为次选
                        x = AddBtn("重试", 80, true, x, y, RunSyncNow);
                        x = AddBtn("修复并重试", 104, false, x, y, RunRepair);
                    }
                    else
                    {
                        x = AddBtn("修复并重试", 104, true, x, y, RunRepair);
                        x = AddBtn("重试", 80, false, x, y, RunSyncNow);
                    }
                }
                if (!rep && !rec && !foc)
                    x = AddBtn("重试", 80, true, x, y, RunSyncNow); // ColumnMissing / Network：只有重试
            }
            if (Settings.FeishuCalId.Length > 0)
                AddBtn("打开飞书日历", 112, false, x, y, delegate
                {
                    try { Process.Start("https://www.feishu.cn/calendar"); }
                    catch (Exception ex) { SetFeedback("打开失败：" + ex.Message, 2); }
                });
            y += 32 + 10;

            // ---- 操作行 2：选项行（自动同步 / 轮询间隔）+ 右侧「更多」折叠 ----
            CheckBox cb = new CheckBox();
            cb.Text = "自动同步";
            cb.Font = _fText;
            cb.ForeColor = P.Text;
            cb.BackColor = P.Back;
            cb.AutoSize = true;
            cb.Checked = Settings.FeishuEnabled;
            cb.Enabled = hasCred && hasCal; // 未就绪时禁用（连接三态下恒为 true，防御性保留）
            cb.Location = new Point(Scale(padL), Scale(y + 2));
            cb.CheckedChanged += delegate
            {
                if (_building) return;
                Settings.FeishuEnabled = cb.Checked;
                Settings.Save();
                SetFeedback(cb.Checked ? "已开启自动同步" : "已暂停自动同步", cb.Checked ? 1 : 0);
                BeginInvoke((MethodInvoker)delegate { if (!IsDisposed) Rebuild(); }); // 状态卡片立即切换
            };
            _ui.Add(cb);
            Controls.Add(cb);

            MakeLabel("轮询间隔", _fText, P.Text, padL + 124, y + 4, 70, 18);
            ComboBox cbo = new ComboBox();
            cbo.DropDownStyle = ComboBoxStyle.DropDownList;
            cbo.Font = _fText;
            cbo.BackColor = P.Dark ? Color.FromArgb(40, 40, 40) : Color.White;
            cbo.ForeColor = P.Text;
            cbo.Size = new Size(Scale(96), Scale(24));
            cbo.Location = new Point(Scale(padL + 196), Scale(y));
            foreach (int m in PollOptions) cbo.Items.Add(m + " 分钟");
            int idx = Array.IndexOf(PollOptions, Settings.FeishuPollMinutes);
            cbo.SelectedIndex = idx >= 0 ? idx : Array.IndexOf(PollOptions, 10); // 异常值回落默认 10 分钟（_building=true，事件被抑制）
            cbo.SelectedIndexChanged += delegate
            {
                if (_building) return;
                if (cbo.SelectedIndex < 0) return;
                Settings.FeishuPollMinutes = PollOptions[cbo.SelectedIndex];
                Settings.Save();
                SetFeedback("轮询间隔已改为 " + PollOptions[cbo.SelectedIndex] + " 分钟", 0);
            };
            _ui.Add(cbo);
            Controls.Add(cbo);

            AddBtn(_more ? "更多 ▴" : "更多 ▾", 76, false, W - padR - 76, y, delegate
            {
                _more = !_more;
                BeginInvoke((MethodInvoker)delegate { if (!IsDisposed) Rebuild(); });
            });
            y += 26 + 10;

            // ---- 「更多」折叠区：更换凭据 + 断开连接 ----
            if (_more)
            {
                y += 2;
                MakeLabel("更换凭据", _fText, P.Text, padL, y, cw, 18);
                y += 24;
                y = AddCredRow(padL, cw, y);
                MakeLabel("App ID 改过则 Secret 必填；留空沿用已保存的凭据", _fSub, P.Sub, padL + 84, y + 1, cw - 84, 16);
                y += 20;
                y += 4;
                bool canReuseCal = hasCal; // 日历还在 → 重连不建；日历没了 → 允许自动建
                AddBtn("保存并重新连接", 132, true, padL, y, delegate
                {
                    string appId = _tbAppId != null ? _tbAppId.Text.Trim() : "";
                    string secret = _tbSecret != null ? _tbSecret.Text : "";
                    if (secret == SavedMask) secret = ""; // 掩码占位 = 沿用已保存凭据
                    string mobile = _tbMobile != null ? _tbMobile.Text.Trim() : "";
                    string err = ConnectGuardError(appId, secret, mobile);
                    if (err.Length > 0) { SetFeedback(err, 2); return; }
                    RunAsync("正在重新连接",
                        delegate { return FeishuSync.Connect(appId, secret, mobile, !canReuseCal); });
                });
                RoundButton btnOff = NewBtn("断开连接", 96, false);
                btnOff.TextC = P.Red; // 中性按钮样式 + 红色文字：危险动作但不抢主按钮的强调色
                btnOff.Location = new Point(Scale(padL + 140), Scale(y));
                AddBtn("接入教程", 96, false, padL + 244, y, delegate
                {
                    foreach (Form f in Application.OpenForms)
                        if (f is FeishuTutDialog) { f.Activate(); return; }
                    new FeishuTutDialog(delegate { return _tbAppId != null ? _tbAppId.Text.Trim() : ""; }).Show(this);
                });
                btnOff.Click += delegate
                {
                    // 断开清的是本机凭据/映射状态，云端日历与本地日程都不动
                    if (MessageBox.Show("断开飞书同步并清除已保存的凭据？\n本地日程文件不受影响；云端日历保留（重新填入凭据可复用）。",
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    FeishuSync.Disconnect();
                    _more = false;
                    SetFeedback("已断开。云端日历仍保留，随时可重新连接。", 0);
                    Rebuild(); // 用户主动操作，允许立即重排
                };
                _ui.Add(btnOff);
                Controls.Add(btnOff);
                _actions.Add(btnOff);
                y += 32 + 12;
            }
            return y;
        }

        // 凭据+手机号输入三行（App ID / App Secret / 飞书手机号）。标签列宽 80 逻辑 px，
        // "App Secret" 已是上限——「更多」区里"留空沿用"的说明放在下方提示行，
        // 不再塞进标签（塞进去会被截成"App"）
        private int AddCredRow(int padL, int cw, int y)
        {
            MakeLabel("App ID", _fText, P.Text, padL, y + 4, 80, 18);
            TextBox tbId = new TextBox();
            tbId.Text = Settings.FeishuAppId;
            _tbAppId = tbId;
            NewTextRow(tbId, cw - 84, 26, padL + 84, y);
            y += 32;
            MakeLabel("App Secret", _fText, P.Text, padL, y + 4, 80, 18);
            TextBox tbSec = new TextBox();
            tbSec.PasswordChar = '●';
            if (Settings.FeishuSecretEnc.Length > 0) tbSec.Text = SavedMask; // 已保存凭据 → 掩码占位（不回显明文）
            _tbSecret = tbSec;
            NewTextRow(tbSec, cw - 84, 26, padL + 84, y);
            y += 32;
            MakeLabel("飞书手机号", _fText, P.Text, padL, y + 4, 80, 18);
            TextBox tbMob = new TextBox();
            _tbMobile = tbMob;
            NewTextRow(tbMob, cw - 84, 26, padL + 84, y);
            y += 32;
            MakeLabel(Settings.FeishuOpenId.Length > 0
                ? "已授权过可留空；换飞书账号才需重填"
                : "用于把共享日历授权给你（数据只进你自己的飞书）",
                _fSub, P.Sub, padL + 84, y + 1, cw - 84, 16);
            return y + 20;
        }

        // ---------- 控件工厂（坐标一律逻辑值，内部 Scale） ----------

        private Label MakeLabel(string text, Font f, Color c, int x, int y, int w, int h)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = f;
            l.ForeColor = c;
            l.BackColor = P.Back;
            l.AutoSize = false;
            l.Size = new Size(Scale(w), Scale(h));
            l.Location = new Point(Scale(x), Scale(y));
            _ui.Add(l);
            Controls.Add(l);
            return l;
        }

        // 文本框外包圆角描边容器（ThemedDialog.NewTextWrap 同款视觉，坐标逻辑值）
        private Control NewTextRow(TextBox tb, int w, int h, int x, int y)
        {
            Panel box = NewTextWrap(tb, Scale(w), Scale(h));
            tb.Width = Scale(w) - Scale(20); // 文本框占满容器内部（TextBox 默认宽 ~100px，长文本会在小框里自己滚动）
            box.Location = new Point(Scale(x), Scale(y));
            _ui.Add(box);
            Controls.Add(box);
            return box;
        }

        private int AddBtn(string text, int w, bool primary, int x, int y, EventHandler onClick)
        {
            RoundButton b = NewBtn(text, w, primary);
            b.Location = new Point(Scale(x), Scale(y));
            b.Click += onClick;
            _ui.Add(b);
            Controls.Add(b);
            _actions.Add(b);
            return x + w + 8;
        }

        private Color FbColor()
        {
            if (_fbKind == 1) return P.Good;
            if (_fbKind == 2) return P.Red;
            return P.Sub;
        }

        private void SetFeedback(string text, int kind)
        {
            _fbText = text ?? "";
            _fbKind = kind;
            if (_fb != null && !_fb.IsDisposed)
            {
                // 直接改文字与颜色，不触发重排（重排会打断用户正在进行的操作）
                _fb.Text = _fbText;
                _fb.ForeColor = FbColor();
            }
        }

        private void EnableActions(bool on)
        {
            foreach (RoundButton b in _actions) b.Enabled = on;
        }

        // ---------- 动作 ----------

        private void RunSyncNow(object s, EventArgs e)
        {
            RunAsync("正在同步…", delegate { return FeishuSync.SyncNow(); });
        }

        private void RunRepair(object s, EventArgs e)
        {
            RunAsync("正在修复（重新授权日历 + 立即同步，不建新日历）…", delegate { return FeishuSync.Repair(); });
        }

        // 网络操作统一入口：禁用操作按钮 → 线程池执行 → BeginInvoke 回 UI 写反馈。
        // 成功且内容有变化时调用 ApplyUi 刷新面板；随后重排反映最新状态
        private void RunAsync(string doing, Func<FeishuOutcome> work)
        {
            if (_busy) return;
            _busy = true;
            EnableActions(false);
            SetFeedback(doing, 0);
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                FeishuOutcome oc = work();
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (IsDisposed) return;
                        _busy = false;
                        EnableActions(true);
                        if (oc.Ok)
                        {
                            SetFeedback(oc.Message, 1);
                            if (oc.Changed && FeishuSync.ApplyUi != null) { try { FeishuSync.ApplyUi(); } catch { } }
                            if (_tbSecret != null) _tbSecret.Text = ""; // 连接成功后清掉明文输入
                        }
                        else
                        {
                            SetFeedback(oc.Message, 2);
                        }
                        // 重排只在用户没在输入时做；跳过时清空签名让 2s 刷新稍后补上
                        if (!InputsDirty()) Rebuild();
                        else _sig = "";
                    });
                }
                catch { }
            });
        }

        // U3：客户端侧的连接前校验。与 Connect 的服务端判定互补：
        //   App ID 为空 / Secret 空且没有任何已保存凭据 → 直接提示；
        //   App ID 与已保存的不同则 Secret 必填（否则会用旧 Secret 配新 App ID，必然鉴权失败）；
        //   从未授权过（FeishuOpenId 空）且手机号空 → 授权无从进行，直接提示
        private string ConnectGuardError(string appId, string secret, string mobile)
        {
            if (secret == SavedMask) secret = ""; // 掩码占位 = 沿用已保存凭据
            if (appId.Length == 0) return "请填写 App ID（开发者后台 → 凭证与基础信息）";
            if (secret.Length == 0 && Settings.FeishuSecretEnc.Length == 0) return "请填写 App Secret";
            if (secret.Length == 0 && Settings.FeishuAppId.Length > 0 && Settings.FeishuAppId != appId)
                return "App ID 与已保存的不一致，请重新填写 App Secret";
            if (mobile.Length == 0 && Settings.FeishuOpenId.Length == 0)
                return "请填写飞书手机号（首次连接用于把共享日历授权给你）";
            return "";
        }
    }

    // ============================ 飞书接入教程弹窗（C5） ============================

    // 接入教程的独立非模态弹窗：此前教程展开区直接长在主卡片里，未连接时整卡被撑到
    // 很高，置顶状态下一屏放不下还会盖住浏览器操作区。拆出来后主卡片高度恒定，
    // 教程窗可挪开/关掉/沉到浏览器后面（同样不置顶），对照着填凭据互不打断。
    // appIdGetter：实时取主卡片 App ID 输入框（"打开应用设置页"按钮需要；非模态
    // 期间用户可能继续输入，取实时值而不是打开时的快照）
    internal sealed class FeishuTutDialog : ThemedDialog
    {
        // 接入教程正文（v1.5 日历版）：机器人能力是日历 API 应用身份的硬要求，
        // 必须放在显眼一步；权限与免发版口径沿用旧教程实测结论。
        // 排版约定：序号后统一一个空格；续行统一 4 个半角空格缩进（≈序号+空格的
        // 起点位置）；Intro 手动断句避免自动折行断在标点前
        private static readonly string TutIntro =
            "日程双向同步到你自己的飞书日历（共享日历），不经过任何第三方服务器。\r\n" +
            "Secret 加密保存在本机，数据只进你自己的租户。";
        private static readonly string TutBody =
            "① 开发者后台 →「创建企业自建应用」（名称随意）\r\n" +
            "    「凭证与基础信息」页可查 App ID / App Secret\r\n" +
            "② 左侧「添加应用能力」→ 添加「机器人」（日历接口必需）\r\n" +
            "③ 左侧「权限管理」→「批量导入/导出权限」\r\n" +
            "    粘贴复制的 JSON → 确认新增权限 → 申请开通（个人租户秒过）\r\n" +
            "④ 无需发布版本。回主弹窗填 App ID / Secret / 手机号 → 连接";

        private readonly Func<string> _appIdGetter;
        private Label _fb; // 底部反馈（复制成功/浏览器打开失败）

        public FeishuTutDialog(Func<string> appIdGetter)
            : base("飞书接入教程", 470, 316)
        {
            _appIdGetter = appIdGetter;
            TopMost = false; // 与主弹窗一致：可沉到浏览器后面，对照教程填凭据
            Build();
        }

        private void Build()
        {
            const int padL = 22, padR = 22, W = 470;
            int cw = W - padL - padR;
            // C7 布局：Intro 两行（Sub 色弱化）→ 段间留白 → 正文 6 行（用正文色
            // _fText 9F 提升可读性，行高 ≈18px）→ 按钮行 → 反馈行
            int y = 56;
            MakeLabel(TutIntro, _fSub, P.Sub, padL, y, cw, 40);
            y += 52;
            MakeLabel(TutBody, _fText, P.Text, padL, y, cw, 112);
            y += 122;
            int x = padL;
            x = AddBtn("打开开发者后台", 128, false, x, y, delegate
            {
                try { Process.Start(FeishuApi.ConsoleUrl); }
                catch (Exception ex) { SetFeedback("打开浏览器失败：" + ex.Message, 2); }
            });
            x = AddBtn("复制权限 JSON", 128, false, x, y, delegate
            {
                try
                {
                    // 与控制台「批量导入/导出权限」对话框的原生格式一致（scopes.tenant 数组）
                    Clipboard.SetText(
                        "{\r\n  \"scopes\": {\r\n    \"tenant\": [\r\n      \"" +
                        FeishuApi.ScopeCalendar + "\",\r\n      \"" + FeishuApi.ScopeContactId +
                        "\"\r\n    ]\r\n  }\r\n}");
                    SetFeedback("已复制权限 JSON → 权限管理 →「批量导入/导出权限」→ 粘贴 →「下一步，确认新增权限」", 1);
                }
                catch (Exception ex) { SetFeedback("复制失败：" + ex.Message, 2); }
            });
            AddBtn("打开应用设置页", 128, false, x, y, delegate
            {
                string id = _appIdGetter != null ? _appIdGetter() : "";
                if (id.Length == 0) { SetFeedback("先在主弹窗填写 App ID，可直达该应用的设置页", 2); return; }
                try { Process.Start("https://open.feishu.cn/app/" + id); }
                catch (Exception ex) { SetFeedback("打开浏览器失败：" + ex.Message, 2); }
            });
            y += 32 + 10;
            _fb = MakeLabel("", _fSub, P.Sub, padL, y, cw, 30);
            y += 30;
            ResizeTo(W, y + 12);
        }

        private int AddBtn(string text, int w, bool primary, int x, int y, EventHandler onClick)
        {
            RoundButton b = NewBtn(text, w, primary);
            b.Location = new Point(Scale(x), Scale(y));
            b.Click += onClick;
            Controls.Add(b);
            return x + w + 8;
        }

        private Label MakeLabel(string text, Font f, Color c, int x, int y, int w, int h)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = f;
            l.ForeColor = c;
            l.BackColor = P.Back;
            l.AutoSize = false;
            l.Size = new Size(Scale(w), Scale(h));
            l.Location = new Point(Scale(x), Scale(y));
            Controls.Add(l);
            return l;
        }

        private void SetFeedback(string text, int kind)
        {
            if (_fb == null || _fb.IsDisposed) return;
            _fb.Text = text ?? "";
            _fb.ForeColor = kind == 1 ? P.Good : (kind == 2 ? P.Red : P.Sub);
        }
    }


    // ============================ 日程管理 / 节假日配置弹窗 ============================

    // U2 结构化编辑：agenda.txt / 节假日覆盖不再让用户手写格式（易错），
    // 改为弹窗内结构化增删改，保存前显示将写入的规范行；纯文本编辑保留为
    // 弹窗内的可选入口。写盘沿用 AgendaStore.WriteFile 的规范格式与
    // CalendarData 覆盖文件格式（ReloadOverrides 即时生效）。

    // 主题化无边框弹窗骨架：圆角、标题栏、×、Esc、拖动（日程/节假日弹窗共用）
    internal abstract class ThemedDialog : Form
    {
        protected readonly PanelPalette P;
        protected float _s;
        private Rectangle _closeRect;
        private bool _closeHot;
        protected Font _fTitle, _fText, _fSub, _fBtn, _fClose;
        private readonly List<Font> _fonts = new List<Font>();

        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        protected ThemedDialog(string title, int w, int h)
        {
            P = PanelPalette.Load();
            Text = title;
            Icon = AppIcon.Shared;          // Alt-Tab 处显示品牌图标（三个结构化弹窗共用）
            FormBorderStyle = FormBorderStyle.None;
            // C5：位置不用 CenterParent——它对非模态 Show(owner) 不生效，且下面
            // CreateGraphics 会提前创建句柄使其失效；OnLoad 里手动居中到 owner
            StartPosition = FormStartPosition.Manual;
            // C6：弹窗组整体可被其他应用覆盖（用户决策）——设置窗与全部结构化弹窗
            // 统一去置顶（同一非置顶层级内，Windows 对模态/owned 窗口自动维持
            // "dialog 在 owner 之前"的组内前后关系，模态语义不变），切到浏览器时
            // 整组沉到后面不再遮挡；ShowInTaskbar=true 供任务栏/Alt-Tab 找回
            //（无边框窗去置顶后若无任务栏按钮也不进 Alt-Tab，会彻底找不到）。
            // 从时钟瞬出的速览浮层（日历面板/单日编辑器/提醒横幅）不在此列，各自保持置顶
            ShowInTaskbar = true;
            TopMost = false;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None;
            _s = 1f;
            try { using (Graphics g = CreateGraphics()) _s = g.DpiX / 96f; } catch { }
            BackColor = P.Back;
            _fTitle = RegFont(new Font("Microsoft YaHei UI", 11F, FontStyle.Bold));
            _fText = RegFont(new Font("Microsoft YaHei UI", 9F));
            _fSub = RegFont(new Font("Microsoft YaHei UI", 8.25F));
            _fBtn = RegFont(new Font("Microsoft YaHei UI", 9F));
            _fClose = RegFont(new Font("Segoe UI", 12F));
            ResizeTo(w, h); // U3：构造期与运行时改尺寸共用同一套计算，避免两份逻辑漂移
        }

        // C5：显示前手动居中到 owner（模态 ShowDialog 与非模态 Show(owner) 通用）。
        // OnLoad 时 owner 已绑定、Rebuild 后的最终尺寸已定、且尚未首次绘制——移动
        // 不产生闪烁。无 owner（--feishu-demo 等自定位入口）保持调用方给的位置
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (Owner != null)
            {
                Rectangle ow = Owner.Bounds;
                Rectangle wa = Screen.FromControl(this).WorkingArea;
                int x = ow.Left + (ow.Width - Width) / 2;
                int y = ow.Top + (ow.Height - Height) / 2;
                // 夹回工作区：owner 贴边或弹窗大于 owner 时不至于跑出屏幕
                if (x < wa.Left) x = wa.Left;
                if (y < wa.Top) y = wa.Top;
                if (x + Width > wa.Right) x = wa.Right - Width;
                if (y + Height > wa.Bottom) y = wa.Bottom - Height;
                Location = new Point(x, y);
            }
        }

        // U3：运行时改尺寸（飞书同步弹窗随状态增减高度）——同步重算圆角 Region 与
        // 关闭按钮热区。把构造器里原有的两处计算抽进来复用；这是对 ThemedDialog 的
        // 唯一改动，其余三个弹窗（管理/编辑/节假日）只在构造期调用一次，行为不变
        protected void ResizeTo(int w, int h)
        {
            int ww = Scale(w), hh = Scale(h);
            ClientSize = new Size(ww, hh);
            using (GraphicsPath p = UiDraw.RoundedPath(new Rectangle(0, 0, ww, hh), Scale(10)))
                Region = new Region(p);
            _closeRect = new Rectangle(ww - Scale(16) - Scale(32), Scale(8), Scale(32), Scale(32));
            Invalidate(); // 边框与标题按新尺寸重绘
        }

        protected int Scale(int v) { return (int)Math.Round(v * _s); }
        protected Font RegFont(Font f) { _fonts.Add(f); return f; }

        // 底部按钮（与设置窗一致的中性/主按钮）
        protected RoundButton NewBtn(string text, int w, bool primary)
        {
            RoundButton b = new RoundButton();
            b.Text = text;
            b.Size = new Size(Scale(w), Scale(30));
            b.Font = _fBtn;
            b.Primary = primary;
            b.Accent = P.Accent;
            if (primary) b.TextC = Color.White;
            else { b.TextC = P.Text; b.NeutralBg = P.BtnBg; b.NeutralBorder = P.Border; }
            return b;
        }

        // 圆角小徽章（类型/休班标签）
        protected void DrawChip(Graphics g, Rectangle r, string text, Color bg, Color fg)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, UiDraw.RoundedPath(r, r.Height / 2));
            TextRenderer.DrawText(g, text, _fSub, r, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        // yyyy-MM-dd 日期选择器（杜绝手写日期格式出错）
        protected DateTimePicker MakeDate(DateTime val)
        {
            DateTimePicker d = new DateTimePicker();
            d.Format = DateTimePickerFormat.Custom;
            d.CustomFormat = "yyyy-MM-dd";
            d.Value = val;
            d.Font = _fText;
            d.Size = new Size(Scale(118), Scale(24));
            return d;
        }

        // 文本框外包圆角描边容器（设置窗同款视觉）
        protected Panel NewTextWrap(TextBox tb, int w, int h)
        {
            Panel box = new Panel();
            box.Size = new Size(w, h);
            Color bg = P.Dark ? Color.FromArgb(40, 40, 40) : Color.FromArgb(250, 250, 250);
            Color bd = P.Dark ? Color.FromArgb(72, 72, 72) : Color.FromArgb(216, 216, 216);
            box.Paint += delegate(object s, PaintEventArgs e2)
            {
                Graphics g = e2.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle rb = new Rectangle(0, 0, box.Width - 1, box.Height - 1);
                using (GraphicsPath p = UiDraw.RoundedPath(rb, 6))
                {
                    using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, p);
                    using (Pen pen = new Pen(bd)) g.DrawPath(pen, p);
                }
            };
            tb.BorderStyle = BorderStyle.None;
            tb.Font = _fText;
            tb.BackColor = bg;
            tb.ForeColor = P.Text;
            tb.Location = new Point(Scale(10), (h - tb.Height) / 2);
            box.Controls.Add(tb);
            return box;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = UiDraw.RoundedPath(new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1), Scale(10)))
            using (Pen pen = new Pen(P.Border))
                g.DrawPath(pen, p);
            TextRenderer.DrawText(g, Text, _fTitle, new Rectangle(Scale(16), 0, ClientSize.Width - Scale(64), Scale(48)), P.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (_closeHot)
                using (SolidBrush b = new SolidBrush(P.Hover))
                    g.FillPath(b, UiDraw.RoundedPath(_closeRect, Scale(6)));
            TextRenderer.DrawText(g, "×", _fClose, _closeRect, _closeHot ? P.Text : P.Sub,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool hot = _closeRect.Contains(e.Location);
            if (hot != _closeHot) { _closeHot = hot; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_closeHot) { _closeHot = false; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (_closeRect.Contains(e.Location)) { Close(); return; }
            if (e.Y < Scale(48))
            {
                // 标题栏拖动（无边框窗）
                ReleaseCapture();
                SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            foreach (Font f in _fonts) f.Dispose();
            _fonts.Clear();
            base.OnFormClosed(e);
        }
    }

    // 日程管理：全量条目列表（徽章=类型/日期/提前提醒），选中后 编辑/删除。
    // 保存走 AgendaStore.SaveManagerEdits 行级合并（审查 T01/T14）：只替换/删除/
    // 追加被明确改动的行，打开窗口期间外部（MCP/飞书/手编）新增的条目与注释、
    // 无法解析的历史行都原样保留，不再用旧快照重建整文件
    internal sealed class AgendaManagerForm : ThemedDialog
    {
        private Panel _list;
        private ContextMenuStrip _rowMenu;   // 条目右键菜单（编辑/删除）

        // 工作行：OrigLine=打开时的 agenda.txt 原始行（null=本次新增）；
        // Edited=被编辑过；Removed=本次删除（保留行位以便按行提交）
        private sealed class Row
        {
            public string OrigLine;
            public AgendaItem Cur;
            public bool Edited, Removed;
        }

        private List<Row> _rows = new List<Row>();
        private Row _selRow;

        public AgendaManagerForm()
            : base("日程管理", 480, 560)
        {
            ReloadRows();
            // 冲突确认回调（审查 T01）：原始行被外部改动时提示用户决定，不静默覆盖
            AgendaStore._confirmManagerConflict = delegate(List<string> conflicts)
            {
                string names = "";
                foreach (string c in conflicts) { if (names.Length > 0) names += "\n"; names += "· " + c; }
                string msg = "这些日程在本窗口打开期间已被外部修改或删除：\n" + names +
                    "\n\n仍保存时，你的修改将作为新条目追加（不覆盖外部版本）。继续吗？";
                return MessageBox.Show(this, msg, "日程管理", MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Warning) == DialogResult.OK;
            };
            _rowMenu = new ContextMenuStrip();
            ToolStripMenuItem miE = new ToolStripMenuItem("编辑…");
            miE.Font = new Font("Microsoft YaHei UI", 9F);
            miE.Click += delegate { DoEdit(); };
            ToolStripMenuItem miD = new ToolStripMenuItem("删除");
            miD.Font = new Font("Microsoft YaHei UI", 9F);
            miD.Click += delegate { DoDelete(); };
            _rowMenu.Items.Add(miE);
            _rowMenu.Items.Add(miD);
            RebuildList();
            BuildBottom();
        }

        // 从存储层当前状态重建工作行（打开时与每次保存成功后调用——连续保存不丢历史行）
        private void ReloadRows()
        {
            _rows = new List<Row>();
            _selRow = null;
            foreach (AgendaItem it in AgendaStore.AllItems())
                _rows.Add(new Row { OrigLine = it.SourceLine, Cur = it });
        }

        // 关闭时解绑冲突确认回调（避免闭包把已关闭的窗体钉在内存里）
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            AgendaStore._confirmManagerConflict = null;
            base.OnFormClosed(e);
        }

        private void RebuildList()
        {
            if (_list != null) { Controls.Remove(_list); _list.Dispose(); }
            _list = new DbPanel();
            _list.Location = new Point(Scale(12), Scale(52));
            _list.Size = new Size(ClientSize.Width - Scale(24), ClientSize.Height - Scale(52) - Scale(58));
            _list.AutoScroll = true;
            _list.BackColor = P.Dark ? Color.FromArgb(40, 40, 40) : Color.FromArgb(250, 250, 250);
            Controls.Add(_list);
            _list.BringToFront();
            Color rowBg = _list.BackColor;
            Color rowLine = P.Dark ? Color.FromArgb(60, 60, 60) : Color.FromArgb(224, 224, 224);

            // 读取失败横幅（审查 T02）：为防基于空集覆盖写，禁用增删改并显示原因
            if (AgendaStore.LoadError != null && _rows.Count == 0)
            {
                Label errL = new Label();
                errL.Text = "日程文件读取失败：" + AgendaStore.LoadError + "\n为防数据丢失已禁用修改，请排除占用后重开本窗口。";
                errL.Font = _fSub;
                errL.ForeColor = P.Red;
                errL.BackColor = rowBg;
                errL.AutoSize = false;
                errL.Size = new Size(_list.ClientSize.Width - Scale(24), Scale(72));
                errL.Location = new Point(Scale(16), Scale(16));
                _list.Controls.Add(errL);
            }

            int shown = 0;
            for (int i = 0; i < _rows.Count; i++)
            {
                Row r = _rows[i];
                if (r.Removed) continue;
                AgendaItem it = r.Cur;
                Panel row = new DbPanel();
                row.Size = new Size(_list.ClientSize.Width - Scale(24), Scale(46));
                row.Location = new Point(Scale(10), Scale(8) + shown * Scale(50));
                row.BackColor = rowBg;
                row.Cursor = Cursors.Hand;
                row.Paint += delegate(object s2, PaintEventArgs e2)
                {
                    Graphics g = e2.Graphics;
                    if (r == _selRow) // 选中态绘制时动态读取，选中只 Invalidate 不重建列表（双击才有效）
                        using (SolidBrush b = new SolidBrush(P.SelBg))
                            g.FillPath(b, UiDraw.RoundedPath(new Rectangle(0, 0, row.Width - 1, row.Height - 1), Scale(6)));
                    using (Pen pen = new Pen(rowLine))
                        g.DrawLine(pen, Scale(8), row.Height - 1, row.Width - Scale(8), row.Height - 1);
                    PaintRow(g, it);
                };
                row.Click += delegate { if (_selRow != r) { _selRow = r; _list.Invalidate(); } };
                row.DoubleClick += delegate { DoEdit(); };
                row.MouseClick += delegate(object s3, MouseEventArgs me)
                {
                    if (me.Button != MouseButtons.Right) return;
                    _selRow = r; // 右键即选中，菜单对准该条目
                    _list.Invalidate();
                    _rowMenu.Show(this, PointToClient(Cursor.Position));
                };
                _list.Controls.Add(row);
                shown++;
            }
            if (shown == 0 && AgendaStore.LoadError == null)
            {
                Label empty = new Label();
                empty.Text = "暂无日程，点下方「添加…」新建";
                empty.Font = _fSub;
                empty.ForeColor = P.Sub;
                empty.BackColor = rowBg;
                empty.AutoSize = true;
                empty.Location = new Point(Scale(16), Scale(16));
                _list.Controls.Add(empty);
            }
            Label tail = new Label();
            tail.Size = new Size(1, Scale(12));
            tail.Location = new Point(0, Scale(8) + shown * Scale(50));
            _list.Controls.Add(tail);
        }

        // 行内容：徽章（类型）+ 日期区间（+提前 N 天）｜内容（可带 HH:mm）
        private void PaintRow(Graphics g, AgendaItem it)
        {
            string chip = ChipText(it);
            Color baseC = ChipColor(it);
            Color chipBg = PanelPalette.Blend(_list.BackColor, baseC, P.Dark ? 0.35f : 0.18f);
            int cw = TextRenderer.MeasureText(chip, _fSub).Width + Scale(16);
            DrawChip(g, new Rectangle(Scale(8), Scale(6), cw, Scale(18)), chip, chipBg, baseC);
            string meta = DateText(it) + (it.AdvanceDays > 0 ? "　提前 " + it.AdvanceDays + " 天" : "");
            Rectangle rMeta = new Rectangle(Scale(8) + cw + Scale(8), 0, rowWidth() - cw - Scale(16), Scale(30));
            TextRenderer.DrawText(g, meta, _fText, rMeta, P.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            string body = (it.Time != null ? it.Time + "　" : "") + it.Text;
            Rectangle rBody = new Rectangle(Scale(8), Scale(27), rowWidth() - Scale(16), Scale(16));
            TextRenderer.DrawText(g, body, _fText, rBody, P.Sub,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        private int rowWidth() { return _list.ClientSize.Width - Scale(24); }

        private static string ChipText(AgendaItem it)
        {
            if (it.Countdown) return "倒数";
            if (it.LunarMonth > 0) return "农历";
            if (it.SolarMonth > 0) return "每年";
            return it.EndDate > it.Date ? "跨天" : "日程";
        }

        private Color ChipColor(AgendaItem it)
        {
            if (it.Countdown) return P.Accent;
            if (it.LunarMonth > 0) return P.Red;
            if (it.SolarMonth > 0) return P.Good;
            return P.Blue;
        }

        private static string DateText(AgendaItem it)
        {
            if (it.Countdown) return AgendaStore.ItDate(it.Date);
            if (it.LunarMonth > 0) return "农历 " + it.LunarMonth.ToString("00", CultureInfo.InvariantCulture) + "-" + it.LunarDay.ToString("00", CultureInfo.InvariantCulture);
            if (it.SolarMonth > 0) return "每年 " + it.SolarMonth.ToString("00", CultureInfo.InvariantCulture) + "-" + it.SolarDay.ToString("00", CultureInfo.InvariantCulture);
            if (it.EndDate > it.Date) return AgendaStore.ItDate(it.Date) + " ~ " + AgendaStore.ItDate(it.EndDate);
            return AgendaStore.ItDate(it.Date);
        }

        private void BuildBottom()
        {
            int by = ClientSize.Height - Scale(44);
            RoundButton add = NewBtn("添加…", 84, false);
            add.Location = new Point(Scale(12), by);
            add.Click += delegate
            {
                if (GuardLoadError()) return;
                AgendaEditForm f = new AgendaEditForm(null);
                if (f.ShowDialog(this) == DialogResult.OK && f.Result != null)
                {
                    Row r = new Row { Cur = f.Result }; // 新增行：OrigLine=null，保存时追加
                    _rows.Add(r);
                    _selRow = r;
                    Persist();
                }
            };
            Controls.Add(add);

            RoundButton edit = NewBtn("编辑…", 84, false);
            edit.Location = new Point(Scale(104), by);
            edit.Click += delegate { DoEdit(); };
            Controls.Add(edit);

            RoundButton del = NewBtn("删除", 72, false);
            del.Location = new Point(Scale(196), by);
            del.Click += delegate { DoDelete(); };
            Controls.Add(del);

            RoundButton txt = NewBtn("文本编辑…", 96, false);
            txt.Location = new Point(Scale(276), by);
            txt.Click += delegate
            {
                AgendaStore.EnsureFile();
                try
                {
                    Process.Start("notepad.exe", AgendaStore.FilePath);
                    Close(); // 文本改动不在本窗跟踪，关闭后重新打开即见最新
                }
                catch (Exception ex) { MessageBox.Show("打开文本失败：" + ex.Message, "日程管理"); }
            };
            Controls.Add(txt);
            // 关闭走右上角 × 或 Esc，不再放冗余按钮
        }

        // 读取失败时禁用写操作（审查 T02）：防把读失败当成空列表去覆盖文件
        private bool GuardLoadError()
        {
            if (AgendaStore.LoadError == null || _rows.Count > 0) return false;
            MessageBox.Show("日程文件读取失败（" + AgendaStore.LoadError + "），为防数据丢失已暂停修改。", "日程管理");
            return true;
        }

        private void DoEdit()
        {
            if (GuardLoadError()) return;
            if (_selRow == null) { MessageBox.Show("先在列表中选中一条日程（双击可直接编辑）。", "日程管理"); return; }
            AgendaEditForm f = new AgendaEditForm(_selRow.Cur);
            if (f.ShowDialog(this) == DialogResult.OK && f.Result != null)
            {
                _selRow.Cur = f.Result;
                _selRow.Edited = true;
                Persist();
            }
        }

        private void DoDelete()
        {
            if (GuardLoadError()) return;
            if (_selRow == null) { MessageBox.Show("先在列表中选中一条日程。", "日程管理"); return; }
            if (MessageBox.Show("删除选中的日程「" + _selRow.Cur.Text + "」？", "日程管理",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            _selRow.Removed = true; // 行级提交（OrigLine!=null 时按行删除；本次新增的行直接无痕迹）
            _selRow = null;
            Persist();
        }

        // 行级合并保存（审查 T01/T14）+ 推送飞书；成功后从磁盘重载工作行，
        // 注释与无法解析的历史行由合并不动它们来保证（不再"附回后清空"）
        private void Persist()
        {
            List<AgendaStore.ManagerEdit> edits = new List<AgendaStore.ManagerEdit>();
            foreach (Row r in _rows)
            {
                if (r.OrigLine == null)
                {
                    if (!r.Removed) edits.Add(new AgendaStore.ManagerEdit { OrigLine = null, Item = r.Cur });
                    continue; // 本次新增又被删除 = 不留痕迹
                }
                if (r.Removed) edits.Add(new AgendaStore.ManagerEdit { OrigLine = r.OrigLine, Item = null });
                else if (r.Edited) edits.Add(new AgendaStore.ManagerEdit { OrigLine = r.OrigLine, Item = r.Cur });
            }
            if (edits.Count > 0)
            {
                string err = AgendaStore.SaveManagerEdits(edits);
                if (err != null) { MessageBox.Show(err, "日程管理"); return; }
                FeishuSync.PushSoon();
            }
            ReloadRows();
            RebuildList();
        }
    }

    // 单条日程编辑（日程管理弹窗调起）：结构化字段 + 保存行预览，杜绝手写格式出错
    internal sealed class AgendaEditForm : ThemedDialog
    {
        private static readonly string[] KindNames = { "一次性日程", "跨天日程", "每年公历", "每年农历", "倒数日" };

        private ComboBox _cboKind;
        private DateTimePicker _d1, _d2;
        private NumericUpDown _nudSM, _nudSD, _nudLM, _nudLD, _nudAdv;
        private CheckBox _cbTime;
        private DateTimePicker _dTime;
        private TextBox _tbText;
        private Label _lblD1, _lblD2, _preview;
        private Panel _dyn;
        public AgendaItem Result;    // 保存成功时的条目

        public AgendaEditForm(AgendaItem src)
            : base(src == null ? "添加日程" : "编辑日程", 420, 390)
        {
            int padL = Scale(20), padR = Scale(20);
            int y = Scale(54);

            // 类型
            Label l1 = FieldLabel(padL, y, "类型");
            _cboKind = new ComboBox();
            _cboKind.DropDownStyle = ComboBoxStyle.DropDownList;
            _cboKind.Font = _fText;
            _cboKind.Size = new Size(Scale(160), Scale(24));
            _cboKind.Location = new Point(ClientSize.Width - padR - Scale(160), y - Scale(3));
            foreach (string s in KindNames) _cboKind.Items.Add(s);
            _cboKind.SelectedIndexChanged += delegate { SyncKind(); UpdatePreview(); };
            Controls.Add(_cboKind);
            y += Scale(40);

            // 提前提醒（N 天前弹提醒，0=不提前；对 一次性/跨天/每年公历/每年农历/倒数 生效——
            // 农历按当年实际发生日换算，见 AdvanceDue 的 TryNextLunarOccurrence）
            Label lAdv = FieldLabel(padL, y, "提前提醒");
            _nudAdv = new NumericUpDown();
            _nudAdv.Minimum = 0;
            _nudAdv.Maximum = 99;
            _nudAdv.Font = _fText;
            _nudAdv.Size = new Size(Scale(56), Scale(24));
            _nudAdv.Location = new Point(ClientSize.Width - padR - Scale(160), y - Scale(4));
            _nudAdv.Value = src != null && src.AdvanceDays > 0 ? src.AdvanceDays : 0;
            _nudAdv.ValueChanged += delegate { UpdatePreview(); };
            Controls.Add(_nudAdv);
            Label lAdv2 = new Label();
            lAdv2.Text = "天（0 = 不提前）";
            lAdv2.Font = _fSub;
            lAdv2.ForeColor = P.Sub;
            lAdv2.BackColor = P.Back;
            lAdv2.AutoSize = true;
            lAdv2.Location = new Point(ClientSize.Width - padR - Scale(160) + Scale(64), y + Scale(2));
            Controls.Add(lAdv2);
            y += Scale(40);

            // 日期 / 月日 动态区（随类型切换显隐与文案）
            _dyn = new DbPanel();
            _dyn.Size = new Size(ClientSize.Width - padL - padR, Scale(34));
            _dyn.Location = new Point(padL, y);
            _dyn.BackColor = P.Back;
            Controls.Add(_dyn);
            _lblD1 = new Label();
            _lblD1.Font = _fText;
            _lblD1.ForeColor = P.Text;
            _lblD1.BackColor = P.Back;
            _lblD1.AutoSize = true;
            _lblD1.Location = new Point(0, Scale(7));
            _dyn.Controls.Add(_lblD1);
            _d1 = MakeDate(SrcDate(src));
            _d1.Location = new Point(Scale(96), Scale(3));
            _d1.ValueChanged += delegate { UpdatePreview(); };
            _dyn.Controls.Add(_d1);
            _lblD2 = new Label();
            _lblD2.Text = "结束";
            _lblD2.Font = _fText;
            _lblD2.ForeColor = P.Text;
            _lblD2.BackColor = P.Back;
            _lblD2.AutoSize = true;
            _lblD2.Location = new Point(Scale(226), Scale(7));
            _dyn.Controls.Add(_lblD2);
            _d2 = MakeDate(src != null && src.EndDate > src.Date ? src.EndDate : DateTime.Today.AddDays(1));
            _d2.Location = new Point(Scale(266), Scale(3));
            _d2.Size = new Size(Scale(114), Scale(24));
            _d2.ValueChanged += delegate { UpdatePreview(); };
            _dyn.Controls.Add(_d2);
            _nudSM = MakeNud(1, 12, src != null && src.SolarMonth > 0 ? src.SolarMonth : 1, Scale(96), delegate { UpdatePreview(); });
            _dyn.Controls.Add(_nudSM);
            _nudSD = MakeNud(1, 31, src != null && src.SolarDay > 0 ? src.SolarDay : 1, Scale(160), delegate { UpdatePreview(); });
            _dyn.Controls.Add(_nudSD);
            _nudLM = MakeNud(1, 12, src != null && src.LunarMonth > 0 ? src.LunarMonth : 1, Scale(96), delegate { UpdatePreview(); });
            _dyn.Controls.Add(_nudLM);
            _nudLD = MakeNud(1, 30, src != null && src.LunarDay > 0 ? src.LunarDay : 1, Scale(160), delegate { UpdatePreview(); });
            _dyn.Controls.Add(_nudLD);
            y += Scale(40);

            // 时间（勾选「定时提醒」后用选择器挑时:分，避免手写格式出错）
            Label lt = FieldLabel(padL, y, "时间");
            _cbTime = new CheckBox();
            _cbTime.Text = "定时提醒";
            _cbTime.Font = _fText;
            _cbTime.ForeColor = P.Text;
            _cbTime.BackColor = P.Back;
            _cbTime.AutoSize = true;
            _cbTime.Location = new Point(ClientSize.Width - padR - Scale(160), y - Scale(2));
            Controls.Add(_cbTime);
            _dTime = new DateTimePicker();
            _dTime.Format = DateTimePickerFormat.Custom;
            _dTime.CustomFormat = "HH:mm";
            _dTime.ShowUpDown = true;
            _dTime.Font = _fText;
            _dTime.Size = new Size(Scale(76), Scale(24));
            _dTime.Location = new Point(ClientSize.Width - padR - Scale(72), y - Scale(3));
            _dTime.Enabled = false;
            _dTime.ValueChanged += delegate { UpdatePreview(); };
            Controls.Add(_dTime);
            _cbTime.CheckedChanged += delegate { _dTime.Enabled = _cbTime.Checked; UpdatePreview(); };
            if (src != null && src.Time != null)
            {
                int hh, mm;
                string[] tt = src.Time.Split(':');
                if (tt.Length == 2 && int.TryParse(tt[0], out hh) && int.TryParse(tt[1], out mm))
                {
                    _dTime.Value = DateTime.Today.AddHours(hh).AddMinutes(mm);
                    _cbTime.Checked = true; // 触发启用 + 预览
                }
            }
            y += Scale(40);

            // 内容（整行）
            Label lc = new Label();
            lc.Text = "内容";
            lc.Font = _fText;
            lc.ForeColor = P.Text;
            lc.BackColor = P.Back;
            lc.AutoSize = true;
            lc.Location = new Point(padL, y);
            Controls.Add(lc);
            y += Scale(22);
            _tbText = new TextBox();
            if (src != null) _tbText.Text = src.Text;
            Panel box = NewTextWrap(_tbText, ClientSize.Width - padL - padR, Scale(46));
            box.Location = new Point(padL, y);
            Controls.Add(box);
            _tbText.TextChanged += delegate { UpdatePreview(); };
            y += Scale(56);

            // 保存预览：将写入的规范行（用户无需记格式）
            _preview = new Label();
            _preview.Font = _fSub;
            _preview.ForeColor = P.Blue;
            _preview.BackColor = P.Back;
            _preview.AutoSize = false;
            _preview.Size = new Size(ClientSize.Width - padL - padR, Scale(18));
            _preview.Location = new Point(padL, y);
            Controls.Add(_preview);

            // 保存 / 取消
            RoundButton cancel = NewBtn("取消", 72, false);
            cancel.Location = new Point(ClientSize.Width - padR - Scale(80), ClientSize.Height - Scale(44));
            cancel.Click += delegate { Close(); };
            Controls.Add(cancel);
            RoundButton ok = NewBtn("保存", 80, true);
            ok.Location = new Point(ClientSize.Width - padR - Scale(168), ClientSize.Height - Scale(44));
            ok.Click += delegate { Save(); };
            Controls.Add(ok);

            _cboKind.SelectedIndex = KindIndexOf(src); // 触发 SyncKind + UpdatePreview
            UpdatePreview();
        }

        private Label FieldLabel(int x, int y, string text)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = _fText;
            l.ForeColor = P.Text;
            l.BackColor = P.Back;
            l.AutoSize = true;
            l.Location = new Point(x, y);
            Controls.Add(l);
            return l;
        }

        private NumericUpDown MakeNud(int min, int max, int val, int x, EventHandler changed)
        {
            NumericUpDown n = new NumericUpDown();
            n.Minimum = min;
            n.Maximum = max;
            n.Value = val;
            n.Font = _fText;
            n.Size = new Size(Scale(56), Scale(24));
            n.Location = new Point(x, Scale(3));
            n.ValueChanged += delegate { changed(this, EventArgs.Empty); };
            return n;
        }

        private static DateTime SrcDate(AgendaItem src)
        {
            // 审查 R05：每年/农历条目的 Date 是占位（0001-01-01），直接赋给
            // DateTimePicker.Value 会在构造阶段抛超出 MinDate 异常——整个编辑窗打不开。
            // 钳到控件支持范围，取"今天"作为此类条目的默认基准日
            DateTime d = src != null && src.Date != DateTime.MinValue ? src.Date : DateTime.Today;
            if (d < DateTimePicker.MinimumDateTime || d > DateTimePicker.MaximumDateTime) d = DateTime.Today;
            return d;
        }

        private static int KindIndexOf(AgendaItem src)
        {
            if (src == null) return 0;
            if (src.Countdown) return 4;
            if (src.LunarMonth > 0) return 3;
            if (src.SolarMonth > 0) return 2;
            return src.EndDate > src.Date ? 1 : 0;
        }

        private void SyncKind()
        {
            if (_dyn == null || _lblD1 == null) return;
            int k = _cboKind.SelectedIndex;
            if (k < 0) k = 0;
            bool multi = k == 1, solar = k == 2, lunar = k == 3;
            _lblD1.Text = multi ? "开始" : (k == 4 ? "目标日" : (solar || lunar ? "月 / 日" : "日期"));
            _d1.Visible = !solar && !lunar;
            _lblD2.Visible = multi;
            _d2.Visible = multi;
            _nudSM.Visible = solar;
            _nudSD.Visible = solar;
            _nudLM.Visible = lunar;
            _nudLD.Visible = lunar;
        }

        // 从当前字段构建条目；不完整/非法时返回 null 并给出错误文案（保存前预览共用）
        private AgendaItem TryBuild(out string err)
        {
            err = null;
            if (_tbText == null) return null;
            string text = _tbText.Text.Trim();
            if (text.Length == 0) { err = "内容不能为空。"; return null; }
            string time = _cbTime.Checked ? _dTime.Value.ToString("HH:mm") : null;
            AgendaItem it = new AgendaItem();
            it.AdvanceDays = (int)_nudAdv.Value;
            int k = _cboKind.SelectedIndex;
            if (k < 0) k = 0;
            if (k == 0)
            {
                it.Date = _d1.Value.Date;
            }
            else if (k == 1)
            {
                it.Date = _d1.Value.Date;
                it.EndDate = _d2.Value.Date;
                if (it.EndDate < it.Date) { err = "结束日期早于开始日期。"; return null; }
            }
            else if (k == 2)
            {
                it.SolarMonth = (int)_nudSM.Value;
                it.SolarDay = (int)_nudSD.Value;
                // 审查 R06：表单与解析器共用同一月日规则——此前 02-31 能保存成功，
                // 重新加载时被 ParseLine 拒绝，条目"凭空消失"。02-29 按约定合法（闰年生效）
                if (it.SolarDay > DateTime.DaysInMonth(2000, it.SolarMonth))
                { err = "公历 " + it.SolarMonth.ToString("00", CultureInfo.InvariantCulture) + " 月没有 "
                    + it.SolarDay.ToString("00", CultureInfo.InvariantCulture) + " 日（02-29 闰年生效）。"; return null; }
            }
            else if (k == 3)
            {
                it.LunarMonth = (int)_nudLM.Value;
                it.LunarDay = (int)_nudLD.Value;
                // 农历大月 30、小月 29：三十并非每月都有，允许录入（当年不存在则农历
                // 换算自动顺延说明见 AdvanceDue），但 1~30 范围外的组合不产生
                if (it.LunarDay < 1 || it.LunarDay > 30) { err = "农历日需在 1~30。"; return null; }
            }
            else
            {
                it.Countdown = true;
                it.Date = _d1.Value.Date;
            }
            it.Time = time;
            it.Text = text;
            return it;
        }

        private void UpdatePreview()
        {
            if (_preview == null) return;
            string err;
            AgendaItem it = TryBuild(out err);
            _preview.Text = it != null ? "保存后将写入：" + AgendaStore.BuildLine(it) : err;
        }

        private void Save()
        {
            string err;
            AgendaItem it = TryBuild(out err);
            if (it == null) { MessageBox.Show(err, Text); return; }
            Result = it;
            DialogResult = DialogResult.OK;
        }
    }

    // 节假日配置条目（月历点选式编辑，展开为单日；写入时按日期排序）
    internal class HolidayOverrideEntry
    {
        public bool Work;       // true=班 false=休
        public DateTime Start, End;
    }

    // 节假日配置：月历点选式编辑——顶部选画笔（休/班/清除），点日历格即标记、同标再点取消；
    // 下方为只读汇总（连续同标合并显示）。写盘沿用 OverrideFilePath 规范格式（逐日一行），
    // ReloadOverrides 即时生效
    internal sealed class HolidayOverrideForm : ThemedDialog
    {
        private static readonly string Header =
            "# 节假日自定义配置（每年国务院公布调休安排后，在此补充即可）\r\n" +
            "# 内置规则已自动标注法定假日（元旦/春节/清明/五一/端午/中秋/国庆），无需在此重复。\r\n" +
            "# 格式：每行一条，以 休 或 班 开头，后跟日期，可带结束日期表示范围：\r\n" +
            "#   休 2026-10-01 2026-10-08\r\n" +
            "#   班 2026-09-27\r\n";

        private Panel _top;             // ‹ 年月 › + 画笔 chips（自绘）
        private Panel _cal;             // 月历编辑区（自绘）
        private Panel _list;            // 只读汇总（连续同标合并显示）
        private List<HolidayOverrideEntry> _items = new List<HolidayOverrideEntry>();
        private List<string> _extra = new List<string>();   // 无法解析的历史行（保存时附回末尾）
        private DateTime _viewMonth;    // 月历当前月（该月 1 号）
        private int _brush;             // 画笔：0=标休 1=标班 2=清除
        private int _hotCell = -1;      // 月历悬停格（0..41，-1 无）
        private int _hotTool = -1;      // 顶栏悬停：0..2=画笔 3=‹ 4=›

        private static readonly string[] WeekNames = { "一", "二", "三", "四", "五", "六", "日" };

        public HolidayOverrideForm()
            : base("节假日配置", 560, 640)
        {
            _viewMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            LoadFile();
            BuildForm();
            RebuildList();
        }

        private void LoadFile()
        {
            try
            {
                CalendarData.EnsureOverrideFile();
                foreach (string raw in File.ReadAllLines(CalendarData.OverrideFilePath))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    HolidayOverrideEntry en = ParseEntry(line);
                    if (en != null)
                    {
                        // 区间展开为逐日（点选编辑的最小粒度是「天」；写盘时逐日一行）
                        for (DateTime d = en.Start; d <= en.End; d = d.AddDays(1))
                            _items.Add(new HolidayOverrideEntry { Work = en.Work, Start = d.Date, End = d.Date });
                    }
                    else _extra.Add(line);
                }
            }
            catch { }
        }

        // 与 CalendarData.LoadOverrides 同规则：休/班 + 起始 [结束]（范围 ≤ 60 天）
        private static HolidayOverrideEntry ParseEntry(string line)
        {
            string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return null;
            bool work = parts[0] == "班";
            bool rest = parts[0] == "休";
            if (!work && !rest) return null;
            DateTime start, end;
            if (!DateTime.TryParse(parts[1], out start)) return null;
            end = parts.Length >= 3 && DateTime.TryParse(parts[2], out end) ? end : start;
            if (end < start || (end - start).TotalDays > 60) return null;
            HolidayOverrideEntry en = new HolidayOverrideEntry();
            en.Work = work;
            en.Start = start.Date;
            en.End = end.Date;
            return en;
        }

        private HolidayOverrideEntry EntryAt(DateTime d)
        {
            return _items.Find(delegate(HolidayOverrideEntry e) { return e.Start == d.Date; });
        }

        // ---------- 布局 ----------

        private void BuildForm()
        {
            _top = new DbPanel();
            _top.Location = new Point(Scale(12), Scale(52));
            _top.Size = new Size(ClientSize.Width - Scale(24), Scale(36));
            _top.BackColor = P.Back;
            _top.Cursor = Cursors.Hand;
            _top.Paint += TopPaint;
            _top.MouseMove += TopMove;
            _top.MouseLeave += delegate { if (_hotTool != -1) { _hotTool = -1; _top.Invalidate(); } };
            _top.MouseClick += TopClick;
            Controls.Add(_top);

            _cal = new DbPanel();
            _cal.Location = new Point(Scale(12), Scale(96));
            _cal.Size = new Size(ClientSize.Width - Scale(24), Scale(300));
            _cal.BackColor = P.Dark ? Color.FromArgb(40, 40, 40) : Color.FromArgb(250, 250, 250);
            _cal.Cursor = Cursors.Hand;
            _cal.Paint += CalPaint;
            _cal.MouseMove += CalMove;
            _cal.MouseLeave += delegate { if (_hotCell != -1) { _hotCell = -1; _cal.Invalidate(); } };
            _cal.MouseClick += CalClick;
            Controls.Add(_cal);

            _list = new DbPanel();
            _list.Location = new Point(Scale(12), Scale(404));
            _list.Size = new Size(ClientSize.Width - Scale(24), ClientSize.Height - Scale(404) - Scale(48));
            _list.AutoScroll = true;
            _list.BackColor = P.Back;
            Controls.Add(_list);

            int by = ClientSize.Height - Scale(44);
            RoundButton txt = NewBtn("文本编辑…", 96, false);
            txt.Location = new Point(Scale(16), by);
            txt.Click += delegate
            {
                CalendarData.EnsureOverrideFile();
                try
                {
                    Process.Start("notepad.exe", CalendarData.OverrideFilePath);
                    Close(); // 文本改动不在本窗跟踪，关闭后重新打开即见最新
                }
                catch (Exception ex) { MessageBox.Show("打开文本失败：" + ex.Message, Text); }
            };
            Controls.Add(txt);
            Label tip = new Label();
            tip.Text = "选好画笔后在月历上点日期标记，再点一次取消；关闭走右上角 × 或 Esc";
            tip.Font = _fSub;
            tip.ForeColor = P.Sub;
            tip.BackColor = P.Back;
            tip.AutoSize = true;
            tip.Location = new Point(Scale(122), by + Scale(8));
            Controls.Add(tip);
        }

        // ---------- 顶栏：翻月 + 画笔 ----------

        private Rectangle TopPrev() { return new Rectangle(Scale(8), Scale(2), Scale(32), Scale(32)); }
        private Rectangle TopNext() { return new Rectangle(Scale(96), Scale(2), Scale(32), Scale(32)); }
        private Rectangle TopTitle() { return new Rectangle(Scale(44), 0, Scale(120), _top.Height); }

        private Rectangle TopChip(int i)   // 0=休 1=班 2=清除（右侧从右往左排）
        {
            int x = _top.Width - Scale(8);
            x -= Scale(56);
            if (i == 2) return new Rectangle(x, Scale(4), Scale(56), Scale(28));
            x -= Scale(6) + Scale(44);
            if (i == 1) return new Rectangle(x, Scale(4), Scale(44), Scale(28));
            x -= Scale(6) + Scale(44);
            return new Rectangle(x, Scale(4), Scale(44), Scale(28));
        }

        private void TopPaint(object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (_hotTool == 3)
                using (SolidBrush b = new SolidBrush(P.Hover))
                    g.FillPath(b, UiDraw.RoundedPath(TopPrev(), Scale(6)));
            if (_hotTool == 4)
                using (SolidBrush b = new SolidBrush(P.Hover))
                    g.FillPath(b, UiDraw.RoundedPath(TopNext(), Scale(6)));
            TextRenderer.DrawText(g, "‹", _fClose, TopPrev(), P.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "›", _fClose, TopNext(), P.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, _viewMonth.ToString("yyyy年M月"), _fTitle, TopTitle(), P.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            string[] names = { "休", "班", "清除" };
            for (int i = 0; i < 3; i++)
            {
                Rectangle r = TopChip(i);
                bool sel = _brush == i;
                Color bg, fg;
                if (sel)
                {
                    bg = i == 0 ? P.RestFg : i == 1 ? P.WorkFg : P.Sub;
                    fg = Color.White;
                }
                else
                {
                    bg = _hotTool == i ? PanelPalette.Blend(P.BtnBg, P.Text, 0.12f) : P.BtnBg;
                    fg = P.Text;
                }
                DrawChip(g, r, names[i], bg, fg);
            }
        }

        private void TopMove(object s, MouseEventArgs e)
        {
            int hot = -1;
            for (int i = 0; i < 3; i++)
                if (TopChip(i).Contains(e.Location)) { hot = i; break; }
            if (hot == -1 && TopPrev().Contains(e.Location)) hot = 3;
            if (hot == -1 && TopNext().Contains(e.Location)) hot = 4;
            if (hot != _hotTool) { _hotTool = hot; _top.Invalidate(); }
        }

        private void TopClick(object s, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            for (int i = 0; i < 3; i++)
                if (TopChip(i).Contains(e.Location)) { _brush = i; _top.Invalidate(); return; }
            if (TopPrev().Contains(e.Location)) { _viewMonth = _viewMonth.AddMonths(-1); _cal.Invalidate(); return; }
            if (TopNext().Contains(e.Location)) { _viewMonth = _viewMonth.AddMonths(1); _cal.Invalidate(); return; }
        }

        // ---------- 月历编辑区 ----------

        private int CalCellW() { return (_cal.Width - Scale(16)) / 7; }

        private Rectangle CalCell(int i)
        {
            int col = i % 7, row = i / 7;
            return new Rectangle(Scale(8) + col * CalCellW(), Scale(22) + row * Scale(46), CalCellW() - Scale(4), Scale(44));
        }

        private DateTime CellDate(int i)
        {
            DateTime first = new DateTime(_viewMonth.Year, _viewMonth.Month, 1);
            int offset = ((int)first.DayOfWeek + 6) % 7; // 周一=0
            return first.AddDays(i - offset);
        }

        private void CalPaint(object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int c = 0; c < 7; c++)
            {
                Rectangle hr = new Rectangle(Scale(8) + c * CalCellW(), Scale(2), CalCellW() - Scale(4), Scale(16));
                TextRenderer.DrawText(g, WeekNames[c], _fSub, hr, P.Sub,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            DateTime today = DateTime.Today;
            for (int i = 0; i < 42; i++)
            {
                Rectangle r = CalCell(i);
                DateTime d = CellDate(i);
                if (d.Month != _viewMonth.Month) continue;
                bool todayCell = d == today;
                if (i == _hotCell && !todayCell)
                    using (SolidBrush b = new SolidBrush(P.Hover))
                        g.FillPath(b, UiDraw.RoundedPath(r, Scale(6)));
                if (todayCell)
                    using (SolidBrush b = new SolidBrush(P.SelBg))
                        g.FillPath(b, UiDraw.RoundedPath(r, Scale(6)));
                Rectangle rNum = new Rectangle(r.X, r.Y + Scale(3), r.Width, Scale(18));
                bool weekend = i % 7 >= 5;
                TextRenderer.DrawText(g, d.Day.ToString(), _fText, rNum, weekend ? P.Red : P.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Top);
                HolidayOverrideEntry en = EntryAt(d);
                if (en != null)
                {
                    int bw = Scale(34);
                    DrawChip(g, new Rectangle(r.X + (r.Width - bw) / 2, r.Bottom - Scale(19), bw, Scale(15)),
                        en.Work ? "班" : "休", en.Work ? P.WorkBg : P.RestBg, en.Work ? P.WorkFg : P.RestFg);
                }
                if (todayCell)
                    using (Pen pen = new Pen(P.Accent))
                        g.DrawPath(pen, UiDraw.RoundedPath(r, Scale(6)));
            }
        }

        private void CalMove(object s, MouseEventArgs e)
        {
            int hot = -1;
            for (int i = 0; i < 42; i++)
                if (CalCell(i).Contains(e.Location) && CellDate(i).Month == _viewMonth.Month) { hot = i; break; }
            if (hot != _hotCell) { _hotCell = hot; _cal.Invalidate(); }
        }

        private void CalClick(object s, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            for (int i = 0; i < 42; i++)
                if (CalCell(i).Contains(e.Location))
                {
                    DateTime d = CellDate(i);
                    if (d.Month == _viewMonth.Month) ApplyBrush(d);
                    return;
                }
        }

        // 画笔应用：点格标休/班，同标再点一次取消，「清除」擦除
        private void ApplyBrush(DateTime d)
        {
            HolidayOverrideEntry en = EntryAt(d);
            if (_brush == 2)
            {
                if (en == null) return;
                _items.Remove(en);
            }
            else if (en == null)
            {
                _items.Add(new HolidayOverrideEntry { Work = _brush == 1, Start = d, End = d });
            }
            else if (en.Work == (_brush == 1))
            {
                _items.Remove(en);
            }
            else
            {
                en.Work = _brush == 1;
            }
            Persist();
        }

        // ---------- 只读汇总（连续同标合并显示） ----------

        private void RebuildList()
        {
            if (_list != null) { Controls.Remove(_list); _list.Dispose(); }
            _list = new DbPanel();
            _list.Location = new Point(Scale(12), Scale(404));
            _list.Size = new Size(ClientSize.Width - Scale(24), ClientSize.Height - Scale(404) - Scale(48));
            _list.AutoScroll = true;
            _list.BackColor = P.Back;
            Controls.Add(_list);
            _list.BringToFront();
            _items.Sort(delegate(HolidayOverrideEntry a, HolidayOverrideEntry b) { return a.Start.CompareTo(b.Start); });
            Color rowLine = P.Dark ? Color.FromArgb(60, 60, 60) : Color.FromArgb(224, 224, 224);
            int y = Scale(6);
            int idx = 0;
            while (idx < _items.Count)
            {
                HolidayOverrideEntry first = _items[idx];
                DateTime end = first.End;
                int cnt = 1, j = idx + 1;
                while (j < _items.Count && _items[j].Work == first.Work && _items[j].Start == end.AddDays(1))
                {
                    end = _items[j].End;
                    cnt++;
                    j++;
                }
                Panel row = new DbPanel();
                row.Size = new Size(_list.ClientSize.Width - Scale(24), Scale(30));
                row.Location = new Point(Scale(10), y);
                row.BackColor = _list.BackColor;
                HolidayOverrideEntry capFirst = first;
                DateTime capEnd = end;
                int capCnt = cnt;
                row.Paint += delegate(object s2, PaintEventArgs e2)
                {
                    Graphics g = e2.Graphics;
                    DrawChip(g, new Rectangle(Scale(8), Scale(6), Scale(34), Scale(18)),
                        capFirst.Work ? "班" : "休", capFirst.Work ? P.WorkBg : P.RestBg, capFirst.Work ? P.WorkFg : P.RestFg);
                    string meta = capFirst.Start.ToString("yyyy-MM-dd")
                        + (capCnt > 1 ? " ~ " + capEnd.ToString("yyyy-MM-dd") : "")
                        + "（" + capCnt + " 天）";
                    TextRenderer.DrawText(g, meta, _fText,
                        new Rectangle(Scale(8) + Scale(44), 0, row.Width - Scale(16) - Scale(44), row.Height), P.Text,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                };
                _list.Controls.Add(row);
                y += Scale(34);
                idx = j;
            }
            if (_items.Count == 0)
            {
                Label empty = new Label();
                empty.Text = "暂无自定义配置——选好画笔后在月历上点选即可标记";
                empty.Font = _fSub;
                empty.ForeColor = P.Sub;
                empty.BackColor = _list.BackColor;
                empty.AutoSize = true;
                empty.Location = new Point(Scale(16), Scale(10));
                _list.Controls.Add(empty);
            }
            Label tail = new Label();
            tail.Size = new Size(1, Scale(10));
            tail.Location = new Point(0, y);
            _list.Controls.Add(tail);
        }

        // 写盘（逐日一行，按日期排序）+ 即时重载日历
        private void Persist()
        {
            try
            {
                _items.Sort(delegate(HolidayOverrideEntry a, HolidayOverrideEntry b) { return a.Start.CompareTo(b.Start); });
                Directory.CreateDirectory(Path.GetDirectoryName(CalendarData.OverrideFilePath));
                List<string> lines = new List<string>(Header.Split(new[] { "\r\n" }, StringSplitOptions.None));
                foreach (HolidayOverrideEntry en in _items)
                    lines.Add((en.Work ? "班 " : "休 ") + en.Start.ToString("yyyy-MM-dd"));
                if (_extra.Count > 0) lines.AddRange(_extra); // 解析失败的历史行原样保留
                File.WriteAllLines(CalendarData.OverrideFilePath, lines.ToArray());
            }
            catch (Exception ex)
            {
                MessageBox.Show("保存失败：" + ex.Message, Text);
                return;
            }
            CalendarData.ReloadOverrides();
            RebuildList();
            if (_cal != null) _cal.Invalidate();
        }
    }

    // ============================ 设置窗口 ============================

    // U1 设置窗重构：左侧分类导航 + 右侧行式布局（标题+灰色说明+右控件，参考 Win11 设置/ElevenClock）。
    // 无边框圆角自绘，跟随 PanelPalette 深浅色主题与强调色；改动即时保存（文本框失焦/回车生效）。
    // 坐标按 96dpi 设计、经 Scale() 按 DPI 缩放（AutoScaleMode 关闭，避免双重缩放）。
    internal sealed class SettingsForm : Form
    {
        private readonly ClockForm _clock;
        private PanelPalette P;
        private float _s;
        private int _navW, _headH;

        private Font _fHeader, _fNav, _fPage, _fTitle, _fDesc, _fCtl, _fClose;
        private readonly List<Font> _fonts = new List<Font>(); // 统一在窗体关闭时释放

        private Panel _nav, _content;
        private int _page;                 // 当前导航页：0 外观 1 时钟 2 提醒与交互 3 假日与日程 4 数据与备份
        private int _navHot = -1;
        private bool _closeHot;
        private Rectangle _closeRect;

        private bool _building;            // 构建页面期间抑制即时保存事件
        private bool _textDirty;           // 文本框有未提交编辑（失焦/回车/关窗时兜底提交）
        private int _rowY;                 // 构建当前页时的行游标

        // 当前页控件引用（切页重建；即时保存模式下无跨页脏状态）
        private CheckBox _cbSeconds, _cbWeekday, _cbDateLine, _cbLocal, _cbTz2, _cbWeekNum, _cbAutoFetch, _cbAutoStart, _cbHotkey;
        private CheckBox _cbMainTzFollow; // Z3：主时区「跟随系统」勾选框
        private TextBox _tbFormat, _tbTzLabel;
        private ComboBox _cboTz, _cboMainTz, _cboClickL, _cboClickM, _cboAdv;
        private RadioButton _rbFollow, _rbLight, _rbDark;
        private Label _lblFetch;
        private Label _lblMainTz; // Z3：主时区行说明（跟随系统时显示当前系统时区）
        private Label _lblFeishu; // U5：「飞书同步」行摘要（弹窗关闭后刷新）
        private string _accent;
        private Button[] _swatchBtns;   // 强调色色板（选中态标 ✓）
        private string[] _swatchHtml;

        private static readonly string[] NavItems = { "外观", "时钟", "提醒与交互", "假日与日程", "数据与备份" };

        // 时钟点击动作文案（下标即动作枚举：0=面板 1=设置 2=新建日程 3=无）
        private static readonly string[] ClickActions = { "打开日历面板", "打开设置", "新建日程", "无操作" };
        private static readonly int[] _advOptions = { 0, 1, 3, 5, 10, 15, 30 };

        // F3：主时区候选（北京默认 + 常用城市）；第二时区沿用城市表。
        // Z3：「跟随本机」从候选里移除——由主时区行左侧的「跟随系统」勾选框承担，
        // 旧 settings.ini 里的 MainTzId=Local 由 FinishLoad 迁移为勾选状态
        private static readonly SettingsForm.TzItem[] MainTzOptions =
        {
            new SettingsForm.TzItem("北京（默认）", "China Standard Time"),
            new SettingsForm.TzItem("协调世界时", "UTC"),
            new SettingsForm.TzItem("伦敦", "GMT Standard Time"),
            new SettingsForm.TzItem("纽约", "Eastern Standard Time"),
            new SettingsForm.TzItem("洛杉矶", "Pacific Standard Time"),
            new SettingsForm.TzItem("东京", "Tokyo Standard Time"),
            new SettingsForm.TzItem("新加坡", "Singapore Standard Time"),
            new SettingsForm.TzItem("悉尼", "AUS Eastern Standard Time"),
            new SettingsForm.TzItem("曼谷", "SE Asia Standard Time"),
            new SettingsForm.TzItem("迪拜", "Arabian Standard Time"),
            new SettingsForm.TzItem("莫斯科", "Russia Time Zone 3"),
        };

        private static readonly SettingsForm.TzItem[] TzOptions =
        {
            new SettingsForm.TzItem("协调世界时", "UTC"),
            new SettingsForm.TzItem("伦敦", "GMT Standard Time"),
            new SettingsForm.TzItem("纽约", "Eastern Standard Time"),
            new SettingsForm.TzItem("洛杉矶", "Pacific Standard Time"),
            new SettingsForm.TzItem("东京", "Tokyo Standard Time"),
            new SettingsForm.TzItem("新加坡", "Singapore Standard Time"),
            new SettingsForm.TzItem("悉尼", "AUS Eastern Standard Time"),
            new SettingsForm.TzItem("曼谷", "SE Asia Standard Time"),
            new SettingsForm.TzItem("迪拜", "Arabian Standard Time"),
            new SettingsForm.TzItem("莫斯科", "Russia Time Zone 3"),
        };

        private class TzItem
        {
            public string Label, Id;
            public TzItem(string label, string id) { Label = label; Id = id; }
            public override string ToString()
            {
                string off = OffsetText(Id);
                return off.Length > 0 ? Label + "（" + off + "）" : Label;
            }
        }

        // 当前 UTC 偏移（含夏令时）；"Local"=本机时区，查不到的 Id 回退空串（只显示城市名）。
        // Z2：换算数学移到 MainClock.OffsetText(TimeZoneInfo)，与系统时区描述共用
        private static string OffsetText(string id)
        {
            try
            {
                TimeZoneInfo z = id == MainClock.LocalMarker ? TimeZoneInfo.Local : TimeZoneInfo.FindSystemTimeZoneById(id);
                return MainClock.OffsetText(z);
            }
            catch { return ""; }
        }

        private static int IndexOfId(SettingsForm.TzItem[] options, string id)
        {
            for (int i = 0; i < options.Length; i++)
                if (options[i].Id == id) return i;
            return 0; // 未知 Id（手改 ini 出错等）回退第一项
        }

        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private int Scale(int v) { return (int)Math.Round(v * _s); }

        public SettingsForm(ClockForm clock, int startPage)
        {
            _clock = clock;
            if (startPage >= 0 && startPage < NavItems.Length) _page = startPage; // Z5：--settings:N 直开指定页（默认 0 外观）
            _accent = Settings.Accent;
            Text = Brand.DisplayName + " · 设置";
            Icon = AppIcon.Shared;          // 任务栏/Alt-Tab 处显示品牌图标
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            // C6：与弹窗组一致——去置顶 + 任务栏按钮，整组可被其他应用覆盖
            ShowInTaskbar = true;
            TopMost = false;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None; // 坐标用 Scale() 手动缩放

            _s = 1f;
            try { using (Graphics g = CreateGraphics()) _s = g.DpiX / 96f; } catch { }
            int w = Scale(720), h = Scale(520);
            _navW = Scale(168); _headH = Scale(48);
            ClientSize = new Size(w, h);
            P = PanelPalette.Load();
            BackColor = P.Back;
            MakeFonts();
            // Region 覆盖整窗（含最后一列像素），避免右/下边缘透出桌面底色
            using (GraphicsPath p = UiDraw.RoundedPath(new Rectangle(0, 0, w, h), Scale(10)))
                Region = new Region(p);

            // 设置窗弹出在时钟所在的屏幕（副屏任务栏 → 副屏设置窗）
            Screen scr = _clock != null && !_clock.IsDisposed && !_clock.Bounds.IsEmpty
                ? Screen.FromRectangle(_clock.Bounds)
                : Screen.PrimaryScreen;
            var wa = scr.WorkingArea;
            Location = new Point(wa.Right - Width - Scale(24), wa.Bottom - Height - Scale(48));

            _closeRect = new Rectangle(w - Scale(16) - Scale(32), Scale(8), Scale(32), Scale(32));

            // 左侧分类导航（自绘：选中 SelBg+强调色，悬停 Hover；双缓冲防悬停闪烁）
            _nav = new DbPanel();
            _nav.Location = new Point(0, _headH);
            _nav.Size = new Size(_navW, h - _headH);
            _nav.BackColor = P.Back;
            _nav.Cursor = Cursors.Hand;
            _nav.Paint += NavPaint;
            _nav.MouseMove += delegate(object s, MouseEventArgs e)
            {
                int i = NavHit(e.Location);
                if (i != _navHot)
                {
                    int old = _navHot;
                    _navHot = i;
                    if (old >= 0) _nav.Invalidate(NavRect(old)); // 只重绘悬停变化的两项，避免整栏闪动
                    if (i >= 0) _nav.Invalidate(NavRect(i));
                }
            };
            _nav.MouseLeave += delegate
            {
                if (_navHot != -1) { _nav.Invalidate(NavRect(_navHot)); _navHot = -1; }
            };
            _nav.MouseClick += delegate(object s, MouseEventArgs e)
            {
                int i = NavHit(e.Location);
                if (i >= 0 && i != _page) { FlushText(); _page = i; BuildPage(); _nav.Invalidate(); }
            };
            Controls.Add(_nav);

            // 右侧内容区由 BuildPage() 按当前页整块创建（每次切页重建，无滚动残留）

            FormClosing += delegate { FlushText(); }; // 文本框未失焦的编辑兜底提交（Esc 直接关窗时）
            FormClosed += delegate
            {
                foreach (Font f in _fonts) f.Dispose();
                _fonts.Clear();
            };

            BuildPage();
        }

        private void MakeFonts()
        {
            _fHeader = AddFont(new Font("Microsoft YaHei UI", 11F, FontStyle.Bold));
            _fNav = AddFont(new Font("Microsoft YaHei UI", 9.5F));
            _fPage = AddFont(new Font("Microsoft YaHei UI", 11.5F, FontStyle.Bold));
            _fTitle = AddFont(new Font("Microsoft YaHei UI", 9.5F));
            _fDesc = AddFont(new Font("Microsoft YaHei UI", 8.25F));
            _fCtl = AddFont(new Font("Microsoft YaHei UI", 9F));
            _fClose = AddFont(new Font("Segoe UI", 12F));
        }

        private Font AddFont(Font f) { _fonts.Add(f); return f; }

        // ---------- 导航 ----------

        private Rectangle NavRect(int i)
        {
            return new Rectangle(Scale(12), Scale(12) + i * Scale(44), _nav.Width - Scale(24), Scale(36));
        }

        private int NavHit(Point p)
        {
            int i = (p.Y - Scale(12)) / Scale(44);
            if (i < 0 || i >= NavItems.Length) return -1;
            return NavRect(i).Contains(p) ? i : -1;
        }

        private void NavPaint(object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int i = 0; i < NavItems.Length; i++)
            {
                Rectangle r = NavRect(i);
                if (i == _page)
                {
                    using (SolidBrush b = new SolidBrush(P.SelBg)) g.FillPath(b, UiDraw.RoundedPath(r, Scale(6)));
                }
                else if (i == _navHot)
                {
                    using (SolidBrush b = new SolidBrush(P.Hover)) g.FillPath(b, UiDraw.RoundedPath(r, Scale(6)));
                }
                TextRenderer.DrawText(g, NavItems[i], _fNav, r, i == _page ? P.Accent : P.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
            using (Pen pen = new Pen(P.Border))
                g.DrawLine(pen, _nav.Width - 1, 0, _nav.Width - 1, _nav.Height);
        }

        // ---------- 页面构建 ----------

        private void BuildPage()
        {
            _building = true;
            // 内容面板整块重建：靠 AutoScroll 开关重置滚动会残留上一页的滚动量
            // （SuspendLayout 期间被恢复），把新页整体顶下去形成顶部大片留白；
            // 新面板从零开始，双缓冲同时消除滚动重绘闪烁
            if (_content != null)
            {
                Controls.Remove(_content);
                _content.Dispose();
            }
            _content = new DbPanel();
            _content.Location = new Point(_navW + 1, _headH);
            _content.Size = new Size(ClientSize.Width - _navW - 1, ClientSize.Height - _headH);
            _content.AutoScroll = true;
            _content.BackColor = P.Back;
            _content.Paint += delegate(object s, PaintEventArgs e2)
            {
                using (Pen pen = new Pen(P.Border)) e2.Graphics.DrawLine(pen, 0, 0, _content.Width, 0);
            };
            Controls.Add(_content);
            _content.BringToFront();
            _rowY = 0;
            switch (_page)
            {
                case 0: BuildAppearance(); break;
                case 1: BuildClock(); break;
                case 2: BuildInteract(); break;
                case 3: BuildHoliday(); break;
                case 4: BuildData(); break;
            }
            // 尾部留白（撑出滚动余量）
            Label tail = new Label();
            tail.Size = new Size(1, Scale(18));
            tail.Location = new Point(0, _rowY);
            tail.BackColor = P.Back;
            _content.Controls.Add(tail);
            _content.Select(); // 滚轮消息发给焦点控件：把焦点交给内容面板，切页后滚轮即可直接滚动
            _textDirty = false;
            _building = false;
        }

        private void AddPageTitle(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = _fPage;
            l.ForeColor = P.Text;
            l.BackColor = P.Back;
            l.AutoSize = true;
            l.Location = new Point(Scale(28), Scale(16));
            _content.Controls.Add(l);
            _rowY = Scale(16) + Scale(36);
        }

        // 一行：左侧标题(+灰色说明)，右侧控件，底部 1px 分隔线。
        // 返回说明 Label（无说明时返回 null）——「立即更新」行的动态状态文本用。
        private Label AddRow(string title, string desc, Control right, bool danger)
        {
            int padL = Scale(28), padR = Scale(24);
            int rowH = desc != null ? Scale(58) : Scale(44);

            Label t = new Label();
            t.Text = title;
            t.Font = _fTitle;
            t.ForeColor = danger ? P.Red : P.Text;
            t.BackColor = P.Back;
            t.AutoSize = true;
            t.Location = new Point(padL, _rowY + (desc != null ? Scale(9) : Scale(13)));
            _content.Controls.Add(t);

            Label descLabel = null;
            if (desc != null)
            {
                descLabel = new Label();
                descLabel.Text = desc;
                descLabel.Font = _fDesc;
                descLabel.ForeColor = P.Sub;
                descLabel.BackColor = P.Back;
                descLabel.AutoSize = true;
                descLabel.Location = new Point(padL, _rowY + Scale(31));
                _content.Controls.Add(descLabel);
            }

            if (right != null)
            {
                right.Font = _fCtl;
                right.BackColor = P.Back;
                right.ForeColor = P.Text;
                int cw = right is CheckBox ? right.GetPreferredSize(Size.Empty).Width : right.Width;
                right.Location = new Point(_content.Width - padR - cw, _rowY + (rowH - right.Height) / 2);
                _content.Controls.Add(right);
                right.BringToFront(); // WinForms 后加的 z 序在底：说明 Label 若过长延伸到按钮 x 区会盖住按钮（MCP 行实测），右侧控件一律提到最上层
            }

            Label sep = new Label();
            sep.BackColor = P.Border;
            sep.Location = new Point(padL, _rowY + rowH);
            sep.Size = new Size(_content.Width - padL - padR, 1);
            _content.Controls.Add(sep);
            _rowY += rowH;
            return descLabel;
        }

        // 全宽输入行：标题+说明在上，控件整行铺在下（Win11 文本输入行式样，避免长说明与右对齐控件相撞）
        private void AddRowFull(string title, string desc, Control right)
        {
            int padL = Scale(28), padR = Scale(24);
            int rowH = Scale(88);

            Label t = new Label();
            t.Text = title;
            t.Font = _fTitle;
            t.ForeColor = P.Text;
            t.BackColor = P.Back;
            t.AutoSize = true;
            t.Location = new Point(padL, _rowY + Scale(9));
            _content.Controls.Add(t);

            if (desc != null)
            {
                Label d = new Label();
                d.Text = desc;
                d.Font = _fDesc;
                d.ForeColor = P.Sub;
                d.BackColor = P.Back;
                d.AutoSize = true;
                d.Location = new Point(padL, _rowY + Scale(31));
                _content.Controls.Add(d);
            }

            right.Location = new Point(padL, _rowY + Scale(50));
            right.Width = _content.Width - padL - padR;
            _content.Controls.Add(right);

            Label sep = new Label();
            sep.BackColor = P.Border;
            sep.Location = new Point(padL, _rowY + rowH);
            sep.Size = new Size(_content.Width - padL - padR, 1);
            _content.Controls.Add(sep);
            _rowY += rowH;
        }

        // ---------- 通用控件工厂（统一接入主题色 + 即时保存事件） ----------

        private CheckBox NewCheck(bool val)
        {
            CheckBox cb = new CheckBox();
            cb.AutoSize = true;
            cb.Checked = val;
            cb.ForeColor = P.Text;
            cb.BackColor = P.Back;
            cb.Font = _fCtl;
            cb.CheckedChanged += delegate { Apply(); };
            return cb;
        }

        private ComboBox NewCombo(int w, int selIdx, object[] items)
        {
            ComboBox c = new ComboBox();
            c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.Size = new Size(w, Scale(24));
            foreach (object o in items) c.Items.Add(o);
            c.SelectedIndex = selIdx;
            c.SelectedIndexChanged += delegate { Apply(); };
            return c;
        }

        private RadioButton NewRadio(string text, bool val)
        {
            RadioButton rb = new RadioButton();
            rb.Text = text;
            rb.AutoSize = true;
            rb.Checked = val;
            rb.ForeColor = P.Text;
            rb.BackColor = P.Back;
            rb.Font = _fCtl;
            rb.CheckedChanged += delegate { Apply(); };
            return rb;
        }

        private RoundButton NewButton(string text, int w, bool primary)
        {
            RoundButton b = new RoundButton();
            b.Text = text;
            b.Size = new Size(w, Scale(30));
            b.Font = _fCtl;
            b.Primary = primary;
            b.Accent = P.Accent;
            if (primary) b.TextC = Color.White;
            else { b.TextC = P.Text; b.NeutralBg = P.BtnBg; b.NeutralBorder = P.Border; }
            return b;
        }

        // 文本框外包圆角描边容器（AgendaEditor 同款视觉）；失焦/回车提交，输入仅标脏
        private Panel NewTextWrap(TextBox tb, int w, int h)
        {
            Panel box = new Panel();
            box.Size = new Size(w, h);
            Color bg = P.Dark ? Color.FromArgb(40, 40, 40) : Color.FromArgb(250, 250, 250);
            Color bd = P.Dark ? Color.FromArgb(72, 72, 72) : Color.FromArgb(216, 216, 216);
            box.Paint += delegate(object s, PaintEventArgs e2)
            {
                Graphics g = e2.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle rb = new Rectangle(0, 0, box.Width - 1, box.Height - 1);
                using (GraphicsPath p = UiDraw.RoundedPath(rb, 6))
                {
                    using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, p);
                    using (Pen pen = new Pen(bd)) g.DrawPath(pen, p);
                }
            };
            tb.BorderStyle = BorderStyle.None;
            tb.Font = _fCtl;
            tb.BackColor = bg;
            tb.ForeColor = P.Text;
            tb.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; // AddRowFull 拉宽容器时跟随
            tb.Width = w - Scale(20);
            tb.Location = new Point(Scale(10), (h - tb.Height) / 2);
            tb.TextChanged += delegate { _textDirty = true; };
            tb.LostFocus += delegate { FlushText(); };
            tb.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; FlushText(); }
            };
            box.Controls.Add(tb);
            return box;
        }

        private Panel NewThemeRadios()
        {
            Panel pn = new Panel();
            pn.BackColor = P.Back;
            pn.Size = new Size(Scale(340), Scale(28));
            _rbFollow = NewRadio("跟随系统", Settings.ThemeMode == 0);
            _rbLight = NewRadio("浅色", Settings.ThemeMode == 1);
            _rbDark = NewRadio("深色", Settings.ThemeMode == 2);
            _rbFollow.Location = new Point(0, Scale(3));
            _rbLight.Location = new Point(Scale(112), Scale(3));
            _rbDark.Location = new Point(Scale(186), Scale(3));
            pn.Controls.AddRange(new Control[] { _rbFollow, _rbLight, _rbDark });
            return pn;
        }

        private Panel NewSwatches()
        {
            Panel pn = new Panel();
            pn.BackColor = P.Back;
            pn.Size = new Size(Scale(318), Scale(30));
            string[] swatches = { "#4472C4", "#C94F4F", "#2E8B57", "#D97941", "#7A5FB5", "#0F8A8A" };
            _swatchHtml = swatches;
            _swatchBtns = new Button[swatches.Length];
            for (int i = 0; i < swatches.Length; i++)
            {
                string c = swatches[i];
                Button b = new Button();
                b.Size = new Size(Scale(26), Scale(26));
                b.Location = new Point(i * Scale(34), Scale(2));
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderSize = 0;
                b.BackColor = ColorTranslator.FromHtml(c);
                b.ForeColor = Color.White;
                b.Font = _fCtl;
                b.Click += delegate { _accent = c; MarkSwatch(); Apply(); };
                _swatchBtns[i] = b;
                pn.Controls.Add(b);
            }
            MarkSwatch(); // 当前强调色标"✓"
            RoundButton custom = new RoundButton();
            custom.Text = "自定义…";
            custom.Size = new Size(Scale(76), Scale(28));
            custom.Location = new Point(6 * Scale(34) + Scale(2), Scale(1));
            custom.Primary = false;
            custom.Accent = P.Accent;
            custom.TextC = P.Sub;
            custom.NeutralBg = P.BtnBg;
            custom.NeutralBorder = P.Border;
            custom.Font = _fCtl;
            custom.Click += delegate
            {
                ColorDialog cd = new ColorDialog();
                cd.FullOpen = true;
                try { cd.Color = ColorTranslator.FromHtml(_accent); } catch { }
                if (cd.ShowDialog(this) == DialogResult.OK)
                {
                    _accent = "#" + cd.Color.R.ToString("X2") + cd.Color.G.ToString("X2") + cd.Color.B.ToString("X2");
                    MarkSwatch();
                    Apply();
                }
            };
            pn.Controls.Add(custom);
            return pn;
        }

        // ---------- 页 0 外观 ----------

        private void BuildAppearance()
        {
            AddPageTitle("外观");
            AddRow("主题模式", "日历面板与设置窗的深浅配色", NewThemeRadios(), false);
            AddRow("强调色", "选中态、按钮与强调元素的颜色", NewSwatches(), false);
            _cbWeekNum = NewCheck(Settings.ShowWeekNumbers);
            AddRow("显示周数列", "月历左侧显示 ISO 周数", _cbWeekNum, false);
        }

        // ---------- 页 1 时钟 ----------

        private void BuildClock()
        {
            AddPageTitle("时钟");
            _cbSeconds = NewCheck(Settings.ShowSeconds);
            AddRow("显示秒", "时间末尾追加秒数", _cbSeconds, false);
            _cbWeekday = NewCheck(Settings.ShowWeekday);
            AddRow("显示星期", "时间旁显示星期几", _cbWeekday, false);
            _cbDateLine = NewCheck(Settings.ShowDateLine);
            AddRow("显示日期行", "时钟第二行显示日期", _cbDateLine, false);

            _tbFormat = new TextBox();
            _tbFormat.Text = Settings.CustomTimeFormat;
            Panel fmtBox = NewTextWrap(_tbFormat, Scale(220), Scale(30));
            AddRowFull("自定义时间格式", "留空用预设；示例 HH:mm、HH:mm:ss、yyyy-MM-dd", fmtBox);

            // Z3：主时区行 = 「跟随系统」勾选框 + 城市下拉，打包进一个 Panel 右对齐。
            // 勾选后时钟走 Windows 时区（MainClock.Zone），下拉置灰但保留已选固定时区，
            // 取消勾选即恢复；说明文字随勾选态切换（跟随系统时显示当前系统时区）。
            // 下拉宽 170（最长项「协调世界时（UTC±0）」约 150）：给左侧说明行留出
            // 约 237px，放得下「系统时区：」前缀 + 常见时区名（实测 193~218px）
            Panel mainTzPanel = new Panel();
            mainTzPanel.BackColor = P.Back;
            int mainTzComboW = Scale(170);
            _cbMainTzFollow = NewCheck(Settings.MainTzFollowSystem);
            _cbMainTzFollow.Text = "跟随系统";
            _cboMainTz = NewCombo(mainTzComboW, IndexOfId(MainTzOptions, Settings.MainTzId), MainTzOptions);
            int cbMainW = _cbMainTzFollow.GetPreferredSize(Size.Empty).Width; // AutoSize 复选框实测宽
            mainTzPanel.Size = new Size(cbMainW + Scale(12) + mainTzComboW, Scale(24));
            _cbMainTzFollow.Location = new Point(0, (Scale(24) - _cbMainTzFollow.Height) / 2);
            _cboMainTz.Location = new Point(cbMainW + Scale(12), 0);
            mainTzPanel.Controls.Add(_cbMainTzFollow);
            mainTzPanel.Controls.Add(_cboMainTz);
            _lblMainTz = AddRow("主时区", "时钟、日历与提醒使用的时区", mainTzPanel, false);

            _cbTz2 = NewCheck(Settings.ShowSecondClock);
            AddRow("第二时区", "在时钟下方追加另一时区", _cbTz2, false);
            _cboTz = NewCombo(Scale(200), IndexOfId(TzOptions, Settings.SecondTzId), TzOptions);
            AddRow("第二时区城市", "第二时区显示的城市", _cboTz, false);
            _tbTzLabel = new TextBox();
            _tbTzLabel.Text = Settings.SecondTzLabel;
            Panel lblBox = NewTextWrap(_tbTzLabel, Scale(160), Scale(30));
            AddRow("第二时区标签", "留空用城市名", lblBox, false);

            _cbLocal = NewCheck(Settings.ShowLocalClock);
            AddRow("显示本地时间", "本机时区≠主时区时显示；一致时自动隐藏", _cbLocal, false);

            // 原右键菜单的低频入口收编到设置窗（菜单只留高频项）
            RoundButton ts = NewButton("打开…", Scale(96), false);
            AddRow("系统时间设置", "打开 Windows 的日期与时间设置", ts, false);
            ts.Click += delegate
            {
                try { Process.Start("ms-settings:dateandtime"); }
                catch { try { Process.Start("control", "timedate.cpl"); } catch { } }
            };

            RoundButton fit = NewButton("重新校准", Scale(96), false);
            AddRow("重新校准位置", "时钟与任务栏系统时钟错位后重新对位", fit, false);
            fit.Click += delegate
            {
                if (_clock != null && !_clock.IsDisposed) _clock.Recalibrate();
            };

            UpdateMainTzState(); // Z3：按勾选态置灰下拉并刷新说明文字
            UpdateTz2State();
            _cbTz2.CheckedChanged += delegate { UpdateTz2State(); };
            _cbMainTzFollow.CheckedChanged += delegate { UpdateMainTzState(); }; // Z3
        }

        // 第二时区关闭时置灰城市/标签
        private void UpdateTz2State()
        {
            bool on = _cbTz2 != null && _cbTz2.Checked;
            if (_cboTz != null) _cboTz.Enabled = on;
            if (_tbTzLabel != null && _tbTzLabel.Parent != null) _tbTzLabel.Parent.Enabled = on;
        }

        // Z3：主时区「跟随系统」勾选时置灰城市下拉（保留已选固定时区，取消勾选即恢复），
        // 说明文字切换为当前系统时区（如「系统时区：太平洋标准时间（UTC-8）」）。
        // 说明行与右侧勾选框+下拉同行、不能伸进面板底下：前缀只用「系统时区：」4 字
        // （更长的"与 Windows 时区一致"之类放不下）；个别超长时区名的尾巴会被面板
        // 左缘盖住，属可接受的降级
        private void UpdateMainTzState()
        {
            bool follow = _cbMainTzFollow != null && _cbMainTzFollow.Checked;
            if (_cboMainTz != null) _cboMainTz.Enabled = !follow;
            if (_lblMainTz != null)
            {
                if (!follow) _lblMainTz.Text = "时钟、日历与提醒使用的时区";
                else
                {
                    string sysTz = MainClock.SystemZoneLabel();
                    _lblMainTz.Text = sysTz.Length > 0 ? "系统时区：" + sysTz : "跟随 Windows 的时区设置";
                }
            }
        }

        // ---------- 页 2 提醒与交互 ----------

        private void BuildInteract()
        {
            AddPageTitle("提醒与交互");
            _cboClickL = NewCombo(Scale(150), ClampAction(Settings.ClickActionLeft, 0), ClickActions);
            AddRow("左键单击时钟", "点击任务栏时钟执行的动作", _cboClickL, false);
            _cboClickM = NewCombo(Scale(150), ClampAction(Settings.ClickActionMiddle, 1), ClickActions);
            AddRow("中键单击时钟", "中键点击任务栏时钟执行的动作", _cboClickM, false);
            _cboAdv = NewCombo(Scale(130), AdvIndex(), AdvLabels());
            AddRow("日程提醒提前", "日程开始前弹出气泡提醒的提前量", _cboAdv, false);
            _cbHotkey = NewCheck(Settings.HotkeyEnabled);
            AddRow("全局热键 Ctrl+Alt+C", "打开/关闭日历面板（与其他程序热键冲突时静默放弃）", _cbHotkey, false);
        }

        private static int ClampAction(int v, int defIdx)
        {
            return v >= 0 && v < ClickActions.Length ? v : defIdx;
        }

        private static string[] AdvLabels()
        {
            string[] a = new string[_advOptions.Length];
            for (int i = 0; i < _advOptions.Length; i++) a[i] = _advOptions[i] == 0 ? "不提前" : _advOptions[i] + " 分钟";
            return a;
        }

        private int AdvIndex()
        {
            int i = Array.IndexOf(_advOptions, Settings.RemindAdvanceMinutes);
            return i >= 0 ? i : 0;
        }

        // ---------- 页 3 假日与日程 ----------

        private void BuildHoliday()
        {
            AddPageTitle("假日与日程");
            _cbAutoFetch = NewCheck(Settings.AutoFetchHolidays);
            AddRow("自动更新假日数据", "holiday-cn 数据源，每日一次", _cbAutoFetch, false);

            RoundButton fetch = NewButton("立即更新", Scale(96), false);
            _lblFetch = AddRow("假日数据", FetchStateText(), fetch, false);
            fetch.Click += delegate
            {
                fetch.Enabled = false;
                if (_lblFetch != null) _lblFetch.Text = "正在更新…";
                HolidayFeed.FetchAsync(delegate(bool fetchOk)
                {
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            fetch.Enabled = true;
                            if (_lblFetch != null && !_lblFetch.IsDisposed)
                                _lblFetch.Text = fetchOk ? "更新完成：" + Settings.HolidaysFetchedAt : "更新失败（离线时使用缓存/内置规则）";
                        });
                    }
                    catch { }
                });
            };

            RoundButton hol = NewButton("配置…", Scale(96), false);
            AddRow("节假日配置", "月历上点选标 休/班，再点一次取消；无需记格式", hol, false);
            hol.Click += delegate
            {
                try { new HolidayOverrideForm().ShowDialog(this); }
                catch (Exception ex) { MessageBox.Show("打开节假日配置失败：" + ex.Message, Brand.DisplayName); }
            };

            RoundButton ag = NewButton("管理…", Scale(96), false);
            AddRow("日程管理", "结构化管理日程与倒数日；纯文本编辑为弹窗内可选入口", ag, false);
            ag.Click += delegate
            {
                try { new AgendaManagerForm().ShowDialog(this); }
                catch (Exception ex) { MessageBox.Show("打开日程管理失败：" + ex.Message, Brand.DisplayName); }
            };

            RoundButton fs = NewButton("飞书同步…", Scale(116), false);
            _lblFeishu = AddRow("飞书同步", FeishuSyncStatusText(), fs, false); // U5：行摘要与弹窗同一状态来源
            fs.Click += delegate
            {
                try
                {
                    new FeishuSyncForm().ShowDialog(this);
                    // U5：弹窗关闭后刷新本行摘要（设置窗仍存活时）——连接/故障/暂停状态直接可见
                    if (_lblFeishu != null && !_lblFeishu.IsDisposed) _lblFeishu.Text = FeishuSyncStatusText();
                }
                catch (Exception ex) { MessageBox.Show("打开飞书同步失败：" + ex.Message, Brand.DisplayName); }
            };
        }

        // U5：设置页「飞书同步」行的状态摘要（与弹窗头部同一 DeriveState/StatusSummary）
        private string FeishuSyncStatusText()
        {
            return FeishuSync.StatusSummary(
                FeishuSync.DeriveState(Settings.FeishuAppId.Length > 0 && Settings.FeishuSecretEnc.Length > 0,
                    Settings.FeishuCalId.Length > 0,
                    Settings.FeishuEnabled, Settings.FeishuLastError),
                Settings.FeishuLastSync, Settings.FeishuPollMinutes, Settings.FeishuLastError, DateTime.Now);
        }

        // ---------- 页 4 数据与备份 ----------

        private void BuildData()
        {
            AddPageTitle("数据与备份");
            _cbAutoStart = NewCheck(ClockForm.IsAutoStart());
            AddRow("开机自启", "登录 Windows 时自动启动", _cbAutoStart, false);

            RoundButton exp = NewButton("导出配置…", Scale(116), false);
            AddRow("导出配置", "设置+节假日+日程打包为单文件备份", exp, false);
            exp.Click += delegate
            {
                try
                {
                    SaveFileDialog dlg = new SaveFileDialog();
                    dlg.Filter = "配置备份 (*.txt)|*.txt";
                    dlg.FileName = Brand.DisplayName + "-备份-" + DateTime.Now.ToString("yyyyMMdd") + ".txt";
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        ConfigBundle.Export(dlg.FileName);
                        MessageBox.Show("已导出到：\n" + dlg.FileName, Brand.DisplayName);
                    }
                }
                catch (Exception ex) { MessageBox.Show("导出失败：" + ex.Message, Brand.DisplayName); }
            };

            RoundButton imp = NewButton("导入配置…", Scale(116), false);
            AddRow("导入配置", "从备份文件还原，导入后立即生效", imp, false);
            imp.Click += delegate
            {
                try
                {
                    OpenFileDialog dlg = new OpenFileDialog();
                    dlg.Filter = "配置备份 (*.txt)|*.txt";
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        if (ConfigBundle.Import(dlg.FileName))
                        {
                            if (_clock != null && !_clock.IsDisposed) _clock.RefreshSettings();
                            MessageBox.Show("导入成功，设置已应用。", Brand.DisplayName);
                            Retheme(); // 重建当前页 + 重载主题（导入可能改了主题/强调色）
                        }
                        else MessageBox.Show("文件格式不符（缺少配置备份文件头或 settings 段）。", Brand.DisplayName);
                    }
                }
                catch (Exception ex) { MessageBox.Show("导入失败：" + ex.Message, Brand.DisplayName); }
            };

            RoundButton reset = NewButton("恢复默认设置", Scale(120), false);
            AddRow("恢复默认设置", "仅重置设置项；日程、节假日与飞书同步配置不受影响", reset, true);
            reset.Click += delegate
            {
                if (MessageBox.Show("恢复默认设置？\n日程、节假日与飞书同步配置不受影响。", Brand.DisplayName,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                Settings.ResetToDefaults();
                if (_clock != null && !_clock.IsDisposed) _clock.RefreshSettings();
                Retheme();
            };

            // MCP 接入（本地 AI 读/写日程，面向开发者）：bridge 是独立 stdio 小程序，由 AI 宿主
            // 拉起，直读/原子写 agenda.txt；本程序 15 秒内自动感知外部改动（见 README「MCP 接入」）。
            // 此处只提供一键复制接入配置——无需本程序放行任何权限
            RoundButton mcp = NewButton("复制接入配置", Scale(116), false);
            AddRow("MCP 接入（本地 AI）", "复制 mcpServers 配置 JSON，粘贴到 AI 宿主即可读写日程", mcp, false);
            mcp.Click += delegate
            {
                try
                {
                    string bridge = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ChinaClockMcpBridge.exe");
                    bool has = File.Exists(bridge);
                    string cmd = (has ? bridge : "D:/path/to/ChinaClockMcpBridge.exe").Replace("\\", "/");
                    // 便携数据目录（审查 R08）：GUI 经 CHINA_CLOCK_DATA_DIR 运行时，接入配置
                    // 必须把同一目录传给 bridge——宿主不继承 GUI 的环境变量，缺了会各自
                    // 回落 %APPDATA% 各读一套日程
                    string defaultDir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChinaClock");
                    bool portable = !string.Equals(AgendaStore.DataDir, defaultDir, StringComparison.OrdinalIgnoreCase);
                    string envJson = portable
                        ? ",\"env\":{\"CHINA_CLOCK_DATA_DIR\":\"" + AgendaStore.DataDir.Replace("\\", "\\\\") + "\"}"
                        : "";
                    Clipboard.SetText("{\"mcpServers\":{\"china-clock\":{\"command\":\"" + cmd + "\",\"args\":[]" + envJson + "}}}");
                    MessageBox.Show(has
                        ? "已复制接入配置 JSON。\n\n粘贴到 AI 宿主的 MCP 配置（mcpServers）并重启宿主，\n即可对 AI 说「看看我这周有什么日程」。\n\nbridge 路径：" + bridge
                        + (portable ? "\n已包含便携数据目录（与界面共用同一份日程）：" + AgendaStore.DataDir : "")
                        : "已复制接入配置 JSON（其中 bridge 路径是占位符）。\n\n未在本程序目录找到 ChinaClockMcpBridge.exe——\n请按 README 编译后与本程序放同一目录，再重新复制。",
                        Brand.DisplayName);
                }
                catch (Exception ex) { MessageBox.Show("复制失败：" + ex.Message, Brand.DisplayName); }
            };
        }

        // ---------- 即时保存 ----------

        // 当前页控件值 → Settings → 写盘 → 刷新时钟；页 0 主题/强调色变更时自身即时换肤
        private void Apply()
        {
            if (_building) return;
            int oldTheme = Settings.ThemeMode;
            string oldAccent = Settings.Accent;
            switch (_page)
            {
                case 0:
                    Settings.ShowWeekNumbers = _cbWeekNum.Checked;
                    Settings.ThemeMode = _rbDark.Checked ? 2 : (_rbLight.Checked ? 1 : 0);
                    Settings.Accent = _accent;
                    break;
                case 1:
                    Settings.ShowSeconds = _cbSeconds.Checked;
                    Settings.ShowWeekday = _cbWeekday.Checked;
                    Settings.ShowDateLine = _cbDateLine.Checked;
                    Settings.ShowLocalClock = _cbLocal.Checked;
                    Settings.CustomTimeFormat = _tbFormat.Text.Trim();
                    SettingsForm.TzItem mainTz = _cboMainTz.SelectedItem as SettingsForm.TzItem;
                    if (mainTz != null) Settings.MainTzId = mainTz.Id;
                    Settings.MainTzFollowSystem = _cbMainTzFollow.Checked; // Z3：跟随系统；MainTzId 照常记录固定选择，取消勾选即恢复
                    Settings.ShowSecondClock = _cbTz2.Checked;
                    SettingsForm.TzItem tz = _cboTz.SelectedItem as SettingsForm.TzItem;
                    if (tz != null)
                    {
                        Settings.SecondTzId = tz.Id;
                        if (_tbTzLabel.Text.Trim().Length > 0) Settings.SecondTzLabel = _tbTzLabel.Text.Trim();
                        else Settings.SecondTzLabel = tz.Label;
                    }
                    break;
                case 2:
                    if (_cboClickL.SelectedIndex >= 0) Settings.ClickActionLeft = _cboClickL.SelectedIndex;
                    if (_cboClickM.SelectedIndex >= 0) Settings.ClickActionMiddle = _cboClickM.SelectedIndex;
                    if (_cboAdv.SelectedIndex >= 0) Settings.RemindAdvanceMinutes = _advOptions[_cboAdv.SelectedIndex];
                    Settings.HotkeyEnabled = _cbHotkey.Checked;
                    break;
                case 3:
                    Settings.AutoFetchHolidays = _cbAutoFetch.Checked;
                    break;
                case 4:
                    ClockForm.SetAutoStart(_cbAutoStart.Checked);
                    break;
            }
            Settings.Save();
            if (_clock != null && !_clock.IsDisposed) _clock.RefreshSettings();
            if (_page == 0 && (Settings.ThemeMode != oldTheme ||
                !string.Equals(Settings.Accent, oldAccent, StringComparison.OrdinalIgnoreCase)))
                Retheme();
        }

        // 文本框编辑提交（失焦/回车/关窗兜底）；无未提交编辑时为空操作
        private void FlushText()
        {
            if (_building || !_textDirty) return;
            _textDirty = false;
            Apply();
        }

        // 主题/强调色变更（或导入/恢复默认）后：重载配色并重建当前页
        private void Retheme()
        {
            P = PanelPalette.Load();
            BackColor = P.Back;
            _nav.BackColor = P.Back;
            _content.BackColor = P.Back;
            MakeFonts(); // 旧字体在窗体关闭时统一释放
            Invalidate();
            _nav.Invalidate();
            BuildPage();
        }

        // 色板选中态：与当前 _accent 一致的色块标 ✓
        private void MarkSwatch()
        {
            if (_swatchBtns == null || _swatchHtml == null) return;
            for (int i = 0; i < _swatchBtns.Length; i++)
                _swatchBtns[i].Text = string.Equals(_swatchHtml[i], _accent, StringComparison.OrdinalIgnoreCase) ? "✓" : "";
        }

        private static string FetchStateText()
        {
            return Settings.HolidaysFetchedAt.Length > 0 ? "上次更新：" + Settings.HolidaysFetchedAt : "尚未更新（离线时使用缓存/内置规则）";
        }

        // ---------- 无边框窗：头部绘制 / 拖动 / 关闭 ----------

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = UiDraw.RoundedPath(new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1), Scale(10)))
            using (Pen pen = new Pen(P.Border))
                g.DrawPath(pen, p);
            TextRenderer.DrawText(g, Brand.DisplayName + " · 设置", _fHeader,
                new Rectangle(Scale(20), 0, _navW - Scale(40), _headH), P.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (_closeHot)
                using (SolidBrush b = new SolidBrush(P.Hover))
                    g.FillPath(b, UiDraw.RoundedPath(_closeRect, Scale(6)));
            TextRenderer.DrawText(g, "×", _fClose, _closeRect, _closeHot ? P.Text : P.Sub,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool hot = _closeRect.Contains(e.Location);
            if (hot != _closeHot) { _closeHot = hot; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_closeHot) { _closeHot = false; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (_closeRect.Contains(e.Location)) { Close(); return; }
            if (e.Y < _headH)
            {
                // 标题栏拖动（无边框窗）
                ReleaseCapture();
                SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    // ============================ 应用图标 ============================
    // 刻豆 / Tickumo 品牌图标：橙色折角豆子，固定品牌色，与可调界面强调色独立。
    // make-ico.ps1 直接复用本类生成 EXE 图标，避免托盘与 EXE 的绘制实现分叉。
    internal static class AppIcon
    {
        // 托盘 100%~200% DPI 常用档（16/20/24/32）+ 窗体/Alt-Tab 大档（48/64）。
        // 每档按目标尺寸独立绘制而非大图缩放，小尺寸下笔画粗细单独适配（不糊不粘）。
        private static readonly int[] FrameSizes = { 16, 20, 24, 32, 48, 64 };

        // 共享单例：托盘 NotifyIcon 与各窗体 Form.Icon 复用。Form/NotifyIcon 均不
        // 拥有 Icon 的所有权（不会重复释放），常驻进程随进程回收，无需显式 Dispose
        public static readonly Icon Shared = Build();

        // 组装多尺寸 ICO 字节流（PNG 帧格式，Vista+ 全支持；内联供自测校验帧结构）
        public static byte[] BuildIcoBytes()
        {
            return BuildIcoBytes(FrameSizes);
        }

        // The export script supplies 128/256px frames as well; runtime uses six
        // small frames to keep the tray/window icon lightweight.
        public static byte[] BuildIcoBytes(int[] sizes)
        {
            List<byte[]> frames = new List<byte[]>();
            foreach (int s in sizes)
            {
                using (Bitmap b = new Bitmap(s, s))
                {
                    using (Graphics g = Graphics.FromImage(b)) DrawMark(g, s);
                    using (MemoryStream ps = new MemoryStream())
                    {
                        b.Save(ps, System.Drawing.Imaging.ImageFormat.Png);
                        frames.Add(ps.ToArray());
                    }
                }
            }
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write((ushort)0);                          // 保留位
                w.Write((ushort)1);                          // 类型：1=图标
                w.Write((ushort)frames.Count);               // 帧数
                int offset = 6 + 16 * frames.Count;          // 目录 + 各帧数据
                for (int i = 0; i < frames.Count; i++)
                {
                    int s = sizes[i];
                    w.Write((byte)(s >= 256 ? 0 : s));       // 宽（0=256）
                    w.Write((byte)(s >= 256 ? 0 : s));       // 高
                    w.Write((byte)0);                        // 调色板色数（PNG 帧填 0）
                    w.Write((byte)0);                        // 保留
                    w.Write((ushort)1);                      // 色平面数
                    w.Write((ushort)32);                     // 位深
                    w.Write((uint)frames[i].Length);         // 帧数据长度
                    w.Write((uint)offset);                   // 帧数据偏移
                    offset += frames[i].Length;
                }
                foreach (byte[] f in frames) w.Write(f);
                w.Flush();
                return ms.ToArray();
            }
        }

        private static Icon Build()
        {
            using (MemoryStream ms = new MemoryStream(BuildIcoBytes()))
                return new Icon(ms);
        }

        // Tickumo: orange folded-page bean on lavender. The 16/20px version
        // removes the arm/feet and enlarges the face so the tray stays legible.
        // Coordinates use a 128-unit canvas; docs/brand/*.svg share this geometry.
        public static void DrawMark(Graphics g, int size)
        {
            GraphicsState state = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.ScaleTransform(size / 128f, size / 128f);
                bool small = size <= 20;
                Color ink = Color.FromArgb(41, 29, 54);
                using (SolidBrush dark = new SolidBrush(ink))
                using (SolidBrush orange = new SolidBrush(Color.FromArgb(255, 107, 40)))
                using (SolidBrush lavender = new SolidBrush(Color.FromArgb(225, 214, 255)))
                using (SolidBrush yellow = new SolidBrush(Color.FromArgb(255, 233, 137)))
                using (Pen edge = new Pen(ink, small ? 5f : 3.6f))
                {
                    edge.LineJoin = LineJoin.Round;
                    edge.StartCap = LineCap.Round;
                    edge.EndCap = LineCap.Round;
                    using (GraphicsPath tile = RoundedPath(7f, 7f, 114f, 25f))
                        g.FillPath(lavender, tile);
                    if (!small)
                        using (GraphicsPath feet = FeetPath()) g.FillPath(dark, feet);
                    using (GraphicsPath body = small ? SmallBodyPath() : BodyPath())
                    {
                        g.FillPath(orange, body);
                        g.DrawPath(edge, body);
                    }
                    using (GraphicsPath fold = small ? SmallFoldPath() : FoldPath())
                    {
                        g.FillPath(yellow, fold);
                        g.DrawPath(edge, fold);
                    }
                    if (small) g.FillEllipse(dark, 43f, 58f, 10f, 15f);
                    else g.FillEllipse(dark, 46.5f, 57f, 9f, 14f);
                    using (GraphicsPath wink = small ? SmallWinkPath() : WinkPath())
                        g.FillPath(dark, wink);
                }
            }
            finally { g.Restore(state); }
        }

        private static GraphicsPath FeetPath()
        {
            GraphicsPath p = new GraphicsPath();
            p.StartFigure();
            p.AddBezier(33f, 97f, 32f, 102f, 27f, 107f, 30f, 110f);
            p.AddBezier(30f, 110f, 33f, 114f, 42f, 113f, 45f, 109f);
            p.AddLine(45f, 109f, 49f, 99f);
            p.CloseFigure();
            p.StartFigure();
            p.AddLine(66f, 97f, 67f, 105f);
            p.AddBezier(67f, 105f, 63f, 110f, 66f, 113f, 74f, 112f);
            p.AddBezier(74f, 112f, 83f, 112f, 85f, 108f, 79f, 105f);
            p.AddLine(79f, 105f, 77f, 94f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath BodyPath()
        {
            GraphicsPath p = new GraphicsPath();
            p.StartFigure();
            p.AddBezier(72f, 20f, 58f, 16f, 42f, 31f, 31f, 48f);
            p.AddBezier(31f, 48f, 21f, 62f, 15f, 78f, 20f, 91f);
            p.AddBezier(20f, 91f, 25f, 104f, 48f, 106f, 65f, 101f);
            p.AddBezier(65f, 101f, 80f, 97f, 91f, 88f, 96f, 77f);
            p.AddBezier(96f, 77f, 104f, 76f, 112f, 66f, 108f, 60f);
            p.AddBezier(108f, 60f, 104f, 53f, 99f, 57f, 96f, 64f);
            p.AddBezier(96f, 64f, 99f, 49f, 85f, 29f, 72f, 20f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath FoldPath()
        {
            GraphicsPath p = new GraphicsPath();
            p.StartFigure();
            p.AddBezier(72f, 20f, 72f, 30f, 69f, 38f, 75f, 42f);
            p.AddBezier(75f, 42f, 79f, 46f, 90f, 45f, 96f, 52f);
            p.AddBezier(96f, 52f, 92f, 39f, 82f, 26f, 72f, 20f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath WinkPath()
        {
            GraphicsPath p = new GraphicsPath();
            p.StartFigure();
            p.AddLine(66f, 61f, 79f, 57f);
            p.AddBezier(79f, 57f, 80f, 57f, 80f, 59f, 79f, 62f);
            p.AddBezier(79f, 62f, 78f, 68f, 69f, 69f, 69f, 63f);
            p.AddLine(69f, 63f, 66f, 64f);
            p.AddBezier(66f, 64f, 63f, 65f, 63f, 62f, 66f, 61f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath SmallBodyPath()
        {
            GraphicsPath p = new GraphicsPath();
            p.StartFigure();
            p.AddBezier(75f, 18f, 61f, 12f, 41f, 29f, 29f, 47f);
            p.AddBezier(29f, 47f, 18f, 63f, 14f, 82f, 23f, 97f);
            p.AddBezier(23f, 97f, 32f, 111f, 57f, 110f, 77f, 98f);
            p.AddBezier(77f, 98f, 98f, 85f, 107f, 62f, 98f, 47f);
            p.AddBezier(98f, 47f, 92f, 35f, 82f, 23f, 75f, 18f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath SmallFoldPath()
        {
            GraphicsPath p = new GraphicsPath();
            p.StartFigure();
            p.AddBezier(75f, 18f, 75f, 30f, 72f, 40f, 80f, 44f);
            p.AddBezier(80f, 44f, 86f, 48f, 95f, 47f, 101f, 57f);
            p.AddBezier(101f, 57f, 99f, 41f, 85f, 23f, 75f, 18f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath SmallWinkPath()
        {
            GraphicsPath p = new GraphicsPath();
            p.StartFigure();
            p.AddLine(65f, 62f, 83f, 57f);
            p.AddLine(83f, 57f, 81f, 66f);
            p.AddBezier(81f, 66f, 79f, 72f, 68f, 71f, 69f, 64f);
            p.AddLine(69f, 64f, 65f, 66f);
            p.CloseFigure();
            return p;
        }

        // 浮点圆角路径。不用 UiDraw.RoundedPath（int 量化，面向 UI 缩放）：
        // 图标在 16/20px 下圆角不足 2px，int 取整会明显变形
        private static GraphicsPath RoundedPath(float x, float y, float w, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = rad * 2f;
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + w - d, d, d, 0, 90);
            p.AddArc(x, y + w - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // ============================ 任务栏时钟 ============================
    internal sealed class ClockForm : Form
    {
        private const int HWND_TOPMOST = -1;
        private const int SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10, SWP_ASYNCWINDOWPOS = 0x4000, SWP_FRAMECHANGED = 0x20;
        private const int EVENT_SYSTEM_FOREGROUND = 0x0003; // 前台窗口切换
        private const int EVENT_OBJECT_REORDER = 0x8004;    // 窗口 Z 序变化
        private const int WINEVENT_OUTOFCONTEXT = 0x0;

        [DllImport("user32.dll")] private static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, int after, int x, int y, int cx, int cy, int flags);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr h);  // C6：Win32 真实禁用位（Control.Enabled 是内部缓存位，感知不到外部 EnableWindow(false)）
        [DllImport("user32.dll")] private static extern bool EnableWindow(IntPtr h, bool enable); // C6：配合上面做被误禁后的自愈
        [DllImport("user32.dll")] private static extern uint RegisterWindowMessage(string name);
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr h, int id);

        private delegate void WinEventDelegate(IntPtr hHook, int evt, IntPtr hwnd, int idObject, int idChild, int dwEventThread, int dwmsEventTime);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(int eventMin, int eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, int idProcess, int idThread, int dwFlags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        private static readonly string[] Weekdays = { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" };
        // 时钟元素的名字形态随系统版本/语言差异很大，不能锚定开头（internal 供自测回归）：
        //   Win11 zh-CN（时间格式仍为 en-US 区域）：“时钟 5:33 PM\n11/19/2026”（带本地化“时钟”前缀，
        //     实测 26200 显示语言切中文后出现——此前只认“系统时钟”，导致 UIA 匹配失败、
        //     永久退回几何兜底，覆盖窗压住音量/网络图标，正是“切中文后图标重叠”的根源）
        //   Win11 zh-TW：“時鐘 …”同形态（未实测，按对称规则一并放行）
        //   Win11 en-US：“Clock 4:18 AM / 11/6/2026”（带本地化“Clock”前缀，实测 26200 en-US）
        //   Win10 22H2 zh-CN：“系统时钟, 17:22, ?2026/?11/?6”（带“系统时钟”前缀）
        //   Win10 en-US：“System clock, 17:22, 11/6/2026”
        //   早期 Win10 / 时间开头形态：“17:22” “19:06:13 星期一”
        // 故允许可选“Clock/System clock/时钟/系統时钟(繁)/系统时钟”标签和分隔符后接时间；
        // 纯日期/通知文本不匹配
        internal static readonly Regex TimeNameRx = new Regex(
            @"^\s*(?:(?:system\s+)?clock|系统时钟|系統時鐘|时钟|時鐘)?\s*[,,;；]?\s*\d{1,2}:\d{2}",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // 日期行沿用系统短日期格式（与原时钟显示格式一致）
        private readonly string _datePattern = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern;

        private readonly System.Windows.Forms.Timer _uiTimer = new System.Windows.Forms.Timer();  // 秒级刷新文字
        private readonly System.Windows.Forms.Timer _fitTimer = new System.Windows.Forms.Timer(); // 定期重新定位/保持置顶
        private readonly System.Windows.Forms.Timer _bgTimer = new System.Windows.Forms.Timer();  // 低频任务栏底色采样
        // 保层不用 WinForms 定时器：WM_TIMER 是低优先级消息，点击任务栏的激活事件风暴中
        // 会被饿死。改用后台线程心跳（ElevenClock 同款策略）：每 100ms 把窗口显示出来
        // （无论被什么原因隐藏）并声明置顶。
        private volatile bool _keepTopRunning;

        private Rectangle _nativeRect;   // 系统时钟区域（物理像素）
        private Rectangle _trayRect;     // 任务栏区域
        private Rectangle _notifyRect;   // 托盘通知区（TrayNotifyWnd）区域：Win11 水平停靠时用作覆盖窗右缘锚点（取不到=空，走旧逻辑）
        private DockEdge _dock = DockEdge.Bottom; // 任务栏停靠边（F1，随 EnsureTrayRect 刷新）
        private Color _bg = SystemColors.Control;
        private bool _lightTaskbar = true;
        private string _timeText = "", _dateText = "", _tzText = "", _lastStamp = "";
        private string _timeCore = "", _weekText = ""; // C1：纯时间 / 星期（"  星期X"）。Inline 形态仍拼成 _timeText；Stacked/NoWeek 分行绘制
        private bool _hideDate, _hideTz; // 侧边窄栏放不下的行（F1 宽度自适应；本机时间不上任务栏，见 F2）
        private float _fontScale = 1f, _fontScaleCache = -1f;       // 窄栏时间行缩字号
        private ClockLineMode _lineMode = ClockLineMode.Inline;     // C3：FitToNativeClock 选定的排版形态（初始 Inline=旧行为）
        private string _lastFitSig = "";   // 上次 fit 的输入签名（差值检测用：输入没变就不重算、不动 Bounds）
        private Font _f1, _f2, _f3;
        private ToolTip _tip;            // A2：悬停显示 农历/节日/倒计时
        private string _lastTipText = "";
        private TimeZoneInfo _tz2;       // A3：第二时区
        private string _tz2Id = "";
        private int _fontH = -1;
        private DateTime _lastToggle = DateTime.MinValue;
        private DateTime _panelClosedAt = DateTime.MinValue;
        private CalendarPanel _panel;
        private SettingsForm _settings;                 // C2：设置窗（非模态，单例）
        private DateTime _lastFetchDay = DateTime.MinValue; // B1：每日一次自动更新
        private NotifyIcon _icon;                       // N1：托盘图标（提醒气泡 + 备用菜单入口）
        // 稍后提醒队列（审查 T09）：每条入队独立管理到期时间，后到的通知不会覆盖
        // 先前的待提醒；单一 timer 只负责扫队，不再按气泡标题字符串判定类型
        private sealed class SnoozeEntry { public string Text; public DateTime DueAt; }
        private readonly List<SnoozeEntry> _snoozeQueue = new List<SnoozeEntry>();
        private string _lastSnoozeText = "";            // 最近一条可稍后的提醒内容（点击气泡时入队）
        private bool _lastSnoozable;                    // 最近气泡是否为日程提醒（区别于同步状态等）
        private System.Windows.Forms.Timer _snoozeTimer; // 稍后提醒扫描 timer（10s 一拍，到期逐条重弹）
        private const int HotkeyId = 0xB00C;            // 全局热键 Ctrl+Alt+C
        private const int WM_HOTKEY = 0x0312;
        private const int WM_TIMECHANGE = 0x001E;       // Z2：系统时间/时区被改的广播
        private const int WM_SETTINGCHANGE = 0x001A;    // Z2：系统设置变更广播（含时区）
        private DateTime _reminderDay = DateTime.MinValue;
        private List<string> _fired = new List<string>(); // 已提醒过的 "日期|内容"
        private WinEventDelegate _hookProc;  // 保持引用防 GC 回收，否则钩子会失效
        private IntPtr _hookFore = IntPtr.Zero, _hookReorder = IntPtr.Zero;
        private IntPtr _trayHwnd = IntPtr.Zero;
        private readonly uint _msgTaskbarCreated; // explorer 重启广播：托盘图标需重建
        private readonly bool _openPanel;
        private readonly int _openSettingsPage; // Z5：启动直开设置窗的页号（-1=不开；--settings:N 调试入口）
        private readonly bool _openAgendaDemo;
        private readonly bool _openListDemo;
        private readonly bool _openPickerDemo;
        private readonly bool _openDayDetail;
        private readonly bool _openFeishuDemo;
        private readonly bool _openFeishuDemoMore; // V2：--feishu-demo:more

        public ClockForm(bool openPanel, int openSettingsPage, bool openAgendaDemo, bool openListDemo, bool openPickerDemo, bool openDayDetail, bool openFeishuDemo, bool openFeishuDemoMore)
        {
            _openPanel = openPanel;
            _openSettingsPage = openSettingsPage;
            _openAgendaDemo = openAgendaDemo;
            _openListDemo = openListDemo;
            _openPickerDemo = openPickerDemo;
            _openDayDetail = openDayDetail;
            _openFeishuDemo = openFeishuDemo;
            _openFeishuDemoMore = openFeishuDemoMore;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            Icon = AppIcon.Shared;          // Alt-Tab 处显示品牌图标

            Settings.Load(); // 全局设置（settings.ini）
            // 飞书同步（B10）UI 钩子：气泡走 ShowReminder（自动记录通知日志），
            // 日程变更后重载缓存并刷新面板（面板开着时重开一次即生效）
            FeishuSync.Notify = delegate(string title, string text) { ShowReminder(title, text); };
            FeishuSync.ApplyUi = delegate
            {
                AgendaStore.Reload();
                RefreshSettings();
            };
            BuildMenu();
            _tip = new ToolTip { InitialDelay = 400, ReshowDelay = 1000, ShowAlways = true };
            UpdateTime();
            _msgTaskbarCreated = RegisterWindowMessage("TaskbarCreated");

            // N1：托盘图标（提醒气泡、点击气泡打开面板、右键复用主菜单）
            WireTrayIcon();

            _uiTimer.Interval = 200;
            _uiTimer.Tick += delegate { UpdateTime(); };
            _fitTimer.Interval = 4000;
            _fitTimer.Tick += delegate
            {
                PollSystemZoneFromUi(); // Z2：跟随系统时轮询 Windows 时区是否被改
                FitToNativeClock(Rectangle.Empty);
                if (!TaskbarLayout.PretendDock.HasValue) ReprobeAsync(false); // 失败自动重试/定期刷新
            };
            _bgTimer.Interval = 15000;
            _bgTimer.Tick += delegate { SampleBackgroundAsync(); MaybeDailyFetch(); AgendaStore.CheckExternalChange(); CheckReminders(); FeishuSync.MaybePoll(this); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        // explorer 重启时系统广播 TaskbarCreated：旧托盘图标随之消失且 NotifyIcon
        // 不会自动恢复，必须重建（此前无监听，重启 explorer 后托盘图标永久丢失）。
        // 另处理全局热键 WM_HOTKEY（Ctrl+Alt+C 开/关日历面板），
        // 以及 Z2 的 WM_TIMECHANGE/WM_SETTINGCHANGE（跟随系统时区变化）
        protected override void WndProc(ref Message m)
        {
            // C6 自愈：时钟窗是 NOACTIVATE 速览入口，设计上永不参与模态链、永不
            // 该被禁用——实测飞书弹窗链（设置窗 Show() 无 owner → 弹窗 ShowDialog
            // 禁 owner）打开后本窗被外部 EnableWindow(false)（WinForms 模态禁用的
            // 范围问题，代码内无任何显式禁用），禁用窗收不到全部鼠标消息 → 点时钟
            // "没反应"。v1 用 Control.Enabled 判断失效：那是 WinForms 内部缓存位，
            // 感知不到 Win32 层的外部禁用——必须查真实禁用位 IsWindowEnabled。
            // 非输入消息（WM_TIMER/WM_PAINT，时钟每秒重绘）仍会送达禁用窗，
            // 借它们检测恢复，延迟最多约 1 秒
            if (!IsWindowEnabled(Handle) && !IsDisposed && !Disposing)
            {
                EnableWindow(Handle, true);
            }
            if (_msgTaskbarCreated != 0 && m.Msg == (int)_msgTaskbarCreated) RecreateTrayIcon();
            else if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HotkeyId) SmartPanelToggle(); // C6：弹窗组开着优先拉回
            else if (m.Msg == WM_TIMECHANGE || m.Msg == WM_SETTINGCHANGE) PollSystemZoneFromUi(); // Z2
            base.WndProc(ref m);
        }

        // Z2：「跟随系统」勾选时感知 Windows 时区变化——两条系统广播即时触发 + 4 秒
        // 定时器兜底轮询（广播不含时区变更的场合也覆盖）；检测到切换后 RefreshSettings
        // 重算时钟文本/面板/提醒
        private void PollSystemZoneFromUi()
        {
            if (!MainClock.FollowSystem) return; // 含旧版 MainTzId=Local 别名，与 Zone 判定同源
            try
            {
                if (MainClock.PollSystemZone()) RefreshSettings();
            }
            catch { }
        }

        private void WireTrayIcon()
        {
            _icon = new NotifyIcon();
            _icon.Icon = AppIcon.Shared;
            _icon.Text = Brand.FullName + " · 日历";
            _icon.Visible = true;
            // C6：托盘图标左键单击 = 时钟左键同语义（经 DispatchClick：弹窗组开着
            // 先拉回、否则按用户映射动作）。Win11 explorer 会对任务栏时钟区域的
            // 左键做系统级抢占（打开通知中心），覆盖窗经常收不到——托盘图标由
            // explorer 转发 Click 事件、不经任务栏时钟区域路由，100% 可达
            _icon.Click += delegate { DispatchClick(Settings.ClickActionLeft); };
            _icon.ContextMenuStrip = ContextMenuStrip;
            _icon.BalloonTipClicked += delegate
            {
                // 日程提醒气泡点击 = 稍后提醒（5 分钟后重弹）；其余气泡打开日历面板。
                // 用显式 snoozable 标记而非标题字符串匹配（审查 T09）
                if (_lastSnoozable) SnoozeReminder();
                else if (_panel == null || _panel.IsDisposed || !_panel.Visible) TogglePanel();
            };
        }

        private void RecreateTrayIcon()
        {
            try
            {
                if (_icon != null) { _icon.Visible = false; _icon.Dispose(); }
            }
            catch { }
            try { WireTrayIcon(); } catch { }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80;        // WS_EX_TOOLWINDOW：不进任务栏/Alt+Tab，Win+D 也不影响
                cp.ExStyle |= 0x8;         // WS_EX_TOPMOST
                cp.ExStyle |= 0x08000000;  // WS_EX_NOACTIVATE：点击不抢焦点
                return cp;
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            // 先按几何估算立即定位显示（Empty 不入库，仅兜底展示）；实测矩形稍后在
            // 后台线程补一次微调，失败时 fitTimer 周期重试，成功后每 5 分钟刷新
            FitToNativeClock(Rectangle.Empty);
            _uiTimer.Start();
            _fitTimer.Start();
            _bgTimer.Start();
            SampleBackgroundAsync();
            HolidayFeed.LoadCache(); // 离线先用缓存
            MaybeDailyFetch();

            if (!TaskbarLayout.PretendDock.HasValue) // 调试模式（--pretend-dock）跳过实测，纯几何验证
                ReprobeAsync(true);

            // 点击任务栏时 Windows 会把任务栏窗口顶到置顶层最前，盖住本时钟（原生时钟
            // 露出，要等定位定时器 4 秒后才能顶回来）。挂系统事件钩子，前台切换或任务
            // 栏 Z 序变化一到就立刻顶回最上层，让原生时钟来不及露出来。
            _trayHwnd = FindWindow("Shell_TrayWnd", null);
            _hookProc = WinEventProc;
            _hookFore = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _hookProc, 0, 0, WINEVENT_OUTOFCONTEXT);
            _hookReorder = SetWinEventHook(EVENT_OBJECT_REORDER, EVENT_OBJECT_REORDER, IntPtr.Zero, _hookProc, 0, 0, WINEVENT_OUTOFCONTEXT);
            ReapplyHotkey(); // A6：全局热键 Ctrl+Alt+C（设置可关，冲突时静默失败）

            // 保层线程（ElevenClock 同款策略）：每 100ms 把窗口 show 出来（防任何原因
            // 导致的隐藏）并声明置顶。后台线程调度、UI 线程执行，不受消息风暴影响。
            _keepTopRunning = true;
            System.Threading.Thread t = new System.Threading.Thread(KeepTopLoop);
            t.IsBackground = true;
            t.Start();
        }

        private void KeepTopLoop()
        {
            while (_keepTopRunning)
            {
                System.Threading.Thread.Sleep(100);
                try
                {
                    if (!IsHandleCreated) continue;
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (IsDisposed || Disposing || !IsHandleCreated) return;
                        if (!Visible) Show(); // 无论被什么原因隐藏，100ms 内拉回显示
                        AssertTopmost();
                    });
                }
                catch { }
            }
        }

        private void WinEventProc(IntPtr hHook, int evt, IntPtr hwnd, int idObject, int idChild, int dwEventThread, int dwmsEventTime)
        {
            // 前台切换（点任务栏、开关托盘浮层都会触发）或任务栏自身 Z 序变化
            if (evt != EVENT_SYSTEM_FOREGROUND && hwnd != _trayHwnd) return;
            AssertTopmost();
        }

        private void AssertTopmost()
        {
            if (!IsHandleCreated) return;
            // 必须无条件 SetWindowPos：WS_EX_TOPMOST 只是样式位，窗口被任务栏在置顶
            // 层内部压到下面时该位仍为 1，按位判断会永远跳过回顶（实测覆盖层被埋、
            // 原生钟露出）。100ms 轮询的职责就是抢回置顶层内的 Z 序
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_openPanel) TogglePanel();
            if (_openSettingsPage >= 0) ShowSettings(_openSettingsPage); // Z5：--settings:N 直开指定页
            if (_openAgendaDemo)
            {
                TogglePanel(); // 日程编辑窗视觉测试入口：面板 + 当天编辑器
                if (_panel != null)
                    _panel.OpenAgenda(MainClock.Now.Date);
            }
            if (_openListDemo)
            {
                TogglePanel(); // 近期日程列表视觉测试入口
                if (_panel != null) _panel.ToggleList();
            }
            if (_openPickerDemo)
            {
                TogglePanel(); // 年月选择器视觉测试入口
                if (_panel != null) _panel.OpenPickerDemo();
            }
            if (_openDayDetail)
            {
                TogglePanel(); // 日期详情卡片视觉测试入口（F1）
                if (_panel != null) _panel.OpenCard(MainClock.Now.Date);
            }
            if (_openFeishuDemo)
            {
                // U6：飞书同步弹窗视觉验证入口（scripts/feishu-shots.ps1 用）。非模态打开；
                // 手动定位到主屏工作区中部——CenterParent 会把弹窗中心对到本时钟所在的任务栏
                // 区域，置顶保持循环会把时钟画到弹窗上层，截图会被盖住
                try
                {
                    FeishuSyncForm f = new FeishuSyncForm();
                    if (_openFeishuDemoMore) f.OpenMore(); // V2：--feishu-demo:more 展开「更多」折叠区
                    f.StartPosition = FormStartPosition.Manual;
                    Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                    f.Location = new Point(wa.Left + (wa.Width - f.Width) / 2, wa.Top + Math.Max(0, (wa.Height - f.Height) / 2));
                    f.Show(); // 非 owned：owned 弹窗不出现在 UIA 根子项里（截图脚本按窗口名查找会失败）
                }
                catch { }
            }
            CheckReminders(); // 启动即检查一次当天日程（带时间的到点后由 15s 定时器补发）
            SampleBackgroundAsync(); // 首次显示后立刻按"可见状态"重新采底色（不等 15s 定时器）
        }

        // 全局热键注册（Ctrl+Alt+C，MOD_NOREPEAT）；被其他程序占用时静默跳过
        private void ReapplyHotkey()
        {
            if (!IsHandleCreated) return;
            try { UnregisterHotKey(Handle, HotkeyId); } catch { }
            if (Settings.HotkeyEnabled)
            {
                try { RegisterHotKey(Handle, HotkeyId, 0x1 | 0x2 | 0x4000, (uint)'C'); } catch { } // ALT|CONTROL|NOREPEAT
            }
        }

        // N1：当天日程提醒。无时间的条目合并成一条气泡（启动/跨天首次检查时）；
        // 行首带 HH:mm 的条目到点（可提前 RemindAdvanceMinutes）单独提醒。
        // 跨天重置，重启同日会重发（当作提醒）。
        // 提前 N 天提醒独立扫描（审查 T06：此前"当天无日程"提前 return 会连带跳过它）
        private void CheckReminders()
        {
            try
            {
                DateTime now = MainClock.Now; // 提醒按主时区的"今天/到点"判定（F3）
                DateTime today = now.Date;
                if (today != _reminderDay) { _reminderDay = today; _fired.Clear(); }
                int nowMin = now.Hour * 60 + now.Minute;
                int adv = Math.Max(0, Settings.RemindAdvanceMinutes); // 提前量（A6）
                List<AgendaItem> items = AgendaStore.On(today);
                List<string> banner = new List<string>();
                foreach (AgendaItem it in items)
                {
                    string key = today.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "|" + (it.Time ?? "") + "|" + it.Text;
                    if (_fired.Contains(key)) continue;
                    if (it.Time != null)
                    {
                        string[] hm = it.Time.Split(':');
                        int th, tmin;
                        if (hm.Length != 2 || !int.TryParse(hm[0], out th) || !int.TryParse(hm[1], out tmin))
                            continue; // 时间串不合法不弹（与旧行为一致：仅作为文本显示）
                        int target = th * 60 + tmin - adv;
                        if (nowMin < target) continue; // 还没到点（含提前量）
                        _fired.Add(key);
                        bool early = nowMin < th * 60 + tmin; // 提前量窗口内
                        string text = (adv > 0 && early ? it.Time + " " : "") + it.Text;
                        ShowReminder(adv > 0 && early ? "即将开始 " + it.Time : "日程提醒",
                            text.Length > 180 ? text.Substring(0, 180) : text, true);
                    }
                    else
                    {
                        _fired.Add(key);
                        banner.Add(it.Text);
                    }
                }
                if (banner.Count > 0)
                {
                    string text = banner.Count <= 4 ? string.Join("\n", banner.ToArray())
                        : banner[0] + "\n" + banner[1] + "\n… 共 " + banner.Count + " 项";
                    ShowReminder("今日日程 " + banner.Count + " 项", text.Length > 200 ? text.Substring(0, 200) : text, true);
                }

                // 提前 N 天提醒（A7）：今天恰为目标日前 N 天时弹横幅（"（3 天后）高考"）
                foreach (AgendaItem it in AgendaStore.AdvanceDue(today))
                {
                    string key = today.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "|adv|" + it.AdvanceDays + "|" + it.Text;
                    if (_fired.Contains(key)) continue;
                    _fired.Add(key);
                    ShowReminder("提前提醒", "（" + it.AdvanceDays + " 天后）" + it.Text, true);
                }
            }
            catch { }
        }

        // 稍后提醒：点击日程提醒气泡后 5 分钟重弹同一条内容。
        // 独立队列（审查 T09）：相邻定时提醒分别推迟互不串内容；扫描 timer 10s 一拍
        private void SnoozeReminder()
        {
            if (_lastSnoozeText.Length == 0) return;
            _snoozeQueue.Add(new SnoozeEntry { Text = _lastSnoozeText, DueAt = DateTime.Now.AddMinutes(5) });
            if (_snoozeTimer == null)
            {
                _snoozeTimer = new System.Windows.Forms.Timer();
                _snoozeTimer.Tick += delegate
                {
                    DateTime due = DateTime.Now;
                    List<SnoozeEntry> fired = _snoozeQueue.FindAll(delegate(SnoozeEntry e) { return e.DueAt <= due; });
                    if (fired.Count == 0) return;   // 队列非空但还没到期，继续等下一拍
                    _snoozeQueue.RemoveAll(delegate(SnoozeEntry e) { return e.DueAt <= due; });
                    foreach (SnoozeEntry e in fired) ShowReminder("稍后提醒", e.Text, true);
                    if (_snoozeQueue.Count == 0) _snoozeTimer.Stop();
                };
            }
            if (!_snoozeTimer.Enabled) { _snoozeTimer.Interval = 10000; _snoozeTimer.Start(); }
        }

        private void ShowReminder(string title, string text)
        {
            ShowReminder(title, text, false);
        }

        // snoozable=true 的气泡（日程提醒类）点击后可"稍后"；同步状态等通知不进入该语义
        private void ShowReminder(string title, string text, bool snoozable)
        {
            _lastSnoozeText = snoozable ? text : "";
            _lastSnoozable = snoozable;
            // 提醒历史（勿扰模式下横幅不弹，但通知中心/此日志可查）
            try
            {
                File.AppendAllText(Path.Combine(AgendaStore.DataDir, "reminder-log.txt"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + title + "] " + text.Replace("\n", " / ") + "\r\n");
            }
            catch { }
            try
            {
                _icon.BalloonTipTitle = title;
                _icon.BalloonTipIcon = ToolTipIcon.Info;
                _icon.BalloonTipText = text;
                _icon.ShowBalloonTip(6000);
            }
            catch { }
        }

        // N1：托盘图标——见 AppIcon（刻豆折角豆子，多尺寸 ICO）

        // B1：每个自然日自动拉一次假日数据（后台线程，失败静默）。
        // "今天"用主时区判定（与日历面板/提醒一致；本机时区≠主时区跨日时不误判）
        private void MaybeDailyFetch()
        {
            if (!Settings.AutoFetchHolidays) return;
            DateTime today = MainClock.Now.Date;
            if (_lastFetchDay == today) return;
            _lastFetchDay = today;
            HolidayFeed.FetchAsync(null);
        }

        // C2：设置窗（非模态单例——模态会卡住 UI 线程上的秒级时钟刷新）
        private void ShowSettings()
        {
            ShowSettings(0);
        }

        // Z5：可带初始页号（--settings:N 调试入口）；窗已开时仅激活，保持用户所在页
        private void ShowSettings(int startPage)
        {
            HideTip(); // 设置窗盖住时钟上方区域，先收掉悬停提示避免叠在设置窗上
            if (_settings == null || _settings.IsDisposed)
            {
                _settings = new SettingsForm(this, startPage);
                _settings.Show();
            }
            else
            {
                RaiseSettings();
            }
        }

        // C6：把弹窗组拉回最前。设置窗与弹窗已整体去置顶（可被浏览器等覆盖），
        // 再点时钟必须能可靠带回——Activate 对"本进程非前台"可能只闪任务栏，
        // 先临时置顶再撤回是最稳的 z 顶手段，拉回后仍保持可被覆盖的语义。
        // 设置窗上有模态/owned 弹窗时（设置窗此时被禁用），沿 owned 链找到最末端
        // 弹窗拉回：只拉设置窗的话弹窗会重新盖住它，看起来还是没响应
        private void RaiseSettings()
        {
            if (_settings == null || _settings.IsDisposed) return;
            Form f = _settings;
            while (f.OwnedForms.Length > 0) f = f.OwnedForms[f.OwnedForms.Length - 1];
            f.TopMost = true;  // 拉 TOPMOST 层级：必然到达所有普通窗口之上（不受前台锁定限制）
            f.Activate();      // 拿前台（点击时钟已给本进程前台权限；拿不到也已在 z 顶）
            f.TopMost = false; // 回普通层级顶部：仍保持可被其他应用覆盖
        }

        // C6：面板开关 + 弹窗组拉回二合一（热键 Ctrl+Alt+C 用）——弹窗组开着先拉回，
        // 否则按原语义开/关日历面板
        private void SmartPanelToggle()
        {
            if (_settings != null && !_settings.IsDisposed) { RaiseSettings(); return; }
            TogglePanel();
        }

        // ---- 定位：找到系统时钟并覆盖 ----

        // 供设置窗「时钟」页调用：重新对位覆盖窗并重探任务栏（原右键菜单「重新校准位置」）
        internal void Recalibrate()
        {
            FitToNativeClock(Rectangle.Empty);
            ReprobeAsync(true);
        }

        // r 为空时使用缓存位置或几何估算
        private void FitToNativeClock(Rectangle r)
        {
            EnsureTrayRect();
            if (TaskbarLayout.PretendDock.HasValue) r = GeometricGuess(); // 调试模式：纯几何定位，不用 UIA 实测
            else if (r.IsEmpty) r = _nativeRect.IsEmpty ? GeometricGuess() : _nativeRect;
            else _nativeRect = r;
            if (r.IsEmpty || _trayRect.IsEmpty) return;

            // 差值检测：输入没变就不重算。fitTimer 每 4s 调一次，绝大多数时候输入完全相同
            // （矩形/任务栏/停靠边/右锚锚点/四段文本都没动），早退可省下 5 档字体测量。
            // 签名必须覆盖所有影响结果的输入：实测矩形、任务栏矩形、停靠边、右锚锚点、
            // 以及四段显示文本（设置项变化最终都体现在文本上，如 ShowWeekday/ShowDateLine/
            // ShowSecondClock；PretendDock 变化体现在 _dock）——故无需额外钩子。
            string sig = r.X + "," + r.Y + "," + r.Width + "," + r.Height
                + "|" + _trayRect.X + "," + _trayRect.Y + "," + _trayRect.Width + "," + _trayRect.Height
                + "|" + (int)_dock
                + "|" + _notifyRect.X + "," + _notifyRect.Y + "," + _notifyRect.Width + "," + _notifyRect.Height
                + "|" + _timeCore + "|" + _weekText + "|" + _timeText + "|" + _dateText + "|" + _tzText;
            if (sig == _lastFitSig) { if (IsHandleCreated) AssertTopmost(); return; }

            bool vertical = _dock == DockEdge.Left || _dock == DockEdge.Right;
            // 侧边窄栏的可用宽度；Win11 水平停靠同样限宽——上限=原生钟左缘到屏幕右缘
            // （内容过宽时向右扩盖铃带、不压左侧图标，见 FitTarget；放不下先缩字号/藏行）
            int maxW;
            if (vertical) maxW = _trayRect.Width - 6;
            else if (!TaskbarLayout.Win10StyleTaskbar)
                maxW = Math.Max(60, (_trayRect.Right - 2) - (r.Left - 4));
            else maxW = int.MaxValue;

            // F1：窄栏宽度自适应——放不下的行隐藏（时间行必须保留），仍超宽则缩字号。
            // 缩字号/藏行的宽度阈值留白必须与下方 w 的 +16 完全一致：FitTarget 左移钳制的
            // 容纳上限恰为 maxW（=屏幕右缘-2 减 原生钟左缘-4），若阈值用更小的 +14，
            // 末轮字号可能比预算宽 2px，左移被拒回退右锚，正好压住音量按钮
            // （实测 26200 zh-CN：s1=100 时 114≤115 过检 → w=116 被拒 → 左缘 1764 压音量）。
            // C3：在此之上叠加“先缩字号、再换排版形态”的阶梯——原则：Inline（时间+星期
            // 同一行，现状形态）在 scale∈{1.00,0.95,0.90,0.85,0.80} 任一档放得下就绝不
            // 切换形态，宽槽位 1.00 直接命中、行为与旧版完全一致；只有 Inline 全部档位
            // 都放不下才降级 Stacked（时间/星期/日期三行，优效日历 Win11 专家模式同款
            // 思路：窄槽位优先保证可读而非把两行硬缩小），连 Stacked 都不行再 NoWeek
            // （去星期两行，星期仍在悬停提示与日历面板），最后才回旧版“-0.08 逐步缩到
            // 0.55”兜底——任何环境下都不比旧版差。
            const int Pad = 16;
            int h = r.Height + 4;
            if (!vertical) h = Math.Min(h, _trayRect.Height - 2); // Win11 原生钟矩形=任务栏全高，+4 会顶出屏幕下缘
            _hideDate = _hideTz = false;

            // Stacked 的高度预算：水平停靠上下各留 2px（h-4）；垂直停靠按需加高、钳在
            // 任务栏内（见下 total 分支），预算再扣 4px 边距（total+4 与钳制值对齐）
            int maxHeight = vertical ? Math.Max(0, _trayRect.Height - 12) : Math.Max(0, h - 4);
            float[] ladder = new float[] { 1.00f, 0.95f, 0.90f, 0.85f, 0.80f };
            int inlineIdx = -1, stackedIdx = -1, noWeekIdx = -1;   // 各形态命中的最大 scale 档位
            Size[] snapInline = new Size[ladder.Length];           // wInline：_timeText 整行
            Size[] snapCore = new Size[ladder.Length];             // wTime：_timeCore 纯时间
            Size[] snapWeek = new Size[ladder.Length];             // wWeek：星期单独一行（f2）
            Size[] snapDate = new Size[ladder.Length];             // wDate：日期行（f2）
            Size[] snapTz = new Size[ladder.Length];               // 第二时区行（f3）
            for (int i = 0; i < ladder.Length; i++)
            {
                RecalcFonts(h, ladder[i]);
                snapInline[i] = TextRenderer.MeasureText(_timeText, _f1);
                snapCore[i] = TextRenderer.MeasureText(_timeCore, _f1);
                string wk = _weekText.Trim();
                snapWeek[i] = wk.Length > 0 ? TextRenderer.MeasureText(wk, _f2) : Size.Empty;
                snapDate[i] = TextRenderer.MeasureText(_dateText, _f2);
                snapTz[i] = TextRenderer.MeasureText(_tzText, _f3);
                // 日期/第二时区放不下的隐藏判定与旧版一致（最终在选定档统一落 _hideDate/_hideTz）；
                // 隐藏行不参与宽度约束 → PickLineMode 传 wDate=0
                bool hd = _dateText.Length > 0 && snapDate[i].Width + Pad > maxW;
                bool ht = _tzText.Length > 0 && snapTz[i].Width + Pad > maxW;
                int wDate = hd ? 0 : snapDate[i].Width;
                // Stacked 高度按实际将绘制的行集合（OnPaint 的 total 算法：每行间 1px、末行不加）
                int stackH = snapCore[i].Height + snapWeek[i].Height;
                int rows = 1 + (snapWeek[i].Height > 0 ? 1 : 0);
                if (_dateText.Length > 0 && !hd) { stackH += snapDate[i].Height; rows++; }
                if (_tzText.Length > 0 && !ht) { stackH += snapTz[i].Height; rows++; }
                if (rows > 1) stackH += rows - 1;
                ClockLineMode m = TaskbarLayout.PickLineMode(Settings.ShowWeekday,
                    snapInline[i].Width, snapCore[i].Width, snapWeek[i].Width, wDate,
                    maxW, Pad, stackH, maxHeight);
                if (m == ClockLineMode.Inline) { inlineIdx = i; break; } // 档位从大到小，最先命中即最大可用档
                if (m == ClockLineMode.Stacked && stackedIdx < 0) stackedIdx = i; // 仅备选：更小档仍优先找 Inline
                if (m == ClockLineMode.NoWeek && noWeekIdx < 0) noWeekIdx = i;
            }

            ClockLineMode mode;
            Size s1, s2, s4;
            if (inlineIdx >= 0 || stackedIdx >= 0 || noWeekIdx >= 0)
            {
                // 阶段一/二命中：Inline 优先，其次 Stacked、NoWeek 各取最大 scale 档
                int sel = inlineIdx >= 0 ? inlineIdx : (stackedIdx >= 0 ? stackedIdx : noWeekIdx);
                mode = inlineIdx >= 0 ? ClockLineMode.Inline
                    : (stackedIdx >= 0 ? ClockLineMode.Stacked : ClockLineMode.NoWeek);
                _fontScale = ladder[sel];
                RecalcFonts(h, _fontScale); // 确保当前字体对象就是选定档（循环可能停在更小档）
                s1 = snapInline[sel];
                s2 = snapDate[sel];
                s4 = snapTz[sel];
            }
            else
            {
                // 阶段三兜底：五档连 NoWeek 都不行 → 旧版行为原样保留（内联文本 1.0 起
                // 每步 -0.08 缩到 0.55 下限），模式记 Inline，保证不比旧版差
                mode = ClockLineMode.Inline;
                _fontScale = 1f;
                RecalcFonts(h, 1f);
                s1 = TextRenderer.MeasureText(_timeText, _f1);
                while (s1.Width + Pad > maxW && _fontScale > 0.55f)
                {
                    _fontScale = Math.Max(0.55f, _fontScale - 0.08f);
                    RecalcFonts(h, _fontScale);
                    s1 = TextRenderer.MeasureText(_timeText, _f1);
                }
                s2 = TextRenderer.MeasureText(_dateText, _f2);
                s4 = TextRenderer.MeasureText(_tzText, _f3);
            }
            _lineMode = mode;
            if (_dateText.Length > 0 && s2.Width + Pad > maxW) _hideDate = true;
            if (_tzText.Length > 0 && s4.Width + Pad > maxW) _hideTz = true;

            // 内容宽度：Stacked/NoWeek 的时间行只画 _timeCore，预算用 wTime（非 wInline）；
            // Stacked 的星期单独成行也参与预算（PickLineMode 已保证 wWeek+Pad≤maxW，不破钳制）
            int timeW = mode == ClockLineMode.Inline ? s1.Width
                : TextRenderer.MeasureText(_timeCore, _f1).Width;
            string weekRow = mode == ClockLineMode.Stacked ? _weekText.Trim() : "";
            int weekW = weekRow.Length > 0 ? TextRenderer.MeasureText(weekRow, _f2).Width : 0;
            int w = Math.Max(r.Width + 10,
                Math.Max(Math.Max(Math.Max(timeW, weekW), _hideDate ? 0 : s2.Width),
                    _hideTz ? 0 : s4.Width) + Pad);
            if (vertical)
            {
                // 侧边栏有多行叠放时按需加高（钳在任务栏内）；C3：Stacked 三行把星期行计入
                int total = 0, lines = 0;
                if (mode == ClockLineMode.Stacked)
                {
                    if (_timeCore.Length > 0) { total += TextRenderer.MeasureText(_timeCore, _f1).Height + 1; lines++; }
                    if (weekRow.Length > 0) { total += TextRenderer.MeasureText(weekRow, _f2).Height + 1; lines++; }
                }
                else if (s1.Height > 0) { total += s1.Height + 1; lines++; }
                if (_dateText.Length > 0 && !_hideDate) { total += s2.Height + 1; lines++; }
                if (_tzText.Length > 0 && !_hideTz) { total += s4.Height + 1; lines++; }
                if (lines > 0) total -= 1;
                h = Math.Max(h, Math.Min(total + 4, _trayRect.Height - 8));
            }

            // 右锚（Win11 水平停靠）：覆盖窗右缘改用托盘通知区（TrayNotifyWnd）右缘锚定，
            // 不再随实测矩形平移而切进原生钟文字；垂直停靠、Win10 式任务栏（时钟右侧是
            // 操作中心按钮）、取不到通知区时一律走旧逻辑（rightAnchor=0）。
            int rightAnchor = (!vertical && !TaskbarLayout.Win10StyleTaskbar && !_notifyRect.IsEmpty)
                ? _notifyRect.Right : 0;
            var target = TaskbarLayout.FitTarget(r, _trayRect, _dock, w, h, TaskbarLayout.Win10StyleTaskbar, rightAnchor);
            if (Bounds != target) { Bounds = target; Invalidate(); }
            if (IsHandleCreated) AssertTopmost();
            _lastFitSig = sig;
        }

        // 刷新任务栏矩形与停靠边（FindWindow/GetWindowRect 很快，可在 UI 线程调用；
        // explorer 重启、用户挪任务栏后 fitTimer 4 秒内自动跟上）
        private void EnsureTrayRect()
        {
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) return;
            _trayHwnd = tray;
            RECT tr;
            GetWindowRect(tray, out tr);
            _trayRect = Rectangle.FromLTRB(tr.Left, tr.Top, tr.Right, tr.Bottom);
            _dock = TaskbarLayout.PretendDock ?? TaskbarLayout.Detect(_trayRect, Screen.PrimaryScreen.Bounds);
            // 托盘通知区（TrayNotifyWnd）：Win11 水平停靠时用它的右缘锚定覆盖窗右缘——
            // 切虚拟桌面动画期间 UIA 报回的时钟矩形会整体平移（实测约 -26px），按实测
            // 矩形的右缘定位会把覆盖窗右缘切进原生钟文字中间（原生钟露出右半截）。
            // 取不到（部分 Win11 构建无此子窗口）时置空，回退旧的按实测矩形定位。
            _notifyRect = Rectangle.Empty;
            IntPtr notify = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
            if (notify != IntPtr.Zero)
            {
                RECT nr;
                if (GetWindowRect(notify, out nr))
                {
                    Rectangle n = Rectangle.FromLTRB(nr.Left, nr.Top, nr.Right, nr.Bottom);
                    if (n.Width > 0 && n.Height > 0) _notifyRect = n;
                }
            }
        }

        // 仅在 UI 线程调用：后台线程实测系统时钟矩形（Win32 类名路径优先，UIA 兜底）。
        // 旧版只在启动时探测一次，失败（如 UIA 阻塞超时、时钟名不认识）就永远停在
        // 几何兜底上——Win10 zh-CN 下兜底整体右偏、原生钟半截外露，因此这里：
        //   未实测到矩形时每 4 秒重试；实测到后每 5 分钟刷新一次（随日期文字变宽、
        //   explorer 重启、用户挪任务栏等自动跟上）。force=true 忽略节流立即探测。
        //   上一轮还没返回（UIA 阻塞）就不再排队，防止线程池堆积。
        // 探测结果：时钟矩形 + 该次测得的任务栏矩形 + 是否来自 Win32 路径
        // （任务栏矩形必须与探测同一时刻测量，才能判断“任务栏是否动过”）
        private struct ProbeResult
        {
            public Rectangle Rect;
            public Rectangle Tray;
            public bool FromWin32;
        }

        private DateTime _lastProbeAt = DateTime.MinValue;
        private int _probeInFlight;
        private int _probeRetries;                            // 连续被拒次数（达 3 次后不再快探，等正常节奏）
        private DateTime _probeRetryAt = DateTime.MinValue;   // 下次允许快探的时间（拒收后 800ms）

        private void ReprobeAsync(bool force)
        {
            DateTime now = DateTime.UtcNow;
            // 拒收后的快速重探：探测结果被判为不可信（多半是切虚拟桌面动画期的 UIA 瞬时
            // 失真）时，800ms 后允许绕过 300s 节流再探一次；否则错误矩形会被 4s 的
            // fitTimer 用缓存反复应用，而下一次真实重探又被 300s 节流 ⇒ 病态最长 5 分钟。
            // 连续被拒 3 次后不再快探（避免真出问题时无休止重探）。
            bool retry = _probeRetries > 0 && _probeRetries < 3 && now >= _probeRetryAt;
            if (!force && !retry && (now - _lastProbeAt).TotalSeconds < (_nativeRect.IsEmpty ? 4 : 300)) return;
            if (System.Threading.Interlocked.CompareExchange(ref _probeInFlight, 1, 0) != 0) return;
            _lastProbeAt = now;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    ProbeResult pr = new ProbeResult();
                    pr.Rect = TryWin32ClockRect();
                    pr.FromWin32 = !pr.Rect.IsEmpty;
                    if (pr.Rect.IsEmpty) pr.Rect = TryUiaRect();
                    pr.Tray = TryTrayRect();
                    if (!pr.Rect.IsEmpty && IsHandleCreated)
                    {
                        ProbeResult captured = pr;
                        BeginInvoke((MethodInvoker)delegate { ApplyProbeResult(captured); });
                    }
                }
                finally { System.Threading.Interlocked.Exchange(ref _probeInFlight, 0); }
            });
        }

        // 仅在 UI 线程调用：探测结果的准入校验与采纳。不可信的结果一律拒收——不改
        // _nativeRect、不动 Bounds（覆盖窗保持原位，不会被错误矩形带着左偏）；
        // 拒收后安排一次 800ms 后的快探。采纳时清零重试计数。
        private void ApplyProbeResult(ProbeResult pr)
        {
            if (pr.Rect.IsEmpty) return;
            Rectangle tray = pr.Tray.IsEmpty ? _trayRect : pr.Tray;
            if (!TaskbarLayout.ProbeRectPlausible(pr.Rect, tray, _dock, TaskbarLayout.Win10StyleTaskbar,
                pr.FromWin32, _nativeRect, _trayRect))
            {
                _probeRetryAt = DateTime.UtcNow.AddMilliseconds(800);
                _probeRetries++;
                return;
            }
            _probeRetries = 0;
            _probeRetryAt = DateTime.MinValue;
            FitToNativeClock(pr.Rect);
        }

        // 仅在后台线程调用：取任务栏矩形（与探测同一时刻测量，便于比对“任务栏是否动过”）
        private static Rectangle TryTrayRect()
        {
            try
            {
                IntPtr tray = FindWindow("Shell_TrayWnd", null);
                if (tray == IntPtr.Zero) return Rectangle.Empty;
                RECT tr;
                if (!GetWindowRect(tray, out tr)) return Rectangle.Empty;
                Rectangle r = Rectangle.FromLTRB(tr.Left, tr.Top, tr.Right, tr.Bottom);
                if (r.Width <= 0 || r.Height <= 0) return Rectangle.Empty;
                return r;
            }
            catch { return Rectangle.Empty; }
        }

        // 仅在后台线程调用：Win10 原生任务栏的经典定位——Shell_TrayWnd → TrayNotifyWnd →
        // TrayClockWClass。窗口类名不随语言/主题变化，比 UIA 又快又稳（实测 Win10 22H2 zh-CN、
        // DPI 150% 命中且矩形与 UIA 完全一致）；Win11 无 TrayClockWClass（时钟是 XAML 元素），
        // 返回空、由 UIA 接手。ExplorerPatcher 装的 Win10 式任务栏同样有该类，也能命中。
        private Rectangle TryWin32ClockRect()
        {
            try
            {
                IntPtr tray = FindWindow("Shell_TrayWnd", null);
                if (tray == IntPtr.Zero) return Rectangle.Empty;
                IntPtr notify = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
                if (notify == IntPtr.Zero) return Rectangle.Empty;
                IntPtr clock = FindWindowEx(notify, IntPtr.Zero, "TrayClockWClass", null);
                if (clock == IntPtr.Zero) return Rectangle.Empty;
                RECT cr;
                if (!GetWindowRect(clock, out cr)) return Rectangle.Empty;
                Rectangle r = Rectangle.FromLTRB(cr.Left, cr.Top, cr.Right, cr.Bottom);
                if (r.Width <= 0 || r.Height <= 0) return Rectangle.Empty;
                return r;
            }
            catch { return Rectangle.Empty; }
        }

        // 仅在后台线程调用：用 UI Automation 在任务栏里找时钟元素（名字为时间形态、位于托盘区，
        // 匹配规则见 TimeNameRx——Win10 22H2 zh-CN 的名字带“系统时钟”前缀，不以时间开头）。
        // F1：过滤条件按停靠轴向泛化——水平停靠时钟贴任务栏右端，垂直停靠时钟贴底端。
        // 注意：explorer 偶尔会让 UIA 调用长时间阻塞，绝不能在 UI 线程上执行；
        // 阻塞只会卡住这个后台线程，不影响小程序正常显示。
        private Rectangle TryUiaRect()
        {
            try
            {
                IntPtr tray = FindWindow("Shell_TrayWnd", null);
                if (tray == IntPtr.Zero) return Rectangle.Empty;

                RECT tr;
                GetWindowRect(tray, out tr);
                Rectangle trayRect = Rectangle.FromLTRB(tr.Left, tr.Top, tr.Right, tr.Bottom);
                if (trayRect.IsEmpty) return Rectangle.Empty;
                DockEdge dock = TaskbarLayout.PretendDock ??
                    TaskbarLayout.Detect(trayRect, Screen.PrimaryScreen.Bounds);
                bool vertical = dock == DockEdge.Left || dock == DockEdge.Right;

                AutomationElement root = AutomationElement.FromHandle(tray);
                if (root == null) return Rectangle.Empty;
                AutomationElementCollection els = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                Rectangle best = Rectangle.Empty;
                int bestEnd = int.MinValue; // 水平停靠比右缘，垂直停靠比下缘
                foreach (AutomationElement el in els)
                {
                    try
                    {
                        string n = el.Current.Name;
                        if (string.IsNullOrEmpty(n) || !TimeNameRx.IsMatch(n)) continue;
                        System.Windows.Rect br = el.Current.BoundingRectangle;
                        if (br.IsEmpty) continue;
                        if (vertical)
                        {
                            if (br.Bottom < trayRect.Bottom - 320) continue;
                            if (br.Left < trayRect.Left - 4 || br.Right > trayRect.Right + 4) continue;
                            if (br.Bottom > bestEnd)
                            {
                                bestEnd = (int)br.Bottom;
                                best = Rectangle.Truncate(new RectangleF((float)br.X, (float)br.Y, (float)br.Width, (float)br.Height));
                            }
                        }
                        else
                        {
                            if (br.Right < trayRect.Right - 320) continue;
                            if (br.Top < trayRect.Top - 4 || br.Bottom > trayRect.Bottom + 4) continue;
                            if (br.Right > bestEnd)
                            {
                                bestEnd = (int)br.Right;
                                best = Rectangle.Truncate(new RectangleF((float)br.X, (float)br.Y, (float)br.Width, (float)br.Height));
                            }
                        }
                    }
                    catch { }
                }
                return best;
            }
            catch { return Rectangle.Empty; }
        }

        // 实测（Win32/UIA）不可用时的兜底：按任务栏几何位置估算时钟区域（F1：按停靠边分派）
        private Rectangle GeometricGuess()
        {
            if (_trayRect.IsEmpty) return Rectangle.Empty;
            return TaskbarLayout.GuessClockRect(_trayRect, _dock, TaskbarLayout.Win10StyleTaskbar);
        }

        // ---- 外观 ----

        private void RecalcFonts(int h, float scale)
        {
            if (h == _fontH && scale == _fontScaleCache && _f1 != null) return;
            _fontH = h;
            _fontScaleCache = scale;
            if (_f1 != null) _f1.Dispose();
            if (_f2 != null) _f2.Dispose();
            if (_f3 != null) _f3.Dispose();
            // 窄栏缩字号（F1）：scale<1 时下限放宽到 7px，否则维持原下限
            int min1 = scale < 1f ? 7 : 10, min2 = scale < 1f ? 6 : 8, min3 = scale < 1f ? 5 : 7;
            _f1 = new Font("Segoe UI", Math.Max(min1, (int)Math.Round(h * 0.30f * scale)), FontStyle.Regular, GraphicsUnit.Pixel);
            _f2 = new Font("Segoe UI", Math.Max(min2, (int)Math.Round(h * 0.22f * scale)), FontStyle.Regular, GraphicsUnit.Pixel);
            _f3 = new Font("Segoe UI", Math.Max(min3, (int)Math.Round(h * 0.17f * scale)), FontStyle.Regular, GraphicsUnit.Pixel);
        }

        // 任务栏底色采样：在后台线程用 CopyFromScreen 抓取任务栏像素条，取"均匀条"
        // （条内极差小 = 无图标/边框/窗口干扰）的平均色作为背景。
        // 两条铁律：
        //  1. 优先在紧贴任务栏上/下边缘的细条采样——托盘图标都画在垂直居中一带，
        //     贴边细条永远没有图标；旧版在垂直中线采样，图标密集时众数被带偏成
        //     深色，覆盖窗就"变黑"了。
        //  2. 干扰判定用"条内极差"，不能用"量化众数占比"：任务栏是 Mica 半透明
        //     材质，颜色随壁纸横向缓慢渐变，8 级量化会把渐变切进相邻桶、众数占比
        //     被稀释到阈值以下（实测只剩 52%），导致所有候选被误判失败、退回注册
        //     表兜底色，时钟底色变成刺眼的纯白。极差判定对渐变免疫。
        // 全部失败时退回注册表系统主题对应的任务栏标准色。
        // 注意：绝不能在 UI 线程逐点 GetPixel，会卡住界面。
        private void SampleBackgroundAsync()
        {
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) return;
            RECT tr;
            GetWindowRect(tray, out tr);
            bool vertical = TaskbarLayout.PretendDock.HasValue
                ? TaskbarLayout.PretendDock.Value == DockEdge.Left || TaskbarLayout.PretendDock.Value == DockEdge.Right
                : tr.Right - tr.Left < tr.Bottom - tr.Top;
            int trShort = vertical ? tr.Right - tr.Left : tr.Bottom - tr.Top;
            if (trShort < 20) return;
            // 任务栏自动隐藏收起后坐标已移出屏幕，采样会抓到无关窗口（如深色终端），直接跳过
            Rectangle screen = Screen.PrimaryScreen.Bounds;
            if (tr.Top >= screen.Bottom || tr.Bottom <= screen.Top || tr.Left >= screen.Right || tr.Right <= screen.Left) return;
            bool vis = IsHandleCreated && Visible;
            int wl = vis ? Bounds.Left : 0, wrt = vis ? Bounds.Right : 0;
            int wt = vis ? Bounds.Top : 0, wb = vis ? Bounds.Bottom : 0;

            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                Action<Color> apply = delegate(Color c)
                {
                    if (IsHandleCreated)
                        BeginInvoke((MethodInvoker)delegate { ApplyBackground(c); });
                };

                Color col;
                if (!vertical)
                {
                    // 水平停靠（顶/底）：贴上/下边缘横条 + 沿中线从时钟往左横扫（原逻辑）
                    int off = Math.Max(5, Math.Min(10, trShort / 8)); // 贴边 5~10px：避开顶/底边框线与图标带
                    int yb = tr.Bottom - off, yt = tr.Top + off, ym = tr.Top + (tr.Bottom - tr.Top) / 2;
                    int[][] xsNear =
                    {
                        new[] { wl - 90, wl - 6 },       // 本窗口左侧附近（Mica 横向渐变时这里最接近）
                        new[] { wl - 180, wl - 90 },     // 稍远一点的左侧
                        new[] { wrt + 4, tr.Right - 8 }, // 右侧缝隙（避开最右"显示桌面"细条）
                    };
                    // 1) 上/下贴边细条（永远没有图标，最可靠）
                    foreach (int y in new[] { yb, yt })
                    {
                        if (y <= screen.Top || y >= screen.Bottom) continue;
                        foreach (int[] s in xsNear)
                        {
                            int x0 = Math.Max(tr.Left + 2, s[0]);
                            int x1 = Math.Min(tr.Right - 8, s[1]);
                            if (x1 - x0 + 1 < 30) continue;
                            if (TrySampleStrip(x0, y, x1 - x0 + 1, 1, out col)) { apply(col); return; }
                        }
                    }
                    // 2) 垂直中线从时钟往左按 48px 步进扫描（同一水平线的 Mica 色最一致；
                    //    有图标/按钮的条极差巨大自动跳过，扫到第一个均匀条为止）
                    if (ym > screen.Top && ym < screen.Bottom)
                    {
                        for (int x1 = Math.Min(wl - 6, tr.Right - 8); x1 > tr.Left + 60; x1 -= 48)
                        {
                            int x0 = Math.Max(tr.Left + 2, x1 - 48);
                            if (TrySampleStrip(x0, ym, x1 - x0 + 1, 1, out col)) { apply(col); return; }
                        }
                    }
                }
                else
                {
                    // 垂直停靠（左/右，F1）：贴左/右边缘竖条 + 沿水平中线从时钟往上竖扫，
                    // 与水平逻辑轴对称——图标带都在截面的中部，贴边条永远没有图标
                    int off = Math.Max(5, Math.Min(10, trShort / 8));
                    int xr = tr.Right - off, xl = tr.Left + off, xm = tr.Left + (tr.Right - tr.Left) / 2;
                    int[][] ysNear =
                    {
                        new[] { wt - 90, wt - 6 },       // 本窗口上方附近（Mica 纵向渐变时这里最接近）
                        new[] { wt - 180, wt - 90 },     // 稍远一点的上方
                        new[] { wb + 4, tr.Bottom - 8 }, // 下方缝隙
                    };
                    foreach (int x in new[] { xl, xr })
                    {
                        if (x <= screen.Left || x >= screen.Right) continue;
                        foreach (int[] s in ysNear)
                        {
                            int y0 = Math.Max(tr.Top + 2, s[0]);
                            int y1 = Math.Min(tr.Bottom - 8, s[1]);
                            if (y1 - y0 + 1 < 30) continue;
                            if (TrySampleStrip(x, y0, 1, y1 - y0 + 1, out col)) { apply(col); return; }
                        }
                    }
                    if (xm > screen.Left && xm < screen.Right)
                    {
                        for (int y1 = Math.Min(wt - 6, tr.Bottom - 8); y1 > tr.Top + 60; y1 -= 48)
                        {
                            int y0 = Math.Max(tr.Top + 2, y1 - 48);
                            if (TrySampleStrip(xm, y0, 1, y1 - y0 + 1, out col)) { apply(col); return; }
                        }
                    }
                }
                // 3) 采样全部失败（如截屏被策略阻挡）时按系统主题取标准任务栏色
                apply(ThemeBaseColor());
            });
        }

        // 读注册表系统主题（SystemUsesLightTheme），返回对应的任务栏标准底色（采样失败时兜底）
        private static Color ThemeBaseColor()
        {
            bool light = true;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k != null ? k.GetValue("SystemUsesLightTheme") : null;
                    if (v is int) light = (int)v == 1;
                }
            }
            catch { }
            return light ? Color.FromArgb(243, 243, 243) : Color.FromArgb(32, 32, 32);
        }

        // 采样一条 w×h 像素细条（水平停靠 w>1,h=1；垂直停靠 w=1,h>1）：条内颜色
        // 极差 ≤20 视为"均匀"（没有图标/边框线/窗口边缘等干扰），输出条内平均色。
        // Mica 渐变在几十 px 内变化只有几个色阶，极差判定完全免疫；
        // 而穿过图标的条极差动辄 200+，必然被拒。
        private static bool TrySampleStrip(int x0, int y0, int w, int h, out Color col)
        {
            col = Color.Empty;
            try
            {
                int minR = 255, maxR = 0, minG = 255, maxG = 0, minB = 255, maxB = 0;
                long sumR = 0, sumG = 0, sumB = 0;
                int n = w * h;
                using (var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(x0, y0, 0, 0, new Size(w, h));
                    var bd = bmp.LockBits(new Rectangle(0, 0, w, h),
                        System.Drawing.Imaging.ImageLockMode.ReadOnly,
                        System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    var buf = new int[n];
                    Marshal.Copy(bd.Scan0, buf, 0, n);
                    bmp.UnlockBits(bd);
                    foreach (int px in buf)
                    {
                        int r = (px >> 16) & 255, gg = (px >> 8) & 255, b = px & 255;
                        if (r < minR) minR = r;
                        if (r > maxR) maxR = r;
                        if (gg < minG) minG = gg;
                        if (gg > maxG) maxG = gg;
                        if (b < minB) minB = b;
                        if (b > maxB) maxB = b;
                        sumR += r; sumG += gg; sumB += b;
                    }
                }
                int range = Math.Max(maxR - minR, Math.Max(maxG - minG, maxB - minB));
                if (range > 20) return false; // 条内有干扰，不可信
                col = Color.FromArgb((int)(sumR / n), (int)(sumG / n), (int)(sumB / n));
                return true;
            }
            catch { return false; }
        }

        private void ApplyBackground(Color col)
        {
            if (col == _bg) return;
            _bg = col;
            BackColor = col;
            double lum = 0.299 * col.R + 0.587 * col.G + 0.114 * col.B;
            _lightTaskbar = lum > 140;
            Invalidate();
        }

        // ---- 时间文字 ----

        private void UpdateTime()
        {
            DateTime now = MainClock.Now; // F3：任务栏时钟显示主时区时间
            string stamp = now.ToString("yyyyMMddHHmmss");
            if (stamp == _lastStamp) return;
            _lastStamp = stamp;

            // A1：时间行格式——自定义格式串 > 系统 12/24 小时制预设（原为固定 24 小时制，
            // en-US 系统下与原生钟"4:18 PM"形态不一致且更宽）
            string tf = Settings.CustomTimeFormat;
            if (tf == null || tf.Length == 0)
            {
                string sys = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern;
                tf = Settings.ShowSeconds
                    ? (sys.Contains("ss") ? sys
                        : sys.Contains("tt") ? sys.Replace(" tt", ":ss tt")
                        : sys + ":ss")
                    : sys;
            }
            string t;
            try { t = now.ToString(tf); }
            catch { t = now.ToString("HH:mm:ss"); }
            // C1：拆分“纯时间”与“星期”两段文本——Inline 形态（默认）仍拼接为 _timeText
            // （测量与绘制行为不变，BuildTipText 也不受影响）；Stacked/NoWeek 形态
            // （C3/C4）用 _timeCore/_weekText 各自成行绘制。
            _timeCore = t;
            _weekText = Settings.ShowWeekday ? "  " + Weekdays[(int)now.DayOfWeek] : "";
            _timeText = _timeCore + _weekText;
            _dateText = Settings.ShowDateLine ? now.ToString(_datePattern) : "";
            // F2：本机时间不上任务栏（字号太小看不清）——悬停提示与日历面板展示
            _tzText = Settings.ShowSecondClock ? SecondClockText() : "";
            UpdateTip(now);
            Invalidate();
        }

        // A3：第二时区行 "标签 HH:mm"
        private string SecondClockText()
        {
            try
            {
                if (_tz2 == null || _tz2Id != Settings.SecondTzId)
                {
                    _tz2 = TimeZoneInfo.FindSystemTimeZoneById(Settings.SecondTzId);
                    _tz2Id = Settings.SecondTzId;
                }
                string label = Settings.SecondTzLabel.Length > 0 ? Settings.SecondTzLabel : Settings.SecondTzId;
                return label + " " + TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, _tz2).ToString("HH:mm");
            }
            catch { return Settings.SecondTzLabel + " --:--"; }
        }

        // A2：悬停时钟气泡 = 完整日期 + 农历干支 + 今日节日/节气 + 假期倒计时；
        // 内容只按分钟变化刷新，避免每秒重置气泡
        private void UpdateTip(DateTime now)
        {
            string text = BuildTipText(now);
            if (text == _lastTipText) return;
            _lastTipText = text;
            _tip.SetToolTip(this, text);
        }

        // 弹出菜单/面板/设置窗前收掉悬停提示：这些弹层都盖在时钟上方区域，
        // tooltip 不主动隐藏时会叠在其上互相遮挡
        private void HideTip()
        {
            if (_tip != null) _tip.Hide(this);
        }

        private string BuildTipText(DateTime now)
        {
            CalendarData.DayInfo di = CalendarData.Get(now);
            List<string> lines = new List<string>();
            lines.Add(now.ToString("yyyy年M月d日 ") + Weekdays[(int)now.DayOfWeek]);
            string info = "农历 " + di.LunarFullText + " · " + di.GanZhiYear + di.Animal + "年 · "
                + di.GanZhiMonth + "月 · " + di.GanZhiDay + "日";
            if (di.Badge != null) info += "　" + di.Badge;
            lines.Add(info);
            if (di.Festival != null) lines.Add("今天 " + di.Festival);
            else if (di.TermName != null) lines.Add("今天 " + di.TermName);
            DateTime hd; string hn;
            if (CalendarData.NextFestival(now.Date, out hd, out hn))
            {
                int cd = (int)(hd - now.Date).TotalDays;
                lines.Add(cd == 0 ? "今天 " + hn : "距 " + hn + " 还有 " + cd + " 天");
            }
            DateTime td; string tn;
            if (CalendarData.NextTerm(now.Date, out td, out tn) && td > now.Date) // 今日节气已在上面，避免重复
                lines.Add("距 " + tn + " 还有 " + (int)(td - now.Date).TotalDays + " 天");
            string season = CalendarData.SanFu(now.Date) ?? CalendarData.ShuJiu(now.Date);
            if (season != null) lines.Add(season);
            else
            {
                string hou = CalendarData.Hou(now.Date);
                if (hou != null) lines.Add("物候 · " + hou);
            }
            if (LocalClock.Enabled) lines.Add(LocalClock.PanelText); // F2：本机时间
            return string.Join("\n", lines.ToArray());
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Color c1 = _lightTaskbar ? Color.FromArgb(26, 26, 26) : Color.FromArgb(242, 242, 242);
            Color c2 = _lightTaskbar ? Color.FromArgb(96, 96, 96) : Color.FromArgb(197, 197, 197);

            // 行集合按设置动态组装（A1/A3）：时间行 + 日期行 + 第二时区行，
            // 整体垂直居中；侧边窄栏放不下的行已由 FitToNativeClock 置隐藏标记（F1）。
            // 本机时间不上任务栏（F2）——字号太小看不清，悬停提示/日历面板展示。
            // C4：行集合再按 FitToNativeClock 选定的排版形态（C3）组装——
            // Inline=现状（时间+星期同一行）；Stacked=时间/星期/日期三行（窄槽位保可读）；
            // NoWeek=去星期两行。空字符串行跳过，_hideDate/_hideTz 继续生效。
            List<Line> ls = new List<Line>();
            if (_lineMode == ClockLineMode.Stacked)
            {
                if (_timeCore.Length > 0) ls.Add(new Line(_timeCore, _f1, c1));
                string wk = _weekText.Trim();
                if (wk.Length > 0) ls.Add(new Line(wk, _f2, c2));
                if (_dateText.Length > 0 && !_hideDate) ls.Add(new Line(_dateText, _f2, c2));
                if (_tzText.Length > 0 && !_hideTz) ls.Add(new Line(_tzText, _f3, c2));
            }
            else if (_lineMode == ClockLineMode.NoWeek)
            {
                if (_timeCore.Length > 0) ls.Add(new Line(_timeCore, _f1, c1));
                if (_dateText.Length > 0 && !_hideDate) ls.Add(new Line(_dateText, _f2, c2));
                if (_tzText.Length > 0 && !_hideTz) ls.Add(new Line(_tzText, _f3, c2));
            }
            else
            {
                if (_timeText.Length > 0) ls.Add(new Line(_timeText, _f1, c1));
                if (_dateText.Length > 0 && !_hideDate) ls.Add(new Line(_dateText, _f2, c2));
                if (_tzText.Length > 0 && !_hideTz) ls.Add(new Line(_tzText, _f3, c2));
            }

            int total = 0;
            foreach (Line ln in ls) total += TextRenderer.MeasureText(ln.Text, ln.Font).Height + 1;
            if (ls.Count > 0) total -= 1;
            int padX = 7;
            int y = Math.Max(1, (ClientSize.Height - total) / 2);
            foreach (Line ln in ls)
            {
                Size sz = TextRenderer.MeasureText(ln.Text, ln.Font);
                TextRenderer.DrawText(g, ln.Text, ln.Font,
                    new Rectangle(padX, y, ClientSize.Width - padX - 2, sz.Height), ln.Color,
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.SingleLine);
                y += sz.Height + 1;
            }

            base.OnPaint(e);
        }

        private struct Line
        {
            public string Text; public Font Font; public Color Color;
            public Line(string t, Font f, Color c) { Text = t; Font = f; Color = c; }
        }

        // 设置窗保存后调用：重置缓存并立即刷新
        public void RefreshSettings()
        {
            _tz2 = null; _tz2Id = "";
            _lastStamp = ""; // 强制 UpdateTime 重算文本
            UpdateTime();
            Invalidate();
            ReapplyHotkey(); // 热键开关即时生效
            // 主题/强调色在面板构造时读取：面板开着时关掉重开一次立即生效（原"下次打开才生效"）
            if (_panel != null && !_panel.IsDisposed && _panel.Visible)
            {
                _panel.Close();
                _panelClosedAt = DateTime.MinValue; // 绕过 600ms 防抖，允许立即重开
                TogglePanel();
            }
        }

        // ---- 交互 ----

        // 点击行为分派（A6）：左键/中键各自映射到 面板/设置/新建日程/无操作
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                if ((DateTime.Now - _lastToggle).TotalMilliseconds > 600)
                {
                    _lastToggle = DateTime.Now;
                    DispatchClick(Settings.ClickActionLeft);
                }
            }
            else if (e.Button == MouseButtons.Middle)
            {
                DispatchClick(Settings.ClickActionMiddle);
            }
        }

        private void DispatchClick(int action)
        {
            // C6：弹窗组（设置窗及其链上的模态/owned 弹窗）开着时，无论点击映射到
            // 哪个动作，先把组拉回最前——弹窗已整体去置顶，被浏览器/编辑器盖住时
            // 用户点时钟的意图就是"把弹窗还给我"；面板 toggle 等动作等下次点击
            if (_settings != null && !_settings.IsDisposed)
            {
                RaiseSettings();
                return;
            }
            switch (action)
            {
                case 1: ShowSettings(); break;
                case 2: QuickNewAgenda(); break;
                case 3: break; // 无操作
                default: TogglePanel(); break;
            }
        }

        // 中键/快捷新建日程：面板未开先开，再弹当天的日程编辑窗
        private void QuickNewAgenda()
        {
            if (_panel == null || _panel.IsDisposed || !_panel.Visible)
            {
                _lastToggle = DateTime.Now;
                TogglePanel();
            }
            if (_panel != null && !_panel.IsDisposed && _panel.Visible)
                _panel.OpenAgenda(MainClock.Now.Date);
        }

        // 左键 = 打开/关闭日历面板
        private void TogglePanel()
        {
            if (_panel != null && !_panel.IsDisposed && _panel.Visible)
            {
                _panel.Close();
                return;
            }
            // 点击时钟的瞬间，面板可能先因"失焦自动关闭"关掉、随后本点击又把它
            // 重新打开，导致看起来永远关不掉；忽略紧随关闭之后的这次点击。
            if ((DateTime.Now - _panelClosedAt).TotalMilliseconds < 600) return;
            HideTip(); // 面板盖住时钟上方区域，先收掉悬停提示避免叠在面板上
            _panel = new CalendarPanel();
            _panel.FormClosed += delegate { _panelClosedAt = DateTime.Now; };
            _panel.Show();
            _panel.Activate();
            // 时钟本体是"不抢焦点"窗口（WS_EX_NOACTIVATE），点它不会改变前台焦点，
            // 面板的 Activate 可能被系统拒绝 → 面板开着但没有键盘焦点，滚轮翻月/Esc
            // 全部失效。这里显式把前台焦点交给面板（与系统日历 Win+N 弹出行为一致）。
            SetForegroundWindow(_panel.Handle);
        }

        private ToolStripMenuItem _miAutoStart;

        private void BuildMenu()
        {
            var miSettings = new ToolStripMenuItem("设置…");
            miSettings.Click += delegate { ShowSettings(); };

            var miPanel = new ToolStripMenuItem("打开日历面板");
            miPanel.Click += delegate { TogglePanel(); };

            // A6：直跳 Windows 日期时间设置（ElevenClock 同款入口；设置窗「时钟」页也有同款行）
            var miTimeSettings = new ToolStripMenuItem("打开系统时间设置");
            miTimeSettings.Click += delegate
            {
                try { Process.Start("ms-settings:dateandtime"); }
                catch { try { Process.Start("control", "timedate.cpl"); } catch { } }
            };

            _miAutoStart = new ToolStripMenuItem("开机自启") { CheckOnClick = true, Checked = IsAutoStart() };
            _miAutoStart.Click += delegate { SetAutoStart(_miAutoStart.Checked); };

            var miExit = new ToolStripMenuItem("退出（恢复系统时钟）");
            miExit.Click += delegate { Close(); };

            var menu = new ContextMenuStrip();
            menu.Items.Add(miSettings);
            menu.Items.Add(miPanel);
            menu.Items.Add(miTimeSettings);
            menu.Items.Add(_miAutoStart);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miExit);
            // 精简：节假日配置与日程管理在设置窗（结构化弹窗编辑），重新校准位置在设置窗「时钟」页
            ContextMenuStrip = menu;
            // 菜单弹出（右键/Shift+F10）前收掉悬停提示：tooltip 不会随弹层自动隐藏，
            // 会一直叠在菜单文字上（提示气泡与菜单互相遮挡）
            menu.Opened += delegate { HideTip(); };
        }

        // ---- 开机自启（HKCU Run，无需管理员）----

        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunName = "ChinaClock";

        internal static bool IsAutoStart()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue(RunName) != null;
        }

        internal static void SetAutoStart(bool on)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue(RunName, false);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("设置开机自启失败：" + ex.Message, Brand.DisplayName,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _uiTimer.Stop();
            _fitTimer.Stop();
            _bgTimer.Stop();
            _keepTopRunning = false;
            try { UnregisterHotKey(Handle, HotkeyId); } catch { }
            if (_snoozeTimer != null) { _snoozeTimer.Stop(); _snoozeTimer.Dispose(); _snoozeTimer = null; }
            if (_hookFore != IntPtr.Zero) UnhookWinEvent(_hookFore);
            if (_hookReorder != IntPtr.Zero) UnhookWinEvent(_hookReorder);
            _hookProc = null;
            if (_panel != null && !_panel.IsDisposed) _panel.Close();
            if (_tip != null) _tip.Dispose();
            if (_icon != null) { _icon.Visible = false; _icon.Dispose(); }
            if (_f1 != null) _f1.Dispose();
            if (_f2 != null) _f2.Dispose();
            if (_f3 != null) _f3.Dispose();
            base.OnFormClosed(e);
        }
    }
}
