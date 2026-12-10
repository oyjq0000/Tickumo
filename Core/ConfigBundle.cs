using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ChinaClock
{
    // ============================ 配置备份 ============================

    // A9：settings/holidays/agenda 三段配置打包成单个文本备份（可自行编辑、存档、
    // 迁移机器）；导入时逐段还原对应文件并热刷新（时区/主题/日程即刻生效）。
    // 解析为纯函数，--selftest 覆盖往返。
    internal static class ConfigBundle
    {
        private const string Header = "# ChinaClock 配置备份 v1";
        private const string PauseKey = "CalendarSyncPausedAfterRestore";
        private static readonly string[] SectionNames = { "settings", "holidays", "agenda" };

        public static void Export(string path)
        {
            CalendarData.EnsureOverrideFile();
            AgendaStore.EnsureFile();
            var sb = new StringBuilder();
            sb.AppendLine(Header);
            sb.AppendLine("[settings]");
            sb.AppendLine(LocalDataFile.ReadText(LocalDataFile.ReadOptional(Settings.FilePath)));
            sb.AppendLine("[holidays]");
            sb.AppendLine(LocalDataFile.ReadText(LocalDataFile.ReadOptional(CalendarData.OverrideFilePath)));
            sb.AppendLine("[agenda]");
            sb.AppendLine(LocalDataFile.ReadText(LocalDataFile.ReadOptional(AgendaStore.FilePath)));
            File.WriteAllText(path, sb.ToString());
        }

        // Keep v1 rows, comments and unknown INI keys. A valid export can have an
        // empty settings section when settings.ini has never been saved.
        internal static Dictionary<string, string> Parse(string bundle)
        {
            if (bundle == null || bundle.IndexOf('\0') >= 0) return null;
            var sections = new Dictionary<string, StringBuilder>(StringComparer.Ordinal);
            StringBuilder current = null;
            bool header = false;
            foreach (string raw in Lines(bundle))
            {
                string text = raw.Trim();
                if (!header)
                {
                    if (text.Length == 0) continue;
                    if (text.TrimStart('\uFEFF') != Header) return null;
                    header = true;
                    continue;
                }
                if (text.Length > 2 && text[0] == '[' && text[text.Length - 1] == ']')
                {
                    string name = text.Substring(1, text.Length - 2);
                    if (Array.IndexOf(SectionNames, name) >= 0)
                    {
                        if (sections.ContainsKey(name)) return null;
                        current = new StringBuilder();
                        sections.Add(name, current);
                        continue;
                    }
                }
                if (current != null) current.AppendLine(raw);
                else if (text.Length > 0 && !text.StartsWith("#", StringComparison.Ordinal)) return null;
            }
            StringBuilder settings;
            if (!sections.TryGetValue("settings", out settings)) return null;
            foreach (string raw in Lines(settings.ToString()))
            {
                string text = raw.Trim();
                if (text.Length > 0 && text[0] != '#' && text[0] != ';' && text.IndexOf('=') <= 0) return null;
            }
            return sections.ToDictionary(pair => pair.Key, pair => pair.Value.ToString().Trim('\r', '\n'), StringComparer.Ordinal);
        }

        public static void Import(string path)
        {
            Dictionary<string, string> sections;
            try { sections = Parse(File.ReadAllText(path, LocalDataFile.Utf8)); }
            catch (DecoderFallbackException ex) { throw new FormatException("文件不是可读取的配置备份文本。", ex); }
            if (sections == null)
                throw new FormatException("请选用结构完整的刻豆配置备份。文件需要一个备份文件头和一个 settings 段。");
            List<string> settings = PausedSettings(sections["settings"]);
            sections["settings"] = string.Join(Environment.NewLine, settings);

            // Provider writers acquire WriteGate before the agenda mutex. Let them
            // finish before reserving the filesystem, then take settings and holidays.
            if (!Monitor.TryEnter(CalendarSync.WriteGate, 2000))
                throw new IOException("日历同步正在结束，请稍后重试导入。");
            try
            {
                bool acquired;
                using (AgendaStore.TryAcquireFileLock(out acquired))
                {
                    if (!acquired) throw new IOException("日程文件正在由刻豆或 MCP 写入，请稍后重试导入。");
                    lock (CalendarSync.SelectionGate)
                    lock (HolidayOverrides.Gate)
                    {
                        ReplaceBundleFiles(sections, Settings.FilePath, CalendarData.OverrideFilePath, AgendaStore.FilePath);
                        Settings.LoadLines(settings);
                    }
                }
            }
            finally { Monitor.Exit(CalendarSync.WriteGate); }
        }

        internal static List<string> PausedSettings(string settings)
        {
            List<string> paused = Lines(settings);
            paused.RemoveAll(line =>
            {
                int equals = line.IndexOf('=');
                return equals > 0 && line.Substring(0, equals).Trim() == PauseKey;
            });
            paused.Add(PauseKey + "=True");
            return paused;
        }

        private static List<string> Lines(string text)
        {
            var lines = new List<string>();
            using (var reader = new StringReader(text))
            {
                string line;
                while ((line = reader.ReadLine()) != null) lines.Add(line);
            }
            return lines;
        }

        internal static void ReplaceBundleFiles(Dictionary<string, string> sections, params string[] destinations)
        {
            var files = new List<PreparedFile>();
            try
            {
                // Read every destination and stage every payload before the first replacement.
                for (int i = 0; i < SectionNames.Length; i++)
                {
                    string content;
                    if (sections.TryGetValue(SectionNames[i], out content))
                        files.Add(new PreparedFile(destinations[i], content + Environment.NewLine));
                }
                foreach (PreparedFile file in files) file.Commit();
            }
            catch (Exception ex)
            {
                var repair = new List<string>();
                for (int i = files.Count - 1; i >= 0; i--)
                    if (!files[i].TryRollback()) repair.Add(files[i].RecoveryPath);
                if (repair.Count > 0)
                    throw new IOException("无法完整回滚导入。请核对以下原文件备份或冲突文件：\n" + string.Join("\n", repair), ex);
                throw new IOException("配置导入失败，已保留导入前的文件。" + ex.Message, ex);
            }
            finally
            {
                foreach (PreparedFile file in files) file.Cleanup();
            }
        }

        private sealed class PreparedFile
        {
            private readonly string _path, _stage, _backup;
            private readonly byte[] _original, _replacement;
            private bool _committed, _replaceAttempted, _preserveBackup;

            public PreparedFile(string path, string contents)
            {
                _path = path;
                _original = LocalDataFile.ReadOptional(path);
                _replacement = LocalDataFile.Utf8.GetBytes(contents);
                _backup = path + ".before-import-" + Guid.NewGuid().ToString("N") + ".bak";
                _stage = LocalDataFile.Stage(path, _replacement);
            }

            public string RecoveryPath { get { return _original == null ? _path : _backup; } }

            public void Commit()
            {
                try
                {
                    LocalDataFile.VerifyOriginal(_path, _original);
                    if (_original == null) File.Move(_stage, _path);
                    else
                    {
                        _replaceAttempted = true;
                        File.Replace(_stage, _path, _backup);
                    }
                    _committed = true;
                    // The recovery file contains the displaced bytes even if an editor bypassed the mutex.
                    if (_original != null) LocalDataFile.VerifyOriginal(_backup, _original);
                }
                catch (IOException ex) { throw ReplacementError(ex); }
                catch (UnauthorizedAccessException ex) { throw ReplacementError(ex); }
            }

            private IOException ReplacementError(Exception error)
            {
                return new IOException("无法替换 " + Path.GetFileName(_path) + "。" + error.Message, error);
            }

            public bool TryRollback()
            {
                try
                {
                    if (!_committed)
                    {
                        // Windows can report a failed replace after moving the old file to
                        // its recovery path. Restore that name, or keep both files for review.
                        byte[] displaced = _replaceAttempted ? LocalDataFile.ReadOptional(_backup) : null;
                        if (displaced == null) return true;
                        if (LocalDataFile.ReadOptional(_path) == null) File.Move(_backup, _path);
                        else LocalDataFile.VerifyOriginal(_path, displaced);
                        return true;
                    }
                    LocalDataFile.VerifyOriginal(_path, _replacement);
                    if (_original == null) File.Delete(_path);
                    else File.Replace(_backup, _path, null);
                    return true;
                }
                catch { _preserveBackup = true; return false; }
            }

            public void Cleanup()
            {
                LocalDataFile.DeleteTemp(_stage);
                if (!_preserveBackup) LocalDataFile.DeleteTemp(_backup);
            }
        }
    }
}
