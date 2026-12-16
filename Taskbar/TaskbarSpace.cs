using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Automation;
using Microsoft.Win32;

namespace ChinaClock
{
    // Windows 会收紧托盘。只采用 UIA 实测的空白，坐标相对任务栏，随父窗口移动。
    internal static class TaskbarSpace
    {
        internal static bool ShouldMeasureTaskbarSpace(bool systemClockHidden, bool embedInTaskbar)
        {
            return systemClockHidden && embedInTaskbar;
        }

        internal static int ExtendAppsEndFromContainer(string className, Rectangle bounds, Rectangle tray, int appsEnd)
        {
            if ((className != "MSTaskSwWClass" && className != "MSTaskListWClass")
                || !tray.IntersectsWith(bounds)) return appsEnd;
            return Math.Max(appsEnd, Math.Min(bounds.Right, tray.Right));
        }

        internal static bool SystemClockHidden()
        {
            try
            {
                const string explorer = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\";
                return Equals(Registry.GetValue(explorer + @"Policies\Explorer", "HideClock", null), 1)
                    || (!TaskbarLayout.Win10StyleTaskbar
                        && Equals(Registry.GetValue(explorer + @"Explorer\Advanced", "ShowSystrayDateTimeValueName", null), 0));
            }
            catch (System.Security.SecurityException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (System.IO.IOException) { return false; }
        }

        // 仅后台调用。批量读取一次，减少跨进程调用，也避免将刻豆自己的子窗口当成障碍。
        internal static Rectangle Measure(IntPtr taskbar, Rectangle tray, Rectangle notify, int ownProcess)
        {
            if (tray.Width <= tray.Height || tray.Height < 20) return Rectangle.Empty;
            try
            {
                AutomationElement root = AutomationElement.FromHandle(taskbar);
                if (root == null) return Rectangle.Empty;
                var request = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
                request.Add(AutomationElement.ProcessIdProperty);
                request.Add(AutomationElement.ClassNameProperty);
                request.Add(AutomationElement.ControlTypeProperty);
                request.Add(AutomationElement.NameProperty);
                request.Add(AutomationElement.BoundingRectangleProperty);
                AutomationElementCollection elements;
                using (request.Activate())
                    elements = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);

                var occupied = new List<Rectangle>();
                int appsEnd = tray.Left, iconsStart = tray.Right;
                if (!notify.IsEmpty && tray.IntersectsWith(notify)) iconsStart = notify.Left;
                bool trayButtons = false;
                foreach (AutomationElement element in elements)
                {
                    var info = element.Cached;
                    if (info.ProcessId == ownProcess) continue;
                    var bounds = info.BoundingRectangle;
                    if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) continue;
                    Rectangle rect = Rectangle.FromLTRB((int)Math.Floor(bounds.Left), (int)Math.Floor(bounds.Top),
                        (int)Math.Ceiling(bounds.Right), (int)Math.Ceiling(bounds.Bottom));
                    if (!tray.IntersectsWith(rect)) continue;
                    string cls = info.ClassName ?? "";
                    if (cls == "MSTaskSwWClass" || cls == "MSTaskListWClass")
                    {
                        appsEnd = ExtendAppsEndFromContainer(cls, rect, tray, appsEnd);
                        continue;
                    }
                    // 已知的布局容器横跨多个按钮。未知控件一律占位（含第三方任务栏组件）。
                    if (cls == "Windows.UI.Input.InputSite.WindowClass" || cls == "Taskbar.TaskbarFrameAutomationPeer"
                        || cls == "TrayNotifyWnd" || cls == "ReBarWindow32") continue;
                    if (cls == "TrayClockWClass" || (rect.Right > tray.Right - 320
                        && ClockForm.TimeNameRx.IsMatch(info.Name ?? ""))) return Rectangle.Empty;
                    if (cls == "SystemTray.ShowDesktopButton") continue;
                    occupied.Add(rect);
                    if (cls.StartsWith("SystemTray.", StringComparison.Ordinal))
                    {
                        iconsStart = Math.Min(iconsStart, rect.Left);
                        trayButtons = true;
                    }
                    else if (cls == "Taskbar.TaskListButtonAutomationPeer" || cls == "ToggleButton"
                        || cls == "TaskListButton" || (info.ControlType == ControlType.Button
                            && rect.Right <= iconsStart && rect.Left < tray.Left + tray.Width / 2))
                        appsEnd = Math.Max(appsEnd, rect.Right);
                }
                // 经典托盘通常没有 XAML 子按钮，整块保护。
                if (!trayButtons && !notify.IsEmpty) occupied.Add(notify);
                return FindGap(tray, appsEnd, iconsStart, occupied);
            }
            catch (ElementNotAvailableException) { return Rectangle.Empty; }
            catch (InvalidOperationException) { return Rectangle.Empty; }
            catch (System.Runtime.InteropServices.COMException) { return Rectangle.Empty; }
            catch (ArgumentException) { return Rectangle.Empty; }
        }

        internal static Rectangle FindGap(Rectangle tray, int appsEnd, int iconsStart, List<Rectangle> occupied)
        {
            if (tray.Width <= tray.Height || tray.Height < 20 || appsEnd <= tray.Left
                || iconsStart >= tray.Right || appsEnd > iconsStart || occupied.Count == 0) return Rectangle.Empty;
            int margin = Math.Max(4, tray.Height / 10);
            int minimum = Math.Max(72, tray.Height * 2);
            // 为“显示桌面”保留边缘。先找最右侧的空位，再从托盘向左找连续空白。
            int end = tray.Right - Math.Max(16, tray.Height / 3);
            int lastIcon = iconsStart;
            foreach (Rectangle rect in occupied) lastIcon = Math.Max(lastIcon, rect.Right);
            int start = lastIcon + margin;
            if (end - start < minimum)
            {
                end = iconsStart - margin;
                occupied.Sort((a, b) => b.Right.CompareTo(a.Right));
                start = appsEnd + margin;
                foreach (Rectangle rect in occupied)
                {
                    if (rect.Left >= end) continue;
                    if (end - Math.Max(start, rect.Right + margin) >= minimum)
                    {
                        start = Math.Max(start, rect.Right + margin);
                        break;
                    }
                    end = rect.Left - margin;
                }
            }
            if (end - start < minimum) return Rectangle.Empty;
            return new Rectangle(start - tray.Left, 2, end - start, tray.Height - 4);
        }

        internal static Rectangle Fit(Rectangle gap, int width)
        {
            if (gap.IsEmpty) return gap;
            int w = Math.Min(gap.Width, width);
            return new Rectangle(gap.Right - w, gap.Top, w, gap.Height);
        }
    }
}
