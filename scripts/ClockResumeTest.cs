// Run the built clock on a separate Windows desktop. A visible overlay alone
// does not prove that its WinForms timer restarted after leaving fullscreen.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class ClockResumeTest
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, int access, IntPtr security);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern bool GetCaretPos(out Point point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    private static int Main(string[] args)
    {
        string id = "Tickumo-" + Guid.NewGuid().ToString("N");
        string data = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), id)).FullName;
        try
        {
            Environment.SetEnvironmentVariable("CHINA_CLOCK_DATA_DIR", data);
            File.WriteAllText(Path.Combine(data, "settings.ini"),
                "AutoFetchHolidays=False\r\nHotkeyEnabled=False\r\nShowSeconds=True\r\nCustomTimeFormat=HH:mm:ss\r\n");
            IntPtr desktop = CreateDesktop(id, IntPtr.Zero, IntPtr.Zero, 0, 0x1ff, IntPtr.Zero);
            if (desktop == IntPtr.Zero || !SetThreadDesktop(desktop))
                throw new System.ComponentModel.Win32Exception();
            Assembly app = Assembly.LoadFrom(args[0]);
            Check(app);
            CheckAgendaFocus(app);
            CheckFirstRun(app, data);
            CheckQuotaDemo(app);
            Console.WriteLine("PASS taskbar clock resumes immediately and keeps ticking after fullscreen.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally { Directory.Delete(data, true); }
    }

    // Do not initialize WinForms until the thread has switched desktops.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Check(Assembly app)
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        Type type = app.GetType("ChinaClock.ClockForm", true);
        using (var clock = (Form)Activator.CreateInstance(type, false, -1, false, false, false, false, false, false, false))
        using (var window = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual })
        {
            clock.Show();
            Application.DoEvents();
            var timer = (System.Windows.Forms.Timer)type.GetField("_uiTimer", fields).GetValue(clock);
            var face = type.GetField("_timeCore", fields);
            var update = type.GetMethod("UpdateClockVisibility", fields);
            Action sync = () => update.Invoke(clock, new object[] { window.Handle });
            window.Bounds = Screen.FromHandle(clock.Handle).Bounds;
            window.Show();
            sync();
            if (IsWindowVisible(clock.Handle) || timer.Enabled)
                throw new Exception("Fullscreen should hide the clock and pause its timer.");

            // Simulate a long fullscreen session without changing the system clock.
            type.GetMethod("UpdateTime", fields).Invoke(clock, new object[] { DateTime.UtcNow.AddHours(-1) });
            string stale = (string)face.GetValue(clock);
            window.Size = new Size(320, 200);
            sync();
            string restored = (string)face.GetValue(clock);
            if (!IsWindowVisible(clock.Handle) || !timer.Enabled || restored == stale)
                throw new Exception("The overlay did not resume with the current time.");

            var watch = Stopwatch.StartNew();
            while (restored == (string)face.GetValue(clock) && watch.ElapsedMilliseconds < 3000)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
            if (restored == (string)face.GetValue(clock))
                throw new Exception("The restored clock did not advance.");
            CheckClockMenu(app, clock);
        }
    }

    private static void CheckClockMenu(Assembly app, Form clock)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var menu = clock.ContextMenuStrip;
        var tray = (NotifyIcon)clock.GetType().GetField("_icon", fields).GetValue(clock);
        menu.Show(new Point(Screen.PrimaryScreen.WorkingArea.Right - 1, Screen.PrimaryScreen.WorkingArea.Bottom));
        Application.DoEvents();
        if (menu != tray.ContextMenuStrip || !menu.Visible || menu.Items.Count != 5
            || !(menu.Items[3] is ToolStripSeparator))
            throw new Exception("The clock and tray should share a four-command menu.");
        foreach (ToolStripItem item in menu.Items)
            if (!menu.ClientRectangle.Contains(item.Bounds) || (item is ToolStripMenuItem && ((ToolStripMenuItem)item).HasDropDownItems))
                throw new Exception("Unexpected submenu or cropped item: " + item.Text);
        menu.Close();
        menu.Items[0].PerformClick();
        var panel = clock.GetType().GetField("_panel", fields);
        ((Form)panel.GetValue(clock)).Close();
        // An explicit command must still work immediately after the panel lost focus.
        string path = Path.Combine(Environment.GetEnvironmentVariable("CHINA_CLOCK_DATA_DIR"), "agenda.txt");
        var now = (DateTime)app.GetType("ChinaClock.MainClock").GetProperty("Now").GetValue(null, null);
        File.WriteAllText(path, now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + "|Existing");
        var reload = app.GetType("ChinaClock.AgendaStore").GetMethod("Reload");
        reload.Invoke(null, null);
        menu.Items[1].PerformClick();
        Application.DoEvents();
        var calendar = (Form)panel.GetValue(clock);
        var editor = (Form)calendar.GetType().GetField("_editor", fields).GetValue(calendar);
        var input = (TextBox)editor.GetType().GetField("_box", fields).GetValue(editor);
        if (!input.Focused || input.Text != "Existing\r\n" || input.SelectionStart != input.TextLength)
            throw new Exception("Quick add did not start on a new line.");
        input.SelectedText = "Draft";
        menu.Items[1].PerformClick();
        if (editor.IsDisposed || !editor.Visible || input.Text != "Existing\r\nDraft")
            throw new Exception("Quick add lost the active draft.");
        editor.Close();
        calendar.Close();
        File.Delete(path);
        reload.Invoke(null, null);
        menu.Items[4].PerformClick();
        if (!clock.IsDisposed) throw new Exception("Menu exit failed.");
        Console.WriteLine("PASS shared flat clock menu, immediate quick add and draft preservation.");
    }

    private static void CheckFirstRun(Assembly app, string data)
    {
        Type type = app.GetType("ChinaClock.FirstRunDialog", true);
        var begin = type.GetMethod("TryBegin", BindingFlags.NonPublic | BindingFlags.Static);
        object[] args = { Path.Combine(data, "new-profile") };
        if (!(bool)begin.Invoke(null, args) || (bool)begin.Invoke(null, args))
            throw new Exception("Welcome should only appear for a new profile.");
        // Only exercise the user's decision. Never write to the real auto-start registry key.
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        foreach (string choice in new[] { "accept", "uncheck", "close" })
        using (var dialog = (Form)Activator.CreateInstance(type))
        {
            var box = (CheckBox)type.GetField("_autoStart", fields).GetValue(dialog);
            if (!box.Checked) throw new Exception("Auto-start should be recommended by default.");
            dialog.Shown += delegate {
                if (choice == "close") { dialog.Close(); return; }
                if (choice == "uncheck") box.Checked = false;
                Control done = dialog.Controls["start"];
                typeof(Control).GetMethod("OnClick", fields).Invoke(done, new object[] { EventArgs.Empty });
            };
            dialog.ShowDialog();
            if ((bool)type.GetProperty("EnableAutoStart", fields).GetValue(dialog, null) != (choice == "accept"))
                throw new Exception("Incorrect startup decision: " + choice);
        }
        Console.WriteLine("PASS welcome shown once, checked, unchecked and dismissed.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckAgendaFocus(Assembly app)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        using (var calendar = (Form)Activator.CreateInstance(app.GetType("ChinaClock.CalendarPanel", true)))
        {
            calendar.Show();
            calendar.GetType().GetMethod("OpenAgenda").Invoke(calendar, new object[] { DateTime.Today });
            Application.DoEvents();
            var editor = (Form)calendar.GetType().GetField("_editor", fields).GetValue(calendar);
            var grid = (Rectangle)calendar.GetType().GetProperty("CalendarScreenBounds", fields).GetValue(calendar, null);
            if (editor.Owner != calendar || (grid.Contains(new Rectangle(grid.Location, editor.Size))
                && (Math.Abs(editor.Left + editor.Right - grid.Left - grid.Right) > 1
                    || Math.Abs(editor.Top + editor.Bottom - grid.Top - grid.Bottom) > 1)))
                throw new Exception("The editor should open over the calendar, excluding the detail card.");
            var input = (TextBox)editor.GetType().GetField("_box", fields).GetValue(editor);
            var preview = (ListBox)editor.GetType().GetField("_preview", fields).GetValue(editor);
            Point caret;
            if (!input.Focused || !GetCaretPos(out caret))
                throw new Exception("Opening the agenda editor did not focus the input.");
            var first = new Point(input.Left + caret.X, input.Top + caret.Y + 2);
            var hit = input.Parent.GetChildAtPoint(first, GetChildAtPointSkip.Invisible);
            if (hit != input)
                throw new Exception("Another control covers the empty agenda caret: " + hit);
            foreach (var target in new Control[] { input, input.Parent })
            {
                preview.Focus();
                var point = (IntPtr)0x00040004; // (4, 4) in text or padding
                SendMessage(target.Handle, 0x0201, (IntPtr)1, point);
                SendMessage(target.Handle, 0x0202, IntPtr.Zero, point);
                Application.DoEvents();
                if (!input.Focused || !GetCaretPos(out caret))
                    throw new Exception("Clicking inside the agenda box did not restore the caret.");
                foreach (char c in "09:00 \u5f00\u4f1a")
                    SendMessage(input.Handle, 0x0102, (IntPtr)c, IntPtr.Zero);
                if (input.Text != "09:00 \u5f00\u4f1a" || !preview.Items[0].ToString().Contains("09:00"))
                    throw new Exception("Agenda input did not reach the preview.");
                input.Clear();
                if (!input.Focused || input.Parent.GetChildAtPoint(first, GetChildAtPointSkip.Invisible) != input)
                    throw new Exception("The empty agenda caret was covered after clearing.");
            }
            editor.Close();
            calendar.Close();
        }
        Console.WriteLine("PASS agenda caret is clear on open, click, typing and clearing.");
    }

    // The hidden quota-demo main form still needs a real handle. Closing its visible
    // overlay must run FormClosed cleanup and terminate Application.Run's message loop.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckQuotaDemo(Assembly app)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        Type type = app.GetType("ChinaClock.ClockForm", true);
        using (var clock = (Form)Activator.CreateInstance(type, false, -1, false, false, false, false, false, false, true))
        {
            string failure = null;
            bool mainHandleCreated = false;
            var closeTimer = new System.Windows.Forms.Timer { Interval = 150 };
            var watchdog = new System.Windows.Forms.Timer { Interval = 4000 };
            closeTimer.Tick += delegate
            {
                closeTimer.Stop();
                try
                {
                    mainHandleCreated = clock.IsHandleCreated;
                    if (clock.Visible || (mainHandleCreated && IsWindowVisible(clock.Handle)))
                        throw new Exception("Quota demo must not show the taskbar clock.");
                    var overlay = (Form)type.GetField("_desktopOverlay", fields).GetValue(clock);
                    if (overlay == null || overlay.IsDisposed || !overlay.Visible)
                        throw new Exception("Quota demo did not create a visible overlay.");
                    overlay.Close();
                }
                catch (Exception error)
                {
                    failure = error.ToString();
                    Application.ExitThread();
                }
            };
            watchdog.Tick += delegate
            {
                watchdog.Stop();
                failure = "Closing the quota demo overlay did not exit the message loop.";
                Application.ExitThread();
            };
            closeTimer.Start();
            watchdog.Start();
            Application.Run(clock);
            closeTimer.Stop();
            watchdog.Stop();
            closeTimer.Dispose();
            watchdog.Dispose();
            if (failure != null) throw new Exception(failure);
            if (!mainHandleCreated)
                throw new Exception("Quota demo main form has no handle for Close/BeginInvoke.");
            if (type.GetField("_quotaService", fields).GetValue(clock) != null)
                throw new Exception("Quota demo shutdown did not dispose its quota service.");
        }
        Console.WriteLine("PASS quota demo hides the main clock and exits when its overlay closes.");
    }
}
