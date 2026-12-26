using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace ChinaClock
{
    // Only fixed names, on the same volume. No paths are taken from the feed or command line.
    internal sealed class UpdateJob
    {
        internal const string MainFile = "TaskbarChinaClock.exe", Bridge = "ChinaClockMcpBridge.exe";
        internal const string Manifest = "SHA256SUMS.txt";
        private const string Sample = "mcp-config-sample.json";
        internal const string Helper = "Apply.exe";
        private const string Prefix = ".tickumo-update-";
        private static readonly string[] Payload = { MainFile, Bridge, Sample };

        internal static void CheckDirectory(string dir)
        {
            if (dir.StartsWith(@"\\", StringComparison.Ordinal)) throw new IOException();
            for (var current = new DirectoryInfo(dir); current != null; current = current.Parent)
                if ((current.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException();
            if (new DriveInfo(Path.GetPathRoot(dir)).DriveType != DriveType.Fixed) throw new IOException();
        }

        private static void CheckFile(string path)
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new IOException();
        }

        internal static bool BridgePresent(string root)
        {
            string path = Path.Combine(root, Bridge);
            try { CheckFile(path); }
            catch (FileNotFoundException) { return false; }
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return true;
        }

        internal static void Preflight()
        {
            using (var user = WindowsIdentity.GetCurrent())
                if (new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new InvalidOperationException("请用普通用户启动刻豆后再更新。");
            if (Path.GetFileName(Application.ExecutablePath) != MainFile) throw new IOException();
            CheckDirectory(Application.StartupPath);
            CheckFile(Application.ExecutablePath);
            InstalledManifest(Application.StartupPath);
            try { BridgePresent(Application.StartupPath); }
            catch (IOException) { throw new InvalidOperationException("桥接程序被占用或只读，请关闭使用它的客户端再试。"); }
        }

        private static Dictionary<string, string> ParseManifest(byte[] bytes)
        {
            var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in Encoding.ASCII.GetString(bytes).TrimEnd('\n').Split('\n'))
            {
                var m = Regex.Match(line, @"\A([a-f0-9]{64})  ([a-zA-Z0-9.-]+)\r?\z");
                if (!m.Success || hashes.ContainsKey(m.Groups[2].Value)) throw new InvalidDataException();
                hashes.Add(m.Groups[2].Value, m.Groups[1].Value);
            }
            if (hashes.Count != Payload.Length) throw new InvalidDataException();
            foreach (var name in Payload) if (!hashes.ContainsKey(name)) throw new InvalidDataException();
            return hashes;
        }

        // A portable copy may share a directory with another project's SHA256SUMS.txt.
        // Only manage an existing Tickumo distribution manifest, never a custom file.
        private static byte[] InstalledManifest(string root)
        {
            string path = Path.Combine(root, Manifest);
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                new FileInfo(path).Length > 1024) return null;
            using (var input = File.OpenRead(path))
            using (var mem = new MemoryStream())
            {
                AppRelease.CopyLimited(input, mem, 1024);
                byte[] raw = mem.ToArray();
                try { ParseManifest(raw); }
                catch (InvalidDataException) { return null; }
                CheckFile(path);
                return raw;
            }
        }

        // Validate before writing any executable. Read the exact same locked ZIP that was hashed.
        internal static Dictionary<string, string> Extract(string zipPath, string digest, string dir)
        {
            Dictionary<string, string> hashes;
            byte[] manifest;
            using (var file = File.OpenRead(zipPath))
            {
                if (file.Length > AppRelease.MaxZip || AppRelease.Hash(file) != digest) throw new InvalidDataException();
                file.Position = 0;
                using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
                {
                    if (zip.Entries.Count != 4 || zip.GetEntry(Manifest) == null) throw new InvalidDataException();
                    using (var mem = new MemoryStream())
                    using (var input = zip.GetEntry(Manifest).Open())
                    {
                        AppRelease.CopyLimited(input, mem, 1024);
                        manifest = mem.ToArray();
                        hashes = ParseManifest(manifest);
                        mem.Position = 0;
                        hashes.Add(Manifest, AppRelease.Hash(mem));
                    }
                    foreach (string name in Payload)
                    {
                        var entry = zip.GetEntry(name);
                        if (entry == null) throw new InvalidDataException();
                        using (Stream input = entry.Open())
                        using (Stream output = name == Sample ? (Stream)new MemoryStream() :
                            File.Open(Path.Combine(dir, name), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                        {
                            AppRelease.CopyLimited(input, output, name == Sample ? 65536 : 96 * 1024 * 1024);
                            if (output.Length == 0 || output.Length != entry.Length) throw new InvalidDataException();
                            output.Position = 0;
                            if (AppRelease.Hash(output) != hashes[name]) throw new InvalidDataException();
                        }
                    }
                }
            }
            using (var output = new FileStream(Path.Combine(dir, Manifest), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                output.Write(manifest, 0, manifest.Length);
            return hashes;
        }

        internal static void VerifyCandidate(string path, string tag, string digest)
        {
            CheckFile(path);
            using (var file = File.OpenRead(path))
            {
                var version = FileVersionInfo.GetVersionInfo(path);
                if (AppRelease.Hash(file) != digest || version.ProductVersion != tag.Substring(1) ||
                    version.FileVersion != AppRelease.ParseTag(tag).ToString()) throw new InvalidDataException();
            }
        }

        private readonly string stage;
        private UpdateJob(string stage) { this.stage = stage; }
        private string At(string name) { return Path.Combine(stage, name); }
        private string Signal { get { return @"Local\" + Path.GetFileName(stage); } }

        internal static UpdateJob Prepare(AppRelease release)
        {
            Preflight();
            string stage = Path.Combine(Application.StartupPath, Prefix + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(stage)) throw new IOException();
            Directory.CreateDirectory(stage);
            var job = new UpdateJob(stage);
            try
            {
                CheckDirectory(stage);
                release.Download(job.At("package.zip"));
                var hashes = Extract(job.At("package.zip"), release.Digest, stage);
                File.Delete(job.At("package.zip"));
                foreach (var name in new[] { MainFile, Bridge }) VerifyCandidate(job.At(name), release.Tag, hashes[name]);
                Preflight();
                File.Copy(Application.ExecutablePath, job.At(Helper));
                using (var prepared = new EventWaitHandle(false, EventResetMode.ManualReset, job.Signal))
                using (var parent = Process.GetCurrentProcess())
                using (var proc = Start(job.At(Helper), "--apply-update " + parent.Id + " " + release.Tag
                    + " " + hashes[MainFile] + " " + (BridgePresent(Application.StartupPath) ? hashes[Bridge] : "-")
                    + " " + hashes[Manifest]))
                {
                    if (!prepared.WaitOne(10000) || proc.HasExited) throw new IOException();
                }
                return job;
            }
            catch { job.Discard(); throw; }
        }

        private static Process Start(string path, string args)
        {
            return Process.Start(new ProcessStartInfo(path, args) {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)
            });
        }

        internal void Commit() { File.WriteAllText(At("commit"), "ok"); }
        internal void Discard()
        {
            try { File.WriteAllText(At("discard"), "ok"); Clean(); }
            catch (Exception) { } // Cleanup can wait until the helper releases its image.
        }

        private void Clean()
        {
            CheckDirectory(stage);
            if (File.Exists(At("discard")))
            {
                foreach (string name in new[] { MainFile, Bridge, Manifest, MainFile + ".bak", Bridge + ".bak", Manifest + ".bak",
                    "package.zip", "commit", Helper, "discard" }) File.Delete(At(name));
                Directory.Delete(stage, false);
                return;
            }
            // A process killed between staging and commit leaves no marker behind. The
            // helper acts only on committed jobs, so such leftovers are inert; still keep
            // anything uncertain: a commit the helper may yet act on, and .bak files kept
            // for manual recovery after a failed restore. Deleting the helper image first
            // leaves directories alone while a live helper still runs from them.
            if (File.Exists(At("commit")) || File.Exists(At(MainFile + ".bak")) ||
                File.Exists(At(Bridge + ".bak")) || File.Exists(At(Manifest + ".bak"))) return;
            foreach (string name in new[] { Helper, MainFile, Bridge, Manifest, "package.zip" }) File.Delete(At(name));
            Directory.Delete(stage, false);
        }

        internal static void CleanCompleted()
        {
            CleanCompleted(Application.StartupPath);
        }

        internal static void CleanCompleted(string root)
        {
            try
            {
                foreach (string path in Directory.GetDirectories(root, Prefix + "*"))
                {
                    if (!Regex.IsMatch(Path.GetFileName(path), @"\A\.tickumo-update-[0-9a-f]{32}\z")) continue;
                    try { new UpdateJob(path).Clean(); } catch (Exception) { }
                }
            }
            catch (Exception) { }
        }

        // Commit the UI last. Backups survive a power loss or an unsuccessful rollback.
        internal static void ReplaceInstallation(string root, string stage, bool bridge, string manifestHash, Func<bool> activate)
        {
            var files = new List<string>();
            if (bridge) files.Add(Bridge);
            if (InstalledManifest(root) != null)
            {
                string staged = Path.Combine(stage, Manifest);
                CheckFile(staged);
                using (var input = File.OpenRead(staged))
                    if (input.Length > 1024 || AppRelease.Hash(input) != manifestHash) throw new InvalidDataException();
                files.Add(Manifest);
            }
            files.Add(MainFile);
            foreach (var name in files)
                if (File.Exists(Path.Combine(stage, name + ".bak"))) throw new IOException();
            try
            {
                foreach (var name in files)
                    File.Replace(Path.Combine(stage, name), Path.Combine(root, name), Path.Combine(stage, name + ".bak"));
                if (!activate()) throw new IOException("新版未正常启动");
            }
            catch
            {
                Exception failed = null;
                for (int i = files.Count - 1; i >= 0; --i)
                {
                    string backup = Path.Combine(stage, files[i] + ".bak"), dest = Path.Combine(root, files[i]);
                    if (!File.Exists(backup)) continue;
                    try
                    {
                        if (File.Exists(dest)) File.Replace(backup, dest, null);
                        else File.Move(backup, dest);
                    }
                    catch (Exception ex) { failed = ex; }
                }
                if (failed != null) throw new InvalidOperationException("无法恢复旧文件", failed);
                throw;
            }
        }

        private static bool Activate(string main)
        {
            string nonce = Guid.NewGuid().ToString("N");
            using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\TickumoBoot-" + nonce))
            using (var process = Start(main, "--updated " + nonce))
            {
                for (int i = 0; i < 300; ++i)
                {
                    if (ready.WaitOne(100)) return true;
                    if (process.HasExited) return false;
                }
                // Only the candidate we started, before its startup handshake. Never a bridge or editor.
                if (ready.WaitOne(0)) return true;
                if (!process.HasExited) process.Kill();
                process.WaitForExit(5000);
                return false;
            }
        }

        internal static void Ready(string[] args)
        {
            if (args.Length != 2 || args[0] != "--updated" || !Regex.IsMatch(args[1], @"\A[0-9a-f]{32}\z")) return;
            try { using (var signal = EventWaitHandle.OpenExisting(@"Local\TickumoBoot-" + args[1])) signal.Set(); }
            catch (WaitHandleCannotBeOpenedException) { return; }

            // The first upgrade from v1.14 runs its old helper, which only replaces EXEs.
            // Never delay the startup handshake or trust a download to replace program files.
            ThreadPool.QueueUserWorkItem(delegate {
                try { RepairLegacyManifest(Application.StartupPath, AppRelease.InstalledReleaseManifest); }
                catch (Exception) { } // Keep the previous receipt if the official manifest is unavailable.
            });
        }

        internal static void RepairLegacyManifest(string root, Func<string> fetch)
        {
            CheckDirectory(root);
            byte[] original = InstalledManifest(root);
            if (original == null) return;
            string mainHash;
            using (var main = File.OpenRead(Path.Combine(root, MainFile))) mainHash = AppRelease.Hash(main);
            if (ParseManifest(original)[MainFile] == mainHash) return;
            string body = fetch();
            var hashes = ParseManifest(Encoding.ASCII.GetBytes(body));
            if (hashes[MainFile] != mainHash) throw new InvalidDataException();
            string bridge = Path.Combine(root, Bridge);
            if (File.Exists(bridge))
                using (var input = File.OpenRead(bridge))
                    if (AppRelease.Hash(input) != hashes[Bridge]) throw new InvalidDataException();
            LocalDataFile.Replace(Path.Combine(root, Manifest), body, original);
        }

        internal static void RunHelper(string[] args)
        {
            string stage = Application.StartupPath;
            int pid;
            if (args.Length != 6 || !int.TryParse(args[1], out pid) ||
                Path.GetFileName(Application.ExecutablePath) != Helper ||
                !Regex.IsMatch(Path.GetFileName(stage), @"\A\.tickumo-update-[0-9a-f]{32}\z")) return;
            var job = new UpdateJob(stage);
            string root = Directory.GetParent(stage).FullName;
            string main = Path.Combine(root, MainFile);
            bool bridge = args[4] != "-";
            try
            {
                CheckDirectory(stage);
                if (!new AppRelease(args[2], null).NewerThan(BuildVersion.Label)) return;
                using (var parent = Process.GetProcessById(pid))
                {
                    if (!string.Equals(parent.MainModule.FileName, main, StringComparison.OrdinalIgnoreCase)) return;
                    using (var ready = EventWaitHandle.OpenExisting(job.Signal)) ready.Set();
                    while (!parent.WaitForExit(250))
                        if (File.Exists(job.At("discard"))) return;
                }
                if (!File.Exists(job.At("commit")) || File.Exists(job.At("discard"))) return;
            }
            catch (Exception) { return; }

            try
            {
                CheckFile(main);
                if (BridgePresent(root) != bridge) throw new IOException();
                VerifyCandidate(job.At(MainFile), args[2], args[3]);
                if (bridge) VerifyCandidate(job.At(Bridge), args[2], args[4]);
                ReplaceInstallation(root, stage, bridge, args[5], delegate { return Activate(main); });
                job.Discard();
            }
            catch (Exception)
            {
                if (File.Exists(job.At(MainFile + ".bak")) || File.Exists(job.At(Bridge + ".bak")) ||
                    File.Exists(job.At(Manifest + ".bak")))
                {
                    MessageBox.Show("程序文件还原未完成，已保留备份。请先退出刻豆，再从以下目录恢复 .bak 文件。\n" + stage, Brand.DisplayName);
                    return;
                }
                job.Discard();
                try { using (Start(main, "--settings:" + SettingsForm.AboutPage)) { } }
                catch (Exception) { }
                MessageBox.Show("更新未完成，旧版程序已保留。请在设置的「关于与更新」页打开官网，到发布页手动下载。", Brand.DisplayName);
            }
        }
    }
}
