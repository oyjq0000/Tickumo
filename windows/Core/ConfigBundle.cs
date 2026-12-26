using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ChinaClock
{
    // ============================ 配置备份 ============================

    // settings/holidays/agenda 三段文本备份。v2 正文修改后须重新生成各段长度与摘要。
    // 导入时逐段还原对应文件并热刷新，保留旧版备份的读取兼容性。
    internal static class ConfigBundle
    {
        private const string LegacyHeader = "# ChinaClock 配置备份 v1";
        private const string Header = "# ChinaClock 配置备份 v2";
        private const string EndMarker = "[end]";
        private const string PauseKey = "CalendarSyncPausedAfterRestore";
        private static readonly string[] SectionNames = { "settings", "holidays", "agenda" };
        private static readonly string[] SectionLabels = { "设置", "节假日", "日程" };

        private static string[] DataPaths()
        {
            return new[] { Settings.FilePath, CalendarData.OverrideFilePath, AgendaStore.FilePath };
        }

        internal sealed class ImportPreview
        {
            internal readonly Dictionary<string, string> Sections;
            internal readonly byte[][] Before = new byte[SectionNames.Length][];
            internal readonly bool Legacy;
            internal readonly bool ClearsAgenda;
            internal readonly string Summary;

            internal ImportPreview(Dictionary<string, string> sections, bool legacy, bool recovered = false)
            {
                Sections = sections;
                Legacy = legacy;
                string[] paths = DataPaths();
                var summary = new List<string> { legacy ? "旧版备份（无完整性校验）" : "新版备份（分段校验通过）" };
                if (recovered) summary.Add("旧版飞书错误详情将替换为单行摘要，原备份保持不变。");
                for (int i = 0; i < SectionNames.Length; i++)
                {
                    string text;
                    if (!sections.TryGetValue(SectionNames[i], out text))
                    {
                        summary.Add(SectionLabels[i] + "未包含，保留当前文件");
                        continue;
                    }
                    int valid, invalid;
                    CountRows(SectionNames[i], text, out valid, out invalid);
                    summary.Add(SectionLabels[i] + "有 " + valid + " 条有效记录、" + invalid + " 条异常记录");
                    Before[i] = LocalDataFile.ReadOptional(paths[i]);
                    if (SectionNames[i] != "agenda") continue;
                    int oldValid, oldInvalid;
                    CountRows("agenda", LocalDataFile.ReadText(Before[i]), out oldValid, out oldInvalid);
                    ClearsAgenda = valid == 0 && (oldValid > 0 || (invalid == 0 && oldInvalid > 0));
                }
                Summary = string.Join(Environment.NewLine, summary);
            }
        }

        public static void Export(string path)
        {
            path = Path.GetFullPath(path);
            string[] sources = DataPaths();
            if (sources.Any(source => string.Equals(source, path, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("请选择单独的备份文件，避免覆盖正在使用的数据。");

            byte[] previous = LocalDataFile.ReadOptional(path);
            var sections = new Dictionary<string, string>(StringComparer.Ordinal);
            bool acquired;
            using (AgendaStore.TryAcquireFileLock(out acquired))
            {
                if (!acquired) throw new IOException("日程文件正在写入，请稍后重试导出。");
                lock (CalendarSync.SelectionGate)
                lock (HolidayOverrides.Gate)
                    for (int i = 0; i < SectionNames.Length; i++)
                        sections.Add(SectionNames[i], LocalDataFile.ReadText(LocalDataFile.ReadOptional(sources[i])));
            }
            sections["settings"] = Settings.NormalizeFeishuHistory(sections["settings"]);
            string payload = FormatBundle(sections);
            Dictionary<string, string> parsed = Parse(payload);
            if (parsed == null || sections.Any(entry => parsed[entry.Key] != entry.Value))
                throw new InvalidDataException("备份内容未通过回读校验，请检查设置文件及其他数据文件。原备份未替换。");
            LocalDataFile.Replace(path, payload, previous);
        }

        // UTF-16 character count frames each exact text payload. SHA-256 is over
        // its UTF-8 bytes, independent of the line endings in the framing lines.
        internal static string FormatBundle(Dictionary<string, string> sections)
        {
            var bundle = new StringBuilder().Append(Header).Append('\n');
            foreach (string section in SectionNames)
            {
                string text = sections[section];
                bundle.Append('[').Append(section).Append("] ").Append(text.Length.ToString(CultureInfo.InvariantCulture))
                    .Append(' ').Append(Digest(text)).Append('\n').Append(text).Append('\n');
            }
            return bundle.Append(EndMarker).Append('\n').ToString();
        }

        internal static Dictionary<string, string> Parse(string bundle)
        {
            bool legacy, recovered;
            return Parse(bundle, out legacy, out recovered);
        }

        private static Dictionary<string, string> Parse(string bundle, out bool legacy, out bool recovered)
        {
            legacy = true;
            recovered = false;
            if (bundle == null || bundle.IndexOf('\0') >= 0) return null;
            int offset = bundle.StartsWith("\uFEFF", StringComparison.Ordinal) ? 1 : 0;
            string first = FramingLine(bundle, ref offset);
            legacy = first != Header;
            Dictionary<string, string> sections = legacy ? ParseLegacy(bundle) : ParseFramed(bundle, offset);
            if (sections == null) return null;
            // Verify the original frame and its digest before repairing old error text.
            string original = sections["settings"];
            sections["settings"] = Settings.NormalizeFeishuHistory(original);
            recovered = sections["settings"] != original;
            return Settings.ValidIni(sections["settings"]) ? sections : null;
        }

        private static Dictionary<string, string> ParseFramed(string bundle, int offset)
        {
            var sections = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string name in SectionNames)
            {
                string line = FramingLine(bundle, ref offset);
                if (line == null) return null;
                string[] fields = line.Split(' ');
                int count;
                if (fields.Length != 3 || fields[0] != "[" + name + "]"
                    || !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out count)
                    || count > bundle.Length - offset || fields[2].Length != 64) return null;
                string text = bundle.Substring(offset, count);
                offset += count;
                if (FramingLine(bundle, ref offset) != ""
                    || !string.Equals(Digest(text), fields[2], StringComparison.OrdinalIgnoreCase)) return null;
                sections.Add(name, text);
            }
            return FramingLine(bundle, ref offset) == EndMarker && offset == bundle.Length ? sections : null;
        }

        private static string FramingLine(string bundle, ref int offset)
        {
            int end = bundle.IndexOf('\n', offset);
            if (end < 0) return null;
            int count = end - offset;
            if (count > 0 && bundle[end - 1] == '\r') count--;
            string line = bundle.Substring(offset, count);
            offset = end + 1;
            return line;
        }

        private static string Digest(string text)
        {
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(LocalDataFile.Utf8.GetBytes(text))).Replace("-", "");
        }

        // Legacy text backups remain editable. Optional sections mean "leave the
        // corresponding file alone"; an explicitly blank agenda is previewed.
        private static Dictionary<string, string> ParseLegacy(string bundle)
        {
            var sections = new Dictionary<string, StringBuilder>(StringComparer.Ordinal);
            StringBuilder current = null;
            bool header = false;
            foreach (string raw in Lines(bundle))
            {
                string text = raw.Trim();
                if (!header)
                {
                    if (text.Length == 0) continue;
                    if (text.TrimStart('\uFEFF') != LegacyHeader) return null;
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
            if (!sections.ContainsKey("settings")) return null;
            return sections.ToDictionary(pair => pair.Key, pair => pair.Value.ToString().Trim('\r', '\n'), StringComparer.Ordinal);
        }

        private static void CountRows(string section, string contents, out int valid, out int invalid)
        {
            valid = invalid = 0;
            var settingsKeys = section == "settings" ? new HashSet<string>(StringComparer.Ordinal) : null;
            foreach (string raw in Lines(contents))
            {
                string row = raw.Trim();
                if (row.Length == 0 || row[0] == '#' || (settingsKeys != null && row[0] == ';')) continue;
                bool usable;
                if (settingsKeys != null)
                {
                    int split = row.IndexOf('=');
                    usable = split > 0 && settingsKeys.Add(row.Substring(0, split).Trim());
                }
                else if (section == "holidays")
                {
                    string badge;
                    DateTime from, to;
                    usable = HolidayOverrides.ReadRange(row, out badge, out from, out to);
                }
                else usable = AgendaStore.ParseLine(row) != null;
                if (usable) valid++;
                else invalid++;
            }
        }

        internal static ImportPreview Preview(string path)
        {
            bool legacy, recovered;
            Dictionary<string, string> sections;
            try { sections = Parse(LocalDataFile.ReadText(File.ReadAllBytes(path)), out legacy, out recovered); }
            catch (DecoderFallbackException ex) { throw new FormatException("文件不是可读取的配置备份文本。", ex); }
            if (sections == null)
                throw new FormatException("文件头、分段长度、校验值或结束标记不完整，或设置段无效。");
            return new ImportPreview(sections, legacy, recovered);
        }

        internal static string Import(ImportPreview preview, bool confirmedClear)
        {
            if (preview.ClearsAgenda && !confirmedClear)
                throw new InvalidOperationException("还原会清空现有日程，需要单独确认。");
            var sections = new Dictionary<string, string>(preview.Sections, StringComparer.Ordinal);
            List<string> settings = PausedSettings(sections["settings"]);
            sections["settings"] = string.Join(Environment.NewLine, settings) + Environment.NewLine;
            if (preview.Legacy)
            {
                if (sections.ContainsKey("holidays")) sections["holidays"] += Environment.NewLine;
                if (sections.ContainsKey("agenda")) sections["agenda"] += Environment.NewLine;
            }

            // Provider writers acquire WriteGate before the shared agenda mutex.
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
                        string recovery = ReplaceFiles(sections, DataPaths(), preview);
                        Settings.ApplyImported(sections["settings"]);
                        AgendaStore.RecordRestore();
                        return recovery;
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
            ReplaceFiles(sections, destinations, null);
        }

        private static string ReplaceFiles(Dictionary<string, string> sections, string[] destinations, ImportPreview preview)
        {
            var files = new List<PreparedFile>();
            try
            {
                // Read every destination and stage every payload before the first replacement.
                PreparedFile agenda = null;
                for (int i = 0; i < SectionNames.Length; i++)
                {
                    string content;
                    if (!sections.TryGetValue(SectionNames[i], out content)) continue;
                    byte[] original = preview != null ? preview.Before[i] : LocalDataFile.ReadOptional(destinations[i]);
                    // Reject a stale preview before replacing any section.
                    if (preview != null) LocalDataFile.VerifyOriginal(destinations[i], original);
                    var file = new PreparedFile(destinations[i], content, original);
                    files.Add(file);
                    if (preview != null && SectionNames[i] == "agenda") agenda = file;
                }
                foreach (PreparedFile file in files) file.Commit();
                return agenda == null ? null : agenda.KeepRecovery();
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

            public PreparedFile(string path, string contents, byte[] original)
            {
                _path = path;
                _original = original;
                _replacement = LocalDataFile.Utf8.GetBytes(contents);
                _backup = path + ".before-import-" + Guid.NewGuid().ToString("N") + ".bak";
                _stage = LocalDataFile.Stage(path, _replacement);
            }

            public string RecoveryPath { get { return _original == null ? _path : _backup; } }

            public string KeepRecovery()
            {
                if (_original == null) return null;
                _preserveBackup = true;
                return _backup;
            }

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
