using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;

namespace ChinaClock
{
    // ============================ 自测 ============================

    // 校验农历/干支/节气算法。锚点数据来源：
    //  - 2026-11-02 = 农历九月廿四、丙午马年、戊戌月、庚辰日（用户日历软件截图）
    //  - 2026 年节气：立冬 11-07、清明 04-05、立春 02-04
    //  - 2026 春节 02-17、2027 春节 02-06、2026 端午 06-19、2026 中秋 09-25
    //  - 1949-10-01 = 甲子日（史实）
    internal static class SelfTest
    {
        private static void CheckTaskbarSpace(List<string> lines, ref int fails)
        {
            bool measurementGate = !TaskbarSpace.ShouldMeasureTaskbarSpace(false, false)
                && !TaskbarSpace.ShouldMeasureTaskbarSpace(false, true)
                && !TaskbarSpace.ShouldMeasureTaskbarSpace(true, false)
                && TaskbarSpace.ShouldMeasureTaskbarSpace(true, true);
            Check(lines, ref fails, "仅系统时钟隐藏且启用植入时测量任务栏空白", measurementGate, "");

            var tray = new Rectangle(0, 1392, 2560, 48);
            var occupied = new List<Rectangle> {
                new Rectangle(2316, 1392, 240, 48), new Rectangle(2261, 1398, 49, 36)
            };
            var gap = TaskbarSpace.FindGap(tray, 1633, 2316, occupied);
            var wide = TaskbarSpace.Fit(gap, 200);
            Check(lines, ref fails, "托盘图标补位后避开相邻第三方控件",
                wide == new Rectangle(2057, 2, 200, 44), wide.ToString());
            var narrow = TaskbarSpace.FindGap(tray, 2140, 2316, occupied);
            Check(lines, ref fails, "空间不足时缩窄并保持右对齐",
                TaskbarSpace.Fit(narrow, 160) == new Rectangle(2144, 2, 113, 44), narrow.ToString());
            Check(lines, ref fails, "拥挤任务栏让出图标",
                TaskbarSpace.FindGap(tray, 2200, 2316, occupied).IsEmpty, "");
            Check(lines, ref fails, "缺少应用边界时等待实测",
                TaskbarSpace.FindGap(tray, 0, 2316, occupied).IsEmpty, "");
            var compactTray = new Rectangle(950, 1438, 1610, 48);
            var appList = new Rectangle(950, 1438, 572, 48);
            var notifyArea = new Rectangle(2284, 1438, 276, 48);
            var thirdPartyButton = new Rectangle(2229, 1444, 49, 36);
            int appListEnd = TaskbarSpace.ExtendAppsEndFromContainer("MSTaskSwWClass", appList,
                compactTray, compactTray.Left);
            var measuredGap = TaskbarSpace.FindGap(compactTray, appListEnd, notifyArea.Left,
                new List<Rectangle> { notifyArea, thirdPartyButton });
            Check(lines, ref fails, "任务列表容器提供应用区边界并避开托盘控件",
                appListEnd == appList.Right && TaskbarSpace.Fit(measuredGap, 160) == new Rectangle(1115, 2, 160, 44),
                measuredGap.ToString());
            Check(lines, ref fails, "未知控件不被当作应用列表边界",
                TaskbarSpace.ExtendAppsEndFromContainer("UnknownTaskbarPane", appList, compactTray,
                    compactTray.Left) == compactTray.Left, "");
            occupied.Add(tray);
            Check(lines, ref fails, "未知整栏控件禁止占位",
                TaskbarSpace.FindGap(tray, 1633, 2316, occupied).IsEmpty, "");
            var scaled = new Rectangle(-1920, 0, 1920, 72);
            var icons = new List<Rectangle> { new Rectangle(-550, 0, 200, 72) };
            var right = TaskbarSpace.FindGap(scaled, -920, -550, icons);
            Check(lines, ref fails, "负坐标和 150% 缩放下优先右端并预留显示桌面",
                TaskbarSpace.Fit(right, 300) == new Rectangle(1596, 2, 300, 68), right.ToString());
            Check(lines, ref fails, "垂直栏不植入",
                TaskbarSpace.FindGap(new Rectangle(0, 0, 48, 1080), 10, 30, icons).IsEmpty, "");
        }

        public static void Run()
        {
            List<string> lines = new List<string>();
            int fails = 0;
            Check(lines,ref fails,"Windows 10 通知快捷键", ClockForm.NotificationShortcutKey(19045) == 0x41,"");
            Check(lines,ref fails,"Windows 11 通知快捷键", ClockForm.NotificationShortcutKey(22000) == 0x4E,"");
            Check(lines,ref fails,"Windows 11 25H2 通知快捷键", ClockForm.NotificationShortcutKey(26200) == 0x4E,"");
            var screen = new Rectangle(0,0,2560,1440);
            var dock = new Rectangle(0,1392,2560,48);
            var face = new Rectangle(2480,1393,79,46);
            Check(lines,ref fails,"底部仅剩唤醒边缘", !ClockForm.TrayExposed(new Rectangle(0,1439,2560,48), screen),"");
            Check(lines,ref fails,"顶部隐藏", !ClockForm.TrayExposed(new Rectangle(0,-46,2560,48), screen),"");
            Check(lines,ref fails,"左侧隐藏", !ClockForm.TrayExposed(new Rectangle(-47,0,48,1440), screen),"");
            Check(lines,ref fails,"右侧隐藏", !ClockForm.TrayExposed(new Rectangle(2559,0,48,1440), screen),"");
            Check(lines,ref fails,"动画露出立即跟随", ClockForm.TrayExposed(new Rectangle(0,1436,2560,48),screen),"");
            bool stable = true;
            for(int dy=0;dy<48;dy++) {
                var moved = new Rectangle(0,1392+dy,2560,48);
                var pos = ClockForm.Follow(face,dock,moved);
                stable &= pos.Y==1393+dy && ClockForm.Follow(pos,moved,dock)==face;
            }
            Check(lines,ref fails,"48 帧往返不漂移",stable,"");
            CheckTaskbarSpace(lines, ref fails);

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
            // Dates printed in the HKO Gregorian-Lunar calendars for these years.
            Check(lines, ref fails, "天文台历表 2026 雨水 02-18",
                CalendarData.TermDate(2026, "雨水") == new DateTime(2026, 2, 18), "");
            Check(lines, ref fails, "天文台历表 2028 闰年小寒与立春和雨水",
                CalendarData.TermDate(2028, "小寒") == new DateTime(2028, 1, 6)
                && CalendarData.TermDate(2028, "立春") == new DateTime(2028, 2, 4)
                && CalendarData.TermDate(2028, "雨水") == new DateTime(2028, 2, 19), "");
            Check(lines, ref fails, "天文台历表 节气日期表世纪边界",
                CalendarData.TermDate(1901, "小寒") == new DateTime(1901, 1, 6)
                && CalendarData.TermDate(2100, "小寒") == new DateTime(2100, 1, 5)
                && CalendarData.TermDate(2100, "冬至") == new DateTime(2100, 12, 22), "");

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
                && FeishuApi.IanaTz("Russian Standard Time") == "Europe/Moscow"
                && FeishuApi.IanaTz("Russia Time Zone 3") == "Europe/Samara"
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
                && Json.Str(bodyD1, "recurrence") == null && Json.Str(bodyD1, "description") == "[刻豆]同步",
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
                bodyD5 != null && Json.Str(bodyD5, "description") == "[刻豆]倒数同步"
                && bodyD6 != null && Json.Str(bodyD6, "description") == "[刻豆]提前3同步"
                && bodyD6b != null && Json.Str(bodyD6b, "description") == "[刻豆]倒数提前3同步",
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
            string endTs = (expectTs + 3600).ToString(CultureInfo.InvariantCulture);
            Dictionary<string, object> evC = Json.Obj(Json.Parse(
                "{\"event_id\":\"e\",\"status\":\"confirmed\",\"summary\":\"例会\"," +
                "\"start_time\":{\"timestamp\":\"" + evTs + "\",\"timezone\":\"Asia/Shanghai\"},\"end_time\":{\"timestamp\":\"" + endTs + "\"}}"));
            Dictionary<string, object> evD = Json.Obj(Json.Parse(
                "{\"event_id\":\"e\",\"status\":\"confirmed\",\"summary\":\"例会\"," +
                "\"start_time\":{\"timestamp\":\"" + evTs + "\",\"timezone\":\"Asia/Shanghai\"},\"end_time\":{\"timestamp\":\"" + endTs + "\"}}"));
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
                evE != null && FeishuCalMap.EventToLine(evE, tzCn, new DateTime(2026, 5, 20)) == "每年 05-20|纪念"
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
            Func<string[], List<CalendarReconciler.RemoteEvent>> mkRemote = delegate(string[] idLines)
            {
                var l = new List<CalendarReconciler.RemoteEvent>();
                if (idLines != null)
                    foreach (string s in idLines)
                    {
                        int ti = s.IndexOf('\t');
                        CalendarReconciler.RemoteEvent r = new CalendarReconciler.RemoteEvent();
                        r.Id = s.Substring(0, ti);
                        r.Line = s.Substring(ti + 1);
                        l.Add(r);
                    }
                return l;
            };
            // ① 同步：两端未改 → 零操作
            CalendarReconciler.CalPlan r1 = CalendarReconciler.Reconcile(
                new List<string> { "2026-12-01|A" },
                mkRemote(new[] { "e1\t2026-12-01|A" }),
                mkState(new[] { new[] { "e1", "2026-12-01|A" } }));
            Check(lines, ref fails, "C2 对账① 两端未改=零操作",
                r1.CreateLines.Count == 0 && r1.DeleteIds.Count == 0 && r1.RemoveLocal.Count == 0
                && r1.AddLocal.Count == 0 && r1.PatchIds.Count == 0
                && r1.NewState["e1"] == "2026-12-01|A", "");
            // ② 远端改+本地未改 → 本地采纳
            CalendarReconciler.CalPlan r2 = CalendarReconciler.Reconcile(
                new List<string> { "2026-12-01|A" },
                mkRemote(new[] { "e1\t2026-12-02|B" }),
                mkState(new[] { new[] { "e1", "2026-12-01|A" } }));
            Check(lines, ref fails, "C2 对账② 远端改本地采纳",
                r2.RemoveLocal.Contains("2026-12-01|A") && r2.AddLocal.Contains("2026-12-02|B")
                && r2.NewState["e1"] == "2026-12-02|B", "");
            // ③ 本地改（同标题）+远端未改 → PATCH 保事件身份
            CalendarReconciler.CalPlan r3 = CalendarReconciler.Reconcile(
                new List<string> { "2026-12-05|A" },
                mkRemote(new[] { "e1\t2026-12-01|A" }),
                mkState(new[] { new[] { "e1", "2026-12-01|A" } }),
                trustedEdits: new Dictionary<string, string> { { "2026-12-01|A", "2026-12-05|A" } });
            Check(lines, ref fails, "C2 对账③ 管理器明确修改日期保留原事件 ID",
                r3.PatchIds.Contains("e1") && r3.PatchLines.Contains("2026-12-05|A")
                && r3.CreateLines.Count == 0 && r3.NewState["e1"] == "2026-12-05|A", "");
            // ③' 唯一同日程时间的改名 → 只更新原远端事件的标题。
            CalendarReconciler.CalPlan r3b = CalendarReconciler.Reconcile(
                new List<string> { "2026-12-01|A2" },
                mkRemote(new[] { "e1\t2026-12-01|A" }),
                mkState(new[] { new[] { "e1", "2026-12-01|A" } }),
                trustedEdits: new Dictionary<string, string> { { "2026-12-01|A", "2026-12-01|A2" } });
            Check(lines, ref fails, "C2 对账③' 管理器明确改标题保留原事件 ID",
                r3b.PatchIds.Count == 1 && r3b.PatchIds[0] == "e1" && r3b.PatchLines[0] == "2026-12-01|A2"
                && r3b.CreateLines.Count == 0 && r3b.DeleteIds.Count == 0 && r3b.NewState["e1"] == "2026-12-01|A2", "");
            // ⑤ 远端删+本地未改 → 删除传播；本地已编辑 → 编辑胜过删除（PATCH 版本见⑥）
            CalendarReconciler.CalPlan r5 = CalendarReconciler.Reconcile(
                new List<string> { "2026-12-01|A" },
                mkRemote(new string[] { }),
                mkState(new[] { new[] { "e1", "2026-12-01|A" } }));
            CalendarReconciler.CalPlan r5b = CalendarReconciler.Reconcile(
                new List<string> { "2026-12-05|A" },
                mkRemote(new string[] { }),
                mkState(new[] { new[] { "e1", "2026-12-01|A" } }));
            Check(lines, ref fails, "C2 对账⑤ 远端删传播/本地已改=编辑胜过删除",
                r5.RemoveLocal.Contains("2026-12-01|A") && r5.DeleteIds.Count == 0 && r5.NewState.Count == 0
                && r5b.RemoveLocal.Count == 0 && r5b.CreateLines.Contains("2026-12-05|A")
                && !r5b.GuardTripped, "");
            // ④ 双改 → 两版都保留（远端版导入；本地版新建）
            CalendarReconciler.CalPlan r4 = CalendarReconciler.Reconcile(
                new List<string> { "2026-12-01|本地版" },
                mkRemote(new[] { "e1\t2026-12-01|远端版" }),
                mkState(new[] { new[] { "e1", "2026-12-01|A" } }));
            Check(lines, ref fails, "C2 对账④ 双改=两版都保留",
                r4.AddLocal.Contains("2026-12-01|远端版") && r4.CreateLines.Contains("2026-12-01|本地版")
                && r4.NewState["e1"] == "2026-12-01|远端版", "");
            // ⑦ 远端新事件 → 导入；行已在本地 → 仅采纳（重装自愈）
            CalendarReconciler.CalPlan r7 = CalendarReconciler.Reconcile(
                new List<string> { },
                mkRemote(new[] { "e9\t2026-12-01|手机新增" }),
                new Dictionary<string, string>());
            CalendarReconciler.CalPlan r7b = CalendarReconciler.Reconcile(
                new List<string> { "2026-12-01|手机新增" },
                mkRemote(new[] { "e9\t2026-12-01|手机新增" }),
                new Dictionary<string, string>());
            Check(lines, ref fails, "C2 对账⑦ 远端导入/重装采纳不重复",
                r7.AddLocal.Contains("2026-12-01|手机新增") && r7.Imported == 1
                && r7.NewState["e9"] == "2026-12-01|手机新增"
                && r7b.AddLocal.Count == 0 && r7b.Imported == 0 && r7b.NewState["e9"] == "2026-12-01|手机新增"
                && r7b.CreateLines.Count == 0 && r7b.DeleteIds.Count == 0 && r7b.PatchIds.Count == 0, "");
            // ⑧ 本地新行 → 新建；农历行永不进日历
            CalendarReconciler.CalPlan r8 = CalendarReconciler.Reconcile(
                new List<string> { "2026-12-01|新建", "农历 08-15|妈妈生日" },
                mkRemote(new string[] { }),
                new Dictionary<string, string>());
            Check(lines, ref fails, "C2 对账⑧ 本地新建+农历跳过",
                r8.CreateLines.Contains("2026-12-01|新建") && r8.CreateLines.Count == 1 && r8.Uploaded == 1, "");
            // ⑨ 同一展示行不证明远端条目重复，维持两个独立 ID。
            CalendarReconciler.CalPlan r9 = CalendarReconciler.Reconcile(
                new List<string> { "2026-12-01|重复" },
                mkRemote(new[] { "e2\t2026-12-01|重复", "e1\t2026-12-01|重复" }),
                new Dictionary<string, string>());
            Check(lines, ref fails, "C2 对账⑨ 同展示值保留两个 ID",
                r9.DeleteIds.Count == 0 && r9.CreateLines.Count == 0
                && r9.NewState.ContainsKey("e1") && r9.NewState.ContainsKey("e2"), "");
            // 不可管理事件：占位保留、永不导入也永不删除
            CalendarReconciler.CalPlan rU = CalendarReconciler.Reconcile(
                new List<string> { },
                mkRemote(new[] { "e1\t" }),
                new Dictionary<string, string>());
            Check(lines, ref fails, "C2 对账 不可管理=占位零操作",
                rU.AddLocal.Count == 0 && rU.DeleteIds.Count == 0 && rU.NewState["e1"] == "", "");
            // 标记丢失保护：远端描述被清空（反推=无标记行）→ 视为未改，保留本地富格式
            CalendarReconciler.CalPlan rM = CalendarReconciler.Reconcile(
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
            CalendarReconciler.CalPlan rGa = CalendarReconciler.Reconcile(localG, mkRemote(new string[] { }), stG);
            CalendarReconciler.CalPlan rGb = CalendarReconciler.Reconcile(
                localG, mkRemote(new[] { "e0\t2026-12-01|条目0" }), stG);
            CalendarReconciler.CalPlan rGc = CalendarReconciler.Reconcile(
                new List<string> { }, mkRemote(new string[] { }), stG); // 本地也空：两端一致，放行
            Check(lines, ref fails, "C2 对账⑩ 误删守卫 远端空/批量删拒行/两端空放行",
                rGa.GuardTripped && rGb.GuardTripped && !rGc.GuardTripped, "");
            FeishuAuditTests.Run((label, passed, details) => Check(lines, ref fails, label, passed, details));
            // 幂等键：长度合规、稳定、区分输入
            string ik1 = FeishuApi.IdemKey("cal1", "2026-12-01|A");
            Check(lines, ref fails, "C1 幂等键 长度32-128/稳定/区分输入",
                ik1.Length >= 32 && ik1.Length <= 128
                && ik1 == FeishuApi.IdemKey("cal1", "2026-12-01|A")
                && ik1 != FeishuApi.IdemKey("cal1", "2026-12-02|B")
                && ik1 != FeishuApi.IdemKey("cal2", "2026-12-01|A"), "");
            // 状态文件：往返 + 换日历作废 + 不可管理占位保留
            string stTmp = Path.Combine(Path.GetTempPath(), "chinaclock-selftest-calstate-" + Guid.NewGuid().ToString("N") + ".txt");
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
                string agendaDirT3 = Path.Combine(Path.GetTempPath(), "chinaclock-selftest-s01-" + Guid.NewGuid().ToString("N"));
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
                CalendarReconciler.CalPlan pS3a = CalendarReconciler.Reconcile(localS3, new List<CalendarReconciler.RemoteEvent>(), stS3);
                CalendarReconciler.CalPlan pS3b = CalendarReconciler.Reconcile(
                    new List<string>(), pS3a == null ? new List<CalendarReconciler.RemoteEvent>() : new List<CalendarReconciler.RemoteEvent>(), pS3a.NewState);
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
                CalendarReconciler.CalPlan revP1 = CalendarReconciler.Reconcile(
                    new List<string> { "每年 05-20|A" }, new List<CalendarReconciler.RemoteEvent>(), revSt);
                CalendarReconciler.CalPlan revP2 = CalendarReconciler.Reconcile(
                    new List<string>(), new List<CalendarReconciler.RemoteEvent>(), revP1.NewState);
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
            Action<string, bool, string> report = delegate(string name, bool passed, string detail)
            {
                Check(lines, ref fails, name, passed, detail);
            };
            FileAuditTests.Run(report);
            UiAuditTests.Run(report);
            ReminderAuditTests.Run(report);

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
}
