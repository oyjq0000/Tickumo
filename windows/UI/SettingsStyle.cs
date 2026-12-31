using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ChinaClock
{
    // 字号按 96 DPI 逻辑像素定义，由窗口持有并释放字体。
    internal static class SettingsStyle
    {
        internal static void DrawCheck(Graphics g, Rectangle rect, PanelPalette p, bool selected, bool enabled)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill = !enabled ? p.Hover : selected ? p.ActionFill : p.Back;
            Color edge = !enabled ? p.FieldBorder : selected && PanelPalette.Contrast(fill, p.Back) >= 2 ? fill : p.Sub;
            using (var path = UiDraw.RoundedPath(rect, Math.Max(2, rect.Height / 4)))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(edge))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
            if (!selected) return;
            float n = rect.Width - 1;
            using (var pen = new Pen(enabled ? PanelPalette.ButtonInk(fill) : p.Sub, n / 8))
                g.DrawLines(pen, new[] {
                    new PointF(rect.X + n * .21f, rect.Y + n * .51f),
                    new PointF(rect.X + n * .43f, rect.Y + n * .74f),
                    new PointF(rect.X + n * .81f, rect.Y + n * .29f)
                });
        }

        internal static Font Title(Func<int, int> scale) { return new Font("Microsoft YaHei UI", scale(18), FontStyle.Bold, GraphicsUnit.Pixel); }
        internal static Font Heading(Func<int, int> scale) { return new Font("Microsoft YaHei UI", scale(14), FontStyle.Bold, GraphicsUnit.Pixel); }
        internal static Font Body(Func<int, int> scale) { return new Font("Microsoft YaHei UI", scale(13), GraphicsUnit.Pixel); }
        internal static Font Caption(Func<int, int> scale) { return new Font("Microsoft YaHei UI", scale(12), GraphicsUnit.Pixel); }
    }

    // 保留原生键盘与辅助功能。即时开关用滑钮，复选列表和待确认的选项用方框。
    internal sealed class SettingsCheck : CheckBox
    {
        private readonly PanelPalette _p;
        private readonly Func<int, int> _scale;
        private readonly bool _toggle;

        internal SettingsCheck(PanelPalette palette, Func<int, int> scale, bool toggle = false)
        {
            _toggle = toggle;
            _p = palette;
            _scale = scale;
            Cursor = Cursors.Hand;
            DoubleBuffered = true;
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            if (_scale == null) return base.GetPreferredSize(proposedSize);
            int width = Text.Length == 0 ? 0 : TextRenderer.MeasureText(Text, Font).Width + _scale(6);
            return new Size(_scale(_toggle ? 40 : 18) + width, Math.Max(_scale(_toggle ? 26 : 20), Font.Height + _scale(2)));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            // CheckBox 的自绘路径复用不透明缓冲区。先覆盖整块背景，避免切页后透出上一行的字。
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool right = CheckAlign == ContentAlignment.MiddleRight;
            int w = _scale(_toggle ? 36 : 15);
            int x = right ? Width - w - _scale(2) : _scale(2);
            if (_toggle) DrawSwitch(g, x, w);
            else SettingsStyle.DrawCheck(g, new Rectangle(x, (Height - w) / 2, w, w), _p, Checked, Enabled);
            if (Text.Length > 0)
            {
                int start = right ? 0 : w + _scale(8);
                TextRenderer.DrawText(g, Text, Font, new Rectangle(start, 0, Width - w - _scale(8), Height),
                    Enabled ? ForeColor : _p.Sub, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, ClientRectangle, _p.Text, BackColor);
        }

        private void DrawSwitch(Graphics g, int x, int w)
        {
            int h = _scale(20), margin = _scale(3);
            int y = (Height - h) / 2;
            Color track = Checked ? _p.ActionFill : _p.BtnBg;
            Color edge = Checked && PanelPalette.Contrast(track, BackColor) >= 2 ? track : _p.Sub;
            Color dot = Checked ? PanelPalette.ButtonInk(track) : _p.Sub;
            if (!Enabled)
            {
                track = PanelPalette.Blend(BackColor, track, .44f);
                edge = PanelPalette.Blend(BackColor, edge, .42f);
                dot = PanelPalette.Blend(track, dot, .52f);
            }
            using (var path = UiDraw.RoundedPath(new Rectangle(x, y, w, h), h / 2))
            using (var brush = new SolidBrush(track))
            using (var pen = new Pen(edge))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
            using (var brush = new SolidBrush(dot))
                g.FillEllipse(brush, x + margin + (Checked ? w - h : 0), y + margin, h - 2 * margin - 1, h - 2 * margin - 1);
        }
    }

    internal sealed class SettingsList : CheckedListBox
    {
        private readonly PanelPalette _p;
        private readonly int _size;
        internal SettingsList(PanelPalette palette, Func<int, int> scale)
        {
            _p = palette;
            _size = scale(15);
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= Items.Count) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            var rect = e.Bounds;
            using (var fill = new SolidBrush(selected ? _p.SelBg : BackColor)) e.Graphics.FillRectangle(fill, rect);
            int pad = _size / 2;
            SettingsStyle.DrawCheck(e.Graphics, new Rectangle(rect.X + pad, rect.Y + (rect.Height - _size) / 2, _size, _size),
                _p, GetItemChecked(e.Index), Enabled);
            int left = _size + pad * 2;
            TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font,
                new Rectangle(rect.Left + left, rect.Top, rect.Width - left, rect.Height), _p.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            if (Focused && selected && ShowFocusCues) e.DrawFocusRectangle();
        }
    }

    // 保留 TrackBar 的鼠标命中区域、拖动和方向键，仅按原生滑块位置重绘。
    internal sealed class SettingsSlider : TrackBar
    {
        private readonly PanelPalette _p;
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { internal int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr param, out Rect rect);

        internal SettingsSlider(PanelPalette palette)
        {
            _p = palette;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
            ValueChanged += delegate { Invalidate(); };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            const int GetThumbRect = 0x0400 + 25;
            Rect thumb;
            SendMessage(Handle, GetThumbRect, IntPtr.Zero, out thumb);
            int x = (thumb.Left + thumb.Right) / 2, y = Height / 2;
            int r = Math.Max(4, Height / 3), stroke = Math.Max(2, Height / 6);
            Color accent = PanelPalette.Contrast(_p.Accent, _p.Back) >= 2 ? _p.Accent : _p.Link;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var track = new Pen(_p.FieldBorder, stroke))
            using (var active = new Pen(accent, stroke))
            using (var dot = new SolidBrush(accent))
            {
                g.DrawLine(track, r, y, Width - r, y);
                g.DrawLine(active, r, y, x, y);
                g.FillEllipse(dot, x - r, y - r, 2 * r, 2 * r);
            }
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle, _p.Text, BackColor);
        }
    }
}
