using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ChinaClock
{
    // 任务栏时间的统一设置入口：字号、显示内容和格式共用一份实时预览。
    // 所有更改即时保存；「完成」只负责关闭弹窗。
    internal sealed class TaskbarTimeDialog : ThemedDialog
    {
        private readonly ClockForm _clock;
        private readonly Timer _refreshTimer;
        private ComboBox _cboClockFontSize;
        private CheckBox _cbSeconds, _cbWeekday, _cbDateLine;
        private TextBox _tbFormat, _tbDate;
        private ComboBox _template;
        private Label _status, _display;
        private RoundButton _done;
        private Control[] _compactOptions;
        private bool _invalid;
        private DbPanel _preview;
        private bool _building;
        private readonly Font[] _previewFonts;
        private RoundButton[] _formatButtons;
        private readonly string[] _formatValues = { "", "HH:mm", "HH:mm:ss" };

        public TaskbarTimeDialog(ClockForm clock) : base("任务栏时间", 440, 505)
        {
            _clock = clock;
            _previewFonts = new[]
            {
                RegFont(new Font("Microsoft YaHei UI", 15F, FontStyle.Bold)),
                RegFont(new Font("Microsoft YaHei UI", 17F, FontStyle.Bold)),
                RegFont(new Font("Microsoft YaHei UI", 19F, FontStyle.Bold))
            };

            BuildContent();
            _refreshTimer = new Timer { Interval = 1000 };
            _refreshTimer.Tick += delegate { if (_preview != null && !_preview.IsDisposed) _preview.Invalidate(); };
            _refreshTimer.Start();
        }

        private void BuildContent()
        {
            _building = true;
            try
            {
                _preview = new DbPanel
                {
                    AccessibleName = "任务栏时钟预览",
                    Location = new Point(Scale(20), Scale(58)),
                    Size = new Size(Scale(400), Scale(64)),
                    BackColor = P.BtnBg
                };
                _preview.Paint += PaintPreview;
                Controls.Add(_preview);

                _status = MakeLabel("", _fSub, P.Sub, 20, 130);
                Controls.Add(_status);
                _template = new RoundComboBox
                {
                    Font = _fText, Size = new Size(Scale(148), Scale(28)), AccessibleName = "时钟模板",
                    FillColor = P.BtnBg, BorderColor = P.Border, TextColor = P.Text, Accent = P.Accent
                };
                _template.Items.AddRange(new object[] { "标准", "紧凑双行" });
                _template.SelectedIndex = Settings.CompactClock ? 1 : 0;
                _template.SelectedIndexChanged += delegate { SelectTemplate(); };
                AddSimpleRow("时钟模板", _template, 153);

                _cboClockFontSize = new RoundComboBox
                {
                    Font = _fText,
                    Size = new Size(_template.Width, Scale(28)),
                    AccessibleName = "任务栏字号",
                    FillColor = P.BtnBg,
                    BorderColor = P.Border,
                    TextColor = P.Text,
                    Accent = P.Accent
                };
                _cboClockFontSize.Items.AddRange(new object[] { "自动", "大", "更大" });
                _cboClockFontSize.SelectedIndex = Settings.ClockFontSize;
                _cboClockFontSize.SelectedIndexChanged += delegate { ApplyChanges(); };
                AddSimpleRow("字号", _cboClockFontSize, 195);

                _display = MakeLabel("显示", _fText, P.Text, 20, 370);
                Controls.Add(_display);
                _cbSeconds = NewOptionCheck(Settings.ShowSeconds, "显示秒", "秒", 130);
                _cbWeekday = NewOptionCheck(Settings.ShowWeekday, "显示星期", "星期", 205);
                _cbDateLine = NewOptionCheck(Settings.ShowDateLine, "显示日期行", "日期行", 280);
                var timeLabel = MakeLabel("时间格式", _fText, P.Text, 20, 243);
                Controls.Add(timeLabel);
                Controls.Add(FormatHelp(timeLabel, "H 表示小时，HH 补齐两位。mm 表示分钟，ss 表示秒。"));

                _tbFormat = new TextBox { Text = Settings.CustomTimeFormat, AccessibleName = "自定义时间格式" };
                Panel formatBox = NewTextWrap(_tbFormat, Scale(400), Scale(30));
                formatBox.Location = new Point(Scale(20), Scale(308));
                Controls.Add(formatBox);

                string[] labels = { "默认", "HH:mm", "HH:mm:ss" };
                int[] widths = { 128, 128, 128 };
                _formatButtons = new RoundButton[labels.Length];
                int x = 20;
                for (int i = 0; i < labels.Length; i++)
                {
                    int index = i;
                    RoundButton button = NewBtn(labels[i], widths[i], false);
                    button.Location = new Point(Scale(x), Scale(268));
                    button.AccessibleName = "使用格式 " + labels[i];
                    button.Click += delegate
                    {
                        _tbFormat.Text = _formatValues[index];
                        ApplyChanges();
                    };
                    _formatButtons[i] = button;
                    Controls.Add(button);
                    x += widths[i] + 8;
                }

                _tbFormat.TextChanged += delegate { ApplyChanges(); };
                _tbFormat.KeyDown += delegate(object sender, KeyEventArgs e)
                {
                    if (e.KeyCode != Keys.Enter) return;
                    e.SuppressKeyPress = true;
                    ApplyChanges();
                    _preview.Focus();
                };

                var secondLabel = MakeLabel("第二行", _fText, P.Text, 20, 353);
                var hint = FormatHelp(secondLabel, "M 表示月，d 表示日。{周} 显示为「周日」，{星期} 显示为「星期日」。");
                _tbDate = new TextBox { AccessibleName = "第二行格式", MaxLength = 48 };
                _tbDate.TextChanged += delegate { ApplyChanges(); };
                Panel dateBox = NewTextWrap(_tbDate, Scale(400), Scale(30));
                dateBox.Location = new Point(Scale(20), Scale(411));
                var options = new[] { "M/d {周}", "MM/dd", "{周}" };
                var dateButtons = new RoundButton[3];
                for (int i = 0; i < options.Length; i++)
                {
                    int index = i;
                    var button = NewBtn(options[i], 128, false);
                    button.Location = new Point(Scale(20 + i * 136), Scale(376));
                    button.Click += delegate { _tbDate.Text = options[index]; };
                    dateButtons[i] = button;
                }
                _compactOptions = new Control[] { secondLabel, hint, dateBox, dateButtons[0], dateButtons[1], dateButtons[2] };
                Controls.AddRange(_compactOptions);
                _done = NewBtn("完成", 88, true);
                _done.Click += delegate { ApplyChanges(); DialogResult = DialogResult.OK; Close(); };
                Controls.Add(_done);
                SelectTemplate();
            }
            finally { _building = false; }
            UpdateFormatButtons();
            UpdateStatus();
        }

        private void SelectTemplate()
        {
            bool compact = _template.SelectedIndex == 1;
            bool wasBuilding = _building;
            _building = true;
            ResizeTo(440, compact ? 505 : 450);
            _done.Location = new Point(Width - Scale(20) - _done.Width, Scale(compact ? 457 : 402));
            _formatValues[0] = compact ? "H:mm" : "";
            _formatButtons[0].Text = compact ? "H:mm" : "默认";
            _formatButtons[0].AccessibleName = "使用格式 " + _formatButtons[0].Text;
            _cbSeconds.Visible = _cbWeekday.Visible = _cbDateLine.Visible = _display.Visible = !compact;
            foreach (var control in _compactOptions) control.Visible = compact;
            _tbFormat.Text = compact ? Settings.CompactTime : Settings.CustomTimeFormat;
            _tbDate.Text = Settings.CompactDate;
            _building = wasBuilding;
            if (!_building) ApplyChanges();
        }

        private void UpdateStatus()
        {
            _done.Enabled = !_invalid;
            _status.ForeColor = _invalid ? P.Red : P.Sub;
            if (_invalid) _status.Text = "格式无效，已保留上次有效的设置。";
            else if (_clock == null || _clock.IsDisposed || _clock.ClockTextWidth == 0)
                _status.Text = "按任务栏实际宽度调整，优先保留时间";
            else _status.Text = "文字 " + _clock.ClockTextWidth + " px   /   时钟区域 " + _clock.Width + " px"
                + (string.IsNullOrEmpty(_clock.FitNote) ? "" : "    ·    " + _clock.FitNote);
        }

        private SettingsHelp FormatHelp(Label label, string help)
        {
            Size size = label.GetPreferredSize(Size.Empty);
            var button = new SettingsHelp(label.Text, help, _fText, P, Scale);
            button.Location = new Point(label.Left + size.Width, label.Top + (size.Height - button.Height) / 2);
            return button;
        }

        private Label MakeLabel(string text, Font font, Color color, int x, int y)
        {
            return new Label
            {
                Text = text,
                Font = font,
                ForeColor = color,
                BackColor = P.Back,
                AutoSize = true,
                Location = new Point(Scale(x), Scale(y))
            };
        }

        private CheckBox NewOptionCheck(bool value, string accessibleName, string text, int x)
        {
            CheckBox check = new CheckBox
            {
                Text = text,
                AutoSize = true,
                Checked = value,
                Font = _fText,
                ForeColor = P.Text,
                BackColor = P.Back,
                AccessibleName = accessibleName,
                Left = Scale(x)
            };
            check.Top = _display.Top + _display.Height / 2 - check.PreferredSize.Height / 2;
            check.CheckedChanged += delegate { ApplyChanges(); };
            Controls.Add(check);
            return check;
        }

        private void AddSimpleRow(string title, Control control, int y)
        {
            int center = Scale(y + 20);
            var label = MakeLabel(title, _fText, P.Text, 20, y);
            label.Top = center - label.PreferredHeight / 2;
            Controls.Add(label);
            control.Location = new Point(_preview.Right - control.Width, center - control.Height / 2);
            Controls.Add(control);
            control.BringToFront();
        }

        private void UpdateFormatButtons()
        {
            if (_formatButtons == null || _tbFormat == null) return;
            string value = _tbFormat.Text.Trim();
            for (int i = 0; i < _formatButtons.Length; i++)
            {
                bool selected = string.Equals(value, _formatValues[i], StringComparison.Ordinal);
                _formatButtons[i].Primary = selected;
                _formatButtons[i].TextC = selected ? Color.White : P.Text;
                _formatButtons[i].Invalidate();
            }
        }

        private void PaintPreview(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            bool hasClock = _clock != null && !_clock.IsDisposed;
            Rectangle outline = new Rectangle(0, 0, _preview.Width - 1, _preview.Height - 1);
            using (System.Drawing.Drawing2D.GraphicsPath path = UiDraw.RoundedPath(outline, Scale(8)))
            using (SolidBrush fill = new SolidBrush(hasClock ? _clock.BackColor : P.BtnBg))
            using (Pen border = new Pen(P.Border))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }

            if (hasClock)
            {
                UpdateStatus();
                int width = Math.Min(outline.Width - Scale(8), _clock.Width);
                var face = new Rectangle((outline.Width - width) / 2, Scale(4), width, outline.Height - Scale(8));
                using (var pen = new Pen(Color.FromArgb(110, _clock.BackColor.GetBrightness() > .5f ? Color.Black : Color.White)))
                {
                    pen.DashStyle = System.Drawing.Drawing2D.DashStyle.Dot;
                    g.DrawLine(pen, face.Left, face.Top, face.Left, face.Bottom);
                    g.DrawLine(pen, face.Right, face.Top, face.Right, face.Bottom);
                }
                _clock.DrawClockFace(g, face);
                return;
            }

            DateTime now = MainClock.Now;
            string time;
            try { time = now.ToString(ClockTemplate.TimePattern(), CultureInfo.CurrentCulture); }
            catch { time = now.ToString("HH:mm:ss", CultureInfo.CurrentCulture); }
            if (Settings.CompactClock) time = ClockTemplate.Format(now, Settings.CompactTime);
            else if (Settings.ShowWeekday) time += "  " + now.ToString("ddd", CultureInfo.CurrentCulture);
            Font previewFont = _previewFonts[Math.Max(0, Math.Min(2, Settings.ClockFontSize))];
            bool showDate = Settings.ShowDateLine || Settings.CompactClock;
            Rectangle timeRect = new Rectangle(Scale(8), Scale(4), _preview.Width - Scale(16),
                showDate ? Scale(38) : _preview.Height - Scale(8));
            TextRenderer.DrawText(g, time, previewFont, timeRect, P.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (showDate)
                TextRenderer.DrawText(g, Settings.CompactClock ? ClockTemplate.Format(now, Settings.CompactDate) : now.ToString("yyyy/MM/dd", CultureInfo.CurrentCulture), _fSub,
                    new Rectangle(Scale(8), Scale(41), _preview.Width - Scale(16), Scale(18)), P.Sub,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private void ApplyChanges()
        {
            if (_building) return;
            bool compact = _template.SelectedIndex == 1;
            string format = _tbFormat.Text.Trim(), date = _tbDate.Text.Trim();
            UpdateFormatButtons();
            _invalid = compact ? !ClockTemplate.IsValid(format) || !ClockTemplate.IsValid(date) : !ValidStandard(format);
            if (_invalid) { UpdateStatus(); return; }
            Settings.CompactClock = compact;
            if (_cboClockFontSize.SelectedIndex >= 0) Settings.ClockFontSize = _cboClockFontSize.SelectedIndex;
            Settings.ShowSeconds = _cbSeconds.Checked;
            Settings.ShowWeekday = _cbWeekday.Checked;
            Settings.ShowDateLine = _cbDateLine.Checked;
            if (compact)
            {
                Settings.CompactTime = format;
                Settings.CompactDate = date;
            }
            else Settings.CustomTimeFormat = format;
            Settings.Save();
            if (_clock != null && !_clock.IsDisposed) _clock.RefreshClockStyle();
            if (_preview != null) _preview.Invalidate();
            UpdateStatus();
        }

        private static bool ValidStandard(string format)
        {
            if (format.Length == 0) return true;
            try { return MainClock.Now.ToString(format).Trim().Length > 0; }
            catch (FormatException) { return false; }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            ApplyChanges();
            if (_refreshTimer != null) { _refreshTimer.Stop(); _refreshTimer.Dispose(); }
            base.OnFormClosing(e);
        }
    }
}
