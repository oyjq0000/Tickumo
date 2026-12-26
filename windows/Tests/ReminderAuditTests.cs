using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ChinaClock
{
    internal static class ReminderAuditTests
    {
        internal static ReminderSchedule Schedule(List<string> notices)
        {
            return new ReminderSchedule(AgendaStore.ReadReminderOccurrences, AgendaStore.AdvanceDue,
                (title, text) => notices.Add(text));
        }

        internal static void Run(Action<string, bool, string> check)
        {
            byte[] original = LocalDataFile.ReadOptional(AgendaStore.FilePath);
            try
            {
                RealSaves(check);
                TomorrowAndAdvance(check);
                WidgetRules(check);
                PersistentNotices(check);
                StorageAndTimeBoundaries(check);
            }
            finally
            {
                if (original == null) File.Delete(AgendaStore.FilePath);
                else File.WriteAllBytes(AgendaStore.FilePath, original);
                AgendaStore.RecordRestore();
            }
        }

        private static void StorageAndTimeBoundaries(Action<string, bool, string> check)
        {
            DateTime day = new DateTime(2027, 1, 20, 0, 0, 0, DateTimeKind.Utc);
            const string bad = "提前 ３ 2027-01-21|保留原文", first = "2027-01-20|09:00 例会", second = "2027-01-20|其他";
            WriteAgenda("# 注释", "", bad, "2027-01-20|99:99 无效", first);
            var reminders = AgendaStore.ReadReminderOccurrences(day);
            check("坏行跳过且不影响其他定时日程", reminders != null && reminders.Count == 1 &&
                reminders[0].Text == "例会" && AgendaStore.LoadError == null &&
                AgendaStore.RowWarning != null && AgendaStore.RowWarning.Contains("第 3 行") &&
                AgendaStore.ParseLine("2027-01-20|23:60 越界") == null && AgendaStore.ParseLine("2027-01-20|24:00 越界") == null, "");
            byte[] contents = File.ReadAllBytes(AgendaStore.FilePath);
            string result = AgendaStore.SaveManagerEdits(new List<AgendaStore.ManagerEdit> {
                new AgendaStore.ManagerEdit { Item = AgendaStore.ParseLine(second) }
            });
            check("新增时保留无法解析的行并将完整原件存入备份", result == null &&
                File.ReadAllLines(AgendaStore.FilePath).Contains(bad) &&
                contents.SequenceEqual(File.ReadAllBytes(AgendaStore.FilePath + ".bak")), result ?? "");

            var stale = AgendaSyncSnapshot.Read();
            WriteAgenda(first);
            bool refused = false;
            try { stale.ReplaceLines(new List<string> { second }); }
            catch (IOException) { refused = true; }
            check("替换前发现外部编辑时不覆盖", refused && File.ReadAllLines(AgendaStore.FilePath).SequenceEqual(new[] { first }), "");

            byte[] noBom = System.Text.Encoding.Unicode.GetBytes("2027-01-20|preserve");
            File.WriteAllBytes(AgendaStore.FilePath, noBom);
            AgendaStore.Reload();
            bool unreadable = AgendaStore.ReadReminderOccurrences(day) == null && AgendaStore.LoadError != null;
            result = AgendaStore.SaveManagerEdits(new List<AgendaStore.ManagerEdit> {
                new AgendaStore.ManagerEdit { Item = AgendaStore.ParseLine(second) }
            });
            check("拒绝改写无 BOM 的 UTF-16 日程，快记与解析拒绝空字符", unreadable && result != null &&
                noBom.SequenceEqual(File.ReadAllBytes(AgendaStore.FilePath)) &&
                AgendaStore.ParseLine("2027-01-20|空\0字符") == null &&
                QuickAgenda.Parse(day, new[] { "空\0字符" }, null, day, TimeZoneInfo.Utc).Error != null, "");
            WriteAgenda(first);

            var saved = AgendaStore._confirmManagerConflict;
            bool confirmed = false;
            try
            {
                AgendaStore._confirmManagerConflict = conflicts =>
                {
                    confirmed = conflicts.SequenceEqual(new[] { second });
                    WriteAgenda("2027-01-20|已被其他程序更改");
                    return true;
                };
                result = AgendaStore.SaveManagerEdits(new List<AgendaStore.ManagerEdit> {
                    new AgendaStore.ManagerEdit { OrigLine = second, Item = AgendaStore.ParseLine("2027-01-20|新标题") },
                    new AgendaStore.ManagerEdit { OrigLine = first, Item = AgendaStore.ParseLine("2027-01-20|新会议") }
                });
                check("确认期间出现额外冲突时整次取消", confirmed && result != null &&
                    File.ReadAllLines(AgendaStore.FilePath).SequenceEqual(new[] { "2027-01-20|已被其他程序更改" }), result ?? "");
            }
            finally { AgendaStore._confirmManagerConflict = saved; }

            DateTime next;
            check("腊月三十连续缺失四年后仍可找到下一次", AgendaStore.TryNextLunarOccurrence(
                new DateTime(2025, 2, 1), 12, 30, out next) && next == new DateTime(2030, 2, 2), "");
            var pacific = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
            var utc = new DateTime(2026, 11, 1, 8, 45, 0, DateTimeKind.Utc);
            var rollback = QuickAgenda.Parse(utc.Date, new[] { "30分钟后取快递" }, null, utc, pacific);
            var overlapFirst = QuickAgenda.Parse(utc.Date, new[] { "30分钟后取快递" }, null, utc.AddHours(-1), pacific);
            var spring = new DateTime(2026, 3, 8, 9, 45, 0, DateTimeKind.Utc);
            var jump = QuickAgenda.Parse(spring.Date, new[] { "30分钟后取快递" }, null, spring, pacific);
            check("快记明确拒绝回拨第二次时刻，保留首次时刻与春季跳时", rollback.Error != null &&
                rollback.Error.Contains("回拨") && rollback.Items.Count == 0 &&
                overlapFirst.Items.Single().Time == "01:15" && jump.Items.Single().Time == "03:15", "");
            var noon = QuickAgenda.Parse(utc.Date, new[] { "中午10点半取外卖" }, null, utc, pacific);
            var hidden = QuickAgenda.Parse(utc.Date, new[] { "3号下午3点交报告" }, null, utc, pacific);
            check("快记中午错误小时数和行内隐藏时间都报错且不产生条目",
                noon.Error != null && noon.Error.Contains("中午") && noon.Items.Count == 0 &&
                hidden.Error != null && hidden.Error.Contains("改写") && hidden.Items.Count == 0, "");
            check("盘符根目录保留分隔符", Path.Combine(AgendaStore.NormalizeDir(@"D:\"), "agenda.txt") == @"D:\agenda.txt", "");
        }

        private static void PersistentNotices(Action<string, bool, string> check)
        {
            string path = Path.Combine(AgendaStore.DataDir, "test-alert-" + Guid.NewGuid().ToString("N") + ".tsv");
            var batch = new List<ReminderNotice>();
            Func<ReminderSchedule> restart = () => new ReminderSchedule(new ReminderJournal(path), batch.AddRange);
            DateTime at = new DateTime(2027, 1, 20, 9, 30, 0, DateTimeKind.Utc);
            var zone = TimeZoneInfo.Utc;
            try
            {
                const string first = "2027-01-20|09:30 甲会议", second = "2027-01-20|09:30 乙会议";
                WriteAgenda(first, second);
                var scheduler = restart();
                scheduler.Check(at.AddMinutes(-1), zone, 0);
                bool quiet = batch.Count == 0;
                scheduler.Check(at, zone, 0);
                scheduler.Check(at.AddMinutes(1), zone, 0);
                check("P0 同一时刻两项独立送达，状态不含日程标题", quiet && batch.Count == 2 &&
                    batch[0].Id != batch[1].Id && !File.ReadAllText(path).Contains("会议"), "");
                var old = batch.ToArray();
                batch.Clear();
                scheduler = restart();
                scheduler.Check(at.AddMinutes(2), zone, 0);
                check("P0 09:30 已发，09:32 重启不重复", batch.Count == 0, "");
                scheduler.Journal.Snooze(old.Take(1), at);
                scheduler = restart();
                scheduler.Check(at.AddMinutes(4), zone, 0);
                quiet = batch.Count == 0;
                scheduler.Check(at.AddMinutes(5), zone, 0);
                restart().Check(at.AddMinutes(6), zone, 0);
                check("P0 只推迟甲，重启后仅甲到期一次", quiet && batch.Count == 1 &&
                    batch[0].Id == old[0].Id && batch[0].Title == "稍后提醒", "");
                scheduler.Journal.Snooze(old, at.AddMinutes(6));
                WriteAgenda("2027-01-20|10:30 甲会议");
                batch.Clear();
                scheduler = restart();
                scheduler.Check(at.AddMinutes(12), zone, 0);
                quiet = batch.Count == 0;
                scheduler.Check(at.AddHours(1), zone, 0);
                check("P0 推迟后改期与删除，原两条不补报，新时间生效", quiet && batch.Count == 1 &&
                    batch[0].Text == "甲会议" && batch[0].Title == "日程提醒", "");
                scheduler.Journal.Snooze(batch, at.AddHours(1));
                batch.Clear();
                scheduler.Check(at.AddHours(1).AddMinutes(4).AddSeconds(58), zone, 0);
                scheduler.Check(at.AddHours(1).AddMinutes(5).AddSeconds(2), zone, 0);
                check("P0 同分钟比对延后期限", batch.Count == 1 && batch[0].Title == "稍后提醒", "");
                WriteAgenda("每天 2027-01-20|23:59 晚报", "2027-01-21|00:01 通话");
                batch.Clear();
                DateTime midnight = at.Date.AddDays(1);
                scheduler.Check(midnight.AddMinutes(-1), zone, 0);
                scheduler.Journal.Snooze(batch, midnight.AddMinutes(-1));
                batch.Clear();
                scheduler = restart();
                scheduler.Check(midnight.AddMinutes(6), zone, 0);
                restart().Check(midnight.AddMinutes(7), zone, 0);
                check("P0 跨午夜重启，补发推迟与错过的两项且各一次", batch.Count == 2 &&
                    batch.Any(n => n.Text == "晚报" && n.Title == "稍后提醒") && batch.Any(n => n.Text == "通话"), "");
                batch.Clear();
                scheduler.Check(midnight.AddHours(23).AddMinutes(59), zone, 0);
                check("P0 每日重复按发生日独立去重", batch.Count == 1 && batch[0].Text == "晚报", "");
                WriteAgenda("2027-01-22|全天", "提前 2 2027-01-24|到期");
                batch.Clear();
                scheduler = restart();
                scheduler.Check(midnight.AddDays(1).AddHours(8), zone, 0);
                restart().Check(midnight.AddDays(1).AddHours(9), zone, 0);
                check("P0 全天和提前按天提醒均跨进程去重", batch.Count == 2 && batch.Any(n => n.AllDay), "");
                WriteAgenda(first);
                var stale = new List<AgendaStore.ManagerEdit> { new AgendaStore.ManagerEdit
                    { OrigLine = second, Item = AgendaStore.ParseLine("2027-01-20|09:45 改动") } };
                check("P1 快捷编辑不覆盖外部变更，不追加冲突副本", AgendaStore.SaveManagerEdits(stale, true) != null &&
                    File.ReadAllLines(AgendaStore.FilePath).SequenceEqual(new[] { first }), "");
            }
            finally { LocalDataFile.DeleteTemp(path); }
        }

        private static void WidgetRules(Action<string, bool, string> check)
        {
            DateTime day = new DateTime(2027, 1, 20, 0, 0, 0, DateTimeKind.Utc);
            const string repeat = "分钟 15 每周 2027-01-20|00:10 周报";
            const string single = "分钟 0 2027-01-20|00:05 准时";
            const string job = "工作日 2027-01-20|08:30 上班";
            const string ordinary = "2027-01-20|09:30 评审";
            WriteAgenda(repeat, single, job, ordinary);
            var rules = AgendaStore.AllItems();
            check("快记规则规范行往返，重复项和分钟提醒不被普通编辑覆盖",
                rules.Count == 4 && rules[0].Build() == repeat && rules[1].Build() == single &&
                AgendaStore.ForEditable(day).SequenceEqual(new[] { "09:30 评审" }) &&
                !AgendaStore.OccursOn(rules[0], day.AddDays(-7)) && AgendaStore.OccursOn(rules[0], day.AddDays(7)) &&
                !AgendaStore.OccursOn(rules[0], day.AddDays(1)), "");
            check("工作日重复依据休班标记", Enumerable.Range(0, 40).All(i => AgendaStore.OccursOn(rules[2], day.AddDays(i))
                == (CalendarData.Get(day.AddDays(i)).Badge != "休")), "");
            var plan = CalendarReconciler.Reconcile(new List<string> { repeat, job, single, ordinary },
                new List<CalendarReconciler.RemoteEvent>(), new Dictionary<string, string>());
            check("本地规则不会作为单次日程推送", plan.CreateLines.SequenceEqual(new[] { ordinary }), "");
            var noises = new List<string>();
            var scheduler = Schedule(noises);
            scheduler.Check(day.AddMinutes(-6), TimeZoneInfo.Utc, 0);
            bool quiet = noises.Count == 0;
            scheduler.Check(day.AddMinutes(-5), TimeZoneInfo.Utc, 0);
            scheduler.Check(day.AddMinutes(1), TimeZoneInfo.Utc, 30);
            bool early = noises.SequenceEqual(new[] { "00:10 周报" });
            scheduler.Check(day.AddMinutes(5), TimeZoneInfo.Utc, 30);
            check("跨午夜提前 15 分钟及准时规则覆盖全局设置且不重发",
                quiet && early && noises.SequenceEqual(new[] { "00:10 周报", "准时" }), string.Join(", ", noises));
            check("月历预览默认隐藏标题，可显式开启，且不超过三条",
                !DesktopWidgetForm.PreviewText(day, false).Contains("周报") &&
                DesktopWidgetForm.PreviewText(day, true).Contains("周报") &&
                DesktopWidgetForm.PreviewText(day, true).Contains("另有 1 项"), "");
            check("时间冲突识别现有日程及同批输入",
                AgendaEditor.HasConflict(new[] { AgendaStore.ParseLine("2027-01-20|09:30 新会议") }) &&
                AgendaEditor.HasConflict(new[] { AgendaStore.ParseLine("2027-01-20|15:00 A"), AgendaStore.ParseLine("2027-01-20|15:00 B") }), "");
            var saved = Settings.Widgets;
            try
            {
                Settings.Widgets = new WidgetSettings();
                Settings.Widgets.Target = WidgetCountdown.Key(rules[3]);
                var move = new AgendaStore.ManagerEdit { OrigLine = ordinary, Item = AgendaStore.ParseLine("2027-01-23|16:30 复盘") };
                var error = AgendaStore.SaveManagerEdits(new List<AgendaStore.ManagerEdit> { move });
                var pinned = WidgetCountdown.Resolve(day, Settings.Widgets.Target);
                check("管理器改期与改名后固定目标跟随", error == null && pinned != null && pinned.Day == day.AddDays(3) &&
                    pinned.Title == "复盘", error ?? "");
                AgendaStore.Set(day.AddDays(3), new List<string> { "17:00 第二次复盘" }, AgendaStore.EditableBaseline(day.AddDays(3)));
                var renamed = WidgetCountdown.Resolve(day, Settings.Widgets.Target);
                check("详情编辑单行后固定目标保留，其他规则不丢失", renamed != null && renamed.Title == "第二次复盘" &&
                    AgendaStore.AllItems().Count == 4, "");
            }
            finally { Settings.Widgets = saved; }
        }

        private static void RealSaves(Action<string, bool, string> check)
        {
            var day = new DateTime(2027, 1, 20, 0, 0, 0, DateTimeKind.Utc);
            const string old = "2027-01-20|10:30 原时间";
            const string deleted = "2027-01-20|12:00 删除";
            WriteAgenda(old, deleted);
            var notices = new List<string>();
            ReminderSchedule schedule = Schedule(notices);
            schedule.Check(day.AddHours(9), TimeZoneInfo.Utc, 0);
            long before = AgendaStore.Revision;
            bool added = AgendaStore.Set(day, new List<string> { "10:30 原时间", "12:00 删除", "10:00 新建" },
                AgendaStore.EditableBaseline(day));
            bool selfWriteSeen = added && AgendaStore.Revision > before && !AgendaStore.CheckExternalChange();
            schedule.Check(day.AddHours(10), TimeZoneInfo.Utc, 0);
            schedule.Check(day.AddHours(10).AddSeconds(20), TimeZoneInfo.Utc, 0);
            long afterAdd = AgendaStore.Revision;
            bool keptWithoutWriting = AgendaStore.Set(day, new List<string> { "10:30 原时间", "12:00 删除", "10:00 新建" },
                AgendaStore.EditableBaseline(day)) && AgendaStore.Revision == afterAdd;
            check("R02 快速编辑新建后按时提醒一次，原样保存不递增版本",
                selfWriteSeen && keptWithoutWriting && notices.SequenceEqual(new[] { "新建" }), string.Join(", ", notices));

            string error = AgendaStore.SaveManagerEdits(new List<AgendaStore.ManagerEdit>
            {
                new AgendaStore.ManagerEdit { OrigLine = old, Item = AgendaStore.ParseLine("2027-01-20|11:00 改时") },
                new AgendaStore.ManagerEdit { OrigLine = deleted }
            });
            bool managerWritten = error == null && AgendaStore.Revision > afterAdd && !AgendaStore.CheckExternalChange();
            schedule.Check(day.AddHours(10.5), TimeZoneInfo.Utc, 0);
            schedule.Check(day.AddHours(11), TimeZoneInfo.Utc, 0);
            schedule.Check(day.AddHours(12), TimeZoneInfo.Utc, 0);
            check("R02 管理器真实改时和删除刷新缓存，旧时间与已删日程不再提醒",
                managerWritten && notices.SequenceEqual(new[] { "新建", "改时" }), error ?? string.Join(", ", notices));

            WriteAgenda("2027-01-20|09:00 手输日程");
            notices.Clear();
            schedule = Schedule(notices);
            schedule.Check(day.AddHours(9), TimeZoneInfo.Utc, 0);
            schedule.Check(day.AddHours(9).AddMinutes(1), TimeZoneInfo.FindSystemTimeZoneById("China Standard Time"), 0);
            check("R02 同一主时区日期内切换时区，已通知的手输日程保持去重",
                notices.SequenceEqual(new[] { "手输日程" }), string.Join(", ", notices));
        }

        private static void TomorrowAndAdvance(Action<string, bool, string> check)
        {
            var night = new DateTime(2027, 1, 20, 23, 40, 0, DateTimeKind.Utc);
            const string old = "2027-01-21|00:15 明日旧日程";
            WriteAgenda(old);
            var notices = new List<string>();
            ReminderSchedule schedule = Schedule(notices);
            schedule.Check(night, TimeZoneInfo.Utc, 30);
            bool changed = AgendaStore.ApplySyncChanges(AgendaSyncSnapshot.Read(), new List<string> { old },
                new List<string> { "2027-01-21|00:20 明日同步", "提前 2 2027-01-22|按天提前" });
            bool selfWriteSeen = changed && !AgendaStore.CheckExternalChange();
            schedule.Check(night.AddMinutes(5), TimeZoneInfo.Utc, 30);
            bool onlyAdvance = notices.SequenceEqual(new[] { "（2 天后）按天提前" });
            schedule.Check(night.AddMinutes(10), TimeZoneInfo.Utc, 30);
            schedule.Check(night.AddMinutes(40), TimeZoneInfo.Utc, 30);
            check("R02 同步提交刷新次日和按天提前提醒，跨午夜不重发",
                selfWriteSeen && onlyAdvance && notices.SequenceEqual(new[] { "（2 天后）按天提前", "00:20 明日同步" }),
                string.Join(", ", notices));
        }

        private static void WriteAgenda(params string[] rows)
        {
            File.WriteAllLines(AgendaStore.FilePath, rows, LocalDataFile.Utf8);
            AgendaStore.RecordRestore();
        }

        internal static bool CopyOverAgendaWithoutChangingBytesOrWriteTime()
        {
            string path = AgendaStore.FilePath, copy = path + ".fixture-copy";
            byte[] before = File.ReadAllBytes(path);
            DateTime stamp = File.GetLastWriteTimeUtc(path);
            File.Copy(path, copy, true);
            try { File.Replace(copy, path, null); }
            finally { File.Delete(copy); }
            return stamp == File.GetLastWriteTimeUtc(path) && before.SequenceEqual(File.ReadAllBytes(path));
        }
    }
}
