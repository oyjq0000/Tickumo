using System;
using System.Drawing;
using System.Collections.Generic;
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
        private Label _status;
        private RoundButton _done;
        private bool _invalid;
        private DbPanel _preview;
        private bool _building;
        private readonly Font[] _previewFonts;
        private readonly Font _stepFont;
        private RoundButton[] _formatButtons;
        private readonly string[] _formatValues = { "", "HH:mm", "HH:mm:ss" };

        public TaskbarTimeDialog(ClockForm clock) : base("任务栏时间", 480, 500)
        {
            _clock = clock;
            _stepFont = RegFont(new Font("Segoe UI", 12f));
            _previewFonts = new[]
            {
                RegFont(new Font("Microsoft YaHei UI", 15F, FontStyle.Bold)),
                RegFont(new Font("Microsoft YaHei UI", 17F, FontStyle.Bold)),
                RegFont(new Font("Microsoft YaHei UI", 19F, FontStyle.Bold))
            };

            BuildContent();
            _refreshTimer = new Timer { Interval = 1000 };
            _refreshTimer.Tick += delegate { UpdateCalibration(); _preview.Invalidate(); };
            _refreshTimer.Start();
        }

        private readonly List<Control> _formatPage = new List<Control>(), _stylePage = new List<Control>();
        private readonly List<Control> _compactOptions = new List<Control>(), _systemOptions = new List<Control>();
        private ComboBox _fontFamily;
        private ClockPixelEditor _timeSize, _dateSize, _contentWidth, _offset;
        private CheckBox _bold, _wide;
        private ClockTab _formatTab, _styleTab;
        private RoundButton _reset, _calibrate;
        private bool _style;
        private ThemedMenu _insertMenu;
        private string _customTop, _customBottom;
        private bool _formatBaselineReady, _baselineCompact;
        private string _baselineTime = "", _baselineDate = "", _baselineCustomTime = "",
            _baselineCustomTop = "", _baselineCustomBottom = "";
        private int _calibrationRevision;
        private DateTime _calibrationDeadline;

        private void BuildContent()
        {
            _building = true;
            _preview = new DbPanel
            {
                AccessibleName = "任务栏时钟预览",
                Location = new Point(Scale(20), Scale(48)),
                Size = new Size(Scale(440), Scale(68)),
                BackColor = P.BtnBg
            };
            _preview.Paint += PaintPreview;
            Controls.Add(_preview);
            _status = MakeLabel("", _fSub, P.Sub, 20, 119);
            _status.AutoSize = false;
            _status.Size = new Size(_preview.Width, Scale(30));
            _status.TextAlign = ContentAlignment.MiddleCenter;
            _status.AutoEllipsis = true;
            Controls.Add(_status);

            _formatTab = new ClockTab(this, "显示格式", false);
            _styleTab = new ClockTab(this, "字体与位置", true);
            Controls.AddRange(new Control[] { _formatTab, _styleTab });
            _template = Combo("时钟模板", 120, 215, 340);
            foreach (var preset in ClockTemplate.Presets) _template.Items.Add(preset.Name);
            _template.SelectedIndex = ClockTemplate.CurrentIndex;
            _customTop = _template.SelectedIndex == ClockTemplate.CustomIndex ? Settings.CompactTime : Settings.CustomClockTop;
            _customBottom = _template.SelectedIndex == ClockTemplate.CustomIndex ? Settings.CompactDate : Settings.CustomClockBottom;
            _template.SelectedIndexChanged += delegate { if (!_building) SelectTemplate(); };
            Row(_formatPage, "时钟模板", _template, "");

            _cboClockFontSize = Combo("任务栏字号", 120, 255, 340);
            _cboClockFontSize.Items.AddRange(new object[] { "自动", "大", "更大" });
            _cboClockFontSize.SelectedIndex = Settings.ClockFontSize;
            _cboClockFontSize.SelectedIndexChanged += delegate
            {
                if (_building) return;
                _building = true;
                _timeSize.Value = _dateSize.Value = 0;
                _building = false;
                ApplyChanges();
            };
            Row(_formatPage, "字号", _cboClockFontSize, "选择字号会恢复两行自动排版。也可以在「字体与位置」里分别设置。");

            _tbFormat = new TextBox { AccessibleName = "自定义时间格式", MaxLength = 48 };
            _tbDate = new TextBox { AccessibleName = "第二行格式", MaxLength = 48 };
            AddFormatField(_formatPage, "第一行", _tbFormat, 295, "HH 表示小时，mm 表示分钟，ss 表示秒。系统格式留空时遵循 Windows 时间设置。");
            _formatButtons = new RoundButton[3];
            for (int i = 0; i < _formatButtons.Length; i++)
            {
                int index = i;
                var button = ButtonAt(_formatValues[i], 120 + 116 * i, 333, 108,
                    delegate
                    {
                        _tbFormat.Text = _formatValues[index];
                        if (!_invalid) CaptureFormatBaseline();
                    });
                button.AccessibleName = "使用格式 " + _formatValues[i];
                _formatButtons[i] = button;
                _formatPage.Add(button);
            }

            _cbSeconds = Check("秒", "显示秒", Settings.ShowSeconds, 120, 384);
            _cbWeekday = Check("星期", "显示星期", Settings.ShowWeekday, 236, 384);
            _cbDateLine = Check("日期行", "显示日期行", Settings.ShowDateLine, 352, 384);
            Row(_systemOptions, "显示", _cbSeconds, "仅在第一行使用默认时间格式时，秒开关生效。");
            _systemOptions.AddRange(new Control[] { _cbWeekday, _cbDateLine });

            AddFormatField(_compactOptions, "第二行", _tbDate, 375, "留空可只显示时间。点击「插入」添加公历、星期、农历或干支年。");
            string[] labels = { "年/月/日", "月/日 周", "农历", "干支农历" };
            string[] dates = { "yyyy/MM/dd", "M/d {周}", "{农历}", "{干支年} {农历}" };
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                _compactOptions.Add(ButtonAt(labels[i], 120 + 87 * i, 413, 79, delegate
                {
                    _tbDate.Text = dates[index];
                    if (!_invalid) CaptureFormatBaseline();
                }));
            }

            _fontFamily = Combo("时钟字体", 120, 215, 248);
            _fontFamily.Items.Add("默认字体");
            if (Settings.ClockFont != "") _fontFamily.Items.Add(Settings.ClockFont);
            _fontFamily.SelectedIndex = _fontFamily.Items.Count - 1;
            _fontFamily.SelectedIndexChanged += delegate { ApplyChanges(); };
            Row(_stylePage, "字体", _fontFamily, "");
            _bold = Check("加粗", "时钟加粗", Settings.ClockBold, 390, 215);
            _stylePage.Add(_bold);
            _timeSize = SizeRow("首行字号", 255, Settings.ClockTimePixels, 8, 48, 1, "可输入 8 到 48 像素。空间不足时自动缩小，优先保留时间。");
            _dateSize = SizeRow("次行字号", 295, Settings.ClockDatePixels, 8, 48, 1, "可输入 8 到 48 像素，调整日期和分行显示的星期。");
            _contentWidth = SizeRow("内容宽度", 335, Settings.ClockWidth, 60, 320, 4,
                "可输入 60 到 320 像素，用加减按钮每次调整 4 像素。实际宽度受任务栏空间限制。");
            _offset = SizeRow("水平偏移", 375, Settings.ClockOffset, -24, 24, 1,
                "可输入 -24 到 24 像素。负数向左，正数向右，接近边缘时自动限制偏移。");
            _reset = ButtonAt("恢复默认排版", 120, 413, 126, ResetLayout);
            _stylePage.Add(_reset);

            _calibrate = ButtonAt("重新校准", 20, 466, 94, delegate
            {
                if (_clock == null || _clock.IsDisposed) return;
                // Windows 已关闭系统时钟时没有可覆盖的原生钟，重探也不会进行，
                // 直接说明情况，并沿用两秒后恢复标签的做法，而不是落到「点击重试」。
                if (_clock.NativeClockHidden)
                {
                    _calibrate.Text = "无需校准";
                    _calibrationDeadline = DateTime.UtcNow.AddSeconds(2);
                    return;
                }
                _calibrationRevision = _clock.CalibrationRevision;
                _calibrationDeadline = DateTime.UtcNow.AddSeconds(6);
                _calibrate.Text = "校准中…";
                _calibrate.Enabled = false;
                _clock.Recalibrate();
                _preview.Invalidate();
            });
            _calibrate.Enabled = _clock != null;
            _wide = new SettingsCheck(P, Scale, true)
            {
                Text = "宽时钟模式", AccessibleName = "宽时钟模式", AutoSize = true,
                Font = _fText, ForeColor = P.Text, BackColor = P.Back, Checked = Settings.WideClock
            };
            Controls.Add(_wide);
            _wide.Location = new Point(Scale(174), Scale(466) - _wide.PreferredSize.Height / 2);
            _wide.CheckedChanged += delegate { ApplyChanges(); };
            var help = new SettingsHelp(_wide.Text, "为时钟固定留出空间，居中图标会略向左移。关闭时还原，强制结束后重启刻豆可恢复。仅支持部分 Windows 11 任务栏。", _fText, P, Scale);
            help.Location = new Point(_wide.Right + Scale(2), Scale(466) - help.Height / 2);
            Controls.Add(help);
            _done = ButtonAt("完成", 372, 466, 88, delegate { DialogResult = DialogResult.OK; Close(); });
            SetSelected(_done, true);
            SelectTemplate();
            _building = false;
            UpdateFormatButtons();
            UpdateStatus();
            CaptureFormatBaseline();
        }

        // 格式输入会逐字即时保存；记录进入编辑前完整的有效格式，非法输入时回滚到这里，
        // 避免把输入过程中的合法前缀（例如「HH:」）当成「上次有效的设置」保留下来。
        private void CaptureFormatBaseline()
        {
            _formatBaselineReady = true;
            _baselineCompact = Settings.CompactClock;
            _baselineTime = Settings.CompactTime;
            _baselineDate = Settings.CompactDate;
            _baselineCustomTime = Settings.CustomTimeFormat;
            _baselineCustomTop = _customTop;
            _baselineCustomBottom = _customBottom;
        }

        private void RestoreFormatBaseline()
        {
            if (!_formatBaselineReady) return;
            bool changed = Settings.CompactClock != _baselineCompact || Settings.CompactTime != _baselineTime
                || Settings.CompactDate != _baselineDate || Settings.CustomTimeFormat != _baselineCustomTime
                || _customTop != _baselineCustomTop || _customBottom != _baselineCustomBottom
                || Settings.CustomClockTop != _baselineCustomTop || Settings.CustomClockBottom != _baselineCustomBottom;
            Settings.CompactClock = _baselineCompact;
            Settings.CompactTime = _baselineTime;
            Settings.CompactDate = _baselineDate;
            Settings.CustomTimeFormat = _baselineCustomTime;
            _customTop = _baselineCustomTop;
            _customBottom = _baselineCustomBottom;
            Settings.CustomClockTop = _customTop;
            Settings.CustomClockBottom = _customBottom;
            if (!changed) return;
            Settings.Save();
            if (_clock != null && !_clock.IsDisposed) _clock.RefreshClockStyle();
            _preview.Invalidate();
        }

        private void UpdateCalibration()
        {
            if (_clock == null || _clock.IsDisposed || _calibrationDeadline == DateTime.MinValue) return;
            if (!_calibrate.Enabled && (_clock.CalibrationRevision != _calibrationRevision || DateTime.UtcNow >= _calibrationDeadline))
            {
                _calibrate.Text = _clock.CalibrationRevision != _calibrationRevision ? "已校准" : "点击重试";
                _calibrate.Enabled = true;
                _calibrationDeadline = DateTime.UtcNow.AddSeconds(2);
            }
            else if (_calibrate.Enabled && DateTime.UtcNow >= _calibrationDeadline)
            {
                _calibrate.Text = "重新校准";
                _calibrationDeadline = DateTime.MinValue;
            }
        }

        private void ShowPage(bool style)
        {
            _style = style;
            if (style && !_fontsLoaded) LoadFonts();
            bool compact = _template.SelectedIndex != 0;
            SuspendLayout();
            foreach (Control c in _formatPage) c.Visible = !style;
            foreach (Control c in _compactOptions) c.Visible = !style && compact;
            foreach (Control c in _systemOptions) c.Visible = !style && !compact;
            foreach (Control c in _stylePage) c.Visible = style;
            _tbFormat.Parent.Width = Scale(compact ? 260 : 340);
            _tbFormat.Width = _tbFormat.Parent.Width - _tbFormat.Left * 2;
            _formatTab.Invalidate();
            _styleTab.Invalidate();
            ResumeLayout();
        }

        private sealed class ClockTab : Button
        {
            private readonly TaskbarTimeDialog _dialog;
            private readonly bool _stylePage;
            private readonly Font _activeFont;

            internal ClockTab(TaskbarTimeDialog dialog, string title, bool style)
            {
                _dialog = dialog;
                _stylePage = style;
                Text = title;
                Font = dialog._fText;
                _activeFont = dialog.RegFont(new Font(Font, FontStyle.Bold));
                BackColor = dialog.P.Back;
                FlatStyle = FlatStyle.Flat;
                Cursor = Cursors.Hand;
                AccessibleRole = AccessibleRole.PageTab;
                Bounds = new Rectangle(dialog.Scale(style ? 240 : 20), dialog.Scale(152), dialog.Scale(220), dialog.Scale(36));
                Click += delegate { dialog.ShowPage(style); };
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                bool active = _dialog._style == _stylePage;
                var p = _dialog.P;
                Graphics g = e.Graphics;
                g.Clear(p.Back);
                Color text = !Enabled ? p.Dim : active || ClientRectangle.Contains(PointToClient(Cursor.Position)) ? p.Text : p.Sub;
                TextRenderer.DrawText(g, Text, active ? _activeFont : Font, ClientRectangle, text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                using (var pen = new Pen(p.Border)) g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
                if (active)
                {
                    int w = _dialog.Scale(42), h = _dialog.Scale(3);
                    var mark = new Rectangle((Width - w) / 2, Height - h, w, h);
                    using (var brush = new SolidBrush(p.Accent))
                    using (var path = UiDraw.RoundedPath(mark, h / 2)) g.FillPath(brush, path);
                }
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,
                    Rectangle.Inflate(ClientRectangle, -4, -4), p.Text, p.Back);
            }
        }

        private bool _fontsLoaded;
        private void LoadFonts()
        {
            var names = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
            foreach (FontFamily family in FontFamily.Families)
            {
                using (family)
                    if (!family.Name.StartsWith("@") && family.IsStyleAvailable(FontStyle.Regular)) names.Add(family.Name);
            }
            _fontFamily.BeginUpdate();
            foreach (string name in names) if (name != Settings.ClockFont) _fontFamily.Items.Add(name);
            _fontFamily.EndUpdate();
            _fontsLoaded = true;
        }

        private void SelectTemplate()
        {
            bool wasBuilding = _building;
            _building = true;
            int index = _template.SelectedIndex;
            bool compact = index != 0;
            _formatValues[0] = compact ? "H:mm" : "";
            _formatButtons[0].Text = compact ? "H:mm" : "默认";
            _formatButtons[0].AccessibleName = "使用格式 " + _formatButtons[0].Text;
            if (index == ClockTemplate.CustomIndex)
            {
                if (_customTop.Length > 0)
                {
                    _tbFormat.Text = _customTop;
                    _tbDate.Text = _customBottom;
                }
                else if (!Settings.CompactClock)
                {
                    _tbFormat.Text = "HH:mm:ss";
                    _tbDate.Text = "yyyy-MM-dd {周}";
                }
            }
            else
            {
                var preset = ClockTemplate.Presets[index];
                _tbFormat.Text = compact ? preset.Top : Settings.CustomTimeFormat;
                _tbDate.Text = compact ? preset.Bottom : Settings.CompactDate;
            }
            // 模板换掉了两行文字，原来的插入点不再有意义，之后插入的字段接到行尾。
            _focusedFields.Remove(_tbFormat);
            _focusedFields.Remove(_tbDate);
            ShowPage(_style);
            _building = wasBuilding;
            if (!_building)
            {
                ApplyChanges();
                if (!_invalid) CaptureFormatBaseline();
            }
        }

        private void ResetLayout()
        {
            _building = true;
            _wide.Checked = _bold.Checked = false;
            _fontFamily.SelectedIndex = _cboClockFontSize.SelectedIndex = 0;
            _timeSize.Value = _dateSize.Value = _contentWidth.Value = _offset.Value = 0;
            _building = false;
            ApplyChanges();
        }

        private void UpdateStatus()
        {
            bool live = _clock != null && !_clock.IsDisposed && _clock.ClockContentWidth > 0;
            _timeSize.ShowAutomatic(live ? _clock.DisplayedTimePixels : 0);
            _dateSize.ShowAutomatic(live ? _clock.DisplayedDatePixels : 0);
            _contentWidth.ShowAutomatic(live ? _clock.ClockContentWidth : 0);
            _done.Enabled = !_invalid;
            _styleTab.Enabled = !_invalid;
            _status.ForeColor = _invalid ? P.Red : P.Sub;
            if (_invalid) _status.Text = "格式无效，已保留上次有效的设置。";
            else if (_clock == null || _clock.IsDisposed || _clock.ClockTextWidth == 0)
                _status.Text = "自动适应任务栏宽度，优先显示时间";
            else
            {
                string note = _clock.WideClockUnavailable ? "无法扩展，已用原宽度" : _clock.FitNote;
                if (Settings.ClockWidth == 0 && string.IsNullOrEmpty(note) && _clock.Width != _clock.ClockContentWidth)
                {
                    _status.Text = "文字 " + _clock.ClockTextWidth + " px    /    时钟区域 " + _clock.Width + " px";
                    return;
                }
                _status.Text = string.IsNullOrEmpty(note)
                    ? "文字 " + _clock.ClockTextWidth + " px    /    可用宽度 " + _clock.ClockContentWidth + " px"
                    : note + "    ·    可用宽度 " + _clock.ClockContentWidth + " px";
            }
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

        private void Row(List<Control> page, string title, Control field, string help)
        {
            var label = MakeLabel(title, _fText, P.Text, 20, 0);
            Controls.Add(label);
            label.Top = field.Top + field.Height / 2 - label.PreferredHeight / 2;
            page.Add(label);
            page.Add(field);
            if (help.Length == 0) return;
            var button = FormatHelp(label, help);
            Controls.Add(button);
            page.Add(button);
        }

        private ComboBox Combo(string title, int x, int center, int width)
        {
            var combo = new RoundComboBox(P, Scale(30)) { Font = _fText, Width = Scale(width), AccessibleName = title };
            Controls.Add(combo);
            combo.Location = new Point(Scale(x), Scale(center) - combo.Height / 2);
            return combo;
        }

        private ClockPixelEditor SizeRow(string title, int center, int selected, int min, int max, int step, string help)
        {
            var editor = new ClockPixelEditor(P, Scale, _fText, _stepFont, title, selected, min, max, step);
            editor.Location = new Point(Scale(120), Scale(center) - editor.Height / 2);
            editor.ValueChanged += ApplyChanges;
            Controls.Add(editor);
            Row(_stylePage, title, editor, help);
            return editor;
        }

        private CheckBox Check(string text, string name, bool value, int x, int center)
        {
            var check = new SettingsCheck(P, Scale)
            {
                Text = text, AutoSize = true, Checked = value, Font = _fText, ForeColor = P.Text,
                BackColor = P.Back, AccessibleName = name, Left = Scale(x)
            };
            Controls.Add(check);
            check.Top = Scale(center) - check.PreferredSize.Height / 2;
            check.CheckedChanged += delegate { ApplyChanges(); };
            return check;
        }

        private RoundButton ButtonAt(string title, int x, int center, int width, Action click)
        {
            var button = NewBtn(title, width, false);
            button.TabStop = true;
            button.Location = new Point(Scale(x), Scale(center) - button.Height / 2);
            button.Click += delegate { click(); };
            Controls.Add(button);
            return button;
        }

        private void SetSelected(RoundButton button, bool selected)
        {
            button.Primary = selected;
            button.TextC = P.Text;
            if (button != _done) button.Accent = P.SelBg;
            button.Invalidate();
        }

        private void AddFormatField(List<Control> page, string label, TextBox text, int center, string help)
        {
            var box = NewTextWrap(text, Scale(260), Scale(30));
            box.Location = new Point(Scale(120), Scale(center) - box.Height / 2);
            Controls.Add(box);
            Row(page, label, box, help);
            RoundButton insert = null;
            insert = ButtonAt("插入", 388, center, 72, delegate { ShowInsertMenu(insert, text); });
            insert.AccessibleName = "向" + label + "插入字段";
            _compactOptions.Add(insert);
            text.Enter += delegate { if (!_invalid) CaptureFormatBaseline(); };
            text.Leave += delegate { if (!_invalid) CaptureFormatBaseline(); };
            text.GotFocus += delegate { _focusedFields.Add(text); };
            text.TextChanged += delegate
            {
                if (_building) return;
                if (_template.SelectedIndex > 0 && _template.SelectedIndex != ClockTemplate.CustomIndex)
                {
                    _building = true;
                    _template.SelectedIndex = ClockTemplate.CustomIndex;
                    _building = false;
                }
                ApplyChanges();
            };
        }

        private readonly HashSet<TextBox> _focusedFields = new HashSet<TextBox>();

        private void ShowInsertMenu(Control anchor, TextBox field)
        {
            if (_insertMenu == null) _insertMenu = new ThemedMenu(this);
            _insertMenu.ResetItems(P, _s);
            string[] names = { "时分秒", "完整日期", "年", "月", "日", "星期", "简写星期", "农历月日", "干支年" };
            string[] tokens = { "HH:mm:ss", "yyyy-MM-dd", "yyyy", "MM", "dd", "{星期}", "{周}", "{农历}", "{干支年}" };
            for (int i = 0; i < names.Length; i++)
            {
                string token = tokens[i];
                if (i == 2 || i == 7) _insertMenu.Divider();
                _insertMenu.ActionItem(names[i], "", delegate { InsertToken(field, token); }, token);
            }
            _insertMenu.Show(anchor, new Point(0, anchor.Height));
        }

        // 直接点「插入」时字段多半没有焦点，而 Focus() 会选中全部文字，紧接着写入就会
        // 把整行替换掉。先记下选区和插入点：有选区就替换选区，有插入点就在插入点写入，
        // 从未聚焦过的字段没有插入点，字段接到行尾。
        private void InsertToken(TextBox field, string token)
        {
            int start = field.SelectionStart, length = field.SelectionLength;
            if (length == 0 && !_focusedFields.Contains(field)) start = field.TextLength;
            field.Focus();
            field.Select(start, length);
            if (field.TextLength - field.SelectionLength + token.Length <= field.MaxLength)
            {
                field.SelectedText = token;
                if (!_invalid) CaptureFormatBaseline();
            }
        }

        private void UpdateFormatButtons()
        {
            if (_formatButtons == null || _tbFormat == null) return;
            string value = _tbFormat.Text.Trim();
            _cbSeconds.Enabled = value.Length == 0;
            bool perLine = _timeSize.Value > 0 || _dateSize.Value > 0;
            _building = true;
            if (perLine)
            {
                if (_cboClockFontSize.Items.Count == 3) _cboClockFontSize.Items.Add("按行设置");
                _cboClockFontSize.SelectedIndex = 3;
            }
            else if (_cboClockFontSize.Items.Count > 3)
            {
                if (_cboClockFontSize.SelectedIndex == 3) _cboClockFontSize.SelectedIndex = Settings.ClockFontSize;
                _cboClockFontSize.Items.RemoveAt(3);
            }
            _building = false;
            for (int i = 0; i < _formatButtons.Length; i++)
            {
                bool selected = string.Equals(value, _formatValues[i], StringComparison.Ordinal);
                SetSelected(_formatButtons[i], selected);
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
                int height = Math.Min(outline.Height - Scale(4), _clock.Height);
                var face = new Rectangle((outline.Width - width) / 2, (outline.Height - height) / 2, width, height);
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
            bool showDate = Settings.CompactClock ? Settings.CompactDate.Length > 0 : Settings.ShowDateLine;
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
            bool compact = _template.SelectedIndex > 0;
            string format = _tbFormat.Text.Trim(), date = _tbDate.Text.Trim();
            UpdateFormatButtons();
            _invalid = compact ? !ClockTemplate.IsValid(format) || (date.Length != 0 && !ClockTemplate.IsValid(date)) : !ValidStandard(format);
            if (_invalid) { RestoreFormatBaseline(); UpdateStatus(); return; }
            Settings.CompactClock = compact;
            if (_cboClockFontSize.SelectedIndex < 3) Settings.ClockFontSize = _cboClockFontSize.SelectedIndex;
            Settings.ClockBold = _bold.Checked;
            Settings.ClockFont = _fontFamily.SelectedIndex > 0 ? (string)_fontFamily.SelectedItem : "";
            Settings.ClockTimePixels = _timeSize.Value;
            Settings.ClockDatePixels = _dateSize.Value;
            Settings.WideClock = _wide.Checked;
            Settings.ClockWidth = _contentWidth.Value;
            Settings.ClockOffset = _offset.Value;
            Settings.ShowSeconds = _cbSeconds.Checked;
            Settings.ShowWeekday = _cbWeekday.Checked;
            Settings.ShowDateLine = _cbDateLine.Checked;
            if (compact)
            {
                Settings.CompactTime = format;
                Settings.CompactDate = date;
                if (_template.SelectedIndex == ClockTemplate.CustomIndex)
                {
                    _customTop = format;
                    _customBottom = date;
                }
            }
            else Settings.CustomTimeFormat = format;
            Settings.CustomClockTop = _customTop;
            Settings.CustomClockBottom = _customBottom;
            Settings.Save();
            if (_clock != null && !_clock.IsDisposed) _clock.RefreshClockStyle();
            _preview.Invalidate();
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
            foreach (var field in new[] { _timeSize, _dateSize, _contentWidth, _offset })
                if (field.ContainsFocus) field.Commit();
            if (_insertMenu != null) _insertMenu.Dispose();
            if (_refreshTimer != null) { _refreshTimer.Stop(); _refreshTimer.Dispose(); }
            base.OnFormClosing(e);
        }
    }
}
