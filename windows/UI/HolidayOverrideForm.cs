using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace ChinaClock
{
    // 节假日配置条目（月历点选式编辑，展开为单日）
    internal class HolidayOverrideEntry
    {
        public bool Work;       // true=班 false=休
        public DateTime Start, End;
    }

    // 节假日配置：月历点选式编辑——顶部选画笔（休/班/清除），点日历格即标记、同标再点取消；
    // 下方为只读汇总（连续同标合并显示）。更改合入磁盘的最新版本后即时生效。
    internal sealed class HolidayOverrideForm : ThemedDialog
    {
        private Panel _top;             // ‹ 年月 › + 画笔 chips（自绘）
        private Panel _cal;             // 月历编辑区（自绘）
        private Panel _list;            // 只读汇总（连续同标合并显示）
        private List<HolidayOverrideEntry> _items = new List<HolidayOverrideEntry>();
        private HolidayOverrides.Snapshot _snapshot;
        private string _loadError;
        private DateTime _viewMonth;    // 月历当前月（该月 1 号）
        private int _brush;             // 画笔：0=标休 1=标班 2=清除
        private int _hotCell = -1;      // 月历悬停格（0..41，-1 无）
        private int _hotTool = -1;      // 顶栏悬停：0..2=画笔 3=‹ 4=›

        private static readonly string[] WeekNames = { "一", "二", "三", "四", "五", "六", "日" };

        public HolidayOverrideForm()
            : base("节假日配置", 560, 640)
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
                _items.Clear();
                _loadError = ex.Message;
            }
        }

        private void ShowSnapshot(HolidayOverrides.Snapshot snapshot)
        {
            _snapshot = snapshot;
            _items.Clear();
            foreach (KeyValuePair<DateTime, string> day in snapshot.Days)
                _items.Add(new HolidayOverrideEntry { Work = day.Value == "班", Start = day.Key, End = day.Key });
        }

        private HolidayOverrideEntry EntryAt(DateTime d)
        {
            return _items.Find(delegate(HolidayOverrideEntry e) { return e.Start == d.Date; });
        }

        // ---------- 布局 ----------

        private void BuildForm()
        {
            _top = new DbPanel();
            _top.Location = new Point(Scale(12), Scale(52));
            _top.Size = new Size(ClientSize.Width - Scale(24), Scale(36));
            _top.BackColor = P.Back;
            _top.Cursor = Cursors.Hand;
            _top.Paint += TopPaint;
            _top.MouseMove += TopMove;
            _top.MouseLeave += delegate { if (_hotTool != -1) { _hotTool = -1; _top.Invalidate(); } };
            _top.MouseClick += TopClick;
            Controls.Add(_top);

            _cal = new DbPanel();
            _cal.Location = new Point(Scale(12), Scale(96));
            _cal.Size = new Size(ClientSize.Width - Scale(24), Scale(300));
            _cal.BackColor = P.Dark ? Color.FromArgb(40, 40, 40) : Color.FromArgb(250, 250, 250);
            _cal.Cursor = Cursors.Hand;
            _cal.Paint += CalPaint;
            _cal.MouseMove += CalMove;
            _cal.MouseLeave += delegate { if (_hotCell != -1) { _hotCell = -1; _cal.Invalidate(); } };
            _cal.MouseClick += CalClick;
            Controls.Add(_cal);

            _list = new DbPanel();
            _list.Location = new Point(Scale(12), Scale(404));
            _list.Size = new Size(ClientSize.Width - Scale(24), ClientSize.Height - Scale(404) - Scale(48));
            _list.AutoScroll = true;
            _list.BackColor = P.Back;
            Controls.Add(_list);

            int by = ClientSize.Height - Scale(44);
            RoundButton txt = NewBtn("文本编辑…", 96, false);
            txt.Location = new Point(Scale(16), by);
            txt.Click += delegate
            {
                try
                {
                    CalendarData.EnsureOverrideFile();
                    Process.Start("notepad.exe", "\"" + CalendarData.OverrideFilePath + "\"");
                    Close(); // 文本改动不在本窗跟踪，关闭后重新打开即见最新
                }
                catch (Exception ex) { MessageBox.Show("打开文本失败：" + ex.Message, Text); }
            };
            Controls.Add(txt);
            Label tip = new Label();
            tip.Text = "选好画笔后在月历上点日期标记，再点一次取消；关闭走右上角 × 或 Esc";
            tip.Font = _fSub;
            tip.ForeColor = P.Sub;
            tip.BackColor = P.Back;
            tip.AutoSize = true;
            tip.Location = new Point(Scale(122), by + Scale(8));
            Controls.Add(tip);
        }

        // ---------- 顶栏：翻月 + 画笔 ----------

        private Rectangle TopPrev() { return new Rectangle(Scale(8), Scale(2), Scale(32), Scale(32)); }
        private Rectangle TopNext() { return new Rectangle(Scale(160), Scale(2), Scale(32), Scale(32)); }
        private Rectangle TopTitle() { return new Rectangle(Scale(44), 0, Scale(112), _top.Height); }

        private Rectangle TopChip(int i)   // 0=休 1=班 2=清除（右侧从右往左排）
        {
            int x = _top.Width - Scale(8);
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
                    fg = Color.White;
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
            if (TopPrev().Contains(e.Location)) { _viewMonth = _viewMonth.AddMonths(-1); _top.Invalidate(); _cal.Invalidate(); return; }
            if (TopNext().Contains(e.Location)) { _viewMonth = _viewMonth.AddMonths(1); _top.Invalidate(); _cal.Invalidate(); return; }
        }

        // ---------- 月历编辑区 ----------

        private int CalCellW() { return (_cal.Width - Scale(16)) / 7; }

        private Rectangle CalCell(int i)
        {
            int col = i % 7, row = i / 7;
            return new Rectangle(Scale(8) + col * CalCellW(), Scale(22) + row * Scale(46), CalCellW() - Scale(4), Scale(44));
        }

        private DateTime CellDate(int i)
        {
            DateTime first = new DateTime(_viewMonth.Year, _viewMonth.Month, 1);
            int offset = ((int)first.DayOfWeek + 6) % 7; // 周一=0
            return first.AddDays(i - offset);
        }

        private void CalPaint(object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int c = 0; c < 7; c++)
            {
                Rectangle hr = new Rectangle(Scale(8) + c * CalCellW(), Scale(2), CalCellW() - Scale(4), Scale(16));
                TextRenderer.DrawText(g, WeekNames[c], _fSub, hr, P.Sub,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            DateTime today = MainClock.Now.Date;
            for (int i = 0; i < 42; i++)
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
                Rectangle rNum = new Rectangle(r.X, r.Y + Scale(3), r.Width, Scale(18));
                bool weekend = i % 7 >= 5;
                TextRenderer.DrawText(g, d.Day.ToString(), _fText, rNum, weekend ? P.Red : P.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Top);
                HolidayOverrideEntry en = EntryAt(d);
                if (en != null)
                {
                    int bw = Scale(34);
                    DrawChip(g, new Rectangle(r.X + (r.Width - bw) / 2, r.Bottom - Scale(19), bw, Scale(15)),
                        en.Work ? "班" : "休", en.Work ? P.WorkBg : P.RestBg, en.Work ? P.WorkFg : P.RestFg);
                }
                if (todayCell)
                    using (Pen pen = new Pen(P.Accent))
                        g.DrawPath(pen, UiDraw.RoundedPath(r, Scale(6)));
            }
        }

        private void CalMove(object s, MouseEventArgs e)
        {
            int hot = -1;
            for (int i = 0; i < 42; i++)
                if (CalCell(i).Contains(e.Location) && CellDate(i).Month == _viewMonth.Month) { hot = i; break; }
            if (hot != _hotCell) { _hotCell = hot; _cal.Invalidate(); }
        }

        private void CalClick(object s, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            for (int i = 0; i < 42; i++)
                if (CalCell(i).Contains(e.Location))
                {
                    DateTime d = CellDate(i);
                    if (d.Month == _viewMonth.Month) ApplyBrush(d);
                    return;
                }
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
            if (_list != null) { Controls.Remove(_list); _list.Dispose(); }
            _list = new DbPanel();
            _list.Location = new Point(Scale(12), Scale(404));
            _list.Size = new Size(ClientSize.Width - Scale(24), ClientSize.Height - Scale(404) - Scale(48));
            _list.AutoScroll = true;
            _list.BackColor = P.Back;
            Controls.Add(_list);
            _list.BringToFront();
            if (_loadError != null)
            {
                Label error = new Label { Text = "无法读取节假日配置。请处理错误后重试。\n" + _loadError, Font = _fSub, ForeColor = P.Red };
                error.SetBounds(Scale(16), Scale(8), _list.ClientSize.Width - Scale(32), Scale(54));
                _list.Controls.Add(error);
                RoundButton retry = NewBtn("重试读取", 96, false);
                retry.Location = new Point(Scale(16), Scale(68));
                retry.Click += delegate { LoadFile(); RebuildList(); _cal.Invalidate(); };
                _list.Controls.Add(retry);
                return;
            }
            _items.Sort(delegate(HolidayOverrideEntry a, HolidayOverrideEntry b) { return a.Start.CompareTo(b.Start); });
            Color rowLine = P.Dark ? Color.FromArgb(60, 60, 60) : Color.FromArgb(224, 224, 224);
            int y = Scale(6);
            int idx = 0;
            while (idx < _items.Count)
            {
                HolidayOverrideEntry first = _items[idx];
                DateTime end = first.End;
                int cnt = 1, j = idx + 1;
                while (j < _items.Count && _items[j].Work == first.Work && _items[j].Start == end.AddDays(1))
                {
                    end = _items[j].End;
                    cnt++;
                    j++;
                }
                Panel row = new DbPanel();
                row.Size = new Size(_list.ClientSize.Width - Scale(24), Scale(30));
                row.Location = new Point(Scale(10), y);
                row.BackColor = _list.BackColor;
                HolidayOverrideEntry capFirst = first;
                DateTime capEnd = end;
                int capCnt = cnt;
                row.Paint += delegate(object s2, PaintEventArgs e2)
                {
                    Graphics g = e2.Graphics;
                    DrawChip(g, new Rectangle(Scale(8), Scale(6), Scale(34), Scale(18)),
                        capFirst.Work ? "班" : "休", capFirst.Work ? P.WorkBg : P.RestBg, capFirst.Work ? P.WorkFg : P.RestFg);
                    string meta = capFirst.Start.ToString("yyyy-MM-dd")
                        + (capCnt > 1 ? " ~ " + capEnd.ToString("yyyy-MM-dd") : "")
                        + "（" + capCnt + " 天）";
                    TextRenderer.DrawText(g, meta, _fText,
                        new Rectangle(Scale(8) + Scale(44), 0, row.Width - Scale(16) - Scale(44), row.Height), P.Text,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                };
                _list.Controls.Add(row);
                y += Scale(34);
                idx = j;
            }
            if (_items.Count == 0)
            {
                Label empty = new Label();
                empty.Text = "暂无自定义配置——选好画笔后在月历上点选即可标记";
                empty.Font = _fSub;
                empty.ForeColor = P.Sub;
                empty.BackColor = _list.BackColor;
                empty.AutoSize = true;
                empty.Location = new Point(Scale(16), Scale(10));
                _list.Controls.Add(empty);
            }
            Label tail = new Label();
            tail.Size = new Size(1, Scale(10));
            tail.Location = new Point(0, y);
            _list.Controls.Add(tail);
        }

    }
}
