using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ChinaClock
{
    internal sealed partial class ClockForm
    {
        // 仅在当前 Explorer 子窗上标记实际占用。子窗被重建时标记随之销毁。
        private const string OwnerKey = "Tickumo.WideClock.Owner";
        private const string SizeKey = "Tickumo.WideClock.Size";
        private const string PreviousKey = "Tickumo.WideClock.Previous";
        private static readonly IntPtr WideOwner = new IntPtr(CurrentPid());

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetProp(IntPtr hwnd, string name, IntPtr value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr RemoveProp(IntPtr hwnd, string name);

        private static int CurrentPid()
        {
            using (var process = Process.GetCurrentProcess()) return process.Id;
        }

        // 主程序和辅助程序同时被结束时，下次启动仍可清理已退出实例的占位。
        internal static void RecoverWideClock()
        {
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) return;
            IntPtr bridge = FindWindowEx(tray, IntPtr.Zero, BridgeClass, null);
            if (bridge == IntPtr.Zero) return;
            int pid = GetProp(bridge, OwnerKey).ToInt32();
            if (pid <= 0) return;
            try
            {
                using (var owner = Process.GetProcessById(pid))
                    if (!owner.HasExited) return;
            }
            catch (ArgumentException) { } // 进程已不存在
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { return; }
            RestoreReservation(bridge, new IntPtr(pid));
        }

        private static bool MarkReservation(IntPtr bridge, int width, int shift)
        {
            IntPtr owner = GetProp(bridge, OwnerKey);
            if (owner != IntPtr.Zero && owner != WideOwner) return false;
            if (!SetProp(bridge, OwnerKey, WideOwner)) return false;
            // 低 9 位记录预留量（上限 320 px），其余位记录原宽度。
            if (SetProp(bridge, SizeKey, new IntPtr((width << 9) | shift))) return true;
            if (owner == IntPtr.Zero) RemoveProp(bridge, OwnerKey);
            return false;
        }

        private static void RestoreReservation(IntPtr bridge, IntPtr owner)
        {
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero || bridge != FindWindowEx(tray, IntPtr.Zero, BridgeClass, null)) return;
            RestoreMarkedWidth(bridge, owner, TryTrayRect());
        }

        private static void RestoreMarkedWidth(IntPtr bridge, IntPtr owner, System.Drawing.Rectangle bounds)
        {
            if (owner == IntPtr.Zero || GetProp(bridge, OwnerKey) != owner) return;
            int packed = GetProp(bridge, SizeKey).ToInt32();
            int shift = packed & 511;
            if (!BridgeMatches(bridge, bounds, shift)) shift = GetProp(bridge, PreviousKey).ToInt32();
            if (shift > 0 && shift <= 320 && bounds.Width == (packed >> 9) &&
                BridgeMatches(bridge, bounds, shift))
            {
                // Explorer 可在 WM_WINDOWPOSCHANGING 中否决尺寸，SetWindowPos 仍返回成功。
                // 保留标记，让后续恢复或进程退出时的助手还能重试。
                if (!SetBridgeWidth(bridge, bounds.Size, 0) || !BridgeMatches(bridge, bounds, 0)) return;
            }
            if (GetProp(bridge, OwnerKey) != owner) return;
            RemoveProp(bridge, PreviousKey);
            RemoveProp(bridge, SizeKey);
            RemoveProp(bridge, OwnerKey);
        }
    }
}
