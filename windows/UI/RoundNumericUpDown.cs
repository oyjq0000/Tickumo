using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ChinaClock
{
    // 保留 NumericUpDown 原生输入和微调行为，仅把外框收敛为设置页统一圆角。
    internal sealed class RoundNumericUpDown : NumericUpDown
    {
        private const int WmPaint = 0x000F;
        public Color BorderColor = SystemColors.ControlDark;
        public Color Accent = SystemColors.Highlight;

        public RoundNumericUpDown() { BorderStyle = BorderStyle.None; }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != WmPaint || !IsHandleCreated) return;
            using (Graphics g = Graphics.FromHwnd(Handle)) DrawBorder(g);
        }

        private void DrawBorder(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            // 同 RoundComboBox：DeviceDpi 在这里是 96，圆角要按屏幕的实际 DPI 画。
            int radius = Math.Max(4, (int)Math.Round(6 * g.DpiX / 96f));
            using (GraphicsPath path = UiDraw.RoundedPath(bounds, radius))
            {
                using (Region outside = new Region(ClientRectangle))
                {
                    outside.Exclude(path);
                    using (SolidBrush background = new SolidBrush(Parent != null ? Parent.BackColor : SystemColors.Control))
                        g.FillRegion(background, outside);
                }
                using (Pen pen = new Pen(Focused ? Accent : BorderColor)) g.DrawPath(pen, path);
            }
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }
    }
}
