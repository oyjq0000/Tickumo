using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ChinaClock
{
    // 保留 ComboBox 原生键盘、下拉与可访问性行为，仅统一外框为圆角自绘。
    internal sealed class RoundComboBox : ComboBox
    {
        private const int WmPaint = 0x000F;
        private bool _hot;

        public Color FillColor = SystemColors.Window;
        public Color BorderColor = SystemColors.ControlDark;
        public Color TextColor = SystemColors.ControlText;
        public Color Accent = SystemColors.Highlight;

        public RoundComboBox()
        {
            FlatStyle = FlatStyle.Flat;
            DropDownStyle = ComboBoxStyle.DropDownList;
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != WmPaint || !IsHandleCreated) return;
            using (Graphics g = Graphics.FromHwnd(Handle)) DrawControl(g);
        }

        private void DrawControl(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : SystemColors.Control);
            Rectangle bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Max(4, (int)Math.Round(6 * DeviceDpi / 96f));
            using (GraphicsPath path = UiDraw.RoundedPath(bounds, radius))
            {
                Color fill = Enabled ? FillColor : PanelPalette.Blend(FillColor, BorderColor, 0.22f);
                using (SolidBrush brush = new SolidBrush(fill)) g.FillPath(brush, path);
                Color outline = Focused ? Accent : _hot ? PanelPalette.Blend(BorderColor, Accent, 0.25f) : BorderColor;
                using (Pen pen = new Pen(outline)) g.DrawPath(pen, path);
            }

            int padX = Math.Max(8, (int)Math.Round(10 * DeviceDpi / 96f));
            int arrowX = Width - Math.Max(18, (int)Math.Round(22 * DeviceDpi / 96f));
            string text = SelectedItem != null ? GetItemText(SelectedItem) : Text;
            Rectangle textRect = new Rectangle(padX, 0, Math.Max(0, arrowX - padX - 4), Height);
            Color foreground = Enabled ? TextColor : SystemColors.GrayText;
            TextRenderer.DrawText(g, text, Font, textRect, foreground,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            int cy = Height / 2;
            using (Pen arrow = new Pen(foreground, 1.2f))
            {
                arrow.StartCap = LineCap.Round;
                arrow.EndCap = LineCap.Round;
                g.DrawLines(arrow, new[]
                {
                    new Point(arrowX, cy - 2), new Point(arrowX + 4, cy + 2), new Point(arrowX + 8, cy - 2)
                });
            }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hot = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Invalidate(); }
    }
}
