using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ChinaClock
{
    // 无子控件的工具窗。GDI 的 TextRenderer 会清空字形上的 alpha，先在不透明 RGB
    // 上绘制文字，再将内容和描边按同一条圆弧合成到透明 DIB。透明处由系统穿透。
    internal sealed class RoundedSurface : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { internal int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool GetUpdateRect(IntPtr window, out Rect rect, bool erase);
        [DllImport("user32.dll")] private static extern bool ValidateRect(IntPtr window, IntPtr rect);

        private LayeredNative.Surface _layer, _rgbLayer;
        private Bitmap _content, _frame;
        internal bool Painting { get; private set; }
        internal bool Fallback { get; private set; }
        internal byte Opacity = 255;

        internal void Paint(Form window, Action<PaintEventArgs> render, PanelPalette colors,
            int radius, Rectangle main, Rectangle second, Rectangle clock, Action fallback)
        {
            IntPtr handle = window.Handle;
            Rect dirty;
            if (!GetUpdateRect(handle, out dirty, false)) return;
            ValidateRect(handle, IntPtr.Zero);
            if (Painting || window.Disposing || window.IsDisposed || !window.Visible ||
                window.ClientSize.Width <= 0 || window.ClientSize.Height <= 0 ||
                window.WindowState == FormWindowState.Minimized || main.IsEmpty) return;
            Painting = true;
            try
            {
                Size size = window.ClientSize;
                Rectangle clip = Rectangle.FromLTRB(dirty.Left, dirty.Top, dirty.Right, dirty.Bottom);
                bool partial = _frame != null && _frame.Size == size && !clock.IsEmpty && clock.Contains(clip);
                if (!partial) clip = window.ClientRectangle;
                if (_frame == null || _frame.Size != size)
                {
                    ReleaseBuffers();
                    _layer = new LayeredNative.Surface(size.Width, size.Height);
                    _rgbLayer = new LayeredNative.Surface(size.Width, size.Height);
                    _content = _rgbLayer.OpenFrame(PixelFormat.Format32bppRgb);
                    _frame = _layer.OpenFrame(PixelFormat.Format32bppPArgb);
                }
                using (Graphics g = _rgbLayer.OpenGraphics())
                using (var e = new PaintEventArgs(g, clip))
                {
                    g.SetClip(clip);
                    using (var background = new SolidBrush(colors.Back)) g.FillRectangle(background, clip);
                    render(e);
                }
                if (window.IsDisposed || window.Disposing || !window.IsHandleCreated || window.Handle != handle) return;
                using (Graphics g = Graphics.FromImage(_frame))
                {
                    if (partial)
                    {
                        g.SetClip(clip);
                        g.DrawImageUnscaled(_content, 0, 0);
                    }
                    else
                    {
                        g.Clear(Color.Transparent);
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        // 只有外框需要抗锯齿。直接复制 RGB 内容，避免每次悬停/滚动都重采样整张位图。
                        using (var border = new SolidBrush(colors.WindowBorder))
                        using (var bg = new SolidBrush(colors.Back))
                        using (var inside = new Region())
                        {
                            inside.MakeEmpty();
                            Fill(g, main, radius, inside, bg, border);
                            if (!second.IsEmpty) Fill(g, second, radius, inside, bg, border);
                            g.SetClip(inside, CombineMode.Replace);
                            g.DrawImageUnscaled(_content, 0, 0);
                        }
                    }
                }
                if (!_layer.Present(handle, window.Location, Opacity))
                {
                    Fallback = true;
                    ReleaseBuffers();
                    fallback();
                }
            }
            finally { Painting = false; }
        }

        // 两条同心弧分别画外框、底色。Region 只限制内部内容的复制范围，
        // 不参与窗口轮廓裁剪；留出描边和过渡像素，防止白底覆盖抗锯齿边缘。
        private static void Fill(Graphics g, Rectangle box, int radius, Region inside, Brush bg, Brush border)
        {
            if (radius < 0) { inside.Union(box); return; } // 收起的贴边标签
            radius = Math.Min(radius, Math.Min(box.Width, box.Height) / 2);
            if (radius > 0) { box.Width++; box.Height++; }
            using (var path = UiDraw.RoundedPath(box, radius)) g.FillPath(border, path);
            box.Inflate(-1, -1);
            using (var path = UiDraw.RoundedPath(box, radius - 1)) g.FillPath(bg, path);
            box.Inflate(-1, -1);
            using (var path = UiDraw.RoundedPath(box, radius - 2)) inside.Union(path);
        }

        public void Dispose() { ReleaseBuffers(); }

        private void ReleaseBuffers()
        {
            if (_frame != null) { _frame.Dispose(); _frame = null; }
            if (_content != null) { _content.Dispose(); _content = null; }
            if (_layer != null) { _layer.Dispose(); _layer = null; }
            if (_rgbLayer != null) { _rgbLayer.Dispose(); _rgbLayer = null; }
        }
    }
}
