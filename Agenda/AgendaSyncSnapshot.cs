using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace ChinaClock
{
    // A deletion decision is bound to the exact local file, including the difference
    // between no file and a deliberately empty one. Windows denies writes and replacement
    // while this read handle is open, so the bytes and the timestamp describe one version.
    internal sealed class AgendaSyncSnapshot
    {
        private readonly byte[] _bytes;
        internal readonly string FileVersion;
        internal readonly bool HasVerifiedIdentity;
        internal readonly string[] Lines;
        internal bool Exists { get { return _bytes != null; } }

        private AgendaSyncSnapshot(byte[] bytes, string version, bool verified)
        {
            _bytes = bytes;
            FileVersion = version;
            HasVerifiedIdentity = verified;
            var lines = new List<string>();
            using (var reader = new StringReader(LocalDataFile.ReadText(bytes)))
            {
                string line;
                while ((line = reader.ReadLine()) != null) lines.Add(line);
            }
            Lines = lines.ToArray();
        }

        internal static AgendaSyncSnapshot Read()
        {
            string path = AgendaStore.FilePath;
            try
            {
                using (var file = Open(path)) return Read(file, path);
            }
            catch (FileNotFoundException) { return new AgendaSyncSnapshot(null, "missing", false); }
            catch (DirectoryNotFoundException) { return new AgendaSyncSnapshot(null, "missing", false); }
        }

        // The periodic external-change check reads handle metadata without loading agenda contents.
        internal static string ReadFileVersion()
        {
            string path = AgendaStore.FilePath;
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 1))
                {
                    bool verified;
                    return AgendaFileIdentity.Read(file, path, out verified);
                }
            }
            catch (FileNotFoundException) { return "missing"; }
            catch (DirectoryNotFoundException) { return "missing"; }
        }

        private static FileStream Open(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        private static AgendaSyncSnapshot Read(FileStream file, string path)
        {
            using (var buffer = new MemoryStream(checked((int)file.Length)))
            {
                file.CopyTo(buffer);
                bool verified;
                string version = AgendaFileIdentity.Read(file, path, out verified);
                return new AgendaSyncSnapshot(buffer.ToArray(), version, verified);
            }
        }

        internal string Fingerprint
        {
            get
            {
                if (!Exists) return "missing";
                using (var sha = SHA256.Create())
                    return FileVersion + ":" + BitConverter.ToString(sha.ComputeHash(_bytes)).Replace("-", "");
            }
        }

        internal void VerifyCurrent()
        {
            Verify(Read());
        }

        internal bool MatchesBytes(byte[] bytes)
        {
            return Exists && _bytes.SequenceEqual(bytes);
        }

        // Hold the inspected file against writes/replacement while sending DELETE.
        // This complements the named lock shared by Tickumo and its MCP bridge.
        internal IDisposable VerifyAndHold()
        {
            string path = AgendaStore.FilePath;
            FileStream file = Open(path);
            try
            {
                Verify(Read(file, path));
                return file;
            }
            catch { file.Dispose(); throw; }
        }

        private void Verify(AgendaSyncSnapshot current)
        {
            if (current.Exists != Exists || current.FileVersion != FileVersion
                || (Exists && !_bytes.SequenceEqual(current._bytes)))
                throw new InvalidOperationException("日程文件在同步期间被修改，稍后会重新对账。");
        }
    }
}
