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
    // 无边框圆角自绘，跟随 PanelPalette 深浅色主题与强调色。选项改动即时保存。
    // 坐标按 96dpi 设计、经 Scale() 按 DPI 缩放（AutoScaleMode 关闭，避免双重缩放）。
    // 导航只留常用的六页（外观 / 时钟 / 桌面 / 日程与提醒 / 备份与同步 / 关于与更新）；
    // 低频设置各归其位：位置重置在「关于与更新」的重置弹窗里，桌面伙伴、订阅额度
    // 的细节在各自的「调整」弹窗里。
    internal sealed partial class SettingsForm : Form
    {
        private readonly ClockForm _clock;
        private PanelPalette P;
        private float _s;
        private int _navW, _headH, _navStep, _pageWidth;

        private Font _fHeader, _fNav, _fNavIcon, _fPage, _fTitle, _fHeading, _fDesc, _fCtl, _fClose;
        private readonly List<Font> _fonts = new List<Font>(); // 统一在窗体关闭时释放

        private Panel _nav, _content;
        private RowSheet _sheet;          // 当前页的行式布局（切页重建；行高和控件工厂与设置弹窗共用）
        private int _page = AppearancePage;
        private int _navHot = -1;
        private bool _closeHot;
        private Rectangle _closeRect;

        private bool _building;            // 构建页面期间抑制即时保存事件
        private int _rowY { get { return _sheet.RowY; } set { _sheet.RowY = value; } } // 构建当前页时的行游标

        // 页号固定，供组件菜单和 --settings:N 等入口使用。侧栏行号通过 NavOrder 映射到页号。
        internal const int AppearancePage = 0, ClockPage = 1, AgendaPage = 2, SyncPage = 3, DesktopPage = 4;
        private static readonly int[] NavOrder = { AppearancePage, ClockPage, DesktopPage, AgendaPage, SyncPage, AboutPage };
        private static readonly string[] NavIcons = { "\uE790", "\uE823", "\uE787", "\uE895", "\uE7F4", "\uE946" };
        private static readonly string[] NavItems = { "外观", "时钟", "日程与提醒", "备份与同步", "桌面", "关于与更新" };

        // 当前页控件引用（切页重建；即时保存模式下无跨页脏状态）
        private CheckBox _cbLocal, _cbWeekNum, _cbAutoFetch, _cbHotkey, _cbReminderHistory;
        private CheckBox _cbCompanion, _cbQuota;
        private int[] _advValues = _advOptions; // H1：提前量下拉的值（含列表外的当前值），下标与 _cboAdv 对应
        private ComboBox _cboTz, _cboMainTz, _cboClickL, _cboClickM, _cboAdv, _cboNextAgenda;
        private ComboBox _cboCalendarWheel;
        private TrackBar _calendarFontSlider;
        private Label _calendarFontValue;
        private RoundButton _calendarPreviewButton;
        private CalendarPanel _calendarPreview;
        private bool _previewDismissed, _manualPreview, _previewReady;
        private readonly Timer _calendarFontCommit = new Timer { Interval = 180 };
        private RadioButton _rbFollow, _rbLight, _rbDark;
        private Label _lblFetch;
        private Label _lblTaskbarTime, _calendarKeyStatus;
        private Label _lblFeishu; // U5：「飞书同步」行摘要（弹窗关闭后刷新）
        private string _accent;
        private Button[] _swatchBtns;   // 强调色色板（选中态标 ✓）
        private string[] _swatchHtml;

        private const int ComboWidth = 130; // 单选项下拉框统一宽度：时钟页两个鼠标动作并排后仍给说明留出位置

        // 时钟点击动作文案（下标即动作枚举：0=面板 1=设置 2=新建日程 3=无 4=通知中心）
        private static readonly string[] ClickActions = { "打开日历面板", "打开设置", "新建日程", "无操作", "系统通知中心" };
        private static readonly int[] _advOptions = { 0, 1, 3, 5, 10, 15, 30 };

        // F3：主时区候选（北京默认 + 常用城市）；第二时区沿用常用城市表。
        // 两个时区都在下拉首项放状态项：主时区「跟随系统」，第二时区「不显示」。
        // 主时区跟随系统时仍保留已选固定城市，切回城市即可恢复。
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
            : this(clock, startPage, (clock != null && !clock.IsDisposed && !clock.Bounds.IsEmpty
                ? Screen.FromRectangle(clock.Bounds) : Screen.PrimaryScreen).WorkingArea) { }

        internal SettingsForm(ClockForm clock, int startPage, Rectangle wa)
        {
            _clock = clock;
            _updates = clock == null ? new AppUpdates(null) : clock.Updates;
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
            int w = Math.Min(Scale(720), wa.Width), h = Math.Min(Scale(520), wa.Height);
            // 窄屏先收窄侧栏，再压缩内容区。小于 640 DIP 时仍可滚动到最右侧。
            _navW = Math.Max(Scale(132), Math.Min(Scale(168), w - Scale(552)));
            _headH = Scale(48);
            _pageWidth = Math.Max(w - _navW, Scale(508)) - 2;
            ClientSize = new Size(w, h);
            P = PanelPalette.ForSettings();
            BackColor = P.Back;
            MakeFonts();
            UiDraw.EnableCorners(this, () => Scale(10), () => P);

            int margin = Scale(16);
            Location = new Point(Math.Max(wa.Left, wa.Right - Width - margin),
                Math.Max(wa.Top, wa.Bottom - Height - margin));

            _closeRect = new Rectangle(w - Scale(16) - Scale(32), Scale(8), Scale(32), Scale(32));

            // 左侧分类导航（自绘：选中 SelBg+强调色，悬停 Hover；双缓冲防悬停闪烁）
            _nav = new DbPanel();
            // 外框和分隔线由窗体绘制，子控件避开两侧的 1 像素描边及底部圆角。
            _nav.Bounds = Rectangle.FromLTRB(1, _headH, _navW - 1, h - Scale(10));
            // 预留顶部间距和底部版本号，绘制与命中测试共用同一行距。
            _navStep = Math.Max(1, Math.Min(Scale(44), (_nav.Height - Scale(12) - Scale(36)) / NavOrder.Length));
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
                if (e.Button != MouseButtons.Left) return;
                int i = NavHit(e.Location);
                if (i >= 0 && NavOrder[i] != _page) OpenSettingsPage(NavOrder[i]);
            };
            Controls.Add(_nav);

            // 右侧内容区由 BuildPage() 按当前页整块创建（每次切页重建，无滚动残留）

            AddNavFooter();
            _updates.Changed += UpdatesChanged;
            // 下载期间关掉设置窗即取消重启（见 AppUpdates.Install）。
            FormClosed += delegate { if (_updates.Installing) _updates.CancelRestart = true; };
            _calendarFontCommit.Tick += delegate { CommitCalendarFont(); };
            Shown += delegate { _previewReady = true; RestoreCalendarPreview(); };
            ResizeEnd += delegate { RestoreCalendarPreview(); };
            Disposed += delegate
            {
                CloseCalendarPreview();
                _updates.Changed -= UpdatesChanged;
                _calendarFontCommit.Dispose();
                foreach (Font f in _fonts) f.Dispose();
                _fonts.Clear();
            };

            FormClosing += delegate { _previewReady = false; CommitCalendarFont(); CloseCalendarPreview(); };
            BuildPage();
        }

        private void MakeFonts()
        {
            _fHeader = AddFont(new Font("Microsoft YaHei UI", Scale(15), FontStyle.Bold, GraphicsUnit.Pixel));
            _fNav = _fCtl = AddFont(SettingsStyle.Body(Scale));
            _fNavIcon = AddFont(new Font("Segoe MDL2 Assets", Scale(15), GraphicsUnit.Pixel));
            _fPage = AddFont(SettingsStyle.Title(Scale));
            _fTitle = _fHeading = AddFont(SettingsStyle.Heading(Scale));
            _fDesc = AddFont(SettingsStyle.Caption(Scale));
            _fClose = AddFont(new Font("Segoe UI", Scale(19), GraphicsUnit.Pixel));
        }

        private Font AddFont(Font f) { _fonts.Add(f); return f; }

        // ---------- 导航 ----------

        private Rectangle NavRect(int i)
        {
            int top = Scale(12) + i * _navStep;
            return new Rectangle(Scale(12), top, _nav.Width - Scale(24),
                Math.Min(Scale(36), Math.Max(1, _navStep - Scale(2))));
        }

        private int NavHit(Point p)
        {
            int i = (p.Y - Scale(12)) / _navStep;
            if (i < 0 || i >= NavOrder.Length) return -1;
            return NavRect(i).Contains(p) ? i : -1;
        }

        private void NavPaint(object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color mark = PanelPalette.Contrast(P.Accent, P.Back) < 2 ? P.Link : P.Accent;
            for (int i = 0; i < NavOrder.Length; i++)
            {
                int page = NavOrder[i];
                Rectangle r = NavRect(i);
                bool selected = page == _page;
                if (selected || i == _navHot)
                {
                    using (var path = UiDraw.RoundedPath(r, Scale(8)))
                    using (var b = new SolidBrush(selected ? P.SelBg : P.Hover)) g.FillPath(b, path);
                }
                if (selected)
                    using (var b = new SolidBrush(mark))
                        g.FillRectangle(b, r.Left + Scale(4), r.Top + r.Height / 4, Scale(3), r.Height / 2);

                bool compact = r.Width < Scale(132);
                if (!compact)
                    TextRenderer.DrawText(g, NavIcons[page], _fNavIcon,
                        new Rectangle(r.Left + Scale(13), r.Top, Scale(22), r.Height), selected ? P.Link : P.Sub,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                int indent = Scale(compact ? 14 : 41);
                TextRenderer.DrawText(g, NavItems[page], selected ? _fHeading : _fNav,
                    new Rectangle(r.Left + indent, r.Top, r.Width - indent - Scale(16), r.Height), P.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding
                    | (compact ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left));
                // 有尚未处理的新版本时，在「关于与更新」右侧点一个强调色圆点。
                if (page == AboutPage && _updates != null && _updates.State.Notify(DateTime.UtcNow.Ticks))
                {
                    int size = Scale(6);
                    using (SolidBrush dot = new SolidBrush(mark))
                        g.FillEllipse(dot, new Rectangle(r.Right - Scale(14), r.Top + (r.Height - size) / 2, size, size));
                }
            }
        }

        // ---------- 页面构建 ----------

        private void BuildPage()
        {
            _building = true;
            try
            {
            CloseCalendarPreview();
            // 内容面板整块重建：靠 AutoScroll 开关重置滚动会残留上一页的滚动量
            // （SuspendLayout 期间被恢复），把新页整体顶下去形成顶部大片留白；
            // 新面板从零开始，双缓冲同时消除滚动重绘闪烁
            if (_content != null)
            {
                Controls.Remove(_content);
                _content.Dispose();
            }
            _calendarFontSlider = null;
            _calendarFontValue = null;
            _calendarPreviewButton = null;
            _content = new DbPanel();
            // 让原生滚动条也保持在外框内，滚动或切页时不擦除边线。
            _content.Bounds = Rectangle.FromLTRB(_navW + 1, _headH + 1, ClientSize.Width - 1, _nav.Bottom);
            _content.BackColor = P.Back;
            _sheet = new RowSheet(_content, P, Scale, _fPage, _fTitle, _fDesc, _fCtl, Apply, _pageWidth, true);
            Controls.Add(_content);
            _content.BringToFront();
            switch (_page)
            {
                case AppearancePage: BuildAppearance(); break;
                case ClockPage: BuildClock(); break;
                case AgendaPage: BuildAgenda(); break;
                case SyncPage: BuildSync(); break;
                case DesktopPage: BuildDesktop(); break;
                case AboutPage: BuildAbout(); break;
            }
            _sheet.AddTail();
            // 「关于与更新」的结果区展开或收起时，要连同尾部留白一起移动下方的行。
            if (_page == AboutPage) FinishAboutLayout();
            _content.Select(); // 滚轮消息发给焦点控件：把焦点交给内容面板，切页后滚轮即可直接滚动
            }
            finally { _building = false; }
        }

        // 行布局与控件工厂都在 RowSheet 里，这里转发，页面代码只管排什么。
        private void AddPageTitle(string text) { _sheet.AddPageTitle(text); }
        private CheckBox NewCheck(bool val) { return _sheet.NewCheck(val); }
        private ComboBox NewCombo(int w, int selIdx, object[] items) { return _sheet.NewCombo(w, selIdx, items); }
        private RadioButton NewRadio(string text, bool val) { return _sheet.NewRadio(text, val); }
        private RoundButton NewButton(string text, int w, bool primary) { return _sheet.NewButton(text, w, primary); }

        private void AddCalendarFontSlider()
        {
            var group = new Panel { Height = Scale(34), BackColor = P.Back };
            _sheet.AddRowFull("日历字号", group);
            int buttonWidth = Scale(96), labelWidth = Scale(54), gap = Scale(8);
            int sliderWidth = group.Width - buttonWidth - labelWidth - gap;
            _calendarFontSlider = new SettingsSlider(P)
            {
                AccessibleName = "日历字号",
                AccessibleDescription = "从百分之百到百分之二百，每格增加百分之十",
                AutoSize = false,
                TickStyle = TickStyle.None,
                Maximum = Settings.MaxCalendarFontSize,
                LargeChange = 2,
                Value = Settings.CalendarFontSize,
                BackColor = P.Back,
                // 无刻度的原生滑块靠顶部绘制，按滑块自身高度在组内居中。
                Size = new Size(sliderWidth, Scale(22)),
            };
            _calendarFontValue = new Label
            {
                Font = _fCtl,
                ForeColor = P.Text,
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(sliderWidth, 0),
                Size = new Size(labelWidth, group.Height),
            };
            _calendarPreviewButton = NewButton("预览日历", buttonWidth, false);
            _sheet.PlaceIn(group, _calendarFontSlider, 0);
            _sheet.PlaceIn(group, _calendarPreviewButton, group.Width - buttonWidth);
            _calendarPreviewButton.Click += delegate
            {
                _previewDismissed = _calendarPreview != null;
                _manualPreview = !_previewDismissed;
                if (_previewDismissed) CloseCalendarPreview();
                else ShowCalendarPreview();
            };
            group.Controls.AddRange(new Control[] { _calendarFontSlider, _calendarFontValue, _calendarPreviewButton });
            UpdateCalendarFontValue();

            _calendarFontSlider.ValueChanged += delegate
            {
                if (_building) return;
                UpdateCalendarFontValue();
                if (_calendarPreview != null) ShowCalendarPreview();
                _calendarFontCommit.Stop();
                _calendarFontCommit.Start();
            };
        }

        private void UpdateCalendarFontValue()
        {
            _calendarFontValue.Text = CalendarPanel.PreferredFontScale(_calendarFontSlider.Value)
                .ToString("0%", CultureInfo.InvariantCulture);
        }

        private void RestoreCalendarPreview()
        {
            if (_previewReady && !_building && Visible && Enabled && _page == AppearancePage &&
                !_previewDismissed && WindowState != FormWindowState.Minimized) ShowCalendarPreview();
        }

        private void ShowCalendarPreview()
        {
            Rectangle screen = Screen.FromRectangle(Bounds).WorkingArea;
            int gap = Scale(12), step = _calendarFontSlider.Value;
            int left = Left - screen.Left - gap, right = screen.Right - Right - gap;
            bool beside = Math.Max(left, right) >= Scale(478);
            if (!beside && !_manualPreview) { CloseCalendarPreview(); return; }
            Control row = _calendarFontSlider.Parent;
            Rectangle controls = row.RectangleToScreen(row.ClientRectangle);
            // 只有手动预览才允许借用导航栏一侧的空间，避免遮挡滑块和收起按钮。
            int leftSpace = beside ? left : controls.Left - screen.Left - gap;
            int rightSpace = beside ? right : screen.Right - controls.Right - gap;
            // 预览朝左上方展开，不移动设置窗。拖到屏幕左侧后才考虑右侧。
            bool onRight = leftSpace < Scale(478) && rightSpace > leftSpace;
            int width = Math.Max(1, Math.Min(screen.Width, onRight ? rightSpace : leftSpace));
            var area = new Rectangle(screen.Location, new Size(width, screen.Height));
            if (_calendarPreview == null) _calendarPreview = new CalendarPanel(area, step);
            else _calendarPreview.ResizeFontPreview(step, area.Size);

            int panelWidth = _calendarPreview.Width;
            int x = onRight ? Right + gap : Left - gap - panelWidth;
            int y = Bottom - _calendarPreview.Height;
            if (panelWidth > Math.Max(leftSpace, rightSpace))
            {
                int above = controls.Top - screen.Top - gap, below = screen.Bottom - controls.Bottom - gap;
                _calendarPreview.ResizeFontPreview(step, new Size(screen.Width, Math.Max(1, Math.Max(above, below))));
                x = Left;
                y = above >= below ? controls.Top - gap - _calendarPreview.Height : controls.Bottom + gap;
            }
            _calendarPreview.Location = CalendarPanel.ClampPanelPosition(new Point(x, y), _calendarPreview.Size, screen);
            // 跟随设置窗切换前后台，截图或切换焦点时不单独关闭预览。
            if (!_calendarPreview.Visible)
            {
                // 预览禁用交互，WinForms 的 Show(owner) 要求窗体可用。
                _calendarPreview.Owner = this;
                _calendarPreview.Show();
            }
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

        private Panel NewThemeRadios()
        {
            Panel pn = new Panel();
            pn.BackColor = P.Back;
            pn.Size = new Size(Math.Min(Scale(318), _pageWidth - Scale(220)), Scale(32));
            _rbFollow = NewRadio("跟随系统", Settings.ThemeMode == 0);
            _rbLight = NewRadio("浅色", Settings.ThemeMode == 1);
            _rbDark = NewRadio("深色", Settings.ThemeMode == 2);
            var choices = new[] { _rbFollow, _rbLight, _rbDark };
            for (int i = 0; i < choices.Length; i++)
            {
                var radio = choices[i];
                radio.AutoSize = false;
                radio.FlatStyle = FlatStyle.Flat;
                radio.Cursor = Cursors.Hand;
                radio.SetBounds(i * pn.Width / 3, 0, (i + 1) * pn.Width / 3 - i * pn.Width / 3, pn.Height);
                radio.Paint += PaintTheme;
            }
            pn.Controls.AddRange(new Control[] { _rbFollow, _rbLight, _rbDark });
            return pn;
        }

        private void PaintTheme(object sender, PaintEventArgs e)
        {
            var radio = (RadioButton)sender;
            var g = e.Graphics;
            g.Clear(P.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var bounds = Rectangle.Inflate(radio.ClientRectangle, -Scale(2), 0);
            using (var path = UiDraw.RoundedPath(bounds, Scale(7)))
            using (var fill = new SolidBrush(radio.Checked ? P.SelBg : P.BtnBg))
            using (var pen = new Pen(radio.Checked ? P.Link : P.Border))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, radio.Text, _fCtl, bounds, radio.Checked ? P.Link : P.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (radio.Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(bounds, -Scale(4), -Scale(4)), P.Text, P.Back);
        }

        private void PaintSwatch(object sender, PaintEventArgs e)
        {
            var button = (Button)sender;
            var g = e.Graphics;
            g.Clear(P.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var bounds = new Rectangle(0, 0, button.Width - 1, button.Height - 1);
            bool selected = button.Text.Length != 0;
            if (selected || (button.Focused && ShowFocusCues))
                using (var ring = new Pen(selected ? button.BackColor : P.Link, Scale(2)))
                    g.DrawEllipse(ring, Rectangle.Inflate(bounds, -Scale(1), -Scale(1)));
            using (var fill = new SolidBrush(button.BackColor))
                g.FillEllipse(fill, Rectangle.Inflate(bounds, -Scale(4), -Scale(4)));
            if (selected)
            {
                // 用圆头线条绘制选中标记，避免字体回退导致勾号偏细、偏心。
                float unit = bounds.Width / 25f;
                using (var check = new Pen(Color.White, 1.9f * unit))
                {
                    check.StartCap = check.EndCap = LineCap.Round;
                    check.LineJoin = LineJoin.Round;
                    g.DrawLines(check, new[] {
                        new PointF(8.5f * unit, 12.6f * unit),
                        new PointF(11.3f * unit, 15.4f * unit),
                        new PointF(16.6f * unit, 9.6f * unit)
                    });
                }
            }
        }

        private Panel NewSwatches()
        {
            Panel pn = new Panel();
            pn.BackColor = P.Back;
            pn.Size = new Size(Math.Min(Scale(318), _pageWidth - Scale(220)), Scale(30));
            string[] swatches = { Settings.DefaultAccent, "#D97941", "#4472C4", "#C94F4F", "#2E8B57", "#7A5FB5", "#0F8A8A" };
            // 窄屏给自定义按钮预留完整宽度，七个色块均匀收紧间距。
            int step = (pn.Width - Scale(80)) / swatches.Length;
            _swatchHtml = swatches;
            _swatchBtns = new Button[swatches.Length];
            for (int i = 0; i < swatches.Length; i++)
            {
                string c = swatches[i];
                Button b = new Button();
                b.Size = new Size(Scale(26), Scale(26));
                _sheet.PlaceIn(pn, b, i * step);
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderSize = 0;
                b.BackColor = ColorTranslator.FromHtml(c);
                b.AccessibleName = "强调色 " + c;
                b.Font = _fCtl;
                b.Cursor = Cursors.Hand;
                b.Paint += PaintSwatch;
                b.Click += delegate { _accent = c; MarkSwatch(); Apply(); };
                _swatchBtns[i] = b;
                pn.Controls.Add(b);
            }
            MarkSwatch(); // 当前强调色标"✓"
            RoundButton custom = NewButton("自定义", Scale(76), false);
            custom.AccessibleName = "自定义强调色";
            custom.Height = Scale(30);
            _sheet.PlaceIn(pn, custom, pn.Width - custom.Width);
            custom.Click += delegate
            {
                using (ColorDialog cd = new ColorDialog())
                {
                    cd.FullOpen = true;
                    try { cd.Color = ColorTranslator.FromHtml(_accent); } catch { }
                    if (cd.ShowDialog(this) == DialogResult.OK)
                    {
                        _accent = "#" + cd.Color.R.ToString("X2") + cd.Color.G.ToString("X2") + cd.Color.B.ToString("X2");
                        MarkSwatch();
                        Apply();
                    }
                }
            };
            pn.Controls.Add(custom);
            return pn;
        }

        // ---------- 页 0 外观 ----------

        private void BuildAppearance()
        {
            AddPageTitle("外观");
            _sheet.AddRow("主题模式", NewThemeRadios());
            _sheet.AddRow("强调色", NewSwatches());
            AddCalendarFontSlider();
            _cbWeekNum = NewCheck(Settings.ShowWeekNumbers);
            _sheet.AddRow("显示周数列", _cbWeekNum, "在任务栏月历、桌面月视图和节假日配置中显示 ISO 周数。每周从星期一开始。");
            _cboCalendarWheel = NewCombo(Scale(130), Settings.CalendarWheelByMonth ? 0 : 1,
                new[] { "按月翻页", "连续滚动" });
            _sheet.AddRow("日历滚轮", _cboCalendarWheel);
            var toolbar = NewButton("自定义", Scale(96), false);
            _sheet.AddRow("月历工具栏", toolbar);
            toolbar.Click += delegate { using (var dialog = new ToolbarDialog()) dialog.ShowDialog(this); };
        }

        // ---------- 页 1 时钟 ----------

        private void BuildClock()
        {
            AddPageTitle("时钟");
            RoundButton taskbarTime = NewButton("调整", Scale(96), false);
            taskbarTime.AccessibleName = "调整任务栏时间";
            _lblTaskbarTime = _sheet.AddRow("任务栏时间", taskbarTime, status: TaskbarTimeSummary());
            taskbarTime.Click += delegate
            {
                using (TaskbarTimeDialog dialog = new TaskbarTimeDialog(_clock))
                    dialog.ShowDialog(this);
                if (_lblTaskbarTime != null && !_lblTaskbarTime.IsDisposed)
                    _lblTaskbarTime.Text = TaskbarTimeSummary();
            };

            // 主/第二时区使用相同的单下拉交互，避免勾选框、城市和标签多层设置。
            List<object> mainOptions = new List<object>();
            mainOptions.Add("跟随系统");
            mainOptions.AddRange(MainTzOptions);
            int mainIndex = Settings.MainTzFollowSystem ? 0 : IndexOfId(MainTzOptions, Settings.MainTzId) + 1;
            _cboMainTz = NewCombo(Scale(200), mainIndex, mainOptions.ToArray());
            _cboMainTz.AccessibleName = "主时区";
            _sheet.AddRow("主时区", _cboMainTz, "任务栏时钟、日历和日程提醒都使用这个时区。");

            List<object> secondOptions = new List<object>();
            secondOptions.Add("不显示");
            secondOptions.AddRange(TzOptions);
            int secondIndex = Settings.ShowSecondClock ? IndexOfId(TzOptions, Settings.SecondTzId) + 1 : 0;
            _cboTz = NewCombo(Scale(200), secondIndex, secondOptions.ToArray());
            _cboTz.AccessibleName = "第二时区";
            _sheet.AddRow("第二时区", _cboTz);

            // 本机时区由 Windows 决定：显示本地时间的开关和系统时间设置的入口放在同一行。
            _cbLocal = NewCheck(Settings.ShowLocalClock);
            _cbLocal.AccessibleName = "显示本地时间";
            RoundButton systemTime = NewButton("系统时间设置", Scale(112), false);
            systemTime.Click += delegate
            {
                try { Process.Start("ms-settings:dateandtime"); }
                catch { try { Process.Start("control", "timedate.cpl"); } catch { } }
            };
            _sheet.AddRow("显示本地时间", SwitchRow(_cbLocal, systemTime), "仅当 Windows 时区与主时区不同时，才会额外显示本地时间。");

            // 左键、中键两个动作并成一行：都是“点击时钟执行什么”，和时钟页其余行是一类。
            _cboClickL = _sheet.NewCombo(Scale(ComboWidth), ClampAction(Settings.ClickActionLeft, 0), ClickActions, compact: true);
            _cboClickL.AccessibleName = "左键单击时钟";
            _cboClickM = _sheet.NewCombo(Scale(ComboWidth), ClampAction(Settings.ClickActionMiddle, 1), ClickActions, compact: true);
            _cboClickM.AccessibleName = "中键单击时钟";
            Label leftLabel = _sheet.SideLabel("左键"), middleLabel = _sheet.SideLabel("中键");
            var clicks = new Panel { Height = Scale(32), BackColor = P.Back };
            clicks.Controls.AddRange(new Control[] { leftLabel, _cboClickL, middleLabel, _cboClickM });
            int clickX = _sheet.PlaceIn(clicks, leftLabel, 0);
            clickX = _sheet.PlaceIn(clicks, _cboClickL, clickX + Scale(6)) + Scale(12);
            clickX = _sheet.PlaceIn(clicks, middleLabel, clickX);
            clicks.Width = _sheet.PlaceIn(clicks, _cboClickM, clickX + Scale(6));
            _sheet.AddRow("点击时钟", clicks);

            _cboNextAgenda = NewCombo(Scale(160), Settings.NextAgendaTip,
                new[] { "不显示", "仅显示时间", "显示时间和标题" });
            _cboNextAgenda.AccessibleName = "悬停显示下一项日程";
            _sheet.AddRow("下一项日程", _cboNextAgenda, "悬停在时钟上可查看今天下一项日程的时间和倒计时。可选是否显示标题。");

            _cbHotkey = NewCheck(Settings.HotkeyEnabled);
            _cbHotkey.Text = "Ctrl + Alt + C";
            _cbHotkey.CheckAlign = ContentAlignment.MiddleRight;
            _cbHotkey.AccessibleName = "打开月历快捷键 Ctrl+Alt+C";
            _calendarKeyStatus = _sheet.AddRow("打开月历快捷键", _cbHotkey, status: "");
            _calendarKeyStatus.ForeColor = P.Red;
            UpdateCalendarKeyStatus();
        }

        private void UpdateCalendarKeyStatus()
        {
            _calendarKeyStatus.Text = _clock != null && _clock.CalendarHotkeyUnavailable
                ? "快捷键不可用，请检查是否被占用" : "";
        }

        private static string TaskbarTimeSummary()
        {
            string size = Settings.ClockFontSize == 1 ? "大字号" : Settings.ClockFontSize == 2 ? "更大字号" : "自动字号";
            if (Settings.ClockTimePixels > 0 || Settings.ClockDatePixels > 0) size = "自定义字号";
            if (Settings.CompactClock) return size + " · " + ClockTemplate.Presets[ClockTemplate.CurrentIndex].Name;
            if (!string.IsNullOrEmpty(Settings.CustomTimeFormat)) return size + " · 自定义格式";
            List<string> parts = new List<string>();
            if (Settings.ShowSeconds) parts.Add("秒");
            if (Settings.ShowWeekday) parts.Add("星期");
            if (Settings.ShowDateLine) parts.Add("日期行");
            return size + " · " + (parts.Count > 0 ? "显示" + string.Join("、", parts.ToArray()) : "仅显示时间");
        }

        private static int ClampAction(int v, int defIdx)
        {
            return v >= 0 && v < ClickActions.Length ? v : defIdx;
        }

        // H1：提前量只提供常用档位；文件里的列表外值（如 7 分钟）原值保留并追加进选项，
        // 界面如实显示引擎实际使用的提前量，直到用户主动改选（同 QuotaRefreshValues 的做法）。
        private int[] AdvValues()
        {
            List<int> values = new List<int>(_advOptions);
            if (!values.Contains(Settings.RemindAdvanceMinutes)) values.Add(Settings.RemindAdvanceMinutes);
            values.Sort();
            return values.ToArray();
        }

        private string[] AdvLabels()
        {
            string[] a = new string[_advValues.Length];
            for (int i = 0; i < _advValues.Length; i++) a[i] = _advValues[i] == 0 ? "不提前" : _advValues[i] + " 分钟";
            return a;
        }

        private int AdvIndex()
        {
            return Math.Max(0, Array.IndexOf(_advValues, Settings.RemindAdvanceMinutes));
        }

        // ---------- 页 2 日程与提醒 ----------

        private void BuildAgenda()
        {
            AddPageTitle("日程与提醒");
            _advValues = AdvValues();
            _cboAdv = NewCombo(Scale(ComboWidth), AdvIndex(), AdvLabels());
            _sheet.AddRow("提前提醒", _cboAdv, "定时日程默认提前多久提醒。单条日程的设置优先。");

            _cbReminderHistory = NewCheck(Settings.ReminderHistoryEnabled);
            _cbReminderHistory.AccessibleName = "保存提醒历史";
            _sheet.AddRow("保存提醒历史", _cbReminderHistory, status: "本机明文保存，最多 2 份日志");

            RoundButton ag = NewButton("管理", Scale(96), false);
            _sheet.AddRow("本地日程", ag);
            ag.Click += delegate
            {
                try { using (var form = new AgendaManagerForm()) form.ShowDialog(this); }
                catch (Exception ex) { MessageBox.Show("打开日程管理失败：" + ex.Message, Brand.DisplayName); }
            };

            RoundButton hol = NewButton("编辑", Scale(96), false);
            _sheet.AddRow("节假日标记", hol);
            hol.Click += delegate
            {
                try { using (var form = new HolidayOverrideForm()) form.ShowDialog(this); }
                catch (Exception ex) { MessageBox.Show("打开节假日配置失败：" + ex.Message, Brand.DisplayName); }
            };

            // 「自动更新」开关和「立即更新」并成一行，说明区显示上次更新时间（holiday-cn 数据源）。
            _cbAutoFetch = NewCheck(Settings.AutoFetchHolidays);
            _cbAutoFetch.Text = "每日自动更新";
            RoundButton fetch = NewButton("立即更新", Scale(96), false);
            var holiday = new Panel { Height = Scale(32), BackColor = P.Back };
            holiday.Controls.Add(_cbAutoFetch);
            holiday.Controls.Add(fetch);
            holiday.Width = _sheet.PlaceIn(holiday, fetch, _sheet.PlaceIn(holiday, _cbAutoFetch, 0) + Scale(18));
            _lblFetch = _sheet.AddRow("假日数据", holiday, status: FetchStateText(Settings.HolidaysFetchedAt));
            fetch.Click += delegate
            {
                fetch.Enabled = false;
                if (_lblFetch != null && !_lblFetch.IsDisposed)
                {
                    _lblFetch.ForeColor = P.Sub;
                    _lblFetch.Text = "正在更新…";
                }
                HolidayFeed.FetchAsync(delegate(bool fetchOk)
                {
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            fetch.Enabled = true;
                            if (_lblFetch != null && !_lblFetch.IsDisposed)
                            {
                                _lblFetch.ForeColor = fetchOk ? P.Sub : P.Warning;
                                _lblFetch.Text = fetchOk ? FetchStateText(Settings.HolidaysFetchedAt) : "更新失败，仍使用本地数据";
                            }
                        });
                    }
                    catch { }
                });
            };
        }

        // U5：设置页「飞书同步」行的状态摘要（与弹窗头部同一 DeriveState/StatusSummary）
        private string FeishuSyncStatusText()
        {
            if (CalendarSync.WritesPaused && Settings.FeishuCalId.Length > 0)
                return "导入后已暂停同步";
            var state = FeishuSync.DeriveState(Settings.FeishuAppId.Length > 0 && Settings.FeishuSecretEnc.Length > 0,
                Settings.FeishuCalId.Length > 0, Settings.FeishuEnabled, Settings.FeishuLastError);
            if (state == FeishuUiState.Unconfigured) return "未配置";
            return FeishuSync.StatusSummary(state,
                Settings.FeishuLastSync, Settings.FeishuPollMinutes, Settings.FeishuLastError, DateTime.Now);
        }

        // ---------- 页 3 备份与同步 ----------

        // 日程数据的进出都在这一页：订阅与双向同步、配置备份、本地 AI 读写（MCP）。
        // 本页只有打开弹窗和文件对话框的按钮，没有即时保存的项。
        private void BuildSync()
        {
            AddPageTitle("备份与同步");
            _sheet.StatusIndent = Scale(160);
            RoundButton ics = NewButton("管理", Scale(96), false);
            Label icsStatus = _sheet.AddRow("日历订阅（ICS）", ics,
                "通过 ICS 链接订阅外部日历。订阅内容只读，修改请回到来源日历。", IcsSubscriptions.Summary);
            ics.Click += delegate
            {
                using (var form = new IcsForm(_clock)) form.ShowDialog(this);
                if (!icsStatus.IsDisposed) icsStatus.Text = IcsSubscriptions.Summary;
            };

            RoundButton fs = NewButton("设置", Scale(96), false);
            _lblFeishu = _sheet.AddRow("飞书同步", fs, status: FeishuSyncStatusText());
            fs.Click += delegate
            {
                try
                {
                    using (var form = new FeishuSyncForm()) form.ShowDialog(this);
                    // U5：弹窗关闭后刷新本行摘要（设置窗仍存活时）——连接/故障/暂停状态直接可见
                    if (_lblFeishu != null && !_lblFeishu.IsDisposed) _lblFeishu.Text = FeishuSyncStatusText();
                }
                catch (Exception ex) { MessageBox.Show("打开飞书同步失败：" + ex.Message, Brand.DisplayName); }
            };

            RoundButton dav = NewButton("设置", Scale(96), false);
            Label davStatus = _sheet.AddRow("CalDAV · iCloud", dav,
                "可以只读订阅日历，也可以用单独的「刻豆」日历双向同步。", CalDavSync.Status);
            dav.Click += delegate
            {
                using (var form = new CalDavForm()) form.ShowDialog(this);
                if (!davStatus.IsDisposed) davStatus.Text = CalDavSync.Status;
            };

            RoundButton exp = NewButton("导出", Scale(96), false);
            _sheet.AddRow("导出配置", exp, status: "含设置、节假日和本地日程");
            exp.Click += delegate
            {
                try
                {
                    using (var dlg = new SaveFileDialog())
                    {
                        dlg.Filter = "配置备份 (*.txt)|*.txt";
                        dlg.FileName = Brand.DisplayName + "-备份-" + DateTime.Now.ToString("yyyyMMdd") + ".txt";
                        if (dlg.ShowDialog(this) != DialogResult.OK) return;
                        ConfigBundle.Export(dlg.FileName);
                        MessageBox.Show("已导出到：\n" + dlg.FileName, Brand.DisplayName);
                    }
                }
                catch (Exception ex) { MessageBox.Show("导出失败：" + ex.Message, Brand.DisplayName); }
            };

            RoundButton imp = NewButton("导入", Scale(96), false);
            _sheet.AddRow("导入配置", imp, status: "导入后暂停双向同步");
            imp.Click += delegate { Import(); };

            // MCP 接入（本地 AI 读/写日程，面向开发者）：bridge 是独立 stdio 小程序，由 AI 宿主
            // 拉起，直读/原子写 agenda.txt；本程序 15 秒内自动感知外部改动（见 README「MCP 接入」）。
            // 用户不必手改 JSON：复制一段提示词，交给 AI 客户端自己写入 MCP 配置。
            RoundButton mcp = NewButton("预览提示词", Scale(96), false);
            _sheet.AddRow("MCP 接入（本地 AI）", mcp, "将提示词发给可信的 AI 客户端，配置完成后它就能查询和编辑本机日程。");
            mcp.Click += delegate
            {
                try
                {
                    string bridge = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ChinaClockMcpBridge.exe");
                    // 便携数据目录（审查 R08）：GUI 经 CHINA_CLOCK_DATA_DIR 运行时，接入配置
                    // 必须把同一目录传给 bridge——宿主不继承 GUI 的环境变量，缺了会各自
                    // 回落 %APPDATA% 各读一套日程
                    string defaultDir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChinaClock");
                    bool portable = !string.Equals(AgendaStore.DataDir, defaultDir, StringComparison.OrdinalIgnoreCase);
                    using (var dialog = new McpPromptDialog(bridge, portable ? AgendaStore.DataDir : null))
                        dialog.ShowDialog(this);
                }
                catch (Exception ex) { MessageBox.Show(this, "无法预览提示词。" + ex.Message, Brand.DisplayName); }
            };
        }

        // 给 AI 客户端的接入提示词：只交代服务名、可执行文件和可选的数据目录，配置文件由客户端自己找。
        internal static string McpSetupPrompt(string bridge, string dataDir)
        {
            string prompt = "请把「刻豆」的本地日程接入为 MCP 服务。\r\n\r\n"
                + "在 mcpServers 中新增名为 china-clock 的 stdio 服务，args 留空，command 使用以下程序路径。\r\n"
                + bridge + "\r\n\r\n";
            if (!string.IsNullOrEmpty(dataDir))
                prompt += "将这个服务的环境变量 CHINA_CLOCK_DATA_DIR 设为以下目录。\r\n" + dataDir + "\r\n\r\n";
            return prompt + "该服务可以查询、新增、修改和删除本机日程。配置完成后，请提醒我重启客户端，再试着问「这周有哪些日程？」。";
        }

        // 预览 → 确认 → 后台还原 → 回到界面线程报告结果。还原期间设置窗不可操作。
        private void Import()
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
            catch (Exception ex) { MessageBox.Show(this, "无法读取备份或当前数据文件。\n" + ex.Message, Brand.DisplayName); return; }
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
                        string message = "本地备份已还原。日历双向同步已暂停，可在本页的同步设置中恢复。";
                        if (recovery != null) message += "\n\n导入前的日程副本\n" + recovery;
                        MessageBox.Show(this, message, Brand.DisplayName);
                        // 导入可能换了主题或强调色：重载配色并重建当前页
                        Retheme();
                    });
                }
                catch (InvalidOperationException) { }
            });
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
                case AppearancePage:
                    bool oldWeekNumbers = Settings.ShowWeekNumbers, oldPaging = Settings.CalendarWheelByMonth;
                    Settings.ShowWeekNumbers = _cbWeekNum.Checked;
                    if (_cboCalendarWheel.SelectedIndex >= 0) Settings.CalendarWheelByMonth = _cboCalendarWheel.SelectedIndex == 0;
                    calendarLayoutChanged = Settings.ShowWeekNumbers != oldWeekNumbers || Settings.CalendarWheelByMonth != oldPaging;
                    _calendarFontCommit.Stop();
                    Settings.CalendarFontSize = _calendarFontSlider.Value;
                    Settings.ThemeMode = _rbDark.Checked ? 2 : (_rbLight.Checked ? 1 : 0);
                    Settings.Accent = _accent;
                    break;
                case ClockPage:
                    Settings.ShowLocalClock = _cbLocal.Checked;
                    SettingsForm.TzItem mainTz = _cboMainTz.SelectedItem as SettingsForm.TzItem;
                    if (mainTz != null) Settings.MainTzId = mainTz.Id;
                    Settings.MainTzFollowSystem = _cboMainTz.SelectedIndex == 0;
                    Settings.ShowSecondClock = _cboTz.SelectedIndex > 0;
                    SettingsForm.TzItem tz = _cboTz.SelectedItem as SettingsForm.TzItem;
                    if (tz != null)
                    {
                        bool changed = !string.Equals(Settings.SecondTzId, tz.Id, StringComparison.Ordinal);
                        Settings.SecondTzId = tz.Id;
                        // 标签不再单独占一行；切城市时自动用城市名，已有自定义配置在不变城市时保留。
                        if (changed || string.IsNullOrEmpty(Settings.SecondTzLabel)) Settings.SecondTzLabel = tz.Label;
                    }
                    if (_cboClickL.SelectedIndex >= 0) Settings.ClickActionLeft = _cboClickL.SelectedIndex;
                    if (_cboClickM.SelectedIndex >= 0) Settings.ClickActionMiddle = _cboClickM.SelectedIndex;
                    if (_cboNextAgenda.SelectedIndex >= 0) Settings.NextAgendaTip = _cboNextAgenda.SelectedIndex;
                    Settings.HotkeyEnabled = _cbHotkey.Checked;
                    break;
                case AgendaPage:
                    if (_cboAdv.SelectedIndex >= 0 && _cboAdv.SelectedIndex < _advValues.Length)
                        Settings.RemindAdvanceMinutes = _advValues[_cboAdv.SelectedIndex];
                    Settings.AutoFetchHolidays = _cbAutoFetch.Checked;
                    Settings.ReminderHistoryEnabled = _cbReminderHistory.Checked;
                    break;
                case DesktopPage:
                    Settings.CompanionEnabled = _cbCompanion.Checked;
                    Settings.QuotaEnabled = _cbQuota.Checked;
                    ApplyDesktop();
                    return;
                case SyncPage:
                case AboutPage:
                    return; // 这两页没有即时保存的项；自动检查更新写的是 updates.json，见 SetAutoUpdate
            }
            Settings.Save();
            if (_clock != null && !_clock.IsDisposed) _clock.RefreshSettings();
            if (_page == ClockPage) UpdateCalendarKeyStatus();
            if (_page == AppearancePage && (Settings.ThemeMode != oldTheme ||
                !string.Equals(Settings.Accent, oldAccent, StringComparison.OrdinalIgnoreCase)))
                Retheme();
            else if (calendarLayoutChanged && _calendarPreview != null) ShowCalendarPreview();
        }

        private void CommitCalendarFont()
        {
            _calendarFontCommit.Stop();
            if (_page == AppearancePage && _calendarFontSlider != null && _calendarFontSlider.Value != Settings.CalendarFontSize)
                Apply();
        }


        // 主题/强调色变更（或设置弹窗里的导入、恢复默认）后：重载配色并重建当前页
        internal void Retheme()
        {
            bool showCalendarPreview = _calendarPreview != null;
            P = PanelPalette.ForSettings();
            _accent = Settings.Accent; // 色板的选中态跟着当前设置，否则下次保存会把旧强调色写回去
            BackColor = P.Back;
            _nav.BackColor = P.Back;
            AddNavFooter();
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

        internal static string FetchStateText(string stamp)
        {
            // 保留缓存记录里的更新年份，设置页只展示时间。
            int detail = stamp.IndexOf('（');
            if (detail >= 0) stamp = stamp.Substring(0, detail).TrimEnd();
            return stamp.Length == 0 ? "尚未更新" : "上次更新 " + stamp;
        }

        // ---------- 无边框窗：头部绘制 / 拖动 / 关闭 ----------

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            using (SolidBrush border = new SolidBrush(P.Border))
            {
                g.FillRectangle(border, _navW - 1, _headH, 1, ClientSize.Height - _headH - 1);
                g.FillRectangle(border, _navW, _headH, ClientSize.Width - _navW - 1, 1);
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Region != null) UiDraw.DrawWindowBorder(g, ClientRectangle, Scale(10), P);
            TextRenderer.DrawText(g, Brand.DisplayName + " · 设置", _fHeader,
                new Rectangle(Scale(20), 0, _navW - Scale(24), _headH), P.Text,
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
            if (keyData == (Keys.Control | Keys.Tab) || keyData == (Keys.Control | Keys.Shift | Keys.Tab))
            {
                int direction = (keyData & Keys.Shift) == 0 ? 1 : -1;
                int row = Array.IndexOf(NavOrder, _page);
                OpenSettingsPage(NavOrder[(row + direction + NavOrder.Length) % NavOrder.Length]);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
