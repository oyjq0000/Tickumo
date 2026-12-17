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
        private TextBox _tbFormat;
        private DbPanel _preview;
        private bool _building;
        private readonly Font[] _previewFonts;
        private RoundButton[] _formatButtons;
        private readonly string[] _formatValues = { "", "HH:mm", "HH:mm:ss" };

        public TaskbarTimeDialog(ClockForm clock) : base("任务栏时间", 440, 400)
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

                _cboClockFontSize = new RoundComboBox
                {
                    Font = _fText,
                    Size = new Size(Scale(112), Scale(28)),
                    AccessibleName = "任务栏字号",
                    FillColor = P.BtnBg,
                    BorderColor = P.Border,
                    TextColor = P.Text,
                    Accent = P.Accent
                };
                _cboClockFontSize.Items.AddRange(new object[] { "自动", "大", "更大" });
                _cboClockFontSize.SelectedIndex = Settings.ClockFontSize;
                _cboClockFontSize.SelectedIndexChanged += delegate { ApplyChanges(); };
                AddSimpleRow("字号", _cboClockFontSize, 134);

                Controls.Add(MakeLabel("显示", _fText, P.Text, 20, 184));
                _cbSeconds = NewOptionCheck(Settings.ShowSeconds, "显示秒", "秒", 130);
                _cbWeekday = NewOptionCheck(Settings.ShowWeekday, "显示星期", "星期", 205);
                _cbDateLine = NewOptionCheck(Settings.ShowDateLine, "显示日期行", "日期行", 280);
                Controls.Add(MakeLabel("时间格式", _fText, P.Text, 20, 232));

                _tbFormat = new TextBox { Text = Settings.CustomTimeFormat, AccessibleName = "自定义时间格式" };
                Panel formatBox = NewTextWrap(_tbFormat, Scale(400), Scale(30));
                formatBox.Location = new Point(Scale(20), Scale(298));
                Controls.Add(formatBox);

                string[] labels = { "默认", "HH:mm", "HH:mm:ss" };
                int[] widths = { 128, 128, 128 };
                _formatButtons = new RoundButton[labels.Length];
                int x = 20;
                for (int i = 0; i < labels.Length; i++)
                {
                    int index = i;
                    RoundButton button = NewBtn(labels[i], widths[i], false);
                    button.Location = new Point(Scale(x), Scale(258));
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

                RoundButton done = NewBtn("完成", Scale(88), true);
                done.Location = new Point(Width - Scale(20) - done.Width, Scale(350));
                done.Click += delegate { ApplyChanges(); DialogResult = DialogResult.OK; Close(); };
                Controls.Add(done);
            }
            finally { _building = false; }
            UpdateFormatButtons();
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
                Location = new Point(Scale(x), Scale(182))
            };
            check.CheckedChanged += delegate { ApplyChanges(); };
            Controls.Add(check);
            return check;
        }

        private void AddSimpleRow(string title, Control control, int y)
        {
            Controls.Add(MakeLabel(title, _fText, P.Text, 20, y + 7));
            control.Location = new Point(Width - Scale(20) - control.Width,
                Scale(y) + (Scale(40) - control.Height) / 2);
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
                outline.Inflate(-Scale(10), -Scale(4));
                _clock.DrawClockFace(g, outline);
                return;
            }

            DateTime now = MainClock.Now;
            string time;
            try { time = now.ToString(TimePattern(), CultureInfo.CurrentCulture); }
            catch { time = now.ToString("HH:mm:ss", CultureInfo.CurrentCulture); }
            if (Settings.ShowWeekday) time += "  " + now.ToString("ddd", CultureInfo.CurrentCulture);
            Font previewFont = _previewFonts[Math.Max(0, Math.Min(2, Settings.ClockFontSize))];
            bool showDate = Settings.ShowDateLine;
            Rectangle timeRect = new Rectangle(Scale(8), Scale(4), _preview.Width - Scale(16),
                showDate ? Scale(38) : _preview.Height - Scale(8));
            TextRenderer.DrawText(g, time, previewFont, timeRect, P.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (showDate)
                TextRenderer.DrawText(g, now.ToString("yyyy/MM/dd", CultureInfo.CurrentCulture), _fSub,
                    new Rectangle(Scale(8), Scale(41), _preview.Width - Scale(16), Scale(18)), P.Sub,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private static string TimePattern()
        {
            if (!string.IsNullOrEmpty(Settings.CustomTimeFormat)) return Settings.CustomTimeFormat;
            string system = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern;
            if (!Settings.ShowSeconds) return system;
            if (system.Contains("ss")) return system;
            return system.Contains("tt") ? system.Replace(" tt", ":ss tt") : system + ":ss";
        }

        private void ApplyChanges()
        {
            if (_building) return;
            if (_cboClockFontSize.SelectedIndex >= 0) Settings.ClockFontSize = _cboClockFontSize.SelectedIndex;
            Settings.ShowSeconds = _cbSeconds.Checked;
            Settings.ShowWeekday = _cbWeekday.Checked;
            Settings.ShowDateLine = _cbDateLine.Checked;
            Settings.CustomTimeFormat = _tbFormat.Text.Trim();
            Settings.Save();
            if (_clock != null && !_clock.IsDisposed) _clock.RefreshSettings();
            if (_preview != null) _preview.Invalidate();
            UpdateFormatButtons();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            ApplyChanges();
            if (_refreshTimer != null) { _refreshTimer.Stop(); _refreshTimer.Dispose(); }
            base.OnFormClosing(e);
        }
    }
}
