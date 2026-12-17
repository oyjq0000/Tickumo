param(
    [Parameter(Mandatory = $true)]
    [int]$AppId
)

$ErrorActionPreference = 'Stop'

$process = Get-Process -Id $AppId -ErrorAction Stop
if ($process.ProcessName -ne 'TaskbarChinaClock') {
    throw 'AppId must belong to TaskbarChinaClock.'
}

if (-not ('TickumoAutoHideProbe' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class TickumoAutoHideProbe {
    public static string Last;
    public static bool CursorCaptured;
    public struct Point { public int X, Y; }
    public struct Rect { public int Left, Top, Right, Bottom; }
    private delegate bool EnumProc(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder value, int size);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string className, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder value, int size);
    private static IntPtr Find(int appId, bool calendar) {
        IntPtr found = IntPtr.Zero;
        int screenWidth = GetSystemMetrics(0), screenHeight = GetSystemMetrics(1);
        EnumWindows(delegate(IntPtr hwnd, IntPtr data) {
            if (!IsWindowVisible(hwnd)) return true;
            int pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid != appId) return true;
            var name = new StringBuilder(128);
            GetClassName(hwnd, name, name.Capacity);
            if (!name.ToString().StartsWith("WindowsForms10.Window", StringComparison.Ordinal)) return true;
            if (calendar) {
                var title = new StringBuilder(128);
                GetWindowText(hwnd, title, title.Capacity);
                if (title.ToString().IndexOf("设置", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.ToString().IndexOf("settings", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            Rect rect;
            if (!GetWindowRect(hwnd, out rect)) return true;
            int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
            if (calendar) {
                if (width >= 300 && height >= 250 && rect.Left > screenWidth / 5 && rect.Top < screenHeight) found = hwnd;
            } else if (width >= 40 && width <= 220 && height >= 15 && height <= 100
                       && rect.Right > screenWidth - 220 && rect.Top < screenHeight
                       && rect.Bottom > screenHeight - 100) found = hwnd;
            return found == IntPtr.Zero;
        }, IntPtr.Zero);
        return found;
    }
    public static IntPtr Clock(int appId) { return Find(appId, false); }
    public static IntPtr Calendar(int appId) { return Find(appId, true); }
    public static bool HasCalendar(int appId) { return Calendar(appId) != IntPtr.Zero; }
    public static bool HasSettings(int appId) {
        bool found = false;
        EnumWindows(delegate(IntPtr hwnd, IntPtr data) {
            if (!IsWindowVisible(hwnd)) return true;
            int pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid != appId) return true;
            var title = new StringBuilder(128);
            GetWindowText(hwnd, title, title.Capacity);
            string value = title.ToString();
            if (value.IndexOf("设置", StringComparison.OrdinalIgnoreCase) >= 0
                || value.IndexOf("settings", StringComparison.OrdinalIgnoreCase) >= 0) found = true;
            return !found;
        }, IntPtr.Zero);
        return found;
    }
    public static int OwnerAt(int x, int y) {
        int pid;
        GetWindowThreadProcessId(WindowFromPoint(new Point { X = x, Y = y }), out pid);
        return pid;
    }
    public static bool RevealAndClick(int appId, out Point point) {
        CursorCaptured = false;
        if (!GetCursorPos(out point)) { Last = "desktop cursor unavailable (Win32 " + Marshal.GetLastWin32Error() + ")"; return false; }
        CursorCaptured = true;
        int x = GetSystemMetrics(0) - 40;
        int bottom = GetSystemMetrics(1) - 1;
        if (!SetCursorPos(GetSystemMetrics(0) / 2, GetSystemMetrics(1) / 2)) { Last = "desktop pointer movement unavailable (Win32 " + Marshal.GetLastWin32Error() + ")"; return false; }
        Thread.Sleep(900);
        int start = Math.Max(0, bottom - 180);
        for (int i = 0; i <= 18; i++) {
            if (!SetCursorPos(x, start + (bottom - start) * i / 18)) { Last = "desktop pointer movement unavailable (Win32 " + Marshal.GetLastWin32Error() + ")"; return false; }
            Thread.Sleep(12);
        }
        IntPtr clock = IntPtr.Zero;
        for (int i = 0; i < 80 && clock == IntPtr.Zero; i++) {
            Thread.Sleep(20);
            clock = Clock(appId);
        }
        Rect rect;
        if (clock == IntPtr.Zero) {
            Rect tray;
            GetWindowRect(FindWindow("Shell_TrayWnd", null), out tray);
            Point current; GetCursorPos(out current);
            Last = "clock did not become visible; tray=" + tray.Top + ", cursor=" + current.X + "," + current.Y;
            return false;
        }
        if (!GetWindowRect(clock, out rect)) { Last = "clock bounds unavailable"; return false; }
        int clickX = Math.Min(GetSystemMetrics(0) - 1, rect.Left + (rect.Right - rect.Left) / 2);
        int clickY = Math.Min(bottom, Math.Max(0, rect.Top + (rect.Bottom - rect.Top) / 2));
        int owner = OwnerAt(clickX, clickY);
        if (owner != appId) { Last = "click point belongs to process " + owner; return false; }
        SetCursorPos(clickX, clickY);
        mouse_event(2, 0, 0, 0, UIntPtr.Zero);
        mouse_event(4, 0, 0, 0, UIntPtr.Zero);
        for (int i = 0; i < 100 && !HasCalendar(appId); i++) Thread.Sleep(20);
        Last = HasCalendar(appId) ? "calendar opened" : "click did not produce calendar window";
        return HasCalendar(appId);
    }
}
'@
}

if ([TickumoAutoHideProbe]::HasCalendar($AppId)) {
    throw 'Close the existing Tickumo calendar before running this test.'
}
if ([TickumoAutoHideProbe]::HasSettings($AppId)) {
    throw 'Close the Tickumo settings window before running this test.'
}

$cursor = [TickumoAutoHideProbe+Point]::new()
$opened = $false
try {
    $opened = [TickumoAutoHideProbe]::RevealAndClick($AppId, [ref]$cursor)
    if (-not $opened) {
        throw ('The visible taskbar clock did not open the Tickumo calendar: ' + [TickumoAutoHideProbe]::Last)
    }
    Write-Output 'PASS: the taskbar revealed, the click landed on Tickumo, and its calendar opened.'
}
finally {
    $calendar = [TickumoAutoHideProbe]::Calendar($AppId)
    if ($calendar -ne [IntPtr]::Zero) {
        [void][TickumoAutoHideProbe]::PostMessage($calendar, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
        for ($attempt = 0; $attempt -lt 40 -and [TickumoAutoHideProbe]::HasCalendar($AppId); $attempt++) {
            Start-Sleep -Milliseconds 50
        }
    }
    if ([TickumoAutoHideProbe]::CursorCaptured) { [void][TickumoAutoHideProbe]::SetCursorPos($cursor.X, $cursor.Y) }
    Start-Sleep -Milliseconds 700
}
