using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed partial class ClockForm
    {
        // 主窗继续接收系统广播、计时和处理菜单。仅表盘以刻豆进程自己的子窗口创建。
        private sealed class EmbeddedClock : Control
        {
            private readonly IntPtr _taskbar;

            internal EmbeddedClock(IntPtr taskbar)
            {
                _taskbar = taskbar;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                SetStyle(ControlStyles.Selectable, false);
                AccessibleName = Brand.DisplayName + "时钟";
                Visible = false;
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.Parent = _taskbar;
                    cp.Style |= 0x40000000 | 0x04000000; // WS_CHILD | WS_CLIPSIBLINGS
                    cp.ExStyle |= 0x08000000 | 0x00000004; // WS_EX_NOACTIVATE | WS_EX_NOPARENTNOTIFY
                    return cp;
                }
            }
        }

        [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        private EmbeddedClock _embedded;
        private volatile IntPtr _childHwnd;
        private volatile bool _waitingForSpace;
        private bool _systemClockHidden;
        private Rectangle _gap;
        private int _layoutVersion;
        private bool _measuringTaskbarSpace;
        private string _taskbarStatus = "漂浮显示";
        internal string TaskbarStatus { get { return _taskbarStatus; } }
        private Control ClockSurface { get { return _embedded ?? (Control)this; } }
        private bool ClockVisible
        {
            get
            {
                return !_waitingForSpace && (_embedded != null || Visible)
                    && ClockSurface.IsHandleCreated && IsWindowVisible(ClockSurface.Handle);
            }
        }

        private void SetTaskbarStatus(string message)
        {
            if (_taskbarStatus == message) return;
            _taskbarStatus = message;
            if (_settings != null && !_settings.IsDisposed) _settings.RefreshTaskbarStatus();
        }

        private void ReleaseChild()
        {
            if (_embedded == null) return;
            EmbeddedClock old = _embedded;
            _childHwnd = IntPtr.Zero;
            _embedded = null;
            _tip.SetToolTip(old, null);
            old.ContextMenuStrip = null;
            old.Dispose();
        }

        private int TargetWidth()
        {
            int width = Settings.EmbedInTaskbar ? Settings.TaskbarWidth : 120;
            uint dpi;
            try { dpi = GetDpiForWindow(_trayHwnd); }
            catch (EntryPointNotFoundException) { dpi = 0; }
            if (dpi == 0)
                using (Graphics graphics = CreateGraphics()) dpi = (uint)graphics.DpiX;
            return (int)Math.Round(width * dpi / 96.0);
        }

        private void WaitForSpace()
        {
            _waitingForSpace = true;
            _lastFitSig = "";
            _anchorTray = _trayRect;
            _anchorClock = Rectangle.Empty;
            ReleaseChild();
            if (!_keepTopRunning) Bounds = new Rectangle(-32000, -32000, 1, 1);
            UpdateClockVisibility(GetForegroundWindow());
            if (_trayRect.IsEmpty) SetTaskbarStatus("等待 Windows 任务栏");
            else if (_trayRect.Width <= _trayRect.Height) SetTaskbarStatus("仅支持水平任务栏，可从托盘打开刻豆");
            else if (_trayHidden) SetTaskbarStatus("等待任务栏展开后检测空白");
            else if (_lastProbeAt == DateTime.MinValue) SetTaskbarStatus("正在检测任务栏空白");
            else SetTaskbarStatus("未找到可用空白，可从托盘打开刻豆");
        }

        private bool PlaceChild(Rectangle target)
        {
            if (_trayHwnd == IntPtr.Zero || target.Width <= 0 || target.Height <= 0) return false;
            try
            {
                IntPtr previous = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(_trayHwnd));
                if (previous == IntPtr.Zero) return false;
                try
                {
                    RECT mapped = new RECT
                    {
                        Left = target.Left,
                        Top = target.Top,
                        Right = target.Right,
                        Bottom = target.Bottom
                    };
                    RECT client;
                    if (!GetClientRect(_trayHwnd, out client)) return false;
                    // target uses screen coordinates. Map the whole rectangle into the
                    // taskbar client area so non-client offsets and RTL layout are handled
                    // by Windows instead of inferred from WINDOWINFO's mixed rectangles.
                    MapWindowPoints(GetDesktopWindow(), _trayHwnd, ref mapped, 2);
                    int width = mapped.Right - mapped.Left;
                    int height = mapped.Bottom - mapped.Top;
                    if (mapped.Left < client.Left || mapped.Top < client.Top
                        || mapped.Right > client.Right || mapped.Bottom > client.Bottom
                        || width <= 0 || height <= 0)
                        return false;
                    if (_embedded != null && (_childHwnd == IntPtr.Zero || GetParent(_childHwnd) != _trayHwnd))
                        ReleaseChild();
                    if (_embedded == null)
                    {
                        _embedded = new EmbeddedClock(_trayHwnd);
                        _embedded.BackColor = _bg;
                        _embedded.Paint += delegate(object sender, PaintEventArgs e)
                        {
                            DrawClockFace(e.Graphics, ((Control)sender).ClientRectangle);
                        };
                        _embedded.MouseUp += delegate(object sender, MouseEventArgs e) { HandleClockClick(e); };
                        _embedded.ContextMenuStrip = ContextMenuStrip;
                        _embedded.HandleDestroyed += delegate(object sender, EventArgs e)
                        {
                            if (_embedded != sender) return;
                            _childHwnd = IntPtr.Zero;
                            _waitingForSpace = true;
                            _lastFitSig = "";
                        };
                        _childHwnd = _embedded.Handle;
                    }
                    if (GetParent(_childHwnd) != _trayHwnd) return false;
                    _tip.SetToolTip(_embedded, _lastTipText);
                    return SetWindowPos(_childHwnd, IntPtr.Zero, mapped.Left, mapped.Top,
                        width, height, SWP_NOACTIVATE);
                }
                finally { SetThreadDpiAwarenessContext(previous); }
            }
            catch (EntryPointNotFoundException) { return false; }
            catch (Win32Exception) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        private void PlaceClock(Rectangle target)
        {
            _anchorClock = target;
            _anchorTray = _trayRect;
            _waitingForSpace = false;
            if (_systemClockHidden && Settings.EmbedInTaskbar && !PlaceChild(target))
            {
                WaitForSpace();
                SetTaskbarStatus("植入失败，表盘已隐藏，可从托盘打开刻豆");
                return;
            }
            if (_systemClockHidden && Settings.EmbedInTaskbar)
            {
                if (IsWindowVisible(Handle)) ShowWindow(Handle, SW_HIDE);
                string position = _trayRect.Right - target.Right <= Math.Max(16, _trayRect.Height / 3)
                    ? "任务栏右端" : "托盘左侧";
                SetTaskbarStatus("已植入" + position + "，实际宽度 " + target.Width + " 像素");
            }
            else
            {
                ReleaseChild();
                if (Bounds != target) Bounds = target;
                string status = _systemClockHidden ? "在任务栏空白处漂浮" : "漂浮显示";
                if (Settings.EmbedInTaskbar)
                    status = _systemClockHidden ? "任务栏未接受子窗口，已回退到漂浮" : "漂浮显示，请先隐藏系统时钟";
                SetTaskbarStatus(status);
            }
            ClockSurface.Invalidate();
            UpdateClockVisibility(GetForegroundWindow());
        }

        private void ResetSpace()
        {
            _layoutVersion++;
            _gap = Rectangle.Empty;
            _nativeRect = Rectangle.Empty;
            _lastFitSig = "";
            _lastProbeAt = DateTime.MinValue;
            _probeRetries = 0;
            ReleaseChild();
        }
    }
}
