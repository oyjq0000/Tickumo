using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ChinaClock
{
    // 连续的休息日或补班日在汇总中占一行。
    internal class HolidayOverrideEntry
    {
        public bool Work;       // true=班 false=休
        public DateTime Start, End;
    }

    // 节假日配置：月历点选式编辑——顶部选画笔（休/班/清除），点日历格即标记、同标再点取消；
    // 下方为只读汇总（连续同标合并显示）。更改合入磁盘的最新版本后即时生效。
    internal sealed class HolidayOverrideForm : ThemedDialog
    {
        private const int DialogWidth = 480, CalendarTop = 88, CalendarHeight = 240;
        private const int CalendarBottom = CalendarTop + CalendarHeight, FooterHeight = 56;
        private const int SummaryRowHeight = 32, MaxSummaryRows = 3;
        private Panel _top;             // ‹ 年月 › + 画笔 chips（自绘）
        private Panel _cal;             // 月历编辑区（自绘）
        private Panel _list;            // 只读汇总（连续同标合并显示）
        private RoundButton _edit;
        private Label _tip;
        private readonly List<HolidayOverrideEntry> _ranges = new List<HolidayOverrideEntry>();
        private HolidayOverrides.Snapshot _snapshot;
        private string _loadError;
        private DateTime _viewMonth;    // 月历当前月（该月 1 号）
        private int _brush;             // 画笔：0=标休 1=标班 2=清除
        private int _hotCell = -1;      // 月历悬停格（0..41，-1 无）
        private int _hotTool = -1;      // 顶栏悬停：0..2=画笔 3=‹ 4=›

        private static readonly string[] WeekNames = { "一", "二", "三", "四", "五", "六", "日" };

        public HolidayOverrideForm()
            : base("节假日配置", DialogWidth, CalendarBottom + FooterHeight)
        {
            DateTime today = MainClock.Now.Date;
            _viewMonth = new DateTime(today.Year, today.Month, 1);
            LoadFile();
            BuildForm();
            RebuildList();
        }

        private void LoadFile()
        {
            try
            {
                ShowSnapshot(HolidayOverrides.Read(CalendarData.OverrideFilePath));
                _loadError = null;
            }
            catch (Exception ex)
            {
                _snapshot = null;
                _ranges.Clear();
                _loadError = ex.Message;
            }
        }

        private void ShowSnapshot(HolidayOverrides.Snapshot snapshot)
        {
            _snapshot = snapshot;
            _ranges.Clear();
            HolidayOverrideEntry last = null;
            foreach (var day in new SortedDictionary<DateTime, string>(snapshot.Days))
            {
                bool work = day.Value == "班";
                if (last != null && last.Work == work && (day.Key - last.End).Days == 1)
                    last.End = day.Key;
                else
                {
                    last = new HolidayOverrideEntry { Work = work, Start = day.Key, End = day.Key };
                    _ranges.Add(last);
                }
            }
        }

        // ---------- 布局 ----------

        private void BuildForm()
        {
            _top = new DbPanel();
            int pad = Scale(16), width = ClientSize.Width - 2 * pad;
            _top.SetBounds(pad, Scale(46), width, Scale(36));
            _top.BackColor = P.Back;
            _top.Cursor = Cursors.Hand;
            _top.Paint += TopPaint;
            _top.MouseMove += TopMove;
            _top.MouseLeave += delegate { if (_hotTool != -1) { _hotTool = -1; _top.Invalidate(); } };
            _top.MouseClick += TopClick;
            Controls.Add(_top);

            _cal = new DbPanel();
            _cal.SetBounds(pad, Scale(CalendarTop), width, Scale(CalendarBottom) - Scale(CalendarTop));
            _cal.BackColor = P.Dark ? Color.FromArgb(40, 40, 40) : Color.FromArgb(250, 250, 250);
            _cal.Paint += CalPaint;
            _cal.MouseMove += CalMove;
            _cal.MouseLeave += delegate { SetHotCell(-1); };
            _cal.MouseClick += CalClick;
            Controls.Add(_cal);

            _list = new DbPanel { BackColor = P.Back, AutoScroll = true, AccessibleName = "自定义休班汇总" };
            _list.SetBounds(pad, _cal.Bottom + Scale(8), width, 0);
            _list.Paint += PaintSummary;
            Controls.Add(_list);

            _tip = new Label {
                Text = "选「休」或「班」后点击日期，再点一次取消。",
                Font = _fSub, ForeColor = P.Sub, TextAlign = ContentAlignment.MiddleLeft
            };
            Controls.Add(_tip);
            _edit = NewBtn("文本编辑", 96, false);
            _edit.TabStop = true;
            _edit.Click += delegate
            {
                try
                {
                    CalendarData.EnsureOverrideFile();
                    Process.Start("notepad.exe", "\"" + CalendarData.OverrideFilePath + "\"");
                    Close(); // 文本改动不在本窗跟踪，关闭后重新打开即见最新
                }
                catch (Exception ex) { MessageBox.Show("打开文本失败：" + ex.Message, Text); }
            };
            Controls.Add(_edit);
        }

        // 月历和工具栏位置固定，只在下方按实际分组数展开汇总。
        private void LayoutSummary(int height)
        {
            int extra = height == 0 ? 0 : 8 + height;
            ResizeTo(DialogWidth, CalendarBottom + extra + FooterHeight);
            _list.Height = Scale(height);
            _list.Visible = height > 0;
            _edit.Location = new Point(_cal.Right - _edit.Width, ClientSize.Height - Scale(13) - _edit.Height);
            _tip.SetBounds(_cal.Left, _edit.Top, _edit.Left - _cal.Left - Scale(8), _edit.Height);
        }

        // ---------- 顶栏：翻月 + 画笔 ----------

        private Rectangle TopPrev() { return new Rectangle(0, Scale(2), Scale(32), Scale(32)); }
        private Rectangle TopNext() { return new Rectangle(Scale(152), Scale(2), Scale(32), Scale(32)); }
        private Rectangle TopTitle()
        {
            int center = (TopPrev().Right + TopNext().Left) / 2, width = Scale(112);
            return new Rectangle(center - width / 2, 0, width, _top.Height);
        }

        private Rectangle TopChip(int i)   // 0=休 1=班 2=清除（右侧从右往左排）
        {
            int x = _top.Width;
            x -= Scale(56);
            if (i == 2) return new Rectangle(x, Scale(4), Scale(56), Scale(28));
            x -= Scale(6) + Scale(44);
            if (i == 1) return new Rectangle(x, Scale(4), Scale(44), Scale(28));
            x -= Scale(6) + Scale(44);
            return new Rectangle(x, Scale(4), Scale(44), Scale(28));
        }

        private void TopPaint(object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (_hotTool == 3)
                using (SolidBrush b = new SolidBrush(P.Hover))
                    g.FillPath(b, UiDraw.RoundedPath(TopPrev(), Scale(6)));
            if (_hotTool == 4)
                using (SolidBrush b = new SolidBrush(P.Hover))
                    g.FillPath(b, UiDraw.RoundedPath(TopNext(), Scale(6)));
            TextRenderer.DrawText(g, "‹", _fClose, TopPrev(), P.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "›", _fClose, TopNext(), P.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, _viewMonth.ToString("yyyy年M月"), _fTitle, TopTitle(), P.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            string[] names = { "休", "班", "清除" };
            for (int i = 0; i < 3; i++)
            {
                Rectangle r = TopChip(i);
                bool sel = _brush == i;
                Color bg, fg;
                if (sel)
                {
                    bg = i == 0 ? P.RestFg : i == 1 ? P.WorkFg : P.Sub;
                    fg = PanelPalette.ContrastText(bg);
                }
                else
                {
                    bg = _hotTool == i ? PanelPalette.Blend(P.BtnBg, P.Text, 0.12f) : P.BtnBg;
                    fg = P.Text;
                }
                DrawChip(g, r, names[i], bg, fg);
            }
        }

        private void TopMove(object s, MouseEventArgs e)
        {
            int hot = -1;
            for (int i = 0; i < 3; i++)
                if (TopChip(i).Contains(e.Location)) { hot = i; break; }
            if (hot == -1 && TopPrev().Contains(e.Location)) hot = 3;
            if (hot == -1 && TopNext().Contains(e.Location)) hot = 4;
            if (hot != _hotTool) { _hotTool = hot; _top.Invalidate(); }
        }

        private void TopClick(object s, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            for (int i = 0; i < 3; i++)
                if (TopChip(i).Contains(e.Location)) { _brush = i; _top.Invalidate(); return; }
            int step = TopPrev().Contains(e.Location) ? -1 : TopNext().Contains(e.Location) ? 1 : 0;
            if (step == 0) return;
            _viewMonth = _viewMonth.AddMonths(step);
            SetHotCell(-1);
            _top.Invalidate();
            _cal.Invalidate();
        }

        // ---------- 月历编辑区 ----------

        private int MonthOffset { get { return ((int)_viewMonth.DayOfWeek + 6) % 7; } } // 周一=0
        private int WeekCount { get { return (MonthOffset + DateTime.DaysInMonth(_viewMonth.Year, _viewMonth.Month) + 6) / 7; } }
        private int WeekWidth { get { return Settings.ShowWeekNumbers ? Scale(30) : 0; } }

        private Rectangle CalCell(int i)
        {
            int col = i % 7, row = i / 7, weeks = WeekCount;
            int pad = Scale(4), gap = Scale(2), top = Scale(26);
            int left = pad + WeekWidth;
            int width = _cal.Width - left - pad, height = _cal.Height - top - pad;
            // 按边界等分，四至六周的月份都填满月历，缩放取整余量不积到最后一列。
            return Rectangle.FromLTRB(left + col * width / 7 + gap, top + row * height / weeks + gap,
                left + (col + 1) * width / 7 - gap, top + (row + 1) * height / weeks - gap);
        }

        // 周数与当行公历日期共用上下边界，首尾不满一周时也按周一计算。
        private Rectangle WeekCell(int row)
        {
            Rectangle monday = CalCell(row * 7);
            return new Rectangle(Scale(4), monday.Top, WeekWidth, monday.Height);
        }

        private DateTime CellDate(int i)
        {
            return _viewMonth.AddDays(i - MonthOffset);
        }

        private void CalPaint(object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            const TextFormatFlags center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
            for (int c = Settings.ShowWeekNumbers ? -1 : 0; c < 7; c++)
            {
                Rectangle cell = c < 0 ? WeekCell(0) : CalCell(c);
                Rectangle hr = new Rectangle(cell.X, Scale(2), cell.Width, Scale(24));
                TextRenderer.DrawText(g, c < 0 ? "周" : WeekNames[c], _fSub, hr, P.Sub, center);
            }
            if (Settings.ShowWeekNumbers)
            {
                for (int row = 0; row < WeekCount; row++)
                    TextRenderer.DrawText(g, CalendarData.IsoWeek(CellDate(row * 7)).ToString(),
                        _fSub, WeekCell(row), P.Sub, center);
            }
            DateTime today = MainClock.Now.Date;
            for (int i = 0; i < 7 * WeekCount; i++)
            {
                Rectangle r = CalCell(i);
                DateTime d = CellDate(i);
                if (d.Month != _viewMonth.Month) continue;
                bool todayCell = d == today;
                if (i == _hotCell && !todayCell)
                    using (SolidBrush b = new SolidBrush(P.Hover))
                        g.FillPath(b, UiDraw.RoundedPath(r, Scale(6)));
                if (todayCell)
                    using (SolidBrush b = new SolidBrush(P.SelBg))
                        g.FillPath(b, UiDraw.RoundedPath(r, Scale(6)));
                bool weekend = i % 7 >= 5;
                TextRenderer.DrawText(g, d.Day.ToString(), _fText, r, weekend ? P.Red : P.Text, center);
                string mark = _snapshot == null ? null : _snapshot.Badge(d);
                if (mark != null)
                {
                    int badge = Scale(18);
                    DrawChip(g, new Rectangle(r.Right - badge - Scale(1), r.Top + (r.Height - badge) / 2, badge, badge),
                        mark, mark == "班" ? P.WorkBg : P.RestBg, mark == "班" ? P.WorkFg : P.RestFg);
                }
                if (todayCell)
                    using (Pen pen = new Pen(P.Accent))
                        g.DrawPath(pen, UiDraw.RoundedPath(r, Scale(6)));
            }
        }

        private int CellAt(Point point)
        {
            int first = MonthOffset, end = first + DateTime.DaysInMonth(_viewMonth.Year, _viewMonth.Month);
            for (int i = first; i < end; i++)
                if (CalCell(i).Contains(point)) return i;
            return -1;
        }

        private void CalMove(object s, MouseEventArgs e)
        {
            SetHotCell(CellAt(e.Location));
        }

        private void SetHotCell(int hot)
        {
            if (hot == _hotCell) return;
            _hotCell = hot;
            _cal.Cursor = hot >= 0 ? Cursors.Hand : Cursors.Default;
            _cal.Invalidate();
        }

        private void CalClick(object s, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            int cell = CellAt(e.Location);
            if (cell >= 0) ApplyBrush(CellDate(cell));
        }

        // 画笔应用：点格标休/班，同标再点一次取消，「清除」擦除
        private void ApplyBrush(DateTime d)
        {
            if (_snapshot == null) return;
            string chosen = _brush == 0 ? "休" : _brush == 1 ? "班" : null;
            string desired = chosen == _snapshot.Badge(d) ? null : chosen;
            try
            {
                HolidayOverrides.Snapshot latest;
                bool applied = HolidayOverrides.TrySet(CalendarData.OverrideFilePath, _snapshot, d, desired, out latest);
                ShowSnapshot(latest);
                CalendarData.ReloadOverrides();
                RebuildList();
                _cal.Invalidate();
                if (!applied) MessageBox.Show(this, "此日期已被其他程序修改。请核对当前标记后再编辑。", Text);
            }
            catch (Exception ex) { MessageBox.Show(this, "无法保存节假日配置。\n" + ex.Message, Text); }
        }

        // ---------- 只读汇总（连续同标合并显示） ----------

        private void RebuildList()
        {
            while (_list.Controls.Count > 0) _list.Controls[0].Dispose();
            if (_loadError != null)
            {
                LayoutSummary(64);
                var retry = NewBtn("重试读取", 96, false);
                retry.TabStop = true;
                retry.Location = new Point(_list.Width - retry.Width, (_list.Height - retry.Height) / 2);
                retry.Click += delegate { LoadFile(); RebuildList(); _cal.Invalidate(); };
                var error = new Label {
                    Text = "无法读取节假日配置。\n" + _loadError, Font = _fSub, ForeColor = P.Red,
                    AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft,
                    Size = new Size(retry.Left - Scale(12), _list.Height)
                };
                _list.Controls.Add(error);
                _list.Controls.Add(retry);
                return;
            }
            LayoutSummary(Math.Min(_ranges.Count, MaxSummaryRows) * SummaryRowHeight);
            _list.AutoScrollMinSize = new Size(0, Scale(_ranges.Count * SummaryRowHeight));
            _list.Invalidate();
        }

        private void PaintSummary(object sender, PaintEventArgs e)
        {
            if (_loadError != null) return;
            int h = Scale(SummaryRowHeight), offset = _list.AutoScrollPosition.Y;
            for (int i = -offset / h; i < _ranges.Count; i++)
            {
                int y = offset + i * h;
                if (y >= _list.ClientSize.Height) break;
                HolidayOverrideEntry entry = _ranges[i];
                bool work = entry.Work;
                DrawChip(e.Graphics, new Rectangle(Scale(4), y + (h - Scale(20)) / 2, Scale(32), Scale(20)),
                    work ? "班" : "休", work ? P.WorkBg : P.RestBg, work ? P.WorkFg : P.RestFg);
                string dates = entry.Start.ToString("yyyy-MM-dd");
                if (entry.End != entry.Start) dates += "  –  " + entry.End.ToString("yyyy-MM-dd");
                Rectangle text = new Rectangle(Scale(44), y, _list.ClientSize.Width - Scale(52), h);
                TextRenderer.DrawText(e.Graphics, dates, _fText, text, P.Text, TextFormatFlags.VerticalCenter);
                string days = ((entry.End - entry.Start).Days + 1) + " 天";
                TextRenderer.DrawText(e.Graphics, days, _fSub, text, P.Sub, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
            }
        }
    }
}
