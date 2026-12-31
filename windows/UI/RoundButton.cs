using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ChinaClock
{
    // ============================ 圆角按钮 ============================

    // 自绘圆角按钮：Primary=强调色实底；Neutral=中性底+边框。悬停加深。
    internal sealed class RoundButton : Control
    {
        public bool Primary;
        public Color Accent, TextC, NeutralBg, NeutralBorder;

        internal bool Quiet;
        private PanelPalette _palette;

        internal static RoundButton SettingsButton(PanelPalette palette, Font font, string text, Size size, bool primary)
        {
            return new RoundButton {
                _palette = palette, Text = text, Font = font, Size = size, TabStop = true,
                Primary = primary, Accent = palette.ActionFill, BackColor = palette.Back,
                TextC = palette.Text, NeutralBg = palette.Dark ? palette.BtnBg : palette.Back,
                NeutralBorder = palette.FieldBorder
            };
        }

        public RoundButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.PushButton;
            TabStop = false;
        }

        // Only keyboard-enabled commands opt in to tab navigation and activation.
        protected override bool IsInputKey(Keys keyData)
        {
            return (TabStop && (keyData == Keys.Space || keyData == Keys.Enter)) || base.IsInputKey(keyData);
        }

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
        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (!Enabled) _hot = _pressed = false;
            Invalidate();
        }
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
            Color text = TextC, focusBack = NeutralBg;
            using (GraphicsPath p = Rounded(r, _palette == null ? 6 : (int)Math.Round(6 * g.DpiX / 96f)))
            {
                if (!Enabled)
                {
                    Color ink = PanelPalette.ContrastText(BackColor);
                    using (var brush = new SolidBrush(PanelPalette.Blend(BackColor, ink, 0.08f)))
                        g.FillPath(brush, p);
                    text = PanelPalette.Blend(BackColor, ink, 0.45f);
                }
                else if (Quiet && _palette != null)
                {
                    if (_hot || _pressed)
                        using (var brush = new SolidBrush(_pressed ? _palette.SelBg : _palette.Hover)) g.FillPath(brush, p);
                }
                else if (Primary)
                {
                    // 模板选项等会指定浅色选中底，保留其自身的交互色。
                    Color fill = Accent;
                    if (_palette != null && Accent == _palette.ActionFill)
                        fill = _pressed ? _palette.ActionPressed : _hot ? _palette.ActionHover : Accent;
                    else if (_pressed || _hot)
                        fill = PanelPalette.Blend(Accent, Color.Black, _pressed ? .16f : .08f);
                    focusBack = fill;
                    text = _palette == null ? PanelPalette.ContrastText(fill) : PanelPalette.ButtonInk(fill);
                    using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                    if (_palette != null && PanelPalette.Contrast(fill, BackColor) < 1.3)
                        using (var pen = new Pen(_palette.Link)) g.DrawPath(pen, p);
                }
                else
                {
                    Color hot = _palette == null ? PanelPalette.Blend(NeutralBg, Color.Black, 0.08f) : _palette.Hover;
                    using (SolidBrush b = new SolidBrush(_hot ? hot : NeutralBg)) g.FillPath(b, p);
                    Color border = _palette == null ? PanelPalette.Blend(NeutralBorder, Color.Black, .12f)
                        : PanelPalette.Blend(NeutralBorder, TextC, .16f);
                    using (Pen pen = new Pen(_hot ? border : NeutralBorder))
                        g.DrawPath(pen, p);
                }
            }
            if (TabStop && Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(r, -4, -4), text, focusBack);
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
            if (_palette != null) flags |= TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            TextRenderer.DrawText(g, Text, Font, r, text, flags);
        }
    }
}
