using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace ChinaClock
{
    internal sealed partial class ClockForm
    {
        private readonly object _wideGuardLock = new object();
        private Process _wideGuard;
        private int _wideGuardPid;
        private DateTime _wideGuardStarted, _wideGuardRetryAt;
        private EventWaitHandle _wideStop;
        private string _wideStopName;

        // The UI thread also receives tray/fullscreen callbacks. Avoid pumping
        // messages in the middle of a guard check or the startup handshake.
        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(SafeHandle handle, uint milliseconds);
        private const uint GuardWaitTimeout = 258;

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
            return TryArmWideGuard(StartWideGuard);
        }

        // A lost managed handle does not mean the helper has exited. Reopen
        // only the original process, never a later user of the same PID.
        private bool WideGuardAlive()
        {
            if (_wideGuard == null) return false;
            try
            {
                return WaitForSingleObject(_wideGuard.SafeHandle, 0) == GuardWaitTimeout;
            }
            catch (InvalidOperationException) // includes ObjectDisposedException
            {
                Process reopened = Process.GetProcessById(_wideGuardPid);
                try
                {
                    if (reopened.StartTime != _wideGuardStarted ||
                        WaitForSingleObject(reopened.SafeHandle, 0) != GuardWaitTimeout) return false;
                    _wideGuard.Dispose();
                    _wideGuard = reopened;
                    return true;
                }
                finally { if (_wideGuard != reopened) reopened.Dispose(); }
            }
        }

        private bool TryArmWideGuard(Func<string, Process> start)
        {
            lock (_wideGuardLock)
            {
                if (DateTime.UtcNow < _wideGuardRetryAt || (_wideGuard == null && _wideStop != null)) return false;
                try
                {
                    if (WideGuardAlive()) return true;
                    StopWideGuard();
                    string id = Guid.NewGuid().ToString("N");
                    using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\Tickumo.Ready." + id))
                    {
                        _wideStopName = @"Local\Tickumo.Stop." + id;
                        var stop = _wideStop = new EventWaitHandle(false, EventResetMode.ManualReset, _wideStopName);
                        var process = start(id);
                        // A reentrant Stop already signalled this launch. Do not
                        // publish a cancelled process over a newer guard.
                        if (stop != _wideStop)
                        {
                            if (process != null) process.Dispose();
                            return false;
                        }
                        _wideGuard = process;
                        if (process != null && WaitForSingleObject(ready.SafeWaitHandle, 1500) == 0 &&
                            WaitForSingleObject(process.SafeHandle, 0) == GuardWaitTimeout)
                        {
                            _wideGuardPid = process.Id;
                            _wideGuardStarted = process.StartTime;
                            return true;
                        }
                    }
                }
                catch (Exception ex) { Debug.WriteLine(ex); }
                StopWideGuard();
                _wideGuardRetryAt = DateTime.UtcNow.AddSeconds(4);
                return false;
            }
        }

        private void StopWideGuard()
        {
            lock (_wideGuardLock)
            {
                using (var process = _wideGuard)
                using (var stop = _wideStop)
                {
                    string name = _wideStopName;
                    _wideStopName = null;
                    _wideStop = null;
                    _wideGuardPid = 0;
                    _wideGuardStarted = default(DateTime);
                    _wideGuard = null;
                    if (stop == null) return;
                    try { stop.Set(); }
                    catch (ObjectDisposedException)
                    {
                        // The helper holds the other end of this named event.
                        try { using (var signal = EventWaitHandle.OpenExisting(name)) signal.Set(); }
                        catch (WaitHandleCannotBeOpenedException) { } // already gone
                    }
                }
            }
        }
    }
}
