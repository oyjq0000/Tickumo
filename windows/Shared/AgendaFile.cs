using System;
using System.Collections.Generic;
using System.IO;

namespace ChinaClock
{
    // Shared by the desktop app and the MCP bridge.
    internal static class AgendaFile
    {
        internal static string NormalizeDir(string dir)
        {
            string full = Path.GetFullPath(dir.Trim());
            string root = Path.GetPathRoot(full);
            // In particular, "D:" is relative to the current directory on that drive.
            string trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.Length < root.Length ? root : trimmed;
        }

        internal static List<string> Lines(byte[] original)
        {
            var lines = new List<string>();
            string text = LocalDataFile.ReadText(original);
            // UTF-16 without a BOM can otherwise pass as UTF-8 with embedded NULs.
            if (text.IndexOf('\0') >= 0) throw new IOException("文件含空字符，请检查编码并保存为 UTF-8。");
            using (var reader = new StringReader(text))
            {
                string line;
                while ((line = reader.ReadLine()) != null) lines.Add(line);
            }
            return lines;
        }

        // Hold the agenda mutex across read/modify/write. The byte snapshot additionally
        // protects edits by applications that do not participate in the mutex.
        internal static void ReplaceLines(string path, List<string> lines, byte[] original)
        {
            foreach (string line in lines)
                if (!AgendaLine.IsSingleLine(line)) throw new IOException("日程行不能包含换行或空字符。");
            string text = lines.Count == 0 ? "" : string.Join(Environment.NewLine, lines) + Environment.NewLine;
            LocalDataFile.Replace(path, text, original, path + ".bak");
        }
    }
}
