using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ChinaClock
{
    // ============================ 日程管理 / 节假日配置弹窗 ============================

    // U2 结构化编辑：agenda.txt / 节假日覆盖不再让用户手写格式（易错），
    // 改为弹窗内结构化增删改，保存前显示将写入的规范行；纯文本编辑保留为
    // 弹窗内的可选入口。写盘沿用 AgendaStore.WriteFile 的规范格式与
    // CalendarData 覆盖文件格式（ReloadOverrides 即时生效）。

    // 主题化无边框弹窗骨架：圆角、标题栏、×、Esc、拖动（日程/节假日弹窗共用）
    internal abstract class ThemedDialog : Form
    {
        protected readonly PanelPalette P;
        protected float _s;
        private Rectangle _closeRect;
        private bool _closeHot;
        private DialogShade _shade;
        protected Font _fTitle, _fHeading, _fText, _fSub, _fBtn, _fClose;
        private readonly List<Font> _fonts = new List<Font>();

        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        protected ThemedDialog(string title, int w, int h)
        {
            P = PanelPalette.ForSettings();
            Text = title;
            Icon = AppIcon.Shared;          // Alt-Tab 处显示品牌图标（三个结构化弹窗共用）
            FormBorderStyle = FormBorderStyle.None;
            // C5：位置不用 CenterParent——它对非模态 Show(owner) 不生效，且下面
            // CreateGraphics 会提前创建句柄使其失效；OnLoad 里手动居中到 owner
            StartPosition = FormStartPosition.Manual;
            // C6：弹窗组整体可被其他应用覆盖（用户决策）——设置窗与全部结构化弹窗
            // 统一去置顶（同一非置顶层级内，Windows 对模态/owned 窗口自动维持
            // "dialog 在 owner 之前"的组内前后关系，模态语义不变），切到浏览器时
            // 整组沉到后面不再遮挡；ShowInTaskbar=true 供任务栏/Alt-Tab 找回
            //（无边框窗去置顶后若无任务栏按钮也不进 Alt-Tab，会彻底找不到）。
            // 从时钟瞬出的速览浮层（日历面板/单日编辑器/提醒横幅）不在此列，各自保持置顶
            ShowInTaskbar = true;
            TopMost = false;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None;
            _s = 1f;
            try { using (Graphics g = CreateGraphics()) _s = g.DpiX / 96f; } catch { }
            BackColor = P.Back;
            _fTitle = RegFont(SettingsStyle.Title(Scale));
            _fHeading = RegFont(SettingsStyle.Heading(Scale));
            _fText = _fBtn = RegFont(SettingsStyle.Body(Scale));
            _fSub = RegFont(SettingsStyle.Caption(Scale));
            _fClose = RegFont(new Font("Segoe UI", Scale(19), GraphicsUnit.Pixel));
            UiDraw.EnableCorners(this, () => Scale(10), () => P);
            ResizeTo(w, h); // U3：构造期与运行时改尺寸共用同一套计算，避免两份逻辑漂移
        }

        // C5：显示前手动居中到 owner（模态 ShowDialog 与非模态 Show(owner) 通用）。
        // OnLoad 时 owner 已绑定、Rebuild 后的最终尺寸已定、且尚未首次绘制——移动
        // 不产生闪烁。无 owner（--feishu-demo 等自定位入口）保持调用方给的位置
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (Owner != null)
            {
                CenterOnOwner();
                // 只压暗直接父窗。独立打开的编辑器、月历和非模态教程保持可见。
                if (Modal && (Owner is SettingsForm || Owner is ThemedDialog) && Owner.Visible && _shade == null)
                {
                    _shade = new DialogShade(this, Scale(10), P.Dark);
                    _shade.Show(Owner);
                    _shade.Enabled = false;
                }
            }
        }

        protected void CenterOnOwner()
        {
            // 月历窗体含详情卡预留区，只以可见的月历和它所在的屏幕定位。
            CalendarPanel calendar = Owner as CalendarPanel;
            Rectangle ow = calendar == null ? Owner.Bounds : calendar.CalendarScreenBounds;
            Rectangle wa = Screen.FromRectangle(ow).WorkingArea;
            int x = ow.Left + (ow.Width - Width) / 2;
            int y = ow.Top + (ow.Height - Height) / 2;
            // 夹回工作区：owner 贴边或弹窗大于 owner 时不至于跑出屏幕
            Location = new Point(Math.Max(wa.Left, Math.Min(x, wa.Right - Width)),
                Math.Max(wa.Top, Math.Min(y, wa.Bottom - Height)));
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            if (!Visible) RemoveShade();
            base.OnVisibleChanged(e);
        }

        private void RemoveShade()
        {
            if (_shade == null) return;
            _shade.Dispose();
            _shade = null;
        }

        // 与父窗一起最小化、移动和关闭，不抢焦点、不进任务栏，也不截取父窗中的凭据。
        internal sealed class DialogShade : Form
        {
            private readonly Form _parent, _dialog;
            private readonly int _radius;

            internal DialogShade(ThemedDialog dialog, int radius, bool dark)
            {
                _parent = dialog.Owner;
                _dialog = dialog;
                _radius = radius;
                AutoScaleMode = AutoScaleMode.None;
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                BackColor = dark ? Color.Black : Color.FromArgb(21, 18, 34);
                Opacity = dark ? .32 : .15;
                FollowParent(null, EventArgs.Empty);
                _parent.LocationChanged += FollowParent;
                _parent.SizeChanged += FollowParent;
                _dialog.LocationChanged += UpdateClip;
                _dialog.SizeChanged += UpdateClip;
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= 0x08000000 | 0x20; // WS_EX_NOACTIVATE | WS_EX_TRANSPARENT
                    return cp;
                }
            }

            private void FollowParent(object sender, EventArgs e)
            {
                if (_parent.WindowState == FormWindowState.Minimized) return;
                Bounds = _parent.Bounds;
                UpdateClip(sender, e);
            }

            // 遮罩只画在父窗露出的部分。即使系统恢复窗口时调换了同级窗口的顺序，
            // 也不会压暗弹窗或截走它的点击。拖动弹窗和更新日志改变高度时同步裁剪。
            private void UpdateClip(object sender, EventArgs e)
            {
                Region backdrop = UiDraw.WindowRegion(ClientRectangle, _radius);
                Rectangle cutout = _dialog.Bounds;
                cutout.Offset(-Left, -Top);
                if (cutout.IntersectsWith(ClientRectangle))
                    using (Region hole = UiDraw.WindowRegion(cutout, _radius)) backdrop.Exclude(hole);
                Region = backdrop;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _parent.LocationChanged -= FollowParent;
                    _parent.SizeChanged -= FollowParent;
                    _dialog.LocationChanged -= UpdateClip;
                    _dialog.SizeChanged -= UpdateClip;
                }
                base.Dispose(disposing);
            }
        }

        protected void ResizeTo(int w, int h)
        {
            ResizeClient(Scale(w), Scale(h));
        }

        // 内容展开时，底部操作区不能被任务栏挡住。缩回时保持原位。
        protected void ResizeClient(int ww, int hh)
        {
            if (Visible && hh > ClientSize.Height)
            {
                Rectangle area = Screen.FromControl(this).WorkingArea;
                if (Top + hh > area.Bottom) Top = Math.Max(area.Top, area.Bottom - hh);
            }
            ClientSize = new Size(ww, hh);
            _closeRect = new Rectangle(ww - Scale(16) - Scale(32), Scale(8), Scale(32), Scale(32));
            Invalidate(); // 边框与标题按新尺寸重绘
        }

        protected int Scale(int v) { return (int)Math.Round(v * _s); }
        protected Font RegFont(Font f) { _fonts.Add(f); return f; }

        // 底部按钮（与设置窗一致的中性/主按钮）
        protected RoundButton NewBtn(string text, int w, bool primary)
        {
            return RoundButton.SettingsButton(P, _fBtn, text, new Size(Scale(w), Scale(30)), primary);
        }

        // 圆角小徽章（类型/休班标签）
        protected void DrawChip(Graphics g, Rectangle r, string text, Color bg, Color fg)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = UiDraw.RoundedPath(r, r.Height / 2))
            using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, path);
            TextRenderer.DrawText(g, text, _fSub, r, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        // yyyy-MM-dd 日期选择器（杜绝手写日期格式出错）
        protected DateTimePicker MakeDate(DateTime val)
        {
            DateTimePicker d = new DateTimePicker();
            d.Format = DateTimePickerFormat.Custom;
            d.CustomFormat = "yyyy-MM-dd";
            d.Value = val;
            d.Font = _fText;
            d.Size = new Size(Scale(118), Scale(24));
            return d;
        }

        // 文本框外包圆角描边容器（设置窗同款视觉）
        protected Panel NewTextWrap(TextBox tb, int w, int h)
        {
            Panel box = new Panel();
            box.Size = new Size(w, h);
            // 时钟模板切换时输入框会变宽或变窄，右侧圆角也要按新宽度重绘。
            box.SizeChanged += delegate { box.Invalidate(); };
            Color bg = P.FieldBg;
            tb.GotFocus += delegate { box.Invalidate(); };
            tb.LostFocus += delegate { box.Invalidate(); };
            box.Paint += delegate(object s, PaintEventArgs e2)
            {
                Graphics g = e2.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle rb = new Rectangle(0, 0, box.Width - 1, box.Height - 1);
                using (GraphicsPath p = UiDraw.RoundedPath(rb, Scale(6)))
                {
                    using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, p);
                    using (Pen pen = new Pen(tb.Focused ? P.Link : P.FieldBorder)) g.DrawPath(pen, p);
                }
            };
            tb.BorderStyle = BorderStyle.None;
            tb.Font = _fText;
            tb.BackColor = bg;
            tb.ForeColor = P.Text;
            tb.Location = new Point(Scale(10), (h - tb.Height) / 2);
            tb.Width = w - 2 * tb.Left;
            box.Click += delegate { tb.Focus(); };
            box.Controls.Add(tb);
            return box;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Region != null) UiDraw.DrawWindowBorder(g, ClientRectangle, Scale(10), P);
            TextRenderer.DrawText(g, Text, _fTitle, new Rectangle(Scale(16), 0, ClientSize.Width - Scale(64), Scale(48)), P.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (_closeHot)
                using (var path = UiDraw.RoundedPath(_closeRect, Scale(6)))
                using (SolidBrush b = new SolidBrush(P.Hover)) g.FillPath(b, path);
            TextRenderer.DrawText(g, "×", _fClose, _closeRect, _closeHot ? P.Text : P.Sub,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool hot = _closeRect.Contains(e.Location);
            if (hot != _closeHot) { _closeHot = hot; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_closeHot) { _closeHot = false; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (_closeRect.Contains(e.Location)) { Close(); return; }
            if (e.Y < Scale(48))
            {
                // 标题栏拖动（无边框窗）
                ReleaseCapture();
                SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            // 模态窗 FormClosed 后，列表失焦仍会重绘，保存失败也可能再次 ShowDialog。
            // 等子控件销毁后再释放共享字体。
            if (disposing) RemoveShade();
            base.Dispose(disposing);
            if (!disposing) return;
            foreach (Font f in _fonts) f.Dispose();
            _fonts.Clear();
        }
    }
}
