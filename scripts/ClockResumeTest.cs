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
        using (var clock = (Form)Activator.CreateInstance(type, false, -1, false, false, false, false, false, false))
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
            clock.Close();
        }
    }
}
