using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed partial class DesktopWidgetForm
    {
        private AnchorStyles _resizeEdge, _hoverEdge;
        private Rectangle _resizeStart;
        private float _scaleX, _scaleY;
        private int _baseHeight = 106, _monthRows;

        private int Dip(int n) { return (int)Math.Round(n * _dpi); }
        private int X(int n) { return (int)Math.Round(n * _scaleX); }
        private int Y(int n) { return (int)Math.Round(n * _scaleY); }

        // 允许单轴拉伸。所有热区与内容共用坐标系，字体、图标和圆角保持等比。
        private void ApplyMetrics(Size size, bool manual)
        {
            bool grid = _kind == WidgetKind.Month && _view == 0 && _monthRows > 0;
            LunarGrid = grid && (manual
                ? size.Width >= Dip(320) && size.Height >= Dip(90 + 48 * _monthRows)
                : _style.Size >= 115);
            _logicalHeight = LunarGrid ? 90 + 48 * _monthRows : _baseHeight;
            _extraLines = 0;
            if (manual)
            {
                // 拉高时先利用多出来的纵向空间显示整行，再把剩余空间均分给各行。
                int spare = (int)Math.Round(size.Height / _dpi) - _baseHeight;
                if (spare > 0 && _kind == WidgetKind.Month && _view > 0)
                {
                    _extraLines = Math.Min(spare / (26 * _view), Math.Max(0, _schedule.Count == 0 ? 0 :
                        _schedule.Max(items => items.Count) - (_view == 3 ? 2 : 1)));
                    _logicalHeight += _extraLines * 26 * _view;
                }
                if (spare > 0 && _kind == WidgetKind.Today && _expanded && _coming.Count > 3)
                {
                    _extraLines = Math.Min(spare / 33, _coming.Count - 3);
                    _logicalHeight += _extraLines * 33;
                }
                _scaleX = size.Width / 288f;
                _scaleY = size.Height / (float)_logicalHeight;
                _scale = Math.Min(_scaleX, _scaleY);
            }
            else _scaleX = _scaleY = _scale = _dpi * _style.Size / 100f;
        }

        // 预设最小档为 85%。内容变多时临时增高，保留用户选定的尺寸供收起后恢复。
        private Size MinimumCardSize()
        {
            return new Size((int)Math.Round(288 * _dpi * .85), (int)Math.Round(_baseHeight * _dpi * .85));
        }

        private Size MeasureCard(Rectangle work)
        {
            var preferred = _style.ManualSize;
            Size size;
            if (preferred.IsEmpty)
            {
                ApplyMetrics(Size.Empty, false);
                size = new Size(S(288), S(_logicalHeight));
            }
            else
            {
                var min = MinimumCardSize();
                size = new Size(Math.Max(min.Width, Dip(preferred.Width)), Math.Max(min.Height, Dip(preferred.Height)));
            }
            var fit = new Size(Math.Min(work.Width, size.Width), Math.Min(work.Height, size.Height));
            if (!preferred.IsEmpty || size != fit) ApplyMetrics(fit, true);
            return fit;
        }

        internal static AnchorStyles ResizeHit(Size size, Point p, int border, int corner)
        {
            int right = size.Width - 1 - p.X, bottom = size.Height - 1 - p.Y;
            if (p.X < 0 || p.Y < 0 || right < 0 || bottom < 0) return AnchorStyles.None;
            int dx = Math.Min(p.X, right), dy = Math.Min(p.Y, bottom);
            // 圆角区域的可见边界向内缩进，给对角拖动多留几像素。
            if (dx >= border && dy >= border && !(dx < corner && dy < corner && dx + dy < corner))
                return AnchorStyles.None;
            AnchorStyles edge = AnchorStyles.None;
            if (dx < corner) edge |= p.X < right ? AnchorStyles.Left : AnchorStyles.Right;
            if (dy < corner) edge |= p.Y < bottom ? AnchorStyles.Top : AnchorStyles.Bottom;
            return edge;
        }

        private AnchorStyles EdgeAt(Point p)
        {
            if (_folded || _style == null || (_style.ClickThrough && !_peek)) return AnchorStyles.None;
            int corner = Math.Max(Dip(16), S(_style.Radius));
            return ResizeHit(ClientSize, p, Dip(6), corner);
        }

        private void HoverEdge(AnchorStyles edge)
        {
            if (_hoverEdge == edge) return;
            _hoverEdge = edge;
            switch (edge)
            {
                case AnchorStyles.Left:
                case AnchorStyles.Right: Cursor = Cursors.SizeWE; break;
                case AnchorStyles.Bottom:
                case AnchorStyles.Top: Cursor = Cursors.SizeNS; break;
                case AnchorStyles.Left | AnchorStyles.Top:
                case AnchorStyles.Right | AnchorStyles.Bottom: Cursor = Cursors.SizeNWSE; break;
                case AnchorStyles.Left | AnchorStyles.Bottom:
                case AnchorStyles.Right | AnchorStyles.Top: Cursor = Cursors.SizeNESW; break;
                default: Cursor = Cursors.Default; break;
            }
            Invalidate();
        }

        private void DrawResizeHint(Graphics g)
        {
            if (_hoverEdge == AnchorStyles.None) return;
            int inset = Math.Max(1, Dip(2));
            var rect = Rectangle.Inflate(ClientRectangle, -inset, -inset);
            using (var pen = new Pen(Color.FromArgb(_dragging ? 230 : 165, P.Accent), Math.Max(1, Dip(2))))
            using (var outline = UiDraw.RoundedPath(rect, Math.Max(0, S(_style.Radius) - inset)))
                g.DrawPath(pen, outline);
        }

        // 按下时的屏幕矩形是整次手势的基准，触到最小尺寸后往回拖不会跳动。
        internal static Rectangle ResizeBounds(Rectangle start, AnchorStyles edge, Point delta, Size min, Rectangle work)
        {
            int l = start.Left, t = start.Top, r = start.Right, b = start.Bottom;
            if ((edge & AnchorStyles.Left) != 0) l = Math.Max(work.Left, Math.Min(r - min.Width, l + delta.X));
            if ((edge & AnchorStyles.Right) != 0) r = Math.Min(work.Right, Math.Max(l + min.Width, r + delta.X));
            if ((edge & AnchorStyles.Top) != 0) t = Math.Max(work.Top, Math.Min(b - min.Height, t + delta.Y));
            if ((edge & AnchorStyles.Bottom) != 0) b = Math.Min(work.Bottom, Math.Max(t + min.Height, b + delta.Y));
            return Rectangle.FromLTRB(l, t, r, b);
        }

        private void ResizeCard(int dx, int dy)
        {
            var next = ResizeBounds(_resizeStart, _resizeEdge, new Point(dx, dy), MinimumCardSize(), _work);
            if (next == Bounds) return;
            _moved = true;
            ApplyMetrics(next.Size, true);
            Bounds = next;
            Fold(false);
        }

        private void FinishResize(bool commit)
        {
            _resizeEdge = AnchorStyles.None;
            HoverEdge(AnchorStyles.None);
            if (!_moved) return;
            if (!commit || Bounds == _resizeStart)
            {
                ClientSize = MeasureCard(_work);
                Reposition(_resizeStart.Location);
                return;
            }
            Size requested = new Size((int)Math.Round(Width / _dpi), (int)Math.Round(Height / _dpi));
            _style.ManualSize = Settings.Widgets.Styles[Index].ManualSize = requested;
            ClientSize = MeasureCard(_work);
            Reposition(Location);
            _clock.SaveWidgetSize(this, _resizeStart);
        }
    }
}
