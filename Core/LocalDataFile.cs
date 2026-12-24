using System;
using System.IO;
using System.Linq;
using System.Text;

namespace ChinaClock
{
    internal static class LocalDataFile
    {
        internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        // An inaccessible file must never be mistaken for a missing one.
        internal static byte[] ReadOptional(string path)
        {
            try { return File.ReadAllBytes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        internal static string ReadText(byte[] contents)
        {
            if (contents == null) return "";
            // StreamReader's BOM detection can replace a strict decoder with a lossy one.
            // Identify the BOM first, including UTF-32LE before its UTF-16LE prefix.
            Encoding encoding = Utf8;
            int start = 0;
            if (contents.Length >= 4 && contents[0] == 0xff && contents[1] == 0xfe && contents[2] == 0 && contents[3] == 0)
            { encoding = new UTF32Encoding(false, false, true); start = 4; }
            else if (contents.Length >= 4 && contents[0] == 0 && contents[1] == 0 && contents[2] == 0xfe && contents[3] == 0xff)
            { encoding = new UTF32Encoding(true, false, true); start = 4; }
            else if (contents.Length >= 3 && contents[0] == 0xef && contents[1] == 0xbb && contents[2] == 0xbf)
                start = 3;
            else if (contents.Length >= 2 && contents[0] == 0xff && contents[1] == 0xfe)
            { encoding = new UnicodeEncoding(false, false, true); start = 2; }
            else if (contents.Length >= 2 && contents[0] == 0xfe && contents[1] == 0xff)
            { encoding = new UnicodeEncoding(true, false, true); start = 2; }
            return encoding.GetString(contents, start, contents.Length - start);
        }

        internal static void VerifyOriginal(string path, byte[] original)
        {
            byte[] current = ReadOptional(path);
            if (current == original || (original != null && current != null && original.SequenceEqual(current))) return;
            throw new IOException(Path.GetFileName(path) + " 已被其他程序修改。");
        }

        internal static string Stage(string destination, byte[] contents)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            string path = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(contents, 0, contents.Length);
                    stream.Flush(true);
                }
                return path;
            }
            catch { DeleteTemp(path); throw; }
        }

        internal static void Replace(string path, string contents, byte[] original, string backup = null)
        {
            byte[] payload = Utf8.GetBytes(contents);
            string stage = Stage(path, payload);
            string recovery = backup ?? path + ".before-write-" + Guid.NewGuid().ToString("N") + ".bak";
            bool keep = backup != null;
            try
            {
                VerifyOriginal(path, original);
                if (original == null) { File.Move(stage, path); return; }
                try { File.Replace(stage, path, recovery); }
                catch (IOException ex)
                {
                    // ReplaceFile can move the displaced file then fail to rename the replacement.
                    if ((ex.HResult & 0xffff) == 1177)
                    {
                        keep = true;
                        TryRestoreName(recovery, path);
                    }
                    throw;
                }
                try { VerifyOriginal(recovery, original); }
                catch (IOException)
                {
                    // Preserve a concurrent writer's data if it slipped between validation and replace.
                    keep = true;
                    VerifyOriginal(path, payload);
                    File.Replace(recovery, path, null);
                    throw;
                }
            }
            finally
            {
                DeleteTemp(stage);
                if (!keep) DeleteTemp(recovery);
            }
        }

        private static void TryRestoreName(string recovery, string path)
        {
            try { File.Move(recovery, path); }
            catch (Exception ex) { throw new IOException("文件替换未完成。原文件保留于 " + recovery, ex); }
        }

        internal static void DeleteTemp(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
