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
    private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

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
            Check(Assembly.LoadFrom(args[0]));
            Console.WriteLine("PASS fullscreen resume, embedded clock movement, click, hide, fallback and cleanup.");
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
        using (var clock = (Form)Activator.CreateInstance(type, false, -1, false, false, false, false, false, false))
        using (var tray = new Form { FormBorderStyle = FormBorderStyle.FixedToolWindow, StartPosition = FormStartPosition.Manual })
        using (var window = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual })
        {
            clock.Show();
            Application.DoEvents();
            // This desktop has no Explorer. Supply a real HWND and a deterministic free area.
            ((System.Windows.Forms.Timer)type.GetField("_fitTimer", fields).GetValue(clock)).Stop();
            Rectangle screen = Screen.PrimaryScreen.Bounds;
            tray.Bounds = new Rectangle(screen.Left, screen.Bottom - 160, screen.Width, 160);
            tray.Show();
            Point clientOrigin = tray.PointToScreen(Point.Empty);
            Rectangle taskbarArea = new Rectangle(clientOrigin.X, clientOrigin.Y, tray.ClientSize.Width, 48);
            type.GetField("_trayHwnd", fields).SetValue(clock, tray.Handle);
            type.GetField("_trayRect", fields).SetValue(clock, taskbarArea);
            type.GetField("_systemClockHidden", fields).SetValue(clock, true);
            var gap = type.GetField("_gap", fields);
            var childField = type.GetField("_embedded", fields);
            var free = new Rectangle(40, 2, 420, 44);
            Action fit = () => type.GetMethod("FitClockRect", fields).Invoke(clock, new object[] { Rectangle.Empty });
            // The default floating mode remains available when the native clock is hidden,
            // even if UI Automation cannot identify a free taskbar gap.
            gap.SetValue(clock, Rectangle.Empty);
            fit();
            if (childField.GetValue(clock) != null || !IsWindowVisible(clock.Handle)
                || (bool)type.GetField("_waitingForSpace", fields).GetValue(clock))
                throw new Exception("Default floating mode must not depend on taskbar gap detection.");

            gap.SetValue(clock, free);
            fit();
            var timer = (System.Windows.Forms.Timer)type.GetField("_uiTimer", fields).GetValue(clock);
            var face = type.GetField("_timeCore", fields);
            var update = type.GetMethod("UpdateClockVisibility", fields);
            Action sync = () => update.Invoke(clock, new object[] { window.Handle });
            window.Bounds = Screen.FromHandle(clock.Handle).Bounds;
            window.Show();
            sync();
            if (IsWindowVisible(clock.Handle) || timer.Enabled)
                throw new Exception("Fullscreen should hide the clock and pause its timer. Screen " + screen
                    + ", window " + window.Bounds + ", clock " + clock.Bounds + ", visible " + IsWindowVisible(clock.Handle)
                    + ", timer " + timer.Enabled + ", fullscreen " + type.GetMethod("IsFullscreenOnClockScreen",
                        BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { clock.Handle, window.Handle }));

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
                throw new Exception("The restored clock did not advance. Timer " + timer.Enabled + "/" + timer.Interval
                    + "ms, visible " + IsWindowVisible(clock.Handle) + ", waiting "
                    + type.GetField("_waitingForSpace", fields).GetValue(clock) + ", trayHidden "
                    + type.GetField("_trayHidden", fields).GetValue(clock) + ", face " + restored + ", current " + DateTime.Now.ToString("HH:mm:ss"));

            var mode = app.GetType("ChinaClock.Settings", true).GetField("EmbedInTaskbar");
            var width = app.GetType("ChinaClock.Settings", true).GetField("TaskbarWidth");
            mode.SetValue(null, true);
            gap.SetValue(clock, Rectangle.Empty);
            fit();
            if (childField.GetValue(clock) != null || IsWindowVisible(clock.Handle)
                || !(bool)type.GetField("_waitingForSpace", fields).GetValue(clock))
                throw new Exception("Embedded mode must hide both surfaces while no safe taskbar gap exists.");

            gap.SetValue(clock, free);
            fit();
            foreach (int size in new[] {120, 160, 200})
            {
                width.SetValue(null, size);
                fit();
                var surface = (Control)childField.GetValue(clock);
                int target = (int)type.GetMethod("TargetWidth", fields).Invoke(clock, null);
                if (surface == null || GetParent(surface.Handle) != tray.Handle || IsWindowVisible(clock.Handle)
                    || !IsWindowVisible(surface.Handle) || surface.Width != Math.Min(target, free.Width) || !timer.Enabled)
                    throw new Exception("The embedded clock did not take over at width " + size);
                Point expected = new Point(taskbarArea.Left + free.Right - Math.Min(target, free.Width), taskbarArea.Top + free.Top);
                if (surface.PointToScreen(Point.Empty) != expected || surface.Height != free.Height)
                    throw new Exception("The child screen rectangle did not match the taskbar client target at width " + size
                        + ". Expected " + expected + ", actual " + surface.PointToScreen(Point.Empty) + "/" + surface.Size);
            }
            var taskbarHandle = type.GetField("_trayHwnd", fields);
            IntPtr realTaskbar = (IntPtr)taskbarHandle.GetValue(clock);
            taskbarHandle.SetValue(clock, IntPtr.Zero);
            type.GetMethod("PlaceClock", fields).Invoke(clock, new object[] { new Rectangle(taskbarArea.Left + 40, taskbarArea.Top + 2, 160, 44) });
            if (childField.GetValue(clock) != null || IsWindowVisible(clock.Handle)
                || !(bool)type.GetField("_waitingForSpace", fields).GetValue(clock))
                throw new Exception("A rejected child window must hide the clock instead of showing a floating fallback.");
            taskbarHandle.SetValue(clock, realTaskbar);
            fit();
            if (childField.GetValue(clock) == null || !IsWindowVisible(((Control)childField.GetValue(clock)).Handle))
                throw new Exception("The embedded clock did not recover after the taskbar became available.");

            Control child = (Control)childField.GetValue(clock);
            Point start = child.PointToScreen(Point.Empty);
            tray.Top += 20;
            sync();
            if (child.PointToScreen(Point.Empty) != new Point(start.X, start.Y + 20))
                throw new Exception("The child did not follow the parent exactly once.");
            tray.Top = screen.Bottom - 2;
            sync();
            if (IsWindowVisible(child.Handle) || timer.Enabled) throw new Exception("Hidden tray exposed the clock.");
            tray.Top = screen.Bottom - 160;
            sync();
            if (!IsWindowVisible(child.Handle) || !timer.Enabled || IsWindowVisible(clock.Handle))
                throw new Exception("Reveal did not resume the child exclusively.");
            typeof(Control).GetMethod("OnMouseUp", fields).Invoke(child,
                new object[] { new MouseEventArgs(MouseButtons.Middle, 1, 5, 5, 0) });
            var page = (Form)type.GetField("_settings", fields).GetValue(clock);
            if (page == null || !page.Visible || child.ContextMenuStrip != clock.ContextMenuStrip)
                throw new Exception("The child lost clock actions or its context menu.");
            page.Close();
            IntPtr previous = child.Handle;
            gap.SetValue(clock, Rectangle.Empty);
            fit();
            if (IsWindow(previous) || IsWindowVisible(clock.Handle) || timer.Enabled)
                throw new Exception("An occupied taskbar must release both surfaces.");
            gap.SetValue(clock, free);
            fit();
            mode.SetValue(null, false);
            fit();
            if (childField.GetValue(clock) != null || !IsWindowVisible(clock.Handle) || !timer.Enabled)
                throw new Exception("Switching off must restore the floating clock.");
            mode.SetValue(null, true);
            fit();
            IntPtr lastChild = ((Control)childField.GetValue(clock)).Handle;
            clock.Close();
            if (IsWindow(lastChild) || !IsWindow(tray.Handle)) throw new Exception("Invalid child cleanup on exit.");
        }
    }
}
