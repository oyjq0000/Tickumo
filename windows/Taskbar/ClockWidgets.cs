using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed partial class ClockForm
    {
        private const int PeekHotkeyId = 0xB00D, QuickHotkeyId = 0xB00E;
        private readonly DesktopWidgetForm[] _widgets = new DesktopWidgetForm[3];
        private Timer _widgetTimer;
        private bool _peeking;
        private IntPtr _peekForeground;
        private AgendaEditor _quickEntry;
        private long _widgetMinute, _widgetRevision;
        private CalendarData.DayInfo _widgetDay;
        internal bool PeekUnavailable { get; private set; }
        internal bool QuickUnavailable { get; private set; }

        private bool BindShortcut(int id, string key)
        {
            return key == "" || (WidgetSettings.IsKey(key) && RegisterHotKey(Handle, id, 0x4003, key[0]));
        }

        internal void SyncWidgets()
        {
            if (_openQuotaDemo || !IsHandleCreated || IsDisposed || Disposing) return;
            WidgetSettings options = Settings.Widgets;
            UnregisterHotKey(Handle, PeekHotkeyId);
            UnregisterHotKey(Handle, QuickHotkeyId);
            PeekUnavailable = options.Any && !BindShortcut(PeekHotkeyId, options.PeekKey);
            QuickUnavailable = !BindShortcut(QuickHotkeyId, options.QuickKey);
            EndWidgetPeek();
            for (int i = 0; i < _widgets.Length; i++)
            {
                if (!options.Enabled[i])
                {
                    if (_widgets[i] != null) _widgets[i].Dispose();
                    _widgets[i] = null;
                    continue;
                }
                if (_widgets[i] == null || _widgets[i].IsDisposed)
                    _widgets[i] = new DesktopWidgetForm(this, (WidgetKind)i);
                _widgets[i].Configure();
            }
            if (!options.Any)
            {
                if (_widgetTimer != null) _widgetTimer.Dispose();
                _widgetTimer = null;
                return;
            }
            if (_widgetTimer == null)
            {
                _widgetTimer = new Timer { Interval = 250 };
                _widgetTimer.Tick += delegate { PollWidgets(); };
                _widgetTimer.Start();
            }
            UpdateWidgetData();
            PollWidgets();
        }

        internal void UpdateWidgetData()
        {
            if (_widgetTimer == null) return;
            DateTime utc = DateTime.UtcNow;
            DateTime today = MainClock.ConvertFromUtc(utc).Date;
            _widgetMinute = utc.Ticks / TimeSpan.TicksPerMinute;
            _widgetRevision = AgendaStore.Revision;
            _widgetDay = CalendarData.Get(today);
            foreach (var widget in _widgets)
            {
                if (widget == null || widget.IsDisposed) continue;
                widget.RefreshData(utc);
            }
            LayoutWidgets();
        }

        private void PollWidgets()
        {
            IntPtr foreground = GetForegroundWindow();
            Point cursor = Cursor.Position;
            bool desktop = WatchWidgetScreens(foreground);
            if (_peeking)
            {
                bool outside = true;
                foreach (var widget in _widgets)
                    if (widget != null && (widget.Bounds.Contains(cursor) || widget.Capture || widget.MenuVisible)) outside = false;
                if ((foreground != _peekForeground && !_widgets.Any(c => c != null && c.MenuVisible)) || GetAsyncKeyState(0x1B) < 0 ||
                    (outside && (GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0)))
                    EndWidgetPeek();
            }
            DateTime utc = DateTime.UtcNow;
            if (_widgetMinute != utc.Ticks / TimeSpan.TicksPerMinute || _widgetRevision != AgendaStore.Revision ||
                !ReferenceEquals(_widgetDay, CalendarData.Get(MainClock.ConvertFromUtc(utc).Date)))
                UpdateWidgetData();
            foreach (var widget in _widgets)
            {
                if (widget == null || widget.IsDisposed) continue;
                widget.CheckVisibility(!desktop && IsFullscreenOnWindowScreen(widget.Handle, foreground), cursor);
            }
        }

        private void ToggleWidgetPeek()
        {
            if (_widgetTimer == null) return;
            if (_peeking) { EndWidgetPeek(); return; }
            _peekForeground = GetForegroundWindow();
            _peeking = true;
            _widgetTimer.Interval = 45;
            foreach (var widget in _widgets) if (widget != null) widget.SetPeek(true);
        }

        private void EndWidgetPeek()
        {
            if (!_peeking) return;
            _peeking = false;
            if (_widgetTimer != null) _widgetTimer.Interval = 250;
            // 逆序恢复，先放回后提升的窗口，避免它们仍置顶时阻断前一个窗口的层级恢复。
            for (int i = _widgets.Length - 1; i >= 0; i--)
                if (_widgets[i] != null) _widgets[i].SetPeek(false);
        }

        internal void WidgetItem(AgendaItem item)
        {
            EndWidgetPeek();
            if (_settings != null && !_settings.IsDisposed && !_settings.Enabled) { RaiseSettings(); return; }
            OpenPanel();
            _panel.SelectDate(item.Date);
            _panel.LocateItem(item);
        }

        internal void WidgetDay(DateTime day)
        {
            EndWidgetPeek();
            if (_settings != null && !_settings.IsDisposed && !_settings.Enabled) { RaiseSettings(); return; }
            OpenPanel();
            _panel.SelectDate(day);
            _panel.OpenCard(day);
        }

        internal void WidgetPreferences() { NavigateSettings(SettingsForm.DesktopPage); }

        internal void NavigateSettings(int page)
        {
            EndWidgetPeek();
            if (_settings == null || _settings.IsDisposed) ShowSettings(page);
            else
            {
                if (_settings.Enabled) _settings.OpenSettingsPage(page);
                RaiseSettings();
            }
        }

        // 悬浮窗右键菜单的「桌面伙伴设置 / 订阅额度设置」：回到桌面页，并直接弹出对应的设置弹窗。
        internal void OverlayPreferences(bool companion)
        {
            NavigateSettings(SettingsForm.DesktopPage);
            if (_settings == null || _settings.IsDisposed || !_settings.Enabled) return;
            if (companion) _settings.OpenCompanionDialog();
            else _settings.OpenQuotaDialog();
        }

        internal void PeekFromPanel() { ToggleWidgetPeek(); }

        internal void ArrangeWidgets()
        {
            var first = _widgets.FirstOrDefault(c => c != null);
            if (first != null) MakeColumn(first);
        }

        internal void DisableWidget(WidgetKind kind)
        {
            Settings.Widgets.Enabled[(int)kind] = false;
            Settings.Save();
            SyncWidgets();
            if (_settings != null && !_settings.IsDisposed) _settings.RefreshWidgetSettings();
        }

        internal void ShowQuickEntry() { QuickEntryOn(MainClock.Now.Date); }

        internal void QuickEntryOn(DateTime day)
        {
            EndWidgetPeek();
            if (_quickEntry != null && !_quickEntry.IsDisposed)
            {
                _quickEntry.Activate();
                return;
            }
            if (_settings != null && !_settings.IsDisposed && !_settings.Enabled) { RaiseSettings(); return; }
            // 独立快记使用空编辑基线，只追加，避免覆盖当天已有或并发新增的日程。
            _quickEntry = new AgendaEditor(null, day.Date, true);
            _quickEntry.FormClosed += delegate
            {
                _quickEntry = null;
                if (!Disposing && !IsDisposed) RefreshSubscriptions();
            };
            _quickEntry.Show();
            SetForegroundWindow(_quickEntry.Handle);
        }

        internal static string PinLabel(AgendaItem item)
        {
            var w = Settings.Widgets;
            return w.Enabled[1] && !w.ImportantList && w.Target == WidgetCountdown.Key(item)
                ? "取消桌面倒数" : "在桌面倒数";
        }

        internal static void PinAgenda(AgendaItem item)
        {
            var w = Settings.Widgets;
            string target = WidgetCountdown.Key(item);
            if (!AgendaStore.AllItems().Any(i => WidgetCountdown.Key(i) == target)) return;
            if (w.Enabled[1] && w.Target == target && !w.ImportantList)
            {
                // 与卡片菜单的「取消固定」一致：保留倒数日卡片，回到节日模式。
                w.Previous = w.Target;
                w.Target = "festival";
                w.ImportantList = false;
            }
            else
            {
                if (w.Target != target) w.Previous = w.Target;
                w.Target = target;
                w.ImportantList = false;
                w.Enabled[1] = true;
            }
            Settings.Save();
            var clock = Application.OpenForms.OfType<ClockForm>().FirstOrDefault();
            if (clock != null) clock.WidgetChanged();
        }

        internal void WidgetChanged()
        {
            SyncWidgets();
            if (_settings != null && !_settings.IsDisposed) _settings.RefreshWidgetSettings();
        }

        private void DisposeWidgets()
        {
            if (_widgetTimer != null) _widgetTimer.Dispose();
            _widgetTimer = null;
            if (IsHandleCreated)
            {
                UnregisterHotKey(Handle, PeekHotkeyId);
                UnregisterHotKey(Handle, QuickHotkeyId);
            }
            foreach (var widget in _widgets) if (widget != null) widget.Dispose();
            if (_quickEntry != null) _quickEntry.Dispose();
        }
    }
}
