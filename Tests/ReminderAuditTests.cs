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
            }
            finally
            {
                if (original == null) File.Delete(AgendaStore.FilePath);
                else File.WriteAllBytes(AgendaStore.FilePath, original);
                AgendaStore.RecordRestore();
            }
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
