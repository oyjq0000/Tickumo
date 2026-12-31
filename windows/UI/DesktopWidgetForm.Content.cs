using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed partial class DesktopWidgetForm
    {
        private DateTime _today, _month;
        private CalendarData.DayInfo _day;
        private AgendaView.NextEvent _next;
        private WidgetCountdown _target;
        private readonly bool[] _marked = new bool[32];
        private static readonly string[] Week = { "一", "二", "三", "四", "五", "六", "日" };
        private static int MondayIndex(DateTime date) { return ((int)date.DayOfWeek + 6) % 7; }
        private static DateTime First(DateTime date) { return new DateTime(date.Year, date.Month, 1); }

        private bool _expanded;
        private List<AgendaItem> _coming = new List<AgendaItem>();
        private List<WidgetCountdown> _important = new List<WidgetCountdown>();
        private readonly List<List<AgendaItem>> _schedule = new List<List<AgendaItem>>();
        private DateTime _period, _hoverDay;
        private int _view;
        private bool LunarGrid { get; set; }
        private int CellHeight { get { return LunarGrid ? 48 : 35; } }
        private int _extraLines;
        private int PeriodBase { get { return _view == 3 ? 64 : 39; } }
        private int PeriodRow { get { return PeriodBase + 26 * _extraLines; } }
        private int TodayVisible { get { return Math.Min(_coming.Count, 3 + _extraLines); } }
        private int _logicalHeight;

        private void SetHeight(int h)
        {
            _baseHeight = h;
            if (_dragging) return;
            Size target = MeasureCard(_work);
            if (ClientSize == target) return;
            ClientSize = target;
            Reposition(Location);
        }

        internal void RefreshData(DateTime utc)
        {
            var w = Settings.Widgets;
            DateTime now = MainClock.ConvertFromUtc(utc);
            if (_month == DateTime.MinValue || _month == First(_today)) _month = First(now);
            bool follow = _period == DateTime.MinValue || _period == PeriodStart(_today) || _view != w.View;
            _today = now.Date;
            _view = w.View;
            if (follow) _period = PeriodStart(_today);
            if (_kind == WidgetKind.Today)
            {
                _day = CalendarData.Get(_today);
                _next = AgendaView.NextForWidget(utc);
                _target = WidgetCountdown.Resolve(_today, "festival");
                DateTime term;
                string termName;
                if (w.Enabled[1] && w.Target == "festival" && CalendarData.NextTerm(_today, out term, out termName))
                    _target = new WidgetCountdown { Day = term, Title = termName };
                _coming.Clear();
                if (_expanded || _next == null)
                {
                    if (_expanded) _coming.AddRange(AgendaView.Day(_today).Where(i => AgendaView.Minute(i) >=
                        now.Hour * 60 + now.Minute).Take(64));
                    if (_coming.Count < 64)
                        _coming.AddRange(AgendaView.Day(_today.AddDays(1)).Where(i => AgendaView.Minute(i) >= 0 &&
                            (_expanded || AgendaView.Minute(i) < 720)).Take(_expanded ? 64 - _coming.Count : 1));
                }
                SetHeight(_expanded ? 114 + Math.Max(1, Math.Min(3, _coming.Count)) * 33 : _next != null || _coming.Count > 0 ? 150 : 106);
            }
            else if (_kind == WidgetKind.Countdown)
            {
                _target = WidgetCountdown.Resolve(_today, w.Target);
                _important = w.ImportantList ? WidgetCountdown.Important(_today, w.Target) : null;
                SetHeight(_important == null ? 106 : 53 + Math.Max(1, _important.Count) * 42);
            }
            else RefreshMonth();
            Invalidate();
        }

        private DateTime PeriodStart(DateTime day)
        {
            if (day == DateTime.MinValue || _view != 7) return day;
            return day.AddDays(-MondayIndex(day));
        }

        private void RefreshMonth()
        {
            ClearPreview();
            _schedule.Clear();
            if (_view > 0)
            {
                for (int i = 0; i < _view; i++) _schedule.Add(AgendaView.Day(_period.AddDays(i)));
                SetHeight(58 + PeriodBase * _view);
                return;
            }
            int days = DateTime.DaysInMonth(_month.Year, _month.Month);
            _monthRows = (MondayIndex(_month) + days + 6) / 7;
            SetHeight(90 + 35 * _monthRows);
            for (int i = 1; i <= days; i++)
            {
                DateTime date = _month.AddDays(i - 1);
                _marked[i] = AgendaStore.Has(date) || CalDavSubscription.Has(date) || IcsSubscriptions.Marks(date).Any();
            }
        }

        private int _wheelDays;
        private void ScrollDays(int delta)
        {
            if (_kind != WidgetKind.Month || _view == 0 || _folded || _dragging || MenuVisible) return;
            _wheelDays += delta;
            int days = _wheelDays / 120;
            _wheelDays %= 120;
            if (days == 0) return;
            DateTime first = _period.AddDays(days);
            if (first.Year < 1901 || first.AddDays(_view - 1).Year > 2100) return;
            _period = first;
            RefreshMonth();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (_kind == WidgetKind.Month && _view != 0) ScrollDays(-e.Delta);
            else base.OnMouseWheel(e);
        }

        protected override void WndProc(ref Message m)
        {
            // 仅接管屏幕刷新。WM_PRINTCLIENT / DrawToBitmap 仍走普通控件绘制。
            if (m.Msg == 0x000F && _surface != null && !_surface.Fallback && _style != null && P != null)
            {
                _surface.Paint(this, OnPaint, P, _folded ? -1 : S(_style.Radius),
                    _folded ? EdgeTab() : ClientRectangle, Rectangle.Empty, Rectangle.Empty, delegate
                    {
                        SetLayeredWindowAttributes(Handle, 0, _surface.Opacity, 2);
                        Fold(_folded);
                    });
                return;
            }
            const int WM_MOUSEHWHEEL = 0x020E;
            if (m.Msg == WM_MOUSEHWHEEL && _kind == WidgetKind.Month && _view != 0)
            {
                ScrollDays(unchecked((short)(m.WParam.ToInt64() >> 16)));
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        private void ChangeMonth(int offset)
        {
            if (_view != 0)
            {
                var date = offset == 0 ? PeriodStart(_today) : _period.AddDays(offset * _view);
                if (date.Year < 1901 || date.AddDays(_view - 1).Year > 2100) return;
                _period = date;
            }
            else if (offset == 0) _month = First(_today);
            else if ((_month.Year > 1901 || _month.Month > 1 || offset > 0) &&
                     (_month.Year < 2100 || _month.Month < 12 || offset < 0))
                _month = _month.AddMonths(offset);
            RefreshMonth();
            _clock.LayoutWidgets();
            Invalidate();
        }

        private void ExpandToday(bool value)
        {
            if (_kind != WidgetKind.Today || _expanded == value) return;
            _expanded = value;
            RefreshData(DateTime.UtcNow);
            _clock.LayoutWidgets();
        }

        private Rectangle Box(int x, int y, int w, int h)
        {
            return Rectangle.FromLTRB(X(x), Y(y), X(x + w), Y(y + h));
        }

        // 负一行是星期标题，负一列是可选的 ISO 周数。标题、日期和点击区域共用列边界。
        private Rectangle MonthSlot(int col, int row)
        {
            const int left = 11, width = 266;
            int weekWidth = Settings.ShowWeekNumbers ? 21 : 0;
            int dayWidth = (width - weekWidth) / 7;
            return Box(col < 0 ? left : left + weekWidth + col * dayWidth,
                row < 0 ? 47 : 78 + row * CellHeight,
                col < 0 ? weekWidth : dayWidth, row < 0 ? 23 : CellHeight);
        }

        private Rectangle Cell(int index) { return MonthSlot(index % 7, index / 7); }

        private Rectangle MonthNumberBounds(Rectangle cell)
        {
            int top = cell.Top + Math.Max(0, (cell.Height - S(CellHeight)) / 2);
            return new Rectangle(cell.X, top, cell.Width, S(LunarGrid ? 23 : 31));
        }

        private DateTime HitDay(Point point)
        {
            if (_kind == WidgetKind.Month)
            {
                if (_view > 0)
                {
                    for (int i = 0; i < _view; i++)
                        if (Box(10, 48 + i * PeriodRow, 268, PeriodRow).Contains(point)) return _period.AddDays(i);
                }
                else
                {
                    int days = DateTime.DaysInMonth(_month.Year, _month.Month);
                    for (int i = 0; i < days; i++)
                        if (Cell(MondayIndex(_month) + i).Contains(point)) return _month.AddDays(i);
                }
            }
            if (_kind == WidgetKind.Countdown && _important != null)
                for (int i = 0; i < _important.Count; i++)
                    if (Box(12, 40 + i * 42, 264, 42).Contains(point)) return _important[i].Day;
            if (_kind == WidgetKind.Today && _expanded)
                for (int i = 0; i < TodayVisible; i++)
                    if (Box(12, 66 + i * 33, 264, 33).Contains(point)) return _coming[i].Date;
            return DateTime.MinValue;
        }

        private void HandleClick(Point point)
        {
            ClearPreview();
            if (_kind == WidgetKind.Today && _expanded)
                for (int i = 0; i < TodayVisible; i++)
                    if (Box(12, 66 + i * 33, 264, 33).Contains(point))
                    {
                        _clock.WidgetItem(_coming[i]);
                        return;
                    }
            DateTime hit = HitDay(point);
            if (hit.Year >= 1901 && hit.Year <= 2100) { _clock.WidgetDay(hit); return; }
            if (_kind == WidgetKind.Today)
            {
                if (Box(235, 4, 48, 48).Contains(point)) ExpandToday(!_expanded);
                else if (!_expanded && _next == null && _coming.Count > 0 && Box(10, 64, 268, 46).Contains(point))
                    _clock.WidgetDay(_today.AddDays(1));
                else _clock.WidgetDay(_today);
                return;
            }
            if (_kind == WidgetKind.Countdown)
            {
                if (_important != null)
                {
                    if (_important.Count == 0 && point.Y >= Y(40)) _clock.WidgetPreferences();
                    else ToggleImportant();
                    return;
                }
                if (_target == null || _target.Day.Year < 1901 || _target.Day.Year > 2100) _clock.WidgetPreferences();
                else _clock.WidgetDay(_target.Day);
                return;
            }
            if (Box(164, 7, 34, 38).Contains(point)) { ChangeMonth(-1); return; }
            if (Box(198, 7, 40, 38).Contains(point)) { ChangeMonth(0); return; }
            if (Box(238, 7, 36, 38).Contains(point)) { ChangeMonth(1); return; }
            if (Box(10, 7, 154, 38).Contains(point)) SetView(_view == 0 ? 3 : _view == 3 ? 7 : 0);
        }

        private Color Ink { get { return PanelPalette.Blend(P.Accent, P.Text, P.Dark ? .30f : .26f); } }

        private void LabelText(Graphics g, string text, Rectangle r, int size, Color color,
            bool bold = false, TextFormatFlags align = TextFormatFlags.Left, string compact = null)
        {
            using (var f = new Font("Microsoft YaHei UI", Math.Max(8f, size * _scale * _style.Font / 100f), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
            {
                if (compact != null && TextRenderer.MeasureText(g, text, f).Width > r.Width) text = compact;
                TextRenderer.DrawText(g, text, f, r, color, align | TextFormatFlags.EndEllipsis |
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
        }

        private void Fill(Graphics g, Rectangle r, int radius, Color color)
        {
            using (var path = UiDraw.RoundedPath(r, S(radius)))
            using (var brush = new SolidBrush(color)) g.FillPath(brush, path);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            if (P == null || _day == null && _kind == WidgetKind.Today) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (_folded)
            {
                using (var b = new SolidBrush(P.Accent)) g.FillRectangle(b, EdgeTab());
                return;
            }
            if (_kind == WidgetKind.Month && _view != 0) DrawSchedule(g);
            else if (_kind == WidgetKind.Month) DrawMonth(g);
            else if (_kind == WidgetKind.Countdown && _important != null) DrawImportant(g);
            else if (_kind == WidgetKind.Today) DrawToday(g);
            else DrawCountdown(g);
            if (!_surface.Painting) UiDraw.DrawWindowBorder(g, ClientRectangle, S(_style.Radius), P);
            DrawResizeHint(g);
            if (_snapGuide)
                using (var pen = new Pen(P.Accent, Math.Max(2, S(2))))
                    g.DrawLine(pen, S(2), S(17), S(2), Height - S(17));
        }

        private static string Slot(AgendaItem item)
        {
            return item.Continuation ? "跨天" : item.Time ?? "全天";
        }

        private void DrawToday(Graphics g)
        {
            LabelText(g, _today.ToString("M 月 d 日") + "  周" + Week[MondayIndex(_today)],
                Box(16, 10, 184, 29), 16, P.Text, true);
            if (_day.Badge != null)
            {
                bool rest = _day.Badge == "休";
                var chip = Box(202, 13, 31, 22);
                if (!_day.WeekendOnly) Fill(g, chip, 8, rest ? P.HolidayBg : P.WorkBg);
                LabelText(g, _day.DisplayBadge, chip, 12, !rest ? P.WorkInk : _day.WeekendOnly ? P.RestFg : Color.White,
                    true, TextFormatFlags.HorizontalCenter);
            }
            int h = _expanded ? 1 : -1;
            int cx = X(255), cy = Y(24);
            using (var pen = new Pen(Ink, Math.Max(1.5f, _scale * 1.6f)))
                g.DrawLines(pen, new[] { new Point(cx - S(6), cy + S(h * 2)), new Point(cx, cy - S(h * 3)),
                    new Point(cx + S(6), cy + S(h * 2)) });
            string special = _day.Festival ?? _day.TermName;
            string suffix = string.IsNullOrEmpty(special) ? "" : " · " + special;
            LabelText(g, _day.LunarDateText + suffix, Box(16, 37, 254, 22), 13, P.Sub,
                compact: _day.Animal + "年 " + _day.LunarFullText + suffix);
            if (_expanded)
            {
                if (_coming.Count == 0) LabelText(g, "今明两天暂无定时安排", Box(16, 65, 256, 32), 13, P.Sub);
                for (int i = 0; i < TodayVisible; i++)
                {
                    var item = _coming[i];
                    int top = 66 + i * 33;
                    if (i == 0) Fill(g, Box(13, top, 262, 31), 8, P.SelBg);
                    var when = item.Date == _today ? "今天 " : "明天 ";
                    LabelText(g, when + Slot(item), Box(19, top, 98, 30), 13, Ink, true);
                    LabelText(g, Settings.Widgets.TodayTitles ? item.Text : "日程 " + (i + 1),
                        Box(120, top, 145, 30), 13, P.Text);
                }
            }
            else if (_next != null || _coming.Count > 0)
            {
                Fill(g, Box(17, 70, 4, 27), 2, P.Accent);
                LabelText(g, _next == null ? _coming[0].Time : _next.Time, Box(30, 61, 102, 43), 25, P.Text, true);
                LabelText(g, _next == null ? "明早" : _next.Count > 1 ? "下一项 · 共 " + _next.Count + " 项" : "下一项",
                    Box(126, 60, 143, 21), 12, P.Sub, false, TextFormatFlags.Right);
                LabelText(g, _next == null ? "第一项安排" : _next.Remaining, Box(125, 79, 144, 23), 14, Ink, true, TextFormatFlags.Right);
            }
            int line = _logicalHeight - 40;
            using (var pen = new Pen(P.Border)) g.DrawLine(pen, X(16), Y(line), X(272), Y(line));
            if (_target != null)
            {
                LabelText(g, _target.Title, Box(16, line + 4, 138, 31), 13, P.Sub);
                LabelText(g, _target.Distance(_today), Box(150, line + 4, 120, 31), 13, Ink, true, TextFormatFlags.Right);
            }
        }

        private void DrawImportant(Graphics g)
        {
            LabelText(g, "重要日", Box(15, 9, 160, 28), 16, P.Text, true);
            LabelText(g, "单项  ›", Box(190, 10, 80, 27), 12, Ink, false, TextFormatFlags.Right);
            if (_important.Count == 0) LabelText(g, "暂无目标，点击添加", Box(16, 40, 250, 36), 14, P.Sub);
            for (int i = 0; i < _important.Count; i++)
            {
                var item = _important[i];
                int y = 40 + i * 42;
                if (i == 0) Fill(g, Box(12, y, 264, 40), 9, P.SelBg);
                LabelText(g, item.Day.ToString("MM/dd"), Box(17, y, 55, 40), 12, P.Sub);
                LabelText(g, item.Title, Box(74, y, 117, 40), 14, P.Text, true);
                LabelText(g, item.Day == _today ? "今天" : (item.Day - _today).Days + " 天", Box(190, y, 78, 40),
                    14, Ink, true, TextFormatFlags.Right);
            }
        }

        private void DrawSchedule(Graphics g)
        {
            DrawCalendarHeader(g, _period.ToString("M/d") + " – " + _period.AddDays(_view - 1).ToString("M/d"));
            for (int i = 0; i < _schedule.Count; i++)
            {
                var day = _period.AddDays(i);
                var rows = _schedule[i];
                int top = 48 + i * PeriodRow;
                bool current = day == _today;
                if (current || _hoverDay == day) Fill(g, Box(11, top, 266, PeriodRow - 2), 9, current ? P.SelBg : P.Hover);
                string title = current ? "今天" : "周" + Week[MondayIndex(day)] + " " + day.Day;
                LabelText(g, title, Box(15, top, 67, PeriodRow - 1), 13, current ? Ink : P.Text, true);
                int limit = (_view == 3 ? 2 : 1) + _extraLines, count = Math.Min(limit, rows.Count);
                if (count == 0) LabelText(g, "暂无安排", Box(87, top, 174, PeriodRow - 1), 12, P.Sub);
                for (int j = 0; j < count; j++)
                {
                    var item = rows[j];
                    int y = top + (PeriodRow - count * 26) / 2 + 26 * j;
                    LabelText(g, Slot(item), Box(85, y, 55, 25), 13, Ink, true);
                    LabelText(g, Settings.Widgets.MonthTitles ? item.Text : "日程", Box(141, y, rows.Count > limit ? 92 : 122, 25), 13, P.Text);
                }
                if (rows.Count > limit) LabelText(g, "+" + (rows.Count - limit), Box(228, top, 41, PeriodRow - 1), 12, P.Sub, false, TextFormatFlags.Right);
            }
        }

        private void DrawCountdown(Graphics g)
        {
            if (_target == null)
            {
                LabelText(g, "倒数日", Box(18, 15, 240, 32), 17, P.Text, true);
                LabelText(g, "点击选择或新建倒数日", Box(18, 51, 254, 31), 14, Ink);
                return;
            }
            int distance = (_target.Day - _today).Days;
            string number = Math.Abs(distance).ToString(CultureInfo.InvariantCulture);
            Fill(g, Box(12, 12, 82, 82), 13, P.SelBg);
            LabelText(g, number, Box(13, 16, 80, 47), number.Length <= 3 ? 32 : number.Length == 4 ? 25 : 16,
                Ink, true, TextFormatFlags.HorizontalCenter);
            LabelText(g, distance == 0 ? "就是今天" : distance > 0 ? "天后" : "天前",
                Box(13, 61, 80, 24), 13, Ink, false, TextFormatFlags.HorizontalCenter);
            LabelText(g, _target.Title, Box(109, 20, 164, 35), 17, P.Text, true);
            LabelText(g, _target.Day.ToString("yyyy.MM.dd") + "  周" + Week[MondayIndex(_target.Day)],
                Box(109, 56, 166, 25), 13, P.Sub);
        }

        private void DrawCalendarHeader(Graphics g, string heading)
        {
            string caption = _view == 0 ? CalendarData.MonthYearText(_month, false) : "";
            if (caption.Length > 0)
            {
                LabelText(g, heading, Box(14, 5, 122, 23), 15, P.Text, true);
                LabelText(g, caption, Box(14, 28, 122, 18), 12, P.Sub,
                    compact: CalendarData.MonthYearText(_month, true));
            }
            else LabelText(g, heading, Box(14, 10, 126, 29), 15, P.Text, true);
            var mode = Box(140, 14, 25, 22);
            Fill(g, mode, 6, P.SelBg);
            LabelText(g, _view == 0 ? "月" : _view == 3 ? "3日" : "周", mode, 10, Ink, true, TextFormatFlags.HorizontalCenter);
            LabelText(g, "‹", Box(164, 7, 34, 38), 22, P.Sub, false, TextFormatFlags.HorizontalCenter);
            LabelText(g, "今天", Box(195, 7, 46, 38), 13, Ink, false, TextFormatFlags.HorizontalCenter);
            LabelText(g, "›", Box(238, 7, 36, 38), 22, P.Sub, false, TextFormatFlags.HorizontalCenter);
        }

        private void DrawMonth(Graphics g)
        {
            const TextFormatFlags center = TextFormatFlags.HorizontalCenter;
            DrawCalendarHeader(g, _month.ToString("yyyy年M月", CultureInfo.InvariantCulture));
            for (int i = 0; i < 7; i++)
                LabelText(g, Week[i], MonthSlot(i, -1), 12, i < 5 ? P.Sub : P.Red, false, center);
            int offset = MondayIndex(_month);
            if (Settings.ShowWeekNumbers)
            {
                LabelText(g, "周", MonthSlot(-1, -1), 12, P.Sub, false, center);
                for (int row = 0; row < _monthRows; row++)
                {
                    DateTime monday = _month.AddDays(row * 7 - offset);
                    LabelText(g, CalendarData.IsoWeek(monday).ToString(), MonthNumberBounds(MonthSlot(-1, row)),
                        11, P.Sub, false, center);
                }
            }
            using (var pen = new Pen(P.Border)) g.DrawLine(pen, X(16), Y(73), X(272), Y(73));
            int days = DateTime.DaysInMonth(_month.Year, _month.Month);
            for (int i = 0; i < days; i++)
            {
                DateTime date = _month.AddDays(i);
                var info = CalendarData.Get(date);
                Rectangle r = Cell(offset + i);
                bool current = date == _today;
                bool special = info.Badge != null && !info.WeekendOnly;
                if (current || date == _hoverDay) Fill(g, Rectangle.Inflate(r, -S(1), -S(1)), 9, current ? P.SelBg : P.Hover);
                Color ink = current ? Ink : info.Badge == "休" ? P.RestFg : P.Text;
                Rectangle number = MonthNumberBounds(r);
                LabelText(g, (i + 1).ToString(), number, 14, ink, current, center);
                if (LunarGrid)
                {
                    bool spring = info.Festival == "春节" || info.Festival == "除夕";
                    string lunar = spring ? info.Festival : info.TermName ?? info.LunarText;
                    LabelText(g, lunar ?? "", new Rectangle(r.X, number.Top + S(21), r.Width, S(19)), 10,
                        spring ? P.RestFg : info.TermName != null ? Ink : P.Sub, false, center);
                }
                if (special || (info.WeekendOnly && r.Width >= S(37)))
                {
                    // 角标跟随日期行，拉高卡片时也留在日期旁。窄格给两位数留出间距。
                    int size = r.Width < S(37) && _style.Font > 100 ? 8 : 9;
                    var badge = new Rectangle(r.Right - S(12), number.Top - S(LunarGrid ? 4 : 2), S(12), S(12));
                    bool work = info.Badge == "班";
                    if (special) Fill(g, badge, 3, work ? P.WorkBg : P.HolidayBg);
                    LabelText(g, info.DisplayBadge, badge, size, work ? P.WorkInk : info.WeekendOnly ? P.RestFg : Color.White,
                        true, TextFormatFlags.HorizontalCenter);
                }
                if (_marked[i + 1])
                    using (var brush = new SolidBrush(P.Accent))
                        g.FillEllipse(brush, r.Left + r.Width / 2 - S(2), r.Bottom - S(7), S(4), S(4));
            }
        }
    }
}
