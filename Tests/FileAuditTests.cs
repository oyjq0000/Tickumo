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
                CheckBundleRestore(dir, check);
                CheckRestoreUsesAgendaLock(dir, check);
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
            if (!AgendaFileLock.Name.StartsWith("Local\\ChinaClock_AgendaFile_Test_", StringComparison.Ordinal))
                throw new InvalidOperationException("导入锁回归必须在隔离数据和互斥体中运行。");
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
                    bool blocked = competingWriter && FailsWithIo(delegate { ConfigBundle.Import(path); });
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
