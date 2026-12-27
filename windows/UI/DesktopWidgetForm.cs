using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ChinaClock
{
    // 每个组件只拥有自己的窗口。与任务栏、伙伴动画、额度查询的生命周期相互独立。
    internal sealed partial class DesktopWidgetForm : Form
    {
        private readonly ClockForm _clock;
        private readonly WidgetKind _kind;
        private readonly float _dpi;
        private float _scale;
        private WidgetStyle _style;
        private bool _snapGuide, _wholeGroup;
        internal int Index { get { return (int)_kind; } }
        internal int Gap { get { return (int)Math.Round(14 * _dpi); } }
        internal bool Dragging { get { return _dragging; } }
        internal char Token { get { return (char)('0' + Index); } }
        private readonly ThemedMenu _menu;
        private DateTime? _contextDay;
        private PanelPalette P;
        private readonly RoundedSurface _surface = new RoundedSurface();
        private Point _dragStart, _dragOrigin;
        private bool _dragging, _moved, _peek, _folded, _expandedBeforePeek;
        private int _edge; // -1 左、1 右
        private Rectangle _work;
        internal static readonly string[] Names = { "今日小卡", "倒数日", "常驻月历" };
        private int S(int value) { return (int)Math.Round(value * _scale); }
        internal bool MenuVisible { get { return _menu.Visible || _styling; } }

        [DllImport("user32.dll")] private static extern IntPtr SetActiveWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int command);
        private const int ExStyle = -20, Transparent = 0x20, Layered = 0x80000;
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetStyle(IntPtr h, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetStyle(IntPtr h, int index, int value);
        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr handle, int relation);
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, int flags);

        internal DesktopWidgetForm(ClockForm clock, WidgetKind kind)
        {
            _clock = clock;
            _kind = kind;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            Text = Brand.DisplayName + " · " + Names[(int)kind];
            AccessibleName = Text;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) _dpi = _scale = g.DpiX / 96f;
            _menu = new ThemedMenu(this);
            _menu.Opening += delegate(System.Object sender, System.ComponentModel.CancelEventArgs args)
            {
                // 工具窗平时不激活。右键时给菜单明确的宿主，避免上个弹窗关闭后立即丢失焦点。
                SetActiveWindow(Handle);
                PopulateMenu();
                args.Cancel = false;
            };
            // 菜单打开期间推迟的重排（见 LayoutWidgets），关闭后在这里补做。
            _menu.Closed += delegate { PlaceBehindApps(); _clock.LayoutWidgets(); };
            _hoverDelay.Tick += delegate { PreviewDate(); };
            ContextMenuStrip = _menu;
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Layered | 0x80 | 0x08000000; // TOOLWINDOW / NOACTIVATE
                return cp;
            }
        }

        internal void Configure()
        {
            ClearPreview();
            _style = Settings.Widgets.Style(Index);
            P = PanelPalette.Load();
            BackColor = P.Back;
            _peek = false;
            ClientSize = MeasureCard(Screen.FromPoint(Home).WorkingArea);
            Reposition(Home);
            SetPeek(false);
        }

        internal void DockAfterDrag() { Reposition(Location); }

        internal bool DisplayAvailable
        {
            get
            {
                string device = Settings.Widgets.Devices[Index];
                return string.IsNullOrEmpty(device) || Screen.AllScreens.Any(s => s.DeviceName == device);
            }
        }

        internal Point Home
        {
            get
            {
                var w = Settings.Widgets;
                var pos = w.Locations[Index];
                var screen = Screen.PrimaryScreen;
                if (pos.HasValue && !string.IsNullOrEmpty(w.Devices[Index]))
                {
                    var saved = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == w.Devices[Index]);
                    if (saved != null)
                        return RestoreHome(saved.WorkingArea, w.SavedWork[Index], w.Offsets[Index], Size);
                    // 显示器离线时临时放回主屏，不覆盖原位置。
                    pos = null;
                }
                return pos ?? new Point(screen.WorkingArea.Right - Width - 2 * Gap, screen.WorkingArea.Top + 2 * Gap);
            }
        }

        // WinForms 使用系统 DPI 坐标。按屏幕可用空间变化平移锚点，不二次缩放 Windows 已换算的窗口。
        internal static Point RestoreHome(Rectangle work, Size previous, Point offset, Size card)
        {
            if (!previous.IsEmpty && previous != work.Size)
            {
                offset.X = RestoreAxis(offset.X, previous.Width, work.Width, card.Width);
                offset.Y = RestoreAxis(offset.Y, previous.Height, work.Height, card.Height);
            }
            return Clamp(new Point(work.Left + offset.X, work.Top + offset.Y), card, work);
        }

        private static int RestoreAxis(int distance, int before, int after, int length)
        {
            if (distance <= 0 || before <= length || after <= length) return 0;
            return (int)Math.Round(Math.Min(distance, before - length) * (double)(after - length) / (before - length));
        }

        internal void FitWorkArea(Rectangle work)
        {
            if (work == _work || _dragging || WindowState == FormWindowState.Minimized) return;
            ClientSize = MeasureCard(work);
            ClearPreview();
        }

        internal void RememberPosition()
        {
            var w = Settings.Widgets;
            Screen screen = Screen.FromRectangle(Bounds);
            w.Locations[Index] = Location;
            w.Devices[Index] = screen.DeviceName;
            w.SavedWork[Index] = screen.WorkingArea.Size;
            w.Offsets[Index] = new Point(Left - screen.WorkingArea.X, Top - screen.WorkingArea.Y);
        }

        internal void Place(Point point, bool overflow = false)
        {
            if (point != Location || _work != Screen.FromPoint(point).WorkingArea) Reposition(point, overflow);
        }

        internal static Point Clamp(Point pos, Size size, Rectangle work)
        {
            return new Point(Math.Max(work.Left, Math.Min(work.Right - size.Width, pos.X)),
                Math.Max(work.Top, Math.Min(work.Bottom - size.Height, pos.Y)));
        }

        private void Reposition(Point pos, bool overflow = false)
        {
            Rectangle work = Screen.FromPoint(pos).WorkingArea;
            FitWorkArea(work);
            _work = work;
            // 列放不下时的降级位置允许向下溢出，只钳制横向与上缘，避免被拉回后与已放置的卡重叠。
            Location = overflow ? new Point(Math.Max(_work.Left, Math.Min(_work.Right - Width, pos.X)),
                Math.Max(_work.Top, pos.Y)) : Clamp(pos, Size, _work);
            _edge = 0;
            if (_style.AutoHide)
            {
                if (Left <= _work.Left + S(10)) { _edge = -1; Left = _work.Left; }
                else if (Right >= _work.Right - S(10)) { _edge = 1; Left = _work.Right - Width; }
            }
            // 重排不改变贴边状态；已折叠的标签保持折叠，避免高度变化时闪现整卡。
            Fold(_folded && _edge != 0);
        }

        // 只收窄可见区域，不把大半个窗体移到相邻显示器。
        private void Fold(bool folded)
        {
            _folded = folded;
            if (folded) ClearPreview();
            if (_surface.Fallback)
                Region = folded ? new Region(EdgeTab()) : UiDraw.WindowRegion(ClientRectangle, S(_style.Radius));
            Invalidate();
        }

        private Rectangle EdgeTab()
        {
            int width = S(6);
            return new Rectangle(_edge < 0 ? 0 : Width - width, (Height - S(54)) / 2, width, S(54));
        }

        internal void SetPeek(bool value)
        {
            // 临时查看结束只收起查看期间做的展开，查看前已展开的今日小卡保持原状。
            if (_peek && !value && _expanded && !_expandedBeforePeek) ExpandToday(false);
            if (value && !_peek)
            {
                _expandedBeforePeek = _expanded;
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            }
            _peek = value;
            if (_folded && value) Fold(false);
            var options = _style;
            // WinForms 重复写 TopMost=false 也会把普通窗口提到前面。
            bool pin = value || options.Pinned;
            if (TopMost != pin)
            {
                TopMost = pin;
                if (!pin) PlaceBehindApps();
            }
            int style = GetStyle(Handle, ExStyle);
            int target = options.ClickThrough && !value ? style | Transparent : style & ~Transparent;
            if (target != style) SetStyle(Handle, ExStyle, target);
            _surface.Opacity = (byte)(value ? 255 : (255 * options.Opacity + 50) / 100);
            if (_surface.Fallback) SetLayeredWindowAttributes(Handle, 0, _surface.Opacity, 2);
            Invalidate();
        }

        private void PlaceBehindApps()
        {
            if (TopMost || !Visible || !IsHandleCreated || Disposing) return;
            // 紧贴桌面上方。临时查看期间原来的前台窗口可能已关闭，不能依赖旧句柄。
            const int keepBounds = 0x13; // SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE
            IntPtr shell = GetShellWindow();
            IntPtr above = shell == IntPtr.Zero ? IntPtr.Zero : GetWindow(shell, 3); // GW_HWNDPREV
            if (above == Handle) return;
            if (above == IntPtr.Zero || (GetStyle(above, ExStyle) & 8) != 0 ||
                !SetWindowPos(Handle, above, 0, 0, 0, 0, keepBounds))
                SetWindowPos(Handle, new IntPtr(1), 0, 0, 0, 0, keepBounds); // HWND_BOTTOM
        }

        internal void CheckVisibility(bool fullscreen, Point cursor)
        {
            if (fullscreen)
            {
                if (Visible) { ClearPreview(); Hide(); }
                return;
            }
            if (!Visible) { Show(); PlaceBehindApps(); }
            if (_dragging || MenuVisible) return;
            if (WindowState == FormWindowState.Minimized)
            {
                RestoreOnDesktop();
                _clock.LayoutWidgets();
            }
            var work = Screen.FromRectangle(Bounds).WorkingArea;
            if (work != _work)
            {
                ClientSize = MeasureCard(work);
                Reposition(Clamp(Location, Size, work));
            }
            if (_edge == 0 || _peek) return;
            bool fold = !(_folded ? RectangleToScreen(EdgeTab()) : Bounds).Contains(cursor);
            if (fold != _folded) Fold(fold);
        }

        internal void RestoreOnDesktop()
        {
            if (!Visible || _dragging || MenuVisible) return;
            if (WindowState == FormWindowState.Minimized) ShowWindow(Handle, 4);
            PlaceBehindApps();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            // 记住按下时的日期，避免弹出菜单时鼠标已经移到相邻日期。
            _contextDay = e.Button == MouseButtons.Right && !_folded ? HitDay(e.Location) : (DateTime?)null;
            if (e.Button != MouseButtons.Left || _folded) return;
            ClearPreview();
            _wholeGroup = (ModifierKeys & Keys.Shift) != 0;
            _resizeEdge = EdgeAt(e.Location);
            HoverEdge(_resizeEdge);
            _resizeStart = Bounds;
            _dragStart = PointToScreen(e.Location);
            _dragOrigin = Location;
            _dragging = true;
            _moved = false;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_dragging)
            {
                HoverEdge(EdgeAt(e.Location));
                if (_hoverEdge == AnchorStyles.None) TrackDate(e.Location);
                else ClearPreview();
                return;
            }
            Point p = PointToScreen(e.Location);
            int dx = p.X - _dragStart.X, dy = p.Y - _dragStart.Y;
            if (!_moved && Math.Abs(dx) < Dip(4) && Math.Abs(dy) < Dip(4)) return;
            if (_resizeEdge != AnchorStyles.None) { ResizeCard(dx, dy); return; }
            if (!_moved) _clock.BeginWidgetDrag(this, _wholeGroup);
            _moved = true;
            bool guide = _clock.MoveWidget(this, new Point(_dragOrigin.X + dx, _dragOrigin.Y + dy),
                Screen.FromPoint(p).WorkingArea, S(8), (ModifierKeys & Keys.Alt) == 0);
            if (_snapGuide != guide) { _snapGuide = guide; Invalidate(); }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && _dragging)
            {
                _dragging = false;
                if (_resizeEdge != AnchorStyles.None) { FinishResize(false); return; }
                if (_moved) { _snapGuide = false; _clock.FinishWidgetDrag(this, false); Invalidate(); }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !_dragging) return;
            _dragging = false;
            Capture = false;
            if (_resizeEdge != AnchorStyles.None) { FinishResize(true); return; }
            if (_moved)
            {
                _snapGuide = false;
                _clock.FinishWidgetDrag(this, true);
                Invalidate();
            }
            else if (ClientRectangle.Contains(e.Location)) HandleClick(e.Location);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _surface.Dispose();
                _hoverDelay.Dispose();
                _preview.Dispose();
                if (_menu != null) _menu.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
