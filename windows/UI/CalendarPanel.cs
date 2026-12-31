using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ChinaClock
{
    // ============================ 日历面板 ============================

    internal sealed partial class CalendarPanel : Form
    {
        private static readonly string[] WeekNames = { "一", "二", "三", "四", "五", "六", "日" };
        private static readonly string[] WeekFull = { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" };
        internal const float DayFontPoints = 10.5F, LunarFontPoints = 8.5F;

        private readonly bool _fontPreview;
        private readonly Dictionary<Rectangle, AgendaItem> _pinRows = new Dictionary<Rectangle, AgendaItem>();
        private readonly float _dpiScale;
        private DateTime _selected;   // 头部展示的日期
        private DateTime _lastToday;
        private DateTime _viewMonth;  // 视口顶块对应的月份（吸附完成后与滚动零偏移对齐）
        private readonly Timer _timer = new Timer();
        private long _lastSecond = -1, _lastMinute = -1;
        private CalendarData.DayInfo _lastDayInfo;
        private float _s = 1f;
        private int _pad, _headerH, _monthLabelH, _cellH, _cellW, _footerH, _offDate;
        private Font _fTime, _fDate, _fInfo, _fWeek, _fDay, _fSmall, _fFoot;
        private Font _fHeading, _fCardDate;
        private Font _fSection;                  // 小节标题粗体（日程/黄历 + 宜/忌标签）
        private Rectangle _viewport;             // 滚动视口（月块卡片流区域，mode0 的可见范围）
        private const TextFormatFlags MonthTextClip = TextFormatFlags.PreserveGraphicsClipping;
        private const int WheelDeltaPerDetent = 120;
        private int _viewportH;                  // 视口高（构造时按可用空间定）
        private int _pickMode;      // 中部层级：0=月块卡片流 1=选月 2=选年（十年区）3=近期日程列表
        private int _pickYear;      // 选月/选年视图浏览的年份
        private int _scrollOffset;               // 滚动像素偏移（块 k 顶部 y = k*STEP - offset；吸附后归零）
        private int _monthWheelDelta;            // 高精度滚轮未满一格的位移
        private int _hot = -1;      // 悬停：-1 无 40+i=底部工具栏 10+i=选择器格子 200+i=列表行
        private DateTime _hotDate = DateTime.MinValue; // 月块日格悬停（按日期，滚动后不易错位）
        private readonly Timer _wheelHint = new Timer { Interval = 900 };
        private readonly Timer _anim = new Timer();       // 16ms 吸附动画（仅动画期间开启）
        private int _animFrom, _animTo;                   // 吸附动画起止偏移
        private DateTime _animStart;                      // 吸附动画起始时刻
        private DateTime _todayCache = DateTime.MinValue; // 帧级今天缓存（Now() 每格调用是时区转换）
        private int _wkCol;         // 周数列宽（B2，设置可关）
        private ToolTip _tipPanel;  // 日程/角标悬停提示（B4/N4）
        private DateTime _tipDay = DateTime.MinValue;
        private AgendaEditor _editor; // 日程编辑窗（B4）
        private bool _editOpen;       // 编辑期间面板不因失焦关闭
        private List<AgendaItem> _listItems; // 近期日程列表数据（N2）
        private DateTime _listFrom;
        private int _listScroll;             // 列表滚过的行数
        private bool _hasLocal;              // 头部本机时间（F2，本机时区≠主时区才有，画在大时间右侧）
        private int _calW;                   // 月历区宽度（卡片开合前的面板宽）
        private readonly RoundedSurface _surface = new RoundedSurface();
        private int _calX;                   // 月历区在窗内的 x 偏移（详情卡片开在另一侧时 > 0）
        private bool _cardOpen;              // 日期详情卡片（F1，优效日历式侧弹卡）
        private DateTime _cardDay;
        private int _cardSide = -1;          // 卡片展开方向：-1=左侧（默认） 1=右侧（面板停靠左下时）
        private int _cardW;                  // 卡片宽（Scale 后）
        private Rectangle _cardRect;         // 卡片矩形（窗内坐标；收起时 Empty）
        private Rectangle _btnCardPrev, _btnCardNext, _btnCardClose, _btnCardEdit;
        private int _cardHot;                // 卡片悬停：0无 1=‹ 2=› 3=× 4=编辑日程
        // 日格点击节奏：短时间重复点同一天 = 连点浏览，卡片保持打开不闪收
        // （>650ms 的从容第二次单击才收起）。
        private DateTime _lastGridClick = DateTime.MinValue;
        private DateTime _lastGridClickDay = DateTime.MinValue;

        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        // 配色由 PanelPalette 按主题/强调色生成（C1/C3）
        private PanelPalette P;
        private Color _cText, _cSub, _cRed, _cBlue, _cGood, _cAccent, _cDim,
            _cDimSub, _cSubLunar, _cSelBg, _cHover,
            _cBorder, _cRestBg, _cRestFg, _cWorkBg, _cWorkFg, _cDot;

        public CalendarPanel() : this(null) { }

        internal CalendarPanel(Rectangle? workingArea) : this(workingArea, null) { }

        internal CalendarPanel(Rectangle? workingArea, int? previewFontSize)
        {
            _fontPreview = previewFontSize.HasValue;
            Icon = AppIcon.Shared;          // Alt-Tab 处显示品牌图标
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = !_fontPreview;
            Enabled = !_fontPreview;
            KeyPreview = true;
            DoubleBuffered = true;

            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) _dpiScale = g.DpiX / 96f;

            // 主题与强调色（C1/C3）取本次打开面板时读入的设置。
            P = PanelPalette.Load();
            BackColor = P.Back;
            _cText = P.Text; _cSub = P.Sub; _cRed = P.Red; _cBlue = P.Blue; _cGood = P.Good; _cAccent = P.Accent; _cDim = P.Dim;
            _cDimSub = P.DimSub; _cSubLunar = P.SubLunar; _cSelBg = P.SelBg; _cHover = P.Hover;
            _cBorder = P.Border; _cDot = P.Dot;
            _cRestBg = P.HolidayBg; _cRestFg = P.RestFg; _cWorkBg = P.WorkBg; _cWorkFg = P.WorkInk;

            _hasLocal = LocalClock.Enabled; // F2：本机时间画在头部大时间右侧（时区不同才显示）

            DateTime now = Now();
            _lastToday = _selected = now.Date;
            _viewMonth = new DateTime(now.Year, now.Month, 1);
            _timer.Tick += delegate { RefreshTime(); };

            if (_fontPreview)
            {
                ResizeFontPreview(previewFontSize.Value, (workingArea ?? Screen.PrimaryScreen.WorkingArea).Size);
                return;
            }

            Rectangle tray; DockEdge dock;
            TaskbarLayout.Current(out tray, out dock);
            // 目标屏幕先定下来（审查 S08）：有记忆位置就用它所在屏，否则用任务栏屏。
            // 尺寸必须按**最终目标屏**的工作区算——此前按任务栏屏算完尺寸、位置却
            // 移到另一块小屏，结果面板超出那块屏的工作区
            Point? savedPosition = Settings.PanelPosition;
            Screen scr = savedPosition.HasValue
                ? Screen.FromPoint(savedPosition.Value)
                : tray.IsEmpty ? Screen.PrimaryScreen : Screen.FromRectangle(tray);
            Rectangle wa = workingArea ?? scr.WorkingArea;
            int h = FitCalendarLayout(wa.Size, Settings.CalendarFontSize);
            _cardW = Scale(236);
            int gap = Scale(8);
            int fullW = _calW + gap + _cardW;

            // 详情卡片优先摆在月历旁，空间不足时缩窄或覆盖月历区域。
            int maxW = wa.Width - Scale(16);
            bool cardOverlay = false;
            if (fullW > maxW)
            {
                int shrink = fullW - maxW;
                int minCard = Scale(200);
                if (_cardW - shrink >= minCard)
                {
                    _cardW -= shrink;
                    fullW = _calW + gap + _cardW;
                }
                else
                {
                    // 收缩到下限仍超宽 → 覆盖式：窗口只留月历宽度，卡片浮在其上
                    cardOverlay = true;
                    fullW = _calW;
                }
            }
            Size = new Size(fullW, h);

            // F1：窗口自创建起常驻全尺寸，月历固定占窗内一侧、卡片预留另一侧。
            // 开合只更新透明分区，不改窗口位置/大小——反复 resize/移动
            // 正是此前"单击日期闪烁"的根源（卡片区域反复露底/覆盖）。
            // 关闭时卡片区完全透明：不可见、鼠标点击穿透。
            _cardSide = dock == DockEdge.Left ? 1 : -1; // 卡片朝屏幕中央：左停靠→右侧，其余→左侧
            if (cardOverlay)
            {
                // 覆盖式：卡片与月历同区，打开时浮在月历之上
                _calX = 0;
                _cardRect = new Rectangle(0, 0, _calW, h);
            }
            else if (_cardSide < 0)
            {
                _calX = _cardW + gap;                          // 卡片在左：月历靠右
                _cardRect = new Rectangle(0, 0, _cardW, h);
            }
            else
            {
                _calX = 0;                                      // 卡片在右：月历靠左
                _cardRect = new Rectangle(_calW + gap, 0, _cardW, h);
            }
            SetCalendarViewport();
            ApplyCardLayout();

            // 月历区锚到时钟所在角（窗口额外带上卡片区宽度，月历可见位置与旧版一致）
            Point loc;
            if (dock == DockEdge.Top) loc = new Point(wa.Right - fullW - Scale(10), wa.Top + Scale(8));
            else if (dock == DockEdge.Left) loc = new Point(wa.Left + Scale(10), wa.Bottom - h - Scale(8));
            else loc = new Point(wa.Right - fullW - Scale(10), wa.Bottom - h - Scale(8)); // 底/右停靠
            // 拔掉副屏后，Screen.FromPoint 选取最近的现有显示器，位置钳进它的工作区。
            Location = ClampPanelPosition(savedPosition ?? loc, Size, wa);

            _tipPanel = new ToolTip { InitialDelay = 400, ReshowDelay = 300, ShowAlways = true };

            _wheelHint.Tick += delegate
            {
                _wheelHint.Stop();
                Invalidate(_viewport);
            };

            // 滚动吸附动画（仅动画期间开启，见 TickAnim）
            _anim.Interval = 16;
            _anim.Tick += delegate { TickAnim(); };
        }

        internal void ResizeFontPreview(int fontSize, Size workingArea)
        {
            DisposePanelFonts();
            int height = FitCalendarLayout(workingArea, fontSize);
            SetCalendarViewport();
            ClientSize = new Size(_calW, height);
            ApplyCardLayout();
        }

        private void SetCalendarViewport()
        {
            _viewport = new Rectangle(_calX, _pad + _headerH, _calW, _viewportH);
        }

        private int FitCalendarLayout(Size workingArea, int fontSize)
        {
            float fontScale = PreferredFontScale(fontSize);
            float minimumScale = Math.Min(fontScale, 0.5f / _dpiScale);
            while (true)
            {
                _s = _dpiScale * fontScale;
                _fTime = new Font("Segoe UI Semibold", 19F * fontScale);
                _fDate = new Font("Microsoft YaHei UI", 10.5F * fontScale);
                _fInfo = new Font("Microsoft YaHei UI", 9F * fontScale);
                _fWeek = new Font("Microsoft YaHei UI", 9.5F * fontScale);
                _fDay = new Font("Segoe UI", DayFontPoints * fontScale, FontStyle.Bold);
                _fSmall = new Font("Microsoft YaHei UI", LunarFontPoints * fontScale);
                _fFoot = new Font("Microsoft YaHei UI", 9.5F * fontScale);
                _fSection = new Font("Microsoft YaHei UI", 9F * fontScale, FontStyle.Bold);

                _fHeading = new Font("Microsoft YaHei UI", 11F * fontScale, FontStyle.Bold);
                _fCardDate = new Font("Microsoft YaHei UI", 13F * fontScale, FontStyle.Bold);
                _offDate = Scale(16) + TextRenderer.MeasureText("00:00:00", _fTime).Height + Scale(4);
                _headerH = Math.Max(Scale(100), _offDate + TextRenderer.MeasureText("12月19日 星期六", _fDate).Height + Scale(10));
                _pad = Scale(14);
                _monthLabelH = Scale(32);
                _cellH = Scale(60);
                _cellW = Math.Max(Scale(58), TextRenderer.MeasureText("闰十一月", _fSmall).Width);
                _footerH = Scale(54);
                _wkCol = Settings.ShowWeekNumbers ? Scale(30) : 0;
                _calW = _pad * 2 + _wkCol + _cellW * 7;

                int margin = Scale(16);
                int reservedHeight = _pad + _headerH + _footerH;
                // 按月翻页时保留完整月份，连续滚动时可使用较短的视口。
                int minimumViewport = Settings.CalendarWheelByMonth ? MinimumMonthHeight() : Scale(160);
                float fit = Math.Min((float)workingArea.Width / (_calW + margin),
                    (float)workingArea.Height / (reservedHeight + minimumViewport + margin));
                if (fit >= 1f || fontScale <= minimumScale)
                {
                    _viewportH = Math.Max(1, Math.Min(Scale(456), workingArea.Height - margin - reservedHeight));
                    return reservedHeight + _viewportH;
                }

                DisposePanelFonts();
                fontScale = Math.Max(minimumScale, fontScale * Math.Min(fit, 0.99f));
            }
        }

        internal static float PreferredFontScale(int fontSize) { return 1f + fontSize * 0.10f; }

        private int Scale(int v) { return (int)Math.Round(v * _s); }

        private static DateTime Now()
        {
            return MainClock.Now; // F3：跟随设置里的主时区
        }

        protected override void SetVisibleCore(bool value)
        {
            bool opening = value && !Visible;
            base.SetVisibleCore(value);
            // 分层窗在显示过程中可能丢掉首次失效区域。等原生窗口显示后
            // 重新标记整窗并同步提交首帧，避免等到下一次整秒刷新。
            if (opening && !_closingPanel && !Disposing && !IsDisposed && IsHandleCreated && Visible)
                Refresh();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (_closingPanel || IsDisposed || Disposing) return;
            if (Visible)
            {
                ScheduleTick();
            }
            else
            {
                _timer.Stop();
                _wheelHint.Stop();
                _anim.Stop();
            }
        }

        private void ScheduleTick()
        {
            _timer.Interval = Math.Max(20, 1000 - DateTime.UtcNow.Millisecond);
            _timer.Start();
        }

        private void RefreshTime()
        {
            if (_closingPanel || IsDisposed || Disposing) return;
            _timer.Stop();
            if (!Visible) return;
            DateTime now = Now();
            FollowToday(now.Date);
            long second = now.Ticks / TimeSpan.TicksPerSecond;
            if (_pickMode == 3 && _listFrom != now.Date)
            {
                LoadUpcoming();
                _listScroll = 0;
            }
            long minute = now.Ticks / TimeSpan.TicksPerMinute;
            CalendarData.DayInfo dayInfo = CalendarData.Get(_selected);
            Rectangle timeArea = ClockBounds();
            // 小屏详情卡片会与月历重叠，同一位置保持完整绘制顺序。
            bool cardOverlaps = _cardOpen && _cardRect.IntersectsWith(timeArea);
            if (_lastMinute != minute || !ReferenceEquals(_lastDayInfo, dayInfo) || (cardOverlaps && _lastSecond != second))
                Invalidate();
            else if (_lastSecond != second)
                Invalidate(timeArea);
            _lastSecond = second;
            _lastMinute = minute;
            _lastDayInfo = dayInfo;
            ScheduleTick();
        }

        // 跨午夜或唤醒后只跟随原来停在今天的月历，保留正在查阅的卡片和月份。
        internal void FollowToday(DateTime today)
        {
            if (today == _lastToday) return;
            bool follow = _selected == _lastToday && !_cardOpen && _pickMode == 0 &&
                _scrollOffset == 0 && !_anim.Enabled && _viewMonth == new DateTime(_lastToday.Year, _lastToday.Month, 1);
            _lastToday = today;
            if (follow) SelectDate(today);
        }

        protected override bool ShowWithoutActivation { get { return _fontPreview; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80;  // WS_EX_TOOLWINDOW
                if (_fontPreview) cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                if (_surface != null && !_surface.Fallback) cp.ExStyle |= 0x80000; // WS_EX_LAYERED
                return cp;
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            CalendarData.ReloadOverrides();
            AgendaStore.Reload(); // 每次打开面板刷新日程/节假日配置
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_fontPreview) return;
            if (e.KeyCode == Keys.Escape)
            {
                if (_cardOpen && _showAlmanac) { ToggleAlmanac(); return; }
                if (_cardOpen) { CloseCard(); return; }              // 先收详情卡片（F1）
                if (_pickMode != 0) { _pickMode = 0; Invalidate(); } // 再收起年月选择器，最后关面板
                else Close();
                return;
            }
            if (e.KeyCode == Keys.T) { GoToday(); e.Handled = true; return; }
            if (_pickMode == 3) return; // 列表视图无导航

            // 键盘导航（与主流日历一致）：方向键移日、PgUp/PgDn 翻页、T 回今天、Enter 开卡片
            int dx = 0, dy = 0;
            switch (e.KeyCode)
            {
                case Keys.Left: dx = -1; break;
                case Keys.Right: dx = 1; break;
                case Keys.Up: dy = -1; break;
                case Keys.Down: dy = 1; break;
                case Keys.PageUp: StepMonth(-1); return;
                case Keys.PageDown: StepMonth(1); return;
                case Keys.Enter:
                    if (_pickMode == 0 && !_cardOpen) OpenCard(_selected);
                    return;
                default: return;
            }
            if (_pickMode != 0) return; // 年月选择器打开时方向键不动背后的选中日期（Esc 逐级收起不变）
            DateTime t = _selected.AddDays(dx + dy * 7);
            if (t.Year < 1901 || t.Year > 2100) return;
            _selected = t;
            if (t.Year != _viewMonth.Year || t.Month != _viewMonth.Month)
                EnsureMonthVisible(new DateTime(t.Year, t.Month, 1)); // 视口滚动跟随，不再跳页
            if (_cardOpen) _cardDay = t; // 卡片开着时跟随移动（Esc 逐级收起行为不变）
            Invalidate();
        }

        private bool _closingPanel, _deactivatePending;

        private bool CanDismiss
        {
            get { return !_closingPanel && !Disposing && !IsDisposed && IsHandleCreated && Visible &&
                !_fontPreview && !_editOpen && !_pinMenuOpen; }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!CanDismiss || _deactivatePending) return;
            // WM_ACTIVATE 可能来自另一个窗口正在进行的 CreateHandle/SetWindowPos。
            // 等这次消息处理完再确认焦点，避免在原调用栈内销毁月历及其待处理回调。
            Control dispatcher = HostClock != null ? (Control)HostClock : this;
            if (!dispatcher.IsHandleCreated || dispatcher.Disposing) return;
            _deactivatePending = true;
            dispatcher.BeginInvoke((Action)delegate
            {
                _deactivatePending = false;
                if (CanDismiss && !ContainsFocus && Form.ActiveForm != this) Close();
            });
        }

        private bool _pinMenuOpen;
        private AgendaItem _contextItem, _locatedItem;

        private static bool SameRow(AgendaItem a, AgendaItem b)
        {
            return a != null && b != null && a.Date == b.Date && a.Time == b.Time &&
                a.SourceLine == b.SourceLine && a.Text == b.Text && a.SubscriptionColor == b.SubscriptionColor;
        }

        private ThemedMenu ShowPinMenu(Point point)
        {
            var hit = _pinRows.FirstOrDefault(pair => pair.Key.Contains(point)).Value;
            if (hit == null || _editOpen || _pinMenuOpen) return null;
            var menu = new ThemedMenu(this);
            menu.ResetItems(P, Math.Max(_dpiScale, Math.Min(_s, 1.1f * _dpiScale)));
            AgendaActions.Populate(menu, hit, delegate { EditItem(hit); });
            _pinMenuOpen = true;
            _contextItem = hit;
            ClearDayTip();
            Invalidate();
            menu.Closed += delegate
            {
                _pinMenuOpen = false;
                _contextItem = null;
                Invalidate();
                if (IsHandleCreated) BeginInvoke((Action)menu.Dispose);
                else menu.Dispose();
            };
            menu.Show(this, point);
            return menu;
        }

        private void EditItem(AgendaItem item)
        {
            if (_editOpen || item.SourceLine == null || _fontPreview) return;
            var original = AgendaStore.ParseLine(item.SourceLine);
            if (original == null) return;
            _editOpen = true;
            bool wasTopMost = TopMost;
            try
            {
                TopMost = false;
                var edit = AgendaActions.Prompt(this, original, item.SourceLine);
                if (edit == null) return;
                var edits = new List<AgendaStore.ManagerEdit> { edit };
                string error = AgendaStore.SaveManagerEdits(edits, true);
                if (error != null) MessageBox.Show(this, error, "编辑日程");
                else AgendaManagerForm.NotifySaved(edits);
            }
            finally
            {
                _editOpen = false;
                if (!IsDisposed && !Disposing)
                {
                    TopMost = wasTopMost;
                    RefreshAgenda();
                    if (HostClock != null && !HostClock.IsDisposed) HostClock.UpdateWidgetData();
                }
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (!_fontPreview && e.Button == MouseButtons.Right) { ShowPinMenu(e.Location); return; }
            if (_fontPreview || e.Button != MouseButtons.Left) return;
            Point pRaw = e.Location;
            if (_cardOpen && _cardRect.Contains(pRaw)) { CardClick(pRaw); return; } // F1：卡片内点击
            Point p = pRaw; // 月历矩形全部为窗内坐标（含 _calX），命中无需再平移
            _focusTool = -1;
            int tool = ToolAt(p);
            if (tool >= 0) { RunTool(_tools[tool], _toolBounds[tool]); return; }
            if (_pickMode == 3)
            {
                // 列表：点条目跳转那天；点空白收起
                int idx = ListRowAt(p);
                if (idx >= 0)
                {
                    DateTime d = _listItems[idx].Date;
                    StopAnim();
                    _viewMonth = new DateTime(d.Year, d.Month, 1);
                    _scrollOffset = 0; // 跳转月归位视口顶块
                    _selected = d;
                    if (_cardOpen) _cardDay = d;
                    _pickMode = 0;
                }
                else _pickMode = 0;
                _hot = -1;
                Invalidate();
                return;
            }
            if (TodayButtonAt(p)) { GoToday(); return; }
            if (_pickMode != 0) { PickClick(p); return; }

            // 月块卡片流：先查块月标题（下钻），再查块内日格
            MonthBlock block;
            if (TryHitMonthBlock(p, out block) && _viewport.Contains(block.Title) && block.Title.Contains(p))
            {
                int direction = MonthButtonAt(block.Title, p);
                if (direction != 0) StepMonth(direction);
                else DrillTitle(block.Month.Year);
                return;
            }
            DateTime hit;
            if (HitDayCell(p, out hit))
            {
                HandleGridClick(hit);
            }
        }

        // 双击的第二击走 WM_LBUTTONDBLCLK → MouseDown(Clicks=2)，MouseClick 不一定触发，
        // 在此兜底汇入 HandleGridClick；与单击一样只做浏览跟随（幂等，无编辑路径）。
        // 另：头部信息区（大时间/日期/农历行）按下拖动移动面板，位置记忆到 settings.ini（A8）；
        // 标题栏（下钻）与卡片按钮不在拖动区内，点击行为不受影响。
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_fontPreview || e.Button != MouseButtons.Left) return;
            Point p = e.Location;
            if (e.Clicks < 2)
            {
                Rectangle dragZone = new Rectangle(_calX, 0, _calW, _headerH);
                if (_pickMode == 0 && dragZone.Contains(p))
                {
                    ReleaseCapture();
                    SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); // WM_NCLBUTTONDOWN + HTCAPTION
                    SavePanelPos(); // 拖动循环结束后落盘
                }
                return;
            }
            DateTime hit;
            if (_pickMode == 0 && HitDayCell(p, out hit))
            {
                HandleGridClick(hit);
            }
        }

        // 视口内点 → 日期。只接受确实绘制了日期格的区域。
        private bool HitDayCell(Point p, out DateTime d)
        {
            d = DateTime.MinValue;
            MonthBlock block;
            if (_pickMode != 0 || !TryHitMonthBlock(p, out block) || !block.Grid.Contains(p)) return false;
            int row = ((p.Y - block.Grid.Top + 1) * block.Weeks - 1) / block.Grid.Height;
            int col = (p.X - block.Grid.Left) / _cellW;
            d = block.Start.AddDays(row * 7 + col);
            return d.Year >= 1901 && d.Year <= 2100;
        }

        // 面板位置记忆：钳进所在屏幕工作区后写入 settings.ini
        private void SavePanelPos()
        {
            Point pt = Location;
            Screen scr = Screen.FromPoint(new Point(pt.X + Width / 2, pt.Y + Height / 2));
            Settings.PanelPosition = ClampPanelPosition(pt, Size, scr.WorkingArea);
            Settings.Save();
        }

        internal static Point ClampPanelPosition(Point position, Size size, Rectangle workingArea)
        {
            return new Point(
                Math.Max(workingArea.Left, Math.Min(position.X, workingArea.Right - size.Width)),
                Math.Max(workingArea.Top, Math.Min(position.Y, workingArea.Bottom - size.Height)));
        }

        // 日格点击统一入口（含系统判定为"双击"的第二击）：全部按浏览处理——选中
        // 并让详情卡片跟随。日期格不响应双击编辑（优效日历同款交互）：连点的第一组
        // 两连击与"从容双击编辑"在系统层面不可区分，保留双击必然连点误弹编辑窗；
        // 编辑入口收敛到卡片上的"编辑日程…"按钮，任何点击节奏下都不闪编辑窗。
        private void HandleGridClick(DateTime d)
        {
            bool rapidRepeat = DateTime.Now.Subtract(_lastGridClick).TotalMilliseconds < 650
                && _lastGridClickDay == d;
            _lastGridClick = DateTime.Now;
            _lastGridClickDay = d;
            _selected = d;
            // 点击相邻月的灰显日期：视口自动滚到该日期所属月份，完整呈现那个月
            if (d.Year != _viewMonth.Year || d.Month != _viewMonth.Month)
                EnsureMonthVisible(new DateTime(d.Year, d.Month, 1));
            if (!rapidRepeat && _cardOpen && _cardDay == d) CloseCard();
            else OpenCard(d);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_fontPreview) return;
            Point pRaw = e.Location;
            if (_cardOpen && _cardRect.Contains(pRaw)) // F1：卡片按钮悬停
            {
                int hotCard = _btnCardPrev.Contains(pRaw) ? 1 : _btnCardNext.Contains(pRaw) ? 2
                    : _btnCardClose.Contains(pRaw) ? 3 : _btnCardEdit.Contains(pRaw) ? 4
                    : _btnAlmanac.Contains(pRaw) ? 5 : 0;
                if (hotCard != _cardHot) { _cardHot = hotCard; Invalidate(); }
                ClearDayTip();
                Cursor = hotCard > 0 ? Cursors.Hand : Cursors.Default;
                return;
            }
            if (_cardHot != 0) { _cardHot = 0; Invalidate(); }
            int hot = HitHot(pRaw); // 月历矩形为窗内坐标（含 _calX），直接命中
            if (hot != _hot)
            {
                if (_hot >= 40 && _hot < 40 + _tools.Count) _tipPanel.SetToolTip(this, "");
                if (hot >= 40 && hot < 40 + _tools.Count)
                {
                    ClearDayTip();
                    _tipPanel.SetToolTip(this, ToolHint(_tools[hot - 40]));
                }
                _hot = hot;
                Invalidate();
            }
            DateTime hd;
            if (_pickMode == 0 && HitDayCell(pRaw, out hd))
            {
                if (hd != _hotDate) { _hotDate = hd; Invalidate(); }
                UpdateDayTip(hd);
                Cursor = AgendaStore.Has(hd) || CalDavSubscription.Has(hd) || IcsSubscriptions.Marks(hd).Any()
                    ? Cursors.Hand : Cursors.Default;
            }
            else
            {
                if (_hotDate != DateTime.MinValue) { _hotDate = DateTime.MinValue; Invalidate(); }
                ClearDayTip();
                Cursor = hot >= 0 ? Cursors.Hand : Cursors.Default;
            }
        }

        // 节气或节日占用第二行时，悬停可读完整农历和所有标签。
        private void UpdateDayTip(DateTime d)
        {
            if (d == _tipDay) return;
            _tipDay = d;
            CalendarData.DayInfo di = CalendarData.Get(d);
            string reason = CalendarData.BadgeReason(d, di.Badge, di.Festival);
            List<string> agenda = AgendaView.Day(d).Select(AgendaView.RowText).ToList();
            if (agenda.Count == 0 && di.Festival == null && di.TermName == null && (reason == null || reason == "周末"))
            {
                _tipPanel.SetToolTip(this, "");
                return;
            }
            List<string> lines = new List<string>();
            lines.Add(d.ToString("M月d日 ") + WeekFull[(int)d.DayOfWeek] + "  " + di.LunarDateText);
            if (di.TermName == "立春" || di.Festival == "除夕")
                lines.Add("生肖按农历正月初一切换");
            if (di.Festival != null && di.Festival != reason) lines.Add(di.Festival);
            if (di.OtherFestival != null && di.OtherFestival != reason) lines.Add(di.OtherFestival);
            if (di.TermName != null && di.TermName != reason) lines.Add(di.TermName);
            if (reason != null && !di.WeekendOnly) lines.Add(reason + (di.Badge == "班" ? "（补班）" : "（休）"));
            foreach (string t in agenda) lines.Add("· " + t);
            _tipPanel.SetToolTip(this, string.Join("\n", lines.ToArray()));
        }

        private void ClearDayTip()
        {
            if (_tipDay == DateTime.MinValue) return;
            _tipDay = DateTime.MinValue;
            _tipPanel.SetToolTip(this, "");
        }

        // 窗体还包含详情卡片的预留区域，收起时也不能用整个窗体来居中。
        internal Rectangle CalendarScreenBounds
        {
            get { return RectangleToScreen(new Rectangle(_calX, 0, _calW, ClientSize.Height)); }
        }

        // 日期详情与任务栏快捷新建共用同一个编辑窗。
        public void OpenAgenda(DateTime d)
        {
            ShowAgendaEditor(d, false);
        }

        internal void OpenNewAgenda()
        {
            ShowAgendaEditor(MainClock.Now.Date, true);
        }

        private void ShowAgendaEditor(DateTime d, bool append)
        {
            if (_editor != null && !_editor.IsDisposed) { _editor.Activate(); return; }
            _editOpen = true;
            ClearDayTip();
            _editor = new AgendaEditor(this, d, append);
            _editor.Show(this);
        }

        // 由 AgendaEditor.FormClosed 回调：恢复焦点
        public void EndAgendaEdit()
        {
            _editOpen = false;
            _editor = null;
            try { Activate(); }
            catch { }
        }

        // ---- F1：日期详情卡片（优效日历式侧弹卡）----

        // 打开/刷新某天的详情卡片（--day-detail 视觉入口也会调用）。
        // 观感是月历旁弹出一张独立卡片（透明缝隙分隔）；仍是同一窗口，卡片开合
        // 只切换透明分区，月历位置纹丝不动，焦点/失焦/Esc 行为不变。
        internal void LocateItem(AgendaItem item)
        {
            _showAlmanac = false;
            OpenCard(item.Date);
            _locatedItem = item;
            _layoutDay = item.Date;
            _cardScroll = Math.Max(0, AgendaView.Day(item.Date).FindIndex(i => SameRow(i, item)) - 1);
            Invalidate();
        }

        public void OpenCard(DateTime d)
        {
            _locatedItem = null;
            _cardDay = d;
            _selected = d;
            if (_cardOpen) { Invalidate(); return; }
            _cardOpen = true;
            ApplyCardLayout();
        }

        private void CloseCard()
        {
            if (!_cardOpen) return;
            _cardOpen = false;
            _locatedItem = null;
            _showAlmanac = false;
            _cardScroll = -1;
            _cardHot = 0;
            ApplyCardLayout();
        }

        // 卡片开合：只切换透明分区。窗口位置/大小自创建起永不变
        // （构造器已常驻预留卡片区），反复 resize/移动造成的露底闪烁随之根除。
        // 关闭时卡片区完全透明：不可见、点击穿透。
        private void ApplyCardLayout()
        {
            if (_surface.Fallback)
            {
                Region visible = UiDraw.WindowRegion(new Rectangle(_calX, 0, _calW, ClientSize.Height), Scale(10));
                if (_cardOpen && _cardRect.X != _calX)
                    using (Region card = UiDraw.WindowRegion(_cardRect, Scale(10))) visible.Union(card);
                Region = visible;
            }
            Invalidate();
        }

        private void CardClick(Point p)
        {
            if (_btnCardClose.Contains(p)) { CloseCard(); return; }
            if (_btnCardPrev.Contains(p)) { StepCard(-1); return; }
            if (_btnCardNext.Contains(p)) { StepCard(1); return; }
            if (_btnCardEdit.Contains(p)) { OpenAgenda(_cardDay); return; }
            if (_btnAlmanac.Contains(p)) { ToggleAlmanac(); return; }
            _cardHot = 0; // 点卡片空白不关闭，避免误触
            Invalidate();
        }

        // 卡片 ‹ › 逐日翻看；跨月时视口滚动跟随目标月
        private void StepCard(int dir)
        {
            DateTime t = _cardDay.AddDays(dir);
            if (t.Year < 1901 || t.Year > 2100) return;
            _cardDay = t;
            _selected = t;
            if (t.Year != _viewMonth.Year || t.Month != _viewMonth.Month)
                EnsureMonthVisible(new DateTime(t.Year, t.Month, 1));
            Invalidate();
        }

        // 假期行：当天在假期区间内 = "国庆节 第2天/共8天"；否则距下一个法定/传统节日倒计时
        internal static string HolidayLine(DateTime d, Dictionary<DateTime, string> feed)
        {
            if (feed != null && feed.ContainsKey(d) && feed[d] == "休")
            {
                DateTime start = d, end = d;
                while (feed.ContainsKey(start.AddDays(-1)) && feed[start.AddDays(-1)] == "休")
                    start = start.AddDays(-1);
                while (feed.ContainsKey(end.AddDays(1)) && feed[end.AddDays(1)] == "休")
                    end = end.AddDays(1);
                int total = (int)(end - start).TotalDays + 1;
                int nth = (int)(d - start).TotalDays + 1;
                if (d.Month <= 2 && d.Year >= 1901 && d.Year <= 2100)
                {
                    DateTime spring = CalendarData.CnyDate(d.Year);
                    if (start <= spring && spring <= end)
                    {
                        string progress = "春节假期 " + nth + "/" + total + " 天";
                        if (d == spring) return progress + " · 新春快乐";
                        if (d < spring) return progress + " · 距" + CalendarData.Get(spring).Animal + "年 " + (spring - d).Days + " 天";
                        return progress;
                    }
                }
                CalendarData.DayInfo si = CalendarData.Get(start);
                string name = CalendarData.BadgeReason(start, "休", si.Festival) ?? "假期";
                return name + " 第" + nth + "天 / 共" + total + "天";
            }
            DateTime hd; string hn;
            if (CalendarData.NextFestival(d, out hd, out hn))
            {
                int cd = (int)(hd - d).TotalDays;
                if (hn == "春节")
                    return cd == 0 ? "春节 · 新春快乐" : "距春节 " + cd + " 天 · 迎" + CalendarData.Get(hd).Animal + "年";
                return cd == 0 ? "今天 " + hn : "距" + hn + " " + cd + " 天";
            }
            return null;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_fontPreview) return;
            if (_hot >= 40 && _hot < 40 + _tools.Count) _tipPanel.SetToolTip(this, "");
            if (_hot != -1) { _hot = -1; Invalidate(); }
            if (_hotDate != DateTime.MinValue) { _hotDate = DateTime.MinValue; Invalidate(); }
            if (_cardHot != 0) { _cardHot = 0; Invalidate(); }
            ClearDayTip();
            Cursor = Cursors.Default;
        }

        // 列表行命中：与 DrawAgendaList 的绘制一致，整行落在列表区域内才算可点/可悬停；
        // 最后一个可见行下方的缝隙与工具栏空隙不再命中没显示出来的条目。
        private int ListRowAt(Point p)
        {
            Rectangle a = PickArea();
            int row = (p.Y - a.Y - Scale(6)) / Scale(26);
            int idx = row + _listScroll;
            if (row < 0 || idx < 0 || idx >= _listItems.Count) return -1;
            if (p.X < a.X || p.X > a.Right) return -1;
            return a.Y + Scale(6) + (row + 1) * Scale(26) <= a.Bottom ? idx : -1;
        }

        // 按钮 / 选择器格子 / 列表行 的悬停命中（驱动手型光标与高亮）；日格悬停走 _hotDate（HitDayCell）
        private int HitHot(Point p)
        {
            int tool = ToolAt(p);
            if (tool >= 0) return 40 + tool;
            if (TodayButtonAt(p)) return 9;
            if (_pickMode == 3)
            {
                int idx = ListRowAt(p);
                return idx >= 0 ? 200 + idx : -1;
            }
            if (_pickMode == 0)
            {
                MonthBlock block;
                if (!TryHitMonthBlock(p, out block) || !_viewport.Contains(block.Title) || !block.Title.Contains(p)) return -1;
                return 7 + MonthButtonAt(block.Title, p);
            }
            Rectangle title = PickerTitle();
            if (title.Contains(p)) return 7 + MonthButtonAt(title, p);
            for (int i = 0; i < 12; i++)
                if (PickCell(i).Contains(p) && (_pickMode == 1 || PickYear(i) != 0)) return 10 + i;
            return -1;
        }

        // 滚轮：月块流按像素滚动（250ms 无操作吸附月界）；选月视图翻年；选年视图翻十年；列表滚动（下滚=向后）
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_fontPreview || e.Delta == 0) return;
            if (_cardOpen && _cardRect.Contains(e.Location) && (_showAlmanac || _cardScrollMax > 0))
            {
                ScrollCard(e.Delta);
                return;
            }
            if (_pickMode == 3)
            {
                int rowH = Scale(26);
                int capacity = Math.Max(1, (PickArea().Height - Scale(12)) / rowH);
                _listScroll = Math.Max(0, Math.Min(Math.Max(0, _listItems.Count - capacity),
                    _listScroll + (e.Delta < 0 ? 2 : -2)));
                Invalidate();
                return;
            }
            if (_pickMode == 0)
            {
                if (Settings.CalendarWheelByMonth)
                {
                    _monthWheelDelta += e.Delta;
                    int months = -(_monthWheelDelta / WheelDeltaPerDetent);
                    _monthWheelDelta %= WheelDeltaPerDetent;
                    if (months != 0) StepMonth(months);
                    return;
                }

                // 连续滚动时可停在两个整月之间，下滚查看未来月份。
                StopAnim();
                _monthWheelDelta = 0;
                int step = ViewportStep() / 3;
                _scrollOffset += e.Delta < 0 ? step : -step;
                NormalizeScroll();
                ClearScrollHover();
                _wheelHint.Stop();
                _wheelHint.Start();
                Invalidate();
                return;
            }
            StepMonth(e.Delta < 0 ? 1 : -1);
        }

        // 滚轮与翻页键共用：月历按月吸附，选月/选年按年或十年翻页。
        private void StepMonth(int dir)
        {
            if (_pickMode == 3) return; // 列表视图无翻页
            if (_pickMode == 0)
            {
                // 动画期间以待到达的月份为基准，连续输入可累加或反向取消。
                DateTime pending = _anim.Enabled ? _viewMonth.AddMonths(_animTo / ViewportStep()) : _viewMonth;
                int earliest = (1901 - pending.Year) * 12 + 1 - pending.Month;
                int latest = (2100 - pending.Year) * 12 + 12 - pending.Month;
                int months = Math.Max(earliest, Math.Min(latest, dir));
                if (months == 0) return;
                EnsureMonthVisible(pending.AddMonths(months));
            }
            else
            {
                int y = _pickYear + dir;
                if (_pickMode == 2)
                {
                    int next = DecadeStart() + dir * 10;
                    if (next < 1900 || next > 2090) return;
                    y = next + _pickYear % 10;
                }
                _pickYear = Math.Max(1901, Math.Min(2100, y));
            }
            Invalidate();
        }

        // 点月块标题逐级切换：月历 → 选月 → 选年 → 返回选月
        // （Windows 自带日历 / WinUI CalendarView / v-calendar 等主流日历的通用做法：
        //   标题即当前层级名，点击上钻；从上层选中一项则下钻返回）
        private void DrillTitle(int year)
        {
            if (_pickMode == 0) { _pickMode = 1; _pickYear = year; }
            else _pickMode = _pickMode == 1 ? 2 : 1;
            _monthWheelDelta = 0;
            _hot = -1;
            _hotDate = DateTime.MinValue;
            Invalidate();
        }

        // 底部"近期日程"按钮（N2）：在月历与列表视图间切换（--list-demo 也会调用）
        public void ToggleList()
        {
            if (_pickMode == 3) _pickMode = 0;
            else
            {
                _pickMode = 3;
                LoadUpcoming();
                var upcoming = AgendaView.FindNext(_listItems, DateTime.UtcNow, MainClock.Zone);
                int next = upcoming == null ? -1 : _listItems.IndexOf(upcoming.Item);
                int capacity = Math.Max(1, (PickArea().Height - Scale(12)) / Scale(26));
                _listScroll = next < capacity ? 0 : Math.Min(next - 1, _listItems.Count - capacity);
            }
            _monthWheelDelta = 0;
            _hot = -1;
            _hotDate = DateTime.MinValue;
            Invalidate();
        }

        internal void RefreshAgenda()
        {
            if (!Visible) return;
            if (_pickMode == 3)
            {
                LoadUpcoming();
                int capacity = Math.Max(1, (PickArea().Height - Scale(12)) / Scale(26));
                _listScroll = Math.Min(_listScroll, Math.Max(0, _listItems.Count - capacity));
            }
            ClearDayTip();
            Invalidate();
        }

        private void LoadUpcoming()
        {
            _listFrom = Now().Date;
            _listItems = AgendaView.Upcoming(_listFrom, 14);
        }

        // 年月选择器视觉/测试入口（--picker-demo）：直接进入选月视图
        public void OpenPickerDemo()
        {
            _pickMode = 1;
            _pickYear = _viewMonth.Year;
            _hot = -1;
            Invalidate();
        }

        // 点击选择器格子以外（头部/底部/缝隙）视为放弃选择，收起回月历
        private void PickClick(Point p)
        {
            Rectangle title = PickerTitle();
            if (title.Contains(p))
            {
                int direction = MonthButtonAt(title, p);
                if (direction != 0) StepMonth(direction);
                else DrillTitle(_pickYear);
                return;
            }
            for (int i = 0; i < 12; i++)
            {
                if (!PickCell(i).Contains(p)) continue;
                if (_pickMode == 1)
                {
                    StopAnim();
                    _viewMonth = new DateTime(_pickYear, i + 1, 1);
                    _scrollOffset = 0; // 选定月归位视口顶块
                    _pickMode = 0;
                }
                else
                {
                    int y = PickYear(i);
                    if (y == 0) return;
                    _pickYear = y; _pickMode = 1;
                }
                _hot = -1;
                Invalidate();
                return;
            }
            _pickMode = 0; _hot = -1; Invalidate();
        }

        // 某月块的网格首格（该月 1 号回退到最近周一，周一起始）
        private static DateTime GridStart(DateTime month)
        {
            DateTime first = new DateTime(month.Year, month.Month, 1);
            return first.AddDays(-(((int)first.DayOfWeek + 6) % 7));
        }

        // ---- 多月滚动卡片流几何 ----

        // 固定翻页步长，按实际周数分配网格高度。紧凑屏幕连续滚动仍留足行距。
        private int MinimumMonthHeight() { return 2 * _monthLabelH + _cellH * 6; }
        private int MonthHeight() { return Math.Max(_viewportH, MinimumMonthHeight()); }

        private int ViewportStep() { return MonthHeight() + Scale(12); }

        // 块 k（月份 = _viewMonth.AddMonths(k)）顶部在窗内的 y
        private int BlockTop(int k) { return _viewport.Y + k * ViewportStep() - _scrollOffset; }

        private int MonthOffsetAt(int y)
        {
            return (int)Math.Floor((double)(y - _viewport.Top + _scrollOffset) / ViewportStep());
        }

        private struct MonthBlock
        {
            internal DateTime Month, Start;
            internal int Weeks;
            internal Rectangle Row(int index)
            {
                return Rectangle.FromLTRB(Grid.Left, Grid.Top + index * Grid.Height / Weeks, Grid.Right,
                    Grid.Top + (index + 1) * Grid.Height / Weeks);
            }
            internal Rectangle Title;
            internal Rectangle WeekHeader;
            internal Rectangle Grid;
        }

        private bool TryVisibleMonthBlock(int offset, out MonthBlock block)
        {
            block = new MonthBlock();
            int top = BlockTop(offset);
            int labelHeight = _monthLabelH;
            int gridHeight = MonthHeight() - 2 * labelHeight;
            if (top >= _viewport.Bottom || top + MonthHeight() <= _viewport.Top) return false;
            DateTime month = _viewMonth.AddMonths(offset);
            if (month.Year < 1901 || month.Year > 2100) return false;
            int left = _calX + _pad;
            int width = _cellW * 7;
            block.Month = month;
            block.Start = GridStart(month);
            block.Weeks = ((month.AddMonths(1) - block.Start).Days + 6) / 7;
            block.Title = new Rectangle(left, top, width + _wkCol, labelHeight);
            block.WeekHeader = new Rectangle(left, block.Title.Bottom, width, labelHeight);
            block.Grid = new Rectangle(left + _wkCol, block.WeekHeader.Bottom, width, gridHeight);
            return true;
        }

        private bool TryHitMonthBlock(Point point, out MonthBlock block)
        {
            block = new MonthBlock();
            return _viewport.Contains(point) && TryVisibleMonthBlock(MonthOffsetAt(point.Y), out block)
                && point.Y < block.Grid.Bottom;
        }

        private void ClearScrollHover()
        {
            _hotDate = DateTime.MinValue;
            _hot = -1;
            ClearDayTip();
        }

        // 16ms 动画循环：按月翻页与键盘/卡片的跨月定位共用。
        private void TickAnim()
        {
            if (_animFrom == _animTo) { StopAnim(); return; }
            double t = (DateTime.Now - _animStart).TotalMilliseconds / 140.0;
            if (t >= 1)
            {
                _scrollOffset = _animTo;
                NormalizeScroll();
                StopAnim();
                Invalidate();
                return;
            }
            double ease = 1 - (1 - t) * (1 - t) * (1 - t); // easeOutCubic
            _scrollOffset = _animFrom + (int)Math.Round((_animTo - _animFrom) * ease);
            Invalidate();
        }

        private void StopAnim()
        {
            _anim.Stop();
            _animFrom = _animTo = 0;
        }

        // 把偏移归一到 ±半块 段内：跨过半块就把对应月并入 _viewMonth（视口中线附近的块）。
        // 滚动可停在任意位置（优效日历式，不强制吸附），_viewMonth 始终等于「当前月」
        // （月标题强调色/提示浮层/选月器/GoToday/EnsureMonthVisible 语义稳定）。
        // 用 Round 而非 Floor：滚轮步进是 step/3 整除值，3 格累计 414≠416，Floor 永远差 2px 不归一
        private void NormalizeScroll()
        {
            int step = ViewportStep();
            int n = (int)Math.Round((double)_scrollOffset / step);
            if (n == 0) return;
            DateTime t = _viewMonth.AddMonths(n);
            if (t.Year >= 1901 && t.Year <= 2100)
            {
                _viewMonth = t;
                _scrollOffset -= n * step;
            }
            else
            {
                _scrollOffset = 0; // 顶到农历支持边界（滚轮入口已钳制，正常到不了这里）
            }
        }

        // 让目标月份滚动到视口顶（键盘跨月/卡片跨月/列表跳转联动），动画滑入后归一
        private void EnsureMonthVisible(DateTime month)
        {
            NormalizeScroll(); // 先归一段内偏移，diff 才是准确的块数
            int diff = (month.Year - _viewMonth.Year) * 12 + month.Month - _viewMonth.Month;
            int target = diff * ViewportStep();
            if (target == _scrollOffset)
            {
                StopAnim();
                return;
            }
            _animFrom = _scrollOffset;
            _animTo = target;
            _animStart = DateTime.Now;
            ClearScrollHover();
            _anim.Start();
        }

        // ---- 年月选择视图几何（与 DrawPickCell 的绘制严格一致）----

        // 格子区 = 整个滚动视口（多月卡片流的可见范围；选择器/列表覆盖它）。
        // 窗内坐标含 _calX（详情卡片开着时月历区整体右移，F1）
        private Rectangle PickArea()
        {
            return new Rectangle(_calX + _pad + _wkCol, _viewport.Y, _cellW * 7, _viewportH);
        }

        private Rectangle PickerTitle()
        {
            return new Rectangle(_calX + _pad, _viewport.Top, _calW - 2 * _pad, _monthLabelH);
        }

        // 12 个格子（4 列 × 3 行）：选月视图=1~12月；选年视图=十年区前一年~后一年（两端灰显）
        private Rectangle PickCell(int i)
        {
            Rectangle title = PickerTitle();
            int cw = title.Width / 4, ch = (_viewportH - title.Height) / 3;
            return new Rectangle(title.Left + cw * (i % 4), title.Bottom + ch * (i / 4), cw, ch);
        }

        // 2100 放在 2090 年代的末格，不再翻出只有一个年份的 2100–2109 页。
        private int DecadeStart() { return Math.Min(2090, _pickYear - _pickYear % 10); }

        private int PickYear(int i)
        {
            int year = DecadeStart() - 1 + i;
            return year < 1901 || year > 2100 ? 0 : year;
        }

        private void GoToday()
        {
            SelectDate(Now().Date);
        }

        internal void SelectDate(DateTime date)
        {
            _selected = date.Date;
            if (_cardOpen) _cardDay = _selected;
            _pickMode = 0;
            StopAnim();
            _monthWheelDelta = 0;
            _viewMonth = new DateTime(date.Year, date.Month, 1);
            _scrollOffset = 0;
            Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x000F && _surface != null && !_surface.Fallback && !_closingPanel && P != null && _calW > 0)
            {
                bool separate = _cardOpen && _cardRect.X != _calX;
                _surface.Paint(this, OnPaint, P, Scale(10), new Rectangle(_calX, 0, _calW, ClientSize.Height),
                    separate ? _cardRect : Rectangle.Empty, _cardOpen && !separate ? Rectangle.Empty : ClockBounds(),
                    delegate { UpdateStyles(); ApplyCardLayout(); });
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // DestroyHandle 清理队列时可能嵌套分派 WM_PAINT。此时不再进入绘制路径。
            if (_closingPanel || Disposing || IsDisposed) return;
            base.OnPaint(e);
            if (_closingPanel || Disposing || IsDisposed) return;
            Graphics g = e.Graphics;
            DateTime now = Now();
            if (ClockBounds().Contains(e.ClipRectangle)
                && (!_cardOpen || !_cardRect.IntersectsWith(e.ClipRectangle)))
            {
                DrawTime(g, now);
                return;
            }
            _tools = CalendarToolbar.Visible(Settings.ToolbarOrder, _calW - 2 * _pad, Scale);
            _pinRows.Clear();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = _calW; // 月历区宽度（详情卡片开着时窗体更宽，月历坐标整体平移 _calX）

            // F1：月历与卡片各自画圆角边框，中间是透明缝隙。
            // 注意：TextRenderer(GDI) 不吃 GDI+ 世界变换，所以月历内容一律用
            // "构造矩形时直接 + _calX" 的窗内坐标，不用 TranslateTransform。
            if (!_surface.Painting)
            {
                UiDraw.DrawWindowBorder(g, new Rectangle(_calX, 0, w, ClientSize.Height), Scale(10), P);
                if (_cardOpen && _cardRect.X != _calX)
                    UiDraw.DrawWindowBorder(g, _cardRect, Scale(10), P);
            }

            if (_cardOpen && _cardRect.X == _calX)
            {
                // 小屏共用一块区域，不把月历文字画在详情下方。
                DrawCard(g);
                return;
            }
            DrawHeader(g, now);

            // 中部：mode0 = 月历卡片流，mode1/2 = 年月选择视图，mode3 = 近期日程列表。
            // 选择器/列表覆盖整个视口（矩形均为窗内坐标，含 _calX）
            if (_pickMode == 0)
            {
                _todayCache = now.Date; // 帧级缓存：DrawCell 每格比今天
                // 月历的图形和文字共用视口裁剪，避免滚动时盖住固定的头部和底部。
                GraphicsState paintState = g.Save();
                try
                {
                    g.IntersectClip(_viewport);
                    int last = MonthOffsetAt(_viewport.Bottom - 1);
                    for (int k = MonthOffsetAt(_viewport.Top); k <= last; k++)
                    {
                        MonthBlock block;
                        if (TryVisibleMonthBlock(k, out block)) DrawBlock(g, block);
                    }
                }
                finally { g.Restore(paintState); }
                // 月份提示浮层（优效日历同款）：滚动中/刚停下时提示视口顶块月份，帮助定位
                if (_wheelHint.Enabled && _scrollOffset >= 0)
                {
                    string tip = _viewMonth.ToString("yyyy年M月");
                    Size tsz = TextRenderer.MeasureText(tip, _fSection);
                    int pw = tsz.Width + Scale(30), ph = Scale(32);
                    int px = _viewport.X + (_viewport.Width - pw) / 2, py = _viewport.Top + Scale(10);
                    Color bg = P.Dark ? Color.FromArgb(235, 235, 235) : Color.FromArgb(72, 72, 72);
                    Color fg = P.Dark ? Color.FromArgb(38, 38, 38) : Color.White;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (SolidBrush b = new SolidBrush(bg))
                        FillRounded(g, b, new Rectangle(px, py, pw, ph), ph / 2);
                    TextRenderer.DrawText(g, tip, _fSection, new Rectangle(px, py, pw, ph), fg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }
            else
            {
                DrawPicker(g);
            }

            // 底部操作区
            int fy = _viewport.Bottom + (_footerH - Scale(28)) / 2;
            DrawRule(g, _calX + _pad, _viewport.Bottom + Scale(2), _calW - _pad * 2);
            DrawToolbar(g, fy);

            if (_cardOpen) DrawCard(g); // F1：详情卡片（窗内坐标）
        }

        private Rectangle ClockBounds()
        {
            return new Rectangle(_calX + Scale(20), Scale(10), _calW / 2 - Scale(20), _offDate - Scale(10));
        }

        private void DrawTime(Graphics g, DateTime now)
        {
            DrawLabel(g, now.ToString("HH:mm:ss"), _fTime, ClockBounds(), _cText);
        }

        private void DrawHeader(Graphics g, DateTime now)
        {
            DrawTime(g, now);
            int pad = Scale(20), left = _calX + pad, right = _calX + _calW - pad;
            DateTime date = _cardOpen ? now.Date : _selected.Date;
            string line = date.ToString(date.Year == now.Year ? "M月d日  " : "yyyy年M月d日  ") + WeekFull[(int)date.DayOfWeek];
            int mid = _calX + _calW / 2;
            int h = Scale(27);
            string holiday = HolidayLine(now.Date, HolidayFeed.Data);
            AgendaItem countdown = _cardOpen && _cardDay == now.Date ? AgendaStore.NextCountdown(now.Date) : null;
            string extra = countdown == null ? null : countdown.Date == now.Date ? "今天 " + countdown.Text
                : "距" + countdown.Text + " " + (countdown.Date - now.Date).Days + " 天";
            if (_hasLocal)
            {
                extra = LocalClock.ShortText;
                if (countdown != null) holiday = "倒数日 · " + countdown.Text + " " + (countdown.Date - now.Date).Days + " 天";
            }
            int y = extra == null ? (_headerH - h) / 2 : Scale(17);
            if (!string.IsNullOrEmpty(holiday))
            {
                int width = Math.Min(right - mid, TextRenderer.MeasureText(g, holiday, _fInfo).Width + Scale(16));
                var pill = new Rectangle(right - width, y, width, h);
                using (var b = new SolidBrush(_cSelBg)) FillRounded(g, b, pill, h / 2);
                pill.Inflate(-Scale(5), 0);
                DrawLabel(g, holiday, _fInfo, pill, AccentInk, TextFormatFlags.HorizontalCenter);
            }
            int dateRight = right;
            if (!string.IsNullOrEmpty(extra))
            {
                int extraWidth = Math.Min(right - mid, TextRenderer.MeasureText(g, extra, _fSmall).Width);
                dateRight -= extraWidth + Scale(6);
                DrawLabel(g, extra, _fSmall, new Rectangle(right - extraWidth, _offDate, extraWidth, h), _cSub, TextFormatFlags.Right);
            }
            if (!_cardOpen)
            {
                var info = CalendarData.Get(date);
                if (info.LunarDateText.Length > 0)
                {
                    line += "  ·  ";
                    string full = line + info.LunarDateText;
                    line = TextRenderer.MeasureText(g, full, _fDate).Width <= dateRight - left
                        ? full : line + info.Animal + "年 " + info.LunarFullText;
                }
            }
            DrawLabel(g, line, _fDate, new Rectangle(left, _offDate, dateRight - left, h), _cSub);
            DrawRule(g, left, _headerH, right - left);
        }

        private void DrawPicker(Graphics g)
        {
            if (_pickMode == 3) { DrawAgendaList(g); return; } // N2：近期日程列表
            int start = DecadeStart();
            string label = _pickMode == 1 ? _pickYear + "年" :
                Math.Max(1901, start) + " – " + (start == 2090 ? 2100 : start + 9) + "年";
            DrawMonthTitle(g, PickerTitle(), label, _pickMode == 1 ? "选择年份  ›" : "返回选月  ›");
            for (int i = 0; i < 12; i++) DrawPickCell(g, i);
        }

        // N2：近期日程列表（未来 14 天，滚轮滚动，点条目跳转当天）
        private void DrawAgendaList(Graphics g)
        {
            Rectangle a = PickArea();
            int rowH = Scale(26);
            int top = a.Y + Scale(6);
            if (_listItems.Count == 0)
            {
                Rectangle all = new Rectangle(a.X, a.Y, a.Width, a.Height);
                TextRenderer.DrawText(g, "未来 14 天没有日程", _fWeek, all, _cSub,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            g.SetClip(a);
            DateTime utc = DateTime.UtcNow;
            DateTime now = MainClock.ConvertFromUtc(utc);
            var upcoming = AgendaView.FindNext(_listItems, utc, MainClock.Zone);
            // 日期和倒计时共用一列，按最长倒计时预留宽度，避免每分钟刷新时标题左右跳动。
            int chipWidth = Math.Max(Scale(64), TextRenderer.MeasureText(g, "23小时59分后", _fSmall).Width);
            int textOffset = chipWidth + Scale(8);
            int skip = _listScroll;
            for (int i = skip; i < _listItems.Count; i++)
            {
                int row = i - skip;
                int y = top + row * rowH;
                if (y + rowH > a.Bottom) break;
                AgendaItem it = _listItems[i];
                Rectangle rr = new Rectangle(a.X + Scale(6), y, a.Width - Scale(12), rowH);
                _pinRows[rr] = it;
                if (_contextItem == null ? _hot == 200 + i : SameRow(it, _contextItem))
                    using (SolidBrush b = new SolidBrush(_contextItem == null ? _cHover : _cSelBg))
                        FillRounded(g, b, rr, Scale(4));
                bool today = it.Date == now.Date;
                bool next = upcoming != null && it == upcoming.Item;
                string chip = next ? upcoming.CompactRemaining : today ? "今天" : it.Date == now.Date.AddDays(1) ? "明天"
                    : it.Date.ToString("M/d ") + WeekNames[((int)it.Date.DayOfWeek + 6) % 7];
                TextRenderer.DrawText(g, chip, _fSmall,
                    new Rectangle(rr.X, rr.Y, chipWidth, rowH),
                    it.Countdown ? _cAccent : (today ? _cAccent : _cSub),
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                string rowText = AgendaView.RowText(it);
                int inset = textOffset + DrawSubscriptionDot(g, it, rr.X + textOffset, rr.Y + rowH / 2);
                TextRenderer.DrawText(g, rowText, _fWeek,
                    new Rectangle(rr.X + inset, rr.Y, rr.Width - inset, rowH),
                    AgendaInk(it, now, next),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
            g.ResetClip();
        }

        private Color AgendaInk(AgendaItem item, DateTime now, bool next)
        {
            if (next) return _cAccent;
            int minute = AgendaView.Minute(item);
            if (item.Date == now.Date && minute >= 0 && minute < now.Hour * 60 + now.Minute) return _cSub;
            return item.Countdown ? _cAccent : _cText;
        }

        private int DrawSubscriptionDot(Graphics g, AgendaItem item, int x, int center)
        {
            if (item.SubscriptionColor.IsEmpty) return 0;
            using (var brush = new SolidBrush(item.SubscriptionColor))
                g.FillEllipse(brush, x + Scale(2), center - Scale(3), Scale(6), Scale(6));
            return Scale(11);
        }

        private void DrawPickCell(Graphics g, int i)
        {
            Rectangle r = PickCell(i);
            int year = PickYear(i);
            string text; bool view, now, dim = false;
            if (_pickMode == 1)
            {
                text = (i + 1) + "月";
                view = _viewMonth.Year == _pickYear && _viewMonth.Month == i + 1;
                now = Now().Year == _pickYear && Now().Month == i + 1;
            }
            else
            {
                if (year == 0) return;
                text = year.ToString();
                dim = i == 0 || (i == 11 && year != 2100);
                view = _pickYear == year;
                now = Now().Year == year;
            }
            if (view) // 当前查看的月/年：强调色浅底圆角
                using (SolidBrush b = new SolidBrush(_cSelBg))
                    FillRounded(g, b, r, Scale(8));
            else if (_hot == 10 + i)
                FillHover(g, r);
            Color c = dim ? _cDim : now ? _cAccent : _cText;
            if (_pickMode == 2)
            {
                DateTime start = CalendarData.CnyDate(year);
                var info = CalendarData.Get(start);
                const TextFormatFlags center = TextFormatFlags.HorizontalCenter;
                bool compact = r.Height < Scale(68);
                int h = Scale(compact ? 19 : 23);
                int top = r.Y + (r.Height - h - Scale(compact ? 18 : 38)) / 2;
                DrawLabel(g, text, compact ? _fSection : _fHeading, new Rectangle(r.X, top, r.Width, h), c, center);
                string since = start.ToString("M月d日", CultureInfo.InvariantCulture) + "起";
                Color sub = dim ? _cDim : _cSub;
                if (compact)
                    DrawLabel(g, since + "为" + info.Animal + "年", _fSmall, new Rectangle(r.X, top + h, r.Width, Scale(18)), sub, center);
                else
                {
                    DrawLabel(g, info.LunarYearText, _fInfo, new Rectangle(r.X, top + h, r.Width, Scale(20)), view ? AccentInk : sub, center);
                    DrawLabel(g, since, _fSmall, new Rectangle(r.X, top + h + Scale(20), r.Width, Scale(18)), sub, center);
                }
                return;
            }
            TextRenderer.DrawText(g, text, _fWeek, r, c,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        // 悬停高亮底（圆角矩形）
        private void FillHover(Graphics g, Rectangle r)
        {
            using (SolidBrush b = new SolidBrush(_cHover))
                FillRounded(g, b, r, Scale(6));
        }

        // 标题栏翻页按钮：平时仅 ‹ › 字形，悬停补圆角底（与主流日历一致）
        private void DrawGlyphButton(Graphics g, Rectangle r, string glyph, bool hot)
        {
            if (hot) FillHover(g, r);
            TextRenderer.DrawText(g, glyph, _fWeek, r, _cText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private Rectangle MonthArrow(Rectangle title, int direction)
        {
            return new Rectangle(title.Right - Scale(direction < 0 ? 64 : 32), title.Top, Scale(28), title.Height);
        }

        private int MonthButtonAt(Rectangle title, Point p)
        {
            return MonthArrow(title, -1).Contains(p) ? -1 : MonthArrow(title, 1).Contains(p) ? 1 : 0;
        }

        private bool ShowTodayButton()
        {
            if (_pickMode == 3 || _tools.Contains("today")) return false;
            DateTime now = Now().Date;
            return _pickMode != 0 || _selected.Date != now || _viewMonth.Month != now.Month ||
                _viewMonth.Year != now.Year || _scrollOffset != 0;
        }

        private Rectangle TodayButton(Rectangle title)
        {
            return new Rectangle(title.Right - Scale(118), title.Top, Scale(48), title.Height);
        }

        private bool TodayButtonAt(Point p)
        {
            if (!ShowTodayButton()) return false;
            if (_pickMode != 0) return TodayButton(PickerTitle()).Contains(p);
            MonthBlock block;
            return TryHitMonthBlock(p, out block) && _viewport.Contains(block.Title) && TodayButton(block.Title).Contains(p);
        }

        // 连续滚动可能停在两个月中间，标题完全移出视口时仍能用菜单回到今天。
        private bool NeedsTodayInMenu()
        {
            if (!ShowTodayButton() || _pickMode != 0) return false;
            MonthBlock block;
            for (int k = MonthOffsetAt(_viewport.Top); k <= MonthOffsetAt(_viewport.Bottom - 1); k++)
                if (TryVisibleMonthBlock(k, out block) && _viewport.Contains(block.Title)) return false;
            return true;
        }

        private void DrawMonthTitle(Graphics g, Rectangle title, string label, string detail)
        {
            DrawGlyphButton(g, MonthArrow(title, -1), "‹", _hot == 6);
            DrawGlyphButton(g, MonthArrow(title, 1), "›", _hot == 8);
            if (ShowTodayButton())
            {
                Rectangle today = TodayButton(title);
                if (_hot == 9) FillHover(g, today);
                DrawLabel(g, "今天", _fWeek, today, AccentInk, TextFormatFlags.HorizontalCenter);
            }
            title.X += Scale(6);
            title.Width -= Scale(128);
            DrawLabel(g, label, _fHeading, title, _cText);
            if (string.IsNullOrEmpty(detail)) return;
            int offset = TextRenderer.MeasureText(g, label, _fHeading).Width + Scale(5);
            title.X += offset;
            title.Width -= offset;
            DrawLabel(g, detail, _fInfo, title, _pickMode != 0 ? AccentInk : _cSub);
        }

        private void DrawBlock(Graphics g, MonthBlock block)
        {
            if (_viewport.Contains(block.Title))
            {
                // 翻月并不改变选中日。月份提示只描述可见月，避免与当天的农历年份混淆。
                string detail = CalendarData.MonthYearText(block.Month, false);
                if (block.Month.Year == _selected.Year && block.Month.Month == _selected.Month &&
                    detail == CalendarData.Get(_selected).LunarYearText) detail = "";
                DrawMonthTitle(g, block.Title, block.Month.ToString("yyyy年M月"), detail);
            }
            if (_viewport.Contains(block.WeekHeader))
            {
                for (int col = 0; col < 7; col++)
                {
                    Rectangle cell = new Rectangle(block.Grid.Left + _cellW * col, block.WeekHeader.Top, _cellW, block.WeekHeader.Height);
                    DrawLabel(g, WeekNames[col], _fWeek, cell, col >= 5 ? _cRed : _cSub, TextFormatFlags.HorizontalCenter);
                }
                if (_wkCol > 0)
                    DrawLabel(g, "周", _fWeek, new Rectangle(block.Title.Left, block.WeekHeader.Top,
                        _wkCol, block.WeekHeader.Height), _cSub, TextFormatFlags.HorizontalCenter);
            }

            for (int row = 0; row < block.Weeks; row++)
            {
                Rectangle strip = block.Row(row);
                if (!_viewport.IntersectsWith(strip)) continue;
                DateTime monday = block.Start.AddDays(row * 7);
                if (_wkCol > 0)
                    DrawLabel(g, CalendarData.IsoWeek(monday).ToString(), _fSmall,
                        DayNumberBounds(new Rectangle(block.Title.Left, strip.Top, _wkCol, strip.Height)),
                        _cSub, TextFormatFlags.HorizontalCenter);
                for (int col = 0; col < 7; col++)
                    DrawCell(g, new Rectangle(strip.Left + _cellW * col, strip.Top, _cellW, strip.Height), monday.AddDays(col), block.Month);
            }
        }

        // 周数和公历日期使用同一行，农历和日程点的预留空间不参与数字居中。
        private Rectangle DayNumberBounds(Rectangle cell)
        {
            int top = cell.Top + Math.Max(0, (cell.Height - Scale(58)) / 2);
            return new Rectangle(cell.Left, top + Scale(2), cell.Width, Scale(24));
        }

        // 两行文字及独立的日程点区域。相邻月只显示公历日期。
        private void DrawCell(Graphics g, Rectangle r, DateTime d, DateTime blockMonth)
        {
            bool other = d.Year != blockMonth.Year || d.Month != blockMonth.Month;
            bool today = !other && d == _todayCache;
            // 底色跟随选中和悬停，圆标独立标记今天，两者可以同时显示。
            if (!other && d == _selected)
            {
                using (var b = new SolidBrush(_cSelBg)) FillRounded(g, b, Rectangle.Inflate(r, -2, -2), Scale(7));
            }
            else if (!other && _hotDate == d) FillHover(g, Rectangle.Inflate(r, -2, -2));

            Rectangle number = DayNumberBounds(r);
            int top = number.Top - Scale(2), diameter = number.Height;
            var circle = new Rectangle(r.Left + (r.Width - diameter) / 2, number.Top, diameter, diameter);
            if (today)
            {
                using (var b = new SolidBrush(_cAccent)) g.FillEllipse(b, circle);
                DrawInkCentered(g, d.Day.ToString(), _fDay, circle, Color.White);
            }
            else
                DrawLabel(g, d.Day.ToString(), _fDay, number,
                    other ? _cDim : _cText, TextFormatFlags.HorizontalCenter);
            if (other) return;

            var di = CalendarData.Get(d);
            string caption = di.Festival ?? di.TermName ?? di.LunarText;
            Color ink = di.Festival != null ? _cRed : di.TermName != null ? _cGood : PanelPalette.Blend(_cSub, _cSubLunar, 0.28f);
            DrawLabel(g, caption, _fSmall, new Rectangle(r.X, top + Scale(28), r.Width, Scale(18)), ink, TextFormatFlags.HorizontalCenter);
            if (di.Badge != null)
            {
                bool work = di.Badge == "班";
                // 角标只占右上角，所有日期都给数字和今天的圆标留出同样的间距。
                int right = r.Right;
                int left = Math.Max(right - Scale(17), circle.Right + Math.Max(2, Scale(2)));
                var badge = new Rectangle(left, top, right - left, Scale(17));
                if (!di.WeekendOnly)
                    using (var b = new SolidBrush(work ? _cWorkBg : _cRestBg)) FillRounded(g, b, badge, Scale(4));
                DrawLabel(g, di.DisplayBadge, _fSmall, badge, work ? _cWorkFg : di.WeekendOnly ? _cRestFg : Color.White,
                    TextFormatFlags.HorizontalCenter);
            }

            bool local = AgendaStore.Has(d) || CalDavSubscription.Has(d);
            if (!local && !IcsSubscriptions.Any) return;
            var colors = new List<Color>(3);
            if (local) colors.Add(_cDot);
            if (IcsSubscriptions.Any) colors.AddRange(IcsSubscriptions.Marks(d).Distinct().Take(3 - colors.Count));
            int size = Math.Max(3, Scale(5)), gap = Scale(3);
            int x = r.X + (r.Width - colors.Count * size - (colors.Count - 1) * gap) / 2;
            foreach (Color color in colors)
            {
                using (var b = new SolidBrush(color)) g.FillEllipse(b, x, top + Scale(49), size, size);
                x += size + gap;
            }
        }

        // 依据整行度量，单个数字会向左上偏 1~3px；这里用 GDI+ 实测墨水宽高后定位）
        private void DrawInkCentered(Graphics g, string s, Font f, Rectangle rect, Color color)
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
            {
                SizeF sz = g.MeasureString(s, f, rect.Size, sf);
                float x = rect.X + (rect.Width - sz.Width) / 2f;
                float y = rect.Y + (rect.Height - sz.Height) / 2f;
                using (SolidBrush b = new SolidBrush(color))
                    g.DrawString(s, f, b, x, y, sf);
            }
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.SystemDefault;
        }

        private void DrawMiniButton(Graphics g, Rectangle r, string text, bool hot)
        {
            if (hot) FillHover(g, r);
            TextRenderer.DrawText(g, text, _fFoot, r, _cText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private static void FillRounded(Graphics graphics, Brush brush, Rectangle bounds, int radius)
        {
            using (GraphicsPath path = RoundedPath(bounds, radius))
                graphics.FillPath(brush, path);
        }

        private static GraphicsPath RoundedPath(Rectangle r, int rad)
        {
            return UiDraw.RoundedPath(r, rad); // 公共实现（UiDraw）
        }

        protected override void Dispose(bool disposing)
        {
            if (!disposing) { base.Dispose(false); return; }
            if (_closingPanel) return;
            _closingPanel = true;
            _timer.Stop();
            _wheelHint.Stop();
            _anim.Stop();
            try
            {
                if (_editor != null && !_editor.IsDisposed) _editor.Dispose();
                // 窗口仍然可接收消息时，字体和提示对象必须保持有效。
                base.Dispose(true);
            }
            finally
            {
                _surface.Dispose();
                _timer.Dispose();
                _wheelHint.Dispose();
                _anim.Dispose();
                if (_tipPanel != null) _tipPanel.Dispose();
                DisposePanelFonts();
            }
        }

        private void DisposePanelFonts()
        {
            foreach (Font f in new[] { _fTime, _fDate, _fInfo, _fWeek, _fDay, _fSmall, _fFoot, _fHeading, _fCardDate, _fSection })
                if (f != null) f.Dispose();
        }
    }
}
