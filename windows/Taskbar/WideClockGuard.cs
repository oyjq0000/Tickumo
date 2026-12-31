using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace ChinaClock
{
    internal sealed partial class ClockForm
    {
        private Process _wideGuard;
        private EventWaitHandle _wideStop;

        // Keep the updater's single application payload. Never run an unchecked
        // file from the cache, even when a previous launch already populated it.
        private static Process StartWideGuard(string id)
        {
            const string name = "TickumoClockRestore.exe";
            byte[] image;
            using (var resource = typeof(ClockForm).Assembly.GetManifestResourceStream("ChinaClock." + name))
            {
                if (resource == null) throw new FileNotFoundException(name);
                using (var reader = new BinaryReader(resource)) image = reader.ReadBytes((int)resource.Length);
            }
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ChinaClock", "Helpers");
            Directory.CreateDirectory(root);
            UpdateJob.CheckDirectory(root);
            string path = Path.Combine(root, name);
            if (!File.Exists(path) || !MatchesGuard(path, image))
            {
                string temp = Path.Combine(root, id + ".tmp");
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    file.Write(image, 0, image.Length);
                try
                {
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                }
                finally { File.Delete(temp); }
            }
            // Keep the checked image locked against writes and replacement through CreateProcess.
            using (var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!MatchesGuard(path, image)) throw new InvalidDataException(name);
                return Process.Start(new ProcessStartInfo(path, WideOwner.ToInt32().ToString(CultureInfo.InvariantCulture) + " " + id)
                {
                    WorkingDirectory = root,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
        }

        private static bool MatchesGuard(string path, byte[] image)
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 &&
                new FileInfo(path).Length == image.Length && File.ReadAllBytes(path).SequenceEqual(image);
        }

        private bool EnsureWideGuard()
        {
            if (_wideGuard != null) return !_wideGuard.HasExited;
            string id = Guid.NewGuid().ToString("N");
            try
            {
                using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\Tickumo.Ready." + id))
                {
                    _wideStop = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\Tickumo.Stop." + id);
                    _wideGuard = StartWideGuard(id);
                    if (_wideGuard != null && ready.WaitOne(1500) && !_wideGuard.HasExited) return true;
                }
            }
            catch (Exception ex) { Debug.WriteLine(ex); }
            StopWideGuard();
            return false;
        }

        private void StopWideGuard()
        {
            if (_wideStop != null)
            {
                _wideStop.Set();
                _wideStop.Dispose();
                _wideStop = null;
            }
            if (_wideGuard != null)
            {
                _wideGuard.Dispose();
                _wideGuard = null;
            }
        }
    }
}
