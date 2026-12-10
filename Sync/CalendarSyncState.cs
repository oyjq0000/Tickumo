using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ChinaClock
{
    internal static class CalendarSyncState
    {
        private const string Header = "# Tickumo calendar sync v1";

        public static string Fingerprint(IEnumerable<string> fields)
        {
            using (var bytes = new MemoryStream())
            using (var writer = new BinaryWriter(bytes, new UTF8Encoding(false)))
            using (var hash = SHA256.Create())
            {
                foreach (string field in fields) writer.Write(field ?? "");
                writer.Flush();
                bytes.Position = 0;
                return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            }
        }

        public static Dictionary<string, CalendarSyncEntry> Read(string path, string binding, string context = "")
        {
            var entries = new Dictionary<string, CalendarSyncEntry>(StringComparer.Ordinal);
            try
            {
                string[] lines = File.ReadAllLines(path);
                if (lines.Length < 3 || lines[0] != Header) throw new FormatException();
                if (lines[1] != binding) return entries;
                if (lines[2] != context)
                    throw new InvalidOperationException("当前同步时区与已有状态不同，请重新保存连接配置。");
                for (int i = 3; i < lines.Length; i++)
                {
                    string[] fields = lines[i].Split('\t');
                    if (fields.Length != 3) throw new FormatException();
                    string uid = Decode(fields[0]), revision = Decode(fields[1]), line = Decode(fields[2]);
                    if (uid.Length == 0 || revision.Length == 0 ||
                        (line.Length > 0 && AgendaStore.ParseLine(line) == null) || entries.ContainsKey(uid))
                        throw new FormatException();
                    entries.Add(uid, new CalendarSyncEntry { Revision = revision, Line = line });
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (FormatException ex)
            {
                throw new InvalidDataException("日历同步状态无法读取，已暂停写入。请备份并检查状态文件。", ex);
            }
            return entries;
        }

        public static string ReadContext(string path, string binding)
        {
            try
            {
                using (var reader = new StreamReader(path, LocalDataFile.Utf8))
                {
                    if (reader.ReadLine() == Header && reader.ReadLine() == binding) return reader.ReadLine() ?? "";
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            return "";
        }

        internal static void RememberContext(string path, string binding, string context)
        {
            try { using (File.OpenRead(path)) { return; } }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            string staged = LocalDataFile.Stage(path, LocalDataFile.Utf8.GetBytes(
                string.Join(Environment.NewLine, new[] { Header, binding, context }) + Environment.NewLine));
            try { File.Move(staged, path); }
            finally { LocalDataFile.DeleteTemp(staged); }
        }

        public static void Write(string path, string binding, Dictionary<string, CalendarSyncEntry> entries, string context = "")
        {
            var lines = new List<string> { Header, binding, context };
            foreach (string id in entries.Keys.OrderBy(id => id, StringComparer.Ordinal))
            {
                CalendarSyncEntry entry = entries[id];
                lines.Add(Encode(id) + "\t" + Encode(entry.Revision) + "\t" + Encode(entry.Line));
            }
            WriteAtomic(path, lines);
        }

        internal static void WriteAtomic(string path, List<string> lines)
        {
            if (File.Exists(path) && File.ReadAllLines(path).SequenceEqual(lines)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllLines(temp, lines, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        private static string Encode(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s)); }
        private static string Decode(string s) { return new UTF8Encoding(false, true).GetString(Convert.FromBase64String(s)); }
    }
}
