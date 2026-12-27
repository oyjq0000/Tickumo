using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ChinaClock
{
    internal static class FileAuditTests
    {
        internal static void Run(Action<string, bool, string> check)
        {
            string dir = Path.Combine(Path.GetTempPath(), "tickumo-file-audit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                CheckHolidayEdits(dir, check);
                CheckHolidayRanges(dir, check);
                CheckBundleRestore(dir, check);
                CheckVerifiedBackups(dir, check);
                CheckSettingsSafety(dir, check);
                CheckRestoreUsesAgendaLock(dir, check);
                CheckQuickEditValidation(check);
                CheckQuickCapture(check);
                CheckQuickDateRecognition(check);
                CheckAgendaView(check);
                CheckManagerWriteValidation(check);
                CheckAnnualFeed(dir, check);
                CheckCachePublication(check);
            }
            catch (Exception ex) { check("本地文件回归", false, ex.ToString()); }
            finally
            {
                foreach (string file in Directory.GetFiles(dir)) File.Delete(file);
                Directory.Delete(dir);
            }
        }

        private static void CheckQuickEditValidation(Action<string, bool, string> check)
        {
            RequireIsolatedAgenda();
            string path = AgendaStore.FilePath;
            byte[] original = LocalDataFile.ReadOptional(path);
            try
            {
                const string kept = "2027-01-10|1:1 沟通";
                const string otherTitle = "2027-01-10|2026:总结";
                const string once = "2027-01-10|10:00 例会";
                File.WriteAllText(path, "# 保留的注释\r\n" + kept + "\r\n" + otherTitle + "\r\n" + once + "\r\n", Encoding.UTF8);
                AgendaStore.Reload();
                var day = new DateTime(2027, 1, 10);
                var baseline = AgendaStore.EditableBaseline(day);
                byte[] before = File.ReadAllBytes(path);
                string error;
                bool bareTime = !AgendaStore.Set(day, new List<string> { "1:1 沟通", "", "10:00" }, baseline, out error)
                    && error.Contains("第 3 行") && error.Contains("缺少日程内容");
                bool invalidTime = !AgendaStore.Set(day, new List<string> { "下午计划", "24:00 例会" }, baseline, out error)
                    && error.Contains("第 2 行") && error.Contains("时间无效");
                bool invalidShape = !AgendaStore.Set(day, new List<string> { "10:000 例会" }, baseline, out error)
                    && error.Contains("第 1 行");
                check("R04 快速编辑逐行拒绝只有时间及无效时间，原文件字节不变",
                    bareTime && invalidTime && invalidShape && File.ReadAllBytes(path).SequenceEqual(before), error);

                bool saves = AgendaStore.Set(day, new List<string> { "1:1 沟通", "2026:总结", "  " }, baseline, out error);
                check("R04 快速编辑保留已有冒号标题，用户清空行时确实可删除",
                    saves && File.ReadAllLines(path).SequenceEqual(new[] { "# 保留的注释", kept, otherTitle }), error);
            }
            finally
            {
                RestoreOptional(path, original);
                AgendaStore.Reload();
            }
        }

        private static void CheckQuickCapture(Action<string, bool, string> check)
        {
            RequireIsolatedAgenda();
            var zone = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
            var utc = new DateTime(2026, 12, 19, 15, 45, 42, DateTimeKind.Utc);
            var day = new DateTime(2027, 1, 10);
            var draft = QuickAgenda.Parse(day, new[] {
                "明天下午3点开会", "下周一9点交报告", "30分钟后取快递", "１５：００ 取快递：１２",
                "下星期五上午九点半 复盘", "2小时后 回电", "明天会更好", "明天 出差", "下午两点十五分验收"
            }, null, utc, zone);
            check("快记按主时区计算相对日期，纯时间沿用选中日，保留标题原文",
                draft.Error == null && draft.Items.Select(AgendaStore.BuildLine).SequenceEqual(new[] {
                    "2026-12-20|15:00 开会", "2026-12-21|09:00 交报告", "2026-12-20|00:15 取快递", "2027-01-10|15:00 取快递：１２",
                    "2026-12-25|09:30 复盘", "2026-12-20|01:45 回电", "2027-01-10|明天会更好", "2026-12-20|出差", "2027-01-10|14:15 验收"
                }), draft.Error ?? string.Join(" / ", draft.Items.Select(AgendaStore.BuildLine)));
            var invalid = new[] { "明天25点开会", "下午3点70分开会", "下周一9:60 交报告", "明天 24：00", "10分钟后", "明天上午八点半" };
            check("快记无效时间或空标题反馈所在行",
                invalid.All(s => QuickAgenda.Parse(day, new[] { "正常", "", s }, null, utc, zone).ErrorLine == 3), "");
            var numbers = QuickAgenda.Parse(day, new[] { "下午3点一对一沟通", "9点2号会议室", "半小时后还书", "三十分钟后回电" }, null, utc, zone);
            check("快记数字开头的标题不被吞掉，中文相对时间可跨午夜", numbers.Error == null &&
                numbers.Items.Select(AgendaStore.BuildLine).SequenceEqual(new[] { "2027-01-10|15:00 一对一沟通",
                    "2027-01-10|09:00 2号会议室", "2026-12-20|00:15 还书", "2026-12-20|00:15 回电" }), numbers.Error);

            string path = AgendaStore.FilePath;
            byte[] original = LocalDataFile.ReadOptional(path);
            try
            {
                const string kept = "2027-01-10|明天下午3点旧标题";
                const string existing = "2026-12-20|15:00 开会";
                const string another = "2026-12-20|另有安排";
                const string extra = "2027-01-10|同时新增";
                File.WriteAllLines(path, new[] { kept, existing, another, "2027-01-10|移动前" }, Encoding.UTF8);
                AgendaStore.Reload();
                var baseline = AgendaStore.EditableBaseline(day);
                File.AppendAllText(path, extra + "\r\n", Encoding.UTF8);
                string error;
                byte[] before = File.ReadAllBytes(path);
                var bad = QuickAgenda.Parse(day, new[] { "下周一9点交报告", "明天 25:00 喝茶" }, baseline, utc, zone);
                check("快记跨日期部分失败时全部不写入", !AgendaStore.SaveQuickEdit(day, bad, baseline, out error)
                    && error.Contains("第 2 行") && before.SequenceEqual(File.ReadAllBytes(path)), error);
                draft = QuickAgenda.Parse(day, new[] { "明天下午3点旧标题", "明天下午3点开会", "30分钟后取快递", "下周一9点交报告" }, baseline, utc, zone);
                bool saved = AgendaStore.SaveQuickEdit(day, draft, baseline, out error);
                check("快记保存预览结果并保留旧标题、目标日和并发新增，跨日去重",
                    saved && File.ReadAllLines(path).SequenceEqual(new[] { kept, existing, another, extra,
                        "2026-12-20|00:15 取快递", "2026-12-21|09:00 交报告" }), error);
            }
            finally
            {
                RestoreOptional(path, original);
                AgendaStore.Reload();
            }
        }

        private static void CheckQuickDateRecognition(Action<string, bool, string> check)
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
            var utc = new DateTime(2026, 12, 19, 15, 45, 42, DateTimeKind.Utc); // 主时区 2026-12-20（周日）23:45，选中日 2027-01-10
            var day = new DateTime(2027, 1, 10);
            var noon = QuickAgenda.Parse(day, new[] { "中午12点吃饭", "中午11点半午饭", "中午1点集合", "中午2点上课" }, null, utc, zone);
            check("快记中午只接受 11、12 点和下午 1、2 点",
                noon.Error == null && noon.Items.Select(AgendaStore.BuildLine).SequenceEqual(new[] {
                    "2027-01-10|12:00 吃饭", "2027-01-10|11:30 午饭", "2027-01-10|13:00 集合", "2027-01-10|14:00 上课" }), noon.Error);
            var night = QuickAgenda.Parse(day, new[] { "晚上12点睡觉", "凌晨12点起床" }, null, utc, zone);
            check("快记晚上 12 点归次日零点，凌晨 12 点归当天零点",
                night.Error == null && night.Items.Select(AgendaStore.BuildLine).SequenceEqual(new[] {
                    "2027-01-11|00:00 睡觉", "2027-01-10|00:00 起床" }), night.Error);
            var noonBad = new[] { "中午10点半取外卖", "中午9点开会", "中午8点跑步" };
            check("快记中午配其他小时数报错并指明中午",
                noonBad.All(s => {
                    var draft = QuickAgenda.Parse(day, new[] { "正常", "", s }, null, utc, zone);
                    return draft.ErrorLine == 3 && draft.Error != null && draft.Error.Contains("中午");
                }), "");
            var dates = QuickAgenda.Parse(day, new[] {
                "周五下午3点开会", "星期三下午4点复诊", "周六上午10点买菜", "大后天上午9点体检", "周日下午2点散步", "下周一9点交报告" }, null, utc, zone);
            check("快记认识大后天和不带下的周几，取包括今天在内最近的一天",
                dates.Error == null && dates.Items.Select(AgendaStore.BuildLine).SequenceEqual(new[] {
                    "2026-12-25|15:00 开会", "2026-12-23|16:00 复诊", "2026-12-19|10:00 买菜",
                    "2026-12-22|09:00 体检", "2026-12-20|14:00 散步", "2026-12-21|09:00 交报告" }), dates.Error);
            var allday = QuickAgenda.Parse(day, new[] { "大后天 体检", "星期三 值班" }, null, utc, zone);
            check("快记独立的日期词代表目标日的全天日程",
                allday.Error == null && allday.Items.Select(AgendaStore.BuildLine).SequenceEqual(new[] {
                    "2026-12-22|体检", "2026-12-23|值班" }), allday.Error);
            var hiddenTime = new[] { "3号下午3点交报告", "月底上午10:30 汇报", "记得下午3点开会" };
            check("快记识别不了的日期带时间时报错请改写",
                hiddenTime.All(s => {
                    var draft = QuickAgenda.Parse(day, new[] { "正常", "", s }, null, utc, zone);
                    return draft.ErrorLine == 3 && draft.Error != null && draft.Error.Contains("改写");
                }), "");
            var titles = QuickAgenda.Parse(day, new[] { "3号交报告", "明天会更好", "星期三开会", "周五开会" }, null, utc, zone);
            check("快记不带时间的普通标题仍存为所选日期的全天",
                titles.Error == null && titles.Items.Select(AgendaStore.BuildLine).SequenceEqual(new[] {
                    "2027-01-10|3号交报告", "2027-01-10|明天会更好", "2027-01-10|星期三开会", "2027-01-10|周五开会" }), titles.Error);
        }

        private static void CheckAgendaView(Action<string, bool, string> check)
        {
            var utc = new DateTime(2026, 12, 18, 23, 55, 44, DateTimeKind.Utc);
            var zone = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
            var now = TimeZoneInfo.ConvertTimeFromUtc(utc, zone);
            var day = now.Date;
            var rows = AgendaView.Sort(new[] {
                new AgendaItem { Date = day, Text = "全天" },
                new AgendaItem { Date = day, Time = "15:00", Text = "下午" },
                new AgendaItem { Date = day, Time = "9:00", Text = "本地" },
                new AgendaItem { Date = day, Time = "09:00", Text = "订阅" },
                new AgendaItem { Date = day, Time = "07:00", Text = "已过" },
                new AgendaItem { Date = day.AddDays(-1), EndDate = day, Time = "08:00", Text = "跨天" }.Copy(day),
                new AgendaItem { Date = day.AddDays(1), Time = "08:00", Text = "明天" }
            });
            var next = AgendaView.FindNext(rows, utc, zone);
            check("近期日程稳定排序，跨天续日不重复计时", rows.IndexOf(next.Item) == 1
                && string.Join(",", rows.Select(i => i.Text)) == "已过,本地,订阅,下午,全天,跨天,明天", "");
            check("详情和近期日程倒计时只标在同一时刻的第一项",
                next.Item == rows[1] && next.Count == 2 && next.CompactRemaining == "1小时5分后", next.CompactRemaining);
            check("详情倒计时整小时、省略零分钟，临近开始时显示分钟",
                AgendaView.FindNext(rows, utc.AddMinutes(5), zone).CompactRemaining == "1小时后"
                && AgendaView.FindNext(rows, utc.AddMinutes(64), zone).CompactRemaining == "1分钟后", "");
            var following = AgendaView.FindNext(rows, utc.AddMinutes(66), zone);
            check("详情在开始当分钟显示现在开始，下一分钟切换到后续日程",
                AgendaView.FindNext(rows, utc.AddMinutes(65), zone).CompactRemaining == "现在开始"
                && following.Item == rows[3] && following.CompactRemaining == "5小时59分后", "");
            var afternoon = new DateTime(2026, 12, 19, 4, 14, 12, DateTimeKind.Utc);
            check("详情仅有一项时仍按主时区显示倒计时",
                AgendaView.FindNext(new[] { rows[3] }, afternoon, zone).CompactRemaining == "2小时46分后", "");
            check("今日定时日程结束后不为全天、跨天续日或明天显示倒计时",
                AgendaView.FindNext(rows, utc.AddMinutes(426), zone) == null, "");
            var midnight = new DateTime(2026, 12, 18, 16, 0, 0, DateTimeKind.Utc);
            var late = new AgendaItem { Date = day, Time = "23:59", Text = "晚班" };
            check("近期日程支持两位小时和分钟，跨日后只计算新一天的日程",
                AgendaView.FindNext(new[] { late }, midnight, zone).CompactRemaining == "23小时59分后"
                && AgendaView.FindNext(rows, midnight.AddDays(1), zone).Item == rows[6], "");
            var fallback = new DateTime(2026, 11, 1, 8, 50, 0, DateTimeKind.Utc);
            var remote = new AgendaItem { Date = fallback.Date, Time = "01:10", ReminderStartUtc = fallback.AddMinutes(20) };
            var local = new AgendaItem { Date = fallback.Date, Time = "02:00" };
            var pacific = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
            var repeated = AgendaView.FindNext(new[] { remote, local }, fallback, pacific);
            check("近期日程在夏令时回拨时按订阅的实际开始时间定位并倒计时",
                repeated.Item == remote && repeated.CompactRemaining == "20分钟后", "");
            string tip = AgendaView.FormatTip(rows, utc, zone, 1);
            check("悬停默认隐去标题，显示并发数量和倒计时",
                tip.Contains("09:00") && tip.Contains("共 2 项") && tip.Contains("1 小时 5 分钟后") && !tip.Contains("本地")
                && !tip.Contains("订阅") && AgendaView.FormatTip(rows, utc, zone, 0) == "", tip);
            tip = AgendaView.FormatTip(rows, utc.AddMinutes(65), zone, 2);
            check("悬停标题需开启，到点仍可见，今日无后续日程不占行",
                tip.Contains("本地") && tip.Contains("现在开始") && AgendaView.FormatTip(rows, utc.AddHours(8), zone, 2) == "", tip);
        }

        private static void CheckManagerWriteValidation(Action<string, bool, string> check)
        {
            RequireIsolatedAgenda();
            string path = AgendaStore.FilePath;
            byte[] original = LocalDataFile.ReadOptional(path);
            try
            {
                const string row = "2027-01-10|例会";
                var day = new DateTime(2027, 1, 10);
                bool rejected = true;
                foreach (string title in new[] { "10:00", "10:00 发布版本" })
                {
                    File.WriteAllText(path, "# 注释\r\n" + row, Encoding.UTF8);
                    byte[] before = File.ReadAllBytes(path);
                    string err = AgendaStore.SaveManagerEdits(new List<AgendaStore.ManagerEdit>
                    {
                        new AgendaStore.ManagerEdit { Item = new AgendaItem { Date = day, Text = "同批其他日程" } },
                        new AgendaStore.ManagerEdit { OrigLine = row, Item = new AgendaItem { Date = day, Text = title } }
                    });
                    rejected &= err != null && err.Contains("标题") && File.ReadAllBytes(path).SequenceEqual(before);
                }
                check("管理器拒绝会被读成时间的全天标题，整批文件字节不变", rejected, "");

                File.WriteAllText(path, "# 注释\r\n" + row, Encoding.UTF8);
                string error = AgendaStore.SaveManagerEdits(new List<AgendaStore.ManagerEdit>
                {
                    new AgendaStore.ManagerEdit { OrigLine = row, Item = new AgendaItem { Date = day, Time = "10:00", Text = "例会" } },
                    new AgendaStore.ManagerEdit { Item = new AgendaItem { Date = day, Text = "1:1 沟通" } }
                });
                AgendaStore.Reload();
                List<AgendaItem> saved = AgendaStore.AllItems();
                check("管理器仍可保存显式提醒时间和可表示的冒号标题",
                    error == null && saved.Count == 2 && saved[0].Date == day && saved[0].Time == "10:00"
                    && saved[0].Text == "例会" && saved[1].Time == null && saved[1].Text == "1:1 沟通", error ?? "");
            }
            finally
            {
                RestoreOptional(path, original);
                AgendaStore.RecordRestore();
            }
        }

        private static void CheckHolidayEdits(string dir, Action<string, bool, string> check)
        {
            string path = Path.Combine(dir, "holidays.txt");
            const string original = "# 原配置\r\n休 2026-10-01 2026-10-03\r\n旧格式内容\r\n";
            File.WriteAllText(path, original);
            var shown = HolidayOverrides.Read(path);
            var day = new DateTime(2026, 10, 2);
            HolidayOverrides.Snapshot latest;
            bool readFailed, writeFailed;
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                readFailed = FailsWithIo(delegate { HolidayOverrides.Read(path); });
                writeFailed = FailsWithIo(delegate { HolidayOverrides.TrySet(path, shown, day, "班", out latest); });
            }
            check("A06 独占占用时节假日读写均停止", readFailed && writeFailed && File.ReadAllText(path) == original, "");

            const string external = "班 2026-10-04\r\n";
            File.AppendAllText(path, external);
            bool saved = HolidayOverrides.TrySet(path, shown, day, "班", out latest);
            check("A06 释放占用后单天改动合入最新范围配置并保留备份",
                saved && latest.Badge(day) == "班" && latest.Badge(day.AddDays(-1)) == "休"
                && latest.Badge(day.AddDays(1)) == "休" && latest.Badge(day.AddDays(2)) == "班"
                && File.ReadAllText(path).Contains("旧格式内容") && File.ReadAllText(path + ".bak") == original + external, "");
            string merged = File.ReadAllText(path);
            check("A06 目标日期已有新版本时保留文件并返回最新标记",
                !HolidayOverrides.TrySet(path, shown, day, null, out latest) && latest.Badge(day) == "班"
                && File.ReadAllText(path) == merged, "");
        }

        // 手写 holidays.txt 的长范围要生效，区域式日期写法必须被拒绝而不是猜测。
        private static void CheckHolidayRanges(string dir, Action<string, bool, string> check)
        {
            string path = Path.Combine(dir, "holidays-ranges.txt");
            File.WriteAllText(path, "休 2026-10-01 2026-12-01\r\n班 09/26\r\n休 2020-01-01 2031-01-02\r\n班 2026-09-27\r\n");
            var snap = HolidayOverrides.Read(path);
            DateTime first = new DateTime(2026, 10, 1), last = new DateTime(2026, 12, 1);
            check("J1 手动休班范围放宽到十年内均生效，斜杠等区域式日期不再被猜成日期",
                snap.Badge(first) == "休" && snap.Badge(last) == "休" && snap.Badge(new DateTime(2026, 11, 15)) == "休" &&
                snap.Badge(new DateTime(2026, 9, 26)) == null && snap.Badge(new DateTime(2026, 9, 27)) == "班" &&
                snap.Badge(new DateTime(2020, 6, 1)) == null, "");

            string badge; DateTime start, end;
            check("J1 起止颠倒和超过十年的范围仍拒绝，整十年可接受",
                !HolidayOverrides.ReadRange("休 2026-10-08 2026-10-01", out badge, out start, out end) &&
                !HolidayOverrides.ReadRange("休 2020-01-01 2031-01-02", out badge, out start, out end) &&
                HolidayOverrides.ReadRange("休 2026-01-01 2036-01-01", out badge, out start, out end), "");

            string splitPath = Path.Combine(dir, "holidays-split.txt");
            File.WriteAllText(splitPath, "休 2026-10-01 2026-12-01\r\n");
            HolidayOverrides.Snapshot latest2;
            bool saved = HolidayOverrides.TrySet(splitPath, HolidayOverrides.Read(splitPath), new DateTime(2026, 11, 5), "班", out latest2);
            var reread = HolidayOverrides.Read(splitPath);
            check("J1 单天改动仍把长范围拆成三段，写回文件可完整再解析",
                saved && latest2.Badge(new DateTime(2026, 11, 5)) == "班" &&
                latest2.Badge(new DateTime(2026, 11, 4)) == "休" && latest2.Badge(new DateTime(2026, 11, 6)) == "休" &&
                latest2.Badge(first) == "休" && latest2.Badge(last) == "休" &&
                reread.Badge(new DateTime(2026, 11, 5)) == "班", "");
        }

        private static void CheckBundleRestore(string dir, Action<string, bool, string> check)
        {
            const string bundle = "# ChinaClock 配置备份 v1\r\n[settings]\r\nUnknown=旧设置\r\nFeishuEnabled=True\r\n"
                + "CalendarSyncPausedAfterRestore=False\r\n[holidays]\r\n班 2026-10-04\r\n"
                + "[agenda]\r\n2026-10-02|新日程\r\n[draft]\r\n坏行保留\r\n";
            Dictionary<string, string> sections = ConfigBundle.Parse(bundle);
            List<string> paused = ConfigBundle.PausedSettings(sections["settings"]);
            sections["settings"] = string.Join(Environment.NewLine, paused);
            check("B01 备份结构拒绝缺少或重复配置段，保留未知字段与已有同步配置",
                ConfigBundle.Parse(bundle.Replace("[settings]", "[unknown]")) == null
                && ConfigBundle.Parse(bundle + "[settings]\r\nThemeMode=2\r\n") == null
                && sections["agenda"].Contains("[draft]")
                && paused.Contains("Unknown=旧设置") && paused.Contains("FeishuEnabled=True")
                && paused.Count(line => line.StartsWith("CalendarSyncPausedAfterRestore=", StringComparison.Ordinal)) == 1
                && paused.Contains("CalendarSyncPausedAfterRestore=True"), "");

            string settings = Path.Combine(dir, "restore-settings.ini");
            string holidays = Path.Combine(dir, "restore-holidays.txt");
            string agenda = Path.Combine(dir, "restore-agenda.txt");
            byte[] settingsBytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("ThemeMode=1\r\n")).ToArray();
            File.WriteAllBytes(settings, settingsBytes);
            File.WriteAllText(holidays, "休 2026-10-03");
            File.WriteAllText(agenda, "2026-10-01|旧日程");
            bool blocked = false;
            // Allow snapshot reads and temp staging, but deny replacing the second destination.
            using (new FileStream(holidays, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try { ConfigBundle.ReplaceBundleFiles(sections, settings, holidays, agenda); }
                catch (IOException ex) { blocked = ex.Message.Contains("无法替换 restore-holidays.txt"); }
            }
            check("B01 事务后段文件不可替换时逐字节回滚前段，其他文件不变",
                blocked && File.ReadAllBytes(settings).SequenceEqual(settingsBytes) && File.ReadAllText(holidays) == "休 2026-10-03"
                && File.ReadAllText(agenda) == "2026-10-01|旧日程", "");
            ConfigBundle.ReplaceBundleFiles(sections, settings, holidays, agenda);
            check("B01 释放占用后可还原三个文件并持久化同步暂停",
                File.ReadAllText(settings).Contains("CalendarSyncPausedAfterRestore=True")
                && File.ReadAllText(holidays).Contains("班 2026-10-04") && File.ReadAllText(agenda).Contains("坏行保留"), "");
        }

        private static void CheckVerifiedBackups(string dir, Action<string, bool, string> check)
        {
            RequireIsolatedAgenda();
            string path = Path.Combine(dir, "checked-backup.txt");
            var sections = new Dictionary<string, string>
            {
                { "settings", "ThemeMode=2\r\n" }, { "holidays", "" }, { "agenda", "2027-01-10|航班 🛫\r\n[end]\r\n" }
            };
            string versionTwo = ConfigBundle.FormatBundle(sections);
            Dictionary<string, string> parsed = ConfigBundle.Parse(versionTwo);
            int holidays = versionTwo.IndexOf("[holidays]", StringComparison.Ordinal);
            int agenda = versionTwo.IndexOf("[agenda]", StringComparison.Ordinal);
            int endMarker = versionTwo.LastIndexOf("[end]", StringComparison.Ordinal);
            check("R06 新备份保真回读，拒绝截断、缺段、长度异常及同长度内容篡改",
                parsed != null && sections.All(pair => parsed[pair.Key] == pair.Value)
                && ConfigBundle.Parse(versionTwo.Substring(0, endMarker)) == null
                && ConfigBundle.Parse(versionTwo.Substring(0, agenda) + "[agenda]\n") == null
                && ConfigBundle.Parse(versionTwo.Remove(holidays, agenda - holidays)) == null
                && ConfigBundle.Parse(versionTwo.Replace("[holidays] 0", "[holidays] 1")) == null
                && ConfigBundle.Parse(versionTwo.Replace("航班", "出发")) == null, "");

            string agendaFile = AgendaStore.FilePath, settingsFile = Settings.FilePath, holidaysFile = CalendarData.OverrideFilePath;
            byte[] oldAgenda = LocalDataFile.ReadOptional(agendaFile);
            byte[] oldSettings = LocalDataFile.ReadOptional(settingsFile);
            byte[] oldHolidays = LocalDataFile.ReadOptional(holidaysFile);
            bool oldPause = Settings.CalendarSyncPausedAfterRestore;
            int oldTheme = Settings.ThemeMode;
            try
            {
                File.WriteAllText(agendaFile, "2027-01-10|原有日程\r\n坏行\r\n", Encoding.UTF8);
                File.WriteAllText(settingsFile, "ThemeMode=1\r\n", Encoding.UTF8);
                File.WriteAllText(holidaysFile, "休 2027-01-10\r\n");
                File.WriteAllText(path, "上一版备份");
                byte[] oldBackup = File.ReadAllBytes(path);
                bool blocked;
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    blocked = FailsWithIo(delegate { ConfigBundle.Export(path); });
                bool preserved = File.ReadAllBytes(path).SequenceEqual(oldBackup);
                ConfigBundle.Export(path);
                var exported = ConfigBundle.Preview(path);
                check("R06 原备份无法替换时逐字节保留，释放后原子导出通过校验",
                    blocked && preserved && exported.Summary.Contains("分段校验通过")
                    && exported.Summary.Contains("日程有 1 条有效记录、1 条异常记录"), "");

                const string legacyPrefix = "# ChinaClock 配置备份 v1\r\n[settings]\r\nThemeMode=2\r\n";
                File.WriteAllText(path, legacyPrefix);
                bool omission = ConfigBundle.Preview(path).Summary.Contains("日程未包含，保留当前文件");
                File.WriteAllText(path, legacyPrefix + "[holidays]\r\n班 2027-01-10\r\n坏条目\r\n[agenda]\r\n");
                var legacy = ConfigBundle.Preview(path);
                check("R06 旧备份保留分段兼容，显示有效和异常条数及空日程确认",
                    omission && legacy.ClearsAgenda && legacy.Summary.Contains("旧版备份")
                    && legacy.Summary.Contains("节假日有 1 条有效记录、1 条异常记录")
                    && legacy.Summary.Contains("日程有 0 条有效记录、0 条异常记录"), "");

                sections["agenda"] = "";
                File.WriteAllText(path, ConfigBundle.FormatBundle(sections));
                ConfigBundle.ImportPreview blank = ConfigBundle.Preview(path);
                byte[] before = File.ReadAllBytes(agendaFile);
                byte[] beforeSettings = File.ReadAllBytes(settingsFile);
                bool refused = false;
                try { ConfigBundle.Import(blank, false); }
                catch (InvalidOperationException) { refused = true; }
                bool unchanged = File.ReadAllBytes(agendaFile).SequenceEqual(before) && File.ReadAllBytes(settingsFile).SequenceEqual(beforeSettings);
                File.AppendAllText(agendaFile, "2027-01-11|确认间的新日程\r\n");
                byte[] newest = File.ReadAllBytes(agendaFile);
                bool stale = FailsWithIo(delegate { ConfigBundle.Import(blank, true); });
                bool held = File.ReadAllBytes(agendaFile).SequenceEqual(newest) && File.ReadAllBytes(settingsFile).SequenceEqual(beforeSettings);
                foreach (string target in new[] { settingsFile, holidaysFile })
                {
                    var pending = ConfigBundle.Preview(path);
                    byte[] saved = File.ReadAllBytes(target);
                    File.AppendAllText(target, "# 确认期间的改动\r\n");
                    byte[] edited = File.ReadAllBytes(target);
                    check("预览后外部修改 " + Path.GetFileName(target) + " 时拒绝整批还原",
                        FailsWithIo(delegate { ConfigBundle.Import(pending, true); }) &&
                        File.ReadAllBytes(target).SequenceEqual(edited) && File.ReadAllBytes(agendaFile).SequenceEqual(newest), "");
                    File.WriteAllBytes(target, saved);
                }
                blank = ConfigBundle.Preview(path);
                string recovery = ConfigBundle.Import(blank, true);
                check("R06 正常空段需要专门确认，过时确认不能清除新日程，已确认时逐字节保留恢复副本",
                    blank.ClearsAgenda && refused && unchanged && stale && held && File.ReadAllBytes(agendaFile).Length == 0
                    && recovery != null && File.ReadAllBytes(recovery).SequenceEqual(newest)
                    && CalendarSync.WritesPaused && File.ReadAllText(settingsFile).Contains("CalendarSyncPausedAfterRestore=True"), "");
                if (recovery != null) File.Delete(recovery);
            }
            finally
            {
                RestoreOptional(agendaFile, oldAgenda);
                RestoreOptional(settingsFile, oldSettings);
                RestoreOptional(holidaysFile, oldHolidays);
                Settings.Load();
                Settings.CalendarSyncPausedAfterRestore = oldPause;
                Settings.ThemeMode = oldTheme;
                AgendaStore.Reload();
            }
        }

        private static void CheckSettingsSafety(string dir, Action<string, bool, string> check)
        {
            RequireIsolatedAgenda();
            string ini = Settings.FilePath, backup = Path.Combine(dir, "settings-safety.txt");
            byte[] previous = LocalDataFile.ReadOptional(ini);
            try
            {
                File.WriteAllText(ini, "MainTzId=UTC\r\nFeishuAppId=fixture\r\n", Encoding.UTF8);
                byte[] original = File.ReadAllBytes(ini);
                using (File.Open(ini, FileMode.Open, FileAccess.Read, FileShare.None)) Settings.Load();
                Settings.PanelPosition = new System.Drawing.Point(10, 20);
                Settings.Save();
                check("设置临时不可读后禁止覆盖，连续自动保存只提示一次",
                    !Settings.TrySave() && original.SequenceEqual(File.ReadAllBytes(ini))
                    && Settings.TakePersistenceWarning() != null && Settings.TakePersistenceWarning() == null, "");

                Settings.Load();
                Settings.ReminderHistoryEnabled = true;
                bool saved = Settings.TrySave();
                Settings.Load();
                check("重新载入可保存并保留飞书账号和用户主动开启的提醒历史",
                    saved && Settings.MainTzId == "UTC" && Settings.FeishuAppId == "fixture" && Settings.ReminderHistoryEnabled, "");

                File.AppendAllText(ini, "ThemeMode=2\r\n");
                byte[] edited = File.ReadAllBytes(ini);
                check("加载后遭外部修改的设置不被旧内存覆盖",
                    !Settings.TrySave() && edited.SequenceEqual(File.ReadAllBytes(ini)) && Settings.TakePersistenceWarning() != null, "");

                byte[] invalid = { 0xef, 0xbb, 0xbf, 0xff };
                File.WriteAllBytes(ini, invalid);
                Settings.Load();
                check("带 BOM 的异常编码设置保持原字节", !Settings.TrySave() && invalid.SequenceEqual(File.ReadAllBytes(ini)), "");

                File.WriteAllText(backup, "# ChinaClock 配置备份 v1\r\n[settings]\r\nThemeMode=1\r\n");
                Settings.MainTzId = "UTC";
                Settings.MainTzFollowSystem = true;
                ConfigBundle.Import(ConfigBundle.Preview(backup), false);
                bool defaults = Settings.MainTzId == "China Standard Time" && !Settings.MainTzFollowSystem
                    && !Settings.ReminderHistoryEnabled && Settings.ThemeMode == 1 && Settings.FeishuAppId == "";
                Settings.MainTzId = "Tokyo Standard Time";
                ConfigBundle.Import(ConfigBundle.Preview(backup), false);
                defaults &= Settings.MainTzId == "China Standard Time" && Settings.TrySave();
                Settings.Load();
                check("同一备份缺少的字段统一取默认值，导入后可继续保存且重读一致",
                    defaults && Settings.MainTzId == "China Standard Time" && Settings.ThemeMode == 1
                    && Settings.CalendarSyncPausedAfterRestore && !Settings.ReminderHistoryEnabled, "");

                Settings.FeishuLastError = "permission\r\n缺少 API 权限\nMainTzId=UTC\nBearer test-only";
                Settings.FeishuLastErrorKind = "Permission";
                bool errorSaved = Settings.TrySave();
                ConfigBundle.Export(backup);
                string safe = ConfigBundle.Preview(backup).Sections["settings"];
                check("飞书权限错误使用单行摘要，备份可读且不含响应或伪造的设置键",
                    errorSaved && safe.Contains("FeishuLastError=飞书应用缺少 API 权限。")
                    && !safe.Contains("MainTzId=UTC") && !safe.Contains("test-only"), "");

                string old = "MainTzId=UTC\r\nFeishuLastSync=\r\nFeishuLastError=permission\n"
                    + "缺少 API 权限：开发者后台 → 权限管理，开通权限清单后重试\nMainTzId=Tokyo Standard Time\n"
                    + "FeishuLastErrorAt=2026-01-01 12:00\r\nFeishuLastErrorKind=Permission\r\n";
                File.WriteAllText(ini, old, Encoding.UTF8);
                byte[] before = File.ReadAllBytes(ini);
                Settings.Load();
                ConfigBundle.Export(backup);
                bool exported = !ConfigBundle.Preview(backup).Sections["settings"].Contains("Tokyo")
                    && before.SequenceEqual(File.ReadAllBytes(ini));
                bool migrated = Settings.TrySave();
                string[] preserved = Directory.GetFiles(Path.GetDirectoryName(ini), "settings.ini.before-error-migration-*.bak");
                check("历史详情迁移不执行续行中的配置，导出不动源文件，首次保存保留原件",
                    exported && migrated && Settings.MainTzId == "UTC"
                    && preserved.Any(path => before.SequenceEqual(File.ReadAllBytes(path))), "");

                string framed = ConfigBundle.FormatBundle(new Dictionary<string, string>
                    { { "settings", old }, { "holidays", "" }, { "agenda", "" } });
                File.WriteAllText(backup, framed);
                ConfigBundle.ImportPreview preview = ConfigBundle.Preview(backup);
                check("旧版权限错误备份通过完整性校验后方可迁移，保留原备份",
                    preview.Summary.Contains("单行摘要") && !preview.Sections["settings"].Contains("Tokyo")
                    && File.ReadAllText(backup) == framed && ConfigBundle.Parse(framed.Replace("Tokyo", "TOKYO")) == null, "");

                File.WriteAllText(ini, old + "无效设置行\r\n");
                Settings.Load();
                bool failed = false;
                try { ConfigBundle.Export(backup); }
                catch (InvalidDataException) { failed = true; }
                check("其他异常设置仍阻止写入和导出，既有备份不被覆盖",
                    failed && !Settings.TrySave() && File.ReadAllText(backup) == framed, "");

                File.WriteAllText(ini, "Accent=#4472C4\r\n");
                Settings.Load();
                string migratedAccent = Settings.Accent;
                bool accentSaved = Settings.TrySave();
                string accentFile = File.ReadAllText(ini, Encoding.UTF8);
                File.WriteAllText(ini, "Accent=#4472C4\r\nAccentDefaultVersion=2\r\n");
                Settings.Load();
                string chosenAccent = Settings.Accent;
                File.WriteAllText(ini, "Accent=#C94F4F\r\n");
                Settings.Load();
                string customAccent = Settings.Accent;
                File.WriteAllText(ini, "");
                Settings.Load();
                check("旧版默认蓝首次载入换为橙色默认并记录新默认，之后选回蓝色或自定义颜色保持不变",
                    migratedAccent == Settings.DefaultAccent && accentSaved
                    && accentFile.Contains("Accent=" + Settings.DefaultAccent + "\r\nAccentDefaultVersion=2\r\n")
                    && chosenAccent == "#4472C4" && customAccent == "#C94F4F" && Settings.Accent == Settings.DefaultAccent, "");
            }
            finally
            {
                RestoreOptional(ini, previous);
                Settings.Load();
            }
        }

        private static void RequireIsolatedAgenda()
        {
            if (!AgendaFileLock.Name.StartsWith("Local\\ChinaClock_AgendaFile_Test_", StringComparison.Ordinal))
                throw new InvalidOperationException("文件回归必须在隔离数据和互斥体中运行。");
        }

        private static void RestoreOptional(string path, byte[] original)
        {
            if (original == null) File.Delete(path);
            else File.WriteAllBytes(path, original);
        }

        private static void CheckAnnualFeed(string dir, Action<string, bool, string> check)
        {
            string path = Path.Combine(dir, "holidays-cache.txt");
            File.WriteAllLines(path, new[] { "2026-09-26|休|当年旧标记", "2027-01-01|休|次年缓存" });
            string newYear = "{\"year\":2026,\"days\":[{\"date\":\"2026-09-25\",\"isOffDay\":false,\"name\":\"当年新标记\"}]}";
            string truncated = "{\"year\":2027,\"days\":[{\"name\":\"不应覆盖\",\"date\":\"2027-01-01\",\"isOffDay\":false}";
            HolidayFeed.Snapshot merged = HolidayFeed.UpdateCache(path, 2026, year =>
                year == 2026 ? new[] { newYear } : new[] { null, truncated });
            DateTime retained = new DateTime(2027, 1, 1);
            check("B11 仅一年度下载成功时更新该年并保留另一年角标和名称",
                merged != null && merged.Badges.Count == 2 && merged.UpdatedYears.SequenceEqual(new[] { 2026 })
                && merged.Badges[retained] == "休" && merged.Names[retained] == "次年缓存"
                && File.ReadAllText(path).Contains("2026-09-25|班|当年新标记")
                && !File.ReadAllText(path).Contains("当年旧标记"), "");
        }

        private static void CheckRestoreUsesAgendaLock(string dir, Action<string, bool, string> check)
        {
            RequireIsolatedAgenda();
            string path = Path.Combine(dir, "competing-restore.txt");
            File.WriteAllText(path, "# ChinaClock 配置备份 v1\r\n[settings]\r\nThemeMode=2\r\n"
                + "[agenda]\r\n2027-01-01|等待取得日程锁\r\n");
            byte[] oldSettings = LocalDataFile.ReadOptional(Settings.FilePath);
            byte[] oldAgenda = LocalDataFile.ReadOptional(AgendaStore.FilePath);
            using (var ready = new ManualResetEventSlim())
            using (var finish = new ManualResetEventSlim())
            {
                bool held = false;
                var writer = new Thread(delegate()
                {
                    using (AgendaStore.TryAcquireFileLock(out held))
                    {
                        ready.Set();
                        if (held) finish.Wait(10000);
                    }
                });
                writer.IsBackground = true;
                writer.Start();
                try
                {
                    bool competingWriter = ready.Wait(5000) && held;
                    bool blocked = competingWriter && FailsWithIo(delegate { ConfigBundle.Import(ConfigBundle.Preview(path), false); });
                    LocalDataFile.VerifyOriginal(Settings.FilePath, oldSettings);
                    LocalDataFile.VerifyOriginal(AgendaStore.FilePath, oldAgenda);
                    check("B01 导入与日程写入方共用互斥体，占用期间两个文件均未改动", blocked, "");
                }
                finally
                {
                    finish.Set();
                    writer.Join();
                }
            }
        }

        private static void CheckCachePublication(Action<string, bool, string> check)
        {
            var day = new DateTime(2026, 2, 16);
            Exception failure = null;
            var writer = new Thread(delegate()
            {
                try
                {
                    for (int i = 0; i < 160; i++)
                    {
                        string badge = i % 2 == 0 ? "休" : "班";
                        CalendarData.SetOnlineData(new Dictionary<DateTime, string> { { day, badge } },
                            new Dictionary<DateTime, string> { { day, "快照" } });
                    }
                }
                catch (Exception ex) { failure = ex; }
            });
            writer.IsBackground = true;
            writer.Start();
            try
            {
                for (int i = 0; i < 160; i++)
                {
                    CalendarData.DayInfo row = CalendarData.Get(day.AddDays(i % 7));
                    CalendarData.BadgeReason(day, row.Badge, row.Festival);
                }
                bool joined = writer.Join(5000);
                check("B11 UI 日期缓存与假日后台发布并发完成", joined && failure == null, failure == null ? "" : failure.Message);
            }
            finally { CalendarData.SetOnlineData(null, null); }
        }

        private static bool FailsWithIo(Action operation)
        {
            try { operation(); return false; }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
        }
    }
}
