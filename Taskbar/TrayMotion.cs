using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed partial class ClockForm
    {
        const int LocationChange = 0x800B;
        IntPtr _motionHook, _watchedTray;
        volatile bool _trayHidden;
        bool _measureOnReveal;
        Rectangle _anchorTray, _anchorClock;
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr hwnd, out int pid);

        // Explorer leaves a thin activation strip on the edge when auto-hidden.
        internal static bool TrayExposed(Rectangle tray, Rectangle monitor)
        {
            var clipped = Rectangle.Intersect(tray, monitor);
            return clipped.Width > 2 && clipped.Height > 2;
        }

        internal static Rectangle Follow(Rectangle clock, Rectangle origin, Rectangle current)
        {
            clock.Offset(current.Left - origin.Left, current.Top - origin.Top);
            return clock;
        }

        void WatchTray()
        {
            if (_motionHook != IntPtr.Zero) UnhookWinEvent(_motionHook);
            _motionHook = IntPtr.Zero;
            _watchedTray = _trayHwnd;
            int pid;
            if (_watchedTray == IntPtr.Zero || _hookProc == null) return;
            int thread = GetWindowThreadProcessId(_watchedTray, out pid);
            if (thread != 0)
                _motionHook = SetWinEventHook(LocationChange, LocationChange, IntPtr.Zero,
                    _hookProc, pid, thread, WINEVENT_OUTOFCONTEXT);
        }

        // Only the UI thread changes the clock. Always use the latest geometry,
        // even when several animation events arrive in the same message batch.
        bool SyncTray(IntPtr clock)
        {
            if (TaskbarLayout.PretendDock.HasValue || _anchorTray.IsEmpty) return true;
            RECT r;
            if (_trayHwnd == IntPtr.Zero || !GetWindowRect(_trayHwnd, out r) || !IsWindowVisible(_trayHwnd))
            {
                _trayHidden = true;
                return false;
            }
            var tray = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            Rectangle monitor = Screen.PrimaryScreen.Bounds;
            _trayHidden = !TrayExposed(tray, monitor);
            if (_trayHidden)
            {
                _measureOnReveal = _systemClockHidden || _nativeRect.IsEmpty;
                return false;
            }
            if (_measureOnReveal && monitor.Contains(tray))
            {
                _measureOnReveal = false;
                if (_systemClockHidden || _nativeRect.IsEmpty) ReprobeAsync(true);
            }
            // 子窗口跟随父窗口移动，重复设置屏幕坐标会让表盘偏移两次。
            if (_waitingForSpace || _childHwnd != IntPtr.Zero) return true;
            Rectangle target = Follow(_anchorClock, _anchorTray, tray);
            if (Bounds.Location != target.Location)
                SetWindowPos(clock, HWND_TOPMOST, target.X, target.Y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
            return true;
        }

        internal static byte NotificationShortcutKey(int windowsBuild)
        {
            return (byte)(windowsBuild >= 22000 ? 0x4E : 0x41); // Win11 Win+N, Win10 Win+A
        }

        // Called only from an explicit menu or click action. Leave the system shortcut unregistered.
        [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        void OpenNotifications()
        {
            if (_panel != null && !_panel.IsDisposed) _panel.Close();
            BeginInvoke((MethodInvoker)delegate {
                byte notificationKey = NotificationShortcutKey(TaskbarLayout.WindowsBuild);
                foreach (int key in new int[] { 0x10, 0x11, 0x12, 0x5B, 0x5C, notificationKey })
                    if (GetAsyncKeyState(key) < 0) return;
                keybd_event(0x5B,0,1,UIntPtr.Zero);
                keybd_event(notificationKey,0,0,UIntPtr.Zero);
                keybd_event(notificationKey,0,2,UIntPtr.Zero);
                keybd_event(0x5B,0,3,UIntPtr.Zero);
            });
        }
    }
}
