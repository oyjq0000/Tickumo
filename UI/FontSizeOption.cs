using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed class FontSizeOption : RadioButton
    {
        private readonly PanelPalette _palette;
        private readonly int _padding;
        private Font _sampleFont;
        private string _sample;
        private bool _hot;

        internal FontSizeOption(PanelPalette palette, int padding, string sample, Font sampleFont)
        {
            _palette = palette;
            _padding = padding;
            _sample = sample;
            _sampleFont = sampleFont;
            BackColor = palette.Back;
            ForeColor = palette.Text;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        internal void UpdateTimeSample(string sample, int pixels)
        {
            if (_sample == sample && _sampleFont.Size == pixels) return;
            _sample = sample;
            if (_sampleFont.Size != pixels)
            {
                Font previous = _sampleFont;
                _sampleFont = new Font("Segoe UI", pixels, FontStyle.Regular, GraphicsUnit.Pixel);
                previous.Dispose();
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill = Checked ? _palette.SelBg : _hot ? _palette.BtnBg : _palette.Back;
            Color stroke = Focused ? _palette.Sub : Checked ? _palette.Accent : _palette.Border;
            using (GraphicsPath outline = UiDraw.RoundedPath(new Rectangle(0, 0, Width - 1, Height - 1), _padding))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(stroke, Focused ? 2f : 1f))
            {
                g.FillPath(brush, outline);
                g.DrawPath(pen, outline);
            }

            const TextFormatFlags centered = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                                             TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            int captionHeight = TextRenderer.MeasureText(g, Text, Font).Height;
            var caption = new Rectangle(_padding, Height - _padding - captionHeight, Width - 2 * _padding, captionHeight);
            var sample = new Rectangle(_padding, _padding, caption.Width, caption.Top - _padding);
            TextRenderer.DrawText(g, _sample, _sampleFont, sample, _palette.Text, centered);
            TextRenderer.DrawText(g, Checked ? "✓ " + Text : Text, Font, caption, _palette.Text, centered);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hot = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _sampleFont.Dispose();
            base.Dispose(disposing);
        }
    }
}
