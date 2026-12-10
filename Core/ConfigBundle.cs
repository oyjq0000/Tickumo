using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ChinaClock
{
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
}
