using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed class AnchoredColorDialog : ColorDialog
    {
        private readonly Rectangle _anchor;
        private readonly int _gap;

        internal AnchoredColorDialog(Control button, int gap)
        {
            FullOpen = true;
            _anchor = button.RectangleToScreen(button.ClientRectangle);
            _gap = gap;
        }

        protected override IntPtr HookProc(IntPtr hwnd, int msg, IntPtr wparam, IntPtr lparam)
        {
            // CommonDialog 初始化时会自行居中。在它处理后、窗口首次显示前按实际大小定位。
            IntPtr result = base.HookProc(hwnd, msg, wparam, lparam);
            const int WM_INITDIALOG = 0x0110, SWP_NOSIZE = 1, SWP_NOZORDER = 4, SWP_NOACTIVATE = 16;
            RECT rect;
            if (msg == WM_INITDIALOG && GetWindowRect(hwnd, out rect))
            {
                var size = new Size(rect.Right - rect.Left, rect.Bottom - rect.Top);
                Point p = Position(_anchor, size, Screen.FromRectangle(_anchor).WorkingArea, _gap);
                SetWindowPos(hwnd, IntPtr.Zero, p.X, p.Y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            }
            return result;
        }

        internal static Point Position(Rectangle button, Size size, Rectangle area, int gap)
        {
            int x = button.Right - size.Width;
            int y = button.Bottom + gap;
            if (y + size.Height > area.Bottom)
            {
                y = button.Top - gap - size.Height;
                if (y < area.Top)
                {
                    // 上下都放不下时靠按钮侧边，尽量不遮住触发控件。
                    if (button.Left - gap - size.Width >= area.Left) x = button.Left - gap - size.Width;
                    else if (button.Right + gap + size.Width <= area.Right) x = button.Right + gap;
                    y = button.Top + (button.Height - size.Height) / 2;
                }
            }
            return new Point(Math.Max(area.Left, Math.Min(x, area.Right - size.Width)),
                Math.Max(area.Top, Math.Min(y, area.Bottom - size.Height)));
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after,
            int x, int y, int width, int height, int flags);
    }
}
