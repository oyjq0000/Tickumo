// Run the built clock on a separate Windows desktop. A visible overlay alone
// does not prove that its WinForms timer restarted after leaving fullscreen.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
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
    private static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern bool GetCaretPos(out Point point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern bool EnableWindow(IntPtr hwnd, bool enable);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string windowName);
    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetProp(IntPtr hwnd, string name, IntPtr value);

    private const int GW_OWNER = 4;
    private const int WM_CLOSE = 0x0010;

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
            // Program.Main is never run here, so declare DPI awareness the way the product does
            // (windows/Core/Program.cs) or Windows virtualizes this process to 96 DPI.
            SetProcessDPIAware();
            Assembly app = Assembly.LoadFrom(args[0]);
            if (args.Length > 1 && args[1] == "--wide-recovery") { CheckWideRecovery(app, data); return 0; }
            if (args.Length > 1 && args[1] == "--panel-startup") { CheckPanelStartup(app, data, true); return 0; }
            if (args.Length > 1 && args[1] == "--agenda-actions") { CheckAgendaActions(app, data); return 0; }
            if (args.Length > 1 && args[1] == "--widgets") { CheckWidgetActions(app, data); return 0; }
            if (args.Length > 1 && args[1] == "--desktop-widgets") { CheckDesktopWidgets(app, data); return 0; }
            if (args.Length > 1 && args[1] == "--widget-menu") { CheckWidgetMenu(app, data); return 0; }
            if (args.Length > 1 && args[1] == "--resize") { CheckWidgetResizing(app, data); return 0; }
            if (args.Length > 1 && args[1] == "--about") { CheckAboutPage(app, data); return 0; }
            if (args.Length > 1 && args[1] == "--widget-settings") { CheckWidgetSettingsPage(app, data); return 0; }
            if (args.Length > 1 && args[1] == "--settings-modal") { Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException); CheckSettingsModals(app); return 0; }
            if (args.Length > 1 && args[1] == "--owned-modal") { CheckOwnedModal(app, data); return 0; }
            if (args.Length > 1 && args[1] == "--toolbar") { CheckToolbar(app, data); return 0; }
            // 窗口过程里抛出的异常要直接冒到测试里，否则私有桌面上会弹出一个没人能点的异常对话框。
            if (args.Length > 1 && args[1] == "--dropdown") { Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException); CheckDropdownList(app); CheckCalDavDialog(app); return 0; }
            Check(app);
            CheckWideRecovery(app, data);
            CheckOwnedModal(app, data);
            CheckSettingsModals(app);
            CheckAgendaFocus(app);
            CheckFirstRun(app, data);
            CheckQuotaDemo(app);
            CheckDesktopWidgets(app, data);
            CheckWidgetActions(app, data);
            CheckToolbar(app, data);
            CheckDropdownList(app);
            CheckCalDavDialog(app);
            CheckAboutPage(app, data);
            CheckWidgetSettingsPage(app, data);
            CheckWidgetResizing(app, data);
            CheckWidgetMenu(app, data);
            CheckAgendaActions(app, data);
            CheckPanelStartup(app, data, false);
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

    private sealed class SimulatedBridge : Form
    {
        internal bool RejectNextResize;
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            const int WM_WINDOWPOSCHANGING = 0x0046, SWP_NOSIZE = 1;
            if (!RejectNextResize || m.Msg != WM_WINDOWPOSCHANGING) return;
            // WINDOWPOS.flags follows two handles and four 32-bit coordinates.
            int offset = 2 * IntPtr.Size + 4 * sizeof(int);
            int flags = Marshal.ReadInt32(m.LParam, offset);
            if ((flags & SWP_NOSIZE) != 0) return;
            Marshal.WriteInt32(m.LParam, offset, flags | SWP_NOSIZE);
            RejectNextResize = false;
        }
    }

    // 在隔离桌面上用无边框窗模拟任务栏子窗，不改动实际 Explorer。
    private static void CheckWideRecovery(Assembly app, string data)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        Type type = app.GetType("ChinaClock.ClockForm", true);
        var mark = type.GetMethod("MarkReservation", flags);
        var restore = type.GetMethod("RestoreMarkedWidth", flags);
        var owner = (IntPtr)type.GetField("WideOwner", flags).GetValue(null);
        using (var bridge = new SimulatedBridge { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual })
        {
            bridge.Bounds = new Rectangle(20, 20, 640, 48);
            bridge.Show();
            Rectangle original = bridge.Bounds;
            Action reserve = delegate {
                if (!(bool)mark.Invoke(null, new object[] { bridge.Handle, original.Width, 79 }))
                    throw new Exception("Could not mark the simulated taskbar.");
                bridge.Width = original.Width - 79;
            };
            Action<IntPtr> release = pid => restore.Invoke(null, new object[] { bridge.Handle, pid, original });
            reserve();
            release(new IntPtr(-1));
            if (bridge.Width != original.Width - 79) throw new Exception("Another owner released the slot.");
            release(owner);
            if (bridge.Bounds != original) throw new Exception("The wide slot did not return to full width.");
            bridge.Width -= 79;
            release(owner);
            if (bridge.Width != original.Width - 79) throw new Exception("An unmarked slot changed.");
            reserve();
            if (!SetProp(bridge.Handle, "Tickumo.WideClock.Previous", new IntPtr(79)) ||
                !(bool)mark.Invoke(null, new object[] { bridge.Handle, original.Width, 95 }))
                throw new Exception("Could not simulate an interrupted resize.");
            release(owner);
            if (bridge.Bounds != original) throw new Exception("Interrupted resize lost the previous width.");
            reserve();
            bridge.RejectNextResize = true;
            release(owner);
            if (bridge.RejectNextResize || bridge.Width != original.Width - 79)
                throw new Exception("The simulated taskbar did not reject the first resize.");
            release(owner);
            if (bridge.Bounds != original) throw new Exception("Rejected resize lost the recovery marker.");
            reserve();
            bridge.Width -= 10;
            release(owner);
            if (bridge.Width != original.Width - 89) throw new Exception("Recovery overwrote a newer layout.");
        }
        // Exercise the exact native image bundled into the application, without touching Explorer.
        string helper = Path.Combine(data, "TickumoClockRestore.exe");
        using (var resource = app.GetManifestResourceStream("ChinaClock.TickumoClockRestore.exe"))
        using (var file = File.Create(helper)) resource.CopyTo(file);
        string id = Guid.NewGuid().ToString("N");
        using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\Tickumo.Ready." + id))
        using (var stop = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\Tickumo.Stop." + id))
        using (var guard = Process.Start(new ProcessStartInfo(helper, owner.ToInt32() + " " + id) { UseShellExecute = false }))
        {
            try
            {
                if (!ready.WaitOne(3000) || guard.HasExited) throw new Exception("Native helper did not arm.");
            }
            finally
            {
                stop.Set();
                if (!guard.WaitForExit(3000) || guard.ExitCode != 0) throw new Exception("Native helper did not stop cleanly.");
            }
        }
        CheckWideGuard(type, helper, owner);
        Console.WriteLine("PASS native recovery handshake, ownership, interrupted resize, repeat cleanup and external layout changes.");
    }

    private static void CheckWideGuard(Type type, string helper, IntPtr owner)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        using (var clock = (Form)Activator.CreateInstance(type, false, -1, false, false, false, false, false, false, true))
        {
            var arm = type.GetMethod("TryArmWideGuard", flags);
            var guard = type.GetField("_wideGuard", flags);
            var stop = type.GetField("_wideStop", flags);
            Action release = () => type.GetMethod("StopWideGuard", flags).Invoke(clock, null);
            int launches = 0;
            Func<string, Process> launch = id => {
                launches++;
                return Process.Start(new ProcessStartInfo(helper, owner.ToInt32() + " " + id) { UseShellExecute = false });
            };
            Func<bool> ensure = () => (bool)arm.Invoke(clock, new object[] { launch });
            try
            {
                if (!ensure()) throw new Exception("Could not arm the isolated helper.");
                using (var first = Process.GetProcessById(((Process)guard.GetValue(clock)).Id))
                {
                    ((Process)guard.GetValue(clock)).SafeHandle.Dispose();
                    if (!ensure()) throw new Exception("A closed safe handle disabled the clock.");
                    ((Process)guard.GetValue(clock)).Dispose();
                    if (!ensure() || launches != 1 || ((Process)guard.GetValue(clock)).Id != first.Id)
                        throw new Exception("A disposed wrapper replaced a live helper.");
                    first.Kill();
                    if (!first.WaitForExit(3000) || !ensure() || launches != 2)
                        throw new Exception("The exited helper was not replaced exactly once.");
                }
                using (var second = Process.GetProcessById(((Process)guard.GetValue(clock)).Id))
                {
                    ((EventWaitHandle)stop.GetValue(clock)).Dispose();
                    release();
                    release();
                    if (!second.WaitForExit(3000))
                        throw new Exception("The helper failed to stop after losing the event handle.");
                }
                Func<string, Process> fail = id => { throw new IOException("Test launch failure"); };
                if ((bool)arm.Invoke(clock, new object[] { fail }) || ensure() || launches != 2 ||
                    guard.GetValue(clock) != null || stop.GetValue(clock) != null)
                    throw new Exception("A failed launch left stale state or triggered an immediate retry.");
                type.GetField("_wideGuardRetryAt", flags).SetValue(clock, DateTime.MinValue);
                if (!ensure() || launches != 3) throw new Exception("The helper did not retry.");
                using (var last = Process.GetProcessById(((Process)guard.GetValue(clock)).Id))
                {
                    release();
                    if (!last.WaitForExit(3000)) throw new Exception("Retry leaked a helper.");
                }
            }
            finally { release(); }
        }
        Console.WriteLine("PASS wide guard handle recovery, helper exit, repeat stop and launch retry.");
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
            var suspended = type.GetField("_wideSuspended", fields);
            if (IsWindowVisible(clock.Handle) || timer.Enabled || !(bool)suspended.GetValue(clock))
                throw new Exception("Fullscreen should hide the clock, suspend the wide slot and pause its timer.");

            // Simulate a long fullscreen session without changing the system clock.
            type.GetMethod("UpdateTime", fields).Invoke(clock, new object[] { DateTime.UtcNow.AddHours(-1) });
            string stale = (string)face.GetValue(clock);
            window.Size = new Size(320, 200);
            sync();
            string restored = (string)face.GetValue(clock);
            if (!IsWindowVisible(clock.Handle) || !timer.Enabled || restored == stale || (bool)suspended.GetValue(clock))
                throw new Exception("The overlay did not resume with the current time.");

            var watch = Stopwatch.StartNew();
            while (restored == (string)face.GetValue(clock) && watch.ElapsedMilliseconds < 3000)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
            if (restored == (string)face.GetValue(clock))
                throw new Exception("The restored clock did not advance.");
            // When Windows removes its clock, a notification icon can take the old slot.
            // Model both settings transitions without changing the user's registry.
            Rectangle screen = Screen.PrimaryScreen.Bounds;
            Rectangle taskbar = new Rectangle(screen.Left, screen.Bottom - 48, screen.Width, 48);
            Rectangle slot = new Rectangle(taskbar.Right - 96, taskbar.Top, 88, 48);
            Rectangle icon = new Rectangle(taskbar.Right - 50, taskbar.Top + 4, 32, 40);
            using (var tray = new Form { FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.Manual, Bounds = taskbar })
            {
                tray.Show();
                type.GetField("_trayHwnd", fields).SetValue(clock, tray.Handle);
                type.GetField("_trayRect", fields).SetValue(clock, taskbar);
                var fit = type.GetMethod("FitClockRect", fields);
                Action<Rectangle, bool> place = (rect, hidden) =>
                    fit.Invoke(clock, new object[] { rect, hidden });
                place(slot, false);
                if (!IsWindowVisible(clock.Handle) || !clock.Bounds.IntersectsWith(icon))
                    throw new Exception("Missing initial clock above the simulated slot.");
                place(Rectangle.Empty, true);
                sync();
                // A probe started before hiding the native clock can complete late.
                place(slot, true);
                if (IsWindowVisible(clock.Handle) || timer.Enabled ||
                    !((Rectangle)type.GetField("_nativeRect", fields).GetValue(clock)).IsEmpty ||
                    !((NotifyIcon)type.GetField("_icon", fields).GetValue(clock)).Visible)
                    throw new Exception("Hidden Windows clock must release its slot and keep the tray icon.");
                place(slot, false);
                if (!IsWindowVisible(clock.Handle) || !timer.Enabled || !clock.Bounds.IntersectsWith(slot))
                    throw new Exception("Restoring the Windows clock did not restore the overlay.");
                type.GetField("_trayHwnd", fields).SetValue(clock, IntPtr.Zero);
                type.GetField("_anchorTray", fields).SetValue(clock, Rectangle.Empty);
                Console.WriteLine("PASS hidden native clock releases tray slot and resumes after restore.");
            }
            CheckClockMenu(app, clock);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckSettingsModals(Assembly app)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var settingsType = app.GetType("ChinaClock.SettingsForm", true);
        var editType = app.GetType("ChinaClock.IcsEditForm", true);
        using (var settings = (Form)Activator.CreateInstance(settingsType, null, 3))
        using (var list = (Form)Activator.CreateInstance(app.GetType("ChinaClock.IcsForm", true), new object[] { null }))
        using (var edit = (Form)Activator.CreateInstance(editType, fields, null, new object[] { null }, null))
        {
            settings.Show();
            Application.DoEvents();
            Exception failure = null;
            Action<Form, Form> check = delegate(Form owner, Form modal)
            {
                Form shade = owner.OwnedForms.Single(f => f != modal);
                if (!shade.Visible || shade.ShowInTaskbar || shade.Bounds != owner.Bounds ||
                    !IsAbove(modal, shade) || !IsAbove(shade, owner) || IsWindowEnabled(owner.Handle))
                    throw new Exception("Settings overlay obscures the active dialog or misses its owner.");
            };
            edit.Shown += delegate
            {
                try { check(list, edit); }
                catch (Exception ex) { failure = ex; }
                finally { edit.Close(); }
            };
            list.Shown += delegate
            {
                try
                {
                    check(settings, list);
                    edit.ShowDialog(list);
                    if (list.OwnedForms.Length != 0 || !IsWindowEnabled(list.Handle))
                        throw new Exception("Closing the editor left an overlay on the list.");
                    check(settings, list);
                }
                catch (Exception ex) { failure = ex; }
                finally { list.Close(); }
            };
            list.ShowDialog(settings);
            if (failure != null) throw failure;
            if (settings.OwnedForms.Length != 0 || !IsWindowEnabled(settings.Handle))
                throw new Exception("Closing the subscription list did not restore settings.");
            Console.WriteLine("PASS nested settings dialogs dim only their owners and release both overlays.");
            settingsType.GetMethod("OpenSettingsPage", fields).Invoke(settings, new object[] { 0 });
            Application.DoEvents();
            Rectangle original = settings.Bounds;
            var previewField = settingsType.GetField("_calendarPreview", fields);
            var preview = (Form)previewField.GetValue(settings);
            if (preview != null)
            {
                if (preview.Owner != settings || !preview.Visible || preview.Right > settings.Left ||
                    preview.Bottom != settings.Bottom)
                    throw new Exception("Calendar preview should sit to the left of its owner.");
                using (var other = new Form())
                {
                    other.Show();
                    other.Activate();
                    Application.DoEvents();
                    if (!preview.Visible || previewField.GetValue(settings) != preview)
                        throw new Exception("Switching focus closed the calendar preview.");
                }
                settingsType.GetMethod("OpenSettingsPage", fields).Invoke(settings, new object[] { 1 });
                if (settings.Bounds != original || previewField.GetValue(settings) != null || !preview.IsDisposed)
                    throw new Exception("Switching settings page moved the window or left a preview behind.");
                Console.WriteLine("PASS left calendar preview stays with settings and closes on page change.");
            }
        }
    }

    // G1: while the clock itself owns a modal dialog (reminder choice, overlay
    // failure box) the C6 self-heal must pause so the clock stays disabled and the
    // dialog is truly modal; after both close, an external disable must still
    // self-heal within about a second.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckOwnedModal(Assembly app, string data)
    {
        File.WriteAllText(Path.Combine(data, "settings.ini"),
            "AutoFetchHolidays=False\r\nHotkeyEnabled=False\r\nShowSeconds=True\r\nCustomTimeFormat=HH:mm:ss\r\n");
        const BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = app.GetType("ChinaClock.ClockForm", true);
        var noticeType = app.GetType("ChinaClock.ReminderNotice", true);
        using (var clock = (Form)Activator.CreateInstance(type, false, -1, false, false, false, false, false, false, false))
        {
            clock.Show();
            Application.DoEvents();
            if (!IsWindowEnabled(clock.Handle))
                throw new Exception("Clock should start enabled.");

            // Two pending notices make SnoozeReminder open its owned choice dialog.
            var notices = (System.Collections.IList)type.GetField("_recentNotices", f).GetValue(clock);
            for (int i = 0; i < 2; i++)
            {
                var notice = Activator.CreateInstance(noticeType);
                noticeType.GetField("Id", f).SetValue(notice, "g1-" + i);
                noticeType.GetField("Title", f).SetValue(notice, "提醒 G1-" + i);
                noticeType.GetField("Text", f).SetValue(notice, "regression");
                noticeType.GetField("Time", f).SetValue(notice, "10:0" + i);
                notices.Add(notice);
            }

            Exception failure = null;
            Form dialog = null;
            var watch = Stopwatch.StartNew();
            using (var timer = new System.Windows.Forms.Timer { Interval = 100 })
            {
                timer.Tick += delegate
                {
                    try
                    {
                        if (dialog == null)
                        {
                            Form[] owned = clock.OwnedForms;
                            if (owned.Length > 0)
                            {
                                dialog = owned[0];
                                if (dialog.GetType().Name != "ReminderChoiceDialog")
                                    throw new Exception("Unexpected owned dialog: " + dialog.GetType().Name);
                            }
                            return;
                        }
                        if (!dialog.Modal)
                            throw new Exception("Reminder choice dialog is not modal.");
                        if (IsWindowEnabled(clock.Handle))
                            throw new Exception("Clock must stay disabled while its own dialog is open.");
                        if (watch.ElapsedMilliseconds < 1800) return;
                    }
                    catch (Exception ex) { failure = ex; }
                    timer.Stop();
                    if (dialog != null) dialog.Close();
                };
                timer.Start();
                type.GetMethod("SnoozeReminder", f).Invoke(clock, null);
            }
            if (failure != null) throw failure;
            if (dialog == null || !dialog.IsDisposed)
                throw new Exception("The owned reminder dialog never closed.");

            var resumed = Stopwatch.StartNew();
            while (!IsWindowEnabled(clock.Handle) && resumed.ElapsedMilliseconds < 1500)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }
            if (!IsWindowEnabled(clock.Handle))
                throw new Exception("Clock should be enabled again after its dialog closed.");

            // Same pause contract for the owned failure MessageBox. On this private
            // desktop the only window of the native dialog class is that message box.
            Exception boxFailure = null;
            IntPtr box = IntPtr.Zero;
            var boxWatch = Stopwatch.StartNew();
            using (var timer = new System.Windows.Forms.Timer { Interval = 100 })
            {
                timer.Tick += delegate
                {
                    try
                    {
                        if (box == IntPtr.Zero)
                        {
                            box = FindWindow("#32770", null);
                            if (box != IntPtr.Zero && GetWindow(box, GW_OWNER) != clock.Handle)
                                throw new Exception("Failure message box is not owned by the clock.");
                            return;
                        }
                        if (IsWindowEnabled(clock.Handle))
                            throw new Exception("Clock must stay disabled while its owned message box is open.");
                        if (boxWatch.ElapsedMilliseconds < 1800) return;
                    }
                    catch (Exception ex) { boxFailure = ex; }
                    timer.Stop();
                    if (box != IntPtr.Zero) SendMessage(box, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                };
                timer.Start();
                type.GetMethod("NotifyOverlayFailure", f).Invoke(clock, new object[] { true });
            }
            if (boxFailure != null) throw boxFailure;
            if (box == IntPtr.Zero) throw new Exception("Failure message box never appeared.");

            // With both owned dialogs gone the self-heal must be active again.
            EnableWindow(clock.Handle, false);
            var recover = Stopwatch.StartNew();
            while (!IsWindowEnabled(clock.Handle) && recover.ElapsedMilliseconds < 3500)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }
            if (!IsWindowEnabled(clock.Handle))
                throw new Exception("External disable did not self-heal after the owned dialogs closed.");
            Console.WriteLine("PASS owned modal dialogs pause the C6 self-heal and external disable still recovers.");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool HasDarkTextOnOrange(Control button)
    {
        // TextC only describes neutral buttons. Check the painted confirmation, including in dark mode.
        using (var bitmap = new Bitmap(button.Width, button.Height))
        {
            button.DrawToBitmap(bitmap, button.ClientRectangle);
            Color fill = bitmap.GetPixel(bitmap.Width / 8, bitmap.Height / 2);
            if (fill.R <= fill.G || fill.G <= fill.B) return false;
            for (int y = bitmap.Height / 4; y < bitmap.Height * 3 / 4; y++)
                for (int x = bitmap.Width / 4; x < bitmap.Width * 3 / 4; x++)
                {
                    Color ink = bitmap.GetPixel(x, y);
                    if (ink.R < 90 && ink.G < 90 && ink.B < 100) return true;
                }
            return false;
        }
    }

    // A disabled layered shade can intercept both title-bar and child-control clicks.
    // Test actual desktop hit targets, not just the controls' Visible/Enabled state.
    private static void CheckUpdateHitTargets(Form clock, Form owner, Form dialog, Control primary)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var close = (Rectangle)dialog.GetType().BaseType.GetField("_closeRect", fields).GetValue(dialog);
        Point point = new Point(close.Left + close.Width / 2, close.Top + close.Height / 2);
        Form shade = owner.OwnedForms.Single(w => w.GetType().Name == "DialogShade");
        Action check = delegate
        {
            Application.DoEvents();
            if (WindowFromPoint(dialog.PointToScreen(point)) != dialog.Handle ||
                WindowFromPoint(primary.PointToScreen(new Point(primary.Width / 2, primary.Height / 2))) != primary.Handle)
                throw new Exception("Update close or confirmation button is covered after raising settings.");
            if (IsWindowEnabled(owner.Handle) || IsWindowEnabled(shade.Handle))
                throw new Exception("Reactivating the update dialog enabled the backdrop or owner.");
        };
        check();
        using (var other = new Form { StartPosition = FormStartPosition.Manual, Bounds = dialog.Bounds })
        {
            other.Show();
            other.Activate();
            Application.DoEvents();
            if (!IsAbove(other, dialog)) throw new Exception("Could not cover settings before reactivation.");
            // The clock click and global shortcut bring the active dialog back via RaiseSettings.
            clock.GetType().GetMethod("SmartPanelToggle", fields).Invoke(clock, null);
            check();
            if (!IsAbove(dialog, shade) || !IsAbove(shade, owner) || dialog.TopMost || shade.TopMost)
                throw new Exception("Raising settings restored the wrong window order.");
        }
        // Even a transient z-order change must not leave an unclickable dialog.
        shade.TopMost = true;
        shade.TopMost = false;
        check();
        dialog.Left = owner.Left + (owner.Width - dialog.Width) / 4;
        check();
        IntPtr target = WindowFromPoint(dialog.PointToScreen(point));
        if (target != dialog.Handle) throw new Exception("Close no longer hits the update dialog.");
        SendMessage(target, 0x0201, (IntPtr)1, (IntPtr)(point.X | (point.Y << 16))); // WM_LBUTTONDOWN
        if (dialog.DialogResult == DialogResult.None) throw new Exception("Update title-bar close did not dismiss the modal.");
    }

    // Use the cached release entry so ShowDialog runs normally without contacting GitHub.
    private static void InspectUpdateDialog(Form owner, Control entry, Action<Form> inspect)
    {
        if (!entry.Enabled || entry.Text != "查看更新") throw new Exception("No entry for the cached release.");
        Exception failure = null;
        Form dialog = null;
        using (var timer = new System.Windows.Forms.Timer { Interval = 60 })
        {
            timer.Tick += delegate
            {
                dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(w => w.Modal && w.Visible);
                if (dialog == null) return;
                timer.Stop();
                try
                {
                    if (dialog.GetType().Name != "UpdateDialog" || dialog.Owner != owner || IsWindowEnabled(owner.Handle) ||
                        !Screen.FromControl(owner).WorkingArea.Contains(dialog.Bounds))
                        throw new Exception("The update must open in a visible modal owned by Settings.");
                    inspect(dialog);
                }
                catch (Exception ex) { failure = ex; }
                finally { if (dialog.Visible) dialog.Close(); }
            };
            timer.Start();
            typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(entry, new object[] { EventArgs.Empty });
        }
        if (failure != null) throw new Exception("Update dialog check failed.", failure);
        if (dialog == null || !dialog.IsDisposed || !IsWindowEnabled(owner.Handle))
            throw new Exception("The update dialog did not open, dispose or release Settings.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckAboutPage(Assembly app, string data)
    {
        const BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var clockType = app.GetType("ChinaClock.ClockForm", true);
        var releaseType = app.GetType("ChinaClock.AppRelease", true);
        int about = (int)app.GetType("ChinaClock.SettingsForm", true)
            .GetField("AboutPage", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).GetValue(null);
        var version = app.GetName().Version;
        string newer = "v" + version.Major + "." + (version.Minor + 1);
        string preferences = Path.Combine(data, "updates.json");
        foreach (int theme in new[] { 1, 2 })
        {
            File.WriteAllText(Path.Combine(data, "settings.ini"),
                "AutoFetchHolidays=False\nHotkeyEnabled=False\nAccent=#D97941\nThemeMode=" + theme + "\n");
            File.Delete(preferences);
            // --settings:<AboutPage> opens the about page directly; opening it must not start a release lookup.
            using (var clock = (Form)Activator.CreateInstance(clockType, false, about, false, false, false, false, false, false, false))
            {
                clock.Show();
                Application.DoEvents();
                var form = (Form)clockType.GetField("_settings", f).GetValue(clock);
                var t = form.GetType();
                var nav = (Panel)t.GetField("_nav", f).GetValue(form);
                Rectangle last = (Rectangle)t.GetMethod("NavRect", f).Invoke(form, new object[] { about });
                // The bottom of the navigation holds just the version label, below every page.
                if ((int)t.GetField("_page", f).GetValue(form) != about || nav.Controls.Count != 1 || !(nav.Controls[0] is Label) ||
                    nav.Controls[0].Top < last.Bottom || !nav.ClientRectangle.Contains(nav.Controls[0].Bounds))
                    throw new Exception("The navigation bottom must be just the version label below the pages.");
                string suffix = theme == 1 ? "-light" : "-dark";
                Snapshot(form, "settings" + suffix);
                var updates = t.GetField("_updates", f).GetValue(form);
                var service = updates.GetType();
                var state = service.GetField("State", f).GetValue(updates);
                var editing = service.GetMethod("Editing", BindingFlags.Static | BindingFlags.NonPublic);
                var click = typeof(Control).GetMethod("OnClick", f);
                Action refresh = delegate { service.GetMethod("Refresh", f).Invoke(updates, null); Application.DoEvents(); };
                var checking = service.GetField("Checking", f);
                var latest = service.GetField("Latest", f);
                var installing = service.GetField("Installing", f);
                var status = service.GetField("Status", f);
                var content = (Panel)t.GetField("_content", f).GetValue(form);
                var versionLabel = (Label)t.GetField("_aboutVersion", f).GetValue(form);
                var check = (Control)t.GetField("_aboutCheck", f).GetValue(form);
                var auto = (CheckBox)t.GetField("_cbAutoUpdate", f).GetValue(form);
                int row = auto.Top;
                if ((bool)checking.GetValue(updates) || auto.Checked || !versionLabel.Text.Contains("尚未检查更新") ||
                    check.Text != "检查更新" || !check.Enabled || content.VerticalScroll.Visible)
                    throw new Exception("Opening About started a check or displayed an expanded result.");
                string sample = "•  精简月历底栏，常用操作更容易找到。\r\n\r\n" +
                    "•  调整桌面组件的圆角和边框，让卡片与壁纸自然过渡。\r\n\r\n" +
                    "•  修复自定义工具栏偶尔被月历遮挡的问题。";
                string digest = new string('a', 64);
                Action<string, string, string> release = delegate(string tag, string hash, string text)
                {
                    latest.SetValue(updates, Activator.CreateInstance(releaseType, f, null, new object[] { tag, hash, text }, null));
                    state.GetType().GetField("Known", f).SetValue(state, tag);
                    refresh();
                };
                // A background check can change the entry, but must not move the rows or steal focus.
                checking.SetValue(updates, true);
                refresh();
                if (check.Enabled || auto.Top != row) throw new Exception("An in-flight check moved rows or allowed a second check.");
                checking.SetValue(updates, false);
                release(newer, digest, sample);
                if (auto.Top != row || content.VerticalScroll.Visible || form.OwnedForms.Any(w => w.Visible && w.Modal) ||
                    content.Controls.Cast<Control>().Any(c => c.Visible && (c is Panel && ((Panel)c).AutoScroll ||
                        c.Text == "确认更新" || c.Text == "明天提醒" || c.Text == "跳过此版")))
                    throw new Exception("An update expanded About or appeared without a user request.");
                foreach (Control c in content.Controls)
                    if (c.Left < 0 || c.Right > content.ClientSize.Width)
                        throw new Exception("Page overflow: " + c.Text);

                Func<Form, string, Control> field = (d, name) => (Control)d.GetType().GetField(name, f).GetValue(d);
                InspectUpdateDialog(form, check, delegate(Form dialog)
                {
                    var notes = (Label)field(dialog, "_notes");
                    var log = (Panel)field(dialog, "_scroll");
                    var primary = field(dialog, "_primary");
                    var later = field(dialog, "_later");
                    var skip = field(dialog, "_skip");
                    var retry = field(dialog, "_retry");
                    Snapshot(dialog, "update" + suffix);
                    if (dialog.Text != "发现新版本 " + newer || primary.Text != "确认更新" || !primary.Visible || !primary.Enabled ||
                        !(bool)primary.GetType().GetField("Primary", f).GetValue(primary) || !HasDarkTextOnOrange(primary) ||
                        notes.UseMnemonic || !notes.Text.Contains("圆角") || (bool)installing.GetValue(updates) || (bool)editing.Invoke(null, null))
                        throw new Exception("Missing release details, unsafe confirmation or dialog blocked its own update.");

                    checking.SetValue(updates, true);
                    refresh();
                    if (dialog.Text != "正在检查更新…" || primary.Visible || later.Visible || skip.Visible || retry.Enabled && retry.Visible)
                        throw new Exception("An update action was available before the check completed.");
                    checking.SetValue(updates, false);
                    latest.SetValue(updates, null);
                    status.SetValue(updates, "连接失败，请检查网络或手动下载");
                    refresh();
                    if (dialog.Text != "暂时无法检查更新" || !retry.Visible || !retry.Enabled || retry.Text != "重新检查" ||
                        !notes.Text.Contains("连接失败") || primary.Visible)
                        throw new Exception("No retry or stale update action after a failed check.");
                    status.SetValue(updates, null);
                    release("v0.1", null, "");
                    if (!notes.Text.Contains("暂无") || primary.Visible || dialog.Text.Contains("v0.1") || log.VerticalScroll.Visible)
                        throw new Exception("Downgrade, missing log or a scrollbar around a one-line log.");
                    release(newer, null, "手动升级。");
                    if (dialog.Text != "发现新版本 " + newer || primary.Text != "手动下载" ||
                        !primary.Visible || !later.Visible || !skip.Visible ||
                        (bool)primary.GetType().GetField("Primary", f).GetValue(primary) ||
                        (Color)primary.GetType().GetField("TextC", f).GetValue(primary) == Color.White)
                        throw new Exception("Offered an unverified update or hid the manual download button.");

                    release(newer, digest, string.Join("\r\n\r\n", Enumerable.Repeat(sample, 8)));
                    if (!log.VerticalScroll.Visible || log.HorizontalScroll.Visible || content.VerticalScroll.Visible || auto.Top != row)
                        throw new Exception("Only the release notes should scroll.");
                    var actions = new[] { retry, later, skip, primary };
                    var positions = actions.Select(c => c.Bounds).ToArray();
                    log.AutoScrollPosition = new Point(0, log.DisplayRectangle.Height);
                    refresh();
                    if (log.AutoScrollPosition.Y >= 0 || !positions.SequenceEqual(actions.Select(c => c.Bounds)) ||
                        actions.Any(c => !c.Visible || !dialog.ClientRectangle.Contains(c.Bounds) || c.Top < log.Bottom ||
                            actions.Any(other => other != c && other.Bounds.IntersectsWith(c.Bounds))) ||
                        form.OwnedForms.Count(w => w.Modal && w.Visible) != 1)
                        throw new Exception("Refreshing long notes lost the scroll position, covered actions or duplicated the modal.");

                    using (var editor = new Form())
                    {
                        editor.Show();
                        if (!(bool)editing.Invoke(null, null)) throw new Exception("Restart allowed with editor open.");
                        click.Invoke(primary, new object[] { EventArgs.Empty });
                        if ((bool)installing.GetValue(updates) || status.GetValue(updates) == null ||
                            !field(dialog, "_hint").Text.Contains("编辑"))
                            throw new Exception("Editor did not block install or the warning was hidden.");
                    }
                    status.SetValue(updates, null);
                    dialog.GetType().GetMethod("ProcessCmdKey", f).Invoke(dialog, new object[] { new Message(), Keys.Escape });
                    if (dialog.DialogResult == DialogResult.None) throw new Exception("Escape did not dismiss the update dialog.");
                });
                refresh();
                Func<string, string> choice = name => (string)state.GetType().GetField(name, f).GetValue(state);
                if (choice("Skipped") != "" || choice("Later") != "" || auto.Top != row || (bool)installing.GetValue(updates))
                    throw new Exception("Closing the dialog must not skip, defer or start the release.");
                InspectUpdateDialog(form, check, delegate(Form dialog)
                {
                    CheckUpdateHitTargets(clock, form, dialog, field(dialog, "_primary"));
                });
                if (choice("Skipped") != "" || choice("Later") != "" || (bool)installing.GetValue(updates))
                    throw new Exception("Clicking close must not choose an update action.");
                // Finishing a retry after dismissal must update only the page, without reopening stale UI.
                InspectUpdateDialog(form, check, delegate(Form dialog)
                {
                    checking.SetValue(updates, true);
                    refresh();
                    dialog.Close();
                });
                checking.SetValue(updates, false);
                release(newer, digest, sample);
                if (form.OwnedForms.Any(w => w.Visible && w.Modal) || !check.Enabled || auto.Top != row)
                    throw new Exception("A late result reopened the dialog or disabled the entry.");
                foreach (bool skip in new[] { false, true })
                {
                    InspectUpdateDialog(form, check, delegate(Form dialog)
                    {
                        click.Invoke(field(dialog, skip ? "_skip" : "_later"), new object[] { EventArgs.Empty });
                        if (dialog.DialogResult == DialogResult.None || choice(skip ? "Skipped" : "Later") != newer)
                            throw new Exception("Defer/skip did not record the release and dismiss the dialog.");
                    });
                    if (!versionLabel.Text.Contains((skip ? "已跳过 " : "明天提醒 ") + newer))
                        throw new Exception("About did not reflect the choice made in the update dialog.");
                }
                // Automatic checks stay off until the user chooses; the choice is what gets persisted.
                auto.Checked = true;
                if (!(bool)state.GetType().GetField("Automatic", f).GetValue(state) ||
                    !File.ReadAllText(preferences).Contains("\"auto\":true,\"autoChosen\":true"))
                    throw new Exception("Automatic checks were not saved as a user choice.");
                auto.Checked = false;
                if ((bool)state.GetType().GetField("Automatic", f).GetValue(state) ||
                    !File.ReadAllText(preferences).Contains("\"auto\":false,\"autoChosen\":true"))
                    throw new Exception("Turning automatic checks off was not saved.");
                InspectUpdateDialog(form, check, delegate(Form dialog)
                {
                    installing.SetValue(updates, true);
                    refresh();
                    if (dialog.Text != "正在下载并校验…" ||
                        new[] { "_primary", "_later", "_skip", "_retry" }.Any(name => field(dialog, name).Visible))
                        throw new Exception("Double confirmation enabled.");
                    dialog.Close();
                });
                if (!(bool)service.GetField("CancelRestart", f).GetValue(updates) || check.Enabled)
                    throw new Exception("Closing the update dialog did not cancel restart or exposed a second install.");
                // Closing settings while the package is being verified cancels the restart.
                service.GetField("CancelRestart", f).SetValue(updates, false);
                form.Close();
                if (!(bool)service.GetField("CancelRestart", f).GetValue(updates))
                    throw new Exception("Closing settings failed to cancel restart.");
                installing.SetValue(updates, false);
                clock.Close();
            }
        }
        Console.WriteLine("PASS About page and update modal: no background popup, retry, scrolling, manual download, confirmation, reopen, defer, skip, editor and restart guards in both themes.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckWidgetSettingsPage(Assembly app, string data)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        string settings = Path.Combine(data, "settings.ini");
        File.WriteAllText(settings, "HotkeyEnabled=False\nAutoFetchHolidays=False\nWidgetToday=False\nWidgetCountdown=False\nWidgetMonth=False\nThemeMode=1\n");
        var type = app.GetType("ChinaClock.ClockForm", true);
        var styleType = app.GetType("ChinaClock.WidgetStyleDialog", true);
        var kindType = app.GetType("ChinaClock.WidgetKind", true);
        // Settings may be re-parsed on save, so read the current values every time instead of holding on to them.
        Func<object> current = delegate { return app.GetType("ChinaClock.Settings", true).GetField("Widgets", any).GetValue(null); };
        Func<int, bool> edgeHide = delegate(int kind)
        {
            object style = ((Array)current().GetType().GetField("Styles", fields).GetValue(current())).GetValue(kind);
            return (bool)style.GetType().GetField("AutoHide", fields).GetValue(style);
        };
        Func<int> monthView = delegate { return (int)current().GetType().GetField("View", fields).GetValue(current()); };
        int desktop = (int)app.GetType("ChinaClock.SettingsForm", true).GetField("DesktopPage", any).GetValue(null);
        // The widget-position reset lives in the About page's reset dialog; it follows the widget switches.
        var resetType = app.GetType("ChinaClock.ResetDialog", true);
        Func<bool> resetOffered = delegate
        {
            using (var reset = (Form)Activator.CreateInstance(resetType, fields, null, new object[] { null, null }, null))
                return ((Control)resetType.GetField("_widgetPositions", fields).GetValue(reset)).Enabled;
        };
        // The schedule-title switch belongs to a single card.
        Func<string, bool> titles = delegate(string name
        ) { return (bool)current().GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(current(), null); };
        using (var clock = (Form)Activator.CreateInstance(type, false, desktop, false, false, false, false, false, false, false))
        {
            clock.Show();
            Application.DoEvents();
            var form = (Form)type.GetField("_settings", fields).GetValue(clock);
            Type t = form.GetType();
            var content = (Panel)t.GetField("_content", fields).GetValue(form);
            var enabled = (CheckBox[])t.GetField("_widgetChecks", fields).GetValue(form);
            var adjust = (Control[])t.GetField("_widgetAdjust", fields).GetValue(form);
            var peek = (ComboBox)t.GetField("_peekKey", fields).GetValue(form);
            // One switch and one adjust button per widget, on the same row; nothing else belongs to a single widget.
            int rows = 0;
            foreach (Control c in content.Controls) if (c is Label && c.Height == 1) rows++;
            var quick = (ComboBox)t.GetField("_quickKey", fields).GetValue(form);
            if (rows != 7 || peek.Bottom >= quick.Top || peek.Left != quick.Left || peek.Right != quick.Right)
                throw new Exception("Desktop shortcuts should occupy two aligned rows.");
            foreach (ComboBox key in new[] { peek, quick })
                foreach (string option in key.Items)
                    if (TextRenderer.MeasureText(option, key.Font).Width > key.Width - (int)Math.Ceiling(key.Font.GetHeight() * 2.2))
                        throw new Exception("Clipped keyboard shortcut: " + option);
            // The desktop heading labels the group. Each switch must still identify its widget to screen readers.
            for (int i = 0; i < 3; i++)
                if (!adjust[i].Visible || !adjust[i].Enabled || adjust[i].Text.EndsWith("…") || enabled[i].Text.Length != 0 ||
                    enabled[i].AccessibleName != "在桌面显示" + new[] { "今日小卡", "倒数日", "常驻月历" }[i] ||
                    enabled[i].Right > adjust[i].Left ||
                    Math.Abs(adjust[i].Top + adjust[i].Height / 2 - enabled[i].Top - enabled[i].Height / 2) > 4)
                    throw new Exception("Widget " + i + " needs a labelled show switch beside its adjust button.");
            // Every widget off: the peek shortcut is greyed out and the page fits without scrolling.
            if (peek.Enabled || resetOffered() || content.DisplayRectangle.Height > content.ClientSize.Height || content.VerticalScroll.Visible)
                throw new Exception("With every widget off, the shared shortcut stays usable or the page does not fit.");
            // Ticking a switch shows that widget and unlocks the shared options.
            enabled[2].Checked = true;
            Application.DoEvents();
            var widgets = (Form[])type.GetField("_widgets", fields).GetValue(clock);
            if (widgets[2] == null || !widgets[2].Visible || !peek.Enabled || !resetOffered() ||
                !File.ReadAllText(settings).Contains("WidgetMonth=True"))
                throw new Exception("Enabling a widget did not show it or unlock the shared options.");
            // A dialog commits to its own card only.
            using (var dialog = (Form)Activator.CreateInstance(styleType, fields, null, new[] { Enum.ToObject(kindType, 2) }, null))
            {
                ((CheckBox)styleType.GetField("_edge", fields).GetValue(dialog)).Checked = true;
                ((ComboBox)styleType.GetField("_view", fields).GetValue(dialog)).SelectedIndex = 2;
                ((CheckBox)styleType.GetField("_titles", fields).GetValue(dialog)).Checked = true;
                styleType.GetMethod("Commit", fields).Invoke(dialog, null);
            }
            if (!edgeHide(2) || edgeHide(0) || edgeHide(1) || monthView() != 7 || !titles("MonthTitles") || titles("TodayTitles"))
                throw new Exception("A card dialog changed other cards or lost its own choices.");
            using (var dialog = (Form)Activator.CreateInstance(styleType, fields, null, new[] { Enum.ToObject(kindType, 2) }, null))
            {
                ((CheckBox)styleType.GetField("_edge", fields).GetValue(dialog)).Checked = true;
                styleType.GetMethod("Restore", fields).Invoke(dialog, null);
                styleType.GetMethod("Commit", fields).Invoke(dialog, null);
            }
            if (edgeHide(2) || monthView() != 0 || titles("MonthTitles"))
                throw new Exception("Restore did not return the card to its defaults.");
            enabled[2].Checked = false;
            Application.DoEvents();
            widgets = (Form[])type.GetField("_widgets", fields).GetValue(clock);
            if (widgets[2] != null || peek.Enabled || content.DisplayRectangle.Height > content.ClientSize.Height)
                throw new Exception("Turning the last widget off did not hide it and grey out the shared shortcut.");
            Snapshot(form, "widget-settings-compact");
            CheckSettingsHelp(form);
            clock.Close();
        }
        Console.WriteLine("PASS Desktop settings: switch and adjust button per widget, overlays beside them, the peek shortcut greyed until a widget is on, each dialog commits to its own card including its title switch.");
    }

    private static void CheckSettingsHelp(Form form)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var settings = form.GetType();
        var open = settings.GetMethod("OpenSettingsPage", fields);
        int page = (int)settings.GetField("ClockPage", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        open.Invoke(form, new object[] { page });
        Application.DoEvents();
        var content = (Panel)settings.GetField("_content", fields).GetValue(form);
        var local = (CheckBox)settings.GetField("_cbLocal", fields).GetValue(form);
        bool before = local.Checked;
        Button button = null;
        foreach (Control c in content.Controls)
            if (c.AccessibleName == "显示本地时间说明") button = c as Button;
        if (button == null || !button.TabStop || !button.AccessibleDescription.Contains("Windows"))
            throw new Exception("Local clock help is missing or inaccessible.");
        var type = button.GetType();
        var leave = type.GetMethod("OnMouseLeave", fields);
        type.GetMethod("OnMouseHover", fields).Invoke(button, new object[] { EventArgs.Empty });
        Application.DoEvents();
        var tip = (ToolTip)type.GetField("_tip", fields).GetValue(button);
        var handle = (IntPtr)typeof(ToolTip).GetProperty("Handle", fields).GetValue(tip, null);
        if (!IsWindowVisible(handle)) throw new Exception("Hover did not open the help tip.");
        leave.Invoke(button, new object[] { EventArgs.Empty });
        if (IsWindowVisible(handle)) throw new Exception("Pointer exit left the help tip visible.");
        button.Focus();
        button.PerformClick();
        Application.DoEvents();
        if (!IsWindowVisible(handle) || before != local.Checked)
            throw new Exception("Clicking help did not show a tip or changed the adjacent setting.");
        open.Invoke(form, new object[] { (page + 1) });
        Application.DoEvents();
        if (!button.IsDisposed || IsWindowVisible(handle))
            throw new Exception("The help tip outlived its settings page.");
        Console.WriteLine("PASS settings help: hover, leave, click, unchanged option and page disposal.");
    }

    // 自绘下拉列表：原生列表不出现；程序展开、F4、Alt+↓ 和点击都弹自绘列表，方向键移动高亮、
    // Enter 选中、Esc 收起，点列表外只收起，禁用时收起，长列表可滚动。
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckDropdownList(Assembly app)
    {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        Type type = app.GetType("ChinaClock.RoundComboBox", true);
        PropertyInfo open = type.GetProperty("ListOpen", any);
        MethodInfo keys = type.GetMethod("ProcessCmdKey", any);
        using (var host = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual,
            Location = new Point(160, 160), ClientSize = new Size(360, 120) })
        using (var font = new Font("Microsoft YaHei UI", 9F))
        {
            var combo = (ComboBox)Activator.CreateInstance(type, true);
            combo.Font = font;
            for (int i = 1; i <= 13; i++) combo.Items.Add("选项 " + i);
            combo.Items.Add("很长很长很长很长很长很长很长很长的选项");
            combo.SelectedIndex = 1;
            combo.SetBounds(24, 20, 150, 26);
            host.Controls.Add(combo);
            host.Show();
            Application.DoEvents();
            Func<Form> popup = delegate
            {
                foreach (Form form in Application.OpenForms) if (form.GetType().Name == "ListPopup") return form;
                return null;
            };
            Func<bool> opened = delegate { return (bool)open.GetValue(combo, null); };
            Action<Keys> key = delegate(Keys code)
            {
                // 消息循环先做按键预处理，没被处理的按键才投递到窗口过程
                int vk = (int)code;
                bool handled = (bool)keys.Invoke(combo, new object[] { Message.Create(combo.Handle, 0x100, (IntPtr)vk, IntPtr.Zero), code });
                if (!handled) SendMessage(combo.Handle, 0x100, (IntPtr)vk, IntPtr.Zero);
                Application.DoEvents();
            };
            Action click = delegate
            {
                SendMessage(combo.Handle, 0x0201, (IntPtr)1, (IntPtr)((10 << 16) | 10));
                Application.DoEvents();
            };
            // 直接给列表窗口投递鼠标消息：捕获期间指针多半在列表外，坐标为负
            Action<int, int, int, int> mouse = delegate(int msg, int button, int x, int y)
            {
                Form target = popup();
                if (target != null) SendMessage(target.Handle, msg, (IntPtr)button, (IntPtr)((y << 16) | (x & 0xFFFF)));
                Application.DoEvents();
            };
            Func<int> top = delegate { return (int)popup().GetType().GetField("_top", any).GetValue(popup()); };
            Func<int> visible = delegate { return (int)popup().GetType().GetField("_visible", any).GetValue(popup()); };
            Func<int, int> rowTop = delegate(int row) { return (int)popup().GetType().GetField("_pad", any).GetValue(popup()) + (int)popup().GetType().GetField("_rowH", any).GetValue(popup()) * row + 10; };
            int comboBottom = combo.RectangleToScreen(combo.ClientRectangle).Bottom;

            combo.DroppedDown = true;
            Application.DoEvents();
            if (popup() == null || !opened() || combo.DroppedDown)
                throw new Exception("Programmatic drop showed the native list instead of the custom one.");
            if (popup().Top < comboBottom || popup().Width <= combo.Width)
                throw new Exception("Custom list must open below the combo and widen for a long item.");
            Snapshot(popup(), "dropdown-list");
            combo.DroppedDown = false;
            Application.DoEvents();
            if (opened()) throw new Exception("DroppedDown = false left the custom list open.");

            key(Keys.F4);
            key(Keys.Down);
            key(Keys.Down);
            if (combo.SelectedIndex != 1) throw new Exception("Arrow keys must move the highlight only.");
            key(Keys.Enter);
            if (combo.SelectedIndex != 3 || opened()) throw new Exception("Enter must pick the highlighted row.");
            key(Keys.F4);
            key(Keys.Escape);
            if (combo.SelectedIndex != 3 || opened()) throw new Exception("Esc must close the list without changing the choice.");
            // Alt+↓ 是 WM_SYSKEYDOWN，lParam 第 29 位表示按着 Alt
            SendMessage(combo.Handle, 0x104, (IntPtr)0x28, (IntPtr)(1L << 29));
            Application.DoEvents();
            if (!opened()) throw new Exception("Alt+Down must open the list.");
            key(Keys.Escape);

            // 展开列表的那次点击：按下落在下拉框上，按住移动和松开都送到列表窗口，列表不能因此收起
            click();
            mouse(0x0200, 1, 12, -17);
            if (!opened()) throw new Exception("Moving with the button held must not close the list.");
            mouse(0x0202, 0, 12, -17);
            if (!opened()) throw new Exception("Releasing the opening click must not close the list.");
            // 按住不放拖到某一行再松开：选中那一行
            mouse(0x0200, 1, 20, rowTop(4));
            mouse(0x0202, 0, 20, rowTop(4));
            if (combo.SelectedIndex != 4 || opened()) throw new Exception("Dragging onto a row and releasing must pick it.");
            // 点一行：按下、松开都在行上
            click();
            mouse(0x0201, 1, 20, rowTop(0));
            mouse(0x0202, 0, 20, rowTop(0));
            if (combo.SelectedIndex != 0 || opened()) throw new Exception("Clicking a row must pick it.");
            click();
            mouse(0x0201, 1, -30, -30);
            if (opened()) throw new Exception("Clicking outside must close the list.");
            // 捕获鼠标时负坐标与列表右侧都能收到消息。高度命中而横向越界绝不能提交。
            foreach (int side in new[] { -1, 1 })
            {
                click();
                int outside = side < 0 ? -35 : popup().Width + 35;
                mouse(0x0200, 0, outside, rowTop(1));
                if ((int)popup().GetType().GetProperty("CursorRow", any).GetValue(popup(), null) != 0)
                    throw new Exception("Hover outside moved the selection.");
                mouse(0x0201, 1, outside, rowTop(1));
                if (opened() || combo.SelectedIndex != 0) throw new Exception("Outside press picked a row or started scrolling.");
                click();
                mouse(0x0201, 1, 20, rowTop(1));
                mouse(0x0202, 0, outside, rowTop(1));
                if (opened() || combo.SelectedIndex != 0) throw new Exception("Dragging outside selected a row.");
            }
            click();
            int barX = popup().Width - 10;
            mouse(0x0201, 1, barX, rowTop(0));
            mouse(0x0200, 1, barX, popup().Height - 1);
            mouse(0x0202, 0, barX, popup().Height - 1);
            if (!opened() || combo.SelectedIndex != 0 || top() != 14 - visible())
                throw new Exception("Scrollbar dragging must scroll to the end without committing.");
            key(Keys.Escape);

            // 滚动设置页时，鼠标经过收起的下拉框不应意外修改并保存某个选项。
            host.AutoScrollMinSize = new Size(0, 400);
            SendMessage(combo.Handle, 0x020A, (IntPtr)0xFF880000L, IntPtr.Zero);
            Application.DoEvents();
            if (combo.SelectedIndex != 0 || host.AutoScrollPosition.Y >= 0)
                throw new Exception("Wheel over a closed combo must scroll the page without changing its value: " +
                    combo.SelectedIndex + ", " + host.AutoScrollPosition);
            host.AutoScrollPosition = Point.Empty;
            host.AutoScrollMinSize = Size.Empty;

            key(Keys.F4);
            // 64 位下系统给的滚轮参数：向下滚动是 0x00000000FF880000（高位补零，不是符号扩展）
            SendMessage(popup().Handle, 0x020A, (IntPtr)0xFF880000L, IntPtr.Zero);
            Application.DoEvents();
            if (top() != 3) throw new Exception("Wheel down over the list must scroll it.");
            SendMessage(combo.Handle, 0x020A, (IntPtr)0xFF880000L, IntPtr.Zero);
            Application.DoEvents();
            if (top() != 6) throw new Exception("Wheel down over the combo must scroll the open list too.");
            SendMessage(combo.Handle, 0x020A, (IntPtr)0x00780000L, IntPtr.Zero);
            Application.DoEvents();
            if (top() != 3) throw new Exception("Wheel up must scroll back.");
            Snapshot(popup(), "dropdown-list-scrolled");
            key(Keys.End);
            if (top() != 14 - visible()) throw new Exception("End must keep the last row visible.");
            key(Keys.Enter);
            if (combo.SelectedIndex != 13) throw new Exception("End + Enter must pick the last row.");

            // 宿主自己置顶时（日程编辑器）：列表要在宿主上面，否则开头几行被宿主挡住
            host.TopMost = true;
            Application.DoEvents();
            click();
            if (!opened()) throw new Exception("Click must open the list under a topmost host.");
            bool aboveHost = false;
            for (IntPtr h = GetWindow(host.Handle, 3); h != IntPtr.Zero; h = GetWindow(h, 3))
                if (h == popup().Handle) { aboveHost = true; break; }
            Rectangle listBounds = popup().Bounds;
            if (!aboveHost || listBounds.Top >= host.Bottom
                || WindowFromPoint(new Point(listBounds.Left + 20, host.Bottom - 8)) != popup().Handle)
                throw new Exception("The list must open above a topmost host instead of behind it.");
            host.TopMost = false;
            key(Keys.Escape);
            if (opened()) throw new Exception("Esc must close the list opened under a topmost host.");

            key(Keys.F4);
            combo.Enabled = false;
            Application.DoEvents();
            if (opened()) throw new Exception("Disabling the combo must close the list.");
            combo.Enabled = true;
            combo.Items.Clear();
            combo.Items.AddRange(new object[] { "Aptos", "Arial", "Bahnschrift", "Calibri", "Cambria", "Cascadia",
                "Consolas", "Georgia", "Microsoft YaHei", "Segoe UI", "Tahoma", "Verdana" });
            combo.SelectedIndex = 6;
            click();
            if (top() != 6 - visible() / 2) throw new Exception("A long list should center the selected row.");
            foreach (char ch in "cam") SendMessage(combo.Handle, 0x102, (IntPtr)ch, IntPtr.Zero);
            if (combo.SelectedIndex != 6 || !opened()) throw new Exception("Type-ahead committed prematurely.");
            key(Keys.Enter);
            if (combo.Text != "Cambria") throw new Exception("Prefix search failed: " + combo.Text);
            click();
            foreach (char ch in "ca") SendMessage(combo.Handle, 0x102, (IntPtr)ch, IntPtr.Zero);
            key(Keys.Escape);
            if (combo.Text != "Cambria") throw new Exception("Esc must cancel prefix search.");
            host.Close();
        }
        Console.WriteLine("PASS custom dropdown list: mouse capture, outside release, scrollbar, centered selection, prefix search, keyboard and cancellation.");
    }

    // CalDAV 设置弹窗按状态分段：没配置时只有凭据和查找按钮，已有配置时才有日历下拉、保存、同步和断开。
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckCalDavDialog(Assembly app)
    {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags members = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        Type settings = app.GetType("ChinaClock.Settings", true), profile = app.GetType("ChinaClock.CalDavProfile", true);
        Type type = app.GetType("ChinaClock.CalDavForm", true), dialog = app.GetType("ChinaClock.ThemedDialog", true);
        FieldInfo current = settings.GetField("CalDav", members);
        object saved = current.GetValue(null);
        try
        {
            foreach (bool configured in new[] { false, true })
            {
                current.SetValue(null, Activator.CreateInstance(profile, any, null, configured
                    ? new object[] { "https://dav.example.com/", "user@example.com", "enc", "https://dav.example.com/cal/read/", "https://dav.example.com/cal/write/", "" }
                    : new object[] { "", "", "", "", "", "" }, null));
                using (var form = (Form)Activator.CreateInstance(type, true))
                {
                    form.Show();
                    Application.DoEvents();
                    var read = (ComboBox)type.GetField("_subscription", any).GetValue(form);
                    bool[] shown = {
                        read.Visible, ((Control)type.GetField("_save", any).GetValue(form)).Visible,
                        ((Control)type.GetField("_sync", any).GetValue(form)).Visible, ((Control)type.GetField("_disconnect", any).GetValue(form)).Visible };
                    float scale = (float)dialog.GetField("_s", any).GetValue(form);
                    int expected = (int)Math.Round((configured ? 436 : 300) * scale);
                    if (shown[0] != configured || shown[1] != configured || shown[2] != configured || shown[3] != configured
                        || read.Items.Count != (configured ? 2 : 1) || form.Height != expected)
                        throw new Exception("CalDAV dialog state mismatch: configured=" + configured + " dropdowns=" + shown[0]
                            + " save=" + shown[1] + " height " + form.Height + " expected " + expected);
                    Snapshot(form, configured ? "caldav-configured" : "caldav-empty");
                    form.Close();
                }
            }
        }
        finally { current.SetValue(null, saved); }
        Console.WriteLine("PASS CalDAV dialog: credentials only before a test, choices and sync buttons once configured.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckToolbar(Assembly app, string data)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags shared = BindingFlags.Static | BindingFlags.NonPublic;
        string path = Path.Combine(data, "settings.ini");
        File.WriteAllText(path, "HotkeyEnabled=False\nAutoFetchHolidays=False\nShowSeconds=True\nShowWeekday=False\n" +
            "ShowDateLine=False\nShowSecondClock=False\nShowWeekNumbers=False\nClockFontSize=2\nCalendarFontSize=4\n" +
            "CustomTimeFormat=\nAccent=#D97941\nThemeMode=1\n");
        var type = app.GetType("ChinaClock.ClockForm");
        var settings = app.GetType("ChinaClock.Settings");
        var load = settings.GetMethod("LoadLines", shared);
        var orderField = settings.GetField("ToolbarOrder", shared);
        const string five = "recent,add,widgets,more,today";
        load.Invoke(null, new object[] { new[] { "ToolbarOrder=" + five } });
        if ((string)orderField.GetValue(null) != "recent,more") throw new Exception("Old toolbar not migrated.");
        const string three = "recent,add,more";
        load.Invoke(null, new object[] { new[] { "ToolbarOrderVersion=2", "ToolbarOrder=" + three } });
        if ((string)orderField.GetValue(null) != "recent,more") throw new Exception("Previous default not migrated.");
        load.Invoke(null, new object[] { new[] { "ToolbarOrder=" + three, "ToolbarOrderVersion=3" } });
        if ((string)orderField.GetValue(null) != three) throw new Exception("Restored New shortcut lost.");
        load.Invoke(null, new object[] { new[] { "ToolbarOrder=today,more,quick" } });
        if ((string)orderField.GetValue(null) != "today,more,quick") throw new Exception("Custom toolbar lost.");
        load.Invoke(null, new object[] { new[] { "ToolbarOrder=" + five, "ToolbarOrderVersion=2" } });
        if ((string)orderField.GetValue(null) != five) throw new Exception("Explicit five-button toolbar lost.");
        var model = app.GetType("ChinaClock.CalendarToolbar");
        string order = (string)model.GetMethod("Normalize", shared).Invoke(null, new object[] { "today,quick,today,invalid" });
        if (order != "today,quick,more") throw new Exception("Unusable toolbar order.");
        var visible = (System.Collections.IList)model.GetMethod("Visible", shared).Invoke(null,
            new object[] { "today,add,widgets,settings,sync,more", 140, new Func<int,int>(n => n) });
        if (!visible.Contains("more") || visible.Count != 2) throw new Exception("Toolbar overflow dropped More.");
        using (var clock = (Form)Activator.CreateInstance(type, true, -1, false, false, false, false, false, false, false))
        {
            clock.Show();
            Application.DoEvents();
            var panel = (Form)type.GetField("_panel", fields).GetValue(clock);
            Type p = panel.GetType();
            panel.Refresh();
            var buttons = (System.Collections.Generic.List<Rectangle>)p.GetField("_toolBounds", fields).GetValue(panel);
            var tools = (System.Collections.Generic.List<string>)p.GetField("_tools", fields).GetValue(panel);
            if (string.Join(",", tools) != "recent,more" || buttons.Count != 2) throw new Exception("Wrong default toolbar.");
            for (int i = 0; i < buttons.Count; i++)
            {
                Point center = new Point(buttons[i].Left + buttons[i].Width / 2, buttons[i].Top + buttons[i].Height / 2);
                if ((int)p.GetMethod("ToolAt", fields).Invoke(panel, new object[] { center }) != i ||
                    (i > 0 && buttons[i].IntersectsWith(buttons[i - 1]))) throw new Exception("Incorrect hit target.");
            }
            var calendar = (Rectangle)p.GetProperty("CalendarScreenBounds", fields).GetValue(panel, null);
            CheckAlpha(LayerFrame(panel, 255), panel.RectangleToClient(calendar));
            SnapshotCalendar(panel, "calendar-toolbar");
            CheckCalendarEdgesAndToday(panel);
            var showMenu = p.GetMethod("ShowToolMenu", fields);
            orderField.SetValue(null, three);
            var restored = LayerFrame(panel);
            if (buttons.Count != 3 || buttons[2].Left - buttons[1].Right > buttons[1].Height / 2 ||
                restored.GetPixel(buttons[1].Left + 10, buttons[1].Top + buttons[1].Height / 2).ToArgb() != panel.BackColor.ToArgb())
                throw new Exception("Restored New button should have no solid background.");
            SnapshotCalendar(panel, "toolbar-restored");
            using (var add = (ContextMenuStrip)showMenu.Invoke(panel, new object[] { "add", buttons[1] }))
            {
                Application.DoEvents();
                CheckToolPopup(panel, add, buttons[1], "toolbar-add");
                if (add.Items.Count != 4 || add.Items[1].Text != "公历生日" || add.Items[2].Text != "农历生日")
                    throw new Exception("New item menu mismatch.");
                add.Close(ToolStripDropDownCloseReason.Keyboard);
                Application.DoEvents();
            }
            using (var more = (ContextMenuStrip)p.GetMethod("BuildToolMenu", fields).Invoke(panel, new object[] { "more", buttons[2] }))
                if (more.Items.Count != 5 || more.Items[0].Text != "桌面组件") throw new Exception("Duplicated pinned add.");
            orderField.SetValue(null, "recent,more");
            panel.Refresh();
            using (var widgets = OpenMoreGroup(panel, buttons[1], "桌面组件"))
            {
                Application.DoEvents();
                CheckToolPopup(panel, widgets, buttons[1], "toolbar-widgets-off");
                if (widgets.Items.Count != 6 || widgets.Items[3].Enabled || widgets.Items[4].Enabled)
                    throw new Exception("Empty widget menu mismatch.");
                var cards = (Form[])type.GetField("_widgets", fields).GetValue(clock);
                string lastClose = "";
                widgets.Closing += delegate(object sender, ToolStripDropDownClosingEventArgs e) { lastClose += " " + e.CloseReason + " " + e.Cancel; };
                widgets.Items[0].PerformClick();
                Application.DoEvents();
                if (!widgets.Visible) throw new Exception("Unexpected widget dismissal " + lastClose);
                if (!((ToolStripMenuItem)widgets.Items[0]).Checked || !widgets.Items[3].Enabled ||
                    widgets.Items[4].Enabled || !widgets.Visible) throw new Exception("Single widget state mismatch.");
                widgets.Items[1].PerformClick();
                Application.DoEvents();
                if (!widgets.Visible) throw new Exception("Unexpected dismissal after second card " + lastClose);
                widgets.Items[2].PerformClick();
                Application.DoEvents();
                if (!widgets.Visible) throw new Exception("Unexpected widget dismissal on toggle " + lastClose);
                if (!widgets.Items[4].Enabled || !panel.Visible)
                    throw new Exception("Cannot use the same menu for multiple widget changes.");
                CheckToolPopup(panel, widgets, buttons[1], "toolbar-widgets");
                widgets.Close(ToolStripDropDownCloseReason.Keyboard);
                Application.DoEvents();
                if (cards[0] == null || cards[1] == null || cards[2] == null)
                    throw new Exception("Widget changes were not applied on close.");
            }
            using (var widgets = (ContextMenuStrip)showMenu.Invoke(panel, new object[] { "widgets", buttons[1] }))
            {
                Application.DoEvents();
                var cards = (Form[])type.GetField("_widgets", fields).GetValue(clock);
                for (int i = 0; i < 3; ++i)
                {
                    if (!((ToolStripMenuItem)widgets.Items[i]).Checked) throw new Exception("Missing widget checkmark.");
                    widgets.Items[i].PerformClick();
                }
                if (widgets.Items[3].Enabled) throw new Exception("Peek enabled with no widgets.");
                widgets.Close(ToolStripDropDownCloseReason.Keyboard);
                Application.DoEvents();
                if (cards[0] != null || cards[1] != null || cards[2] != null)
                    throw new Exception("Widget menu failed to disable cards.");
            }
            DateTime day = new DateTime(2028, 2, 29);
            p.GetMethod("SelectDate", fields).Invoke(panel, new object[] { day });
            var edit = app.GetType("ChinaClock.AgendaEditForm");
            foreach (int kind in new[] {2, 3, 4})
            using (var form = (Form)edit.GetMethod("NewForDay", shared).Invoke(null, new object[] { day, kind }))
            {
                if (((ComboBox)edit.GetField("_cboKind", fields).GetValue(form)).SelectedIndex != kind ||
                    ((NumericUpDown)edit.GetField("_nudSD", fields).GetValue(form)).Value != 29 ||
                    ((DateTimePicker)edit.GetField("_d1", fields).GetValue(form)).Value.Date != day)
                    throw new Exception("Birthday/countdown did not inherit the selected date.");
            }
            // Drive a real modal editor on the isolated desktop. Only the temporary agenda is touched.
            string agendaFile = Path.Combine(data, "agenda.txt");
            using (var commit = new System.Windows.Forms.Timer { Interval = 50 })
            {
                commit.Tick += delegate
                {
                    Form modal = panel.OwnedForms.Length == 0 ? null : panel.OwnedForms[0];
                    if (modal == null || modal.GetType() != edit) return;
                    commit.Stop();
                    ((TextBox)edit.GetField("_tbText", fields).GetValue(modal)).Text = "工具栏倒数测试";
                    edit.GetMethod("Save", fields).Invoke(modal, null);
                };
                commit.Start();
                p.GetMethod("RunTool", fields).Invoke(panel, new object[] { "countdown", buttons[1] });
                Application.DoEvents();
                if (!panel.Visible || !File.ReadAllText(agendaFile).Contains("倒数 2028-02-29|工具栏倒数测试"))
                    throw new Exception("Countdown action failed to append the selected date.");
            }
            using (var special = OpenMoreGroup(panel, buttons[1], "生日与倒数日"))
            {
                CheckToolPopup(panel, special, buttons[1], "toolbar-occasions");
                if (special.Items.Count != 3 || !special.Items[0].AccessibleName.Contains("每年 2月29日") ||
                    special.Items[1].Text != "农历生日" || special.Items[2].Text != "倒数日")
                    throw new Exception("Birthday or countdown menu mismatch.");
                special.Close(ToolStripDropDownCloseReason.Keyboard);
                Application.DoEvents();
            }
            using (var create = (ContextMenuStrip)showMenu.Invoke(panel, new object[] { "more", buttons[1] }))
            {
                Application.DoEvents();
                if (!create.Visible || !create.Items[0].AccessibleName.Contains("2月29日") ||
                    create.Items[0].Text != "新建日程") throw new Exception("Quick entry date missing.");
                CheckToolPopup(panel, create, buttons[1], "toolbar-leap");
                create.Items[0].PerformClick();
                if (create.Visible) create.Close(ToolStripDropDownCloseReason.ItemClicked);
                Application.DoEvents();
                var quick = (Form)type.GetField("_quickEntry", fields).GetValue(clock);
                if (quick == null || (DateTime)quick.GetType().GetField("_day", fields).GetValue(quick) != day)
                    throw new Exception("Quick entry date mismatch.");
                quick.Close();
            }
            var custom = app.GetType("ChinaClock.ToolbarDialog");
            using (var form = (Form)Activator.CreateInstance(custom, true))
            {
                form.Show();
                Application.DoEvents();
                Snapshot(form, "toolbar-settings");
                var list = (CheckedListBox)custom.GetField("_list", fields).GetValue(form);
                if (list.GetItemChecked(1) || list.Items[1].ToString() != "新建" || !list.GetItemChecked(2))
                    throw new Exception("New must be optional before More.");
                list.SetItemChecked(1, true);
                list.SelectedIndex = 1;
                custom.GetMethod("MoveRow", fields).Invoke(form, new object[] { -1 });
                list.SetItemChecked(1, false);
                list.SetItemChecked(2, false);
                list.SetItemChecked(3, true);
                custom.GetMethod("ApplyOrder", fields).Invoke(form, null);
                if (!File.ReadAllText(path).Contains("ToolbarOrder=add,more,widgets"))
                    throw new Exception("Order or visibility failed to persist.");
                form.Close();
            }
            var dialog = app.GetType("ChinaClock.TaskbarTimeDialog");
            using (var form = (Form)Activator.CreateInstance(dialog, new object[] { clock }))
            {
                form.Show();
                Application.DoEvents();
                var template = (ComboBox)dialog.GetField("_template", fields).GetValue(form);
                var time = (TextBox)dialog.GetField("_tbFormat", fields).GetValue(form);
                var date = (TextBox)dialog.GetField("_tbDate", fields).GetValue(form);
                if (template.SelectedIndex != 0 || time.Text != "") throw new Exception("Unexpected default template.");
                var fit = type.GetMethod("FitToNativeClock", fields);
                type.GetField("_trayRect", fields).SetValue(clock, new Rectangle(0, 1000, 1920, 48));
                fit.Invoke(clock, new object[] { new Rectangle(1810, 1000, 92, 48) });
                Snapshot(form, "clock-standard");
                ((CheckBox)dialog.GetField("_cbSeconds", fields).GetValue(form)).Checked = false;
                template.SelectedIndex = 1;
                var timer = (System.Windows.Forms.Timer)type.GetField("_uiTimer", fields).GetValue(clock);
                if (timer.Enabled && timer.Interval > 1000) throw new Exception("Seconds failed to resume.");
                if (clock.Width > 102 || !((string)type.GetField("_compactBottom", fields).GetValue(clock)).Contains("周"))
                    throw new Exception("Compact template missed the width budget or weekday.");
                Snapshot(form, "clock-compact");
                // 「更大」：时间放大后日期行跟着放大，保持在时间字号的八成以上
                var fontSize = (ComboBox)dialog.GetField("_cboClockFontSize", fields).GetValue(form);
                fontSize.SelectedIndex = 2;
                fit.Invoke(clock, new object[] { new Rectangle(1810, 1000, 92, 48) });
                float bigTime = ((Font)type.GetField("_f1", fields).GetValue(clock)).Size;
                float bigDate = ((Font)type.GetField("_f2", fields).GetValue(clock)).Size;
                if (bigTime <= 14 || bigDate + 0.5f < bigTime * 0.8 || clock.Width > 102)
                    throw new Exception("Enlarged clock left the date line behind: " + bigTime + "/" + bigDate);
                Snapshot(form, "clock-compact-large");
                fontSize.SelectedIndex = 0;
                date.Text = "{错}";
                if (File.ReadAllText(path).Contains("{错}")) throw new Exception("Invalid template persisted.");
                date.Text = "yyyy年MM月dd日 {星期}";
                time.Text = "HH:mm:ss.fffffff";
                fit.Invoke(clock, new object[] { new Rectangle(1850, 1000, 50, 48) });
                string top = (string)type.GetField("_compactTop", fields).GetValue(clock);
                string bottom = (string)type.GetField("_compactBottom", fields).GetValue(clock);
                if (clock.Width > 60 || top.Length != 5 || bottom.Length >= 11) throw new Exception("Narrow clock failed to shorten.");
                Snapshot(form, "clock-narrow");
                CheckClockTemplates(form, clock, path);
                template.SelectedIndex = 0;
                if (time.Text != "" || !File.ReadAllText(path).Contains("CompactClock=False"))
                    throw new Exception("Switching back changed the standard template.");
                fontSize.SelectedIndex = 2;
                var dateLine = (CheckBox)dialog.GetField("_cbDateLine", fields).GetValue(form);
                dateLine.Checked = true;
                fit.Invoke(clock, new object[] { new Rectangle(1782, 1000, 120, 48) });
                float standardTime = ((Font)type.GetField("_f1", fields).GetValue(clock)).Size;
                float standardDate = ((Font)type.GetField("_f2", fields).GetValue(clock)).Size;
                if (standardTime <= 14 || standardDate + 0.5f < standardTime * 0.8 || standardDate <= 10 || clock.Width > 130)
                    throw new Exception("Standard date line did not follow the enlarged time: " + standardTime + "/" + standardDate);
                fontSize.SelectedIndex = 0;
                dateLine.Checked = false;
                form.Close();
            }
            clock.Close();
        }
        File.WriteAllText(path, "HotkeyEnabled=False\nAutoFetchHolidays=False\nThemeMode=2\nToolbarOrder=more\n" +
            "WidgetPeekKey=J\nWidgetToday=True\nWidgetMonth=True\nAccent=#D97941\nCalendarFontSize=0\n");
        using (var clock = (Form)Activator.CreateInstance(type, true, -1, false, false, false, false, false, false, false))
        {
            clock.Show();
            Application.DoEvents();
            var panel = (Form)type.GetField("_panel", fields).GetValue(clock);
            var p = panel.GetType();
            panel.Refresh();
            var anchor = ((System.Collections.Generic.List<Rectangle>)p.GetField("_toolBounds", fields).GetValue(panel))[0];
            var showMenu = p.GetMethod("ShowToolMenu", fields);
            foreach (string key in new[] { "more", "add", "widgets" })
            using (var menu = (ContextMenuStrip)showMenu.Invoke(panel, new object[] { key, anchor }))
            {
                Application.DoEvents();
                CheckToolPopup(panel, menu, anchor, "toolbar-dark-" + key);
                if (key == "more" && (menu.Items.Count != 8 || menu.Items[0].Text != "新建日程" ||
                    menu.Items[2].Text != "近期日程" || menu.Items[3].Text != "桌面组件" || menu.Items[7].Text != "自定义工具栏"))
                    throw new Exception("Missing overflow items.");
                if (key == "widgets" && (!((ToolStripMenuItem)menu.Items[0]).Checked ||
                    ((ToolStripMenuItem)menu.Items[1]).Checked || !menu.Items[4].Enabled ||
                    menu.Items[3].AccessibleName.Contains("Ctrl+Alt+K")))
                    throw new Exception("Dark widget menu lost toggle or shortcut preferences.");
                menu.Close(ToolStripDropDownCloseReason.Keyboard);
                Application.DoEvents();
            }
            orderField.SetValue(null, "quick,birthday,countdown,more");
            panel.Refresh();
            using (var menu = (ContextMenuStrip)p.GetMethod("BuildToolMenu", fields).Invoke(panel, new object[] { "more", anchor }))
            {
                if (menu.Items[0].Text != "农历生日") throw new Exception("Lunar birthday is unreachable with pinned shortcuts.");
                foreach (ToolStripItem item in menu.Items)
                    if (item.Text == "新建日程" || item.Text == "生日与倒数日" || item.Text == "倒数日")
                        throw new Exception("Duplicated pinned shortcut.");
            }
            orderField.SetValue(null, "recent,more");
            DateTime selected = new DateTime(2027, 2, 6);
            p.GetMethod("SelectDate", fields).Invoke(panel, new object[] { selected });
            panel.Refresh();
            var shortcut = new object[] { new Message(), Keys.Control | Keys.N };
            if (!(bool)p.GetMethod("ProcessCmdKey", fields).Invoke(panel, shortcut))
                throw new Exception("Ctrl+N not handled.");
            Application.DoEvents();
            var editor = (Form)type.GetField("_quickEntry", fields).GetValue(clock);
            if (editor == null || (DateTime)editor.GetType().GetField("_day", fields).GetValue(editor) != selected)
                throw new Exception("Ctrl+N ignored selected date.");
            editor.Close();

            // H3/H5 end to end on a real panel: agenda list hits only rows it draws, and
            // picker arrow keys leave the selected date alone while PgDn still pages.
            const BindingFlags owned = fields | BindingFlags.DeclaredOnly; // Control.Scale 等同名成员不参与解析
            DateTime chosen = (DateTime)p.GetField("_selected", fields).GetValue(panel);
            int viewportHeight = (int)p.GetField("_viewportH", fields).GetValue(panel);
            int rowH = (int)p.GetMethod("Scale", owned).Invoke(panel, new object[] { 26 });
            int head = (int)p.GetMethod("Scale", owned).Invoke(panel, new object[] { 6 });
            // Synthetic viewport keeps the geometry deterministic: 5 fully drawn rows plus an 8px sliver.
            p.GetField("_viewportH", fields).SetValue(panel, head + 5 * rowH + 8);
            MethodInfo parse = app.GetType("ChinaClock.AgendaStore").GetMethod("ParseLine",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            System.Collections.IList rows = (System.Collections.IList)Activator.CreateInstance(
                p.GetField("_listItems", fields).FieldType);
            for (int i = 1; i <= 30; i++)
                rows.Add(parse.Invoke(null, new object[] { "2027-02-" + i.ToString("00") + "|09:30 列表条目" }));
            p.GetField("_listItems", fields).SetValue(panel, rows);
            p.GetField("_listScroll", fields).SetValue(panel, 0);
            p.GetField("_pickMode", fields).SetValue(panel, 3);
            Rectangle area = (Rectangle)p.GetMethod("PickArea", owned).Invoke(panel, null);
            Point gap = new Point(area.Left + 10, area.Y + head + 5 * rowH + 4);
            p.GetMethod("OnMouseClick", owned).Invoke(panel,
                new object[] { new MouseEventArgs(MouseButtons.Left, 1, gap.X, gap.Y, 0) });
            int hot = (int)p.GetMethod("HitHot", owned).Invoke(panel, new object[] { gap });
            if ((DateTime)p.GetField("_selected", fields).GetValue(panel) != chosen || hot >= 200)
                throw new Exception("Agenda list reacted below the last fully drawn row.");
            p.GetField("_pickMode", fields).SetValue(panel, 3); // 空白点击已收起列表，重新进入
            p.GetMethod("OnMouseClick", owned).Invoke(panel,
                new object[] { new MouseEventArgs(MouseButtons.Left, 1, area.Left + 10, area.Y + head + 4 * rowH + rowH / 2, 0) });
            if ((DateTime)p.GetField("_selected", fields).GetValue(panel) != new DateTime(2027, 2, 5))
                throw new Exception("The last fully drawn agenda row is no longer clickable.");
            p.GetMethod("OpenPickerDemo").Invoke(panel, null);
            p.GetMethod("OnKeyDown", owned).Invoke(panel, new object[] { new KeyEventArgs(Keys.Left) });
            if ((DateTime)p.GetField("_selected", fields).GetValue(panel) != new DateTime(2027, 2, 5))
                throw new Exception("Picker arrow keys moved the selected date.");
            p.GetMethod("OnKeyDown", owned).Invoke(panel, new object[] { new KeyEventArgs(Keys.PageDown) });
            if ((int)p.GetField("_pickYear", fields).GetValue(panel) != 2028)
                throw new Exception("Picker lost PageDown paging.");
            p.GetField("_viewportH", fields).SetValue(panel, viewportHeight);
            p.GetField("_pickMode", fields).SetValue(panel, 0);
            panel.Invalidate();
            type.GetField("_trayRect", fields).SetValue(clock, new Rectangle(0, 1000, 1920, 48));
            type.GetMethod("FitToNativeClock", fields).Invoke(clock, new object[] { new Rectangle(1755, 1000, 147, 48) });
            using (var styleDialog = (Form)Activator.CreateInstance(app.GetType("ChinaClock.TaskbarTimeDialog"), new object[] { clock }))
            {
                styleDialog.Show();
                Application.DoEvents();
                Snapshot(styleDialog, "clock-format-dark");
                var tab = (Control)styleDialog.GetType().GetField("_styleTab", fields).GetValue(styleDialog);
                typeof(Control).GetMethod("OnClick", fields).Invoke(tab, new object[] { EventArgs.Empty });
                Snapshot(styleDialog, "clock-style-dark");
                styleDialog.Close();
            }
            clock.Close();
        }
        Console.WriteLine("PASS calendar toolbar, themed menus, overflow, widget toggles, Ctrl+N, selected date, persistence and compact clock.");
    }

    private static ContextMenuStrip OpenMoreGroup(Form panel, Rectangle anchor, string label)
    {
        var show = panel.GetType().GetMethod("ShowToolMenu", BindingFlags.NonPublic | BindingFlags.Instance);
        using (var menu = (ContextMenuStrip)show.Invoke(panel, new object[] { "more", anchor }))
        {
            Application.DoEvents();
            CheckToolPopup(panel, menu, anchor, "toolbar-more");
            string[] expected = { "新建日程", "生日与倒数日", "桌面组件", "日程管理", "日历订阅与同步", "设置", "自定义工具栏" };
            if (menu.Items.Count != expected.Length) throw new Exception("Duplicate or missing More entries.");
            for (int i = 0; i < expected.Length; i++)
                if (menu.Items[i].Text != expected[i]) throw new Exception("More menu order mismatch: " + menu.Items[i].Text);
            menu.Items[Array.IndexOf(expected, label)].PerformClick();
            if (menu.Visible) menu.Close(ToolStripDropDownCloseReason.ItemClicked);
            Application.DoEvents();
            if (!panel.Visible) throw new Exception("Dismissing More closed the calendar.");
            for (IntPtr w = GetWindow(panel.Handle, 0); w != IntPtr.Zero; w = GetWindow(w, 2))
            {
                var popup = Control.FromHandle(w) as ContextMenuStrip;
                if (popup != null && popup.Visible && popup != menu) return popup;
            }
            throw new Exception("More did not open " + label);
        }
    }

    private static void CheckToolPopup(Form panel, ContextMenuStrip menu, Rectangle anchor, string name)
    {
        if (!menu.Visible || !panel.Visible || !HasCorners(menu) ||
            !Screen.FromControl(panel).WorkingArea.Contains(menu.Bounds) ||
            menu.Bounds.IntersectsWith(panel.RectangleToScreen(anchor)))
            throw new Exception(name + " not visible, clipped or covering anchor: " + menu.Bounds);
        for (int i = 0; i < menu.Items.Count; i++)
        {
            var bounds = menu.Items[i].Bounds;
            if (bounds.Height < 30 || !menu.ClientRectangle.Contains(bounds) ||
                i > 0 && bounds.IntersectsWith(menu.Items[i - 1].Bounds))
                throw new Exception("Invalid toolbar row " + i + " " + bounds);
        }
        Snapshot(menu, name);
    }

    // The focused checklist redraws on WM_KILLFOCUS, even after the modal FormClosed event.
    // Exercise the caption's real hit target and make sure clicking X cancels the dialog.
    private static bool ClickToolbarClose(Form dialog)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var list = (CheckedListBox)dialog.GetType().GetField("_list", fields).GetValue(dialog);
        if (!list.Focus()) return false;
        var close = (Rectangle)dialog.GetType().BaseType.GetField("_closeRect", fields).GetValue(dialog);
        var point = (IntPtr)(((close.Top + close.Height / 2) << 16) | (close.Left + close.Width / 2));
        IntPtr hwnd = dialog.Handle;
        SendMessage(hwnd, 0x0200, IntPtr.Zero, point); // WM_MOUSEMOVE
        SendMessage(hwnd, 0x0201, (IntPtr)1, point);   // WM_LBUTTONDOWN
        if (dialog.IsHandleCreated) SendMessage(hwnd, 0x0202, IntPtr.Zero, point);
        return dialog.DialogResult == DialogResult.Cancel;
    }

    // Open the actual menu command. Showing a dialog by itself misses the topmost calendar
    // and its transparent reservation for the day card.
    private static void CheckPanelDialog(Form panel, string menuKey, int item, string expected)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = panel.GetType();
        var bounds = (Rectangle)type.GetProperty("CalendarScreenBounds", fields).GetValue(panel, null);
        var tools = (System.Collections.Generic.List<string>)type.GetField("_tools", fields).GetValue(panel);
        var buttons = (System.Collections.Generic.List<Rectangle>)type.GetField("_toolBounds", fields).GetValue(panel);
        bool occasions = menuKey == "occasions";
        var anchor = buttons[tools.IndexOf(occasions ? "more" : menuKey)];
        using (var menu = occasions ? OpenMoreGroup(panel, anchor, "生日与倒数日") :
            (ContextMenuStrip)type.GetMethod("ShowToolMenu", fields).Invoke(panel, new object[] { menuKey, anchor }))
        using (var inspect = new System.Windows.Forms.Timer { Interval = 80 })
        {
            Application.DoEvents();
            string failure = "No modal opened for " + expected;
            inspect.Tick += delegate
            {
                foreach (Form modal in Application.OpenForms)
                {
                    if (!modal.Modal || !modal.Visible) continue;
                    inspect.Stop();
                    var work = Screen.FromRectangle(bounds).WorkingArea;
                    int x = Math.Max(work.Left, Math.Min(work.Right - modal.Width, bounds.Left + (bounds.Width - modal.Width) / 2));
                    int y = Math.Max(work.Top, Math.Min(work.Bottom - modal.Height, bounds.Top + (bounds.Height - modal.Height) / 2));
                    bool above = IsAbove(modal, panel);
                    bool ownerDisabled = (GetStyle(panel.Handle, -16) & 0x08000000) != 0; // WS_DISABLED during ShowDialog
                    if (modal.GetType().Name == expected && HasCorners(modal) && modal.Owner == panel && modal.Enabled && ownerDisabled &&
                        above && !modal.TopMost && !panel.TopMost && modal.Location == new Point(x, y))
                    {
                        failure = null;
                        if (expected == "ToolbarDialog") SnapshotCalendar(panel, "calendar-custom", modal);
                    }
                    else
                        failure = modal.GetType().Name + " owned=" + (modal.Owner == panel) + " disabledOwner=" + ownerDisabled +
                            " above=" + above + " actual=" + modal.Bounds +
                            " expected=" + new Point(x, y) + " calendar=" + bounds;
                    if (modal.GetType().Name == "ToolbarDialog")
                    {
                        if (ClickToolbarClose(modal)) break;
                        failure = "Toolbar close button did not cancel with the checklist focused.";
                    }
                    modal.Close();
                    break;
                }
            };
            inspect.Start();
            menu.Items[item].PerformClick();
            if (menu.Visible) menu.Close(ToolStripDropDownCloseReason.ItemClicked);
            Application.DoEvents();
            if (failure != null) throw new Exception(failure);
            if (!panel.Visible || (GetStyle(panel.Handle, -16) & 0x08000000) != 0 || !panel.TopMost)
                throw new Exception("Calendar not restored after " + expected);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckAgendaActions(Assembly app, string data)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var day = DateTime.UtcNow.AddHours(8).Date.AddDays(1);
        string file = Path.Combine(data, "agenda.txt");
        string prefix = day.ToString("yyyy-MM-dd") + "|";
        var lines = new System.Collections.Generic.List<string>();
        for (int i = 0; i < 12; i++) lines.Add(prefix + (8 + i).ToString("00") + ":30 评审 " + i);
        lines.Add(prefix + "20:45 Team Sync");
        lines.Add("每周 " + prefix + "21:00 定期例会");
        File.WriteAllLines(file, lines);
        File.WriteAllText(Path.Combine(data, "settings.ini"), "HotkeyEnabled=False\nAutoFetchHolidays=False\n" +
            "WidgetToday=True\nWidgetMonth=True\nWidgetView=3\nWidgetTitles=True\nWidgetPeekKey=\n" +
            "WidgetTodayDimensions=334,321\nWidgetMonthDimensions=360,545\nThemeMode=1\n");
        app.GetType("ChinaClock.AgendaStore").GetMethod("Reload").Invoke(null, null);
        var type = app.GetType("ChinaClock.ClockForm");
        using (var clock = (Form)Activator.CreateInstance(type, false, -1, false, false, false, false, false, false, false))
        {
            clock.Show();
            Application.DoEvents();
            var cards = (Form[])type.GetField("_widgets", fields).GetValue(clock);
            var card = cards[0];
            var month = cards[2];
            var w = card.GetType();
            var period = w.GetField("_period", fields);
            foreach (int view in new[] { 3, 7 })
            {
                w.GetMethod("SetView", fields).Invoke(month, new object[] { view });
                Application.DoEvents();
                var start = day.AddDays(-1);
                period.SetValue(month, start);
                for (int i = 0; i < 2; i++) SendMessage(month.Handle, 0x020E, (IntPtr)(60 << 16), IntPtr.Zero);
                if ((DateTime)period.GetValue(month) != start.AddDays(1)) throw new Exception("Partial horizontal wheel deltas were lost.");
                if ((int)w.GetField("_extraLines", fields).GetValue(month) < 1)
                    throw new Exception("Tall widget did not use vertical space: " + view + " " + month.Size);
                Snapshot(month, "agenda-shift-" + view);
                w.GetMethod("OnMouseWheel", fields).Invoke(month, new object[] { new MouseEventArgs(MouseButtons.None, 0, 100, 100, 120) });
                if ((DateTime)period.GetValue(month) != start) throw new Exception("Vertical wheel skipped dates.");
            }
            w.GetMethod("ExpandToday", fields).Invoke(card, new object[] { true });
            int visible = (int)w.GetProperty("TodayVisible", fields).GetValue(card, null);
            if (visible < 5) throw new Exception("Today card did not expand its rows.");
            Snapshot(card, "agenda-more");
            var cell = (Rectangle)w.GetMethod("Box", fields).Invoke(card, new object[] { 12, 66 + 4 * 33, 264, 33 });
            w.GetMethod("HandleClick", fields).Invoke(card, new object[] { new Point(cell.X + 10, cell.Y + 9) });
            Application.DoEvents();
            var panel = (Form)type.GetField("_panel", fields).GetValue(clock);
            panel.Refresh();
            var pt = panel.GetType();
            var located = pt.GetField("_locatedItem", fields).GetValue(panel);
            if (located == null || (string)located.GetType().GetField("Text").GetValue(located) != "评审 4")
                throw new Exception("Today row did not link to the right item.");
            Snapshot(panel, "agenda-locate");
            CheckRowCommand(panel, "评审 4", "客户评审", fields);
            if (!File.ReadAllText(file).Contains(prefix + "12:30 客户评审"))
                throw new Exception("Day row editor failed to update the original item.");
            pt.GetMethod("ToggleList").Invoke(panel, null);
            pt.GetField("_listScroll", fields).SetValue(panel, 1);
            CheckRowCommand(panel, "评审 3", null, fields);
            if (!File.ReadAllText(file).Contains(prefix + "11:30 评审 3"))
                throw new Exception("Cancel changed the agenda.");
            panel.Close();
            using (var manager = (Form)Activator.CreateInstance(app.GetType("ChinaClock.AgendaManagerForm")))
            {
                manager.Show();
                Application.DoEvents();
                var search = (TextBox)manager.GetType().GetField("_search", fields).GetValue(manager);
                var list = manager.GetType().GetField("_list", fields);
                var editButton = (Control)manager.GetType().GetField("_edit", fields).GetValue(manager);
                var deleteButton = (Control)manager.GetType().GetField("_delete", fields).GetValue(manager);
                if (editButton.Enabled || deleteButton.Enabled) throw new Exception("Actions enabled without a row.");
                var firstRow = ((Panel)list.GetValue(manager)).Controls[0];
                typeof(Control).GetMethod("OnMouseClick", fields).Invoke(firstRow,
                    new object[] { new MouseEventArgs(MouseButtons.Left, 1, 12, 12, 0) });
                if (!editButton.Enabled || !deleteButton.Enabled) throw new Exception("Selection did not enable actions.");
                search.Text = "team";
                if (editButton.Enabled || deleteButton.Enabled) throw new Exception("Search kept the previous selection.");
                if (((Panel)list.GetValue(manager)).Controls.Count != 2) throw new Exception("Case-insensitive search failed.");
                search.Text = "客户";
                if (((Panel)list.GetValue(manager)).Controls.Count != 2) throw new Exception("Search failed after direct edit.");
                Snapshot(manager, "agenda-search");
                search.Clear();
                if (((Panel)list.GetValue(manager)).Controls.Count != lines.Count + 1) throw new Exception("Clear lost rows.");
                if (((Panel)list.GetValue(manager)).HorizontalScroll.Visible) throw new Exception("Unnecessary horizontal scrollbar.");
                Snapshot(manager, "agenda-all");
                // 从搜索结果直接新建，内容框可立即输入，保存后不能被旧筛选条件或滚动位置藏起来。
                search.Text = "team";
                bool focused = false;
                using (var timer = new System.Windows.Forms.Timer { Interval = 80 })
                {
                    timer.Tick += delegate
                    {
                        foreach (Form dialog in manager.OwnedForms)
                        {
                            if (dialog.GetType().Name != "AgendaEditForm") continue;
                            timer.Stop();
                            var input = (TextBox)dialog.GetType().GetField("_tbText", fields).GetValue(dialog);
                            focused = input.Focused;
                            input.Text = "R&D 键盘新建";
                            dialog.GetType().GetMethod("ProcessCmdKey", fields).Invoke(dialog,
                                new object[] { new Message(), Keys.Control | Keys.Enter });
                            if (dialog.DialogResult != DialogResult.OK) dialog.Close();
                        }
                    };
                    timer.Start();
                    manager.GetType().GetMethod("ProcessCmdKey", fields).Invoke(manager,
                        new object[] { new Message(), Keys.Control | Keys.N });
                }
                var after = (Panel)list.GetValue(manager);
                if (!focused || !File.ReadAllText(file).Contains("R&D 键盘新建") || search.Text != "" ||
                    after.Controls.Count != lines.Count + 2 || after.Controls[lines.Count].Bottom > after.ClientSize.Height)
                    throw new Exception("New agenda entry not focused, saved or visible after adding from search.");
                manager.Close();
            }
            var choices = (System.Collections.IList)type.GetField("_recentNotices", fields).GetValue(clock);
            choices.Clear();
            var noticeType = app.GetType("ChinaClock.ReminderNotice");
            foreach (string text in new[] { "确认需求", "提交评审" })
            {
                var notice = Activator.CreateInstance(noticeType);
                noticeType.GetField("Day", fields).SetValue(notice, day);
                noticeType.GetField("Time", fields).SetValue(notice, "09:30");
                noticeType.GetField("Text", fields).SetValue(notice, text);
                choices.Add(notice);
            }
            using (var dialog = (Form)Activator.CreateInstance(app.GetType("ChinaClock.ReminderChoiceDialog"), fields, null, new object[] { choices }, null))
            {
                dialog.Show();
                var rows = (CheckedListBox)dialog.GetType().GetField("_rows", fields).GetValue(dialog);
                rows.Focus();
                rows.SetItemChecked(1, true);
                var picked = (System.Collections.IList)dialog.GetType().GetProperty("Choices", fields).GetValue(dialog, null);
                if (picked.Count != 1 || picked[0] != choices[1]) throw new Exception("Wrong reminder selected.");
                Snapshot(dialog, "agenda-delay");
                dialog.Close();
            }
            clock.Close();
        }
        Console.WriteLine("PASS direct agenda edits, original row, search, snooze selection, wheel and adaptive desktop cards.");
    }

    private static void CheckRowCommand(Form panel, string text, string replacement, BindingFlags fields)
    {
        panel.Refresh();
        var type = panel.GetType();
        var rows = (System.Collections.IDictionary)type.GetField("_pinRows", fields).GetValue(panel);
        Point target = Point.Empty;
        foreach (System.Collections.DictionaryEntry entry in rows)
        {
            if ((string)entry.Value.GetType().GetField("Text").GetValue(entry.Value) != text) continue;
            var rect = (Rectangle)entry.Key;
            target = new Point(rect.X + 10, rect.Y + 7);
            break;
        }
        if (target.IsEmpty) throw new Exception("Missing expected visible row: " + text);
        var menu = (ContextMenuStrip)type.GetMethod("ShowPinMenu", fields).Invoke(panel, new object[] { target });
        if (menu == null || !menu.Visible || menu.Items.Count != 2 || !menu.Items[0].Text.Contains("编辑"))
            throw new Exception("Missing agenda row actions.");
        if (type.GetField("_contextItem", fields).GetValue(panel) == null) throw new Exception("Row was not highlighted.");
        Snapshot(menu, "agenda-row-menu");
        bool edited = false;
        using (var timer = new System.Windows.Forms.Timer { Interval = 80 })
        {
            timer.Tick += delegate
            {
                foreach (Form f in Application.OpenForms)
                {
                    if (!f.Modal || f.GetType().Name != "AgendaEditForm") continue;
                    timer.Stop();
                    var b = (TextBox)f.GetType().GetField("_tbText", fields).GetValue(f);
                    edited = b.Text == text && f.Owner == panel && IsAbove(f, panel) && !panel.TopMost;
                    if (replacement == null) f.Close();
                    else
                    {
                        b.Text = replacement;
                        f.GetType().GetMethod("Save", fields).Invoke(f, null);
                    }
                    break;
                }
            };
            timer.Start();
            menu.Items[0].PerformClick();
            if (menu.Visible) menu.Close(ToolStripDropDownCloseReason.ItemClicked);
            Application.DoEvents();
        }
        if (!edited || !panel.Visible || !panel.TopMost || type.GetField("_contextItem", fields).GetValue(panel) != null)
            throw new Exception("Agenda modal focus/close failed.");
    }

    // Reproduce --show-panel with both the topmost companion and all three desktop cards.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckPanelStartup(Assembly app, string data, bool standalone)
    {
        if (standalone)
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
        }
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        File.WriteAllText(Path.Combine(data, "settings.ini"), "HotkeyEnabled=False\nAutoFetchHolidays=False\n" +
            "CompanionEnabled=True\nQuotaEnabled=False\nWidgetToday=True\nWidgetMonth=True\nWidgetCountdown=True\n" +
            "CalendarFontSize=4\nAccent=#D97941\nWidgetMonthDimensions=545,549\nWidgetCountdownDimensions=423,151\nWidgetPeekKey=\n");
        // Show must paint the whole calendar before returning, without a timer tick or a test-driven Refresh.
        using (var calendar = (Form)Activator.CreateInstance(app.GetType("ChinaClock.CalendarPanel", true)))
        {
            bool painted = false;
            calendar.Paint += delegate(object sender, PaintEventArgs e)
            {
                if (e.ClipRectangle.Contains(calendar.ClientRectangle)) painted = true;
            };
            for (int i = 0; i < 2; i++)
            {
                painted = false;
                calendar.Show();
                if (!painted) throw new Exception("Calendar did not render on Show, cycle " + i);
                calendar.Hide();
            }
        }
        Console.WriteLine("PASS calendar paints immediately on first show and re-show without a timer tick.");
        var type = app.GetType("ChinaClock.ClockForm", true);
        var getPanel = type.GetField("_panel", fields);
        using (var clock = (Form)Activator.CreateInstance(type, true, -1, false, false, false, false, false, false, false))
        using (var other = new Form())
        {
            clock.Show();
            Application.DoEvents();
            var overlay = (Form)type.GetField("_desktopOverlay", fields).GetValue(clock);
            var widgets = (Form[])type.GetField("_widgets", fields).GetValue(clock);
            if (overlay == null || overlay.IsDisposed || Array.Exists(widgets, w => w == null || w.IsDisposed))
                throw new Exception("Missing desktop companion or card at startup.");
            var open = type.GetMethod("OpenPanel", fields);
            var down = type.GetMethod("OnMouseDown", fields);
            var up = type.GetMethod("OnMouseUp", fields);
            object[] click = { new MouseEventArgs(MouseButtons.Left, 1, 8, 8, 0) };
            for (int i = 0; i < 4; i++)
            {
                down.Invoke(clock, click);
                if (i == 2) ((Form)getPanel.GetValue(clock)).Close(); // lost focus during this press
                up.Invoke(clock, click);
                var active = (Form)getPanel.GetValue(clock);
                if ((active != null && !active.IsDisposed && active.Visible) != (i % 2 != 0))
                    throw new Exception("Rapid calendar click was lost or toggled twice: " + i);
            }
            Console.WriteLine("PASS rapid clock clicks and dismissal between press and release.");
            for (int i = 0; i < 12; i++)
            {
                if (i != 0) open.Invoke(clock, null);
                var panel = (Form)getPanel.GetValue(clock);
                if (panel == null || panel.IsDisposed || !panel.Visible)
                    throw new Exception("Calendar lost during topmost overlay startup, cycle " + i);
                if (i == 0)
                {
                    CheckPanelDialog(panel, "more", 6, "ToolbarDialog");
                    CheckPanelDialog(panel, "more", 3, "AgendaManagerForm");
                    CheckPanelDialog(panel, "occasions", 0, "AgendaEditForm");
                    CheckPanelDialog(panel, "occasions", 1, "AgendaEditForm");
                    CheckPanelDialog(panel, "occasions", 2, "AgendaEditForm");
                    panel.GetType().GetMethod("OpenCard").Invoke(panel, new object[] { DateTime.Today });
                    CheckPanelDialog(panel, "more", 6, "ToolbarDialog");
                    Console.WriteLine("PASS calendar dialogs positioned correctly, toolbar X closes with focused list, including expanded day card.");
                }
                bool destroyed = false;
                // A pending WM_PAINT can be dispatched while WinForms drains callbacks in DestroyHandle.
                // Inject that paint at teardown so the check does not depend on COM timing or UI language.
                panel.HandleDestroyed += delegate
                {
                    destroyed = true;
                    using (var bitmap = new Bitmap(panel.Width, panel.Height))
                    using (var graphics = Graphics.FromImage(bitmap))
                    using (var args = new PaintEventArgs(graphics, new Rectangle(Point.Empty, bitmap.Size)))
                        panel.GetType().GetMethod("OnPaint", fields).Invoke(panel, new object[] { args });
                };
                if (i % 2 == 0)
                {
                    other.Show();
                    other.Activate();
                }
                else panel.Close();
                Application.DoEvents();
                if (!destroyed || !panel.IsDisposed)
                    throw new Exception("Calendar remained open after dismissal, cycle " + i);
                other.Hide();
            }
            if (overlay.IsDisposed || clock.IsDisposed) throw new Exception("Unexpected shutdown during panel cycling.");
            clock.Close();
        }
        Console.WriteLine("PASS topmost companion + desktop widgets + startup calendar, repeated focus changes and teardown paints.");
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

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetStyle(IntPtr hwnd, int index);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    private static bool HasCorners(Control control)
    {
        int round;
        if (control.Region != null) return !control.Region.IsVisible(0, 0);
        return DwmGetWindowAttribute(control.Handle, 33, out round, 4) == 0 && round == 2;
    }

    private static Bitmap LayerFrame(Form form, int opacity = -1)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        form.Refresh();
        object surface = form.GetType().GetField("_surface", fields).GetValue(form);
        Bitmap image = (Bitmap)surface.GetType().GetField("_frame", fields).GetValue(surface);
        int actual = (byte)surface.GetType().GetField("Opacity", fields).GetValue(surface);
        if (image == null || image.Size != form.ClientSize || (opacity >= 0 && actual != opacity))
            throw new Exception("Missing layered frame, size or opacity mismatch: " + form.Text + " alpha=" + actual + " frame=" + (image != null));
        return image;
    }

    private static void CheckCalendarEdgesAndToday(Form panel)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = panel.GetType();
        var month = type.GetField("_viewMonth", fields);
        var selected = type.GetField("_selected", fields);
        var mode = type.GetField("_pickMode", fields);
        var show = type.GetMethod("ShowTodayButton", fields);
        DateTime today = (DateTime)selected.GetValue(panel);
        DateTime current = (DateTime)month.GetValue(panel);
        if ((bool)show.Invoke(panel, null)) throw new Exception("Today duplicated on the current date.");
        month.SetValue(panel, current.AddMonths(1));
        panel.Refresh();
        var title = (Rectangle)type.GetMethod("PickerTitle", fields).Invoke(panel, null);
        var button = (Rectangle)type.GetMethod("TodayButton", fields).Invoke(panel, new object[] { title });
        var center = new Point(button.Left + button.Width / 2, button.Top + button.Height / 2);
        if (!(bool)type.GetMethod("TodayButtonAt", fields).Invoke(panel, new object[] { center }))
            throw new Exception("Today missing after browsing without changing the selected day.");
        type.GetMethod("OnMouseClick", fields).Invoke(panel, new object[] {
            new MouseEventArgs(MouseButtons.Left, 1, center.X, center.Y, 0) });
        if ((DateTime)month.GetValue(panel) != current || (int)mode.GetValue(panel) != 0)
            throw new Exception("Today hit target drills into the picker instead of returning to this month.");
        selected.SetValue(panel, today.Day == 1 ? today.AddDays(1) : today.AddDays(-1));
        if (!(bool)show.Invoke(panel, null)) throw new Exception("Today missing within the same month.");
        type.GetMethod("ToggleList").Invoke(panel, null);
        panel.Refresh();
        if ((bool)show.Invoke(panel, null)) throw new Exception("Today shown in list.");
        type.GetMethod("OnKeyDown", fields).Invoke(panel, new object[] { new KeyEventArgs(Keys.T) });
        if ((DateTime)selected.GetValue(panel) != today || (int)mode.GetValue(panel) != 0)
            throw new Exception("T failed to return from upcoming events.");
        var card = (Rectangle)type.GetField("_cardRect", fields).GetValue(panel);
        var cal = panel.RectangleToClient((Rectangle)type.GetProperty("CalendarScreenBounds", fields).GetValue(panel, null));
        if (card.IntersectsWith(cal)) return; // Small screens use a single shared panel.
        int middle = card.Left + card.Width / 2;
        int gap = card.Left < cal.Left ? (card.Right + cal.Left) / 2 : (cal.Right + card.Left) / 2;
        if (LayerFrame(panel).GetPixel(middle, 40).A != 0) throw new Exception("Hidden card captures input.");
        type.GetMethod("OpenCard").Invoke(panel, new object[] { new DateTime(2027, 2, 6) });
        month.SetValue(panel, new DateTime(2027, 2, 1));
        var image = LayerFrame(panel);
        CheckAlpha(image, card);
        CheckAlpha(image, cal);
        if (image.GetPixel(gap, 40).A != 0) throw new Exception("Gap failed to stay transparent.");
        SnapshotCalendar(panel, "calendar-card");
        type.GetMethod("CloseCard", fields).Invoke(panel, null);
        type.GetMethod("SelectDate", fields).Invoke(panel, new object[] { today });
        if (LayerFrame(panel).GetPixel(middle, 40).A != 0) throw new Exception("Card remained visible after closing.");
        Console.WriteLine("PASS conditional Today, month navigation, T from list, alpha edges and transparent detail card gap.");
    }

    private static void CheckAlpha(Bitmap frame, Rectangle bounds)
    {
        for (int corner = 0; corner < 4; corner++)
        {
            int partial = 0;
            for (int y = 0; y < 32; y++)
                for (int x = 0; x < 32; x++)
                {
                    int px = (corner & 1) == 0 ? bounds.Left + x : bounds.Right - 1 - x;
                    int py = (corner & 2) == 0 ? bounds.Top + y : bounds.Bottom - 1 - y;
                    byte a = frame.GetPixel(px, py).A;
                    if (x + y == 0 && a != 0) throw new Exception("Corner must be transparent.");
                    if (a > 0 && a < 255) partial++;
                }
            if (partial < 3) throw new Exception("Missing antialiased corner " + corner);
        }
        for (int y = bounds.Top + 12; y < bounds.Bottom - 12; y += 3)
            for (int x = bounds.Left + 12; x < bounds.Right - 12; x += 3)
                if (frame.GetPixel(x, y).A != 255) throw new Exception("Text or interior has holes.");
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, int command);

    private static bool IsAbove(Form front, Form back)
    {
        IntPtr hwnd = back.Handle;
        for (int i = 0; i < 100 && hwnd != IntPtr.Zero; i++)
        {
            hwnd = GetWindow(hwnd, 3);
            if (hwnd == front.Handle) return true;
        }
        return false;
    }

    private static void SnapshotCalendar(Form panel, string name, Form dialog = null)
    {
        string path = Environment.GetEnvironmentVariable("TICKUMO_TEST_SHOTS");
        if (string.IsNullOrEmpty(path)) return;
        var bounds = (Rectangle)panel.GetType().GetProperty("CalendarScreenBounds", BindingFlags.Instance | BindingFlags.NonPublic)
            .GetValue(panel, null);
        if (dialog == null)
            LayerFrame(panel).Save(Path.Combine(path, name + "-alpha.png"), System.Drawing.Imaging.ImageFormat.Png);
        using (var image = new Bitmap(panel.Width, panel.Height))
        {
            panel.DrawToBitmap(image, panel.ClientRectangle);
            if (dialog != null) dialog.DrawToBitmap(image, panel.RectangleToClient(dialog.Bounds));
            using (var area = image.Clone(panel.RectangleToClient(bounds), image.PixelFormat))
                area.Save(Path.Combine(path, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }
    }

    private static void CheckClockTemplates(Form form, Form clock, string path)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = clock.GetType();
        Func<string, Control> control = name => (Control)form.GetType().GetField(name, fields).GetValue(form);
        Func<string, object> value = name => type.GetField(name, fields).GetValue(clock);
        Action<string> click = name => typeof(Control).GetMethod("OnClick", fields).Invoke(control(name), new object[] { EventArgs.Empty });
        var template = (ComboBox)control("_template");
        var date = (TextBox)control("_tbDate");
        var time = (TextBox)control("_tbFormat");
        Action<int> fit = width => type.GetMethod("FitToNativeClock", fields)
            .Invoke(clock, new object[] { new Rectangle(1902 - width, 1000, width, 48) });

        template.SelectedIndex = 2;
        fit(147);
        if (!((string)value("_compactTop")).Contains("星期") || ((string)value("_compactBottom")).Length != 10)
            throw new Exception("The standard two-line preset lost the weekday or year.");
        Snapshot(form, "clock-weekday");
        template.SelectedIndex = 3;
        fit(92);
        if (((string)value("_compactTop")).Length != 5 || !((string)value("_compactBottom")).Contains("周"))
            throw new Exception("Short time preset lost the weekday.");
        template.SelectedIndex = 4;
        fit(92);
        if (((string)value("_compactBottom")).Length > 0 || ((Font)value("_f1")).Size <= 14 ||
            !File.ReadAllText(path).Contains("CompactDate=" + Environment.NewLine)) throw new Exception("Single-line preset failed.");
        Snapshot(form, "clock-large");
        template.SelectedIndex = 5;
        fit(92);
        string lunar = (string)value("_compactBottom");
        if (!lunar.Contains("月")) throw new Exception("Lunar preset lost its month.");
        template.SelectedIndex = 6;
        fit(147);
        if (!((string)value("_compactBottom")).EndsWith(lunar) || !((string)value("_compactBottom")).Contains("年"))
            throw new Exception("Chinese date missing its year.");
        Snapshot(form, "clock-chinese");
        fit(54);
        Snapshot(form, "clock-lunar-narrow");
        if ((string)value("_compactBottom") != lunar) throw new Exception("Narrow Chinese date mismatch: " + value("_compactBottom") + "/" + lunar);
        template.SelectedIndex = 7;
        fit(214);
        if (!((string)value("_compactTop")).Contains("星期") || !((string)value("_compactBottom")).EndsWith(lunar) ||
            !((string)value("_compactBottom")).Contains("日 ")) throw new Exception("Wide calendar preset lost a date component.");
        template.SelectedIndex = template.Items.Count - 1;
        if (time.Text != "HH:mm:ss.fffffff" || date.Text != "yyyy年MM月dd日 {星期}") throw new Exception("Custom formats were overwritten.");

        time.Text = "HH:mm";
        date.SelectAll();
        Control insert = null;
        foreach (Control c in form.Controls) if (c.AccessibleName == "向第二行插入字段") insert = c;
        if (insert == null || !insert.Visible) throw new Exception("Missing date field insertion button.");
        typeof(Control).GetMethod("OnClick", fields).Invoke(insert, new object[] { EventArgs.Empty });
        Application.DoEvents();
        var menu = (ContextMenuStrip)control("_insertMenu");
        Snapshot(menu, "clock-insert");
        foreach (ToolStripItem item in menu.Items) if (item.Text == "农历月日") item.PerformClick();
        menu.Close();
        Application.DoEvents();
        if (date.Text != "{农历}") throw new Exception("Lunar field insertion did not replace the selection.");
        // 直接点「插入」时字段通常没有焦点：Focus() 会全选，必须保住原来的插入点，不能把整行替换掉。
        date.Text = "{干支年} {农历}";
        date.Select(date.TextLength, 0);
        control("_styleTab").Focus();
        typeof(Control).GetMethod("OnClick", fields).Invoke(insert, new object[] { EventArgs.Empty });
        Application.DoEvents();
        foreach (ToolStripItem item in menu.Items) if (item.Text == "农历月日") item.PerformClick();
        menu.Close();
        Application.DoEvents();
        if (date.Text != "{干支年} {农历}{农历}") throw new Exception("Inserting into an unfocused field replaced its line: " + date.Text);
        // 从未聚焦过的字段没有插入点，字段接到行尾。
        time.Text = "HH:mm";
        Control insertTime = null;
        foreach (Control c in form.Controls) if (c.AccessibleName == "向第一行插入字段") insertTime = c;
        var focusedFields = (HashSet<TextBox>)form.GetType().GetField("_focusedFields", fields).GetValue(form);
        if (insertTime == null || focusedFields.Contains(time)) throw new Exception("Time insertion precondition failed.");
        typeof(Control).GetMethod("OnClick", fields).Invoke(insertTime, new object[] { EventArgs.Empty });
        Application.DoEvents();
        foreach (ToolStripItem item in menu.Items) if (item.Text == "星期") item.PerformClick();
        menu.Close();
        Application.DoEvents();
        if (time.Text != "HH:mm{星期}") throw new Exception("Inserting into a never-focused field lost its line: " + time.Text);
        time.Text = "HH:mm";
        date.Text = "{农历}";
        fit(147);
        click("_styleTab");
        Func<string, TextBox> input = name => (TextBox)control(name).GetType().GetField("_input", fields).GetValue(control(name));
        Func<string, int> pixels = name => (int)control(name).GetType().GetProperty("Value", fields).GetValue(control(name), null);
        Action<string, string> step = delegate(string name, string field)
        {
            var button = (Control)control(name).GetType().GetField(field, fields).GetValue(control(name));
            typeof(Control).GetMethod("OnClick", fields).Invoke(button, new object[] { EventArgs.Empty });
        };
        Action<TextBox, Keys> press = delegate(TextBox box, Keys key)
        {
            Message msg = Message.Create(box.Handle, 0x100, (IntPtr)key, IntPtr.Zero);
            if (!box.PreProcessMessage(ref msg)) throw new Exception("Pixel editor did not handle " + key);
        };
        Action<string, string> enter = delegate(string name, string text)
        {
            var box = input(name);
            if (!box.Focus()) throw new Exception("Could not focus " + name);
            box.Text = text;
            press(box, Keys.Enter);
        };
        // 鼠标单击聚焦数值框后应全选，直接输入才会替换整个数值；再次单击只移动插入点，拖选不被覆盖。
        // 走真实的消息路径：原生按下消息先聚焦并放置插入点，然后才是 MouseDown / MouseUp。
        var clickBox = input("_timeSize");
        Action<int, int> mouse = delegate(int msg, int x)
        {
            Message m = Message.Create(clickBox.Handle, msg, (IntPtr)1, (IntPtr)((5 << 16) | x));
            typeof(Control).GetMethod("WndProc", fields).Invoke(clickBox, new object[] { m });
        };
        Action<int, int> tap = delegate(int from, int to) { mouse(0x0201, from); mouse(0x0202, to); };
        input("_dateSize").Focus();
        tap(20, 20);
        if (clickBox.SelectionLength != clickBox.TextLength) throw new Exception("Clicking the pixel field must select the whole number.");
        tap(20, 20);
        if (clickBox.SelectionLength != 0) throw new Exception("A second click must place the caret instead of selecting all.");
        input("_dateSize").Focus();
        clickBox.Focus();
        clickBox.Select(1, 0);
        tap(20, 20);
        if (clickBox.SelectionLength != 0) throw new Exception("A click after keyboard focus must place the caret.");
        input("_dateSize").Focus();
        tap(5, 60);
        if (clickBox.SelectionLength != 0) throw new Exception("Dragging in the pixel field must not select all.");
        input("_dateSize").Focus();
        int autoSize = (int)((Font)value("_f1")).Size;
        step("_timeSize", "_plus");
        if (pixels("_timeSize") != autoSize + 1) throw new Exception("Increment must start at the displayed automatic size.");
        step("_timeSize", "_reset");
        if (pixels("_timeSize") != 0) throw new Exception("Automatic size was not restored.");
        enter("_contentWidth", "111 px");
        step("_contentWidth", "_plus");
        if (pixels("_contentWidth") != 115) throw new Exception("Width increment should preserve non-preset values.");
        enter("_contentWidth", "999");
        if (pixels("_contentWidth") != 320) throw new Exception("Width limit was not applied.");
        enter("_offset", "-3");
        press(input("_offset"), Keys.Up);
        if (pixels("_offset") != -2) throw new Exception("Negative offset increment failed.");
        input("_offset").Text = "-19";
        press(input("_offset"), Keys.Escape);
        if (!form.Visible || pixels("_offset") != -2) throw new Exception("Esc changed the clock or closed the dialog.");
        step("_offset", "_reset");
        if (pixels("_offset") != 0) throw new Exception("Clock offset could not be centered.");
        enter("_dateSize", "bad");
        if (pixels("_dateSize") != 0) throw new Exception("Invalid size replaced the automatic value.");
        // 显式输入 0 回到自动，与读取配置时越界值归 0 的做法一致；其余越界值仍钳到边界。
        enter("_dateSize", "12");
        enter("_dateSize", "0");
        if (pixels("_dateSize") != 0) throw new Exception("Typing 0 must return to the automatic size.");
        enter("_dateSize", "3");
        if (pixels("_dateSize") != 8) throw new Exception("A size below the minimum must clamp to 8.");
        step("_dateSize", "_reset");
        if (pixels("_dateSize") != 0) throw new Exception("Automatic size was not restored after typing.");
        var font = (ComboBox)control("_fontFamily");
        font.SelectedItem = "Arial";
        ((CheckBox)control("_bold")).Checked = true;
        enter("_timeSize", "16");
        input("_dateSize").Focus();
        input("_dateSize").Text = "12";
        enter("_contentWidth", "112");
        enter("_offset", "+4");
        font.Focus();
        var first = (Font)value("_f1");
        var second = (Font)value("_f2");
        if (!first.Bold || first.Size != 16 || second.Size != 12 || (int)value("_clockOffset") != 4 ||
            clock.Width < 147 || (font.SelectedIndex > 0 && first.Name != "Arial"))
            throw new Exception("Custom clock styling failed: " + first + ", " + second + ", offset=" +
                value("_clockOffset") + ", width=" + clock.Width);
        var wide = (CheckBox)control("_wide");
        if (wide.Checked || wide.Bounds.IntersectsWith(control("_calibrate").Bounds) || wide.Bounds.IntersectsWith(control("_done").Bounds))
            throw new Exception("Wide clock switch must be opt-in and clear of both actions.");
        wide.Checked = true;
        Snapshot(form, "clock-style");
        var settings = type.Assembly.GetType("ChinaClock.Settings");
        const BindingFlags shared = BindingFlags.Static | BindingFlags.NonPublic;
        var load = settings.GetMethod("LoadLines", shared);
        load.Invoke(null, new object[] { File.ReadAllLines(path) });
        if (!(bool)settings.GetField("WideClock", shared).GetValue(null) ||
            (int)settings.GetField("ClockWidth", shared).GetValue(null) != 112 ||
            (int)settings.GetField("ClockTimePixels", shared).GetValue(null) != 16 ||
            !(bool)settings.GetField("ClockBold", shared).GetValue(null) ||
            (string)settings.GetField("CustomClockBottom", shared).GetValue(null) != "{农历}")
            throw new Exception("Custom settings did not survive reload.");
        enter("_timeSize", "48");
        enter("_dateSize", "48");
        enter("_contentWidth", "60");
        enter("_offset", "-24");
        font.Focus();
        fit(54);
        control("_preview").Refresh();
        Snapshot(form, "clock-style-limits");
        int used = TextRenderer.MeasureText((string)value("_compactTop"), (Font)value("_f1")).Height
            + 1 + TextRenderer.MeasureText((string)value("_compactBottom"), (Font)value("_f2")).Height;
        if (used > clock.Height || Math.Abs((int)value("_clockOffset")) >= 24 ||
            !control("_status").Text.Contains("限制")) throw new Exception("Oversized clock must fit with a warning: " +
                used + "/" + clock.Height + ", offset " + value("_clockOffset") + ", " + control("_status").Text);
        click("_reset");
        if (wide.Checked || date.Text != "{农历}" || ((Font)value("_f1")).Bold || (int)value("_clockOffset") != 0 ||
            pixels("_timeSize") != 0 || pixels("_contentWidth") != 0 || pixels("_dateSize") != 0)
            throw new Exception("Layout reset affected the format.");
        click("_formatTab");
        if (control("_cboClockFontSize").Text != "自动") throw new Exception("Layout reset did not restore automatic sizing.");
        click("_calibrate");
        if (control("_calibrate").Enabled) throw new Exception("Calibration did not show a pending state.");
        var probeType = type.GetNestedType("ProbeResult", BindingFlags.NonPublic);
        object probe = Activator.CreateInstance(probeType);
        Rectangle tray = new Rectangle(0, 1000, 1920, 48);
        Rectangle moved = new Rectangle(1770, 1000, 144, 48);
        probeType.GetField("Rect").SetValue(probe, moved);
        probeType.GetField("Tray").SetValue(probe, tray);
        probeType.GetField("FromWin32").SetValue(probe, true);
        type.GetField("_trayRect", fields).SetValue(clock, tray);
        type.GetField("_nativeRect", fields).SetValue(clock, new Rectangle(1752, 1000, 144, 48));
        var applyProbe = type.GetMethod("ApplyProbeResult", fields);
        applyProbe.Invoke(clock, new[] { probe });
        if ((Rectangle)value("_nativeRect") == moved) throw new Exception("Single unstable measurement moved the clock.");
        applyProbe.Invoke(clock, new[] { probe });
        form.GetType().GetMethod("UpdateCalibration", fields).Invoke(form, null);
        if ((Rectangle)value("_nativeRect") != moved || control("_calibrate").Text != "已校准")
            throw new Exception("Repeated stable measurement did not restore clock calibration.");
        Console.WriteLine("PASS Clock templates, lunar fallback, font sizing, offset limits, native coverage, persistence and layout reset.");
    }

    private static void Snapshot(Control form, string name)
    {
        string path = Environment.GetEnvironmentVariable("TICKUMO_TEST_SHOTS");
        if (string.IsNullOrEmpty(path)) return;
        if (form is Form && form.GetType().GetField("_surface", BindingFlags.Instance | BindingFlags.NonPublic) != null)
            LayerFrame((Form)form).Save(Path.Combine(path, name + "-alpha.png"), System.Drawing.Imaging.ImageFormat.Png);
        using (var image = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(image, form.ClientRectangle);
            image.Save(Path.Combine(path, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckDesktopWidgets(Assembly app, string data)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        string settings = Path.Combine(data, "settings.ini"), agenda = Path.Combine(data, "agenda.txt");
        DateTime day = DateTime.UtcNow.AddHours(8).Date;
        string old = day.ToString("yyyy-MM-dd") + "|23:59 已有日程";
        File.WriteAllLines(agenda, new[] { old, "倒数 " + day.AddDays(36).ToString("yyyy-MM-dd") + "|项目发布" });
        File.WriteAllText(settings, "HotkeyEnabled=False\nAutoFetchHolidays=False\nWidgetToday=True\nWidgetMonth=True\n" +
            "WidgetCountdown=True\nWidgetTarget=next\nWidgetOpacity=85\nWidgetClickThrough=True\nWidgetQuickKey=N\n" +
            "WidgetPeekKey=K\nThemeMode=1\nAccent=#D97941\n");
        app.GetType("ChinaClock.AgendaStore").GetMethod("Reload").Invoke(null, null);
        Type type = app.GetType("ChinaClock.ClockForm", true);
        using (var clock = (Form)Activator.CreateInstance(type, false, -1, false, false, false, false, false, false, false))
        {
            clock.Show();
            Application.DoEvents();
            var widgets = (Form[])type.GetField("_widgets", fields).GetValue(clock);
            if (type.GetField("_quotaService", fields).GetValue(clock) != null ||
                type.GetField("_desktopOverlay", fields).GetValue(clock) != null)
                throw new Exception("Widgets started unrelated services.");
            foreach (Form widget in widgets)
            {
                CheckAlpha(LayerFrame(widget, 217), widget.ClientRectangle);
                if (!widget.Visible || (GetStyle(widget.Handle, -20) & 0x80020) != 0x80020 || widget.Region != null)
                    throw new Exception("Incorrect widget visibility, hit testing or opacity: " + widget.Text);
                Snapshot(widget, "widget-" + Array.IndexOf(widgets, widget));
            }
            var cover = new Form { StartPosition = FormStartPosition.Manual, Bounds = widgets[0].Bounds };
            cover.Show();
            Application.DoEvents();
            Action<string> checkBehind = delegate(string action)
            {
                foreach (var widget in widgets)
                    if (widget.TopMost || !IsAbove(cover, widget))
                        throw new Exception(action + " raised a desktop card over the working window: " + widget.Text);
            };
            type.GetMethod("SyncWidgets", fields).Invoke(clock, null);
            checkBehind("Saving settings");
            foreach (var widget in widgets)
            {
                widget.GetType().GetMethod("RestoreOnDesktop", fields).Invoke(widget, null);
                checkBehind("Restoring the desktop");
                var visibility = widget.GetType().GetMethod("CheckVisibility", fields);
                visibility.Invoke(widget, new object[] { true, Point.Empty });
                visibility.Invoke(widget, new object[] { false, Point.Empty });
                checkBehind("Leaving fullscreen");
            }
            IntPtr hotkey = (IntPtr)0xb00d;
            SendMessage(clock.Handle, 0x312, hotkey, IntPtr.Zero);
            foreach (Form widget in widgets)
                if (!widget.TopMost || (GetStyle(widget.Handle, -20) & 0x20) != 0)
                    throw new Exception("Peek should unlock and raise all widgets.");
            SendMessage(clock.Handle, 0x312, hotkey, IntPtr.Zero);
            if (widgets[0].TopMost || (GetStyle(widgets[0].Handle, -20) & 0x20) == 0)
                throw new Exception("Peek did not restore the previous settings.");
            checkBehind("Ending peek");
            cover.Dispose();
            // E1: peek 前已展开的今日小卡保持展开；只在 peek 期间展开的才随 peek 结束收起。
            var todayCard = widgets[0];
            var expanded = todayCard.GetType().GetField("_expanded", fields);
            var expandToday = todayCard.GetType().GetMethod("ExpandToday", fields);
            expandToday.Invoke(todayCard, new object[] { true });
            SendMessage(clock.Handle, 0x312, hotkey, IntPtr.Zero);
            SendMessage(clock.Handle, 0x312, hotkey, IntPtr.Zero);
            if (!(bool)expanded.GetValue(todayCard))
                throw new Exception("Ending peek collapsed an expansion made before peek started.");
            expandToday.Invoke(todayCard, new object[] { false });
            SendMessage(clock.Handle, 0x312, hotkey, IntPtr.Zero);
            expandToday.Invoke(todayCard, new object[] { true });
            SendMessage(clock.Handle, 0x312, hotkey, IntPtr.Zero);
            if ((bool)expanded.GetValue(todayCard))
                throw new Exception("Ending peek kept an expansion made during peek.");
            var month = widgets[2];
            var monthField = month.GetType().GetField("_month", fields);
            DateTime initial = (DateTime)monthField.GetValue(month);
            var next = (IntPtr)((month.Height / 12 << 16) | (month.Width * 8 / 9));
            SendMessage(month.Handle, 0x201, (IntPtr)1, next);
            SendMessage(month.Handle, 0x202, IntPtr.Zero, next);
            if ((DateTime)monthField.GetValue(month) != initial.AddMonths(1))
                throw new Exception("Month navigation failed.");
            SendMessage(clock.Handle, 0x312, (IntPtr)0xb00e, IntPtr.Zero);
            Application.DoEvents();
            var editor = (Form)type.GetField("_quickEntry", fields).GetValue(clock);
            var box = (TextBox)editor.GetType().GetField("_box", fields).GetValue(editor);
            if (box.TextLength != 0 || !box.Focused) throw new Exception("Expected a blank, focused quick entry.");
            box.Text = "明天下午3点开会";
            Snapshot(editor, "widget-entry");
            editor.GetType().GetMethod("Save", fields).Invoke(editor, null);
            string result = File.ReadAllText(agenda);
            if (!result.Contains(old) || !result.Contains(day.AddDays(1).ToString("yyyy-MM-dd") + "|15:00 开会"))
                throw new Exception("Quick add changed prior items or failed to add a new one: " + result);
            type.GetMethod("WidgetPreferences", fields).Invoke(clock, null);
            Application.DoEvents();
            var form = (Form)type.GetField("_settings", fields).GetValue(clock);
            Snapshot(form, "widget-settings");
            var enabled = (CheckBox[])form.GetType().GetField("_widgetChecks", fields).GetValue(form);
            // 置顶、贴边、穿透和倒数目标都在各组件自己的弹窗里，改了只记在这张卡上。
            var styleType = app.GetType("ChinaClock.WidgetStyleDialog", true);
            var kindType = app.GetType("ChinaClock.WidgetKind", true);
            using (var dialog = (Form)Activator.CreateInstance(styleType, fields, null, new[] { Enum.ToObject(kindType, 1) }, null))
            {
                var target = (ComboBox)styleType.GetField("_target", fields).GetValue(dialog);
                if (target.Items.Count != 3) throw new Exception("Countdown was not selectable.");
                target.SelectedIndex = 2;
                styleType.GetMethod("Commit", fields).Invoke(dialog, null);
            }
            using (var dialog = (Form)Activator.CreateInstance(styleType, fields, null, new[] { Enum.ToObject(kindType, 2) }, null))
            {
                ((CheckBox)styleType.GetField("_pass", fields).GetValue(dialog)).Checked = false;
                ((CheckBox)styleType.GetField("_edge", fields).GetValue(dialog)).Checked = true;
                styleType.GetMethod("Commit", fields).Invoke(dialog, null);
            }
            type.GetMethod("SyncWidgets", fields).Invoke(clock, null);
            // WidgetStyle.Encode：独立、置顶、贴边、穿透、不透明度……
            var saved = File.ReadAllText(settings);
            if (saved.Contains("项目发布") || !saved.Contains("WidgetMonthStyle=True,False,True,False,"))
                throw new Exception("Widget settings should not include agenda titles, or card options were not saved.");
            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            var widgetType = month.GetType();
            widgetType.GetMethod("Reposition", fields).Invoke(month, new object[] { work.Location, false });
            var check = widgetType.GetMethod("CheckVisibility", fields);
            check.Invoke(month, new object[] { false, new Point(work.Right - 1, work.Bottom - 1) });
            if (LayerFrame(month).GetPixel(30, 30).A != 0) throw new Exception("Edge hide failed.");
            check.Invoke(month, new object[] { false, new Point(month.Left + 1, month.Top + month.Height / 2) });
            if (LayerFrame(month).GetPixel(30, 30).A != 255) throw new Exception("Edge reveal failed.");
            // E5: 已折叠的贴边标签在内容高度变化触发的 Reposition 后应保持折叠，不闪现整卡。
            check.Invoke(month, new object[] { false, new Point(work.Right - 1, work.Bottom - 1) });
            if (LayerFrame(month).GetPixel(30, 30).A != 0) throw new Exception("Edge tab did not fold again.");
            widgetType.GetMethod("Reposition", fields).Invoke(month, new object[] { month.Location, false });
            if (LayerFrame(month).GetPixel(30, 30).A != 0)
                throw new Exception("Content-height reposition unfolded the edge tab.");
            check.Invoke(month, new object[] { true, Point.Empty });
            if (month.Visible) throw new Exception("Fullscreen did not hide widget.");
            check.Invoke(month, new object[] { false, Point.Empty });
            if (!month.Visible) throw new Exception("Widget failed to return after fullscreen.");
            foreach (var cb in enabled) cb.Checked = false;
            if (!month.IsDisposed || type.GetField("_widgetTimer", fields).GetValue(clock) != null)
                throw new Exception("Widgets did not shut down.");
            form.Close();
            clock.Close();
        }
        Console.WriteLine("PASS desktop widgets: visibility, opacity, peek, navigation, quick entry, edge, fullscreen, disposal.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckWidgetActions(Assembly app, string data)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags shared = BindingFlags.Static | BindingFlags.NonPublic;
        string settings = Path.Combine(data, "settings.ini"), agenda = Path.Combine(data, "agenda.txt");
        var day = DateTime.UtcNow.AddHours(8).Date;
        string today = day.ToString("yyyy-MM-dd"), tomorrow = day.AddDays(1).ToString("yyyy-MM-dd");
        string once = tomorrow + "|09:30 例会";
        File.WriteAllLines(agenda, new[] { today + "|23:59 今日复盘", once, tomorrow + "|11:00 产品评审",
            "倒数 " + day.AddDays(15).ToString("yyyy-MM-dd") + "|上线", "每年 02-22|生日", "农历 08-15|纪念日" });
        File.WriteAllText(settings, "HotkeyEnabled=False\nAutoFetchHolidays=False\nWidgetToday=True\nWidgetMonth=True\n" +
            "WidgetCountdown=True\nWidgetTarget=next\nWidgetTitles=True\nWidgetColumn=012\nWidgetImportantList=True\n" +
            "WidgetMonthStyle=True,False,False,False,95,115,110,8\nThemeMode=1\nAccent=#D97941\n");
        var store = app.GetType("ChinaClock.AgendaStore");
        store.GetMethod("Reload").Invoke(null, null);
        Type type = app.GetType("ChinaClock.ClockForm", true);
        using (var clock = (Form)Activator.CreateInstance(type, false, -1, false, false, false, false, false, false, false))
        {
            clock.Show();
            Application.DoEvents();
            var widgets = (Form[])type.GetField("_widgets", fields).GetValue(clock);
            var card = widgets[0];
            var month = widgets[2];
            Type t = card.GetType();
            if (month.Width <= card.Width) throw new Exception("Large widget did not resize.");
            Snapshot(month, "widget-lunar");
            Snapshot(widgets[1], "widget-important");
            foreach (var w in new[] { widgets[0], widgets[1] })
            {
                w.ContextMenuStrip.Show(w, new Point(60, 30));
                Application.DoEvents();
                Snapshot(w.ContextMenuStrip, w == card ? "menu-today" : "menu-important");
                w.ContextMenuStrip.Close();
                Application.DoEvents();
            }
            t.GetMethod("ExpandToday", fields).Invoke(card, new object[] { true });
            if (card.Bounds.IntersectsWith(widgets[1].Bounds) || widgets[1].Bounds.IntersectsWith(month.Bounds))
                throw new Exception("Expanded cards overlap.");
            Snapshot(card, "widget-expanded");
            var menu = (ContextMenuStrip)t.GetField("_menu", fields).GetValue(month);
            string closeReason = "";
            menu.Closed += delegate(object sender, ToolStripDropDownClosedEventArgs e) { closeReason = e.CloseReason.ToString(); };
            menu.Show(month, new Point(10, 50));
            if (!menu.Visible || menu.Items.Count < 8) throw new Exception("Widget menu did not open. Items=" + menu.Items.Count + " visible=" + menu.Visible);
            Application.DoEvents();
            if (!menu.Visible) throw new Exception("Widget menu dismissed before input: " + closeReason);
            Snapshot(menu, "menu-month");
            foreach (ToolStripItem action in menu.Items)
                if (action.Text == "三日视图") { action.PerformClick(); break; }
            menu.Close();
            Application.DoEvents();
            if ((int)t.GetField("_view", fields).GetValue(month) != 3) throw new Exception("Calendar menu command ignored.");
            foreach (int view in new[] { 3, 7, 0 })
            {
                t.GetMethod("SetView", fields).Invoke(month, new object[] { view });
                Application.DoEvents();
                if (view == 0) continue;
                if ((int)t.GetField("_view", fields).GetValue(month) != view) throw new Exception("View selection failed.");
                Snapshot(month, "widget-view-" + view);
            }
            var style = app.GetType("ChinaClock.WidgetStyleDialog");
            using (var dialog = (Form)Activator.CreateInstance(style, fields, null, new[] { Enum.ToObject(app.GetType("ChinaClock.WidgetKind"), 2) }, null))
            {
                dialog.Show();
                Application.DoEvents();
                Snapshot(dialog, "widget-style");
                dialog.Close();
            }
            var pin = type.GetMethod("PinAgenda", shared);
            object item = store.GetMethod("ParseLine", shared).Invoke(null, new object[] { once });
            pin.Invoke(null, new[] { item });
            var target = t.GetField("_target", fields).GetValue(widgets[1]);
            if (target == null || (string)target.GetType().GetField("Title", fields).GetValue(target) != "例会" ||
                File.ReadAllText(settings).Contains("例会")) throw new Exception("Pin failed or leaked an agenda title.");
            var pinnedMenu = widgets[1].ContextMenuStrip;
            pinnedMenu.Show(widgets[1], new Point(6, 4));
            Application.DoEvents();
            Snapshot(pinnedMenu, "menu-pinned");
            if (!pinnedMenu.Visible || pinnedMenu.Items[3].Text != "取消固定")
                throw new Exception("Missing pinned countdown commands.");
            pinnedMenu.Close();
            Application.DoEvents();
            pin.Invoke(null, new[] { item });
            // E2: 月历右键的「取消桌面倒数」与卡片菜单的「取消固定」一致：保留倒数日卡片，回到节日模式。
            var widgetOptions = app.GetType("ChinaClock.Settings").GetField("Widgets", shared).GetValue(null);
            bool countdownOn = ((bool[])widgetOptions.GetType().GetField("Enabled", fields).GetValue(widgetOptions))[1];
            Form countdown = widgets[1];
            object fallback = countdown == null ? null : t.GetField("_target", fields).GetValue(countdown);
            if (!countdownOn || countdown == null || countdown.IsDisposed || fallback == null ||
                (string)fallback.GetType().GetField("Title", fields).GetValue(fallback) == "例会" ||
                !File.ReadAllText(settings).Contains("WidgetCountdown=True") ||
                !File.ReadAllText(agenda).Contains(once))
                throw new Exception("Unpin should keep the countdown card and fall back to festivals.");
            pin.Invoke(null, new[] { item });
            var work = Screen.PrimaryScreen.WorkingArea;
            type.GetMethod("MakeColumn", fields).Invoke(clock, new object[] { card });
            type.GetMethod("BeginWidgetDrag", fields).Invoke(clock, new object[] { card, true });
            type.GetMethod("MoveWidget", fields).Invoke(clock, new object[] { card, new Point(work.Left + 12, work.Top + 12), work, 8, true });
            type.GetMethod("FinishWidgetDrag", fields).Invoke(clock, new object[] { card, true });
            // 短屏放不下整列时月历卡按设计折到相邻列，最左的卡不再是被拖的卡。改为断言整组的联合区域。
            Rectangle union = Rectangle.Union(Rectangle.Union(card.Bounds, widgets[1].Bounds), month.Bounds);
            if (union.Left > work.Left + 15 || card.Bounds.IntersectsWith(widgets[1].Bounds) ||
                card.Bounds.IntersectsWith(month.Bounds) || widgets[1].Bounds.IntersectsWith(month.Bounds))
                throw new Exception("Column move failed.");
            month.WindowState = FormWindowState.Minimized;
            t.GetMethod("CheckVisibility", fields).Invoke(month, new object[] { false, Point.Empty });
            Application.DoEvents();
            if (month.WindowState == FormWindowState.Minimized) throw new Exception("Minimized widget not restored.");
            DateTime chosen = day.AddDays(9);
            type.GetMethod("QuickEntryOn", fields).Invoke(clock, new object[] { chosen });
            Application.DoEvents();
            var editor = (Form)type.GetField("_quickEntry", fields).GetValue(clock);
            var edit = editor.GetType();
            ((TextBox)edit.GetField("_box", fields).GetValue(editor)).Text = "上午9点站会";
            ((ComboBox)edit.GetField("_repeat", fields).GetValue(editor)).SelectedIndex = 3;
            ((ComboBox)edit.GetField("_lead", fields).GetValue(editor)).SelectedIndex = 4;
            var choices = new[] { "_repeat", "_lead", "_recognize" }.Select(n => (Control)edit.GetField(n, fields).GetValue(editor));
            if (choices.Select(c => c.Top + c.Height / 2).Distinct().Count() != 1)
                throw new Exception("Quick entry choices and time recognition are not aligned.");
            Snapshot(editor, "widget-entry-rules");
            edit.GetMethod("Save", fields).Invoke(editor, null);
            if (!File.ReadAllText(agenda).Contains("分钟 15 工作日 " + chosen.ToString("yyyy-MM-dd") + "|09:00 站会"))
                throw new Exception("Selected date or options not saved.");
            clock.Close();
        }
        Console.WriteLine("PASS widget views, style, pinned event, grouping, minimize/restore, date quick entry and repeat rules.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckWidgetMenu(Assembly app, string data)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = app.GetType("ChinaClock.ClockForm");
        string settings = Path.Combine(data, "settings.ini");
        foreach (int theme in new[] { 1, 2 })
        {
            File.WriteAllText(settings, "HotkeyEnabled=False\nAutoFetchHolidays=False\nWidgetMonth=True\n"+
                "WidgetMonthStyle=False,False,False,False,100,115,100,15\nWidgetMonthDimensions=545,549\n"+
                "WidgetView=" + (theme == 1 ? "0" : "3") + "\nAccent=#D97941\nThemeMode=" + theme + "\n");
            using (var clock = (Form)Activator.CreateInstance(type, false, -1, false, false, false, false, false, false, false))
            {
                clock.Show();
                Application.DoEvents();
                var card = ((Form[])type.GetField("_widgets", fields).GetValue(clock))[2];
                var menu = card.ContextMenuStrip;
                var t = card.GetType();
                DateTime first = new DateTime(2026, 12, 1);
                t.GetField("_month", fields).SetValue(card, first);
                t.GetField("_period", fields).SetValue(card, first.AddDays(9));
                t.GetMethod("RefreshMonth", fields).Invoke(card, null);
                Rectangle row = (Rectangle)t.GetMethod("Cell", fields).Invoke(card, new object[] { 10 });
                var point = theme == 1 ? new Point(row.Left + row.Width / 2, row.Top + row.Height / 2)
                    : new Point(card.Width / 2, card.Height / 3);
                t.GetMethod("OnMouseDown", fields).Invoke(card,
                    new object[] { new MouseEventArgs(MouseButtons.Right, 1, point.X, point.Y, 0) });
                var work = Screen.FromControl(card).WorkingArea;
                menu.Show(card, card.PointToClient(new Point(work.Right - 1, work.Bottom - 1)));
                Application.DoEvents();
                if (!menu.Visible || !HasCorners(menu) || !work.Contains(menu.Bounds))
                    throw new Exception("Widget menu is offscreen. " + menu.Bounds + " " + work);
                for (int i = 0; i < menu.Items.Count; i++)
                {
                    var r = menu.Items[i].Bounds;
                    if (!menu.ClientRectangle.Contains(r) || r.Height < 28 || r.Width < 45)
                        throw new Exception("Invalid widget menu hit target. " + i + " " + r);
                    for (int j = 0; j < i; j++)
                        if (r.IntersectsWith(menu.Items[j].Bounds)) throw new Exception("Widget commands overlap.");
                }
                if (menu.Items[1].Bounds.Top != menu.Items[3].Bounds.Top || !((ToolStripMenuItem)menu.Items[theme]).Checked ||
                    !menu.Items[0].AccessibleName.Contains("12月10日") || !menu.Items[5].AccessibleName.Contains("115%"))
                    throw new Exception("Incorrect view, selected date or reset size: " + menu.Items[0].AccessibleName);
                Snapshot(menu, theme == 1 ? "menu-light" : "menu-dark");
                menu.Items[1].Select();
                menu.GetType().GetMethod("ProcessDialogKey", fields).Invoke(menu, new object[] { Keys.Right });
                if (!menu.Items[2].Selected) throw new Exception("Arrow key failed to move across views.");
                menu.Items[0].PerformClick();
                menu.Close();
                Application.DoEvents();
                var editor = (Form)type.GetField("_quickEntry", fields).GetValue(clock);
                if (editor == null || (DateTime)editor.GetType().GetField("_day", fields).GetValue(editor) != first.AddDays(9))
                    throw new Exception("New agenda did not use the right-clicked day.");
                editor.Close();
                // E4: 菜单打开期间推迟重排，菜单关闭后补做。
                var widgetOptions = app.GetType("ChinaClock.Settings").GetField("Widgets", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                var locations = (Point?[])widgetOptions.GetType().GetField("Locations", fields).GetValue(widgetOptions);
                menu.Show(card, new Point(5, 4));
                Application.DoEvents();
                if (!menu.Visible) throw new Exception("Menu did not stay open for the layout deferral.");
                Point steady = card.Location, relocation = new Point(work.Left + 60, work.Top + 60);
                locations[2] = relocation;
                type.GetMethod("LayoutWidgets", fields).Invoke(clock, null);
                Application.DoEvents();
                if (card.Location != steady) throw new Exception("Layout moved a card while its menu was open.");
                menu.Close();
                Application.DoEvents();
                if (card.Location != relocation) throw new Exception("Deferred layout did not run after the menu closed.");
                locations[2] = null;
                menu.Show(card, new Point(5, 4));
                Application.DoEvents();
                menu.Items[5].PerformClick();
                menu.Close();
                Application.DoEvents();
                if (File.ReadAllText(settings).Contains("WidgetMonthDimensions="))
                    throw new Exception("Reset size from menu failed.");
                clock.Close();
            }
        }
        Console.WriteLine("PASS themed widget menus, edges, view selection, keyboard, right-click date and preset reset.");
    }

    private static void CardMouse(Form card, string action, Point at)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var input = new MouseEventArgs(MouseButtons.Left, 1, at.X, at.Y, 0);
        card.GetType().GetMethod("OnMouse" + action, fields).Invoke(card, new object[] { input });
    }

    private static void DragBorder(Form card, Point from, int dx, int dy, bool cancel)
    {
        Point end = card.PointToScreen(new Point(from.X + dx, from.Y + dy));
        CardMouse(card, "Down", from);
        CardMouse(card, "Move", card.PointToClient(end));
        if (cancel) card.Capture = false;
        else CardMouse(card, "Up", card.PointToClient(end));
        Application.DoEvents();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckWidgetResizing(Assembly app, string data)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        string settings = Path.Combine(data, "settings.ini");
        File.WriteAllText(settings, "HotkeyEnabled=False\nAutoFetchHolidays=False\nWidgetToday=True\nWidgetMonth=True\n" +
            "WidgetCountdown=True\nWidgetMonthStyle=False,False,False,False,100,115,100,15\n" +
            "WidgetTodayPosition=80,90\nWidgetCountdownPosition=80,300\nWidgetMonthPosition=410,80\nThemeMode=1\n");
        Type type = app.GetType("ChinaClock.ClockForm", true);
        using (var clock = (Form)Activator.CreateInstance(type, false, -1, false, false, false, false, false, false, false))
        {
            clock.Show();
            Application.DoEvents();
            var cards = (Form[])type.GetField("_widgets", fields).GetValue(clock);
            Form month = cards[2], today = cards[0], countdown = cards[1];
            var t = month.GetType();
            var home = month.Bounds;
            CardMouse(month, "Move", new Point(2, month.Height / 2));
            if (month.Cursor != Cursors.SizeWE) throw new Exception("Missing resize cursor.");
            DragBorder(month, new Point(2, month.Height / 2), -48, 10, true);
            if (month.Bounds != home || File.ReadAllText(settings).Contains("WidgetMonthDimensions="))
                throw new Exception("Capture loss should cancel resizing.");
            DragBorder(month, new Point(5, 5), -68, -33, false);
            // 手动尺寸按整 DIP 保存。150% 这类非整数缩放下，松手后对侧边缘最多偏移一个设备像素。
            float dpi = (float)t.GetField("_dpi", fields).GetValue(month);
            int slack = dpi == 1f ? 0 : (int)Math.Floor(dpi / 2 + 0.5);
            if (Math.Abs(month.Right - home.Right) > slack || Math.Abs(month.Bottom - home.Bottom) > slack ||
                month.Width < home.Width + 66 - slack || month.Height < home.Height + 31 - slack ||
                !File.ReadAllText(settings).Contains("WidgetMonthDimensions="))
                throw new Exception("Top-left resize failed: " + home + " -> " + month.Bounds);
            Size manual = month.Size;
            Snapshot(month, "month-resized");
            var popup = month.ContextMenuStrip;
            popup.Show(month, new Point(40, 50));
            Application.DoEvents();
            Snapshot(popup, "menu-resized");
            popup.Close();
            Application.DoEvents();
            DateTime first = (DateTime)t.GetField("_month", fields).GetValue(month);
            int offset = ((int)first.DayOfWeek + 6) % 7;
            for (int i = 0; i < DateTime.DaysInMonth(first.Year, first.Month); i++)
            {
                Rectangle cell = (Rectangle)t.GetMethod("Cell", fields).Invoke(month, new object[] { offset + i });
                Point center = new Point(cell.Left + cell.Width / 2, cell.Top + cell.Height / 2);
                DateTime date = (DateTime)t.GetMethod("HitDay", fields).Invoke(month, new object[] { center });
                if (date != first.AddDays(i) || !month.ClientRectangle.Contains(cell))
                    throw new Exception("Hit testing diverged from calendar layout.");
            }
            var beforeToday = today.Size;
            DragBorder(today, new Point(today.Width - 2, today.Height / 2), 84, 24, false);
            // 单轴拉伸同理，另一轴只允许同样的取整误差。
            if (Math.Abs(today.Height - beforeToday.Height) > slack || today.Width <= beforeToday.Width)
                throw new Exception("Horizontal-only resize failed.");
            Snapshot(today, "today-wide");
            var beforeCountdown = countdown.Size;
            DragBorder(countdown, new Point(countdown.Width / 2, countdown.Height - 2), 45, 34, false);
            if (Math.Abs(countdown.Width - beforeCountdown.Width) > slack || countdown.Height <= beforeCountdown.Height)
                throw new Exception("Vertical-only resize failed.");
            Snapshot(countdown, "countdown-tall");
            var saved = month.Bounds;
            var style = app.GetType("ChinaClock.WidgetStyleDialog");
            using (var dialog = (Form)Activator.CreateInstance(style, fields, null, new[] { Enum.ToObject(app.GetType("ChinaClock.WidgetKind"), 2) }, null))
            {
                dialog.Show();
                Application.DoEvents();
                var sizes = (ComboBox)style.GetField("_size", fields).GetValue(dialog);
                if (sizes.SelectedIndex != 4 || !sizes.Text.Contains("自定义"))
                    throw new Exception("Resized card should display custom dimensions.");
                Snapshot(dialog, "card-custom-size");
                dialog.Close();
            }
            app.GetType("ChinaClock.Settings").GetMethod("Load", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Invoke(null, null);
            type.GetMethod("SyncWidgets", fields).Invoke(clock, null);
            if (month.Bounds != saved) throw new Exception("Saved size did not survive settings reload.");
            foreach (int view in new[] { 3, 7, 0 })
            {
                t.GetMethod("SetView", fields).Invoke(month, new object[] { view });
                if (month.Size != manual) throw new Exception("Changing calendar view lost custom size.");
                if (view == 3) Snapshot(month, "schedule-resized");
            }
            t.GetMethod("ResetCardSize", fields).Invoke(month, null);
            if (month.Size != home.Size || File.ReadAllText(settings).Contains("WidgetMonthDimensions="))
                throw new Exception("Restoring the preset did not recover the original scale.");
            type.GetMethod("MakeColumn", fields).Invoke(clock, new object[] { today });
            var before = countdown.Bounds;
            DragBorder(countdown, new Point(countdown.Width - 5, countdown.Height - 5), 34, 16, false);
            if (countdown.Width <= before.Width || countdown.Height <= before.Height ||
                countdown.Bounds.IntersectsWith(today.Bounds) || countdown.Bounds.IntersectsWith(month.Bounds)
                || !File.ReadAllText(settings).Contains("WidgetColumn=012"))
                throw new Exception("Resize broke the snapped column.");
            clock.Close();
        }
        Console.WriteLine("PASS desktop widget resizing, hit testing, capture, reload, preset reset and column layout.");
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
