using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ChinaClock
{
    // ============================ 圆角按钮 ============================

    // 自绘圆角按钮：Primary=强调色实底白字；Neutral=中性底+边框。悬停加深。
    internal sealed class RoundButton : Control
    {
        public bool Primary;
        public Color Accent, TextC, NeutralBg, NeutralBorder;

        public RoundButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            TabStop = false;
        }

        // Only keyboard-enabled commands opt in to tab navigation and activation.
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (TabStop && e.Modifiers == Keys.None && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter))
            {
                e.SuppressKeyPress = true;
                OnClick(EventArgs.Empty);
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); if (TabStop) Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); if (TabStop) Invalidate(); }

        private bool _hot, _pressed;
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hot = false; _pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _pressed = true; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }

        private static GraphicsPath Rounded(Rectangle r, int rad)
        {
            return UiDraw.RoundedPath(r, rad); // 公共实现（UiDraw）
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath p = Rounded(r, 6))
            {
                if (Primary)
                {
                    // kimi 规范：悬停加深 8%，按下加深 16%
                    Color fill = _pressed ? PanelPalette.Blend(Accent, Color.Black, 0.16f)
                        : _hot ? PanelPalette.Blend(Accent, Color.Black, 0.08f) : Accent;
                    using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                }
                else
                {
                    using (SolidBrush b = new SolidBrush(_hot ? PanelPalette.Blend(NeutralBg, Color.Black, 0.08f) : NeutralBg))
                        g.FillPath(b, p);
                    using (Pen pen = new Pen(_hot ? PanelPalette.Blend(NeutralBorder, Color.Black, 0.12f) : NeutralBorder))
                        g.DrawPath(pen, p);
                }
            }
            if (TabStop && Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(r, -4, -4), TextC, Primary ? Accent : NeutralBg);
            TextRenderer.DrawText(g, Text, Font, r, TextC,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}
