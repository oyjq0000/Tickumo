using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed partial class IcsForm
    {
        private IcsSource _source;
        private IcsView _snapshot;
        private Panel _preview;
        private Label _status, _notice, _empty, _hint;
        private RoundButton _upcoming, _all, _back;
        private ListBox _events;
        private ToolTip _tip;
        private CalendarPanel _calendar;
        private bool _todayOnly;
        private int _hover = -1;

        private void ShowPreview(IcsSource source, bool added)
        {
            if (source == null || source.View == null) return;
            _source = source;
            _manage.Visible = false;
            Text = added ? "已添加订阅 · 日程预览" : "日程预览";
            _preview = new DbPanel { Bounds = _manage.Bounds, BackColor = P.Back };
            Controls.Add(_preview);
            _preview.Paint += delegate(object sender, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var brush = new SolidBrush(IcsSubscriptions.Colors[source.ColorIndex]))
                    e.Graphics.FillEllipse(brush, Scale(12), Scale(8), Scale(11), Scale(11));
            };
            Caption(_preview, source.Name, 32, 0, 332, 26, false);
            _status = Caption(_preview, "", 32, 26, 335, 22, true);
            _notice = Caption(_preview, "", 32, 48, 556, 22, true);
            _upcoming = ButtonAt(_preview, "", 374, 8, 112, false, delegate { Filter(true); });
            _all = ButtonAt(_preview, "", 494, 8, 100, false, delegate { Filter(false); });

            _events = new ListBox {
                AccessibleName = "订阅日程", BackColor = P.Back, ForeColor = P.Text, Font = _fText,
                BorderStyle = BorderStyle.None, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = Scale(40), FormattingEnabled = true
            };
            _tip = new ToolTip { InitialDelay = 400, ReshowDelay = 200 };
            _events.Disposed += delegate { _tip.Dispose(); };
            _events.Format += delegate(object sender, ListControlConvertEventArgs e)
            {
                var item = e.ListItem as AgendaItem;
                if (item != null) e.Value = Description(item);
            };
            _events.DrawItem += DrawEvent;
            _events.MouseMove += delegate(object sender, MouseEventArgs e) { HoverEvent(_events.IndexFromPoint(e.Location)); };
            _events.MouseLeave += delegate { HoverEvent(-1); };
            _events.MouseClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) OpenEvent(_events.IndexFromPoint(e.Location));
            };
            _preview.Controls.Add(_events);
            _empty = Caption(_preview, "", 20, 130, 564, 130, false);
            _empty.TextAlign = ContentAlignment.MiddleCenter;
            _hint = Caption(_preview, "点击日程可在月历中查看当天详情", 10, 382, 420, 31, true);
            _back = ButtonAt(_preview, "返回订阅", 484, 382, 110, false, BackToList);
            UpdatePreview();
            Invalidate();
        }

        private void UpdatePreview()
        {
            _status.Text = SyncStatus(_source);
            string warning = Warning(_source);
            _status.ForeColor = warning.Length > 0 || _source.Busy ? P.Sub : P.Good;
            _notice.ForeColor = warning.Length > 0 ? P.Red : P.Sub;
            var view = _source.View;
            _notice.Text = warning.Length > 0 ? warning
                : "同步范围  " + view.FirstDate.ToString("yyyy-MM-dd") + " 至 " + view.LastDate.ToString("yyyy-MM-dd");
            if (_snapshot == view) return;

            bool initial = _snapshot == null;
            _snapshot = view;
            int count = view.Upcoming().Count();
            _upcoming.Text = "今天起  " + count;
            _all.Text = "全部  " + view.Count;
            Filter(initial ? count > 0 : _todayOnly);
            if (_calendar != null && !_calendar.IsDisposed) _calendar.RefreshAgenda();
        }

        private void Filter(bool upcoming)
        {
            _todayOnly = upcoming;
            _upcoming.Primary = upcoming;
            _all.Primary = !upcoming;
            _upcoming.TextC = upcoming ? Color.White : P.Text;
            _all.TextC = upcoming ? P.Text : Color.White;
            _upcoming.Invalidate();
            _all.Invalidate();
            HoverEvent(-1);
            _events.BeginUpdate();
            try
            {
                _events.Items.Clear();
                _events.Items.AddRange((upcoming ? _snapshot.Upcoming() : _snapshot.Items).ToArray());
            }
            finally { _events.EndUpdate(); }
            bool empty = _events.Items.Count == 0;
            int rows = empty ? 2 : Math.Min(_events.Items.Count, 7);
            _events.SetBounds(Scale(10), Scale(82), Scale(584), _events.ItemHeight * rows);
            _empty.Bounds = _events.Bounds;
            FitList(_preview, _events, _hint, _back);
            _empty.Visible = empty;
            _events.Visible = _hint.Visible = !empty;
            _empty.Text = _snapshot.Count == 0 ? "当前显示范围内没有日程"
                : "今天起暂无日程，点击「全部」查看之前的安排";
            if (_events.Visible) { _events.TopIndex = 0; _events.Focus(); }
        }

        private static string Description(AgendaItem item)
        {
            return item.Date.ToString("yyyy-MM-dd") + " " + (item.Time ?? "全天")
                + (item.EndDate > item.Date ? " 至 " + item.EndDate.ToString("yyyy-MM-dd") : "") + "  " + item.Text;
        }

        private void HoverEvent(int index)
        {
            if (index == _hover) return;
            _hover = index;
            _events.Cursor = index < 0 ? Cursors.Default : Cursors.Hand;
            _tip.SetToolTip(_events, index < 0 ? "" : Description((AgendaItem)_events.Items[index]));
            _events.Invalidate();
        }

        private void DrawEvent(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _events.Items.Count) return;
            var item = (AgendaItem)_events.Items[e.Index];
            var date = _snapshot.DisplayDate(item, _todayOnly);
            Rectangle r = e.Bounds;
            Color bg = e.Index == _hover ? P.Hover : (e.State & DrawItemState.Selected) != 0 ? P.SelBg : P.Back;
            using (var brush = new SolidBrush(bg)) e.Graphics.FillRectangle(brush, r);
            using (var pen = new Pen(P.Border)) e.Graphics.DrawLine(pen, 0, r.Top, r.Right, r.Top);
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis
                | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            string day = date.ToString("yyyy-MM-dd  ddd", CultureInfo.GetCultureInfo("zh-CN"));
            string time = item.Date < date ? "进行中" : item.Time ?? "全天";
            if (item.EndDate > date) time += " 至 " + item.EndDate.ToString("MM-dd");
            TextRenderer.DrawText(e.Graphics, day, _fText, new Rectangle(Scale(8), r.Y, Scale(134), r.Height),
                date == _snapshot.Today ? P.Accent : P.Text, flags);
            TextRenderer.DrawText(e.Graphics, time, _fSub, new Rectangle(Scale(148), r.Y, Scale(100), r.Height), P.Sub, flags);
            TextRenderer.DrawText(e.Graphics, item.Text, _fText, new Rectangle(Scale(252), r.Y, r.Width - Scale(282), r.Height),
                P.Text, flags);
            TextRenderer.DrawText(e.Graphics, "›", _fClose, new Rectangle(r.Right - Scale(22), r.Y, Scale(18), r.Height),
                P.Sub, flags);
        }

        private void OpenEvent(int index)
        {
            if (index < 0 || index >= _events.Items.Count) return;
            DateTime date = _snapshot.DisplayDate((AgendaItem)_events.Items[index], _todayOnly);
            HoverEvent(-1);
            // An owned calendar can take focus inside the modal settings dialog.
            // Closing it leaves the subscription, selected row and scroll position intact.
            if (_calendar == null || _calendar.IsDisposed) _calendar = new CalendarPanel();
            _calendar.SelectDate(date);
            _calendar.OpenCard(date);
            if (!_calendar.Visible) _calendar.Show(this);
            _calendar.Activate();
        }

        private void BackToList()
        {
            if (_calendar != null && !_calendar.IsDisposed) _calendar.Close();
            _preview.Dispose();
            _source = null;
            _snapshot = null;
            _hover = -1;
            Text = "日历订阅（ICS）";
            _manage.Visible = true;
            Rebuild();
            Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (_source != null && keyData == Keys.Escape) { BackToList(); return true; }
            if (_source != null && keyData == Keys.Enter && _events.Focused)
            {
                OpenEvent(_events.SelectedIndex);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
