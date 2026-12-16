using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace ChinaClock
{
    // ============================ 设置窗口 ============================

    // U1 设置窗重构：左侧分类导航 + 右侧行式布局（标题+灰色说明+右控件，参考 Win11 设置/ElevenClock）。
    // 无边框圆角自绘，跟随 PanelPalette 深浅色主题与强调色；改动即时保存（文本框失焦/回车生效）。
    // 坐标按 96dpi 设计、经 Scale() 按 DPI 缩放（AutoScaleMode 关闭，避免双重缩放）。
    internal sealed class SettingsForm : Form
    {
        private readonly ClockForm _clock;
        private PanelPalette P;
        private float _s;
        private int _navW, _headH;

        private Font _fHeader, _fNav, _fPage, _fTitle, _fDesc, _fCtl, _fClose;
        private readonly List<Font> _fonts = new List<Font>(); // 统一在窗体关闭时释放

        private Panel _nav, _content;
        private int _page;
        private int _navHot = -1;
        private bool _closeHot;
        private Rectangle _closeRect;

        private bool _building;            // 构建页面期间抑制即时保存事件
        private bool _textDirty;           // 文本框有未提交编辑（失焦/回车/关窗时兜底提交）
        private int _rowY;                 // 构建当前页时的行游标

        // 当前页控件引用（切页重建；即时保存模式下无跨页脏状态）
        private CheckBox _cbSeconds, _cbWeekday, _cbDateLine, _cbLocal, _cbTz2, _cbWeekNum, _cbAutoFetch, _cbAutoStart, _cbHotkey;
        private CheckBox _cbMainTzFollow; // Z3：主时区「跟随系统」勾选框
        private TextBox _tbFormat, _tbTzLabel;
        private ComboBox _cboTz, _cboMainTz, _cboClickL, _cboClickM, _cboAdv;
        private ComboBox _cboCalendarWheel;
        private ComboBox _cboClockFontSize;
        private CheckBox _cbEmbed;
        private ComboBox _cboTaskbarWidth;
        private Label _taskbarStatus;
        private TrackBar _calendarFontSlider;
        private Label _calendarFontValue;
        private Button _calendarPreviewButton;
        private CalendarPanel _calendarPreview;
        private readonly Timer _calendarFontCommit = new Timer { Interval = 180 };
        private RadioButton _rbFollow, _rbLight, _rbDark;
        private Label _lblFetch;
        private Label _lblMainTz; // Z3：主时区行说明（跟随系统时显示当前系统时区）
        private Label _lblFeishu; // U5：「飞书同步」行摘要（弹窗关闭后刷新）
        private string _accent;
        private Button[] _swatchBtns;   // 强调色色板（选中态标 ✓）
        private string[] _swatchHtml;

        private static readonly string[] NavItems = { "外观", "时钟", "提醒与交互", "假日与日程", "数据与备份", "植入任务栏" };
        internal static int PageCount { get { return NavItems.Length; } }

        // 时钟点击动作文案（下标即动作枚举：0=面板 1=设置 2=新建日程 3=无 4=通知中心）
        private static readonly string[] ClickActions = { "打开日历面板", "打开设置", "新建日程", "无操作", "Windows 通知中心" };
        private static readonly int[] _advOptions = { 0, 1, 3, 5, 10, 15, 30 };

        // F3：主时区候选（北京默认 + 常用城市）；第二时区沿用城市表。
        // Z3：「跟随本机」从候选里移除——由主时区行左侧的「跟随系统」勾选框承担，
        // 旧 settings.ini 里的 MainTzId=Local 由 FinishLoad 迁移为勾选状态
        private static readonly SettingsForm.TzItem[] MainTzOptions =
        {
            new SettingsForm.TzItem("北京（默认）", "China Standard Time"),
            new SettingsForm.TzItem("协调世界时", "UTC"),
            new SettingsForm.TzItem("伦敦", "GMT Standard Time"),
            new SettingsForm.TzItem("纽约", "Eastern Standard Time"),
            new SettingsForm.TzItem("洛杉矶", "Pacific Standard Time"),
            new SettingsForm.TzItem("东京", "Tokyo Standard Time"),
            new SettingsForm.TzItem("新加坡", "Singapore Standard Time"),
            new SettingsForm.TzItem("悉尼", "AUS Eastern Standard Time"),
            new SettingsForm.TzItem("曼谷", "SE Asia Standard Time"),
            new SettingsForm.TzItem("迪拜", "Arabian Standard Time"),
            new SettingsForm.TzItem("莫斯科", "Russian Standard Time"),
            new SettingsForm.TzItem("萨马拉", "Russia Time Zone 3"),
        };

        private static readonly SettingsForm.TzItem[] TzOptions =
        {
            new SettingsForm.TzItem("协调世界时", "UTC"),
            new SettingsForm.TzItem("伦敦", "GMT Standard Time"),
            new SettingsForm.TzItem("纽约", "Eastern Standard Time"),
            new SettingsForm.TzItem("洛杉矶", "Pacific Standard Time"),
            new SettingsForm.TzItem("东京", "Tokyo Standard Time"),
            new SettingsForm.TzItem("新加坡", "Singapore Standard Time"),
            new SettingsForm.TzItem("悉尼", "AUS Eastern Standard Time"),
            new SettingsForm.TzItem("曼谷", "SE Asia Standard Time"),
            new SettingsForm.TzItem("迪拜", "Arabian Standard Time"),
            new SettingsForm.TzItem("莫斯科", "Russian Standard Time"),
            new SettingsForm.TzItem("萨马拉", "Russia Time Zone 3"),
        };

        private class TzItem
        {
            public string Label, Id;
            public TzItem(string label, string id) { Label = label; Id = id; }
            public override string ToString()
            {
                string off = OffsetText(Id);
                return off.Length > 0 ? Label + "（" + off + "）" : Label;
            }
        }

        // 当前 UTC 偏移（含夏令时）；"Local"=本机时区，查不到的 Id 回退空串（只显示城市名）。
        // Z2：换算数学移到 MainClock.OffsetText(TimeZoneInfo)，与系统时区描述共用
        private static string OffsetText(string id)
        {
            try
            {
                TimeZoneInfo z = id == MainClock.LocalMarker ? TimeZoneInfo.Local : TimeZoneInfo.FindSystemTimeZoneById(id);
                return MainClock.OffsetText(z);
            }
            catch { return ""; }
        }

        private static int IndexOfId(SettingsForm.TzItem[] options, string id)
        {
            for (int i = 0; i < options.Length; i++)
                if (options[i].Id == id) return i;
            return 0; // 未知 Id（手改 ini 出错等）回退第一项
        }

        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private int Scale(int v) { return (int)Math.Round(v * _s); }

        public SettingsForm(ClockForm clock, int startPage)
        {
            _clock = clock;
            if (startPage >= 0 && startPage < NavItems.Length) _page = startPage; // Z5：--settings:N 直开指定页（默认 0 外观）
            _accent = Settings.Accent;
            Text = Brand.DisplayName + " · 设置";
            Icon = AppIcon.Shared;          // 任务栏/Alt-Tab 处显示品牌图标
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            // C6：与弹窗组一致——去置顶 + 任务栏按钮，整组可被其他应用覆盖
            ShowInTaskbar = true;
            TopMost = false;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None; // 坐标用 Scale() 手动缩放

            _s = 1f;
            try { using (Graphics g = CreateGraphics()) _s = g.DpiX / 96f; } catch { }
            int w = Scale(720), h = Scale(520);
            _navW = Scale(168); _headH = Scale(48);
            ClientSize = new Size(w, h);
            P = PanelPalette.Load();
            BackColor = P.Back;
            MakeFonts();
            // Region 覆盖整窗（含最后一列像素），避免右/下边缘透出桌面底色
            using (GraphicsPath p = UiDraw.RoundedPath(new Rectangle(0, 0, w, h), Scale(10)))
                Region = new Region(p);

            // 设置窗弹出在时钟所在的屏幕（副屏任务栏 → 副屏设置窗）
            Screen scr = _clock != null && !_clock.IsDisposed && !_clock.Bounds.IsEmpty
                ? Screen.FromRectangle(_clock.Bounds)
                : Screen.PrimaryScreen;
            var wa = scr.WorkingArea;
            Location = new Point(wa.Right - Width - Scale(24), wa.Bottom - Height - Scale(48));

            _closeRect = new Rectangle(w - Scale(16) - Scale(32), Scale(8), Scale(32), Scale(32));

            // 左侧分类导航（自绘：选中 SelBg+强调色，悬停 Hover；双缓冲防悬停闪烁）
            _nav = new DbPanel();
            _nav.Location = new Point(0, _headH);
            _nav.Size = new Size(_navW, h - _headH);
            _nav.BackColor = P.Back;
            _nav.Cursor = Cursors.Hand;
            _nav.Paint += NavPaint;
            _nav.MouseMove += delegate(object s, MouseEventArgs e)
            {
                int i = NavHit(e.Location);
                if (i != _navHot)
                {
                    int old = _navHot;
                    _navHot = i;
                    if (old >= 0) _nav.Invalidate(NavRect(old)); // 只重绘悬停变化的两项，避免整栏闪动
                    if (i >= 0) _nav.Invalidate(NavRect(i));
                }
            };
            _nav.MouseLeave += delegate
            {
                if (_navHot != -1) { _nav.Invalidate(NavRect(_navHot)); _navHot = -1; }
            };
            _nav.MouseClick += delegate(object s, MouseEventArgs e)
            {
                int i = NavHit(e.Location);
                if (i < 0 || i == _page) return;
                FlushText();
                CommitCalendarFont();
                _page = i;
                BuildPage();
                _nav.Invalidate();
            };
            Controls.Add(_nav);

            // 右侧内容区由 BuildPage() 按当前页整块创建（每次切页重建，无滚动残留）

            _calendarFontCommit.Tick += delegate { CommitCalendarFont(); };
            Deactivate += delegate { CloseCalendarPreview(); };
            ResizeEnd += delegate { if (_calendarPreview != null) ShowCalendarPreview(); };
            Disposed += delegate { CloseCalendarPreview(); _calendarFontCommit.Dispose(); };
            FormClosing += delegate { FlushText(); CommitCalendarFont(); CloseCalendarPreview(); };
            FormClosed += delegate
            {
                foreach (Font f in _fonts) f.Dispose();
                _fonts.Clear();
            };

            BuildPage();
        }

        private void MakeFonts()
        {
            _fHeader = AddFont(new Font("Microsoft YaHei UI", 11F, FontStyle.Bold));
            _fNav = AddFont(new Font("Microsoft YaHei UI", 9.5F));
            _fPage = AddFont(new Font("Microsoft YaHei UI", 11.5F, FontStyle.Bold));
            _fTitle = AddFont(new Font("Microsoft YaHei UI", 9.5F));
            _fDesc = AddFont(new Font("Microsoft YaHei UI", 8.25F));
            _fCtl = AddFont(new Font("Microsoft YaHei UI", 9F));
            _fClose = AddFont(new Font("Segoe UI", 12F));
        }

        private Font AddFont(Font f) { _fonts.Add(f); return f; }

        // ---------- 导航 ----------

        private Rectangle NavRect(int i)
        {
            return new Rectangle(Scale(12), Scale(12) + i * Scale(44), _nav.Width - Scale(24), Scale(36));
        }

        private int NavHit(Point p)
        {
            int i = (p.Y - Scale(12)) / Scale(44);
            if (i < 0 || i >= NavItems.Length) return -1;
            return NavRect(i).Contains(p) ? i : -1;
        }

        private void NavPaint(object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int i = 0; i < NavItems.Length; i++)
            {
                Rectangle r = NavRect(i);
                if (i == _page)
                {
                    using (SolidBrush b = new SolidBrush(P.SelBg)) g.FillPath(b, UiDraw.RoundedPath(r, Scale(6)));
                }
                else if (i == _navHot)
                {
                    using (SolidBrush b = new SolidBrush(P.Hover)) g.FillPath(b, UiDraw.RoundedPath(r, Scale(6)));
                }
                TextRenderer.DrawText(g, NavItems[i], _fNav, r, i == _page ? P.Accent : P.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
            using (Pen pen = new Pen(P.Border))
                g.DrawLine(pen, _nav.Width - 1, 0, _nav.Width - 1, _nav.Height);
        }

        // ---------- 页面构建 ----------

        private void BuildPage()
        {
            _building = true;
            CloseCalendarPreview();
            // 内容面板整块重建：靠 AutoScroll 开关重置滚动会残留上一页的滚动量
            // （SuspendLayout 期间被恢复），把新页整体顶下去形成顶部大片留白；
            // 新面板从零开始，双缓冲同时消除滚动重绘闪烁
            if (_content != null)
            {
                Controls.Remove(_content);
                _content.Dispose();
            }
            _cboClockFontSize = null;
            _taskbarStatus = null;
            _calendarFontSlider = null;
            _calendarFontValue = null;
            _calendarPreviewButton = null;
            _content = new DbPanel();
            // 顶部分隔线由窗体绘制，滚动区域从下一像素开始。
            _content.Location = new Point(_navW + 1, _headH + 1);
            _content.Size = new Size(ClientSize.Width - _navW - 1, ClientSize.Height - _headH - 1);
            _content.AutoScroll = true;
            _content.BackColor = P.Back;
            Controls.Add(_content);
            _content.BringToFront();
            _rowY = 0;
            switch (_page)
            {
                case 0: BuildAppearance(); break;
                case 1: BuildClock(); break;
                case 2: BuildInteract(); break;
                case 3: BuildHoliday(); break;
                case 4: BuildData(); break;
                case 5: BuildTaskbar(); break;
            }
            // 尾部留白（撑出滚动余量）
            Label tail = new Label();
            tail.Size = new Size(1, Scale(18));
            tail.Location = new Point(0, _rowY);
            tail.BackColor = P.Back;
            _content.Controls.Add(tail);
            _content.Select(); // 滚轮消息发给焦点控件：把焦点交给内容面板，切页后滚轮即可直接滚动
            _textDirty = false;
            _building = false;
        }

        private void AddPageTitle(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = _fPage;
            l.ForeColor = P.Text;
            l.BackColor = P.Back;
            l.AutoSize = true;
            l.Location = new Point(Scale(28), Scale(16));
            _content.Controls.Add(l);
            _rowY = Scale(16) + Scale(36);
        }

        // 一行：左侧标题(+灰色说明)，右侧控件，底部 1px 分隔线。
        // 返回说明 Label（无说明时返回 null）——「立即更新」行的动态状态文本用。
        private Label AddRow(string title, string desc, Control right, bool danger)
        {
            int padL = Scale(28), padR = Scale(24);
            int rowH = desc != null ? Scale(58) : Scale(44);

            Label t = new Label();
            t.Text = title;
            t.Font = _fTitle;
            t.ForeColor = danger ? P.Red : P.Text;
            t.BackColor = P.Back;
            t.AutoSize = true;
            t.Location = new Point(padL, _rowY + (desc != null ? Scale(9) : Scale(13)));
            _content.Controls.Add(t);

            Label descLabel = null;
            if (desc != null)
            {
                descLabel = new Label();
                descLabel.Text = desc;
                descLabel.Font = _fDesc;
                descLabel.ForeColor = P.Sub;
                descLabel.BackColor = P.Back;
                descLabel.AutoSize = true;
                descLabel.Location = new Point(padL, _rowY + Scale(31));
                _content.Controls.Add(descLabel);
            }

            if (right != null)
            {
                right.Font = _fCtl;
                right.BackColor = P.Back;
                right.ForeColor = P.Text;
                int cw = right is CheckBox ? right.GetPreferredSize(Size.Empty).Width : right.Width;
                right.Location = new Point(_content.Width - padR - cw, _rowY + (rowH - right.Height) / 2);
                _content.Controls.Add(right);
                right.BringToFront(); // WinForms 后加的 z 序在底：说明 Label 若过长延伸到按钮 x 区会盖住按钮（MCP 行实测），右侧控件一律提到最上层
            }

            Label sep = new Label();
            sep.BackColor = P.Border;
            sep.Location = new Point(padL, _rowY + rowH);
            sep.Size = new Size(_content.Width - padL - padR, 1);
            _content.Controls.Add(sep);
            _rowY += rowH;
            return descLabel;
        }

        // 全宽输入行：标题+说明在上，控件整行铺在下（Win11 文本输入行式样，避免长说明与右对齐控件相撞）
        private void AddRowFull(string title, string desc, Control right)
        {
            int padL = Scale(28), padR = Scale(24);
            int controlTop = Scale(desc == null ? 34 : 50);
            int rowH = Math.Max(Scale(88), controlTop + right.Height + Scale(8));

            Label t = new Label();
            t.Text = title;
            t.Font = _fTitle;
            t.ForeColor = P.Text;
            t.BackColor = P.Back;
            t.AutoSize = true;
            t.Location = new Point(padL, _rowY + Scale(9));
            _content.Controls.Add(t);

            if (desc != null)
            {
                Label d = new Label();
                d.Text = desc;
                d.Font = _fDesc;
                d.ForeColor = P.Sub;
                d.BackColor = P.Back;
                d.AutoSize = true;
                d.Location = new Point(padL, _rowY + Scale(31));
                _content.Controls.Add(d);
            }

            right.Location = new Point(padL, _rowY + controlTop);
            right.Width = _content.Width - padL - padR;
            _content.Controls.Add(right);

            Label sep = new Label();
            sep.BackColor = P.Border;
            sep.Location = new Point(padL, _rowY + rowH);
            sep.Size = new Size(_content.Width - padL - padR, 1);
            _content.Controls.Add(sep);
            _rowY += rowH;
        }

        // ---------- 通用控件工厂（统一接入主题色 + 即时保存事件） ----------

        private CheckBox NewCheck(bool val)
        {
            CheckBox cb = new CheckBox();
            cb.AutoSize = true;
            cb.Checked = val;
            cb.ForeColor = P.Text;
            cb.BackColor = P.Back;
            cb.Font = _fCtl;
            cb.CheckedChanged += delegate { Apply(); };
            return cb;
        }

        private ComboBox NewCombo(int w, int selIdx, object[] items)
        {
            ComboBox c = new ComboBox();
            c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.Size = new Size(w, Scale(24));
            foreach (object o in items) c.Items.Add(o);
            c.SelectedIndex = selIdx;
            c.SelectedIndexChanged += delegate { Apply(); };
            return c;
        }

        private RadioButton NewRadio(string text, bool val)
        {
            RadioButton rb = new RadioButton();
            rb.Text = text;
            rb.AutoSize = true;
            rb.Checked = val;
            rb.ForeColor = P.Text;
            rb.BackColor = P.Back;
            rb.Font = _fCtl;
            rb.CheckedChanged += delegate { Apply(); };
            return rb;
        }

        private void AddClockFontPreview()
        {
            int previewHeight = Scale(58);
            if (_clock != null) previewHeight = Math.Max(previewHeight, _clock.ClientSize.Height + Scale(8));
            var group = new Panel { Height = previewHeight, BackColor = P.Back };
            AddRowFull("任务栏字号", "切换后实时更新，字号随任务栏空间调整", group);
            _cboClockFontSize = NewCombo(Scale(126), Settings.ClockFontSize, new[] { "自动", "大", "更大" });
            _cboClockFontSize.AccessibleName = "任务栏字号";
            _cboClockFontSize.Font = _fCtl;
            _cboClockFontSize.Location = new Point(group.Width - _cboClockFontSize.Width,
                (group.Height - _cboClockFontSize.Height) / 2);

            var preview = new DbPanel
            {
                AccessibleName = "任务栏时钟预览",
                BackColor = P.Back,
                Size = new Size(group.Width - _cboClockFontSize.Width - Scale(12), group.Height),
            };
            preview.Paint += delegate(object sender, PaintEventArgs e)
            {
                bool hasClock = _clock != null && !_clock.IsDisposed;
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var outline = new Rectangle(0, 0, preview.Width - 1, preview.Height - 1);
                using (GraphicsPath path = UiDraw.RoundedPath(outline, Scale(6)))
                using (var fill = new SolidBrush(hasClock ? _clock.BackColor : P.BtnBg))
                using (var border = new Pen(P.Border))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(border, path);
                }
                if (hasClock)
                {
                    outline.Inflate(-Scale(8), -Scale(3));
                    _clock.DrawClockFace(g, outline);
                }
            };
            if (_clock != null)
            {
                InvalidateEventHandler refreshPreview = delegate { preview.Invalidate(); };
                _clock.Invalidated += refreshPreview;
                preview.Disposed += delegate { _clock.Invalidated -= refreshPreview; };
            }
            group.Controls.AddRange(new Control[] { preview, _cboClockFontSize });
        }

        private void AddCalendarFontSlider()
        {
            var group = new Panel { Height = Scale(34), BackColor = P.Back };
            AddRowFull("日历字号", "100%–200%，拖动滑块实时预览", group);
            int buttonWidth = Scale(96), labelWidth = Scale(54), gap = Scale(8);
            int sliderWidth = group.Width - buttonWidth - labelWidth - gap;
            _calendarFontSlider = new TrackBar
            {
                AccessibleName = "日历字号",
                AccessibleDescription = "从百分之百到百分之二百，每格增加百分之十",
                AutoSize = false,
                TickStyle = TickStyle.None,
                Maximum = Settings.MaxCalendarFontSize,
                LargeChange = 2,
                Value = Settings.CalendarFontSize,
                BackColor = P.Back,
                Size = new Size(sliderWidth, group.Height),
            };
            _calendarFontValue = new Label
            {
                Font = _fCtl,
                ForeColor = P.Text,
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(sliderWidth, 0),
                Size = new Size(labelWidth, group.Height),
            };
            _calendarPreviewButton = new Button
            {
                Text = "预览日历",
                Font = _fCtl,
                FlatStyle = FlatStyle.Flat,
                BackColor = P.BtnBg,
                ForeColor = P.Text,
                Location = new Point(group.Width - buttonWidth, Scale(2)),
                Size = new Size(buttonWidth, Scale(30)),
            };
            _calendarPreviewButton.FlatAppearance.BorderColor = P.Border;
            _calendarPreviewButton.Click += delegate
            {
                if (_calendarPreview == null) ShowCalendarPreview();
                else CloseCalendarPreview();
            };
            group.Controls.AddRange(new Control[] { _calendarFontSlider, _calendarFontValue, _calendarPreviewButton });
            UpdateCalendarFontValue();

            _calendarFontSlider.ValueChanged += delegate
            {
                if (_building) return;
                UpdateCalendarFontValue();
                if (Visible) ShowCalendarPreview();
                _calendarFontCommit.Stop();
                _calendarFontCommit.Start();
            };
        }

        private void UpdateCalendarFontValue()
        {
            _calendarFontValue.Text = CalendarPanel.PreferredFontScale(_calendarFontSlider.Value)
                .ToString("0%", CultureInfo.InvariantCulture);
        }

        private void ShowCalendarPreview()
        {
            Rectangle screen = Screen.FromRectangle(Bounds).WorkingArea;
            Control row = _calendarFontSlider.Parent;
            Rectangle controls = row.RectangleToScreen(row.ClientRectangle);
            int gap = Scale(10), step = _calendarFontSlider.Value;
            // 优先整块放到设置窗外侧。空间不足时利用导航栏一侧的空位，保留滑块和按钮。
            int leftSpace = controls.Left - screen.Left - gap;
            int rightSpace = screen.Right - controls.Right - gap;
            int width = Math.Max(1, Math.Min(screen.Width, Math.Max(leftSpace, rightSpace)));
            var area = new Rectangle(screen.Location, new Size(width, screen.Height));
            if (_calendarPreview == null) _calendarPreview = new CalendarPanel(area, step);
            else _calendarPreview.ResizeFontPreview(step, area.Size);

            int panelWidth = _calendarPreview.Width;
            int x = Left - gap - panelWidth, y = Top;
            if (x < screen.Left && (Right + gap + panelWidth <= screen.Right || rightSpace > leftSpace))
                x = Right + gap;
            if (panelWidth > Math.Max(leftSpace, rightSpace))
            {
                int above = controls.Top - screen.Top - gap, below = screen.Bottom - controls.Bottom - gap;
                _calendarPreview.ResizeFontPreview(step, new Size(screen.Width, Math.Max(1, Math.Max(above, below))));
                x = Left;
                y = above >= below ? controls.Top - gap - _calendarPreview.Height : controls.Bottom + gap;
            }
            _calendarPreview.Location = CalendarPanel.ClampPanelPosition(new Point(x, y), _calendarPreview.Size, screen);
            if (!_calendarPreview.Visible) _calendarPreview.Show();
            _calendarPreviewButton.Text = "收起预览";
        }

        private void CloseCalendarPreview()
        {
            if (_calendarPreview == null) return;
            CalendarPanel preview = _calendarPreview;
            _calendarPreview = null;
            preview.Close();
            if (_calendarPreviewButton != null && !_calendarPreviewButton.IsDisposed)
                _calendarPreviewButton.Text = "预览日历";
        }

        private RoundButton NewButton(string text, int w, bool primary)
        {
            RoundButton b = new RoundButton();
            b.Text = text;
            b.Size = new Size(w, Scale(30));
            b.Font = _fCtl;
            b.Primary = primary;
            b.Accent = P.Accent;
            if (primary) b.TextC = Color.White;
            else { b.TextC = P.Text; b.NeutralBg = P.BtnBg; b.NeutralBorder = P.Border; }
            return b;
        }

        // 文本框外包圆角描边容器（AgendaEditor 同款视觉）；失焦/回车提交，输入仅标脏
        private Panel NewTextWrap(TextBox tb, int w, int h)
        {
            Panel box = new Panel();
            box.Size = new Size(w, h);
            Color bg = P.Dark ? Color.FromArgb(40, 40, 40) : Color.FromArgb(250, 250, 250);
            Color bd = P.Dark ? Color.FromArgb(72, 72, 72) : Color.FromArgb(216, 216, 216);
            box.Paint += delegate(object s, PaintEventArgs e2)
            {
                Graphics g = e2.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle rb = new Rectangle(0, 0, box.Width - 1, box.Height - 1);
                using (GraphicsPath p = UiDraw.RoundedPath(rb, 6))
                {
                    using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, p);
                    using (Pen pen = new Pen(bd)) g.DrawPath(pen, p);
                }
            };
            tb.BorderStyle = BorderStyle.None;
            tb.Font = _fCtl;
            tb.BackColor = bg;
            tb.ForeColor = P.Text;
            tb.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; // AddRowFull 拉宽容器时跟随
            tb.Width = w - Scale(20);
            tb.Location = new Point(Scale(10), (h - tb.Height) / 2);
            tb.TextChanged += delegate { _textDirty = true; };
            tb.LostFocus += delegate { FlushText(); };
            tb.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; FlushText(); }
            };
            box.Controls.Add(tb);
            return box;
        }

        private Panel NewThemeRadios()
        {
            Panel pn = new Panel();
            pn.BackColor = P.Back;
            pn.Size = new Size(Scale(340), Scale(28));
            _rbFollow = NewRadio("跟随系统", Settings.ThemeMode == 0);
            _rbLight = NewRadio("浅色", Settings.ThemeMode == 1);
            _rbDark = NewRadio("深色", Settings.ThemeMode == 2);
            _rbFollow.Location = new Point(0, Scale(3));
            _rbLight.Location = new Point(Scale(112), Scale(3));
            _rbDark.Location = new Point(Scale(186), Scale(3));
            pn.Controls.AddRange(new Control[] { _rbFollow, _rbLight, _rbDark });
            return pn;
        }

        private Panel NewSwatches()
        {
            Panel pn = new Panel();
            pn.BackColor = P.Back;
            pn.Size = new Size(Scale(318), Scale(30));
            string[] swatches = { "#4472C4", "#C94F4F", "#2E8B57", "#D97941", "#7A5FB5", "#0F8A8A" };
            _swatchHtml = swatches;
            _swatchBtns = new Button[swatches.Length];
            for (int i = 0; i < swatches.Length; i++)
            {
                string c = swatches[i];
                Button b = new Button();
                b.Size = new Size(Scale(26), Scale(26));
                b.Location = new Point(i * Scale(34), Scale(2));
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderSize = 0;
                b.BackColor = ColorTranslator.FromHtml(c);
                b.ForeColor = Color.White;
                b.Font = _fCtl;
                b.Click += delegate { _accent = c; MarkSwatch(); Apply(); };
                _swatchBtns[i] = b;
                pn.Controls.Add(b);
            }
            MarkSwatch(); // 当前强调色标"✓"
            RoundButton custom = new RoundButton();
            custom.Text = "自定义…";
            custom.Size = new Size(Scale(76), Scale(28));
            custom.Location = new Point(6 * Scale(34) + Scale(2), Scale(1));
            custom.Primary = false;
            custom.Accent = P.Accent;
            custom.TextC = P.Sub;
            custom.NeutralBg = P.BtnBg;
            custom.NeutralBorder = P.Border;
            custom.Font = _fCtl;
            custom.Click += delegate
            {
                ColorDialog cd = new ColorDialog();
                cd.FullOpen = true;
                try { cd.Color = ColorTranslator.FromHtml(_accent); } catch { }
                if (cd.ShowDialog(this) == DialogResult.OK)
                {
                    _accent = "#" + cd.Color.R.ToString("X2") + cd.Color.G.ToString("X2") + cd.Color.B.ToString("X2");
                    MarkSwatch();
                    Apply();
                }
            };
            pn.Controls.Add(custom);
            return pn;
        }

        // ---------- 页 0 外观 ----------

        private void BuildAppearance()
        {
            AddPageTitle("外观");
            AddRow("主题模式", "日历面板与设置窗的深浅配色", NewThemeRadios(), false);
            AddRow("强调色", "选中态、按钮与强调元素的颜色", NewSwatches(), false);
            AddCalendarFontSlider();
            _cbWeekNum = NewCheck(Settings.ShowWeekNumbers);
            AddRow("显示周数列", "月历左侧显示 ISO 周数", _cbWeekNum, false);
            _cboCalendarWheel = NewCombo(Scale(130), Settings.CalendarWheelByMonth ? 0 : 1,
                new[] { "按月翻页", "连续滚动" });
            AddRow("日历滚轮", "选择每格翻一月或连续浏览相邻月份", _cboCalendarWheel, false);
        }

        // ---------- 页 1 时钟 ----------

        private void BuildClock()
        {
            AddPageTitle("时钟");
            AddClockFontPreview();
            _cbSeconds = NewCheck(Settings.ShowSeconds);
            AddRow("显示秒", "时间末尾追加秒数", _cbSeconds, false);
            _cbWeekday = NewCheck(Settings.ShowWeekday);
            AddRow("显示星期", "时间旁显示星期几", _cbWeekday, false);
            _cbDateLine = NewCheck(Settings.ShowDateLine);
            AddRow("显示日期行", "时钟第二行显示日期", _cbDateLine, false);

            _tbFormat = new TextBox();
            _tbFormat.Text = Settings.CustomTimeFormat;
            Panel fmtBox = NewTextWrap(_tbFormat, Scale(220), Scale(30));
            AddRowFull("自定义时间格式", "留空用预设；示例 HH:mm、HH:mm:ss、yyyy-MM-dd", fmtBox);

            // Z3：主时区行 = 「跟随系统」勾选框 + 城市下拉，打包进一个 Panel 右对齐。
            // 勾选后时钟走 Windows 时区（MainClock.Zone），下拉置灰但保留已选固定时区，
            // 取消勾选即恢复；说明文字随勾选态切换（跟随系统时显示当前系统时区）。
            // 下拉宽 170（最长项「协调世界时（UTC±0）」约 150）：给左侧说明行留出
            // 约 237px，放得下「系统时区：」前缀 + 常见时区名（实测 193~218px）
            Panel mainTzPanel = new Panel();
            mainTzPanel.BackColor = P.Back;
            int mainTzComboW = Scale(170);
            _cbMainTzFollow = NewCheck(Settings.MainTzFollowSystem);
            _cbMainTzFollow.Text = "跟随系统";
            _cboMainTz = NewCombo(mainTzComboW, IndexOfId(MainTzOptions, Settings.MainTzId), MainTzOptions);
            int cbMainW = _cbMainTzFollow.GetPreferredSize(Size.Empty).Width; // AutoSize 复选框实测宽
            mainTzPanel.Size = new Size(cbMainW + Scale(12) + mainTzComboW, Scale(24));
            _cbMainTzFollow.Location = new Point(0, (Scale(24) - _cbMainTzFollow.Height) / 2);
            _cboMainTz.Location = new Point(cbMainW + Scale(12), 0);
            mainTzPanel.Controls.Add(_cbMainTzFollow);
            mainTzPanel.Controls.Add(_cboMainTz);
            _lblMainTz = AddRow("主时区", "时钟、日历与提醒使用的时区", mainTzPanel, false);

            _cbTz2 = NewCheck(Settings.ShowSecondClock);
            AddRow("第二时区", "在时钟下方追加另一时区", _cbTz2, false);
            _cboTz = NewCombo(Scale(200), IndexOfId(TzOptions, Settings.SecondTzId), TzOptions);
            AddRow("第二时区城市", "第二时区显示的城市", _cboTz, false);
            _tbTzLabel = new TextBox();
            _tbTzLabel.Text = Settings.SecondTzLabel;
            Panel lblBox = NewTextWrap(_tbTzLabel, Scale(160), Scale(30));
            AddRow("第二时区标签", "留空用城市名", lblBox, false);

            _cbLocal = NewCheck(Settings.ShowLocalClock);
            AddRow("显示本地时间", "本机时区≠主时区时显示；一致时自动隐藏", _cbLocal, false);

            // 原右键菜单的低频入口收编到设置窗（菜单只留高频项）
            RoundButton ts = NewButton("打开…", Scale(96), false);
            AddRow("系统时间设置", "打开 Windows 的日期与时间设置", ts, false);
            ts.Click += delegate
            {
                try { Process.Start("ms-settings:dateandtime"); }
                catch { try { Process.Start("control", "timedate.cpl"); } catch { } }
            };

            RoundButton fit = NewButton("重新校准", Scale(96), false);
            AddRow("重新校准位置", "时钟与任务栏系统时钟错位后重新对位", fit, false);
            fit.Click += delegate
            {
                if (_clock != null && !_clock.IsDisposed) _clock.Recalibrate();
            };

            UpdateMainTzState(); // Z3：按勾选态置灰下拉并刷新说明文字
            UpdateTz2State();
            _cbTz2.CheckedChanged += delegate { UpdateTz2State(); };
            _cbMainTzFollow.CheckedChanged += delegate { UpdateMainTzState(); }; // Z3
        }

        // 第二时区关闭时置灰城市/标签
        private void UpdateTz2State()
        {
            bool on = _cbTz2 != null && _cbTz2.Checked;
            if (_cboTz != null) _cboTz.Enabled = on;
            if (_tbTzLabel != null && _tbTzLabel.Parent != null) _tbTzLabel.Parent.Enabled = on;
        }

        // Z3：主时区「跟随系统」勾选时置灰城市下拉（保留已选固定时区，取消勾选即恢复），
        // 说明文字切换为当前系统时区（如「系统时区：太平洋标准时间（UTC-8）」）。
        // 说明行与右侧勾选框+下拉同行、不能伸进面板底下：前缀只用「系统时区：」4 字
        // （更长的"与 Windows 时区一致"之类放不下）；个别超长时区名的尾巴会被面板
        // 左缘盖住，属可接受的降级
        private void UpdateMainTzState()
        {
            bool follow = _cbMainTzFollow != null && _cbMainTzFollow.Checked;
            if (_cboMainTz != null) _cboMainTz.Enabled = !follow;
            if (_lblMainTz != null)
            {
                if (!follow) _lblMainTz.Text = "时钟、日历与提醒使用的时区";
                else
                {
                    string sysTz = MainClock.SystemZoneLabel();
                    _lblMainTz.Text = sysTz.Length > 0 ? "系统时区：" + sysTz : "跟随 Windows 的时区设置";
                }
            }
        }

        // ---------- 页 5 植入任务栏 ----------

        private void BuildTaskbar()
        {
            AddPageTitle("植入任务栏");
            bool windows10 = TaskbarLayout.WindowsBuild < 22000;
            RoundButton clock = NewButton("任务栏设置", Scale(96), false);
            AddRow("隐藏系统时钟", windows10
                ? "在通知区域的系统图标设置中关闭“时钟”"
                : "在任务栏行为中关闭“在系统托盘中显示时间和日期”", clock, false);
            clock.Click += delegate { OpenWindowsPage("ms-settings:taskbar"); };

            RoundButton notifications = windows10 ? NewButton("任务栏设置", Scale(96), false) : null;
            AddRow(windows10 ? "通知图标（可选）" : "Windows 通知中心",
                windows10 ? "可隐藏「操作中心」图标；Win+A 仍可查看通知"
                    : "隐藏系统时钟不会关闭通知，Win+N 仍可查看通知和日历", notifications, false);
            if (notifications != null)
                notifications.Click += delegate { OpenWindowsPage("ms-settings:taskbar"); };

            _cbEmbed = NewCheck(Settings.EmbedInTaskbar);
            _cbEmbed.AccessibleName = "启用任务栏植入";
            AddRow("启用任务栏植入", "默认漂浮。开启后只使用检测到的空白，找不到空位时隐藏表盘", _cbEmbed, false);
            _cboTaskbarWidth = NewCombo(Scale(120), Array.IndexOf(Settings.TaskbarWidths, Settings.TaskbarWidth),
                Array.ConvertAll(Settings.TaskbarWidths, width => width + " 像素"));
            _cboTaskbarWidth.AccessibleName = "植入宽度";
            _cboTaskbarWidth.Enabled = _cbEmbed.Checked;
            AddRow("植入宽度", "随屏幕缩放调整，空间不足时自动收窄", _cboTaskbarWidth, false);

            RoundButton retry = NewButton("重新检测", Scale(96), false);
            _taskbarStatus = AddRow("当前状态", "", retry, false);
            RefreshTaskbarStatus();
            retry.Click += delegate { if (_clock != null && !_clock.IsDisposed) _clock.Recalibrate(); };
            RoundButton restore = NewButton("任务栏设置", Scale(96), false);
            AddRow("恢复系统时钟", "关闭植入后，在任务栏设置中重新开启系统时钟", restore, false);
            restore.Click += delegate { OpenWindowsPage("ms-settings:taskbar"); };
        }

        internal void RefreshTaskbarStatus()
        {
            if (_taskbarStatus != null && !_taskbarStatus.IsDisposed)
                _taskbarStatus.Text = _clock == null ? "漂浮显示" : _clock.TaskbarStatus;
        }

        private void OpenWindowsPage(string uri)
        {
            try { Process.Start(uri); }
            catch (System.ComponentModel.Win32Exception)
            {
                MessageBox.Show(this, "请按 Win+I，手动打开对应的 Windows 设置页。", Brand.DisplayName);
            }
        }

        // ---------- 页 2 提醒与交互 ----------
        private void BuildInteract()
        {
            AddPageTitle("提醒与交互");
            _cboClickL = NewCombo(Scale(150), ClampAction(Settings.ClickActionLeft, 0), ClickActions);
            AddRow("左键单击时钟", "点击任务栏时钟执行的动作", _cboClickL, false);
            _cboClickM = NewCombo(Scale(150), ClampAction(Settings.ClickActionMiddle, 1), ClickActions);
            AddRow("中键单击时钟", "中键点击任务栏时钟执行的动作", _cboClickM, false);
            _cboAdv = NewCombo(Scale(130), AdvIndex(), AdvLabels());
            AddRow("日程提醒提前", "日程开始前弹出气泡提醒的提前量", _cboAdv, false);
            _cbHotkey = NewCheck(Settings.HotkeyEnabled);
            AddRow("全局热键 Ctrl+Alt+C", "打开/关闭日历面板（与其他程序热键冲突时静默放弃）", _cbHotkey, false);
        }

        private static int ClampAction(int v, int defIdx)
        {
            return v >= 0 && v < ClickActions.Length ? v : defIdx;
        }

        private static string[] AdvLabels()
        {
            string[] a = new string[_advOptions.Length];
            for (int i = 0; i < _advOptions.Length; i++) a[i] = _advOptions[i] == 0 ? "不提前" : _advOptions[i] + " 分钟";
            return a;
        }

        private int AdvIndex()
        {
            int i = Array.IndexOf(_advOptions, Settings.RemindAdvanceMinutes);
            return i >= 0 ? i : 0;
        }

        // ---------- 页 3 假日与日程 ----------

        private void BuildHoliday()
        {
            AddPageTitle("假日与日程");
            _cbAutoFetch = NewCheck(Settings.AutoFetchHolidays);
            AddRow("自动更新假日数据", "holiday-cn 数据源，每日一次", _cbAutoFetch, false);

            RoundButton fetch = NewButton("立即更新", Scale(96), false);
            _lblFetch = AddRow("假日数据", FetchStateText(), fetch, false);
            fetch.Click += delegate
            {
                fetch.Enabled = false;
                if (_lblFetch != null) _lblFetch.Text = "正在更新…";
                HolidayFeed.FetchAsync(delegate(bool fetchOk)
                {
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            fetch.Enabled = true;
                            if (_lblFetch != null && !_lblFetch.IsDisposed)
                                _lblFetch.Text = fetchOk ? "更新完成：" + Settings.HolidaysFetchedAt : "更新失败（离线时使用缓存/内置规则）";
                        });
                    }
                    catch { }
                });
            };

            RoundButton hol = NewButton("配置…", Scale(96), false);
            AddRow("节假日配置", "月历上点选标 休/班，再点一次取消；无需记格式", hol, false);
            hol.Click += delegate
            {
                try { new HolidayOverrideForm().ShowDialog(this); }
                catch (Exception ex) { MessageBox.Show("打开节假日配置失败：" + ex.Message, Brand.DisplayName); }
            };

            RoundButton ag = NewButton("管理…", Scale(96), false);
            AddRow("日程管理", "结构化管理日程与倒数日；纯文本编辑为弹窗内可选入口", ag, false);
            ag.Click += delegate
            {
                try { new AgendaManagerForm().ShowDialog(this); }
                catch (Exception ex) { MessageBox.Show("打开日程管理失败：" + ex.Message, Brand.DisplayName); }
            };

            RoundButton fs = NewButton("飞书同步…", Scale(116), false);
            _lblFeishu = AddRow("飞书同步", FeishuSyncStatusText(), fs, false); // U5：行摘要与弹窗同一状态来源
            fs.Click += delegate
            {
                try
                {
                    new FeishuSyncForm().ShowDialog(this);
                    // U5：弹窗关闭后刷新本行摘要（设置窗仍存活时）——连接/故障/暂停状态直接可见
                    if (_lblFeishu != null && !_lblFeishu.IsDisposed) _lblFeishu.Text = FeishuSyncStatusText();
                }
                catch (Exception ex) { MessageBox.Show("打开飞书同步失败：" + ex.Message, Brand.DisplayName); }
            };

            RoundButton dav = NewButton("CalDAV…", Scale(116), false);
            Label davStatus = AddRow("CalDAV · iCloud", CalDavSync.Status, dav, false);
            dav.Click += delegate
            {
                using (var form = new CalDavForm()) form.ShowDialog(this);
                if (!davStatus.IsDisposed) davStatus.Text = CalDavSync.Status;
            };
        }

        // U5：设置页「飞书同步」行的状态摘要（与弹窗头部同一 DeriveState/StatusSummary）
        private string FeishuSyncStatusText()
        {
            if (CalendarSync.WritesPaused && Settings.FeishuCalId.Length > 0)
                return "备份恢复后已暂停 · 点击查看";
            return FeishuSync.StatusSummary(
                FeishuSync.DeriveState(Settings.FeishuAppId.Length > 0 && Settings.FeishuSecretEnc.Length > 0,
                    Settings.FeishuCalId.Length > 0,
                    Settings.FeishuEnabled, Settings.FeishuLastError),
                Settings.FeishuLastSync, Settings.FeishuPollMinutes, Settings.FeishuLastError, DateTime.Now);
        }

        // ---------- 页 4 数据与备份 ----------

        private void BuildData()
        {
            AddPageTitle("数据与备份");
            _cbAutoStart = NewCheck(ClockForm.IsAutoStart());
            AddRow("开机自启", "登录 Windows 时自动启动", _cbAutoStart, false);

            RoundButton exp = NewButton("导出配置…", Scale(116), false);
            AddRow("导出配置", "设置+节假日+日程打包为单文件备份", exp, false);
            exp.Click += delegate
            {
                try
                {
                    SaveFileDialog dlg = new SaveFileDialog();
                    dlg.Filter = "配置备份 (*.txt)|*.txt";
                    dlg.FileName = Brand.DisplayName + "-备份-" + DateTime.Now.ToString("yyyyMMdd") + ".txt";
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        ConfigBundle.Export(dlg.FileName);
                        MessageBox.Show("已导出到：\n" + dlg.FileName, Brand.DisplayName);
                    }
                }
                catch (Exception ex) { MessageBox.Show("导出失败：" + ex.Message, Brand.DisplayName); }
            };

            RoundButton imp = NewButton("导入配置…", Scale(116), false);
            AddRow("导入配置", "还原本地配置与日程，暂停日历双向同步", imp, false);
            imp.Click += delegate
            {
                string path;
                using (var dlg = new OpenFileDialog())
                {
                    dlg.Filter = "配置备份 (*.txt)|*.txt";
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    path = dlg.FileName;
                }
                ConfigBundle.ImportPreview preview;
                try { preview = ConfigBundle.Preview(path); }
                catch (FormatException ex) { MessageBox.Show(this, "备份格式错误。\n" + ex.Message, Brand.DisplayName); return; }
                catch (Exception ex) { MessageBox.Show(this, "无法读取备份或当前日程。\n" + ex.Message, Brand.DisplayName); return; }
                if (MessageBox.Show(this, preview.Summary + "\n\n还原会暂停日历双向同步。恢复同步前请核对两端日程，恢复后按同步规则对账。", Brand.DisplayName,
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                bool confirmedClear = false;
                if (preview.ClearsAgenda)
                {
                    confirmedClear = MessageBox.Show(this, "此备份没有有效日程。还原后会移除当前日程，原文件将保留为可恢复副本。确定继续？", "确认清空日程",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
                    if (!confirmedClear) return;
                }
                Enabled = false;
                UseWaitCursor = true;
                System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    string error = null, recovery = null;
                    try { recovery = ConfigBundle.Import(preview, confirmedClear); }
                    catch (Exception ex) { error = "备份读取或写入失败。\n" + ex.Message; }
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            if (IsDisposed) return;
                            Enabled = true;
                            UseWaitCursor = false;
                            if (error != null)
                            {
                                MessageBox.Show(this, error, Brand.DisplayName);
                                return;
                            }
                            CalendarData.ReloadOverrides();
                            CalDavSync.Initialize();
                            if (_clock != null && !_clock.IsDisposed) _clock.RefreshSettings();
                            Retheme();
                            string message = "本地备份已还原。日历双向同步已暂停，可在同步设置中恢复。";
                            if (recovery != null) message += "\n\n导入前的日程副本\n" + recovery;
                            MessageBox.Show(this, message, Brand.DisplayName);
                        });
                    }
                    catch (InvalidOperationException) { }
                });
            };

            RoundButton reset = NewButton("恢复默认设置", Scale(120), false);
            AddRow("恢复默认设置", "仅重置设置项；保留日程、节假日与同步配置", reset, true);
            reset.Click += delegate
            {
                if (MessageBox.Show("恢复默认设置？\n日程、节假日与同步配置会保留。", Brand.DisplayName,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                Settings.ResetToDefaults();
                if (_clock != null && !_clock.IsDisposed) _clock.RefreshSettings();
                Retheme();
            };

            // MCP 接入（本地 AI 读/写日程，面向开发者）：bridge 是独立 stdio 小程序，由 AI 宿主
            // 拉起，直读/原子写 agenda.txt；本程序 15 秒内自动感知外部改动（见 README「MCP 接入」）。
            // 此处只提供一键复制接入配置——无需本程序放行任何权限
            RoundButton mcp = NewButton("复制接入配置", Scale(116), false);
            AddRow("MCP 接入（本地 AI）", "复制 mcpServers 配置 JSON，粘贴到 AI 宿主即可读写日程", mcp, false);
            mcp.Click += delegate
            {
                try
                {
                    string bridge = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ChinaClockMcpBridge.exe");
                    bool has = File.Exists(bridge);
                    string cmd = (has ? bridge : "D:/path/to/ChinaClockMcpBridge.exe").Replace("\\", "/");
                    // 便携数据目录（审查 R08）：GUI 经 CHINA_CLOCK_DATA_DIR 运行时，接入配置
                    // 必须把同一目录传给 bridge——宿主不继承 GUI 的环境变量，缺了会各自
                    // 回落 %APPDATA% 各读一套日程
                    string defaultDir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChinaClock");
                    bool portable = !string.Equals(AgendaStore.DataDir, defaultDir, StringComparison.OrdinalIgnoreCase);
                    string envJson = portable
                        ? ",\"env\":{\"CHINA_CLOCK_DATA_DIR\":\"" + AgendaStore.DataDir.Replace("\\", "\\\\") + "\"}"
                        : "";
                    Clipboard.SetText("{\"mcpServers\":{\"china-clock\":{\"command\":\"" + cmd + "\",\"args\":[]" + envJson + "}}}");
                    MessageBox.Show(has
                        ? "已复制接入配置 JSON。\n\n粘贴到 AI 宿主的 MCP 配置（mcpServers）并重启宿主，\n即可对 AI 说「看看我这周有什么日程」。\n\nbridge 路径：" + bridge
                        + (portable ? "\n已包含便携数据目录（与界面共用同一份日程）：" + AgendaStore.DataDir : "")
                        : "已复制接入配置 JSON（其中 bridge 路径是占位符）。\n\n未在本程序目录找到 ChinaClockMcpBridge.exe——\n请按 README 编译后与本程序放同一目录，再重新复制。",
                        Brand.DisplayName);
                }
                catch (Exception ex) { MessageBox.Show("复制失败：" + ex.Message, Brand.DisplayName); }
            };
        }

        // ---------- 即时保存 ----------

        // 当前页控件值 → Settings → 写盘 → 刷新时钟；页 0 主题/强调色变更时自身即时换肤
        private void Apply()
        {
            if (_building) return;
            int oldTheme = Settings.ThemeMode;
            string oldAccent = Settings.Accent;
            bool calendarLayoutChanged = false;
            switch (_page)
            {
                case 0:
                    bool oldWeekNumbers = Settings.ShowWeekNumbers, oldPaging = Settings.CalendarWheelByMonth;
                    Settings.ShowWeekNumbers = _cbWeekNum.Checked;
                    if (_cboCalendarWheel.SelectedIndex >= 0) Settings.CalendarWheelByMonth = _cboCalendarWheel.SelectedIndex == 0;
                    calendarLayoutChanged = Settings.ShowWeekNumbers != oldWeekNumbers || Settings.CalendarWheelByMonth != oldPaging;
                    _calendarFontCommit.Stop();
                    Settings.CalendarFontSize = _calendarFontSlider.Value;
                    Settings.ThemeMode = _rbDark.Checked ? 2 : (_rbLight.Checked ? 1 : 0);
                    Settings.Accent = _accent;
                    break;
                case 1:
                    if (_cboClockFontSize.SelectedIndex >= 0) Settings.ClockFontSize = _cboClockFontSize.SelectedIndex;
                    Settings.ShowSeconds = _cbSeconds.Checked;
                    Settings.ShowWeekday = _cbWeekday.Checked;
                    Settings.ShowDateLine = _cbDateLine.Checked;
                    Settings.ShowLocalClock = _cbLocal.Checked;
                    Settings.CustomTimeFormat = _tbFormat.Text.Trim();
                    SettingsForm.TzItem mainTz = _cboMainTz.SelectedItem as SettingsForm.TzItem;
                    if (mainTz != null) Settings.MainTzId = mainTz.Id;
                    Settings.MainTzFollowSystem = _cbMainTzFollow.Checked; // Z3：跟随系统；MainTzId 照常记录固定选择，取消勾选即恢复
                    Settings.ShowSecondClock = _cbTz2.Checked;
                    SettingsForm.TzItem tz = _cboTz.SelectedItem as SettingsForm.TzItem;
                    if (tz != null)
                    {
                        Settings.SecondTzId = tz.Id;
                        if (_tbTzLabel.Text.Trim().Length > 0) Settings.SecondTzLabel = _tbTzLabel.Text.Trim();
                        else Settings.SecondTzLabel = tz.Label;
                    }
                    break;
                case 2:
                    if (_cboClickL.SelectedIndex >= 0) Settings.ClickActionLeft = _cboClickL.SelectedIndex;
                    if (_cboClickM.SelectedIndex >= 0) Settings.ClickActionMiddle = _cboClickM.SelectedIndex;
                    if (_cboAdv.SelectedIndex >= 0) Settings.RemindAdvanceMinutes = _advOptions[_cboAdv.SelectedIndex];
                    Settings.HotkeyEnabled = _cbHotkey.Checked;
                    break;
                case 3:
                    Settings.AutoFetchHolidays = _cbAutoFetch.Checked;
                    break;
                case 4:
                    ClockForm.SetAutoStart(_cbAutoStart.Checked);
                    break;
                case 5:
                    _cboTaskbarWidth.Enabled = _cbEmbed.Checked;
                    Settings.EmbedInTaskbar = _cbEmbed.Checked;
                    if (_cboTaskbarWidth.SelectedIndex >= 0)
                        Settings.TaskbarWidth = Settings.TaskbarWidths[_cboTaskbarWidth.SelectedIndex];
                    break;
            }
            Settings.Save();
            if (_clock != null && !_clock.IsDisposed) _clock.RefreshSettings();
            if (_page == 0 && (Settings.ThemeMode != oldTheme ||
                !string.Equals(Settings.Accent, oldAccent, StringComparison.OrdinalIgnoreCase)))
                Retheme();
            else if (calendarLayoutChanged && _calendarPreview != null) ShowCalendarPreview();
        }

        private void CommitCalendarFont()
        {
            _calendarFontCommit.Stop();
            if (_page == 0 && _calendarFontSlider != null && _calendarFontSlider.Value != Settings.CalendarFontSize)
                Apply();
        }

        // 文本框编辑提交（失焦/回车/关窗兜底）；无未提交编辑时为空操作
        private void FlushText()
        {
            if (_building || !_textDirty) return;
            _textDirty = false;
            Apply();
        }

        // 主题/强调色变更（或导入/恢复默认）后：重载配色并重建当前页
        private void Retheme()
        {
            bool showCalendarPreview = _calendarPreview != null;
            P = PanelPalette.Load();
            BackColor = P.Back;
            _nav.BackColor = P.Back;
            _content.BackColor = P.Back;
            MakeFonts(); // 旧字体在窗体关闭时统一释放
            Invalidate();
            _nav.Invalidate();
            BuildPage();
            if (showCalendarPreview) ShowCalendarPreview();
        }

        // 色板选中态：与当前 _accent 一致的色块标 ✓
        private void MarkSwatch()
        {
            if (_swatchBtns == null || _swatchHtml == null) return;
            for (int i = 0; i < _swatchBtns.Length; i++)
                _swatchBtns[i].Text = string.Equals(_swatchHtml[i], _accent, StringComparison.OrdinalIgnoreCase) ? "✓" : "";
        }

        private static string FetchStateText()
        {
            return Settings.HolidaysFetchedAt.Length > 0 ? "上次更新：" + Settings.HolidaysFetchedAt : "尚未更新（离线时使用缓存/内置规则）";
        }

        // ---------- 无边框窗：头部绘制 / 拖动 / 关闭 ----------

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            using (SolidBrush border = new SolidBrush(P.Border))
                g.FillRectangle(border, _navW, _headH, ClientSize.Width - _navW - 1, 1);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = UiDraw.RoundedPath(new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1), Scale(10)))
            using (Pen pen = new Pen(P.Border))
                g.DrawPath(pen, p);
            TextRenderer.DrawText(g, Brand.DisplayName + " · 设置", _fHeader,
                new Rectangle(Scale(20), 0, _navW - Scale(40), _headH), P.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (_closeHot)
                using (SolidBrush b = new SolidBrush(P.Hover))
                    g.FillPath(b, UiDraw.RoundedPath(_closeRect, Scale(6)));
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
            if (e.Y < _headH)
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
    }
}
