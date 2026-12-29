using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ChinaClock
{
    // 圆角下拉框：闭合时自绘外框；展开时不显示系统列表，改弹自绘列表（圆角、跟随主题、
    // 与菜单同款的悬停和勾选）。Items、SelectedIndex、键盘和辅助功能接口仍是 ComboBox 的。
    internal sealed class RoundComboBox : ComboBox
    {
        private const int WmKeyDown = 0x0100, WmSysKeyDown = 0x0104, WmLButtonDown = 0x0201, WmMouseWheel = 0x020A;
        private const int VkF4 = 0x73, VkDown = 0x28, CbShowDropDown = 0x014F;
        private bool _hot;
        private ListPopup _popup;

        private readonly PanelPalette _p;
        private const int TextInset = 12;
        private const TextFormatFlags FieldFlags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public RoundComboBox() : this(PanelPalette.Load(), 30) { }

        internal RoundComboBox(PanelPalette palette, int height)
        {
            _p = palette;
            FlatStyle = FlatStyle.Flat;
            DropDownStyle = ComboBoxStyle.DropDownList;
            // DropDownList 由原生选择框决定高度。先固定内容高度，再让父控件按实际尺寸居中。
            DrawMode = DrawMode.OwnerDrawFixed;
            ItemHeight = Math.Max(1, height - 6 * SystemInformation.BorderSize.Height);
            Height = height;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AccessibleRole = AccessibleRole.ComboBox; // 本程序的控件默认被报成窗格，显式声明后读屏才认得
        }

        private bool CanOpen { get { return Enabled && Visible && IsHandleCreated && Items.Count > 0 && _popup == null; } }

        internal bool ListOpen { get { return _popup != null; } }

        protected override void WndProc(ref Message m)
        {
            // 点击、F4、Alt+↓ 和展开期间的滚轮都交给自绘列表，不再让系统展开原生列表。
            if (m.Msg == WmLButtonDown && CanOpen) { Focus(); OpenList(); return; }
            if ((m.Msg == WmKeyDown || m.Msg == WmSysKeyDown) && CanOpen && OpensList(m.WParam.ToInt32(), AltHeld(m)))
            { Focus(); OpenList(); return; }
            if (m.Msg == WmMouseWheel)
            {
                if (_popup != null) _popup.ScrollBy(WheelDelta(m) > 0 ? -3 : 3);
                // 收起时让外层页面处理滚轮，避免路过下拉框就改写即时保存的设置。
                else if (Parent != null && Parent.IsHandleCreated)
                    m.Result = SendMessage(Parent.Handle, m.Msg, m.WParam, m.LParam);
                return;
            }
            // 程序或辅助功能设置 DroppedDown：展开请求不交给系统，原生列表从头到尾不出现；
            // 关闭请求照常处理，并顺带收起自绘列表。
            if (m.Msg == CbShowDropDown)
            {
                if (m.WParam == IntPtr.Zero) { base.WndProc(ref m); DismissList(); return; }
                if (CanOpen) { Focus(); OpenList(); }
                return;
            }
            base.WndProc(ref m);
        }

        private static bool AltHeld(Message m) { return (m.LParam.ToInt64() & (1L << 29)) != 0; }

        // 64 位下滚轮增量为负时，系统只把值放在低 32 位、高位补零，ToInt32() 会抛溢出异常；
        // 取高半字并按带符号的 16 位解释。
        private static int WheelDelta(Message m) { return (short)((m.WParam.ToInt64() & 0xFFFFFFFFL) >> 16); }

        // F4 展开，Alt+F4 留给窗口关闭；Alt+↓ 是系统按键消息，按下的是 ↓。
        internal static bool OpensList(int key, bool alt)
        {
            return key == VkF4 ? !alt : key == VkDown && alt;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            // 进程是用 SetProcessDPIAware 声明缩放的，WinForms 不认，DeviceDpi 始终是 96；
            // 圆角、内边距和箭头要按屏幕的实际 DPI 画，否则在高缩放下又挤又小。
            float scale = g.DpiX / 96f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : _p.Back);
            Rectangle bounds = ClientRectangle;
            int radius = Math.Max(4, (int)Math.Round(6 * scale));
            using (GraphicsPath path = UiDraw.RoundedPath(bounds, radius))
            {
                Color fill = Enabled ? _p.FieldBg : _p.BtnBg;
                using (SolidBrush brush = new SolidBrush(fill)) g.FillPath(brush, path);
                Color outline = !Enabled ? _p.Border : Focused && ShowFocusCues ? _p.Accent :
                    ListOpen ? _p.Sub : _hot ? PanelPalette.Blend(_p.FieldBorder, _p.Text, .32f) : _p.FieldBorder;
                using (Pen pen = new Pen(outline)) g.DrawPath(pen, path);
            }

            int padX = (int)Math.Round(TextInset * scale);
            int arrowX = Width - (int)Math.Round(18 * scale);
            string text = SelectedItem != null ? GetItemText(SelectedItem) : Text;
            Rectangle textRect = new Rectangle(padX, 0, Math.Max(0, arrowX - 2 * padX), Height);
            Color foreground = Enabled ? _p.Text : _p.Sub;
            TextRenderer.DrawText(g, text, Font, textRect, foreground, FieldFlags);

            float cy = (Height - 1) / 2f, half = (ListOpen ? -2 : 2) * scale;
            using (Pen arrow = new Pen(_p.Sub, 1.4f * scale))
            {
                arrow.StartCap = LineCap.Round;
                arrow.EndCap = LineCap.Round;
                arrow.LineJoin = LineJoin.Round;
                g.DrawLines(arrow, new[]
                {
                    new PointF(arrowX - 4 * scale, cy - half), new PointF(arrowX, cy + half), new PointF(arrowX + 4 * scale, cy - half)
                });
            }
        }

        // ---- 自绘列表 ----

        private void OpenList()
        {
            if (_popup != null) return;
            _popup = new ListPopup(this);
            _popup.Open();
            Invalidate();
        }

        private void DismissList()
        {
            if (_popup != null) _popup.Dismiss();
        }

        private void PopupClosed()
        {
            _popup = null;
            Invalidate();
        }

        // 兜底：原生列表被别的途径展开时先收起，等这一轮系统处理结束再弹自绘列表
        //（在展开通知里直接弹，原生列表收回鼠标捕获时会把自绘列表关掉）。
        protected override void OnDropDown(EventArgs e)
        {
            SendMessage(Handle, CbShowDropDown, IntPtr.Zero, IntPtr.Zero);
            if (!CanOpen) return;
            try { BeginInvoke((Action)delegate { if (CanOpen) OpenList(); }); }
            catch (InvalidOperationException) { }
        }

        // 展开期间的方向键、Enter、Esc 属于列表：先于窗体的 Esc 关闭和默认按钮处理。
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (_popup != null)
            {
                switch (keyData & Keys.KeyCode)
                {
                    case Keys.Escape:
                    case Keys.F4:
                        _popup.Dismiss();
                        return true;
                    case Keys.Enter:
                        _popup.Commit();
                        return true;
                    case Keys.Down:
                        if ((keyData & Keys.Alt) != 0) _popup.Dismiss();
                        else _popup.Step(1);
                        return true;
                    case Keys.Up:
                        _popup.Step(-1);
                        return true;
                    case Keys.PageDown:
                        _popup.Step(_popup.VisibleRows);
                        return true;
                    case Keys.PageUp:
                        _popup.Step(-_popup.VisibleRows);
                        return true;
                    case Keys.Home:
                        _popup.MoveTo(0);
                        return true;
                    case Keys.End:
                        _popup.MoveTo(Items.Count - 1);
                        return true;
                    case Keys.Tab:
                        _popup.Dismiss();
                        break;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // 列表内只定位，直到回车或点击才应用。
        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            if (_popup != null && !char.IsControl(e.KeyChar))
            {
                _popup.TypeAhead(e.KeyChar);
                e.Handled = true;
            }
            base.OnKeyPress(e);
        }

        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); DismissList(); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); DismissList(); Invalidate(); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); DismissList(); }
        protected override void OnLocationChanged(EventArgs e) { base.OnLocationChanged(e); DismissList(); }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); DismissList(); Invalidate(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); DismissList(); Invalidate(); }
        protected override void OnBackColorChanged(EventArgs e) { base.OnBackColorChanged(e); DismissList(); Invalidate(); }
        protected override void OnHandleDestroyed(EventArgs e) { DismissList(); base.OnHandleDestroyed(e); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hot = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
        protected override void Dispose(bool disposing)
        {
            if (disposing) DismissList();
            base.Dispose(disposing);
        }

        // 让第 index 行留在可视范围内，返回新的首行。
        internal static int KeepVisible(int index, int top, int visible, int count)
        {
            visible = Math.Max(1, Math.Min(visible, count));
            if (index < top) return index;
            if (index >= top + visible) return Math.Max(0, index - visible + 1);
            return top;
        }

        // 纵坐标 y 落在第几行（相对首行）；不在行上返回 -1。
        internal static int RowAt(int y, int rowHeight, int pad, int visible)
        {
            if (y < pad || y >= pad + visible * rowHeight) return -1;
            return (y - pad) / rowHeight;
        }

        // 只在确实需要时向上展开，留出面板内边距，屏幕空间不足时减少行数。
        internal static int FitRows(Rectangle area, Rectangle anchor, int rows, int rowHeight, int pad, int gap, out bool upward)
        {
            int below = Math.Max(0, area.Bottom - anchor.Bottom - gap - 2 * pad) / rowHeight;
            int above = Math.Max(0, anchor.Top - area.Top - gap - 2 * pad) / rowHeight;
            upward = below < Math.Min(rows, 5) && above > below;
            return Math.Max(1, Math.Min(rows, upward ? above : below));
        }

        // 自绘的下拉列表：宿主窗体之上的无边框小窗，展开期间捕获鼠标，点列表外即关闭。
        private sealed class ListPopup : Form
        {
            private const int CsDropShadow = 0x20000, WsExToolWindow = 0x80, WsExTopmost = 0x8;
            private const int WmMouseMove = 0x0200, WmLButtonDown = 0x0201, WmLButtonUp = 0x0202;
            private const int WmMouseWheel = 0x020A, WmCaptureChanged = 0x0215;
            private const int MaxRows = 8;
            private readonly RoundComboBox _owner;
            private readonly PanelPalette _p;
            private readonly float _scale;
            private readonly int _rowH, _pad;
            private int _visible, _top, _cursor, _bar; // _bar：滚动条占位宽度，需要滚动时才大于 0
            private bool _gone, _dragging, _barHot, _pressedRow;
            private int _grabOffset;
            private string _prefix = "";
            private int _lastTyped;
            private Form _host;

            internal int VisibleRows { get { return _visible; } }
            internal int CursorRow { get { return _cursor; } }

            internal ListPopup(RoundComboBox owner)
            {
                _owner = owner;
                _p = owner._p;
                using (Graphics g = owner.CreateGraphics()) _scale = g.DpiX / 96f;
                _rowH = Math.Max(S(32), TextRenderer.MeasureText("国Ag", owner.Font).Height + 2 * S(5));
                _pad = S(4);
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                AutoScaleMode = AutoScaleMode.None;
                DoubleBuffered = true;
                BackColor = _p.Back;
                UiDraw.EnableCorners(this, () => S(8), () => _p);
            }

            private int S(int value) { return (int)Math.Round(value * _scale); }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ClassStyle |= CsDropShadow;
                    // 与系统下拉列表一样置顶：宿主自己是置顶窗口时（日程编辑器），不置顶的列表会被压在它后面。
                    // 直接写进扩展样式而不设 TopMost：那会在句柄创建后补一次 SetWindowPos，宿主收到失焦就把列表关了。
                    cp.ExStyle |= WsExToolWindow | WsExTopmost;
                    return cp;
                }
            }

            // 列表贴着下拉框下方展开；下方放不下且上方更宽裕时向上展开，行数按剩余高度收缩。
            internal void Open()
            {
                Rectangle anchor = _owner.RectangleToScreen(_owner.ClientRectangle);
                Rectangle area = Screen.FromRectangle(anchor).WorkingArea;
                int rows = _owner.Items.Count, widest = 0;
                for (int i = 0; i < rows; i++)
                    // 量自然宽度不能带 EndEllipsis：它和 Size.Empty 一起用时返回的是被省略后的宽度
                    widest = Math.Max(widest, TextRenderer.MeasureText(_owner.GetItemText(_owner.Items[i]), _owner.Font, Size.Empty,
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width);
                bool upward;
                int gap = S(4);
                _visible = FitRows(area, anchor, Math.Min(MaxRows, rows), _rowH, _pad, gap, out upward);
                _bar = rows > _visible ? S(12) : 0;
                int desired = Math.Max(_owner.DropDownWidth, widest + S(TextInset + 30) + _bar);
                int width = Math.Min(area.Width, Math.Max(anchor.Width, Math.Min(desired, S(360))));
                int height = _visible * _rowH + 2 * _pad;
                _top = Math.Max(0, Math.Min(_owner.SelectedIndex - _visible / 2, rows - _visible));
                _cursor = Math.Max(0, _owner.SelectedIndex);
                int y = upward ? anchor.Top - gap - height : anchor.Bottom + gap;
                Bounds = new Rectangle(Math.Max(area.Left, Math.Min(anchor.Left, area.Right - width)),
                    Math.Max(area.Top, Math.Min(y, area.Bottom - height)), width, height);
                _host = _owner.FindForm();
                if (_host != null)
                {
                    _host.Move += HostChanged;
                    _host.Resize += HostChanged;
                    _host.Deactivate += HostDeactivated;
                    Owner = _host;
                }
                Show();
                Capture = true;
            }

            // 关闭并释放。先从下拉框上摘下来，之后的选择变化才不会再回到这里。
            internal void Dismiss()
            {
                if (_gone) return;
                _gone = true;
                if (_host != null)
                {
                    _host.Move -= HostChanged;
                    _host.Resize -= HostChanged;
                    _host.Deactivate -= HostDeactivated;
                }
                if (IsHandleCreated)
                {
                    Capture = false;
                    Close();
                }
                _owner.PopupClosed();
                Dispose();
            }

            internal void Commit()
            {
                int row = _cursor;
                Dismiss();
                if (row >= 0 && row != _owner.SelectedIndex) _owner.SelectedIndex = row;
            }

            internal void Step(int rows) { MoveTo(_cursor + rows); }

            internal void TypeAhead(char key)
            {
                int now = Environment.TickCount;
                string next = key.ToString();
                string prefix = unchecked((uint)(now - _lastTyped)) < 900 ? _prefix + next : next;
                int index = prefix.Length > 1 ? _owner.FindString(prefix, _cursor - 1) : -1;
                if (index < 0)
                {
                    prefix = next;
                    index = _owner.FindString(prefix, _cursor);
                }
                if (index >= 0) MoveTo(index);
                _prefix = index >= 0 ? prefix : "";
                _lastTyped = now;
            }

            internal void MoveTo(int index)
            {
                _prefix = "";
                int rows = _owner.Items.Count;
                _cursor = Math.Max(0, Math.Min(index, rows - 1));
                _top = KeepVisible(_cursor, _top, _visible, rows);
                Invalidate();
            }

            internal void ScrollBy(int rows)
            {
                _top = Math.Max(0, Math.Min(_top + rows, _owner.Items.Count - _visible));
                Invalidate();
            }

            private void HostChanged(object sender, EventArgs e) { Dismiss(); }

            private void HostDeactivated(object sender, EventArgs e) { Dismiss(); }

            // 鼠标消息全部在这里自己处理，不交给 WinForms：它会在松开按键时释放鼠标捕获，
            // 按住移动时还会补发「漏掉的按下」，展开的列表会被这两件事关掉。
            protected override void WndProc(ref Message m)
            {
                switch (m.Msg)
                {
                    case 0x0021: // WM_MOUSEACTIVATE：点击列表不让它变成活动窗口，否则宿主一失焦列表就关了
                        m.Result = (IntPtr)3;
                        return;
                    case WmCaptureChanged:
                        // 鼠标捕获被别处拿走（点了别的程序、别的窗口弹出）时列表随之收起。
                        if (!_gone && !Capture) Dismiss();
                        return;
                    case WmMouseMove:
                        if (_dragging) DragThumb(At(m).Y);
                        else Hover(At(m));
                        return;
                    case WmLButtonDown:
                        Press(At(m));
                        return;
                    case WmLButtonUp:
                        Release(At(m));
                        return;
                    case WmMouseWheel:
                        ScrollBy(WheelDelta(m) > 0 ? -3 : 3);
                        return;
                    case 0x0203: // 双击、右键、中键、侧键：只吞掉，列表照常
                    case 0x0204: case 0x0205: case 0x0206:
                    case 0x0207: case 0x0208: case 0x0209:
                    case 0x020B: case 0x020C: case 0x020D:
                        return;
                }
                base.WndProc(ref m);
            }

            // 指到某一行时高亮跟着走；移出列表后保持原高亮。
            private bool OverBar(Point at)
            {
                return _bar > 0 && ClientRectangle.Contains(at) && at.X >= ClientSize.Width - _bar;
            }

            private int HitRow(Point at)
            {
                if (at.X < _pad || at.X >= ClientSize.Width - _bar - _pad) return -1;
                return RowAt(at.Y, _rowH, _pad, _visible);
            }

            private void Hover(Point at)
            {
                bool overBar = OverBar(at);
                if (_barHot != overBar) { _barHot = overBar; Invalidate(); }
                int row = HitRow(at);
                if (row >= 0) SetCursor(_top + row);
            }

            // 按下：落在滚动条上就拖滑块；落在列表外只收起列表，这次点击不传给下层控件（与系统下拉一致）。
            private void Press(Point at)
            {
                if (OverBar(at))
                {
                    Rectangle thumb = Thumb();
                    _grabOffset = at.Y >= thumb.Top && at.Y < thumb.Bottom ? at.Y - thumb.Top : thumb.Height / 2;
                    _dragging = true;
                    DragThumb(at.Y);
                    return;
                }
                _pressedRow = HitRow(at) >= 0;
                if (!_pressedRow) Dismiss();
            }

            // 松开：落在了某一行上才选中。展开列表的那次点击松开时指针还在下拉框上，列表保持展开。
            private void Release(Point at)
            {
                if (_gone) return;
                if (_dragging) { _dragging = false; _barHot = OverBar(at); Invalidate(); return; }
                int row = HitRow(at);
                if (row < 0) { if (_pressedRow) Dismiss(); return; }
                SetCursor(_top + row);
                Commit();
            }

            // 捕获期间指针多半在列表外，坐标可能是负数：按带符号的 16 位解码。
            private static Point At(Message m)
            {
                int value = unchecked((int)m.LParam.ToInt64());
                return new Point((short)(value & 0xFFFF), (short)((value >> 16) & 0xFFFF));
            }

            private void SetCursor(int index)
            {
                if (index == _cursor) return;
                _cursor = index;
                Invalidate();
            }

            // 滚动条轨道：上下各缩 2px，滑块长度按可视行数占比计算。
            private int TrackTop { get { return _pad + S(2); } }
            private int TrackHeight { get { return Math.Max(1, Height - 2 * TrackTop); } }

            private Rectangle Thumb()
            {
                int height = Math.Max(S(20), TrackHeight * _visible / _owner.Items.Count);
                int max = Math.Max(1, _owner.Items.Count - _visible);
                int top = TrackTop + (int)Math.Round((TrackHeight - height) * (double)_top / max);
                int width = S(_barHot || _dragging ? 6 : 4);
                return new Rectangle(ClientSize.Width - (_bar + width) / 2, top, width, height);
            }

            private void DragThumb(int y)
            {
                int max = _owner.Items.Count - _visible;
                int travel = Math.Max(1, TrackHeight - Thumb().Height);
                _top = Math.Max(0, Math.Min(max, (int)Math.Round((y - TrackTop - _grabOffset) * (double)max / travel)));
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(_p.Back);
                int rows = _owner.Items.Count, current = _owner.SelectedIndex;
                var pill = new Rectangle(_pad, 0, Math.Max(1, ClientSize.Width - 2 * _pad - _bar), _rowH - S(2));
                for (int row = _top; row < Math.Min(rows, _top + _visible); row++)
                {
                    pill.Y = _pad + (row - _top) * _rowH + S(1);
                    bool selected = row == current; // 当前值：强调色底加勾；键盘或鼠标指向的行：悬停底
                    if (selected || row == _cursor)
                        using (GraphicsPath path = UiDraw.RoundedPath(pill, S(5)))
                        using (SolidBrush brush = new SolidBrush(selected ? _p.ChoiceBg : PanelPalette.Blend(_p.Back, _p.Hover, .65f)))
                            g.FillPath(brush, path);
                    TextRenderer.DrawText(g, _owner.GetItemText(_owner.Items[row]), _owner.Font,
                        new Rectangle(S(TextInset), pill.Y, Math.Max(1, ClientSize.Width - _bar - S(TextInset + 30)), pill.Height), _p.Text, FieldFlags);
                    if (selected)
                    {
                        int cx = ClientSize.Width - _bar - S(18), cy = pill.Top + pill.Height / 2;
                        using (Pen pen = new Pen(_p.Accent, Math.Max(1.5f, _scale * 1.5f)))
                        {
                            pen.StartCap = pen.EndCap = LineCap.Round;
                            g.DrawLines(pen, new[] { new Point(cx - S(4), cy), new Point(cx - S(1), cy + S(3)), new Point(cx + S(5), cy - S(3)) });
                        }
                    }
                }
                if (_bar > 0)
                {
                    Rectangle thumb = Thumb();
                    using (SolidBrush brush = new SolidBrush(_barHot || _dragging ? _p.Sub : PanelPalette.Blend(_p.Dim, _p.Sub, .42f)))
                    using (GraphicsPath path = UiDraw.RoundedPath(thumb, thumb.Width / 2)) g.FillPath(brush, path);
                }
                UiDraw.DrawWindowBorder(g, ClientRectangle, S(8), _p);
            }
        }
    }
}
