using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// 用当前构建中的 WinForms 窗口、画面缓冲和图标生成文档图片，不启动第二个任务栏实例。
internal static class SiteShots
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, int access, IntPtr security);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo {
        public int size;
        public string reserved, desktop, title;
        public int x, y, width, height, col, row, fill, flags;
        public short show, extra;
        public IntPtr data, input, output, error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo { public IntPtr process, thread; public int id, tid; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool CreateProcess(string exe, string cmd, IntPtr a, IntPtr b, bool inherit, uint flags,
        IntPtr env, string cwd, ref StartupInfo start, out ProcessInfo child);

    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr process, out int code);
    static Assembly app;
    static string dest;
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    static Type T(string name) { return app.GetType("ChinaClock." + name, true); }
    static object Get(object o, string name) { return o.GetType().GetField(name, Instance).GetValue(o); }
    static void Set(object o, string name, object v) { o.GetType().GetField(name, Instance).SetValue(o, v); }
    static void Call(object o, string method, params object[] args) { o.GetType().GetMethod(method, Instance).Invoke(o, args); }
    static Form New(string name, params object[] args) { return (Form)Activator.CreateInstance(T(name), Instance, null, args, null); }

    [STAThread] static int Main(string[] args)
    {
        try
        {
            if (args.Length == 3)
            {
                // WinForms 使用 STA，需在创建进程时绑定隔离桌面。父进程退出时系统释放所有句柄。
                var info = new StartupInfo { size = Marshal.SizeOf(typeof(StartupInfo)), desktop = "Tickumo_" + Guid.NewGuid().ToString("N") };
                IntPtr z = IntPtr.Zero;
                if (CreateDesktop(info.desktop, z, z, 0, 0x1ff, z) == z) throw new Exception("Cannot isolate desktop.");
                var exe = Assembly.GetExecutingAssembly().Location;
                ProcessInfo pi;
                if (!CreateProcess(exe, "\"" + exe + "\" \"" + string.Join("\" \"", args) + "\" capture", z, z, true, 0, z, null, ref info, out pi))
                    throw new Exception("Cannot launch capture process.");
                using (var child = Process.GetProcessById(pi.id))
                {
                    if (!child.WaitForExit(60000)) { child.Kill(); child.WaitForExit(); throw new TimeoutException(); }
                    int code;
                    return GetExitCodeProcess(pi.process, out code) ? code : 1;
                }
            }
            if (args.Length != 4 || args[3] != "capture") throw new ArgumentException("Run site-shots.ps1.");
            SetProcessDPIAware();
            dest = args[1];
            string data = Directory.CreateDirectory(args[2]).FullName;
            Environment.SetEnvironmentVariable("CHINA_CLOCK_DATA_DIR", data);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            app = Assembly.LoadFrom(args[0]);
            if (!data.Equals(T("AgendaStore").GetField("DataDir", Static).GetValue(null)))
                throw new Exception("Cannot isolate demo data.");
            Run(data);
            SocialPreview();
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    static void Pump(int ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { Application.DoEvents(); Thread.Sleep(4); }
    }

    static void Save(string name, Bitmap image)
    {
        image.Save(Path.Combine(dest, name + ".png"), ImageFormat.Png);
        Console.WriteLine(name + " " + image.Width + "x" + image.Height);
    }

    static void Shot(string name, Form form)
    {
        if (!form.Visible) form.Show();
        form.Refresh();
        Pump(125);
        if (!form.Visible || form.IsDisposed) throw new Exception(name + " unavailable");
        // 分层窗口不能靠 PrintWindow 截取。直接保存应用提交给系统的带透明圆角的画面。
        if (form.GetType() == T("DesktopWidgetForm") || form.GetType() == T("CalendarPanel"))
        {
            var frame = (Bitmap)Get(Get(form, "_surface"), "_frame");
            if (form.GetType() == T("CalendarPanel") && !(bool)Get(form, "_cardOpen"))
            {
                var area = new Rectangle((int)Get(form, "_calX"), 0, (int)Get(form, "_calW"), frame.Height);
                using (var crop = frame.Clone(area, frame.PixelFormat)) Save(name, crop);
            }
            else Save(name, frame);
            return;
        }

        // PrintWindow 不包含 DWM 外框，使用刻豆自身的非 DWM 圆角模式。
        form.Region = (Region)T("UiDraw").GetMethod("WindowRegion", Static).Invoke(null, new object[] { form.ClientRectangle, 10 });
        using (var rgb = new Bitmap(form.Width, form.Height, PixelFormat.Format24bppRgb))
        using (var rgba = new Bitmap(form.Width, form.Height))
        {
            using (var g = Graphics.FromImage(rgb))
            {
                IntPtr dc = g.GetHdc();
                try { if (!PrintWindow(form.Handle, dc, 2)) throw new Exception("Cannot capture " + name); }
                finally { g.ReleaseHdc(dc); }
            }
            using (var g = Graphics.FromImage(rgba)) { g.Clip = form.Region; g.DrawImageUnscaled(rgb, 0, 0); }
            Save(name, rgba);
        }
    }

    static void Run(string data)
    {
        var day = ((DateTime)T("MainClock").GetProperty("Now", Static).GetValue(null, null)).Date;
        Func<int, string> date = n => day.AddDays(n).ToString("yyyy-MM-dd");
        File.WriteAllLines(Path.Combine(data, "settings.ini"), new[] {
            "ThemeMode=1", "ShowWeekNumbers=True", "CompactClock=True", "CompactTime=HH:mm:ss {星期}",
            "CompactDate=yyyy年M月d日 {农历}", "WideClock=True", "ClockFontSize=1", "AutoFetchHolidays=False",
            "WidgetTitles=True", "WidgetMonthDimensions=354,308"
        });
        File.WriteAllLines(Path.Combine(data, "agenda.txt"), new[] {
            date(0) + "|15:00 音乐会", date(0) + "|19:30 家庭聚餐", date(1) + "|09:30 公园晨跑",
            date(3) + "|10:00 产品评审会", date(5) + " " + date(7) + "|上海出差",
            "提前 1 " + date(9) + "|项目上线", "倒数 " + date(13) + "|年度计划会", "农历 12-08|腊八节"
        });
        T("Settings").GetMethod("Load", Static).Invoke(null, null);
        T("AgendaStore").GetMethod("Reload", Static).Invoke(null, null);
        using (var p = New("CalendarPanel"))
        {
            Shot("panel-light", p);
            Call(p, "OpenCard", day);
            Shot("day-detail", p);
            Call(p, "CloseCard");
            Call(p, "OpenPickerDemo");
            Call(p, "DrillTitle", day.Year);
            Shot("picker", p);
            Call(p, "ToggleList");
            Shot("agenda-list", p);
            Call(p, "OpenAgenda", day);
            Shot("agenda-editor", (Form)Get(p, "_editor"));
        }
        var theme = T("Settings").GetField("ThemeMode", Static);
        theme.SetValue(null, 2);
        using (var p = New("CalendarPanel")) Shot("panel-dark", p);
        theme.SetValue(null, 1);
        using (var f = New("FeishuSyncForm")) Shot("feishu-sync", f);

        var notices = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(T("ReminderNotice")));
        foreach (var text in new[] { "产品评审会", "提交周报" })
        {
            var item = Activator.CreateInstance(T("ReminderNotice"), true);
            Set(item, "Day", day.AddDays(3));
            Set(item, "Time", "10:00");
            Set(item, "Text", text);
            notices.Add(item);
        }
        using (var f = New("ReminderChoiceDialog", notices))
        {
            f.Show();
            ((CheckedListBox)Get(f, "_rows")).SetItemChecked(0, true);
            Shot("agenda-delay", f);
        }

        // 最后一个参数为额度演示模式，不接管真实任务栏，不访问额度账户。
        using (var clock = New("ClockForm", false, -1, false, false, false, false, false, false, true))
        {
            clock.ClientSize = new Size(200, 48);
            clock.BackColor = Color.FromArgb(212, 226, 247);
            Call(clock, "FitCompact", 200, 46, 44);
            using (var f = New("TaskbarTimeDialog", clock))
            {
                Shot("taskbar-time", f);
                var preview = (Control)Get(f, "_preview");
                using (var image = new Bitmap(preview.Width, preview.Height))
                {
                    preview.DrawToBitmap(image, preview.ClientRectangle);
                    var face = new Rectangle((preview.Width - 201) / 2 + 1, (preview.Height - 49) / 2, 199, 48);
                    using (var strip = new Bitmap(200, 48))
                    using (var g = Graphics.FromImage(strip))
                    {
                        g.Clear(clock.BackColor);
                        g.DrawImage(image, 0, 0, face, GraphicsUnit.Pixel);
                        Save("clock", strip);
                    }
                }
            }
            using (var f = New("SettingsForm", clock, 1)) Shot("settings", f);
            using (var f = New("SettingsForm", clock, 0)) Shot("appearance", f);
            foreach (var name in new[] { "Today", "Month" })
            using (var f = New("DesktopWidgetForm", clock, Enum.Parse(T("WidgetKind"), name)))
            {
                Call(f, "Configure");
                if (name == "Today") Set(f, "_expanded", true);
                else Set(f, "_month", new DateTime(2027, 2, 1)); // 春节在 2 月，展示生肖切换
                Call(f, "RefreshData", DateTime.UtcNow);
                Shot("widget-" + name.ToLowerInvariant(), f);
            }
            clock.Show();
            Pump(450);
            Quota(Get(clock, "_desktopOverlay"));
        }
    }

    static void Quota(object overlay)
    {
        string[] labels = { "Zhipu GLM", "MiniMax", "Kimi Coding" };
        var rows = Array.CreateInstance(T("QuotaSourceResult"), labels.Length);
        for (int i = 0; i < labels.Length; i++)
        {
            var src = T("QuotaSourceInfo").GetMethod("Demo", Static).Invoke(null, new object[] { "demo" + i, labels[i], i == 0, i });
            var id = src.GetType().GetProperty("Id").GetValue(src, null);
            var items = Array.CreateInstance(T("QuotaSnapshot"), 1);
            items.SetValue(Activator.CreateInstance(T("QuotaSnapshot"), id, labels[i], "套餐", "5 小时",
                Enum.Parse(T("QuotaEntryKind"), "QuotaWindow"), new[] { 72.0, 34.0, 12.0 }[i], 100.0, "%",
                DateTime.UtcNow.AddHours(2), DateTime.UtcNow, true), 0);
            rows.SetValue(Activator.CreateInstance(T("QuotaSourceResult"), src, items, ""), i);
        }
        Set(Get(overlay, "_service"), "_rows", rows);
        Call(overlay, "Render");
        Save("companion-quota", (Bitmap)Get(overlay, "_renderSurface"));
    }

    static void SocialPreview()
    {
        using (var card = new Bitmap(1280, 640))
        using (var g = Graphics.FromImage(card))
        using (var panel = Image.FromFile(Path.Combine(dest, "panel-light.png")))
        using (var bg = new LinearGradientBrush(new Rectangle(0, 0, 1280, 640), Color.FromArgb(41, 29, 54), Color.FromArgb(68, 44, 87), 18f))
        {
            g.FillRectangle(bg, 0, 0, 1280, 640);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using (var glow = new SolidBrush(Color.FromArgb(54, 255, 107, 40))) g.FillEllipse(glow, 610, 186, 934, 812);
            g.TranslateTransform(58, 63);
            T("AppIcon").GetMethod("DrawMark", Static).Invoke(null, new object[] { g, 146 });
            g.ResetTransform();
            Action<string, int, int, int, string, bool> text = (value, x, y, size, color, bold) => {
                using (var font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
                using (var ink = new SolidBrush(ColorTranslator.FromHtml(color)))
                    g.DrawString(value, font, ink, x, y, StringFormat.GenericTypographic);
            };
            text("刻豆", 222, 53, 84, "#FFF9EF", true);
            text("Tickumo", 225, 150, 38, "#FF6B28", true);
            text("小小一颗，记着每一刻。", 70, 247, 51, "#FFE989", true);
            text("Windows 任务栏时钟 · macOS 菜单栏日历", 72, 338, 32, "#FFF9EF", false);
            text("北京时间  ·  农历调休  ·  日程提醒", 72, 402, 32, "#E1D6FF", false);
            text("免费开源  ·  MIT", 72, 528, 25, "#FFE989", true);
            text("github.com/oyjq0000/Tickumo", 304, 528, 25, "#E1D6FF", false);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(panel, 794, 40, 416, 560);
            Save("social-preview", card);
        }
    }
}
