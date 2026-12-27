using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ChinaClock
{
    // 帮助是独立按钮，点击和键盘操作都不会切换相邻的设置。
    internal sealed class SettingsHelp : Button
    {
        private readonly PanelPalette _palette;
        private readonly int _pad;
        private ToolTip _tip;
        private bool _hot;
        private const TextFormatFlags HintFlags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;

        internal SettingsHelp(string title, string help, Font font, PanelPalette palette, Func<int, int> scale)
        {
            _palette = palette;
            _pad = scale(8);
            Font = font;
            AccessibleName = title + "说明";
            AccessibleDescription = help;
            Size = new Size(scale(24), scale(24));
            BackColor = palette.Back;
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
            DoubleBuffered = true;
            TabStop = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(_palette.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool active = _hot || (Focused && ShowFocusCues);
            Color ink = active ? PanelPalette.Blend(_palette.Accent, _palette.Text, 0.5f) : _palette.Sub;
            int inset = Math.Max(2, Width / 5);
            var ring = Rectangle.Inflate(ClientRectangle, -inset, -inset);
            if (active)
                using (var fill = new SolidBrush(_palette.SelBg)) g.FillEllipse(fill, ClientRectangle);
            using (var pen = new Pen(ink, Math.Max(1, Width / 24f))) g.DrawEllipse(pen, ring);
            TextRenderer.DrawText(g, "?", Font, ClientRectangle, ink, TextFormatFlags.NoPadding |
                TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private void ShowHint()
        {
            if (!IsHandleCreated || !Visible) return;
            if (_tip == null)
            {
                _tip = new ToolTip { OwnerDraw = true, ShowAlways = true, UseAnimation = false, UseFading = false };
                _tip.Popup += delegate(object sender, PopupEventArgs e)
                {
                    Size size = TextRenderer.MeasureText(AccessibleDescription, Font, new Size(_pad * 34, int.MaxValue), HintFlags);
                    e.ToolTipSize = new Size(size.Width + 2 * _pad, size.Height + 2 * _pad);
                };
                _tip.Draw += delegate(object sender, DrawToolTipEventArgs e)
                {
                    using (var bg = new SolidBrush(_palette.Back)) e.Graphics.FillRectangle(bg, e.Bounds);
                    ControlPaint.DrawBorder(e.Graphics, e.Bounds, _palette.Border, ButtonBorderStyle.Solid);
                    TextRenderer.DrawText(e.Graphics, AccessibleDescription, Font,
                        Rectangle.Inflate(e.Bounds, -_pad, -_pad), _palette.Text, HintFlags);
                };
            }
            _tip.Show(AccessibleDescription, this, 0, Height + _pad / 2, 10000);
        }

        private void HideHint()
        {
            if (_tip != null && IsHandleCreated) _tip.Hide(this);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hot = true; Invalidate(); }
        protected override void OnMouseHover(EventArgs e) { base.OnMouseHover(e); ShowHint(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hot = false; HideHint(); Invalidate(); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); ShowHint(); }
        protected override void OnLostFocus(EventArgs e) { HideHint(); base.OnLostFocus(e); }
        protected override void OnLocationChanged(EventArgs e) { HideHint(); base.OnLocationChanged(e); }
        protected override void OnVisibleChanged(EventArgs e) { if (!Visible) HideHint(); base.OnVisibleChanged(e); }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _tip != null) { _tip.Dispose(); _tip = null; }
            base.Dispose(disposing);
        }
    }
}
