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
    internal sealed partial class SettingsForm : Form
    {
        private readonly ClockForm _clock;
        private PanelPalette P;
        private float _s;
        private int _navW, _headH;

        private Font _fHeader, _fNav, _fPage, _fTitle, _fDesc, _fCtl, _fClose;
        private readonly List<Font> _fonts = new List<Font>(); // 统一在窗体关闭时释放

        private Panel _nav, _content;
        private int _page;                 // 0 外观 1 时钟 2 提醒与交互 3 假日与日程 4 桌面伙伴 5 订阅额度 6 数据与备份 7 桌面组件 8 关于与更新
        private int _navHot = -1;
        private bool _closeHot;
        private Rectangle _closeRect;

        private bool _building;            // 构建页面期间抑制即时保存事件
        private int _rowY;                 // 构建当前页时的行游标
        private int _rowIndent;            // 当前行的左缩进（隶属于上一行的子设置）

        // 当前页控件引用（切页重建；即时保存模式下无跨页脏状态）
        private CheckBox _cbLocal, _cbWeekNum, _cbAutoFetch, _cbAutoStart, _cbHotkey, _cbReminderHistory;
        private CheckBox _cbCompanion, _cbQuota;
        private ComboBox _cboCompanionActivity, _cboQuotaRefresh;
        private int[] _quotaRefreshValues = new int[0];
        private int[] _advValues = _advOptions; // H1：提前量下拉的值（含列表外的当前值），下标与 _cboAdv 对应
        private NumericUpDown _numQuotaWarning;
        private RoundButton[] _quotaColorButtons;
        private readonly List<CheckBox> _quotaProviderChecks = new List<CheckBox>();
        private readonly List<string> _quotaSelectionOrder = new List<string>();
        private QuotaSourceInfo[] _quotaSources = new QuotaSourceInfo[0];
        private Label _quotaSelectionHint;
        private bool _quotaSelectionChanging;
        private Timer _quotaStatusTimer;
        private Label _quotaStatusLabel;
        private RoundButton _quotaRefreshButton;
        private ComboBox _cboTz, _cboMainTz, _cboClickL, _cboClickM, _cboAdv, _cboNextAgenda;
        private ComboBox _cboCalendarWheel;
        private TrackBar _calendarFontSlider;
        private Label _calendarFontValue;
        private Button _calendarPreviewButton;
        private CalendarPanel _calendarPreview;
        private readonly Timer _calendarFontCommit = new Timer { Interval = 180 };
        private RadioButton _rbFollow, _rbLight, _rbDark;
        private Label _lblFetch;
        private Label _lblTaskbarTime;
        private Label _lblFeishu; // U5：「飞书同步」行摘要（弹窗关闭后刷新）
        private string _accent;
        private Button[] _swatchBtns;   // 强调色色板（选中态标 ✓）
        private string[] _swatchHtml;

        private static readonly string[] NavItems = { "外观", "时钟", "提醒与交互", "假日与日程", "桌面伙伴", "订阅额度", "数据与备份", "桌面组件", "关于与更新" };

        // 时钟点击动作文案（下标即动作枚举：0=面板 1=设置 2=新建日程 3=无 4=通知中心）
        private static readonly string[] ClickActions = { "打开日历面板", "打开设置", "新建日程", "无操作", "Windows 通知中心" };
        private static readonly int[] _advOptions = { 0, 1, 3, 5, 10, 15, 30 };
        private static readonly int[] _quotaRefreshOptions = { 1, 5, 10, 30, 60 };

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
            int w = Scale(720), h = Scale(520);
            _navW = Scale(168); _headH = Scale(48);
            ClientSize = new Size(w, h);
            P = PanelPalette.Load();
            BackColor = P.Back;
            MakeFonts();
            UiDraw.EnableCorners(this, () => Scale(10), () => P);

            // 设置窗弹出在时钟所在的屏幕（副屏任务栏 → 副屏设置窗）
            Screen scr = _clock != null && !_clock.IsDisposed && !_clock.Bounds.IsEmpty
                ? Screen.FromRectangle(_clock.Bounds)
                : Screen.PrimaryScreen;
            var wa = scr.WorkingArea;
            Location = new Point(wa.Right - Width - Scale(24), wa.Bottom - Height - Scale(48));

            _closeRect = new Rectangle(w - Scale(16) - Scale(32), Scale(8), Scale(32), Scale(32));

            // 左侧分类导航（自绘：选中 SelBg+强调色，悬停 Hover；双缓冲防悬停闪烁）
            _nav = new DbPanel();
            // 外框和分隔线由窗体绘制，子控件避开两侧的 1 像素描边及底部圆角。
            _nav.Bounds = Rectangle.FromLTRB(1, _headH, _navW - 1, h - Scale(10));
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
                CommitCalendarFont();
                _page = i;
                BuildPage();
                _nav.Invalidate();
            };
            Controls.Add(_nav);

            // 右侧内容区由 BuildPage() 按当前页整块创建（每次切页重建，无滚动残留）

            AddVersionLabel();
            _calendarFontCommit.Tick += delegate { CommitCalendarFont(); };
            Deactivate += delegate { CloseCalendarPreview(); };
            ResizeEnd += delegate { if (_calendarPreview != null) ShowCalendarPreview(); };
            Disposed += delegate
            {
                CloseCalendarPreview();
                _updates.Changed -= UpdatesChanged;
                _calendarFontCommit.Dispose();
                if (_quotaStatusTimer != null) { _quotaStatusTimer.Stop(); _quotaStatusTimer.Dispose(); }
            };
            FormClosing += delegate { CommitCalendarFont(); CloseCalendarPreview(); };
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
            int top = Scale(12) + i * Scale(44);
            return new Rectangle(Scale(12), top, _nav.Width - Scale(24), Scale(36));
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
                // 有尚未处理的新版本时，在「关于与更新」右侧点一个强调色圆点。
                if (i == AboutPage && _updates != null && _updates.State.Notify(DateTime.UtcNow.Ticks))
                {
                    int size = Scale(6);
                    using (SolidBrush dot = new SolidBrush(P.Accent))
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
            _quotaProviderChecks.Clear();
            _quotaSelectionOrder.Clear();
            _quotaSelectionHint = null;
            if (_quotaStatusTimer != null) { _quotaStatusTimer.Stop(); _quotaStatusTimer.Dispose(); _quotaStatusTimer = null; }
            _quotaStatusLabel = null;
            _quotaRefreshButton = null;
            _content = new DbPanel();
            // 让原生滚动条也保持在外框内，滚动或切页时不擦除边线。
            _content.Bounds = Rectangle.FromLTRB(_navW + 1, _headH + 1, ClientSize.Width - 1, _nav.Bottom);
            _content.AutoScroll = true;
            _content.BackColor = P.Back;
            Controls.Add(_content);
            _content.BringToFront();
            _rowY = 0;
            _rowIndent = 0;
            switch (_page)
            {
                case 0: BuildAppearance(); break;
                case 1: BuildClock(); break;
                case 2: BuildInteract(); break;
                case 3: BuildHoliday(); break;
                case 4: BuildCompanion(); break;
                case 5: BuildQuota(); break;
                case 6: BuildData(); break;
                case 7: BuildWidgets(); break;
                case AboutPage: BuildAbout(); break;
            }
            // 尾部 8px 留白加窗体底部的 10px 圆角，保持原有的滚动余量。
            Label tail = new Label();
            tail.Size = new Size(1, Scale(8));
            tail.Location = new Point(0, _rowY);
            tail.BackColor = P.Back;
            _content.Controls.Add(tail);
            // 「关于与更新」的结果区、「桌面组件」里各组设置行展开或收起时，要连同尾部留白一起移动下方的行。
            if (_page == AboutPage) FinishAboutLayout();
            if (_page == 7) FinishWidgetLayout();
            _content.Select(); // 滚轮消息发给焦点控件：把焦点交给内容面板，切页后滚轮即可直接滚动
            }
            finally { _building = false; }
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

        // 分组小标题：加粗一行，上面不加分隔线，后面照常接行。
        private void AddSectionTitle(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = AddFont(new Font(_fTitle, FontStyle.Bold));
            l.ForeColor = P.Text;
            l.BackColor = P.Back;
            l.AutoSize = true;
            l.UseMnemonic = false;
            l.Location = new Point(Scale(28) + _rowIndent, _rowY + Scale(8));
            _content.Controls.Add(l);
            _rowY += Scale(32);
        }

        // 一行：左侧标题(+灰色说明)，右侧控件，底部 1px 分隔线。
        // 返回说明 Label（无说明时返回 null）——「立即更新」行的动态状态文本用。
        private Label AddRow(string title, string desc, Control right, bool danger)
        {
            int padL = Scale(28) + _rowIndent, padR = Scale(24);
            int rowH = desc != null ? Scale(58) : Scale(44);
            int rightWidth = right == null ? 0 : right is CheckBox ? right.GetPreferredSize(Size.Empty).Width : right.Width;
            int textWidth = Math.Max(Scale(60), _content.Width - padL - padR - rightWidth - (right == null ? 0 : Scale(16)));

            Label t = new Label();
            t.Text = title;
            t.Font = _fTitle;
            t.ForeColor = danger ? P.Red : P.Text;
            t.BackColor = P.Back;
            t.AutoSize = false;
            t.AutoEllipsis = true;
            t.Size = new Size(textWidth, Scale(20));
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
                descLabel.AutoSize = false;
                descLabel.AutoEllipsis = true;
                descLabel.Size = new Size(textWidth, Scale(18));
                descLabel.Location = new Point(padL, _rowY + Scale(31));
                _content.Controls.Add(descLabel);
            }

            if (right != null)
            {
                right.Font = _fCtl;
                right.BackColor = P.Back;
                right.ForeColor = P.Text;
                right.Location = new Point(_content.Width - padR - rightWidth, _rowY + (rowH - right.Height) / 2);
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
            ComboBox c = new RoundComboBox
            {
                FillColor = P.BtnBg,
                BorderColor = P.Border,
                TextColor = P.Text,
                Accent = P.Accent
            };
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
            string[] swatches = { Settings.DefaultAccent, "#D97941", "#4472C4", "#C94F4F", "#2E8B57", "#7A5FB5", "#0F8A8A" };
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
            custom.Location = new Point(swatches.Length * Scale(34) + Scale(2), Scale(1));
            custom.Primary = false;
            custom.Accent = P.Accent;
            custom.TextC = P.Sub;
            custom.NeutralBg = P.BtnBg;
            custom.NeutralBorder = P.Border;
            custom.Font = _fCtl;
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
            AddRow("主题模式", "日历面板与设置窗的深浅配色", NewThemeRadios(), false);
            AddRow("强调色", "选中态、按钮与强调元素的颜色", NewSwatches(), false);
            AddCalendarFontSlider();
            _cbWeekNum = NewCheck(Settings.ShowWeekNumbers);
            AddRow("显示周数列", "月历左侧显示 ISO 周数", _cbWeekNum, false);
            _cboCalendarWheel = NewCombo(Scale(130), Settings.CalendarWheelByMonth ? 0 : 1,
                new[] { "按月翻页", "连续滚动" });
            AddRow("日历滚轮", "选择每格翻一月或连续浏览相邻月份", _cboCalendarWheel, false);
            var toolbar = NewButton("自定义…", Scale(96), false);
            AddRow("月历工具栏", "选择底部入口并调整顺序", toolbar, false);
            toolbar.Click += delegate { using (var dialog = new ToolbarDialog()) dialog.ShowDialog(this); };
        }

        // ---------- 页 1 时钟 ----------

        private void BuildClock()
        {
            AddPageTitle("时钟");
            RoundButton taskbarTime = NewButton("调整…", Scale(96), false);
            taskbarTime.AccessibleName = "调整任务栏时间";
            _lblTaskbarTime = AddRow("任务栏时间", TaskbarTimeSummary(), taskbarTime, false);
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
            AddRow("主时区", "时钟、日历与提醒使用的时区", _cboMainTz, false);

            List<object> secondOptions = new List<object>();
            secondOptions.Add("不显示");
            secondOptions.AddRange(TzOptions);
            int secondIndex = Settings.ShowSecondClock ? IndexOfId(TzOptions, Settings.SecondTzId) + 1 : 0;
            _cboTz = NewCombo(Scale(200), secondIndex, secondOptions.ToArray());
            _cboTz.AccessibleName = "第二时区";
            AddRow("第二时区", "在时钟下方追加另一时区；不需要时选择不显示", _cboTz, false);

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

        }

        private static string TaskbarTimeSummary()
        {
            string size = Settings.ClockFontSize == 1 ? "大字号" : Settings.ClockFontSize == 2 ? "更大字号" : "自动字号";
            if (Settings.CompactClock) return size + " · 紧凑双行";
            if (!string.IsNullOrEmpty(Settings.CustomTimeFormat)) return size + " · 自定义格式";
            List<string> parts = new List<string>();
            if (Settings.ShowSeconds) parts.Add("秒");
            if (Settings.ShowWeekday) parts.Add("星期");
            if (Settings.ShowDateLine) parts.Add("日期行");
            return size + " · " + (parts.Count > 0 ? "显示" + string.Join("、", parts.ToArray()) : "仅显示时间");
        }

        // ---------- 页 2 提醒与交互 ----------

        private void BuildInteract()
        {
            AddPageTitle("提醒与交互");
            _cboClickL = NewCombo(Scale(160), ClampAction(Settings.ClickActionLeft, 0), ClickActions);
            AddRow("左键单击时钟", "点击任务栏时钟执行的动作", _cboClickL, false);
            _cboClickM = NewCombo(Scale(160), ClampAction(Settings.ClickActionMiddle, 1), ClickActions);
            AddRow("中键单击时钟", "中键点击任务栏时钟执行的动作", _cboClickM, false);
            _cboNextAgenda = NewCombo(Scale(160), Settings.NextAgendaTip,
                new[] { "不显示", "仅显示时间", "显示时间和标题" });
            _cboNextAgenda.AccessibleName = "悬停显示下一项日程";
            AddRow("下一项日程", "悬停任务栏时钟时显示今天的下一项安排和倒计时", _cboNextAgenda, false);
            _advValues = AdvValues();
            _cboAdv = NewCombo(Scale(160), AdvIndex(), AdvLabels());
            AddRow("日程提醒提前", "日程开始前弹出气泡提醒的提前量", _cboAdv, false);
            _cbHotkey = NewCheck(Settings.HotkeyEnabled);
            AddRow("全局热键 Ctrl+Alt+C", "打开/关闭日历面板（与其他程序热键冲突时静默放弃）", _cbHotkey, false);
            _cbReminderHistory = NewCheck(Settings.ReminderHistoryEnabled);
            _cbReminderHistory.AccessibleName = "保存提醒历史";
            AddRow("保存提醒历史", "将日程提醒内容以明文保存在本机，最多保留两份日志", _cbReminderHistory, false);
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
                try { using (var form = new HolidayOverrideForm()) form.ShowDialog(this); }
                catch (Exception ex) { MessageBox.Show("打开节假日配置失败：" + ex.Message, Brand.DisplayName); }
            };

            RoundButton ag = NewButton("管理…", Scale(96), false);
            AddRow("日程管理", "结构化管理日程与倒数日；纯文本编辑为弹窗内可选入口", ag, false);
            ag.Click += delegate
            {
                try { using (var form = new AgendaManagerForm()) form.ShowDialog(this); }
                catch (Exception ex) { MessageBox.Show("打开日程管理失败：" + ex.Message, Brand.DisplayName); }
            };

            RoundButton ics = NewButton("管理…", Scale(96), false);
            Label icsStatus = AddRow("日历订阅（ICS）", IcsSubscriptions.Summary, ics, false);
            ics.Click += delegate
            {
                using (var form = new IcsForm(_clock)) form.ShowDialog(this);
                if (!icsStatus.IsDisposed) icsStatus.Text = IcsSubscriptions.Summary;
            };

            RoundButton fs = NewButton("设置…", Scale(96), false);
            _lblFeishu = AddRow("飞书同步", FeishuSyncStatusText(), fs, false); // U5：行摘要与弹窗同一状态来源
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

            RoundButton dav = NewButton("设置…", Scale(96), false);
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

        // ---------- 页 4 桌面伙伴 ----------

        private void BuildCompanion()
        {
            AddPageTitle("桌面伙伴");
            _cbCompanion = NewCheck(Settings.CompanionEnabled);
            _cbCompanion.AccessibleName = "显示桌面伙伴";
            AddRow("显示桌面伙伴", "独立显示二次元形象、互动动作与深夜关怀；不需要启用订阅额度", _cbCompanion, false);

            _cboCompanionActivity = NewCombo(Scale(160), Settings.CompanionActivity,
                new[] { "安静 · 2 分钟", "标准 · 45 秒", "活泼 · 30 秒" });
            _cboCompanionActivity.AccessibleName = "伙伴活跃度";
            AddRow("活跃度", "控制待机时自动做小动作的间隔", _cboCompanionActivity, false);

            Panel companionButtons = new Panel { Size = new Size(Scale(218), Scale(36)), BackColor = P.Back };
            RoundButton openCompanion = NewButton("打开目录", Scale(104), false);
            RoundButton reloadCompanion = NewButton("重新加载", Scale(104), false);
            reloadCompanion.Location = new Point(openCompanion.Width + Scale(10), 0);
            companionButtons.Controls.Add(openCompanion);
            companionButtons.Controls.Add(reloadCompanion);
            AddRow("自定义形象", "替换人物图片与动作", companionButtons, false);
            openCompanion.Click += delegate
            {
                try { Process.Start("explorer.exe", "\"" + CompanionArt.EnsureExternalDirectory() + "\""); }
                catch { MessageBox.Show(this, "无法打开资源目录，请检查系统文件管理器。", Brand.DisplayName); }
            };
            reloadCompanion.Click += delegate
            {
                try
                {
                    CompanionArt.EnsureExternalDirectory();
                    string result = _clock != null && !_clock.IsDisposed
                        ? _clock.ReloadCompanionArt() : "目录已就绪；开启桌面伙伴后会自动加载";
                    MessageBox.Show(this, result, Brand.DisplayName);
                }
                catch { MessageBox.Show(this, "资源加载失败，已保留当前形象。请按 README.txt 检查文件格式。", Brand.DisplayName); }
            };

            RoundButton reset = NewButton("重置位置", Scale(96), false);
            AddRow("悬浮窗位置", "伙伴与额度共用位置；切换布局后会自动钳回当前屏幕工作区", reset, false);
            reset.Click += delegate
            {
                Settings.OverlayX = Settings.OverlayY = -1;
                Settings.OverlayPositionSaved = false;
                Settings.Save();
                if (_clock != null && !_clock.IsDisposed) _clock.RefreshSettings();
                MessageBox.Show(this, "位置已重置，悬浮窗已回到屏幕右下角。", Brand.DisplayName);
            };
        }

        // ---------- 页 5 订阅额度 ----------

        private void BuildQuota()
        {
            AddPageTitle("订阅额度");
            _cbQuota = NewCheck(Settings.QuotaEnabled);
            _cbQuota.AccessibleName = "显示订阅额度";
            AddRow("显示订阅额度", "独立显示紧凑能量条与详情；最多同时展示三个订阅", _cbQuota, false);

            _numQuotaWarning = new RoundNumericUpDown
            {
                Minimum = 0,
                Maximum = 99,
                Value = Settings.QuotaWarningPercent,
                Size = new Size(Scale(90), Scale(28)),
                AccessibleName = "低额提醒阈值",
                BorderColor = P.Border,
                Accent = P.Accent,
                BackColor = P.BtnBg
            };
            _numQuotaWarning.ValueChanged += delegate { Apply(); };
            AddRow("低额提醒", "低于该百分比时提醒；0 表示仅在耗尽时提醒", _numQuotaWarning, false);

            Panel colors = new Panel { Size = new Size(Scale(320), Scale(30)), BackColor = P.Back };
            _quotaColorButtons = new RoundButton[3];
            string[] labels = { "正常", "偏低", "耗尽" };
            string[] accessibleNames = { "血条正常颜色", "血条偏低颜色", "血条耗尽颜色" };
            for (int i = 0; i < _quotaColorButtons.Length; i++)
            {
                int index = i;
                RoundButton swatch = new RoundButton
                {
                    Text = labels[i],
                    AccessibleName = accessibleNames[i],
                    Size = new Size(Scale(66), Scale(28)),
                    Location = new Point(i * Scale(74), 0),
                    Font = _fCtl,
                    Primary = true,
                    Accent = P.Accent
                };
                swatch.Click += delegate { ChooseQuotaColor(index); };
                _quotaColorButtons[i] = swatch;
                colors.Controls.Add(swatch);
            }
            RoundButton resetColors = NewButton("恢复主题色", Scale(92), false);
            resetColors.Location = new Point(Scale(228), 0);
            resetColors.Click += delegate
            {
                Settings.QuotaNormalColor = Settings.QuotaWarningColor = Settings.QuotaDepletedColor = "";
                UpdateQuotaColorButtons();
                Apply();
            };
            colors.Controls.Add(resetColors);
            UpdateQuotaColorButtons();
            AddRow("能量条配色", "三种状态可分别配色", colors, false);

            _quotaRefreshValues = QuotaRefreshValues(Settings.QuotaRefreshMinutes);
            string[] intervals = new string[_quotaRefreshValues.Length];
            for (int i = 0; i < intervals.Length; i++) intervals[i] = _quotaRefreshValues[i] + " 分钟";
            int selected = Array.IndexOf(_quotaRefreshValues, Settings.QuotaRefreshMinutes);
            _cboQuotaRefresh = NewCombo(Scale(130), selected, intervals);
            AddRow("自动刷新间隔", "只读查询已选订阅；单个来源失败不会影响其他来源", _cboQuotaRefresh, false);

            string discoveryError = "";
            _quotaSources = new QuotaSourceInfo[0];
            try
            {
                if (_clock != null && !_clock.IsDisposed) _quotaSources = _clock.GetQuotaSources(out discoveryError);
                else
                {
                    using (QuotaService discovery = new QuotaService(false))
                        _quotaSources = discovery.GetAvailableSources(out discoveryError);
                }
            }
            catch (Exception ex)
            {
                discoveryError = QuotaService.SafeError(ex);
                _quotaSources = new QuotaSourceInfo[0];
            }
            string[] selectedIds = QuotaSourceSelection.SelectedIds(_quotaSources);
            _quotaSelectionOrder.AddRange(selectedIds);

            Panel group = new Panel { Size = new Size(Scale(440), Scale(162)), BackColor = P.Back };
            Panel list = new Panel
            {
                Size = new Size(group.Width, Scale(128)),
                BackColor = P.Back,
                AutoScroll = true,
                AccessibleName = "选择要展示的订阅，最多三个"
            };
            for (int i = 0; i < _quotaSources.Length; i++)
            {
                QuotaSourceInfo source = _quotaSources[i];
                CheckBox cb = new CheckBox
                {
                    Text = source.Name + (source.IsCurrent ? "（当前使用）" : "")
                        + (source.IsSupported ? "" : " · " + source.UnsupportedReason),
                    Tag = source.Id,
                    Checked = Array.IndexOf(selectedIds, source.Id) >= 0,
                    Enabled = source.IsSupported,
                    AutoSize = false,
                    Size = new Size(group.Width - Scale(24), Scale(28)),
                    Location = new Point(0, i * Scale(30)),
                    Font = _fCtl,
                    ForeColor = source.IsSupported ? P.Text : P.Sub,
                    BackColor = P.Back,
                    AccessibleName = "展示订阅 " + source.Name
                };
                cb.CheckedChanged += QuotaSourceCheckedChanged;
                _quotaProviderChecks.Add(cb);
                list.Controls.Add(cb);
            }
            if (_quotaSources.Length == 0)
            {
                Label empty = new Label
                {
                    Text = discoveryError.Length > 0 ? discoveryError : "未发现可自动配置的额度来源；请确认 CC Switch 中已启用额度查询",
                    AutoSize = false,
                    Size = new Size(group.Width - Scale(16), Scale(70)),
                    Location = new Point(0, Scale(12)),
                    Font = _fCtl,
                    ForeColor = P.Sub,
                    BackColor = P.Back
                };
                list.Controls.Add(empty);
            }
            _quotaSelectionHint = new Label
            {
                Location = new Point(0, Scale(134)),
                Size = new Size(group.Width, Scale(24)),
                Font = _fDesc,
                ForeColor = P.Sub,
                BackColor = P.Back
            };
            group.Controls.Add(list);
            group.Controls.Add(_quotaSelectionHint);
            AddRowFull("展示订阅", "自动发现已启用额度查询的来源；当前使用优先，最多三个，勾选后自动保存", group);
            UpdateQuotaSelectionState();

            Panel discoveryButtons = new Panel { Size = new Size(Scale(206), Scale(32)), BackColor = P.Back };
            RoundButton scan = NewButton("重新扫描", Scale(96), false);
            scan.AccessibleName = "重新扫描额度来源";
            RoundButton pluginInfo = NewButton("插件信息", Scale(96), false);
            pluginInfo.AccessibleName = "额度插件信息";
            pluginInfo.Location = new Point(scan.Width + Scale(14), 0);
            discoveryButtons.Controls.Add(scan);
            discoveryButtons.Controls.Add(pluginInfo);
            AddRow("自动发现", "检测到 CC Switch 后开启即用；无需填写 Token 或接口地址", discoveryButtons, false);
            scan.Click += delegate { BuildPage(); };
            pluginInfo.Click += delegate
            {
                try { MessageBox.Show(this, QuotaPluginCatalog.UserSummary(), Brand.DisplayName + " · 来源插件"); }
                catch (Exception ex) { MessageBox.Show(this, QuotaService.SafeError(ex), Brand.DisplayName); }
            };

            RoundButton refresh = NewButton("立即刷新", Scale(96), false);
            _quotaRefreshButton = refresh;
            _quotaStatusLabel = AddRow("额度数据", _clock != null ? _clock.QuotaStatusText() : "CC Switch 数据源已就绪", refresh, false);
            refresh.Click += delegate
            {
                if (_clock != null && !_clock.IsDisposed) _clock.RefreshQuota();
                UpdateQuotaStatus();
            };
            _quotaStatusTimer = new Timer { Interval = 500 };
            _quotaStatusTimer.Tick += delegate { UpdateQuotaStatus(); };
            _quotaStatusTimer.Start();
            UpdateQuotaStatus();
        }

        internal static int[] QuotaRefreshValues(int current)
        {
            List<int> values = new List<int>(_quotaRefreshOptions);
            if (!values.Contains(current)) values.Add(current);
            values.Sort();
            return values.ToArray();
        }

        private void UpdateQuotaColorButtons()
        {
            if (_quotaColorButtons == null) return;
            for (int i = 0; i < _quotaColorButtons.Length; i++)
            {
                Color color = QuotaAppearance.ForHealth((QuotaHealth)i, P);
                RoundButton button = _quotaColorButtons[i];
                button.Primary = true;
                button.Accent = color;
                int brightness = (color.R * 299 + color.G * 587 + color.B * 114) / 1000;
                button.TextC = brightness >= 140 ? Color.FromArgb(32, 32, 32) : Color.White;
                button.Invalidate();
            }
        }

        private void ChooseQuotaColor(int index)
        {
            using (ColorDialog dialog = new ColorDialog())
            {
                dialog.FullOpen = true;
                dialog.Color = QuotaAppearance.ForHealth((QuotaHealth)index, P);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string value = QuotaAppearance.Html(dialog.Color);
                if (index == 0) Settings.QuotaNormalColor = value;
                else if (index == 1) Settings.QuotaWarningColor = value;
                else Settings.QuotaDepletedColor = value;
            }
            UpdateQuotaColorButtons();
            Apply();
        }

        private void UpdateQuotaStatus()
        {
            if (_page != 5 || _clock == null || _clock.IsDisposed) return;
            bool refreshing = _clock.QuotaIsRefreshing();
            if (_quotaStatusLabel != null && !_quotaStatusLabel.IsDisposed)
                _quotaStatusLabel.Text = _clock.QuotaStatusText();
            if (_quotaRefreshButton != null && !_quotaRefreshButton.IsDisposed)
            {
                _quotaRefreshButton.Enabled = Settings.QuotaEnabled && !refreshing;
                _quotaRefreshButton.Text = !Settings.QuotaEnabled ? "启用后可刷新" : (refreshing ? "刷新中…" : "立即刷新");
            }
        }

        private void QuotaSourceCheckedChanged(object sender, EventArgs e)
        {
            if (_building || _quotaSelectionChanging) return;
            CheckBox changed = sender as CheckBox;
            if (changed == null) return;
            string id = changed.Tag as string;
            if (changed.Checked)
            {
                if (!_quotaSelectionOrder.Contains(id) && _quotaSelectionOrder.Count < QuotaSourceSelection.MaxVisibleSources)
                    _quotaSelectionOrder.Add(id);
                if (_quotaSelectionOrder.Count > QuotaSourceSelection.MaxVisibleSources) return;
            }
            else _quotaSelectionOrder.Remove(id);

            _quotaSelectionChanging = true;
            try
            {
                // 防御非法状态：超过三个时回退当前操作，不覆盖此前选择。
                if (changed.Checked && !_quotaSelectionOrder.Contains(id)) changed.Checked = false;
                Settings.QuotaProviderInstanceIds = _quotaSelectionOrder.ToArray();
                Settings.QuotaProviderSelectionSaved = true;
                Settings.Save();
                UpdateQuotaSelectionState();
                if (_clock != null && !_clock.IsDisposed)
                {
                    _clock.RefreshSettings();
                    if (Settings.QuotaEnabled) _clock.RestartQuotaRefresh();
                }
            }
            finally { _quotaSelectionChanging = false; }
        }

        private void UpdateQuotaSelectionState()
        {
            int count = _quotaSelectionOrder.Count;
            foreach (CheckBox cb in _quotaProviderChecks)
            {
                QuotaSourceInfo source = null;
                foreach (QuotaSourceInfo candidate in _quotaSources)
                    if (candidate.Id == (string)cb.Tag) { source = candidate; break; }
                cb.Enabled = source != null && source.IsSupported && (cb.Checked || count < QuotaSourceSelection.MaxVisibleSources);
            }
            if (_quotaSelectionHint != null)
                _quotaSelectionHint.Text = "已选 " + count + "/" + QuotaSourceSelection.MaxVisibleSources
                    + (count >= QuotaSourceSelection.MaxVisibleSources ? " · 已达上限，取消一个后可改选" : " · 可以全部取消");
        }

        // ---------- 页 6 数据与备份 ----------

        private void BuildData()
        {
            AddPageTitle("数据与备份");
            _cbAutoStart = NewCheck(ClockForm.IsAutoStart());
            AddRow("开机自启", "登录 Windows 时自动启动", _cbAutoStart, false);

            RoundButton exp = NewButton("导出…", Scale(96), false);
            AddRow("导出配置", "设置+节假日+日程打包为单文件备份", exp, false);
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

            RoundButton imp = NewButton("导入…", Scale(96), false);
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
                            Retheme();
                            string message = "本地备份已还原。日历双向同步已暂停，可在同步设置中恢复。";
                            if (recovery != null) message += "\n\n导入前的日程副本\n" + recovery;
                            MessageBox.Show(this, message, Brand.DisplayName);
                        });
                    }
                    catch (InvalidOperationException) { }
                });
            };

            RoundButton reset = NewButton("恢复默认…", Scale(104), true);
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
            RoundButton mcp = NewButton("复制配置", Scale(96), false);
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
                    break;
                case 2:
                    if (_cboClickL.SelectedIndex >= 0) Settings.ClickActionLeft = _cboClickL.SelectedIndex;
                    if (_cboClickM.SelectedIndex >= 0) Settings.ClickActionMiddle = _cboClickM.SelectedIndex;
                    if (_cboAdv.SelectedIndex >= 0 && _cboAdv.SelectedIndex < _advValues.Length)
                        Settings.RemindAdvanceMinutes = _advValues[_cboAdv.SelectedIndex];
                    if (_cboNextAgenda.SelectedIndex >= 0) Settings.NextAgendaTip = _cboNextAgenda.SelectedIndex;
                    Settings.HotkeyEnabled = _cbHotkey.Checked;
                    Settings.ReminderHistoryEnabled = _cbReminderHistory.Checked;
                    break;
                case 3:
                    Settings.AutoFetchHolidays = _cbAutoFetch.Checked;
                    break;
                case 4:
                    Settings.CompanionEnabled = _cbCompanion.Checked;
                    if (_cboCompanionActivity.SelectedIndex >= 0)
                        Settings.CompanionActivity = _cboCompanionActivity.SelectedIndex;
                    break;
                case 5:
                    Settings.QuotaEnabled = _cbQuota.Checked;
                    if (_cboQuotaRefresh.SelectedIndex >= 0 && _cboQuotaRefresh.SelectedIndex < _quotaRefreshValues.Length)
                        Settings.QuotaRefreshMinutes = _quotaRefreshValues[_cboQuotaRefresh.SelectedIndex];
                    if (_numQuotaWarning != null)
                        Settings.QuotaWarningPercent = Decimal.ToInt32(_numQuotaWarning.Value);
                    break;
                case 7:
                    ApplyWidgets();
                    return;
                case AboutPage:
                    return; // 自动检查更新写的是 updates.json，见 SetAutoUpdate
                case 6:
                    ClockForm.SetAutoStart(_cbAutoStart.Checked);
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
            {
                g.FillRectangle(border, _navW - 1, _headH, 1, ClientSize.Height - _headH - 1);
                g.FillRectangle(border, _navW, _headH, ClientSize.Width - _navW - 1, 1);
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Region != null) UiDraw.DrawWindowBorder(g, ClientRectangle, Scale(10), P);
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
