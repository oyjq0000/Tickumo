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

    internal sealed class CalendarPanel : Form
    {
        private static readonly string[] WeekNames = { "一", "二", "三", "四", "五", "六", "日" };
        private static readonly string[] WeekFull = { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" };
        internal const float DayFontPoints = 10.5F, LunarFontPoints = 8.5F;

        private readonly bool _fontPreview;
        private readonly float _dpiScale;
        private DateTime _selected;   // 头部展示的日期
        private DateTime _viewMonth;  // 视口顶块对应的月份（吸附完成后与滚动零偏移对齐）
        private readonly Timer _timer = new Timer();
        private long _lastSecond = -1, _lastMinute = -1;
        private CalendarData.DayInfo _lastDayInfo;
        private float _s = 1f;
        private int _pad, _headerH, _titleH, _cellH, _cellW, _footerH;
        private int _offDate, _offInfo; // 头部日期行/农历行距头部顶端的物理偏移（按字体行高算得）
        private Font _fTime, _fDate, _fInfo, _fWeek, _fDay, _fSmall, _fFoot;
        private Font _fIcon;                     // Segoe 图标字体（添加/编辑日程小图标），可能为 null
        private Font _fSection;                  // 小节标题粗体（日程/黄历 + 宜/忌标签）
        private Rectangle _btnToday, _btnAgenda;
        private Rectangle _viewport;             // 滚动视口（月块卡片流区域，mode0 的可见范围）
        private const TextFormatFlags MonthTextClip = TextFormatFlags.PreserveGraphicsClipping;
        private const int WheelDeltaPerDetent = 120;
        private int _viewportH;                  // 视口高（构造时按可用空间定）
        private int _pickMode;      // 中部层级：0=月块卡片流 1=选月 2=选年（十年区）3=近期日程列表
        private int _pickYear;      // 选月/选年视图浏览的年份
        private int _scrollOffset;               // 滚动像素偏移（块 k 顶部 y = k*STEP - offset；吸附后归零）
        private int _monthWheelDelta;            // 高精度滚轮未满一格的位移
        private int _hot = -1;      // 悬停：-1 无 4=回到今天 5=近期日程 10+i=选择器格子 200+i=列表行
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
        private int _listScroll;             // 列表滚过的行数
        private bool _hasLocal;              // 头部本机时间（F2，本机时区≠主时区才有，画在大时间右侧）
        private int _calW;                   // 月历区宽度（卡片开合前的面板宽）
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
            _cDimSub, _cSubLunar, _cSelBg, _cHover, _cBtnBg, _cBtnHot,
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
            _cBtnBg = P.BtnBg; _cBtnHot = P.BtnHot; _cBorder = P.Border; _cDot = P.Dot;
            _cRestBg = P.RestBg; _cRestFg = P.RestFg; _cWorkBg = P.WorkBg; _cWorkFg = P.WorkFg;

            _hasLocal = LocalClock.Enabled; // F2：本机时间画在头部大时间右侧（时区不同才显示）

            DateTime now = Now();
            _selected = now.Date;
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
            // 开合只切换透明分区（Region），不改窗口位置/大小——反复 resize/移动
            // 正是此前"单击日期闪烁"的根源（卡片区域反复露底/覆盖）。
            // 关闭时卡片区不在 Region 内：不可见、鼠标点击穿透。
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
            _viewport = new Rectangle(_calX, _pad + _headerH + _titleH, _calW, _viewportH);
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

                // 头部按实测行高排版，日期格给四个汉字预留足够宽度。
                _offDate = Scale(12) + TextRenderer.MeasureText("00:00:00", _fTime).Height + Scale(4);
                _offInfo = _offDate + TextRenderer.MeasureText("2026年11月4日 星期三", _fDate).Height + Scale(2);
                _headerH = _offInfo + TextRenderer.MeasureText("农历 九月廿六", _fInfo).Height + Scale(6);
                _pad = Scale(14);
                _titleH = Scale(32);
                _cellH = Scale(60);
                _cellW = Math.Max(Scale(58), TextRenderer.MeasureText("闰十一月", _fSmall).Width);
                _footerH = Scale(40);
                _wkCol = Settings.ShowWeekNumbers ? Scale(30) : 0;
                _calW = _pad * 2 + _wkCol + _cellW * 7;

                int margin = Scale(16);
                int reservedHeight = _pad + _headerH + _titleH + _footerH + Scale(8);
                // 按月翻页时保留完整月份，连续滚动时可使用较短的视口。
                int minimumViewport = Settings.CalendarWheelByMonth ? MonthHeight() : Scale(160);
                float fit = Math.Min((float)workingArea.Width / (_calW + margin),
                    (float)workingArea.Height / (reservedHeight + minimumViewport + margin));
                if (fit >= 1f || fontScale <= minimumScale)
                {
                    _viewportH = Math.Max(1, Math.Min(Scale(452), workingArea.Height - margin - reservedHeight));
                    if (!_fontPreview) _fIcon = MakeIconFont(10F * fontScale);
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

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (IsDisposed || Disposing) return;
            if (Visible)
            {
                Invalidate();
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
            _timer.Stop();
            if (!Visible) return;
            DateTime now = Now();
            long second = now.Ticks / TimeSpan.TicksPerSecond;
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

        protected override bool ShowWithoutActivation { get { return _fontPreview; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80;  // WS_EX_TOOLWINDOW
                if (_fontPreview) cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                cp.ClassStyle |= 0x20000;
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
                if (_cardOpen) { CloseCard(); return; }              // 先收详情卡片（F1）
                if (_pickMode != 0) { _pickMode = 0; Invalidate(); } // 再收起年月选择器，最后关面板
                else Close();
                return;
            }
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
                case Keys.T: GoToday(); return;
                case Keys.Enter:
                    if (_pickMode == 0 && !_cardOpen) OpenCard(_selected);
                    return;
                default: return;
            }
            DateTime t = _selected.AddDays(dx + dy * 7);
            if (t.Year < 1901 || t.Year > 2100) return;
            _selected = t;
            if (t.Year != _viewMonth.Year || t.Month != _viewMonth.Month)
                EnsureMonthVisible(new DateTime(t.Year, t.Month, 1)); // 视口滚动跟随，不再跳页
            if (_cardOpen) _cardDay = t; // 卡片开着时跟随移动（Esc 逐级收起行为不变）
            Invalidate();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (_fontPreview || _editOpen) return;
            Close();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (_fontPreview || e.Button != MouseButtons.Left) return;
            Point pRaw = e.Location;
            if (_cardOpen && _cardRect.Contains(pRaw)) { CardClick(pRaw); return; } // F1：卡片内点击
            Point p = pRaw; // 月历矩形全部为窗内坐标（含 _calX），命中无需再平移
            if (_btnAgenda.Contains(p)) { ToggleList(); return; } // N2：近期日程
            if (_btnToday.Contains(p)) { GoToday(); return; }
            if (_pickMode == 3)
            {
                // 列表：点条目跳转那天；点空白收起
                Rectangle a = PickArea();
                int row = (p.Y - a.Y - Scale(6)) / Scale(26);
                int idx = row + _listScroll;
                if (row >= 0 && idx >= 0 && idx < _listItems.Count &&
                    p.X >= a.X && p.X <= a.Right && a.Y + Scale(6) + row * Scale(26) + Scale(26) <= a.Bottom + Scale(26))
                {
                    DateTime d = _listItems[idx].Date;
                    StopAnim();
                    _viewMonth = new DateTime(d.Year, d.Month, 1);
                    _scrollOffset = 0; // 跳转月归位视口顶块
                    _selected = d;
                    _pickMode = 0;
                }
                else _pickMode = 0;
                _hot = -1;
                Invalidate();
                return;
            }
            if (_pickMode != 0) { PickClick(p); return; }

            // 月块卡片流：先查块月标题（下钻），再查块内日格
            MonthBlock block;
            if (TryHitMonthBlock(p, out block) && _viewport.Contains(block.Title) && block.Title.Contains(p))
            {
                DrillTitle(block.Month.Year);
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
                Rectangle dragZone = new Rectangle(_calX, 0, _calW, _pad + _headerH);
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
            int row = (p.Y - block.Grid.Top) / _cellH;
            int col = (p.X - block.Grid.Left) / _cellW;
            d = GridStart(block.Month).AddDays(row * 7 + col);
            return true;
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
                    : _btnCardClose.Contains(pRaw) ? 3 : _btnCardEdit.Contains(pRaw) ? 4 : 0;
                if (hotCard != _cardHot) { _cardHot = hotCard; Invalidate(); }
                ClearDayTip();
                Cursor = hotCard > 0 ? Cursors.Hand : Cursors.Default;
                return;
            }
            if (_cardHot != 0) { _cardHot = 0; Invalidate(); }
            int hot = HitHot(pRaw); // 月历矩形为窗内坐标（含 _calX），直接命中
            if (hot != _hot) { _hot = hot; Invalidate(); }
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

        // 日格悬停提示（N4 扩展）：日期 + 角标原因（节日名）+ 当天日程
        // 仅在有日程或角标原因不是"周末"时显示，避免每个周末都冒提示
        private void UpdateDayTip(DateTime d)
        {
            if (d == _tipDay) return;
            _tipDay = d;
            CalendarData.DayInfo di = CalendarData.Get(d);
            string reason = CalendarData.BadgeReason(d, di.Badge, di.Festival);
            List<string> agenda = AgendaStore.For(d);
            foreach (AgendaItem item in CalDavSubscription.On(d).Concat(IcsSubscriptions.On(d)))
                agenda.Add((item.Time == null ? "" : item.Time + " ") + item.Text);
            if (agenda.Count == 0 && (reason == null || reason == "周末"))
            {
                _tipPanel.SetToolTip(this, "");
                return;
            }
            List<string> lines = new List<string>();
            lines.Add(d.ToString("M月d日 ") + WeekNames[((int)d.DayOfWeek + 6) % 7]);
            if (reason != null) lines.Add(reason + (di.Badge == "班" ? "（补班）" : "（休）"));
            foreach (string t in agenda) lines.Add("· " + t);
            _tipPanel.SetToolTip(this, string.Join("\n", lines.ToArray()));
        }

        private void ClearDayTip()
        {
            if (_tipDay == DateTime.MinValue) return;
            _tipDay = DateTime.MinValue;
            _tipPanel.SetToolTip(this, "");
        }

        // B4：双击某天打开日程编辑窗（--agenda-demo 测试入口也会调用）
        public void OpenAgenda(DateTime d)
        {
            if (_editor != null && !_editor.IsDisposed) { _editor.Activate(); return; }
            _editOpen = true;
            ClearDayTip();
            _editor = new AgendaEditor(this, d);
            _editor.Show();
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
        public void OpenCard(DateTime d)
        {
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
            _cardHot = 0;
            ApplyCardLayout();
        }

        // 卡片开合：只切换透明分区（Region）。窗口位置/大小自创建起永不变
        // （构造器已常驻预留卡片区），反复 resize/移动造成的露底闪烁随之根除。
        // 关闭时卡片区不在 Region 内：不可见、点击穿透。
        private void ApplyCardLayout()
        {
            int h = ClientSize.Height;
            using (GraphicsPath p1 = RoundedPath(new Rectangle(_calX, 0, _calW - 1, h - 1), Scale(10)))
            using (GraphicsPath p2 = _cardOpen
                ? RoundedPath(new Rectangle(_cardRect.X, _cardRect.Y, _cardRect.Width - 1, h - 1), Scale(10))
                : null)
            {
                Region r = new Region(p1);
                if (p2 != null) r.Union(p2);
                Region old = Region;
                Region = r;
                if (old != null) old.Dispose();
            }
            Invalidate();
        }

        private void CardClick(Point p)
        {
            if (_btnCardClose.Contains(p)) { CloseCard(); return; }
            if (_btnCardPrev.Contains(p)) { StepCard(-1); return; }
            if (_btnCardNext.Contains(p)) { StepCard(1); return; }
            if (_btnCardEdit.Contains(p)) { OpenAgenda(_cardDay); return; }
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
        private string HolidayLine(DateTime d)
        {
            Dictionary<DateTime, string> feed = HolidayFeed.Data;
            if (feed != null && feed.ContainsKey(d) && feed[d] == "休")
            {
                DateTime start = d, end = d;
                while (feed.ContainsKey(start.AddDays(-1)) && feed[start.AddDays(-1)] == "休")
                    start = start.AddDays(-1);
                while (feed.ContainsKey(end.AddDays(1)) && feed[end.AddDays(1)] == "休")
                    end = end.AddDays(1);
                int total = (int)(end - start).TotalDays + 1;
                int nth = (int)(d - start).TotalDays + 1;
                CalendarData.DayInfo si = CalendarData.Get(start);
                string name = CalendarData.BadgeReason(start, "休", si.Festival) ?? "假期";
                return name + " 第" + nth + "天 / 共" + total + "天";
            }
            DateTime hd; string hn;
            if (CalendarData.NextFestival(d, out hd, out hn))
            {
                int cd = (int)(hd - d).TotalDays;
                return cd == 0 ? "今天 " + hn : "距 " + hn + " 还有 " + cd + " 天";
            }
            return null;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_fontPreview) return;
            if (_hot != -1) { _hot = -1; Invalidate(); }
            if (_hotDate != DateTime.MinValue) { _hotDate = DateTime.MinValue; Invalidate(); }
            if (_cardHot != 0) { _cardHot = 0; Invalidate(); }
            ClearDayTip();
            Cursor = Cursors.Default;
        }

        // 按钮 / 选择器格子 / 列表行 的悬停命中（驱动手型光标与高亮）；日格悬停走 _hotDate（HitDayCell）
        private int HitHot(Point p)
        {
            if (_btnToday.Contains(p)) return 4;
            if (_btnAgenda.Contains(p)) return 5;
            if (_pickMode == 3)
            {
                Rectangle a = PickArea();
                int row = (p.Y - a.Y - Scale(6)) / Scale(26);
                int idx = row + _listScroll;
                if (row >= 0 && idx >= 0 && idx < _listItems.Count && p.X >= a.X && p.X <= a.Right)
                    return 200 + idx;
                return -1;
            }
            if (_pickMode == 0) return -1;
            for (int i = 0; i < 12; i++)
                if (PickCell(i).Contains(p)) return 10 + i;
            return -1;
        }

        // 滚轮：月块流按像素滚动（250ms 无操作吸附月界）；选月视图翻年；选年视图翻十年；列表滚动（下滚=向后）
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_fontPreview || e.Delta == 0) return;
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
                int y = _pickYear + dir * (_pickMode == 2 ? 10 : 1);
                if (y < 1901 || y > 2100) return;
                _pickYear = y;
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
                _listScroll = 0;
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
            DateTime from = Now().Date;
            _listItems = AgendaStore.Upcoming(from, 14);
            if (!Settings.CalDav.HasSubscription && !Settings.CalDav.Writes && !IcsSubscriptions.Any) return;
            for (int i = 0; i < 14; i++)
            {
                _listItems.AddRange(CalDavSubscription.On(from.AddDays(i)));
                _listItems.AddRange(IcsSubscriptions.On(from.AddDays(i)));
            }
            // Preserve the original file order for same-day local rows.
            for (int i = 0; i < _listItems.Count; i++) _listItems[i].Seq = i;
            _listItems.Sort(delegate(AgendaItem a, AgendaItem b)
            {
                int day = a.Date.CompareTo(b.Date);
                return day != 0 ? day : a.Seq.CompareTo(b.Seq);
            });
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
                    int y = DecadeStart() - 1 + i;
                    if (y < 1901 || y > 2100) return; // 农历支持范围外不响应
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

        // 单块步进：月标题行 + 周头行 + 6 行网格 + 块间间隔（与 DrawBlock 的布局严格一致）
        private int MonthHeight() { return 2 * Scale(22) + _cellH * 6; }

        private int ViewportStep() { return MonthHeight() + Scale(12); }

        // 块 k（月份 = _viewMonth.AddMonths(k)）顶部在窗内的 y
        private int BlockTop(int k) { return _viewport.Y + k * ViewportStep() - _scrollOffset; }

        private int MonthOffsetAt(int y)
        {
            return (int)Math.Floor((double)(y - _viewport.Top + _scrollOffset) / ViewportStep());
        }

        private struct MonthBlock
        {
            internal DateTime Month;
            internal Rectangle Title;
            internal Rectangle WeekHeader;
            internal Rectangle Grid;
        }

        private bool TryVisibleMonthBlock(int offset, out MonthBlock block)
        {
            block = new MonthBlock();
            int top = BlockTop(offset);
            int labelHeight = Scale(22);
            int gridHeight = _cellH * 6;
            if (top >= _viewport.Bottom || top + MonthHeight() <= _viewport.Top) return false;
            DateTime month = _viewMonth.AddMonths(offset);
            if (month.Year < 1901 || month.Year > 2100) return false;
            int left = _calX + _pad;
            int width = _cellW * 7;
            block.Month = month;
            block.Title = new Rectangle(left, top, width, labelHeight);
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

        // 12 个格子（4 列 × 3 行）：选月视图=1~12月；选年视图=十年区前一年~后一年（两端灰显）
        private Rectangle PickCell(int i)
        {
            Rectangle a = PickArea();
            int cw = a.Width / 4, ch = a.Height / 3;
            return new Rectangle(a.X + cw * (i % 4), a.Y + ch * (i / 4), cw, ch);
        }

        private int DecadeStart() { return _pickYear - _pickYear % 10; }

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

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            DateTime now = Now();
            if (ClockBounds().Contains(e.ClipRectangle)
                && (!_cardOpen || !_cardRect.IntersectsWith(e.ClipRectangle)))
            {
                DrawTime(g, now);
                return;
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = _calW; // 月历区宽度（详情卡片开着时窗体更宽，月历坐标整体平移 _calX）

            // F1：月历与卡片各自画圆角边框，中间是透明缝隙（Region 已抠空）。
            // 注意：TextRenderer(GDI) 不吃 GDI+ 世界变换，所以月历内容一律用
            // "构造矩形时直接 + _calX" 的窗内坐标，不用 TranslateTransform。
            using (Pen pen = new Pen(P.Border))
            using (GraphicsPath panel = RoundedPath(new Rectangle(_calX, 0, w - 1, ClientSize.Height - 1), Scale(10)))
            {
                g.DrawPath(pen, panel);
                if (_cardOpen)
                    using (GraphicsPath card = RoundedPath(
                        new Rectangle(_cardRect.X, _cardRect.Y, _cardRect.Width - 1, ClientSize.Height - 1), Scale(10)))
                        g.DrawPath(pen, card);
            }

            // 头部：中国时间（右侧附本机时间，F2）+ 选中日期 + 农历干支（行距按字体行高排布）
            CalendarData.DayInfo di = CalendarData.Get(_selected);
            int x = _calX + _pad, y = _pad;
            DrawTime(g, now);
            string dateLine = _selected.ToString("yyyy年M月d日 ") + WeekFull[(int)_selected.DayOfWeek]
                + (_selected == now.Date ? "　今天" : "");
            TextRenderer.DrawText(g, dateLine, _fDate, new Point(x, y + _offDate), _cText);
            string infoLine = "农历 " + di.LunarFullText + " · " + di.GanZhiYear + di.Animal + "年 · "
                + di.GanZhiMonth + "月 · " + di.GanZhiDay + "日";
            if (_selected == now.Date)
            {
                string hp = Almanac.HourPillar(di.GanZhiDay, now.Hour); // 查看今天时附当前时柱
                if (hp != null) infoLine += " · " + hp + "时";
            }
            if (di.Badge != null) infoLine += "　" + di.Badge;
            TextRenderer.DrawText(g, infoLine, _fInfo, new Point(x, y + _offInfo), _cSub);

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

            // 底部：近期日程（N2） + 回到今天
            int fy = _viewport.Bottom + Scale(6);
            _btnAgenda = new Rectangle(_calX + _pad, fy, Scale(84), Scale(28));
            _btnToday = new Rectangle(_calX + w - _pad - Scale(80), fy, Scale(80), Scale(28));
            DrawMiniButton(g, _btnAgenda, "近期日程", _hot == 5);
            DrawMiniButton(g, _btnToday, "回到今天", _hot == 4);

            if (_cardOpen) DrawCard(g); // F1：详情卡片（窗内坐标）
        }

        private Rectangle ClockBounds()
        {
            return Rectangle.FromLTRB(_calX + _pad, _pad + Scale(10),
                _calX + _calW - _pad, _pad + _offDate);
        }

        private void DrawTime(Graphics g, DateTime now)
        {
            int x = _calX + _pad, y = _pad + Scale(12);
            string timeText = now.ToString("HH:mm:ss");
            TextRenderer.DrawText(g, timeText, _fTime, new Point(x, y), _cText);
            if (!_hasLocal) return;
            // 本机时间贴在大时间右下角（底部基线对齐）。
            Size timeSize = TextRenderer.MeasureText(timeText, _fTime);
            string localText = LocalClock.ShortText;
            Size localSize = TextRenderer.MeasureText(localText, _fInfo);
            TextRenderer.DrawText(g, localText, _fInfo,
                new Point(x + timeSize.Width + Scale(10), y + timeSize.Height - localSize.Height - Scale(1)), _cSubLunar);
        }

        // F1：日期详情卡片主体。头部已有 时间/日期/农历干支，卡片不重复，内容：
        // 大字日期、节日/节气、休班原因、假期区间/倒计时、当天日程（可编辑）、
        // 黄历（宜忌/冲煞/纳音/建星/值神）、年度进度（第几周/第几天/进度%）
        private void DrawCard(Graphics g)
        {
            DateTime d = _cardDay;
            CalendarData.DayInfo di = CalendarData.Get(d);
            int x = _cardRect.X, cw = _cardRect.Width;
            int pad = Scale(14);
            int rx = x + pad, rw = cw - pad * 2;
            int y = _cardRect.Y + pad;
            // 溢出保护：日程/宜忌折行叠加时内容可能超过卡片高度（窗体全高），
            // 裁剪到卡片矩形内，避免画到月历区/透明缝隙上
            g.SetClip(_cardRect);

            // 右上角：‹ › ×（逐日翻看 / 关闭）
            _btnCardClose = new Rectangle(x + cw - Scale(26), _cardRect.Y + Scale(4), Scale(22), Scale(22));
            _btnCardNext = new Rectangle(_btnCardClose.Left - Scale(26), _btnCardClose.Y, Scale(22), Scale(22));
            _btnCardPrev = new Rectangle(_btnCardNext.Left - Scale(26), _btnCardClose.Y, Scale(22), Scale(22));
            DrawGlyphButton(g, _btnCardPrev, "‹", _cardHot == 1);
            DrawGlyphButton(g, _btnCardNext, "›", _cardHot == 2);
            DrawGlyphButton(g, _btnCardClose, "×", _cardHot == 3);

            // 大字日期（日 + 月 + 星期）；查看今天时大数字用强调色，与其他日期区分
            // 注：雅黑 10.5pt 行高≈18.5px，旧矩形高 18/16px 会把 CJK 最底一笔裁掉（"三"变"二"），已加高矩形
            y += Scale(4);
            bool cardToday = d.Date == Now().Date;
            TextRenderer.DrawText(g, d.Day.ToString(), _fTime, new Rectangle(rx, y, Scale(52), Scale(38)),
                cardToday ? _cAccent : _cText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, d.ToString("M月"), _fDate,
                new Rectangle(rx + Scale(58), y + Scale(3), rw - Scale(58), Scale(19)),
                _cText, TextFormatFlags.Left | TextFormatFlags.Top);
            TextRenderer.DrawText(g, WeekFull[(int)d.DayOfWeek], _fDate,
                new Rectangle(rx + Scale(58), y + Scale(23), rw - Scale(58), Scale(21)),
                _cSub, TextFormatFlags.Left | TextFormatFlags.Top);
            y += Scale(46);

            // 农历 + 生肖年 + 月相
            TextRenderer.DrawText(g, "农历 " + di.LunarFullText + " · " + di.GanZhiYear + di.Animal + "年 · " + CalendarData.MoonPhase(d), _fInfo,
                new Rectangle(rx, y, rw, Scale(16)), _cSub,
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            y += Scale(21);

            // 节日 / 节气
            if (di.Festival != null || di.TermName != null)
            {
                bool isFest = di.Festival != null;
                TextRenderer.DrawText(g, isFest ? di.Festival : di.TermName, _fInfo,
                    new Rectangle(rx, y, rw, Scale(16)), isFest ? _cRed : _cBlue,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                y += Scale(21);
            }

            // 应季：数九/三伏（冬夏）或七十二候物候（全年）
            string season = CalendarData.SanFu(d) ?? CalendarData.ShuJiu(d);
            string hou = CalendarData.Hou(d);
            string seasonal = season != null ? (hou != null ? season + " · " + hou : season)
                : hou != null ? "物候 · " + hou : null;
            if (seasonal != null)
            {
                TextRenderer.DrawText(g, seasonal, _fInfo,
                    new Rectangle(rx, y, rw, Scale(16)), _cBlue,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                y += Scale(21);
            }

            // 休/班原因（"周末"这类日常角标不占行）
            string reason = CalendarData.BadgeReason(d, di.Badge, di.Festival);
            if (reason != null && reason != "周末")
            {
                bool work = di.Badge == "班";
                TextRenderer.DrawText(g, reason + (work ? "（补班）" : "（休）"), _fInfo,
                    new Rectangle(rx, y, rw, Scale(16)), work ? _cWorkFg : _cRestFg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                y += Scale(21);
            }

            // 假期区间 / 倒计时：胶囊徽章（强调色浅底），头部信息区与正文区的视觉分界
            string hol = HolidayLine(d);
            if (hol != null)
            {
                y += DrawPill(g, hol, y, rx, rw, _cAccent);
            }

            // 倒数日胶囊（最近一个未到的倒数日；仅查看今天时显示，避免污染逐日翻看）
            if (cardToday)
            {
                AgendaItem cd = AgendaStore.NextCountdown(Now().Date);
                if (cd != null)
                {
                    int n = (int)(cd.Date - Now().Date).TotalDays;
                    y += DrawPill(g, n == 0 ? "今天 " + cd.Text : "距 " + cd.Text + " 还有 " + n + " 天",
                        y, rx, rw, _cAccent);
                }
            }

            DrawSep(g, rx, y, rw);
            y += Scale(11);

            // 当天日程（最多 6 行，超出折叠）
            y += DrawSectionTitle(g, "日程", y, rx, rw);
            List<AgendaItem> items = AgendaStore.On(d);
            bool emptyAgenda = items.Count == 0;
            items.AddRange(CalDavSubscription.On(d));
            items.AddRange(IcsSubscriptions.On(d));
            if (items.Count == 0)
            {
                TextRenderer.DrawText(g, "暂无日程，点下方按钮添加", _fSmall,
                    new Rectangle(rx, y, rw, Scale(15)), _cSubLunar,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                y += Scale(21);
            }
            else
            {
                int shown = 0;
                foreach (AgendaItem it in items)
                {
                    if (shown >= 6)
                    {
                        TextRenderer.DrawText(g, "… 共 " + items.Count + " 项", _fSmall,
                            new Rectangle(rx, y, rw, Scale(15)), _cSub,
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                        y += Scale(20);
                        break;
                    }
                    string row = (it.Time != null ? it.Time + " " : "") + it.Text;
                    int offset = DrawSubscriptionDot(g, it, rx, y + Scale(9));
                    TextRenderer.DrawText(g, (offset == 0 ? "· " : "") + row, _fWeek,
                        new Rectangle(rx + offset, y, rw - offset, Scale(18)), _cText,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    y += Scale(22);
                    shown++;
                }
            }
            // 添加/编辑日程：轻量"图标+文字"链接式按钮（悬停补圆角底），替代笨重的灰底块
            string btnText = emptyAgenda ? "添加日程" : "编辑日程";
            string btnGlyph = emptyAgenda ? "\uE710" : "\uE70F";   // MDL2：加号 / 铅笔
            Size btnTsz = TextRenderer.MeasureText(g, btnText, _fInfo);
            int btnH = Scale(24), glyphW = Scale(16), btnPad = Scale(7);
            _btnCardEdit = new Rectangle(rx, y, btnPad + glyphW + Scale(3) + btnTsz.Width + btnPad, btnH);
            if (_cardHot == 4) FillHover(g, _btnCardEdit);
            if (_fIcon != null)
                TextRenderer.DrawText(g, btnGlyph, _fIcon,
                    new Rectangle(rx + btnPad, y, glyphW, btnH), _cAccent,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            else
                TextRenderer.DrawText(g, "+", _fWeek,
                    new Rectangle(rx + btnPad, y, glyphW, btnH), _cAccent,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, btnText, _fInfo,
                new Rectangle(rx + btnPad + glyphW + Scale(3), y, btnTsz.Width, btnH), _cAccent,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            y += Scale(34);
            DrawSep(g, rx, y, rw);
            y += Scale(11);

            // 黄历
            y += DrawSectionTitle(g, "黄历", y, rx, rw);
            string officer = Almanac.Officer(di.GanZhiDay, di.GanZhiMonth);
            y += DrawAlmanacRow(g, "宜", PanelPalette.Blend(P.Back, P.Good, 0.12f), _cGood,
                Almanac.Yi(officer), y, rx, rw);
            y += DrawAlmanacRow(g, "忌", PanelPalette.Blend(P.Back, P.Red, 0.09f), _cRed,
                Almanac.Ji(officer), y, rx, rw);
            TextRenderer.DrawText(g, Almanac.ChongSha(di.GanZhiDay) + " · " + CalendarData.Xiu(d), _fInfo,
                new Rectangle(rx, y, rw, Scale(16)), _cSub,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            y += Scale(21);
            bool yellow;
            string zs = Almanac.ZhiShen(di.GanZhiDay, di.GanZhiMonth, out yellow);
            TextRenderer.DrawText(g, Almanac.Nayin(di.GanZhiDay) + " · " + officer + "日 · " + zs + (yellow ? "（黄道）" : "（黑道）"),
                _fInfo, new Rectangle(rx, y, rw, Scale(16)), _cSub,
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            y += Scale(21);
            // 吉神方位 + 彭祖百忌（F5）
            string xi = Almanac.XiShen(di.GanZhiDay), cai = Almanac.CaiShen(di.GanZhiDay), pz = Almanac.PengZu(di.GanZhiDay);
            if (xi != null && cai != null)
            {
                TextRenderer.DrawText(g, "喜神 " + xi + " · 财神 " + cai, _fInfo,
                    new Rectangle(rx, y, rw, Scale(16)), _cSub,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
                y += Scale(21);
            }
            if (pz != null)
            {
                TextRenderer.DrawText(g, "百忌 " + pz, _fInfo,
                    new Rectangle(rx, y, rw, Scale(16)), _cSubLunar,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
                y += Scale(21);
            }

            // 每日一言（古典名句，按日期轮换；长句折两行）
            string quote = CalendarData.DailyQuote(d);
            if (quote != null)
            {
                bool qWrap = TextRenderer.MeasureText(g, quote, _fInfo).Width > rw;
                TextRenderer.DrawText(g, quote, _fInfo,
                    new Rectangle(rx, y, rw, qWrap ? Scale(34) : Scale(16)), _cSubLunar,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
                y += qWrap ? Scale(38) : Scale(21);
            }
            DrawSep(g, rx, y, rw);
            y += Scale(11);

            // 底部进度区：内嵌浅色圆角底，把年度/今日两条进度聚合成独立信息区
            // （溢出保护：内容极端拥挤时宁可整块不画，也不画出卡片下沿）
            if (y > ClientSize.Height - Scale(96)) return;
            Rectangle foot = new Rectangle(rx - Scale(7), y - Scale(6), rw + Scale(14), cardToday ? Scale(78) : Scale(40));
            using (SolidBrush b = new SolidBrush(PanelPalette.Blend(P.Back, P.Text, 0.05f)))
                FillRounded(g, b, foot, Scale(8));
            y += Scale(5);

            // 年度进度（左：周/天，右：百分比，下：细进度条——优效日历同款信息，避免长文案被省略号截断）
            int daysInYear = DateTime.IsLeapYear(d.Year) ? 366 : 365;
            int pct = (int)Math.Round(d.DayOfYear * 100.0 / daysInYear);
            TextRenderer.DrawText(g, "第" + CalendarData.IsoWeek(d) + "周 · 第" + d.DayOfYear + "天", _fSmall,
                new Rectangle(rx, y, rw - Scale(84), Scale(15)), _cSubLunar,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, "年进度 " + pct + "%", _fSmall,
                new Rectangle(rx + rw - Scale(84), y, Scale(84), Scale(15)), _cAccent,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            y += Scale(19);
            Rectangle track = new Rectangle(rx, y, rw, Scale(4));
            using (SolidBrush tb = new SolidBrush(_cBorder))
                FillRounded(g, tb, track, Scale(2));
            int fillW = Math.Max(Scale(4), (int)Math.Round(rw * (double)pct / 100.0));
            Rectangle fillR = new Rectangle(rx, y, fillW, Scale(4));
            using (SolidBrush fb = new SolidBrush(_cAccent))
                FillRounded(g, fb, fillR, Scale(2));

            // 今日时间进度（仅查看今天时显示）：已过/剩余 HH:mm + 细进度条（蓝色区分年度条）
            if (d.Date == Now().Date)
            {
                y += Scale(14);
                TimeSpan gone = Now() - d.Date;
                double frac = Math.Max(0.0, Math.Min(1.0, gone.TotalDays));
                TimeSpan left = TimeSpan.FromDays(1) - gone;
                if (left < TimeSpan.Zero) left = TimeSpan.Zero;
                TextRenderer.DrawText(g, "今日已过 " + gone.ToString(@"hh\:mm"), _fSmall,
                    new Rectangle(rx, y, rw - Scale(84), Scale(15)), _cSubLunar,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, "剩余 " + left.ToString(@"hh\:mm"), _fSmall,
                    new Rectangle(rx + rw - Scale(84), y, Scale(84), Scale(15)), _cBlue,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                y += Scale(19);
                Rectangle dtrack = new Rectangle(rx, y, rw, Scale(4));
                using (SolidBrush tb = new SolidBrush(_cBorder))
                    FillRounded(g, tb, dtrack, Scale(2));
                int dfillW = Math.Max(Scale(4), (int)Math.Round(rw * frac));
                Rectangle dfillR = new Rectangle(rx, y, dfillW, Scale(4));
                using (SolidBrush fb = new SolidBrush(_cBlue))
                    FillRounded(g, fb, dfillR, Scale(2));
            }
            g.ResetClip();
        }

        // 卡片小图标字体：优先 Win11 的 Segoe Fluent Icons，回退 Win10 的 Segoe MDL2 Assets；都没有返回 null（画"+"代替）
        private static Font MakeIconFont(float pt)
        {
            foreach (string name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
            {
                try
                {
                    using (FontFamily family = new FontFamily(name))
                        return new Font(family, pt);
                }
                catch { }
            }
            return null;
        }

        // 黄历宜/忌行：彩色小标签（chip）+ 中性色条目；条目放不下自动折两行带省略号，返回实际占用高度
        private int DrawAlmanacRow(Graphics g, string label, Color chipBg, Color chipFg, string items, int y, int rx, int rw)
        {
            int chipW = Scale(18), chipH = Scale(15), gap = Scale(7);
            int itemsX = rx + chipW + gap;
            int itemsW = rw - chipW - gap;
            bool wrap = TextRenderer.MeasureText(g, items, _fInfo).Width > itemsW;
            Rectangle chip = new Rectangle(rx, y + Scale(1), chipW, chipH);
            using (SolidBrush b = new SolidBrush(chipBg))
                FillRounded(g, b, chip, Scale(4));
            TextRenderer.DrawText(g, label, _fSection, chip, chipFg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (!wrap)
            {
                TextRenderer.DrawText(g, items, _fInfo, new Rectangle(itemsX, y, itemsW, Scale(17)), _cText,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                return Scale(21);
            }
            TextRenderer.DrawText(g, items, _fInfo, new Rectangle(itemsX, y, itemsW, Scale(36)), _cText,
                TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
            return Scale(38);
        }

        // 小节标题：强调色竖条 + 粗体标题 + 右侧延伸细线（信息区视觉锚点），返回行高
        private int DrawSectionTitle(Graphics g, string text, int y, int rx, int rw)
        {
            Rectangle tick = new Rectangle(rx, y + Scale(3), Scale(3), Scale(11));
            using (SolidBrush b = new SolidBrush(_cAccent))
                FillRounded(g, b, tick, Scale(1));
            Size ts = TextRenderer.MeasureText(g, text, _fSection);
            TextRenderer.DrawText(g, text, _fSection, new Rectangle(rx + Scale(9), y, ts.Width + Scale(4), Scale(17)), _cText,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            int lineX = rx + Scale(9) + ts.Width + Scale(9);
            if (lineX < rx + rw - Scale(2))
                using (Pen p = new Pen(_cBorder))
                    g.DrawLine(p, lineX, y + Scale(8), rx + rw, y + Scale(8));
            return Scale(22);
        }

        private void DrawSep(Graphics g, int x, int y, int w)
        {
            using (Pen p = new Pen(_cBorder))
                g.DrawLine(p, x, y + Scale(3), x + w, y + Scale(3));
        }

        // 胶囊徽章（强调色浅底）：假期区间/倒数日共用，返回占用高度（26 或 0=画不下）
        private int DrawPill(Graphics g, string text, int y, int rx, int rw, Color fg)
        {
            if (text == null) return 0;
            Size hz = TextRenderer.MeasureText(g, text, _fInfo);
            if (hz.Width > rw) return 0; // 超宽不画（防挤压/溢出）
            Rectangle pill = new Rectangle(rx, y + Scale(1), hz.Width + Scale(16), Scale(19));
            using (SolidBrush b = new SolidBrush(_cSelBg))
                FillRounded(g, b, pill, pill.Height / 2 - 1);
            TextRenderer.DrawText(g, text, _fInfo, pill, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            return Scale(26);
        }

        // 年月选择视图：选月=当年 12 个月；选年=十年区 12 年（层级名在顶部标题栏）
        private void DrawPicker(Graphics g)
        {
            if (_pickMode == 3) { DrawAgendaList(g); return; } // N2：近期日程列表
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
            int skip = _listScroll;
            for (int i = skip; i < _listItems.Count; i++)
            {
                int row = i - skip;
                int y = top + row * rowH;
                if (y + rowH > a.Bottom) break;
                AgendaItem it = _listItems[i];
                Rectangle rr = new Rectangle(a.X + Scale(6), y, a.Width - Scale(12), rowH);
                if (_hot == 200 + i)
                    using (SolidBrush b = new SolidBrush(_cHover))
                        FillRounded(g, b, rr, Scale(4));
                bool today = it.Date == Now().Date;
                string chip = today ? "今天" : it.Date == Now().Date.AddDays(1) ? "明天"
                    : it.Date.ToString("M/d ") + WeekNames[((int)it.Date.DayOfWeek + 6) % 7];
                TextRenderer.DrawText(g, chip, _fSmall,
                    new Rectangle(rr.X, rr.Y, Scale(64), rowH),
                    it.Countdown ? _cAccent : (today ? _cAccent : _cSub),
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                string rowText = (it.Time != null ? it.Time + " " : "") + it.Text; // 带上日程自带时间
                int inset = Scale(72) + DrawSubscriptionDot(g, it, rr.X + Scale(72), rr.Y + rowH / 2);
                TextRenderer.DrawText(g, rowText, _fWeek,
                    new Rectangle(rr.X + inset, rr.Y, rr.Width - inset, rowH),
                    it.Countdown ? _cAccent : _cText,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
            g.ResetClip();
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
            string text; bool view, now, dim = false;
            if (_pickMode == 1)
            {
                text = (i + 1) + "月";
                view = _viewMonth.Year == _pickYear && _viewMonth.Month == i + 1;
                now = Now().Year == _pickYear && Now().Month == i + 1;
            }
            else
            {
                int y = DecadeStart() - 1 + i;
                text = y.ToString();
                dim = i == 0 || i == 11;
                view = _viewMonth.Year == y;
                now = Now().Year == y;
            }
            if (view) // 当前查看的月/年：强调色浅底圆角
                using (SolidBrush b = new SolidBrush(_cSelBg))
                    FillRounded(g, b, r, Scale(8));
            else if (_hot == 10 + i)
                FillHover(g, r);
            Color c = dim ? _cDim : now ? _cAccent : _cText;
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

        // 月块绘制（多月滚动卡片流）：月标题（点击下钻选月）+ 周数列表头 + 周数列 + 6×7 网格。
        // TextRenderer 的逐行和逐格可见性检查与点击共用块矩形。
        private void DrawBlock(Graphics g, MonthBlock block)
        {
            DateTime month = block.Month;
            int bx = block.Title.Left;

            // 月标题（优效日历式每块自带）：左对齐，点击下钻选月；查看月（吸附顶块）强调色
            if (_viewport.Contains(block.Title)) // 行级可见性（滚动裁剪）
            {
                bool isViewMonth = month.Year == _viewMonth.Year && month.Month == _viewMonth.Month;
                TextRenderer.DrawText(g, month.ToString("yyyy年M月"), _fSection, block.Title,
                    isViewMonth ? _cAccent : _cSub,
                    MonthTextClip | TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }

            // 周头行（周一起始）
            int headY = block.WeekHeader.Top;
            if (_viewport.Contains(block.WeekHeader))
            {
                for (int i = 0; i < 7; i++)
                {
                    Rectangle r = new Rectangle(block.Grid.Left + _cellW * i, headY, _cellW, block.WeekHeader.Height);
                    TextRenderer.DrawText(g, WeekNames[i], _fWeek, r, i >= 5 ? _cRed : _cSub,
                        MonthTextClip | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                if (_wkCol > 0)
                    TextRenderer.DrawText(g, "周", _fSmall, new Rectangle(bx, headY, _wkCol - Scale(6), block.WeekHeader.Height), _cSub,
                        MonthTextClip | TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            }

            // 周数列（B2）：每行取该行周四的 ISO 周数
            DateTime gridStart = GridStart(month);
            int gridY = block.Grid.Top;
            if (_wkCol > 0)
            {
                for (int row = 0; row < 6; row++)
                {
                    Rectangle rc = new Rectangle(bx, gridY + _cellH * row, _wkCol - Scale(6), _cellH);
                    if (!_viewport.IntersectsWith(rc)) continue;
                    TextRenderer.DrawText(g, CalendarData.IsoWeek(gridStart.AddDays(row * 7 + 3)).ToString(),
                        _fSmall, rc, _cSub,
                        MonthTextClip | TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                }
            }

            // 6×7 网格（块月判定：与本块年月不同的日期灰显——修复跨月串位）
            for (int i = 0; i < 42; i++)
            {
                int col = i % 7, row = i / 7;
                Rectangle cell = new Rectangle(block.Grid.Left + _cellW * col, gridY + _cellH * row, _cellW, _cellH);
                if (!_viewport.IntersectsWith(cell)) continue; // 格级可见性（滚动裁剪）
                DrawCell(g, cell, gridStart.AddDays(i), month);
            }
        }

        private void DrawCell(Graphics g, Rectangle r, DateTime d, DateTime blockMonth)
        {
            bool other = d.Year != blockMonth.Year || d.Month != blockMonth.Month;
            CalendarData.DayInfo di = CalendarData.Get(d);
            bool weekend = d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday;
            bool badge = !other && di.Badge != null;

            // 悬停高亮（按日期比对：滚动后旧 _hot 编码会错位）
            if (!other && _hotDate == d && d != _selected)
                FillHover(g, r);

            // 选中日：圆角底（与卡片/按钮的圆角语言一致，替代直角矩形）
            if (d == _selected)
                using (SolidBrush b = new SolidBrush(_cSelBg))
                    FillRounded(g, b, r, Scale(6));

            bool workBadge = di.Badge == "班"; // 调休补班的周末按工作日着色
            Color numColor = other ? _cDim : (workBadge ? _cText : (di.StatutoryRest || weekend ? _cRed : _cText));
            const TextFormatFlags centered = MonthTextClip | TextFormatFlags.HorizontalCenter;

            Rectangle numRect = new Rectangle(r.X, r.Y + Scale(6), r.Width, Scale(22));
            int circleSize = Scale(24);
            Rectangle todayCircle = new Rectangle(r.X + (r.Width - circleSize) / 2, r.Y + Scale(4), circleSize, circleSize);
            if (d == _todayCache)
            {
                using (SolidBrush b = new SolidBrush(_cAccent)) g.FillEllipse(b, todayCircle);
                DrawInkCentered(g, d.Day.ToString(), _fDay, todayCircle, Color.White);
            }
            else
            {
                TextRenderer.DrawText(g, d.Day.ToString(), _fDay, numRect, numColor, centered);
            }

            // 农历共用同一行，节日或节气在下一行按整格居中，休班角标单独放在右上角。
            Rectangle lunarRect = new Rectangle(r.X, r.Y + Scale(29), r.Width, Scale(15));
            TextRenderer.DrawText(g, di.LunarText, _fSmall, lunarRect, other ? _cDimSub : _cSubLunar,
                centered | TextFormatFlags.EndEllipsis);
            string fest = other ? null : (di.Festival ?? di.TermName);
            if (fest != null)
            {
                Rectangle festRect = new Rectangle(r.X, r.Y + Scale(43), r.Width, Scale(15));
                TextRenderer.DrawText(g, fest, _fSmall, festRect, di.Festival != null ? _cRed : _cBlue,
                    centered | TextFormatFlags.EndEllipsis);
            }

            if (badge)
            {
                Color bg = workBadge ? _cWorkBg : _cRestBg;
                Color fg = workBadge ? _cWorkFg : _cRestFg;
                // 每格按今天圆圈的位置留出间距，角标跨行对齐。
                int badgeRight = r.Right - Math.Max(1, Scale(1));
                int badgeLeft = Math.Max(badgeRight - Scale(17), todayCircle.Right + Math.Max(2, Scale(2)));
                var badgeRect = new Rectangle(badgeLeft, r.Y + Scale(2), badgeRight - badgeLeft, Scale(15));
                using (SolidBrush b = new SolidBrush(bg)) FillRounded(g, b, badgeRect, Scale(4));
                TextRenderer.DrawText(g, di.Badge, _fSmall, badgeRect, fg,
                    centered | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }

            // B4：有日程的日子画圆点（左上角，避让节日小字行）
            if (!other)
            {
                int dsz = Scale(5), y = r.Y + Scale(8);
                bool local = AgendaStore.Has(d) || CalDavSubscription.Has(d);
                if (local)
                    using (var brush = new SolidBrush(_cDot))
                        g.FillEllipse(brush, r.X + Scale(6), y, dsz, dsz);
                if (IcsSubscriptions.Any)
                {
                    if (local) y += Scale(7);
                    foreach (Color mark in IcsSubscriptions.Marks(d).Distinct().Take(local ? 2 : 3))
                    {
                        using (var brush = new SolidBrush(mark)) g.FillEllipse(brush, r.X + Scale(6), y, dsz, dsz);
                        y += Scale(7);
                    }
                }
            }
        }

        // 按字形墨水边界精确居中绘制（GDI TextRenderer 的 VerticalCenter/HorizontalCenter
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
            using (SolidBrush b = new SolidBrush(hot ? _cBtnHot : _cBtnBg))
                FillRounded(g, b, r, Scale(6));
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
            if (disposing)
            {
                _timer.Dispose();
                _wheelHint.Dispose();
                _anim.Dispose();
                if (_tipPanel != null) _tipPanel.Dispose();
                if (_editor != null && !_editor.IsDisposed) _editor.Dispose();
                DisposePanelFonts();
            }
            base.Dispose(disposing);
        }

        private void DisposePanelFonts()
        {
            foreach (Font f in new[] { _fTime, _fDate, _fInfo, _fWeek, _fDay, _fSmall, _fFoot, _fIcon, _fSection })
                if (f != null) f.Dispose();
        }
    }
}
