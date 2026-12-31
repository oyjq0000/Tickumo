using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ChinaClock
{
    // ============================ 面板配色 ============================

    // C1 深色模式 / C3 强调色：浅色、深色两套基础色；选中/高亮底色由
    // 强调色与背景混合而来，换强调色自动跟随
    internal sealed class PanelPalette
    {
        public bool Dark;
        public Color Back, Border, WindowBorder, Text, Sub, Red, Blue, Good, Accent, Dim, DimSub, SubLunar,
            SelBg, Hover, BtnBg, BtnHot, RestBg, RestFg, WorkBg, WorkFg, Dot;
        internal Color FieldBg { get { return Blend(Back, Text, Dark ? 0.06f : 0.02f); } }
        internal Color FieldBorder { get { return Blend(Back, Text, Dark ? 0.20f : 0.16f); } }
        internal Color ChoiceBg { get { return Blend(Back, Accent, Dark ? 0.24f : 0.10f); } }
        internal Color HolidayBg { get { return Dark ? Color.FromArgb(174, 57, 63) : Color.FromArgb(200, 54, 54); } }
        internal Color WorkInk { get { return Dark ? WorkFg : Color.FromArgb(166, 79, 5); } }

        public static PanelPalette Load()
        {
            bool dark;
            if (Settings.ThemeMode == 1) dark = false;
            else if (Settings.ThemeMode == 2) dark = true;
            else dark = !SystemThemeLight();

            PanelPalette p = new PanelPalette();
            p.Dark = dark;
            p.Accent = ParseAccent();
            if (!dark)
            {
                p.Back = Color.White;
                p.Border = Color.FromArgb(226, 226, 226);
                p.Text = Color.FromArgb(51, 51, 51);
                p.Sub = Color.FromArgb(107, 107, 107);
                p.Red = Color.FromArgb(224, 72, 62);
                p.Blue = Color.FromArgb(58, 123, 213);
                p.Good = Color.FromArgb(34, 139, 74);
                p.Dim = Color.FromArgb(205, 205, 205);
                p.DimSub = Color.FromArgb(222, 222, 222);
                p.SubLunar = Color.FromArgb(166, 166, 166);
                p.Hover = Color.FromArgb(228, 231, 236);
                p.BtnBg = Color.FromArgb(243, 244, 246);
                p.BtnHot = Color.FromArgb(228, 231, 236);
                p.RestBg = Color.FromArgb(253, 236, 234);
                p.RestFg = Color.FromArgb(224, 72, 62);
                p.WorkBg = Color.FromArgb(255, 243, 224);
                p.WorkFg = Color.FromArgb(230, 126, 34);
                p.Dot = Color.FromArgb(230, 126, 34);
            }
            else
            {
                p.Back = Color.FromArgb(32, 32, 32);
                p.Border = Color.FromArgb(64, 64, 64);
                p.Text = Color.FromArgb(235, 235, 235);
                p.Sub = Color.FromArgb(156, 156, 156);
                p.Red = Color.FromArgb(240, 98, 88);
                p.Blue = Color.FromArgb(110, 160, 225);
                p.Good = Color.FromArgb(112, 190, 128);
                // 弱化层级曾几乎不可读/相互重合（84/74/150），整体提亮拉开与 Sub 的差距
                p.Dim = Color.FromArgb(104, 104, 104);
                p.DimSub = Color.FromArgb(88, 88, 88);
                p.SubLunar = Color.FromArgb(136, 136, 136);
                p.Hover = Color.FromArgb(54, 56, 60);
                p.BtnBg = Color.FromArgb(48, 49, 52);
                p.BtnHot = Color.FromArgb(62, 64, 68);
                p.RestBg = Color.FromArgb(84, 46, 44);
                p.RestFg = Color.FromArgb(242, 122, 112);
                p.WorkBg = Color.FromArgb(92, 66, 34);
                p.WorkFg = Color.FromArgb(238, 168, 84);
                p.Dot = Color.FromArgb(238, 168, 84);
            }
            // 同色背景上仍能辨认窗体边缘，控件和分隔线继续使用较浅的 Border。
            p.WindowBorder = Blend(p.Back, p.Text, 0.30f);
            p.SelBg = Blend(p.Back, p.Accent, dark ? 0.32f : 0.14f);
            return p;
        }

        // 设置页和设置弹窗共用一套文字与表面色。月历、桌面组件独立使用 Load()。
        internal Color Link, Warning;
        // 导航和细线沿用亮橙。实心控件单独配色，确保三个交互状态都能读清白字。
        internal Color ActionFill, ActionHover, ActionPressed;
        internal static readonly Color BrandInk = Color.FromArgb(41, 29, 54);

        internal static PanelPalette ForSettings()
        {
            var p = Load();
            if (p.Dark)
            {
                p.Back = Color.FromArgb(33, 31, 38);
                p.Text = Color.FromArgb(245, 241, 249);
                p.Sub = Color.FromArgb(190, 182, 199);
                p.Border = Color.FromArgb(61, 57, 69);
                p.BtnBg = Color.FromArgb(45, 42, 52);
                p.Hover = Color.FromArgb(56, 52, 64);
                p.Red = Color.FromArgb(255, 148, 139);
                p.Warning = Color.FromArgb(255, 190, 109);
            }
            else
            {
                p.Text = BrandInk;
                p.Sub = Color.FromArgb(107, 101, 114);
                p.Border = Color.FromArgb(234, 231, 238);
                p.BtnBg = Color.FromArgb(249, 248, 251);
                p.Hover = Color.FromArgb(243, 241, 245);
                p.Red = Color.FromArgb(180, 35, 24);
                p.Warning = Color.FromArgb(154, 71, 8);
                p.Blue = Color.FromArgb(40, 87, 161);
                p.Good = Color.FromArgb(27, 110, 70);
            }
            p.WindowBorder = Blend(p.Back, p.Text, 0.25f);
            Color tint = Contrast(p.Back, p.Accent) < 1.3 ? p.Text : p.Accent;
            p.SelBg = Blend(p.Back, tint, p.Dark ? .19f : .12f);
            p.BtnHot = p.Hover;
            Color link = p.Accent;
            if (link.ToArgb() == ColorTranslator.FromHtml(Settings.DefaultAccent).ToArgb())
            {
                link = p.Dark ? Color.FromArgb(255, 164, 120) : Color.FromArgb(194, 65, 12);
                p.ActionFill = ColorTranslator.FromHtml(p.Dark ? "#C83F0B" : "#D0430D");
                p.ActionHover = ColorTranslator.FromHtml(p.Dark ? "#D2430C" : "#BA3909");
                p.ActionPressed = ColorTranslator.FromHtml(p.Dark ? "#AE3408" : "#A33006");
            }
            else
            {
                p.ActionFill = p.Accent;
                p.ActionHover = Blend(p.Accent, Color.Black, .08f);
                p.ActionPressed = Blend(p.Accent, Color.Black, .16f);
            }
            // 自选颜色可能接近背景色。把文字朝正文色调整，色块仍显示用户原色。
            p.Link = p.ReadableInk(link, p.SelBg);
            return p;
        }

        internal Color ReadableInk(Color ink, Color background)
        {
            for (int step = 0; step < 10; step++)
            {
                Color candidate = Blend(ink, Text, step / 10f);
                if (Contrast(candidate, background) >= 4.5) return candidate;
            }
            return Text;
        }

        internal static Color ButtonInk(Color fill)
        {
            return Contrast(BrandInk, fill) >= 4.5 ? BrandInk : ContrastText(fill);
        }

        internal static double Contrast(Color a, Color b)
        {
            double x = Luminance(a) + .05, y = Luminance(b) + .05;
            return Math.Max(x, y) / Math.Min(x, y);
        }

        private static double Luminance(Color color)
        {
            return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        }

        public static bool SystemThemeLight()
        {
            bool light = true;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k != null ? k.GetValue("SystemUsesLightTheme") : null;
                    if (v is int) light = (int)v == 1;
                }
            }
            catch { }
            return light;
        }

        private static Color ParseAccent()
        {
            try { return ColorTranslator.FromHtml(Settings.Accent); }
            catch { return ColorTranslator.FromHtml(Settings.DefaultAccent); }
        }

        // 按 sRGB 相对亮度选择黑白中对比度较高的一种，自定义浅色也能看清按钮文字。
        internal static Color ContrastText(Color fill)
        {
            double luminance = Luminance(fill);
            return luminance > 0.179 ? Color.Black : Color.White;
        }

        private static double Linear(byte value)
        {
            double c = value / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        public static Color Blend(Color a, Color b, float t)
        {
            return Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }
    }

    // 公共自绘小工具：圆角路径（原 CalendarPanel / AgendaEditor / RoundButton 三处重复实现，收敛到一处）
    internal static class UiDraw
    {
        private const int DwmCornerPreference = 33, DwmBorderColor = 34;
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        // 保留原生子控件、输入法和菜单焦点。Win11 由桌面合成器裁剪并绘制外框。
        // 旧系统或合成不可用时，仍按实际尺寸更新原来的 Region。
        internal static void EnableCorners(Control window, Func<int> radius, Func<PanelPalette> colors)
        {
            Action apply = delegate
            {
                int round = 2, border = ColorTranslator.ToWin32(colors().WindowBorder);
                if (DwmSetWindowAttribute(window.Handle, DwmCornerPreference, ref round, 4) == 0 &&
                    DwmSetWindowAttribute(window.Handle, DwmBorderColor, ref border, 4) == 0)
                {
                    if (window.Region != null) window.Region = null;
                }
                else window.Region = WindowRegion(window.ClientRectangle, radius());
            };
            window.HandleCreated += delegate { apply(); };
            window.BackColorChanged += delegate
            {
                if (window.IsHandleCreated && !window.Disposing) apply();
            };
            window.SizeChanged += delegate
            {
                if (window.Region != null) window.Region = WindowRegion(window.ClientRectangle, radius());
            };
            if (window.IsHandleCreated) apply();
        }

        // RoundedPath 的右、下直线位于 Right-1 和 Bottom-1，正好用于单像素描边。
        // 窗口 Region 不含右端点和下端点，裁剪范围须额外包含最后一列和一行。
        public static Region WindowRegion(Rectangle bounds, int radius)
        {
            bounds.Width++;
            bounds.Height++;
            using (var path = RoundedPath(bounds, radius)) return new Region(path);
        }

        public static void DrawWindowBorder(Graphics g, Rectangle bounds, int radius, PanelPalette colors)
        {
            using (var path = RoundedPath(bounds, radius))
            using (var pen = new Pen(colors.WindowBorder)) g.DrawPath(pen, path);
        }

        public static GraphicsPath RoundedPath(Rectangle r, int rad)
        {
            var p = new GraphicsPath();
            int d = rad * 2;
            if (d < 2 || r.Width < d || r.Height < d) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d - 1, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d - 1, r.Bottom - d - 1, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d - 1, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // 双缓冲 Panel：悬停/滚动频繁重绘时避免"擦背景→重绘"两段式闪烁
    internal sealed class DbPanel : Panel
    {
        public DbPanel() { DoubleBuffered = true; }
    }
}
