using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ChinaClock
{
    // ============================ 日程编辑窗 ============================

    // 编辑和确认同窗显示。Esc 取消、Ctrl+Enter 保存、Enter 换行。
    internal sealed class AgendaEditor : Form
    {
        private readonly DateTime _day;
        private readonly CalendarPanel _owner;
        private readonly TextBox _box;
        private readonly Label _summary;
        private readonly ListBox _preview;
        private QuickAgenda _draft;
        private ComboBox _lead, _repeat;
        private DateTime _inputUtc;
        private CheckBox _recognize;
        private readonly float _scale;
        private int S(int value) { return (int)Math.Round(value * _scale); }
        private readonly PanelPalette P;
        private readonly Color _subC, _closeHotBg;
        private readonly Font _fTitle, _fClose, _fBtn;
        private bool _closeHot;
        private Rectangle _closeRect;
        // 打开时用户看到的当天可编辑条目（规范行）——保存时只删除这份基线里
        // "用户改完不要了"的行，窗口打开期间的外部新增不会被误删（审查 S01）
        private readonly HashSet<string> _baseline;

        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public AgendaEditor(CalendarPanel owner, DateTime day, bool append)
        {
            _owner = owner;
            _day = day.Date;
            _baseline = owner == null ? new HashSet<string>() : AgendaStore.EditableBaseline(_day); // 审查 S01：保存时的三方合并基线
            P = PanelPalette.Load();
            Icon = AppIcon.Shared;          // Alt-Tab 处显示品牌图标
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = P.Back;
            Text = owner == null ? "刻豆 · 快速记日程" : "刻豆 · 日程备忘";
            Rectangle calendar = owner == null ? Screen.FromPoint(Cursor.Position).WorkingArea : owner.CalendarScreenBounds;
            Rectangle wa = Screen.FromRectangle(calendar).WorkingArea;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                _scale = Math.Min(g.DpiX / 96f, Math.Min((wa.Width - 8) / 408f, (wa.Height - 8) / (owner == null ? 410f : 386f)));
            AutoScaleMode = AutoScaleMode.None;
            List<string> recur = owner == null ? new List<string>() : AgendaStore.ForRecurring(_day);
            ClientSize = new Size(S(408), S(owner == null ? 410 : recur.Count > 0 ? 386 : 362));
            UiDraw.EnableCorners(this, () => S(10), () => P);

            // 深浅两套补充色（kimi 规范值）
            Color boxBg = P.Dark ? Color.FromArgb(40, 40, 40) : Color.FromArgb(250, 250, 250);
            Color boxBorder = P.Dark ? Color.FromArgb(72, 72, 72) : Color.FromArgb(216, 216, 216);
            _subC = P.Dark ? Color.FromArgb(168, 168, 168) : Color.FromArgb(107, 107, 107);
            _closeHotBg = P.Dark ? Color.FromArgb(56, 56, 56) : Color.FromArgb(228, 231, 236);
            _fTitle = new Font("Microsoft YaHei UI", S(14), GraphicsUnit.Pixel);
            _fClose = new Font("Segoe UI", S(16), GraphicsUnit.Pixel);
            _fBtn = new Font("Microsoft YaHei UI", S(12), GraphicsUnit.Pixel);
            Disposed += delegate { _fTitle.Dispose(); _fClose.Dispose(); _fBtn.Dispose(); };

            // 编辑容器
            Panel box = new Panel();
            box.Cursor = Cursors.IBeam;
            box.Location = new Point(S(16), S(48));
            box.Size = new Size(S(376), S(132));
            box.Paint += delegate(object s, PaintEventArgs e2)
            {
                Graphics g = e2.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle rb = new Rectangle(0, 0, box.Width - 1, box.Height - 1);
                using (GraphicsPath p = RoundedPath(rb, 6))
                {
                    using (SolidBrush b = new SolidBrush(boxBg)) g.FillPath(b, p);
                    using (Pen pen = new Pen(box.ContainsFocus ? P.Accent : boxBorder)) g.DrawPath(pen, p);
                }
            };
            Controls.Add(box);

            _box = new TextBox();
            _box.BorderStyle = BorderStyle.None;
            _box.Multiline = true;
            _box.ScrollBars = ScrollBars.Vertical;
            _box.Font = _fTitle;
            _box.AccessibleName = "日程内容，每行一条";
            _box.BackColor = boxBg;
            _box.ForeColor = P.Text;
            _box.Location = new Point(S(12), S(10));
            _box.Size = new Size(S(352), S(112));
            if (owner != null) _box.Text = string.Join("\r\n", AgendaStore.ForEditable(_day).ToArray());
            if (append && _box.TextLength > 0) _box.AppendText(Environment.NewLine);
            box.Controls.Add(_box);

            // 示例放到预览区，留出首行给原生光标和输入法。内边距也能点击聚焦。
            box.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) _box.Focus();
            };
            _box.GotFocus += delegate { box.Invalidate(); };
            _box.LostFocus += delegate { box.Invalidate(); };

            _summary = new Label { Font = _fBtn, ForeColor = _subC, BackColor = P.Back,
                Bounds = new Rectangle(S(16), S(190), S(376), S(24)), TextAlign = ContentAlignment.MiddleLeft };
            Controls.Add(_summary);
            _preview = new ListBox { Font = _fBtn, BackColor = P.Back, ForeColor = P.Text,
                BorderStyle = BorderStyle.None, IntegralHeight = false, TabStop = false,
                SelectionMode = SelectionMode.None, DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = S(26), AccessibleName = "保存预览",
                Bounds = new Rectangle(S(16), S(218), S(376), S(78)) };
            _preview.DrawItem += DrawPreview;
            Controls.Add(_preview);
            if (owner == null)
            {
                _repeat = Choice("重复规则", 16, 116, new[] { "不重复", "每天", "每周", "工作日" });
                _lead = Choice("提前提醒", 140, 142, AgendaRuleOptions.LeadLabels);
                _recognize = new CheckBox { Text = "识别时间", Font = _fBtn, ForeColor = P.Text,
                    Checked = true, Bounds = new Rectangle(S(296), S(309), S(98), S(28)) };
                Controls.Add(_recognize);
                _recognize.CheckedChanged += delegate { UpdatePreview(); };
            }
            _box.TextChanged += delegate { _inputUtc = DateTime.UtcNow; UpdatePreview(); };
            _inputUtc = DateTime.UtcNow;
            UpdatePreview();

            // 审查 T07：每年/农历重复条目不再预填进编辑框（保存会复制成一次性副本），
            // 只读提示指引到日程管理修改
            if (recur.Count > 0)
            {
                Label recurTip = new Label();
                recurTip.AutoSize = false;
                recurTip.Size = new Size(S(376), S(22));
                recurTip.Location = new Point(S(16), S(300));
                recurTip.Font = _fBtn;
                recurTip.ForeColor = _subC;
                recurTip.BackColor = P.Back;
                recurTip.AutoEllipsis = true;
                recurTip.Text = "当天另有 " + recur.Count + " 条规则日程，请在「设置 → 日程管理」中修改";
                Controls.Add(recurTip);
            }

            // 底部按钮：保存（主）+ 取消（次）
            RoundButton btnCancel = new RoundButton();
            btnCancel.Text = "取消";
            btnCancel.Font = _fBtn;
            btnCancel.Size = new Size(S(72), S(32));
            btnCancel.Location = new Point(S(232), ClientSize.Height - S(48));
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
            btnSave.Size = new Size(S(80), S(32));
            btnSave.Location = new Point(S(312), ClientSize.Height - S(48));
            btnSave.Primary = true;
            btnSave.Accent = P.Accent;
            btnSave.TextC = Color.White;
            btnSave.Click += delegate { Save(); };
            Controls.Add(btnSave);

            _closeRect = new Rectangle(ClientSize.Width - S(48), S(8), S(32), S(32));

            Location = CenterOnCalendar(calendar, Size, wa);

            Shown += delegate
            {
                _box.Focus();
                _box.SelectionStart = _box.TextLength; // 光标落末尾，避免预填内容呈全选蓝底
                _box.ScrollToCaret();
            };
            if (owner != null) FormClosed += delegate { _owner.EndAgendaEdit(); };
        }

        internal static Point CenterOnCalendar(Rectangle calendar, Size size, Rectangle workingArea)
        {
            var center = new Point(calendar.Left + (calendar.Width - size.Width) / 2,
                calendar.Top + (calendar.Height - size.Height) / 2);
            return CalendarPanel.ClampPanelPosition(center, size, Rectangle.Inflate(workingArea, -4, -4));
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW，与月历一致，区分重叠的同色窗口。
                return cp;
            }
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
            if (Region != null) UiDraw.DrawWindowBorder(g, ClientRectangle, S(10), P);
            // 标题（48px 标题栏，左 16 垂直居中）
            TextRenderer.DrawText(g, _owner == null ? "快速记日程   ·   " + _day.ToString("yyyy 年 M 月 d 日") : _day.ToString("M月d日") + " 日程备忘", _fTitle,
                new Rectangle(S(16), 0, S(300), S(48)), P.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, "Ctrl + Enter 保存", _fBtn,
                new Rectangle(S(16), ClientSize.Height - S(48), S(190), S(32)), _subC,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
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
            if (e.Y < S(48))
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

        private ComboBox Choice(string name, int x, int width, string[] options)
        {
            var combo = new RoundComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
                FillColor = P.SelBg, BorderColor = P.Border, TextColor = P.Text, Accent = P.Accent,
                AccessibleName = name, Font = _fBtn,
                Bounds = new Rectangle(S(x), S(312), S(width), S(28)) };
            combo.Items.AddRange(options);
            combo.SelectedIndex = 0;
            combo.SelectedIndexChanged += delegate { UpdatePreview(); };
            Controls.Add(combo);
            return combo;
        }

        internal static bool HasConflict(IEnumerable<AgendaItem> items)
        {
            var seen = new HashSet<DateTime>();
            foreach (var item in items)
            {
                int minute = AgendaView.Minute(item);
                if (minute < 0) continue;
                DateTime day = WidgetCountdown.NextDay(item, item.Date);
                if (!seen.Add(day.AddMinutes(minute)) || AgendaView.Day(day).Any(a => AgendaView.Minute(a) == minute))
                    return true;
            }
            return false;
        }

        private void UpdatePreview()
        {
            _draft = QuickAgenda.Parse(_day, _box.Lines, _baseline, _inputUtc, MainClock.Zone,
                _recognize == null || _recognize.Checked);
            if (_owner == null)
            {
                foreach (var item in _draft.Items)
                {
                    if (_repeat.SelectedIndex > 0) item.Repeat = _repeat.Text;
                    if (item.Time != null) item.LeadMinutes = AgendaRuleOptions.Leads[_lead.SelectedIndex];
                }
                _lead.Enabled = _draft.Items.Any(i => i.Time != null) || _draft.Items.Count == 0;
            }
            _summary.ForeColor = _draft.Error != null ? P.Red : _subC;
            _summary.Text = _draft.Error != null ? "暂时无法保存"
                : _draft.Items.Count == 0 ? "保存预览  ·  每行一条" : "保存预览  ·  " + _draft.Items.Count + " 条";
            if (_owner == null && _draft.Error == null && _draft.Items.Count > 0)
            {
                if (_draft.Items.Any(i => i.LocalRule)) _summary.Text += "  ·  仅本地";
                if (HasConflict(_draft.Items))
                {
                    _summary.ForeColor = P.Accent;
                    _summary.Text += "  ·  此时已有安排";
                }
            }
            // 自动换行不增加输入行号。
            int line = 1, caret = _box.SelectionStart;
            string text = _box.Text;
            for (int i = 0; i < caret && i < text.Length; i++)
                if (text[i] == '\n') line++;
            _preview.BeginUpdate();
            try
            {
                _preview.Items.Clear();
                int focus = 0;
                for (int i = 0; i < _draft.Items.Count; i++)
                {
                    AgendaItem it = _draft.Items[i];
                    _preview.Items.Add(PreviewDate(it) + "  " + (it.Time ?? "全天") + "  " + it.Text);
                    if (_draft.LineNumbers[i] <= line) focus = i;
                }
                if (_draft.Error != null) focus = _preview.Items.Add(_draft.Error);
                else if (_draft.Items.Count == 0)
                    _preview.Items.Add(_baseline.Count == 0 ? "试试「明天下午3点开会」或「30分钟后取快递」" : "保存后将删除上方已清空的日程");
                _preview.TopIndex = Math.Max(0, focus - 2);
            }
            finally { _preview.EndUpdate(); }
        }

        private static string PreviewDate(AgendaItem it)
        {
            DateTime date = WidgetCountdown.NextDay(it, it.Date);
            return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "  周" + "日一二三四五六"[(int)date.DayOfWeek];
        }

        private void DrawPreview(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _preview.Items.Count) return;
            e.DrawBackground();
            const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix
                | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            Rectangle r = e.Bounds;
            if (e.Index >= _draft.Items.Count)
            {
                TextRenderer.DrawText(e.Graphics, (string)_preview.Items[e.Index], _fBtn, r, _draft.Error != null ? P.Red : _subC, flags);
                return;
            }
            AgendaItem item = _draft.Items[e.Index];
            int dateWidth = S(122), timeWidth = S(56);
            TextRenderer.DrawText(e.Graphics, PreviewDate(item), _fBtn,
                new Rectangle(r.X, r.Y, dateWidth, r.Height), _subC, flags);
            TextRenderer.DrawText(e.Graphics, item.Time ?? "全天", _fBtn,
                new Rectangle(r.X + dateWidth, r.Y, timeWidth, r.Height), item.Time == null ? _subC : P.Accent, flags);
            TextRenderer.DrawText(e.Graphics, item.Text, _fBtn,
                new Rectangle(r.X + dateWidth + timeWidth, r.Y, r.Width - dateWidth - timeWidth, r.Height), P.Text, flags);
        }

        private void Save()
        {
            string validationError;
            // 读取/写盘失败时拒绝覆盖（审查 T02）：保留窗口让用户复制内容，文件未被改动
            if (!AgendaStore.SaveQuickEdit(_day, _draft, _baseline, out validationError))
            {
                MessageBox.Show(this, validationError ?? ("保存失败：日程文件读取或写入异常（" + (AgendaStore.LoadError ?? "IO 错误")
                    + "）。原文件未改动，请稍后重试或直接编辑 agenda.txt。"), "日程备忘", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            CalendarSync.PushSoon();
            if (_owner != null && !_owner.IsDisposed)
            {
                if (_draft.Items.Count > 0 && _draft.Items[0].Date != _day &&
                    _draft.Items.TrueForAll(it => it.Date == _draft.Items[0].Date))
                    _owner.SelectDate(_draft.Items[0].Date);
                _owner.RefreshAgenda();
            }
            Close();
        }
    }
}
