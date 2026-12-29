using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ChinaClock
{
    // ============================ 任务栏停靠几何 ============================

    // 停靠边检测与时钟定位的纯几何函数（--selftest 用合成矩形校验四边）。
    // Windows 10 原生支持上下左右停靠；Windows 11 需 ExplorerPatcher 等工具，
    // 但 Shell_TrayWnd 的窗口矩形在任意停靠下都真实可用，检测即以此为准。
    internal enum DockEdge { Bottom = 0, Top = 1, Left = 2, Right = 3 }

    // C2：任务栏时钟窄槽位的排版形态（与 DockEdge 同级，供 ClockForm 字段/SelfTest 直接引用）。
    // Inline = “时间  星期”一行 + 日期行（现状默认形态）；
    // Stacked = 时间 / 星期 / 日期 三行（优效日历 Win11 专家模式同款思路：槽位窄时
    //   优先保证可读，而不是把两行硬缩小）；
    // NoWeek = 去掉星期、时间 + 日期两行（星期仍在悬停提示与日历面板里）；
    // None = 时间行完全放不下（由 FitToNativeClock 的旧版缩字号兜底接管）。
    internal enum ClockLineMode { None, Inline, Stacked, NoWeek }

    internal static class TaskbarLayout
    {
        // --pretend-dock:left|top|right 调试入口：强制按指定停靠边定位（null=自动检测）
        internal static DockEdge? PretendDock;

        [DllImport("user32.dll")] private static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        // Win10 原生任务栏（build < 22000）时钟不在任务栏最右端——右侧还有“操作中心”
        // 按钮（实测 150% DPI 下整体 80 物理像素 = 64 逻辑像素），右端锚定会盖错目标；
        // Win11 时钟贴右缘，不预留。ExplorerPatcher 的 Win10 式任务栏无此判定也能靠实测纠正。
        // 注意不能直接用 Environment.OSVersion：csc 编译的 exe 无 supportedOS 清单时
        // 兼容性垫片会谎报为 6.2.9200（build 9200），Win11 也被误判成 Win10、错误预留
        // 64px 导致覆盖右移露原生钟（实测 Win11 26200 en-US 必现）——改读注册表真实版本。
        private static readonly bool Win10Style = DetectWin10StyleTaskbar();
        internal static bool Win10StyleTaskbar { get { return Win10Style; } }

        internal static int WindowsBuild
        {
            get
            {
                try
                {
                    using (RegistryKey k = Registry.LocalMachine.OpenSubKey(
                        @"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    {
                        object v = k != null ? k.GetValue("CurrentBuildNumber") : null;
                        int build;
                        if (v != null && int.TryParse(v.ToString(), out build)) return build;
                    }
                }
                catch { }
                return Environment.OSVersion.Version.Build;
            }
        }

        // A failed UIA probe alone is not evidence that Windows removed the clock.
        internal static bool NativeClockHidden()
        {
            const string root = @"Software\Microsoft\Windows\CurrentVersion\";
            try
            {
                using (RegistryKey policy = Registry.CurrentUser.OpenSubKey(root + @"Policies\Explorer"))
                    if (policy != null && Equals(policy.GetValue("HideClock"), 1)) return true;
                if (!Win10StyleTaskbar)
                    using (RegistryKey tray = Registry.CurrentUser.OpenSubKey(root + @"Explorer\Advanced"))
                        return tray != null && Equals(tray.GetValue("ShowSystrayDateTimeValueName"), 0);
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.IO.IOException) { }
            return false;
        }

        private static bool DetectWin10StyleTaskbar()
        {
            return WindowsBuild < 22000;
        }

        // 当前任务栏矩形 + 停靠边；找不到任务栏返回 false（dock 回退 Bottom）
        internal static bool Current(out Rectangle tray, out DockEdge dock)
        {
            tray = Rectangle.Empty;
            dock = PretendDock ?? DockEdge.Bottom;
            IntPtr trayHwnd = FindWindow("Shell_TrayWnd", null);
            if (trayHwnd == IntPtr.Zero) return false;
            RECT tr;
            GetWindowRect(trayHwnd, out tr);
            tray = Rectangle.FromLTRB(tr.Left, tr.Top, tr.Right, tr.Bottom);
            if (PretendDock.HasValue) return true;
            dock = Detect(tray, Screen.PrimaryScreen.Bounds);
            return true;
        }

        // 纯函数：窄条为垂直停靠（左/右），再按贴哪条屏幕边定左右；横条同理分顶底
        public static DockEdge Detect(Rectangle tray, Rectangle screen)
        {
            bool vertical = tray.Width < tray.Height;
            if (vertical)
                return (tray.Left - screen.Left) <= (screen.Right - tray.Right) ? DockEdge.Left : DockEdge.Right;
            return (tray.Top - screen.Top) <= (screen.Bottom - tray.Bottom) ? DockEdge.Top : DockEdge.Bottom;
        }

        // 纯函数：无实测矩形时的系统时钟几何估算。
        // 水平停靠（顶/底）：右端锚定、垂直居中（公式对顶栏天然成立）；win10Style=true 时
        //   先预留时钟右侧的托盘通知带（操作中心按钮），否则整体右偏盖错目标（Win10 实测偏 68px）。
        // 垂直停靠（左/右）：水平居中、底部锚定（系统时钟在侧边栏底部）。
        public static Rectangle GuessClockRect(Rectangle tray, DockEdge dock, bool win10Style)
        {
            float k = Math.Min(tray.Width, tray.Height) / 48f;
            int w = (int)(92 * k), h = (int)(42 * k), m = (int)(10 * k);
            bool horizontal = dock == DockEdge.Bottom || dock == DockEdge.Top;
            int reserve = win10Style && horizontal ? (int)(64 * k) : 0;
            if (!horizontal)
            {
                // 窄栏：估算宽度超过栏宽时收窄并钳在栏内（仅兜底初值，实测结果稍后精调）
                int x = tray.Left + (tray.Width - w) / 2;
                if (w > tray.Width - 4) { w = Math.Max(20, tray.Width - 8); x = tray.Left + 4; }
                return new Rectangle(x, tray.Bottom - m - h, w, h);
            }
            return new Rectangle(tray.Right - reserve - m - w, tray.Top + (tray.Height - h) / 2, w, h);
        }

        // 纯函数：覆盖窗目标位置。水平停靠=右锚+垂直居中（原逻辑，加边钳制）；
        // 垂直停靠=底锚+水平居中；均尽量钳制在任务栏矩形内。
        // Win11 水平停靠且内容比原生钟宽（秒+星期行远宽于原生钟槽位）时不再向左扩——
        // 左邻就是音量/网络等托盘图标，实测压盖后图标只剩残臂（26200 zh-CN）；
        // 改为左缘最多越过原生钟左缘 4px，其余宽度向右扩（盖时钟右侧的通知铃带），
        // 全宽放不下（铃带也不够）时仍回右锚兜底。Win10 时钟右侧是操作中心按钮，
        // 向右扩会盖掉它，维持原右锚行为。
        // rightAnchor>0（Win11 水平停靠）：右缘改用托盘通知区（TrayNotifyWnd）右缘锚定，
        // 不再依赖 r.Right——切虚拟桌面动画期间 UIA 报回的时钟矩形会整体平移（实测约
        // -26px、宽度不变），按 r.Right 定位会把覆盖窗右缘切进原生钟文字中间、原生钟
        // 露出右半截（"18:08"剩"8:08"）。锚点与实测矩形无关 ⇒ 平移不再影响右缘。
        // 仅水平停靠且非 Win10 式任务栏生效（Win10 时钟右侧是操作中心按钮，垂直停靠
        // 时钟贴底端，两者都维持原逻辑）。
        public static Rectangle FitTarget(Rectangle r, Rectangle tray, DockEdge dock, int w, int h, bool win10Style, int rightAnchor)
        {
            if (dock == DockEdge.Left || dock == DockEdge.Right)
            {
                int bottom = Math.Min(r.Bottom + 4, tray.Bottom - 1);
                int x = r.X + r.Width / 2 - w / 2;
                x = Math.Max(tray.Left + 1, Math.Min(x, tray.Right - w - 1));
                return new Rectangle(x, bottom - h, w, h);
            }
            int right = (rightAnchor > 0 && !win10Style)
                ? Math.Min(rightAnchor + 6, tray.Right - 1)
                : Math.Min(r.Right + 4, tray.Right - 1);
            int y = r.Top + r.Height / 2 - h / 2;
            y = Math.Max(tray.Top + 1, Math.Min(y, tray.Bottom - h - 1));
            int left = right - w;
            // 通知区可能比原生时钟多出一段右侧空隙。短模板仅按字宽右对齐会
            // 露出日期左端。只补足通过 UIA 几何检查的范围，不追随桌面动画的离群值。
            if (!win10Style && rightAnchor > 0 && tray.Right - r.Right <= MaxClockGap &&
                left > r.Left - 4 && r.Left >= tray.Left + 4)
            {
                left = r.Left - 4;
                w = right - left;
            }
            if (!win10Style && w > r.Width + 10 && left < r.Left - 4)
            {
                int shifted = r.Left - 4;
                if (shifted + w <= tray.Right - 2) left = shifted;
            }
            return new Rectangle(left, y, w, h);
        }

        private const int MaxClockGap = 24;

        // 纯函数：探测到的时钟矩形是否可信（准入校验）。
        // 背景：Win11 时钟是 XAML 元素，切虚拟桌面动画期间 UIA 报回的 BoundingRectangle
        // 整体平移（实测约 -26px、宽度不变）；该错误矩形一旦被采纳，覆盖窗整体左偏、
        // 右缘切进原生钟文字中间，且错误值会被 4s 的 fitTimer 用缓存反复应用，而下一次
        // 真实重探又被 300s 节流 ⇒ 病态最长持续 5 分钟。故探测结果先过本函数再采纳。
        // 三层判据：
        //   1) 底线：矩形基本落在任务栏内（每边 ±4px 容差）且尺寸不小于 16x8；
        //   2) 几何可信带（相对任务栏）：水平停靠时钟贴右端，垂直停靠时钟贴底端。
        //      fromWin32=true 时跳过本条——Win32 HWND 实测可信，而 ExplorerPatcher 的
        //      Win10 式任务栏在 Win11 上 gap 约 70px，会被几何带误杀；
        //   3) 稳定带（相对上次采纳值）：不得平移。prevTray 与本次任务栏矩形不同 =
        //      任务栏动过（explorer 重启/挪任务栏/DPI），历史值不可比 ⇒ 整条放行。
        public static bool ProbeRectPlausible(Rectangle r, Rectangle tray, DockEdge dock,
            bool win10Style, bool fromWin32, Rectangle prevNative, Rectangle prevTray)
        {
            if (r.IsEmpty || tray.IsEmpty) return false;
            // 1) 底线：矩形基本落在任务栏内 + 最小尺寸
            if (r.Left < tray.Left - 4 || r.Right > tray.Right + 4
                || r.Top < tray.Top - 4 || r.Bottom > tray.Bottom + 4) return false;
            if (r.Width < 16 || r.Height < 8) return false;
            // 任务栏动过（explorer 重启/挪任务栏/DPI 变化）：历史值不可比，整条放行
            if (!prevTray.IsEmpty && prevTray != tray) return true;
            // 2) 几何可信带
            if (!fromWin32)
            {
                float k = Math.Max(0.5f, Math.Min(4f, Math.Min(tray.Width, tray.Height) / 48f));
                bool horizontal = dock == DockEdge.Bottom || dock == DockEdge.Top;
                if (horizontal)
                {
                    int gap = tray.Right - r.Right;
                    if (!win10Style)
                    {
                        if (gap < 0 || gap > MaxClockGap) return false;
                    }
                    else
                    {
                        if (gap < 30 * k || gap > 130 * k) return false;
                    }
                }
                else
                {
                    int gap = tray.Bottom - r.Bottom;
                    if (gap < 0 || gap > 48 * k) return false;
                }
            }
            // 3) 稳定带：与上次采纳的矩形相比不得平移（两种来源都查）
            if (!prevNative.IsEmpty)
            {
                if (Math.Abs(r.Right - prevNative.Right) > 12) return false;
                if (Math.Abs(r.Bottom - prevNative.Bottom) > 8) return false;
            }
            return true;
        }

        // C2：任务栏时钟窄槽位排版形态的纯决策函数（无任何 UI/全局状态，--selftest 用
        // 合成宽度直接校验）。优先级：Inline > Stacked > NoWeek > None。
        //   showWeek=false：时间行放得下 → Inline（与无星期内联等价），否则 None。
        //   showWeek=true：wInline 一行放得下 → Inline（现状形态，宽槽位永远走这里）；
        //     否则时间/星期/日期各自放得下且三行总高不超预算 → Stacked；
        //     再不行只要时间行放得下 → NoWeek；否则 None。
        // 传 wDate=0 表示日期行已隐藏（_hideDate 的既有判定不改），不参与宽度约束。
        // pad 与 FitToNativeClock 的 Pad 常量同源（阈值留白一致性，见其注释）。
        internal static ClockLineMode PickLineMode(bool showWeek, int wInline, int wTime, int wWeek, int wDate, int maxW, int pad, int stackedHeight, int maxHeight)
        {
            if (!showWeek)
                return wTime + pad <= maxW ? ClockLineMode.Inline : ClockLineMode.None;
            if (wInline + pad <= maxW) return ClockLineMode.Inline;
            if (wTime + pad <= maxW && wWeek + pad <= maxW && wDate + pad <= maxW
                && stackedHeight <= maxHeight) return ClockLineMode.Stacked;
            if (wTime + pad <= maxW) return ClockLineMode.NoWeek;
            return ClockLineMode.None;
        }
    }
}
