using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ChinaClock
{
    // ============================ 日程编辑窗 ============================

    // 无边框圆角小窗，深浅色跟随面板；视觉规范来自 kimi-cli 讨论：
    // 窗体 344×264 圆角10；标题栏 48（标题 + 32×32 字形关闭钮）；
    // 编辑容器 312×144（底 #FAFAFA/#282828 圆角6，无边框 TextBox 内嵌，空内容显示占位）；
    // 底部 [取消 72×32 次按钮] [保存 80×32 主按钮=强调色]；Esc=取消、Ctrl+Enter=保存、Enter=换行
    internal sealed class AgendaEditor : Form
    {
        private readonly DateTime _day;
        private readonly CalendarPanel _owner;
        private readonly TextBox _box;
        private readonly Label _placeholder;
        private readonly PanelPalette P;
        private readonly Color _subC, _phC, _closeHotBg;
        private readonly Font _fTitle, _fClose, _fBtn;
        private bool _closeHot;
        private Rectangle _closeRect;
        // 打开时用户看到的当天可编辑条目（规范行）——保存时只删除这份基线里
        // "用户改完不要了"的行，窗口打开期间的外部新增不会被误删（审查 S01）
        private readonly HashSet<string> _baseline;

        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public AgendaEditor(CalendarPanel owner, DateTime day)
        {
            _owner = owner;
            _day = day.Date;
            _baseline = AgendaStore.EditableBaseline(_day); // 审查 S01：保存时的三方合并基线
            P = PanelPalette.Load();
            Icon = AppIcon.Shared;          // Alt-Tab 处显示品牌图标
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = P.Back;
            ClientSize = new Size(344, 264);
            using (GraphicsPath p = RoundedPath(new Rectangle(0, 0, 343, 263), 10))
                Region = new Region(p);

            // 深浅两套补充色（kimi 规范值）
            Color boxBg = P.Dark ? Color.FromArgb(40, 40, 40) : Color.FromArgb(250, 250, 250);
            Color boxBorder = P.Dark ? Color.FromArgb(72, 72, 72) : Color.FromArgb(216, 216, 216);
            _subC = P.Dark ? Color.FromArgb(168, 168, 168) : Color.FromArgb(107, 107, 107);
            _phC = P.Dark ? Color.FromArgb(133, 133, 133) : Color.FromArgb(154, 154, 154);
            _closeHotBg = P.Dark ? Color.FromArgb(56, 56, 56) : Color.FromArgb(228, 231, 236);
            _fTitle = new Font("Microsoft YaHei UI", 10.5F);
            _fClose = new Font("Segoe UI", 12F);
            _fBtn = new Font("Microsoft YaHei UI", 9F);

            // 编辑容器
            Panel box = new Panel();
            box.Location = new Point(16, 52);
            box.Size = new Size(312, 144);
            box.Paint += delegate(object s, PaintEventArgs e2)
            {
                Graphics g = e2.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle rb = new Rectangle(0, 0, box.Width - 1, box.Height - 1);
                using (GraphicsPath p = RoundedPath(rb, 6))
                {
                    using (SolidBrush b = new SolidBrush(boxBg)) g.FillPath(b, p);
                    using (Pen pen = new Pen(boxBorder)) g.DrawPath(pen, p);
                }
            };
            Controls.Add(box);

            _box = new TextBox();
            _box.BorderStyle = BorderStyle.None;
            _box.Multiline = true;
            _box.ScrollBars = ScrollBars.Vertical;
            _box.Font = new Font("Microsoft YaHei UI", 10F);
            _box.BackColor = boxBg;
            _box.ForeColor = P.Text;
            _box.Location = new Point(12, 10);
            _box.Size = new Size(288, 124);
            _box.Text = string.Join("\r\n", AgendaStore.ForEditable(_day).ToArray());
            box.Controls.Add(_box);

            // 占位提示：空内容时显示，输入即消失；点击占位聚焦输入框
            _placeholder = new Label();
            _placeholder.Text = "输入日程内容…";
            _placeholder.Font = new Font("Microsoft YaHei UI", 9F);
            _placeholder.ForeColor = _phC;
            _placeholder.BackColor = boxBg;
            _placeholder.AutoSize = false;
            _placeholder.Size = new Size(200, 24);
            _placeholder.Location = new Point(13, 11);
            _placeholder.Cursor = Cursors.IBeam;
            _placeholder.Visible = _box.Text.Length == 0;
            _placeholder.MouseDown += delegate { _box.Focus(); };
            box.Controls.Add(_placeholder);
            _box.TextChanged += delegate { _placeholder.Visible = _box.Text.Length == 0; };

            // 审查 T07：每年/农历重复条目不再预填进编辑框（保存会复制成一次性副本），
            // 只读提示指引到日程管理修改
            List<string> recur = AgendaStore.ForRecurring(_day);
            if (recur.Count > 0)
            {
                Label recurTip = new Label();
                recurTip.AutoSize = false;
                recurTip.Size = new Size(312, 17);
                recurTip.Location = new Point(16, 199);
                recurTip.Font = new Font("Microsoft YaHei UI", 8F);
                recurTip.ForeColor = _subC;
                recurTip.BackColor = P.Back;
                recurTip.AutoEllipsis = true;
                recurTip.Text = "当天还有 " + recur.Count + " 条重复日程（如 " + recur[0] + "）——请在 设置 → 日程管理 中修改";
                Controls.Add(recurTip);
            }

            // 底部按钮：保存（主）+ 取消（次）
            RoundButton btnCancel = new RoundButton();
            btnCancel.Text = "取消";
            btnCancel.Font = _fBtn;
            btnCancel.Size = new Size(72, 32);
            btnCancel.Location = new Point(168, 216);
            btnCancel.Primary = false;
            btnCancel.NeutralBg = P.Back;
            btnCancel.NeutralBorder = boxBorder;
            btnCancel.TextC = _subC;
            btnCancel.Accent = P.Accent;
            btnCancel.Click += delegate { Close(); };
            Controls.Add(btnCancel);

            RoundButton btnSave = new RoundButton();
            btnSave.Text = "保存";
            btnSave.Font = _fBtn;
            btnSave.Size = new Size(80, 32);
            btnSave.Location = new Point(248, 216);
            btnSave.Primary = true;
            btnSave.Accent = P.Accent;
            btnSave.TextC = Color.White;
            btnSave.Click += delegate { Save(); };
            Controls.Add(btnSave);

            _closeRect = new Rectangle(ClientSize.Width - 16 - 32, 8, 32, 32);

            // 定位在面板上方、右对齐；越界夹回工作区
            var wa = Screen.FromControl(owner).WorkingArea;
            Point tl = owner.PointToScreen(Point.Empty);
            int x = tl.X + owner.ClientSize.Width - Width - 12;
            int y = tl.Y - Height - 10;
            Location = new Point(
                Math.Max(wa.Left + 4, Math.Min(x, wa.Right - Width - 4)),
                Math.Max(wa.Top + 4, Math.Min(y, wa.Bottom - Height - 4)));

            Shown += delegate
            {
                _box.Focus();
                _box.SelectionStart = _box.TextLength; // 光标落末尾，避免预填内容呈全选蓝底
            };
            FormClosed += delegate { _owner.EndAgendaEdit(); };
        }

        private static GraphicsPath RoundedPath(Rectangle r, int rad)
        {
            return UiDraw.RoundedPath(r, rad); // 公共实现（UiDraw）
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = RoundedPath(new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1), 10))
            using (Pen pen = new Pen(P.Border))
                g.DrawPath(pen, p);
            // 标题（48px 标题栏，左 16 垂直居中）
            TextRenderer.DrawText(g, _day.ToString("M月d日") + " 日程备忘", _fTitle,
                new Rectangle(16, 0, 240, 48), P.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            // 关闭按钮：轻量字形 ×，悬停补圆角底（不用系统红）
            if (_closeHot)
                using (SolidBrush b = new SolidBrush(_closeHotBg))
                    g.FillPath(b, RoundedPath(_closeRect, 6));
            TextRenderer.DrawText(g, "×", _fClose, _closeRect, _closeHot ? P.Text : _subC,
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
            if (e.Y < 48)
            {
                // 标题栏拖动
                ReleaseCapture();
                SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            if (keyData == (Keys.Control | Keys.Enter)) { Save(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void Save()
        {
            List<string> items = new List<string>();
            foreach (string raw in _box.Lines)
            {
                string t = raw.Trim();
                if (t.Length > 0) items.Add(t);
            }
            // 读取/写盘失败时拒绝覆盖（审查 T02）：保留窗口让用户复制内容，文件未被改动
            if (!AgendaStore.Set(_day, items, _baseline))
            {
                MessageBox.Show("保存失败：日程文件读取或写入异常（" + (AgendaStore.LoadError ?? "IO 错误")
                    + "）。原文件未改动，请稍后重试或直接编辑 agenda.txt。", "日程备忘");
                return;
            }
            FeishuSync.PushSoon(); // 编辑后立即推送飞书（未启用时为空操作）
            _owner.Invalidate();
            Close();
        }
    }
}
