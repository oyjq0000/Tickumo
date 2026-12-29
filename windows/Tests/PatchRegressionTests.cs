using System;
using System.IO;
using System.Text;

namespace ChinaClock
{
    internal static class PatchRegressionTests
    {
        internal static void Run(Action<string, bool, string> check)
        {
            bool following = Settings.MainTzFollowSystem;
            Settings.ApplyLine("MainTzFollowSystem", "1");
            check("旧版数值时区选项与 Bridge 一致", Settings.MainTzFollowSystem, "");
            Settings.MainTzFollowSystem = following;
            DateTime monday = new DateTime(2025, 12, 29);
            bool sameWeek = true;
            for (int day = 0; day < 7; day++) sameWeek &= CalendarData.IsoWeek(monday.AddDays(day)) == 1;
            check("ISO 周跨年七天同属 2026 年第 1 周", sameWeek, "");
            check("ISO 周保留第 53 周并支持日期边界",
                CalendarData.IsoWeek(new DateTime(2020, 12, 31)) == 53 &&
                CalendarData.IsoWeek(new DateTime(2021, 1, 3)) == 53 &&
                CalendarData.IsoWeek(DateTime.MinValue) == 1 && CalendarData.IsoWeek(DateTime.MaxValue) == 52, "");
            check("前置和后置时段标记均可显示秒",
                ClockTemplate.SystemTimePattern("tt h:mm", true) == "tt h:mm:ss" &&
                ClockTemplate.SystemTimePattern("h:mm tt", true) == "h:mm:ss tt" &&
                ClockTemplate.SystemTimePattern("HH:mm", false) == "HH:mm", "");
            check("秒字段去重并跳过时间格式中的文字",
                ClockTemplate.SystemTimePattern("H:mm:ss", true) == "H:mm:ss" &&
                ClockTemplate.SystemTimePattern("HH:mm 'ms'", true) == "HH:mm:ss 'ms'", "");
            DateTime spring = new DateTime(2026, 2, 17);
            check("任务栏农历按春节切换干支年",
                ClockTemplate.Format(spring.AddDays(-1), "{干支年}") == "乙巳年" &&
                ClockTemplate.Format(spring, "{干支年} {农历}") == "丙午年 正月初一", "");
            check("任务栏支持闰月、月初和中英文日期混排",
                ClockTemplate.Format(new DateTime(2025, 7, 25), "yyyy-MM-dd {周} {农历}") == "2025-07-25 周五 闰六月初一" &&
                ClockTemplate.Format(spring, "{星期}") == "星期二", "");
            check("任务栏长农历只省略干支年，不替换为公历",
                ClockTemplate.ShortenDate("丙午年 正月初一", "{干支年} {农历}", spring, s => s.Length <= 4) == "正月初一" &&
                ClockTemplate.ShortenDate("正月初一", "{农历}", spring, s => s.Length < 4) == "", "");
            check("时钟模板允许空第二行，拒绝未知占位符",
                ClockTemplate.Format(spring, "") == "" && !ClockTemplate.IsValid("") &&
                !ClockTemplate.IsValid("{干支月}") && !ClockTemplate.IsValid("HH:mm\nss") &&
                ClockTemplate.Format(DateTime.MinValue, "{农历}") == "", "");
            foreach (var preset in ClockTemplate.Presets)
                if (preset.Top != "") check("时钟模板可用 " + preset.Name, ClockTemplate.IsValid(preset.Top)
                    && (preset.Bottom == "" || ClockTemplate.IsValid(preset.Bottom)), "");

            string nested = new string('[', 64) + "0" + new string(']', 64);
            check("JSON 接受 64 层，拒绝更深嵌套", Json.Parse(nested) != null && Json.Parse("[" + nested + "]") == null, "");
            check("JSON 拒绝重复键、原始换行与非标准数值",
                Json.Parse("{\"a\":1,\"\\u0061\":2}") == null && Json.Parse("\"a\nb\"") == null &&
                Json.Parse("01") == null && Json.Parse(".1") == null && Json.Parse("2.") == null &&
                Json.Parse("1e+") == null && object.Equals(Json.Parse("-1.25e+2"), -125.0), "");
            byte[] json = Encoding.UTF8.GetBytes("\ufeff[\"中\"]");
            using (var input = new MemoryStream(json))
            {
                check("响应按实际 UTF-8 字节限制并兼容 BOM", Json.ReadLimited(input, json.Length) == "[\"中\"]", "");
                input.Position = 0;
                bool refused = false;
                try { Json.ReadLimited(input, json.Length - 1); }
                catch (InvalidDataException) { refused = true; }
                check("响应超限时拒绝截断结果", refused, "");
            }
            bool strict = true;
            foreach (byte[] invalid in new[] { new byte[] { 0xff }, new byte[] { 0xef, 0xbb, 0xbf, 0xff },
                new byte[] { 0xff, 0xfe, 0x41 }, new byte[] { 0, 0, 0xfe, 0xff, 0x41 } })
            {
                try { LocalDataFile.ReadText(invalid); strict = false; }
                catch (DecoderFallbackException) { }
            }
            check("带 BOM 和不带 BOM 的文件拒绝有损解码", strict &&
                LocalDataFile.ReadText(Encoding.Unicode.GetBytes("\ufeff中文")) == "中文", "");

            // The main self-test runs with a private, verified data directory.
            string history = Path.Combine(AgendaStore.DataDir, "reminder-log.txt");
            File.WriteAllText(history, new string('x', 1024 * 1024));
            ClockForm.AppendReminderHistory(AgendaStore.DataDir, "标题", "换行\r\n提醒");
            check("提醒日志达到上限后轮转并保持每条一行",
                File.Exists(history + ".1") && File.ReadAllLines(history).Length == 1 &&
                File.ReadAllText(history).Contains("提醒"), "");
        }
    }
}
