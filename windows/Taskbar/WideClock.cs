using System;
using System.Drawing;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed partial class ClockForm
    {
        // Win11 把任务栏内容绘制在同一个 XAML 子窗中。只缩短这个子窗，
        // 保持 Shell_TrayWnd、工作区和通知区锚点不变，给覆盖窗留出独占空间。
        private const string BridgeClass = "Windows.UI.Composition.DesktopWindowContentBridge";
        private IntPtr _wideBridge, _wideTray;
        private int _wideShift, _wideGeneration;
        private Size _wideOriginal;
        private bool _wideFailed, _wideSuspended;
        private DateTime _wideChangedAt;
        internal bool WideClockUnavailable { get { return Settings.WideClock && (_wideFailed || DateTime.UtcNow < _wideGuardRetryAt); } }

        private static int WideTextWidth(string text, int pixels)
        {
            if (text.Length == 0) return 0;
            // 秒数变化不应导致任务栏跟着左右移动。
            char[] sample = text.ToCharArray();
            for (int i = 0; i < sample.Length; i++)
                if (sample[i] >= '0' && sample[i] <= '9') sample[i] = '8';
            using (var font = ClockTemplate.CreateFont(pixels))
                return TextRenderer.MeasureText(new string(sample), font).Width;
        }

        private int WideDesiredWidth(int h)
        {
            if (Settings.ClockWidth > 0) return Settings.ClockWidth;
            int time = Settings.ClockTimePixels > 0 ? Settings.ClockTimePixels : Math.Max(10, (int)Math.Round(h * .30));
            int date = Settings.ClockDatePixels > 0 ? Settings.ClockDatePixels :
                Math.Max(8, (int)Math.Round(h * (Settings.CompactClock ? .26 : .22)));
            int width = WideTextWidth(_timeText, time);
            string bottom = _dateText;
            if (Settings.CompactClock && _tzText.Length > 0 && bottom.Length > 0) bottom += "  " + _tzText;
            width = Math.Max(width, WideTextWidth(bottom, date));
            if (!Settings.CompactClock) width = Math.Max(width, WideTextWidth(_tzText, Math.Max(7, (int)Math.Round(h * .17))));
            return Math.Max(168, (width + 16 + 7) / 8 * 8);
        }

        private static bool BridgeMatches(IntPtr bridge, Rectangle tray, int shift)
        {
            RECT b;
            return bridge != IntPtr.Zero && GetWindowRect(bridge, out b) &&
                b.Left == tray.Left && b.Top == tray.Top && b.Bottom == tray.Bottom && b.Right == tray.Right - shift;
        }

        private static bool SetBridgeWidth(IntPtr bridge, Size size, int shift)
        {
            const int flags = SWP_NOMOVE | 0x0004 | SWP_NOACTIVATE; // SWP_NOZORDER
            return SetWindowPos(bridge, IntPtr.Zero, 0, 0, size.Width - shift, size.Height, flags);
        }

        internal void RestoreWideClock()
        {
            if (_wideBridge == IntPtr.Zero) { StopWideGuard(); return; }
            RestoreReservation(_wideBridge, WideOwner);
            // If Explorer refused the restore, keep the helper armed for process exit.
            if (GetProp(_wideBridge, OwnerKey) == WideOwner) return;
            StopWideGuard();
            _wideBridge = _wideTray = IntPtr.Zero;
            _wideShift = 0;
            _wideGeneration++;
            _lastProbeAt = DateTime.MinValue;
            _lastFitSig = "";
        }

        private Rectangle FailWideClock(Rectangle original)
        {
            _wideFailed = true;
            RestoreWideClock();
            return original;
        }

        private Rectangle WideClockRect(Rectangle r)
        {
            if (!Settings.WideClock || !_keepTopRunning || _wideSuspended || _nativeRect.IsEmpty ||
                TaskbarLayout.PretendDock.HasValue || _trayHwnd == IntPtr.Zero)
            {
                RestoreWideClock();
                _wideFailed = false;
                return r;
            }
            if (TaskbarLayout.Win10StyleTaskbar || _dock == DockEdge.Left || _dock == DockEdge.Right ||
                _trayRect.Width != Screen.PrimaryScreen.Bounds.Width || _trayRect.Right != _notifyRect.Right)
                _wideFailed = true;
            if (_wideFailed) return FailWideClock(r);

            int h = Math.Min(r.Height + 4, _trayRect.Height - 2);
            int desired = Math.Min(Math.Min(320, _trayRect.Width / 4), WideDesiredWidth(h));
            int shift = desired - (_trayRect.Right - r.Left + 4);
            if (shift <= 0) { RestoreWideClock(); return r; }
            IntPtr bridge = FindWindowEx(_trayHwnd, IntPtr.Zero, BridgeClass, null);
            bool ours = bridge != IntPtr.Zero && bridge == _wideBridge && _wideTray == _trayHwnd &&
                _wideOriginal == _trayRect.Size && BridgeMatches(bridge, _trayRect, _wideShift);
            if (!ours)
            {
                RestoreWideClock();
                if (!BridgeMatches(bridge, _trayRect, 0)) return FailWideClock(r);
            }
            if (!EnsureWideGuard())
            {
                // A temporary helper failure should not disable wide mode until recalibration.
                RestoreWideClock();
                return r;
            }
            if (!ours || shift != _wideShift)
            {
                if ((ours && !SetProp(bridge, PreviousKey, new IntPtr(_wideShift))) ||
                    !MarkReservation(bridge, _trayRect.Width, shift))
                    return FailWideClock(r);
                if (!SetBridgeWidth(bridge, _trayRect.Size, shift))
                {
                    if (ours) MarkReservation(bridge, _trayRect.Width, _wideShift);
                    else RestoreReservation(bridge, WideOwner);
                    return FailWideClock(r);
                }
                _wideBridge = bridge;
                _wideTray = _trayHwnd;
                _wideOriginal = _trayRect.Size;
                _wideShift = shift;
                if (ours) RemoveProp(bridge, PreviousKey);
                _wideGeneration++;
                _wideChangedAt = DateTime.UtcNow;
                _lastProbeAt = DateTime.MinValue;
                if (!BridgeMatches(bridge, _trayRect, shift)) return FailWideClock(r);
            }
            return Rectangle.FromLTRB(r.Left - shift, r.Top, r.Right, r.Bottom);
        }

        private void AcceptWideProbe(ProbeResult pr, int generation)
        {
            // UIA 返回的是已左移的位置。缓存始终使用未移动的原生坐标，避免重复校准累加。
            if (generation != _wideGeneration) { _lastProbeAt = DateTime.MinValue; return; }
            if (_wideShift > 0)
            {
                if (pr.Tray.Size != _wideOriginal || !BridgeMatches(_wideBridge, pr.Tray, _wideShift))
                {
                    _lastProbeAt = DateTime.MinValue;
                    FitToNativeClock(Rectangle.Empty);
                    return;
                }
                pr.Rect.Offset(_wideShift, 0);
                if (pr.FromWin32 || pr.Rect.Right > pr.Tray.Right)
                {
                    if ((DateTime.UtcNow - _wideChangedAt).TotalSeconds < 1) _lastProbeAt = DateTime.MinValue;
                    else { _wideFailed = true; FitToNativeClock(Rectangle.Empty); }
                    return;
                }
            }
            ApplyProbeResult(pr);
        }
    }
}
