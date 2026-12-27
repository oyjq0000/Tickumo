using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed partial class ClockForm
    {
        private readonly Dictionary<DesktopWidgetForm, Point> _movingCards = new Dictionary<DesktopWidgetForm, Point>();
        private DesktopWidgetForm _magnet;
        private string _screenKey;
        private int _screenTick;
        private IntPtr _widgetForeground;
        private bool _onDesktop;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
        private static extern int WidgetWindowClass(IntPtr window, StringBuilder name, int length);

        private bool WatchWidgetScreens(IntPtr foreground)
        {
            if (foreground != _widgetForeground)
            {
                _widgetForeground = foreground;
                var name = new StringBuilder(64);
                WidgetWindowClass(foreground, name, name.Capacity);
                _onDesktop = foreground != IntPtr.Zero &&
                    (foreground == GetShellWindow() || name.ToString() == "WorkerW" || name.ToString() == "Progman");
                if (_onDesktop)
                    foreach (var card in _widgets) if (card != null) card.RestoreOnDesktop();
            }
            if (_screenKey == null || unchecked(Environment.TickCount - _screenTick) > 1000)
            {
                _screenTick = Environment.TickCount;
                string key = string.Join("|", Screen.AllScreens.Select(s => s.DeviceName + s.WorkingArea.ToString()));
                if (key != _screenKey && !_widgets.Any(c => c != null && (c.Dragging || c.MenuVisible)))
                {
                    _screenKey = key;
                    LayoutWidgets();
                }
            }
            return _onDesktop;
        }

        private List<DesktopWidgetForm> ColumnCards()
        {
            var w = Settings.Widgets;
            var order = w.Column;
            if (order == "" && w.Locations.All(p => !p.HasValue)) order = "012";
            return order.Select(c => _widgets[c - '0']).Where(i => i != null && !i.IsDisposed).ToList();
        }

        // 短屏放不下时从相邻列继续。展开、跨月只影响同一组，绝不保存临时折返坐标。
        // 折行后的位置不得与已放置的卡片相交；两侧都放不下时保持单列、允许向下溢出。
        internal static Point[] ArrangeColumn(Point origin, Rectangle work, Size[] sizes, int gap)
        {
            if (sizes.Length == 0) return new Point[0];
            int tallest = sizes.Sum(s => s.Height) + gap * (sizes.Length - 1);
            int width = sizes.Max(s => s.Width);
            var anchor = DesktopWidgetForm.Clamp(origin, new Size(width, Math.Min(tallest, work.Height)), work);
            int x = anchor.X, y = anchor.Y;
            var places = new Point[sizes.Length];
            var placed = new List<Rectangle>();
            bool overflow = false;
            for (int i = 0; i < sizes.Length; i++)
            {
                if (i > 0 && !overflow && y + sizes[i].Height > work.Bottom)
                {
                    int left = x - width - gap;
                    if (left >= work.Left) { x = left; y = work.Top; }
                    else
                    {
                        var side = DesktopWidgetForm.Clamp(new Point(x + width + gap, work.Top), sizes[i], work);
                        if (placed.Any(r => r.IntersectsWith(new Rectangle(side, sizes[i]))))
                            overflow = true;
                        else { x = side.X; y = work.Top; }
                    }
                }
                places[i] = overflow ? new Point(x, y) : DesktopWidgetForm.Clamp(new Point(x, y), sizes[i], work);
                placed.Add(new Rectangle(places[i], sizes[i]));
                y += sizes[i].Height + gap;
            }
            return places;
        }

        internal void LayoutWidgets()
        {
            if (_movingCards.Count > 0 || _widgets.Any(c => c != null && (c.Dragging || c.MenuVisible))) return;
            var group = ColumnCards();
            if (group.Count > 0)
            {
                var head = group[0];
                var work = Screen.FromPoint(head.Home).WorkingArea;
                foreach (var card in group) card.FitWorkArea(work);
                var start = head.Home;
                var places = ArrangeColumn(start, work, group.Select(c => c.Size).ToArray(), head.Gap);
                for (int i = 0; i < group.Count; i++)
                    group[i].Place(places[i], places[i].Y + group[i].Height > work.Bottom);
            }
            int next = 0;
            foreach (var card in _widgets)
            {
                if (card == null || card.IsDisposed) continue;
                if (!group.Contains(card))
                {
                    card.FitWorkArea(Screen.FromPoint(card.Home).WorkingArea);
                    Point pos = card.Home;
                    if (!Settings.Widgets.Locations[card.Index].HasValue || !card.DisplayAvailable)
                        pos.Y += next;
                    card.Place(pos);
                }
                next += card.Height + card.Gap;
            }
        }

        internal void MakeColumn(DesktopWidgetForm origin)
        {
            var cards = _widgets.Where(c => c != null).ToList();
            if (cards.Count == 0) return;
            Settings.Widgets.Column = "012";
            Point start = new Point(origin.Left, origin.Top - cards.TakeWhile(c => c != origin).Sum(c => c.Height + c.Gap));
            Rectangle work = Screen.FromControl(origin).WorkingArea;
            var places = ArrangeColumn(start, work, cards.Select(c => c.Size).ToArray(), origin.Gap);
            for (int i = 0; i < cards.Count; i++)
            {
                cards[i].Place(places[i], places[i].Y + cards[i].Height > work.Bottom);
                cards[i].RememberPosition();
            }
            Settings.Save();
        }

        internal void SaveWidgetSize(DesktopWidgetForm card, Rectangle before)
        {
            var group = ColumnCards();
            if (group.Contains(card))
            {
                // 仍按原顺序吸附。拖左边或上边时同步移动整列的锚点，使被拖动的边留在鼠标处。
                if (Settings.Widgets.Column == "") Settings.Widgets.Column = "012";
                var head = group[0];
                if (head != card)
                    head.Place(new Point(head.Left + card.Left - before.Left, head.Top + card.Top - before.Top));
                head.RememberPosition();
            }
            card.RememberPosition();
            LayoutWidgets();
            Settings.Save();
        }

        internal void BeginWidgetDrag(DesktopWidgetForm card, bool whole)
        {
            _movingCards.Clear();
            _magnet = null;
            var group = ColumnCards();
            if (whole && group.Contains(card))
                foreach (var peer in group) _movingCards[peer] = peer.Location;
            else _movingCards[card] = card.Location;
        }

        internal static Point SnapCard(Rectangle moving, Rectangle other, int gap, int tolerance, out bool stack)
        {
            Point pos = moving.Location;
            bool align = Math.Abs(moving.Left - other.Left) <= tolerance;
            if (align) pos.X = other.Left;
            else if (Math.Abs(moving.Right - other.Right) <= tolerance) pos.X = other.Right - moving.Width;
            else if (Math.Abs(moving.Left - other.Right - gap) <= tolerance) pos.X = other.Right + gap;
            else if (Math.Abs(moving.Right - other.Left + gap) <= tolerance) pos.X = other.Left - gap - moving.Width;
            stack = false;
            if (Math.Abs(moving.Top - other.Bottom - gap) <= tolerance)
            { pos.Y = other.Bottom + gap; stack = align; }
            else if (Math.Abs(moving.Bottom - other.Top + gap) <= tolerance)
            { pos.Y = other.Top - gap - moving.Height; stack = align; }
            else if (Math.Abs(moving.Top - other.Top) <= tolerance && !align) pos.Y = other.Top;
            return pos;
        }

        internal bool MoveWidget(DesktopWidgetForm card, Point pos, Rectangle work, int tolerance, bool snap)
        {
            _magnet = null;
            if (_movingCards.Count > 1)
            {
                var bounds = _movingCards.Select(p => new Rectangle(p.Value, p.Key.Size)).Aggregate(Rectangle.Union);
                Point origin = _movingCards[card];
                Point anchor = DesktopWidgetForm.Clamp(new Point(pos.X + bounds.X - origin.X, pos.Y + bounds.Y - origin.Y), bounds.Size, work);
                foreach (var pair in _movingCards)
                    pair.Key.Location = new Point(anchor.X + pair.Value.X - bounds.X, anchor.Y + pair.Value.Y - bounds.Y);
                return false;
            }
            Point raw = DesktopWidgetForm.Clamp(pos, card.Size, work);
            Point target = raw;
            if (snap)
            {
                foreach (var peer in _widgets)
                {
                    if (peer == null || peer == card || !work.IntersectsWith(peer.Bounds)) continue;
                    bool stack;
                    var candidate = SnapCard(new Rectangle(raw, card.Size), peer.Bounds, card.Gap, tolerance, out stack);
                    if (stack) { _magnet = peer; target = candidate; break; }
                    if (candidate != raw) target = candidate;
                }
            }
            card.Location = DesktopWidgetForm.Clamp(target, card.Size, work);
            return _magnet != null || target != raw;
        }

        internal void FinishWidgetDrag(DesktopWidgetForm card, bool commit)
        {
            var w = Settings.Widgets;
            var group = ColumnCards();
            if (commit)
            {
                if (_movingCards.Count == 1)
                {
                    group.Remove(card);
                    if (_magnet != null)
                    {
                        if (!group.Contains(_magnet)) { group.Clear(); group.Add(_magnet); }
                        int index = group.IndexOf(_magnet);
                        group.Insert(card.Top < _magnet.Top ? index : index + 1, card);
                    }
                    w.Column = group.Count > 1 ? new string(group.Select(c => c.Token).ToArray()) : "";
                }
                else w.Column = new string(group.Select(c => c.Token).ToArray());
                foreach (var c in _widgets)
                {
                    if (c == null) continue;
                    if (_movingCards.ContainsKey(c)) c.DockAfterDrag();
                    if (_movingCards.ContainsKey(c) || c == _magnet || !w.Locations[c.Index].HasValue) c.RememberPosition();
                }
            }
            else foreach (var pair in _movingCards) pair.Key.Place(pair.Value);
            _movingCards.Clear();
            _magnet = null;
            LayoutWidgets();
            if (commit) Settings.Save();
        }
    }
}
