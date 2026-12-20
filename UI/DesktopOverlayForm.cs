using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ChinaClock
{
    internal enum DesktopOverlayLayout
    {
        CompanionOnly,
        QuotaOnly,
        Combined
    }

    // 一个可组合的分层悬浮窗，避免多个透明置顶窗互相覆盖或闪动。
    internal sealed class DesktopOverlayForm : Form
    {
        private readonly QuotaService _service;
        private readonly DesktopOverlayLayout _layout;
        private readonly float _s;
        private int _appliedQuotaRefreshMinutes;
        private readonly Timer _timer = new Timer();
        private readonly Timer _animationTimer = new Timer();
        private readonly Timer _clickTimer = new Timer();
        private readonly CompanionArt _art;
        private readonly CompanionPlayback _playback;
        private readonly Font _fTitle, _fText, _fSmall, _fPercent, _fButton;
        private Bitmap _renderSurface;
        private LayeredNative.Surface _layeredSurface;
        private PanelPalette _palette;
        private bool _expanded;
        private bool _dragging, _dragged, _togglePending, _pendingHeadClick;
        private bool _resourcesDisposed;
        private Point _dragCursor, _dragWindow;
        private DateTime _lastAvatarClickUtc = DateTime.MinValue;
        private Rectangle _avatarRect, _summaryRect, _refreshRect, _closeRect;
        private Rectangle[] _detailRects = new Rectangle[0];
        private string[] _detailSourceIds = new string[0];
        private string _expandedSourceId = "";
        private long _lastCountdownMinute = -1;
        private bool _wasRefreshing;
        private ContextMenuStrip _menu;
        private readonly CompanionCareScheduler _care;
        private readonly CompanionAmbientScheduler _ambient;
        private DateTime _birthdayCacheDate = DateTime.MinValue;
        private long _birthdayCacheRevision = -1;
        private bool _birthdayCacheValue;
        private bool _sleeping, _pointerNear;
        private DateTime _lastInteractionUtc = DateTime.MinValue;
        private readonly CompanionAction[] _interactions =
        {
            CompanionAction.Happy, CompanionAction.Shy, CompanionAction.Love, CompanionAction.Cheer,
            CompanionAction.Stretch, CompanionAction.Comfort, CompanionAction.Water, CompanionAction.Orange
        };
        private int _interactionIndex;
        private string _careTitle = "", _careMessage = "";
        private DateTime _careMessageUntilUtc = DateTime.MinValue;

        internal event EventHandler OpenCalendarRequested;
        internal event EventHandler CompanionSettingsRequested;
        internal event EventHandler QuotaSettingsRequested;
        internal event EventHandler DisableCompanionRequested;
        internal event EventHandler DisableQuotaRequested;

        private bool HasCompanion { get { return _layout != DesktopOverlayLayout.QuotaOnly; } }
        private bool HasQuota { get { return _layout != DesktopOverlayLayout.CompanionOnly; } }
        private bool IsQuotaRefreshing { get { return _service != null && _service.IsRefreshing; } }
        internal DesktopOverlayLayout OverlayLayout { get { return _layout; } }
        internal bool CompanionResourcesLoaded { get { return _art != null; } }

        public DesktopOverlayForm(DesktopOverlayLayout layout, QuotaService service)
        {
            _layout = layout;
            _service = service;
            _appliedQuotaRefreshMinutes = Settings.QuotaRefreshMinutes;
            if (HasQuota && service == null) throw new ArgumentNullException("service");
            if (HasCompanion)
            {
                _art = CompanionArt.Load();
                _playback = new CompanionPlayback(_art);
                _care = new CompanionCareScheduler(Settings.CompanionLastNightReminder);
                _ambient = new CompanionAmbientScheduler(DateTime.UtcNow, Settings.CompanionActivity);
                _lastInteractionUtc = DateTime.UtcNow;
                AgendaManagerForm.UserAgendaSaved += UserAgendaSaved;
            }
            _palette = PanelPalette.Load();
            Text = Brand.DisplayName + (layout == DesktopOverlayLayout.CompanionOnly ? " · 桌面伙伴"
                : layout == DesktopOverlayLayout.QuotaOnly ? " · 订阅额度" : " · 桌面伙伴与额度");
            AccessibleName = Text;
            Icon = AppIcon.Shared;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            _s = 1f;
            // 此时窗体尚未完成初始化。读取屏幕 DPI 不应提前创建置顶窗口句柄。
            try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) _s = g.DpiX / 96f; } catch { }
            _fTitle = new Font("Microsoft YaHei UI", 10F * _s, FontStyle.Bold);
            _fText = new Font("Microsoft YaHei UI", 9.5F * _s);
            _fSmall = new Font("Microsoft YaHei UI", 8.5F * _s);
            _fPercent = new Font("Segoe UI Semibold", 16F * _s, FontStyle.Bold);
            _fButton = new Font("Segoe UI", 11F * _s);
            Size = CollapsedSize;
            _timer.Interval = 500;
            _timer.Tick += delegate { Tick(); };
            _animationTimer.Tick += delegate
            {
                if (_playback != null) AdvanceAnimation(DateTime.UtcNow);
                SyncAnimationTimer();
            };
            _clickTimer.Interval = SystemInformation.DoubleClickTime + 30;
            _clickTimer.Tick += delegate
            {
                _clickTimer.Stop();
                if (!_togglePending) return;
                _togglePending = false;
                // 第一击先等待双击窗口；确认不是双击后才执行摸头/身体互动。
                if (HasCompanion && _playback.Action != CompanionAction.Reminder)
                {
                    if (!_pendingHeadClick || !PlayCue(CompanionAction.Pet, "", "", 0)) PlayInteraction();
                }
                _pendingHeadClick = false;
                ToggleExpanded();
            };
            if (_service != null) _service.Changed += ServiceChanged;
            BuildMenu();
        }

        private int S(int v) { return (int)Math.Round(v * _s); }
        private Size CollapsedSize { get { return CollapsedSizeForLayout(_layout, _service == null ? 0 : _service.Rows.Length, _s); } }
        private int DetailExtraHeight
        {
            get
            {
                if (_service == null || _expandedSourceId.Length == 0) return 0;
                QuotaSourceResult[] rows = _service.Rows;
                for (int i = 0; i < rows.Length && i < QuotaSourceSelection.MaxVisibleSources; i++)
                    if (rows[i].SourceId == _expandedSourceId)
                        return Math.Max(0, rows[i].Items.Length - 1) * 30;
                return 0;
            }
        }
        private Size ExpandedSize
        {
            get { return new Size(S(_layout == DesktopOverlayLayout.QuotaOnly ? 306 : 426), S(318 + DetailExtraHeight)); }
        }

        internal static Size CollapsedSizeForSources(int sourceCount, float scale)
        {
            return CollapsedSizeForLayout(DesktopOverlayLayout.Combined, sourceCount, scale);
        }

        internal static Size CollapsedSizeForLayout(DesktopOverlayLayout layout, int sourceCount, float scale)
        {
            Func<int, int> scaleValue = delegate(int value) { return (int)Math.Round(value * scale); };
            if (layout == DesktopOverlayLayout.CompanionOnly) return new Size(scaleValue(140), scaleValue(230));
            if (layout == DesktopOverlayLayout.QuotaOnly)
                return sourceCount > 1 ? new Size(scaleValue(200), scaleValue(150)) : new Size(scaleValue(190), scaleValue(158));
            return sourceCount > 1 ? new Size(scaleValue(330), scaleValue(230)) : new Size(scaleValue(290), scaleValue(208));
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00080000;  // WS_EX_LAYERED
                cp.ExStyle |= 0x00000080;  // WS_EX_TOOLWINDOW
                cp.ExStyle |= 0x08000000;  // WS_EX_NOACTIVATE
                return cp;
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            ApplyPositionSettings();
            long now = DateTime.UtcNow.Ticks;
            if (HasCompanion)
            {
                _playback.PlayOnce(CompanionAction.Greeting, now);
                SetCare("刻豆 · 欢迎回来", "今天也一起加油吧", 5);
            }
            Render();
            _timer.Start();
            SyncAnimation();
            if (HasCompanion)
                System.Threading.ThreadPool.QueueUserWorkItem(delegate { _art.Prewarm(); });
        }

        private bool HasWarning
        {
            get { return HasCompanion && HasQuota && AllVisibleQuotasLow(_service.Rows); }
        }

        internal static bool AllVisibleQuotasLow(QuotaSourceResult[] rows)
        {
            if (rows == null || rows.Length == 0) return false;
            int count = Math.Min(rows.Length, QuotaSourceSelection.MaxVisibleSources);
            for (int i = 0; i < count; i++)
            {
                QuotaSnapshot item = rows[i].Primary;
                if (item == null) return false;
                if (item.Health != QuotaHealth.Warning && item.Health != QuotaHealth.Depleted) return false;
            }
            return true;
        }

        private void SyncAnimation()
        {
            if (IsDisposed || Disposing || !Visible || !HasCompanion)
            {
                _animationTimer.Stop();
                return;
            }
            _playback.Sync(IsQuotaRefreshing, HasWarning, DateTime.UtcNow.Ticks);
            SyncAnimationTimer();
        }

        private void AdvanceAnimation(DateTime utcNow)
        {
            bool wasPlaying = _playback.IsPlayingOnce;
            if (!_playback.Advance(utcNow.Ticks, _togglePending)) return;
            // 收尾和下一动作共用一次重绘，避免先显示半秒待机才轮到场景定时器。
            if (wasPlaying && !_playback.IsPlayingOnce) TryStartAmbient(utcNow);
            Render();
        }

        private void SyncAnimationTimer()
        {
            if (!Visible || IsDisposed || Disposing || _playback == null)
            {
                _animationTimer.Stop();
                return;
            }
            _animationTimer.Interval = _playback.NextDelay(DateTime.UtcNow.Ticks);
            _animationTimer.Start();
        }

        private void PlayInteraction()
        {
            if (!HasCompanion) return;
            CompanionAction action = CompanionAction.Idle;
            for (int i = 0; i < _interactions.Length; i++)
            {
                CompanionAction candidate = _interactions[_interactionIndex % _interactions.Length];
                _interactionIndex = (_interactionIndex + 1) % _interactions.Length;
                if (!_art.IsAvailable(candidate)) continue;
                action = candidate;
                break;
            }
            if (action == CompanionAction.Idle) return;
            _playback.PlayOnce(action, DateTime.UtcNow.Ticks);
            ClearCare();
            Render();
            SyncAnimationTimer();
        }

        internal void NotifyCalendarOpened()
        {
            PlayCue(CompanionAction.Calendar, "刻豆 · 翻开日历", "看看今天有什么安排", 4);
        }

        internal void NotifyReminder()
        {
            PlayCue(CompanionAction.Reminder, "刻豆 · 日程提醒", "别忘了接下来的安排", 8);
        }

        internal void NotifyAgendaSaved()
        {
            PlayCue(CompanionAction.Writing, "刻豆 · 写好了", "日程已经记下啦", 5);
        }

        private void UserAgendaSaved(object sender, EventArgs e)
        {
            if (IsDisposed || Disposing) return;
            try
            {
                if (InvokeRequired) BeginInvoke((MethodInvoker)NotifyAgendaSaved);
                else NotifyAgendaSaved();
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private bool PlayCue(CompanionAction action, string title, string message, int seconds)
        {
            if (!HasCompanion || IsDisposed || Disposing) return false;
            WakeSleep();
            if (!_playback.PlayOnce(action, DateTime.UtcNow.Ticks)) return false;
            if (title.Length == 0) ClearCare();
            else SetCare(title, message, seconds);
            Render();
            SyncAnimationTimer();
            return true;
        }

        private void WakeSleep()
        {
            _lastInteractionUtc = DateTime.UtcNow;
            if (!_sleeping) return;
            _sleeping = false;
            if (_playback != null) _playback.SetSleeping(false, DateTime.UtcNow.Ticks);
        }

        private bool HasCareMessage
        {
            get { return _careMessage.Length > 0 && DateTime.UtcNow < _careMessageUntilUtc; }
        }

        private void SetCare(string title, string message, int seconds)
        {
            _careTitle = title ?? "";
            _careMessage = message ?? "";
            _careMessageUntilUtc = DateTime.UtcNow.AddSeconds(seconds);
        }

        private void ClearCare()
        {
            _careTitle = _careMessage = "";
            _careMessageUntilUtc = DateTime.MinValue;
        }

        private void TryNightReminder()
        {
            if (!HasCompanion || IsQuotaRefreshing || HasWarning || _playback.IsPlayingOnce
                || !_art.IsAvailable(CompanionAction.Night)) return;
            string night;
            if (!_care.TryGetNightReminder(DateTime.Now, out night)) return;
            if (!_playback.PlayOnce(CompanionAction.Night, DateTime.UtcNow.Ticks)) return;
            Settings.CompanionLastNightReminder = night;
            Settings.Save();
            SetCare("刻豆 · 夜深了", "早点休息，别太累了", 12);
            Render();
            SyncAnimationTimer();
        }

        private void TryBirthdayReminder()
        {
            if (!HasCompanion || IsQuotaRefreshing || HasWarning || _playback.IsPlayingOnce
                || !_art.IsAvailable(CompanionAction.Birthday)) return;
            DateTime today = MainClock.Now.Date;
            string key = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (Settings.CompanionLastBirthdayReminder == key) return;
            long revision = AgendaStore.Revision;
            if (_birthdayCacheDate != today || _birthdayCacheRevision != revision)
            {
                _birthdayCacheDate = today;
                _birthdayCacheRevision = revision;
                _birthdayCacheValue = false;
                foreach (AgendaItem item in AgendaStore.On(today))
                {
                    if (!item.Yearly || item.Text.IndexOf("生日", StringComparison.Ordinal) < 0) continue;
                    _birthdayCacheValue = true;
                    break;
                }
            }
            if (!_birthdayCacheValue) return;
            if (!PlayCue(CompanionAction.Birthday, "刻豆 · 生日快乐", "愿你今天开心，新的一岁也顺利", 12)) return;
            Settings.CompanionLastBirthdayReminder = key;
            Settings.Save();
        }

        private void UpdateCompanionScenes()
        {
            if (!HasCompanion || _ambient == null) return;
            DateTime utcNow = DateTime.UtcNow;
            long nowTicks = utcNow.Ticks;
            Rectangle pointerArea = new Rectangle(Location.X + _avatarRect.X, Location.Y + _avatarRect.Y,
                _avatarRect.Width, _avatarRect.Height);
            pointerArea.Inflate(S(72), S(72));
            bool near = pointerArea.Width > 0 && pointerArea.Contains(Cursor.Position);
            if (near && !_pointerNear)
            {
                if (_sleeping) WakeSleep();
                if (_playback.Action == CompanionAction.Idle && _art.IsAvailable(CompanionAction.Peek)
                    && _ambient.TryPeek(utcNow))
                    PlayCue(CompanionAction.Peek, "", "", 0);
            }
            _pointerNear = near;

            bool quiet = _ambient.ShouldSleep(DateTime.Now, utcNow, _lastInteractionUtc)
                && !IsQuotaRefreshing && !HasWarning && !_dragging;
            if (quiet != _sleeping)
            {
                _sleeping = quiet;
                _playback.SetSleeping(quiet, nowTicks);
            }
            if (TryStartAmbient(utcNow))
            {
                Render();
                SyncAnimationTimer();
            }
        }

        private bool TryStartAmbient(DateTime utcNow)
        {
            if (_playback.Action != CompanionAction.Idle || _sleeping || _dragging || _expanded
                || _togglePending || IsQuotaRefreshing || HasWarning || HasCareMessage) return false;
            CompanionAction ambient;
            // 自发的小动作不算用户互动，否则每次都会重新开始深夜睡眠倒计时。
            return _ambient.TryGetAmbient(utcNow, _art.IsAvailable, out ambient)
                && _playback.PlayOnce(ambient, utcNow.Ticks);
        }

        internal string ReloadCompanionArt()
        {
            if (!HasCompanion) return "当前未显示桌面伙伴；开启后会自动加载自定义资源";
            long now = DateTime.UtcNow.Ticks;
            _playback.Reset(now);
            string summary = _art.ReloadExternal();
            _playback.Reset(now);
            ClearCare();
            SyncAnimation();
            Render();
            return summary;
        }

        private void Tick()
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            bool fullscreen = ClockForm.IsFullscreenOnWindowScreen(Handle, GetForegroundWindow());
            if (fullscreen)
            {
                if (_dragging)
                {
                    _dragging = _dragged = false;
                    Capture = false;
                    if (HasCompanion)
                    {
                        _playback.SetDragging(false, DateTime.UtcNow.Ticks);
                        Render();
                        SyncAnimationTimer();
                    }
                }
                _animationTimer.Stop();
                if (Visible) Hide();
                return;
            }
            if (!Visible) Show();
            // 启动招手完整播放后再开始首次自动查询；纯额度模式可立即按周期查询。
            if (HasQuota && (!HasCompanion || _playback.Action != CompanionAction.Greeting)) _service.MaybeRefresh();
            TryNightReminder();
            TryBirthdayReminder();
            UpdateCompanionScenes();
            if (_careMessage.Length > 0 && !HasCareMessage)
            {
                ClearCare();
                Render();
            }
            long minute = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute;
            if (minute != _lastCountdownMinute)
            {
                _lastCountdownMinute = minute;
                Render();
            }
            SyncAnimation();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && IsHandleCreated) SyncAnimation();
            else _animationTimer.Stop();
        }

        internal void ApplySettings()
        {
            _palette = PanelPalette.Load();
            if (_ambient != null) _ambient.SetActivity(Settings.CompanionActivity, DateTime.UtcNow);
            if (_service != null && _appliedQuotaRefreshMinutes != Settings.QuotaRefreshMinutes)
            {
                _appliedQuotaRefreshMinutes = Settings.QuotaRefreshMinutes;
                _service.ResetSchedule();
            }
            if (!Settings.OverlayPositionSaved) ApplyPositionSettings();
            SyncCollapsedSize();
            SyncAnimation();
            Render();
        }

        private void ApplyPositionSettings()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Point initial = new Point(wa.Right - Width - S(24), wa.Bottom - Height - S(24));
            if (Settings.OverlayPositionSaved)
                initial = new Point(Settings.OverlayX, Settings.OverlayY);
            Location = ClampPosition(initial, Size, Screen.FromPoint(initial).WorkingArea);
        }

        private void ServiceChanged(object sender, EventArgs e)
        {
            if (IsDisposed || Disposing) return;
            try
            {
                if (InvokeRequired) BeginInvoke((MethodInvoker)ServiceChangedOnUi);
                else ServiceChangedOnUi();
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private void ServiceChangedOnUi()
        {
            bool refreshing = IsQuotaRefreshing;
            // 额度照常更新。刷新结果的附带动画不能覆盖正在进行的互动、提醒或拖动。
            if (HasCompanion && _wasRefreshing && !refreshing && !_dragging && !_playback.IsPlayingOnce)
            {
                bool hasErrors = false;
                QuotaSourceResult[] rows = _service.Rows;
                foreach (QuotaSourceResult row in rows) if (row.Error.Length > 0) hasErrors = true;
                if (rows.Length > 0)
                {
                    _playback.PlayOnce(hasErrors ? CompanionAction.Error : CompanionAction.Success, DateTime.UtcNow.Ticks);
                    if (hasErrors) SetCare("刻豆 · 有点抱歉", "部分来源暂时没连上", 8);
                    else ClearCare();
                }
            }
            _wasRefreshing = refreshing;
            if (_expanded && IsHandleCreated && Size != ExpandedSize)
            {
                ResizeExpanded();
                return;
            }
            SyncCollapsedSize();
            SyncAnimation();
            Render();
        }

        private void SyncCollapsedSize()
        {
            if (_expanded || IsDisposed || Disposing || !IsHandleCreated) return;
            Size target = CollapsedSize;
            if (Size == target) return;
            Point bottomLeft = new Point(Location.X, Location.Y + Height);
            Point next = new Point(bottomLeft.X, bottomLeft.Y - target.Height);
            Location = ClampPosition(next, target, Screen.FromRectangle(Bounds).WorkingArea);
            Size = target;
        }

        private void ToggleExpanded()
        {
            if (!HasQuota) return;
            if (_expanded) _expandedSourceId = "";
            _expanded = !_expanded;
            ResizeExpanded();
        }

        private void ToggleSourceDetails(string sourceId)
        {
            if (!_expanded || string.IsNullOrEmpty(sourceId)) return;
            QuotaSourceResult[] rows = _service.Rows;
            bool found = false;
            for (int i = 0; i < rows.Length && i < QuotaSourceSelection.MaxVisibleSources; i++)
                if (rows[i].SourceId == sourceId && rows[i].Items.Length > 1) { found = true; break; }
            if (!found) return;
            _expandedSourceId = _expandedSourceId == sourceId ? "" : sourceId;
            ResizeExpanded();
        }

        private void ResizeExpanded()
        {
            Point bottomLeft = new Point(Location.X, Location.Y + Height);
            Size target = _expanded ? ExpandedSize : CollapsedSize;
            Point next = new Point(bottomLeft.X, bottomLeft.Y - target.Height);
            Screen screen = Screen.FromRectangle(Bounds);
            Location = ClampPosition(next, target, screen.WorkingArea);
            Size = target;
            SyncAnimation();
            Render();
        }

        internal static Point ClampPosition(Point position, Size size, Rectangle workingArea)
        {
            return new Point(
                Math.Max(workingArea.Left, Math.Min(position.X, workingArea.Right - size.Width)),
                Math.Max(workingArea.Top, Math.Min(position.Y, workingArea.Bottom - size.Height)));
        }

        private void BuildMenu()
        {
            _menu = new ContextMenuStrip();
            if (HasQuota)
            {
                ToolStripMenuItem refresh = new ToolStripMenuItem("刷新订阅额度");
                refresh.Click += delegate { _service.Refresh(); };
                _menu.Items.Add(refresh);
            }
            ToolStripMenuItem calendar = new ToolStripMenuItem("打开日历面板");
            calendar.Click += delegate { RequestCalendarOpen(); };
            _menu.Items.Add(calendar);
            if (HasCompanion)
            {
                ToolStripMenuItem settings = new ToolStripMenuItem("桌面伙伴设置…");
                settings.Click += delegate { Raise(CompanionSettingsRequested); };
                _menu.Items.Add(settings);
            }
            if (HasQuota)
            {
                ToolStripMenuItem settings = new ToolStripMenuItem("订阅额度设置…");
                settings.Click += delegate { Raise(QuotaSettingsRequested); };
                _menu.Items.Add(settings);
            }
            _menu.Items.Add(new ToolStripSeparator());
            if (HasCompanion)
            {
                ToolStripMenuItem hide = new ToolStripMenuItem("关闭桌面伙伴");
                hide.Click += delegate { Raise(DisableCompanionRequested); };
                _menu.Items.Add(hide);
            }
            if (HasQuota)
            {
                ToolStripMenuItem hide = new ToolStripMenuItem("关闭订阅额度");
                hide.Click += delegate { Raise(DisableQuotaRequested); };
                _menu.Items.Add(hide);
            }
        }

        private void RequestCalendarOpen()
        {
            NotifyCalendarOpened();
            Raise(OpenCalendarRequested);
        }

        private static void Raise(EventHandler handler)
        {
            if (handler != null) handler(null, EventArgs.Empty);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (HasCompanion) WakeSleep();
            if (_togglePending)
            {
                _clickTimer.Stop();
                _togglePending = _pendingHeadClick = false;
            }
            if (e.Button == MouseButtons.Right)
            {
                _menu.Show(Cursor.Position);
                return;
            }
            if (e.Button != MouseButtons.Left || _refreshRect.Contains(e.Location) || _closeRect.Contains(e.Location)) return;
            _dragging = true;
            _dragged = false;
            Capture = true;
            _dragCursor = Cursor.Position;
            _dragWindow = Location;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (HasCompanion && _sleeping) WakeSleep();
            if (_dragging)
            {
                // NOACTIVATE 窗口的部分输入路径不会保留全局按键标志；_dragging 只由左键按下
                // 建立，并在左键松开、捕获丢失或全屏隐藏时清理，本身即可表示有效拖动。
                Point cursor = Cursor.Position;
                int dx = cursor.X - _dragCursor.X, dy = cursor.Y - _dragCursor.Y;
                if (!_dragged && Math.Abs(dx) < S(6) && Math.Abs(dy) < S(6)) return;
                if (!_dragged && HasCompanion)
                {
                    WakeSleep();
                    _playback.SetDragging(true, DateTime.UtcNow.Ticks);
                    Render();
                    SyncAnimationTimer();
                }
                _dragged = true;
                Point next = new Point(_dragWindow.X + dx, _dragWindow.Y + dy);
                SetWindowPos(Handle, IntPtr.Zero, next.X, next.Y, 0, 0,
                    SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);
                return;
            }
            bool hand = _avatarRect.Contains(e.Location) || _summaryRect.Contains(e.Location)
                || _refreshRect.Contains(e.Location) || _closeRect.Contains(e.Location)
                || DetailSourceAt(e.Location).Length > 0;
            Cursor = hand ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            bool wasDragged = _dragged;
            _dragging = _dragged = false;
            Capture = false;
            if (wasDragged)
            {
                if (HasCompanion)
                {
                    _playback.SetDragging(false, DateTime.UtcNow.Ticks);
                    Render();
                    SyncAnimationTimer();
                }
                SavePosition();
                return;
            }
            if (_closeRect.Contains(e.Location) && _expanded)
            {
                ToggleExpanded();
                return;
            }
            if (_refreshRect.Contains(e.Location) && HasQuota)
            {
                _service.Refresh();
                return;
            }
            string detailSourceId = DetailSourceAt(e.Location);
            if (detailSourceId.Length > 0)
            {
                ToggleSourceDetails(detailSourceId);
                return;
            }
            if (_avatarRect.Contains(e.Location))
            {
                DateTime now = DateTime.UtcNow;
                // 某些不激活窗口/自动化输入不会把第二击报成 Clicks=2；
                // 用系统双击时长自行判定，确保预览和真实鼠标行为一致。
                if ((now - _lastAvatarClickUtc).TotalMilliseconds <= SystemInformation.DoubleClickTime + 30)
                {
                    _lastAvatarClickUtc = DateTime.MinValue;
                    _clickTimer.Stop();
                    _togglePending = _pendingHeadClick = false;
                    RequestCalendarOpen();
                    return;
                }
                _lastAvatarClickUtc = now;
                _pendingHeadClick = e.Location.Y - _avatarRect.Top >= 0
                    && e.Location.Y - _avatarRect.Top <= (int)(_avatarRect.Height * 0.42);
                _togglePending = true;
                _clickTimer.Start();
                return;
            }
            _lastAvatarClickUtc = DateTime.MinValue;
            if (e.Clicks == 1 && _summaryRect.Contains(e.Location))
            {
                _togglePending = true;
                _clickTimer.Start();
            }
        }

        private string DetailSourceAt(Point point)
        {
            if (!_expanded) return "";
            int count = Math.Min(_detailRects.Length, _detailSourceIds.Length);
            for (int i = 0; i < count; i++)
                if (_detailRects[i].Contains(point)) return _detailSourceIds[i] ?? "";
            return "";
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!_dragging) Cursor = Cursors.Default;
        }

        private const int WM_CAPTURECHANGED = 0x0215;

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == WM_CAPTURECHANGED) HandleCaptureChanged();
        }

        private void HandleCaptureChanged()
        {
            if (Capture || !_dragging) return;
            bool save = _dragged;
            _dragging = _dragged = false;
            if (HasCompanion)
            {
                _playback.SetDragging(false, DateTime.UtcNow.Ticks);
                Render();
                SyncAnimationTimer();
            }
            if (save) SavePosition();
        }

        private void SavePosition()
        {
            Point point = Location;
            Screen screen = Screen.FromRectangle(Bounds);
            point = ClampPosition(point, Size, screen.WorkingArea);
            if (Location != point) Location = point;
            Render();
            Settings.OverlayX = point.X;
            Settings.OverlayY = point.Y;
            Settings.OverlayPositionSaved = true;
            Settings.Save();
        }

        private void Render()
        {
            if (IsDisposed || Disposing || !IsHandleCreated || Width <= 0 || Height <= 0) return;
            // 动画帧只改变画布内容，不再逐帧创建窗口大小的 GDI+ 位图。
            // 尺寸变化时先建好替换画布，避免分配失败反而丢掉现有可用画布。
            Bitmap surface = _renderSurface;
            if (surface == null || surface.Width != Width || surface.Height != Height)
            {
                surface = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
                Bitmap previous = _renderSurface;
                _renderSurface = surface;
                if (previous != null) previous.Dispose();
            }
            using (Graphics g = Graphics.FromImage(surface))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                // UpdateLayeredWindow 的透明位图不能用 GDI TextRenderer：
                // 它会留下硬边/破坏文字 alpha。GDI+ 灰度抗锯齿更适合悬浮窗。
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                if (_expanded) DrawExpanded(g);
                else if (_layout == DesktopOverlayLayout.CompanionOnly) DrawCompanionOnly(g);
                else if (_layout == DesktopOverlayLayout.QuotaOnly) DrawQuotaOnlyCollapsed(g);
                else DrawCollapsed(g);
            }
            LayeredNative.Surface layered = _layeredSurface;
            if (layered == null || !layered.Matches(surface.Width, surface.Height))
            {
                layered = new LayeredNative.Surface(surface.Width, surface.Height);
                LayeredNative.Surface previousLayered = _layeredSurface;
                _layeredSurface = layered;
                if (previousLayered != null) previousLayered.Dispose();
            }
            layered.Update(Handle, surface, Location);
        }

        private void DrawAvatar(Graphics g, Rectangle rect)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            Rectangle fit = CompanionArt.Fit(rect, CompanionArt.FrameWidth, CompanionArt.FrameHeight);
            // WrapMode 防止双三次采样把帧图另一侧的像素卷入透明边缘。
            using (ImageAttributes attributes = new ImageAttributes())
            {
                attributes.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(_playback.CurrentFrame, fit, 0, 0,
                    CompanionArt.FrameWidth, CompanionArt.FrameHeight, GraphicsUnit.Pixel, attributes);
            }
            if (ShouldDrawCalendarDate(_art.UsesExternalOverride(_playback.Action),
                _playback.Action, _playback.FrameIndex))
                DrawCalendarDate(g, fit, MainClock.Now.Day);
            _avatarRect = rect;
        }

        internal static bool ShouldDrawCalendarDate(bool externalOverride, CompanionAction action, int frameIndex)
        {
            // 内置日历的日期位置只对内置帧有效；自定义帧不套用固定坐标。
            return !externalOverride && IsCalendarDateFrame(action, frameIndex);
        }

        internal static bool IsCalendarDateFrame(CompanionAction action, int frameIndex)
        {
            return action == CompanionAction.Calendar && frameIndex >= 7 && frameIndex <= 9;
        }

        internal static void DrawCalendarDate(Graphics g, Rectangle fit, int day)
        {
            // dateOverlay 清单使用 v4 原始 512×768 画布坐标；内置解码帧是其一半尺寸。
            float scaleX = fit.Width / 512f;
            float scaleY = fit.Height / 768f;
            RectangleF bounds = new RectangleF(fit.X + 210 * scaleX, fit.Y + 312 * scaleY,
                100 * scaleX, 80 * scaleY);
            using (Font font = new Font("Segoe UI", Math.Max(8f, 50f * scaleY),
                FontStyle.Bold, GraphicsUnit.Pixel))
            using (SolidBrush brush = new SolidBrush(Color.FromArgb(255, 116, 78, 69)))
            using (StringFormat format = new StringFormat())
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;
                g.DrawString(day.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    font, brush, bounds, format);
            }
        }

        private void DrawCompanionOnly(Graphics g)
        {
            DrawAvatar(g, new Rectangle(S(6), S(4), S(128), S(222)));
            _summaryRect = _refreshRect = _closeRect = Rectangle.Empty;
        }

        private void DrawQuotaOnlyCollapsed(Graphics g)
        {
            _avatarRect = _refreshRect = _closeRect = Rectangle.Empty;
            _summaryRect = new Rectangle(S(4), S(4), Width - S(8), Height - S(8));
            DrawCard(g, _summaryRect);
            DrawText(g, "订阅额度", _fText,
                new Rectangle(_summaryRect.X + S(10), _summaryRect.Y + S(5), _summaryRect.Width - S(20), S(23)),
                _palette.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            QuotaSourceResult[] rows = _service.Rows;
            int rowY = _summaryRect.Y + S(rows.Length > 1 ? 31 : 42);
            for (int i = 0; i < rows.Length && i < QuotaSourceSelection.MaxVisibleSources; i++)
            {
                DrawCompactQuotaRow(g, rows[i], new Rectangle(
                    _summaryRect.X + S(10), rowY, _summaryRect.Width - S(20), S(36)));
                rowY += S(38);
            }
            if (rows.Length == 0)
            {
                bool empty = _service.StatusText.IndexOf("未选择订阅", StringComparison.Ordinal) >= 0;
                DrawText(g, empty ? "尚未选择订阅" : "等待额度查询", _fText,
                    new Rectangle(_summaryRect.X + S(10), _summaryRect.Y + S(45), _summaryRect.Width - S(20), S(26)),
                    _palette.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                DrawText(g, empty ? "右键进入设置，最多选 3 个" : _service.StatusText, _fSmall,
                    new Rectangle(_summaryRect.X + S(12), _summaryRect.Y + S(82), _summaryRect.Width - S(24), S(38)),
                    _palette.Sub, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
            else if (rows.Length == 1)
            {
                DrawText(g, _service.StatusText, _fSmall,
                    new Rectangle(_summaryRect.X + S(10), _summaryRect.Bottom - S(31), _summaryRect.Width - S(20), S(22)),
                    _palette.Sub, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }

        private void DrawCollapsed(Graphics g)
        {
            QuotaSourceResult[] sourceRows = _service.Rows;
            if (sourceRows.Length > 1)
            {
                DrawCollapsedRows(g, sourceRows);
                return;
            }
            DrawAvatar(g, new Rectangle(S(4), S(6), S(122), S(202)));
            _summaryRect = new Rectangle(S(122), S(38), S(160), S(130));
            DrawCard(g, _summaryRect);
            _closeRect = Rectangle.Empty;
            _refreshRect = Rectangle.Empty;

            QuotaSnapshot primary = QuotaDemoSource.BriefPrimary(_service.Items);
            bool showCare = HasCareMessage;
            string heading = showCare ? _careTitle : (primary != null ? primary.SourceName : "订阅额度");
            DrawText(g, heading, _fSmall,
                new Rectangle(_summaryRect.X + S(10), _summaryRect.Y + S(7), _summaryRect.Width - S(20), S(18)),
                _palette.Sub, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (primary == null)
            {
                QuotaSourceResult[] rows = _service.Rows;
                bool unselected = rows.Length == 0
                    && _service.StatusText.IndexOf("未选择订阅", StringComparison.Ordinal) >= 0;
                string message = unselected ? "尚未选择订阅" : "额度暂不可用";
                string detail = unselected ? "右键进入设置，最多选 3 个"
                    : (rows.Length > 0 && rows[0].Error.Length > 0 ? rows[0].Error : _service.StatusText);
                DrawText(g, message, _fText,
                    new Rectangle(_summaryRect.X + S(10), _summaryRect.Y + S(35), _summaryRect.Width - S(20), S(26)),
                    _palette.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                DrawText(g, detail, _fSmall,
                    new Rectangle(_summaryRect.X + S(12), _summaryRect.Y + S(65), _summaryRect.Width - S(24), S(35)),
                    _palette.Sub, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
            else
            {
                Color health = HealthColor(primary.Health);
                DrawRing(g, new Rectangle(_summaryRect.X + S(10), _summaryRect.Y + S(31), S(52), S(52)),
                    primary.RemainingPercent ?? 0, health);
                DrawText(g, primary.RemainingText, _fPercent,
                    new Rectangle(_summaryRect.X + S(64), _summaryRect.Y + S(32), S(86), S(32)),
                    health, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                DrawText(g, primary.DisplayName, _fText,
                    new Rectangle(_summaryRect.X + S(67), _summaryRect.Y + S(65), S(82), S(20)),
                    _palette.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                string countdown = primary.IsStale ? "更新失败 · 显示上次成功值" : primary.CountdownText(DateTime.UtcNow);
                DrawText(g, IsQuotaRefreshing ? "正在刷新…" : countdown, _fSmall,
                    new Rectangle(_summaryRect.X + S(10), _summaryRect.Y + S(87), _summaryRect.Width - S(20), S(20)),
                    _palette.Sub, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
            if (HasCareMessage)
                DrawText(g, _careMessage, _fSmall,
                    new Rectangle(_summaryRect.X + S(8), _summaryRect.Y + S(108), _summaryRect.Width - S(16), S(17)),
                    _palette.Sub, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        private void DrawCollapsedRows(Graphics g, QuotaSourceResult[] rows)
        {
            // 角色是视觉主体；小卡片有意只保留三项额度，关怀由人物动作与展开页承担。
            DrawAvatar(g, new Rectangle(S(4), S(4), S(132), S(222)));
            _summaryRect = new Rectangle(S(136), S(50), S(180), S(128));
            DrawCard(g, _summaryRect);
            _closeRect = Rectangle.Empty;
            _refreshRect = Rectangle.Empty;

            int rowY = _summaryRect.Y + S(7);
            for (int i = 0; i < rows.Length && i < QuotaSourceSelection.MaxVisibleSources; i++)
            {
                DrawCompactQuotaRow(g, rows[i], new Rectangle(
                    _summaryRect.X + S(10), rowY, _summaryRect.Width - S(20), S(36)));
                rowY += S(38);
            }
        }

        private void DrawCompactQuotaRow(Graphics g, QuotaSourceResult row, Rectangle rect)
        {
            QuotaSnapshot item = row.BriefPrimary;
            Color health = item == null ? _palette.Sub : HealthColor(item.Health);
            string compactName = (row.SourceName ?? "").Replace(" For ", " ");
            DrawText(g, compactName, _fText,
                new Rectangle(rect.X, rect.Y, S(116), S(22)), _palette.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            DrawText(g, item == null ? "—" : item.RemainingText, item != null && item.RemainingPercent.HasValue ? _fText : _fSmall,
                new Rectangle(rect.Right - S(44), rect.Y, S(44), S(22)), health,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            Rectangle track = new Rectangle(rect.X, rect.Y + S(25), rect.Width, S(5));
            using (SolidBrush brush = new SolidBrush(_palette.Hover)) FillRounded(g, brush, track, S(2));
            double? percent = item == null ? null : item.RemainingPercent;
            if (!percent.HasValue) return;
            double clamped = Math.Max(0, Math.Min(100, percent.Value));
            int fillWidth = (int)Math.Round(track.Width * clamped / 100.0);
            if (clamped > 0) fillWidth = Math.Max(S(4), fillWidth);
            Rectangle fill = new Rectangle(track.X, track.Y, fillWidth, track.Height);
            using (SolidBrush brush = new SolidBrush(health)) FillRounded(g, brush, fill, S(2));
        }

        private void DrawExpanded(Graphics g)
        {
            if (HasCompanion) DrawAvatar(g, new Rectangle(S(4), S(48), S(128), S(238)));
            else _avatarRect = Rectangle.Empty;

            int extraHeight = DetailExtraHeight;
            _summaryRect = HasCompanion ? new Rectangle(S(134), S(12), S(280), S(294 + extraHeight))
                : new Rectangle(S(6), S(12), Width - S(12), S(294 + extraHeight));
            DrawCard(g, _summaryRect);
            int x = _summaryRect.X, y = _summaryRect.Y;
            _closeRect = new Rectangle(x + _summaryRect.Width - S(34), y + S(10), S(24), S(24));
            _refreshRect = new Rectangle(_closeRect.X - S(30), _closeRect.Y, S(24), S(24));
            DrawText(g, "订阅额度", _fTitle,
                new Rectangle(x + S(14), y + S(9), S(96), S(26)), _palette.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            DrawChip(g, new Rectangle(x + S(116), y + S(13), S(64), S(19)),
                "只读额度", _palette.SelBg, _palette.Accent);
            DrawGlyph(g, _refreshRect, IsQuotaRefreshing ? "…" : "↻");
            DrawGlyph(g, _closeRect, "×");

            QuotaSourceResult[] rows = _service.Rows;
            int rowCount = Math.Min(rows.Length, QuotaSourceSelection.MaxVisibleSources);
            _detailRects = new Rectangle[rowCount];
            _detailSourceIds = new string[rowCount];
            int rowY = y + S(48);
            for (int i = 0; i < rowCount; i++)
            {
                QuotaSourceResult row = rows[i];
                bool canExpand = row.Items.Length > 1;
                bool detailExpanded = canExpand && row.SourceId == _expandedSourceId;
                Rectangle rowRect = new Rectangle(x + S(14), rowY, _summaryRect.Width - S(28), S(51));
                _detailRects[i] = canExpand ? rowRect : Rectangle.Empty;
                _detailSourceIds[i] = row.SourceId;
                DrawQuotaRow(g, row, rowRect, detailExpanded);
                rowY += S(55);
                if (!detailExpanded) continue;
                QuotaSnapshot brief = row.BriefPrimary;
                foreach (QuotaSnapshot item in row.Items)
                {
                    if (item == null || object.ReferenceEquals(item, brief)) continue;
                    DrawQuotaDetailLine(g, item, new Rectangle(x + S(28), rowY,
                        _summaryRect.Width - S(56), S(24)));
                    rowY += S(30);
                }
            }
            if (rows.Length == 0)
            {
                bool empty = _service.StatusText.IndexOf("未选择订阅", StringComparison.Ordinal) >= 0;
                DrawText(g, empty ? "尚未选择订阅" : "额度暂不可用", _fText,
                    new Rectangle(x + S(14), y + S(72), _summaryRect.Width - S(28), S(28)), _palette.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                DrawText(g, empty ? "右键进入订阅额度设置，最多勾选 3 个" : _service.StatusText, _fSmall,
                    new Rectangle(x + S(14), y + S(105), _summaryRect.Width - S(28), S(28)), _palette.Sub,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
            if (HasCompanion && HasCareMessage)
                DrawText(g, _careTitle + " · " + _careMessage, _fSmall,
                    new Rectangle(x + S(14), y + S(222 + extraHeight), _summaryRect.Width - S(28), S(22)), _palette.Sub,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            DrawText(g, _service.StatusText, _fSmall,
                new Rectangle(x + S(14), y + S(254 + extraHeight), _summaryRect.Width - S(28), S(22)), _palette.Sub,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        private void DrawQuotaDetailLine(Graphics g, QuotaSnapshot item, Rectangle rect)
        {
            DrawText(g, item.DisplayName, _fSmall,
                new Rectangle(rect.X, rect.Y, S(42), rect.Height), _palette.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            DrawText(g, item.ResetTimeText(DateTime.UtcNow), _fSmall,
                new Rectangle(rect.X + S(43), rect.Y, rect.Width - S(87), rect.Height), _palette.Sub,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            DrawText(g, item.RemainingText, _fSmall,
                new Rectangle(rect.Right - S(43), rect.Y, S(43), rect.Height), HealthColor(item.Health),
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        private void DrawQuotaRow(Graphics g, QuotaSourceResult row, Rectangle rect, bool detailExpanded)
        {
            QuotaSnapshot item = row.BriefPrimary;
            Color health = item == null ? _palette.Sub : HealthColor(item.Health);
            string title = row.SourceName + (row.IsCurrent ? " · 当前" : "");
            DrawText(g, title, _fText,
                new Rectangle(rect.X, rect.Y, S(142), S(21)), _palette.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (row.Items.Length > 1)
                DrawText(g, detailExpanded ? "−" : "+", _fSmall,
                    new Rectangle(rect.X + S(143), rect.Y, S(20), S(21)), _palette.Sub,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            DrawText(g, item == null ? "—" : item.RemainingText, _fText,
                new Rectangle(rect.Right - S(82), rect.Y, S(82), S(21)), health,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            double? percent = item == null ? null : item.RemainingPercent;
            if (percent.HasValue)
            {
                Rectangle track = new Rectangle(rect.X, rect.Y + S(24), rect.Width, S(5));
                using (SolidBrush brush = new SolidBrush(_palette.Hover)) FillRounded(g, brush, track, S(2));
                Rectangle fill = new Rectangle(track.X, track.Y,
                    Math.Max(percent.Value > 0 ? S(5) : 0, (int)Math.Round(track.Width * percent.Value / 100.0)), track.Height);
                using (SolidBrush brush = new SolidBrush(health)) FillRounded(g, brush, fill, S(2));
            }
            string detail;
            if (item == null) detail = row.Error;
            else if (row.Error.Length > 0) detail = item.DisplayName + " · 旧值 · " + row.Error;
            else detail = item.DisplayName + " · " + item.ResetTimeText(DateTime.UtcNow);
            DrawText(g, detail, _fSmall,
                new Rectangle(rect.X, rect.Y + S(31), rect.Width, S(18)), _palette.Sub,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        private static void DrawText(Graphics g, string text, Font font, Rectangle rect,
            Color color, TextFormatFlags flags)
        {
            using (StringFormat format = new StringFormat(StringFormat.GenericTypographic))
            using (SolidBrush brush = new SolidBrush(color))
            {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                if ((flags & TextFormatFlags.EndEllipsis) != 0) format.Trimming = StringTrimming.EllipsisCharacter;
                if ((flags & TextFormatFlags.HorizontalCenter) != 0) format.Alignment = StringAlignment.Center;
                else if ((flags & TextFormatFlags.Right) != 0) format.Alignment = StringAlignment.Far;
                if ((flags & TextFormatFlags.VerticalCenter) != 0) format.LineAlignment = StringAlignment.Center;
                g.DrawString(text ?? "", font, brush, rect, format);
            }
        }

        private Color HealthColor(QuotaHealth health)
        {
            return QuotaAppearance.ForHealth(health, _palette);
        }

        private void DrawCard(Graphics g, Rectangle rect)
        {
            using (GraphicsPath path = UiDraw.RoundedPath(rect, S(12)))
            using (SolidBrush brush = new SolidBrush(Color.FromArgb(246, _palette.Back)))
                g.FillPath(brush, path);
            using (GraphicsPath path = UiDraw.RoundedPath(rect, S(12)))
            using (Pen pen = new Pen(Color.FromArgb(190, _palette.WindowBorder), Math.Max(1, S(1))))
                g.DrawPath(pen, path);
        }

        private void DrawChip(Graphics g, Rectangle rect, string text, Color back, Color fore)
        {
            using (SolidBrush brush = new SolidBrush(back)) FillRounded(g, brush, rect, rect.Height / 2);
            DrawText(g, text, _fSmall, rect, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private void DrawGlyph(Graphics g, Rectangle rect, string text)
        {
            DrawText(g, text, _fButton, rect, _palette.Sub,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private static void DrawRing(Graphics g, Rectangle rect, double percent, Color color)
        {
            int padding = Math.Max(2, rect.Width / 13);
            float stroke = Math.Max(2F, rect.Width / 10F);
            Rectangle inset = new Rectangle(rect.X + padding, rect.Y + padding,
                rect.Width - padding * 2, rect.Height - padding * 2);
            using (Pen track = new Pen(Color.FromArgb(70, color), stroke))
            using (Pen value = new Pen(color, stroke))
            {
                track.StartCap = value.StartCap = LineCap.Round;
                track.EndCap = value.EndCap = LineCap.Round;
                g.DrawArc(track, inset, -90, 360);
                if (percent > 0) g.DrawArc(value, inset, -90, (float)(percent * 3.6));
            }
        }

        private static void FillRounded(Graphics g, Brush brush, Rectangle rect, int radius)
        {
            if (rect.Width <= 0 || rect.Height <= 0) return;
            using (GraphicsPath path = UiDraw.RoundedPath(rect, radius)) g.FillPath(brush, path);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_resourcesDisposed)
            {
                _resourcesDisposed = true;
                AgendaManagerForm.UserAgendaSaved -= UserAgendaSaved;
                if (_service != null) _service.Changed -= ServiceChanged;
                _clickTimer.Stop();
                _animationTimer.Stop();
                _timer.Stop();
                _clickTimer.Dispose();
                _animationTimer.Dispose();
                _timer.Dispose();
                if (_menu != null) { _menu.Dispose(); _menu = null; }
                if (_fTitle != null) _fTitle.Dispose();
                if (_fText != null) _fText.Dispose();
                if (_fSmall != null) _fSmall.Dispose();
                if (_fPercent != null) _fPercent.Dispose();
                if (_fButton != null) _fButton.Dispose();
                if (_art != null) _art.Dispose();
                if (_renderSurface != null)
                {
                    _renderSurface.Dispose();
                    _renderSurface = null;
                }
                if (_layeredSurface != null)
                {
                    _layeredSurface.Dispose();
                    _layeredSurface = null;
                }
            }
            base.Dispose(disposing);
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after,
            int x, int y, int cx, int cy, uint flags);
        private const uint SWP_NOSIZE = 0x0001, SWP_NOACTIVATE = 0x0010, SWP_NOZORDER = 0x0004;

        private static class LayeredNative
        {
            [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
            [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int Cx, Cy; }
            [StructLayout(LayoutKind.Sequential)]
            private struct BLENDFUNCTION
            {
                public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
            }

            [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
            [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr dc);
            [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
            [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
            [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
            [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
            [DllImport("user32.dll", SetLastError = true)]
            private static extern bool UpdateLayeredWindow(IntPtr hWnd, IntPtr dstDc, ref POINT topPos,
                ref SIZE size, IntPtr srcDc, ref POINT srcPoint, int colorKey, ref BLENDFUNCTION blend, uint flags);
            [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO info,
                uint usage, out IntPtr bits, IntPtr section, uint offset);
            [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")] private static extern void CopyMemory(
                IntPtr destination, IntPtr source, IntPtr length);

            [StructLayout(LayoutKind.Sequential)]
            private struct BITMAPINFO
            {
                public uint Size;
                public int Width, Height;
                public ushort Planes, BitCount;
                public uint Compression, SizeImage;
                public int XPelsPerMeter, YPelsPerMeter;
                public uint ColorsUsed, ColorsImportant;
            }

            // 固定尺寸的顶层 DIB 与内存 DC 只创建一次；每帧仅复制预乘 Alpha 像素。
            internal sealed class Surface : IDisposable
            {
                private readonly int _width, _height, _byteCount;
                private IntPtr _memory, _nativeBitmap, _oldBitmap, _bits;

                internal Surface(int width, int height)
                {
                    if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException("width");
                    _width = width;
                    _height = height;
                    _byteCount = checked(width * height * 4);
                    IntPtr screen = GetDC(IntPtr.Zero);
                    if (screen == IntPtr.Zero) throw new InvalidOperationException("Could not acquire the screen DC.");
                    try
                    {
                        _memory = CreateCompatibleDC(screen);
                        if (_memory == IntPtr.Zero) throw new InvalidOperationException("Could not create the layered memory DC.");
                        BITMAPINFO info = new BITMAPINFO
                        {
                            Size = 40,
                            Width = width,
                            Height = -height, // 顶向下，和 Bitmap.LockBits 的行顺序一致。
                            Planes = 1,
                            BitCount = 32,
                            Compression = 0,
                            SizeImage = (uint)_byteCount
                        };
                        _nativeBitmap = CreateDIBSection(screen, ref info, 0, out _bits, IntPtr.Zero, 0);
                        if (_nativeBitmap == IntPtr.Zero || _bits == IntPtr.Zero)
                            throw new InvalidOperationException("Could not create the layered DIB section.");
                        _oldBitmap = SelectObject(_memory, _nativeBitmap);
                        if (_oldBitmap == IntPtr.Zero || _oldBitmap == new IntPtr(-1))
                            throw new InvalidOperationException("Could not select the layered DIB section.");
                    }
                    catch { Dispose(); throw; }
                    finally { ReleaseDC(IntPtr.Zero, screen); }
                }

                internal bool Matches(int width, int height) { return _width == width && _height == height; }

                internal bool Update(IntPtr handle, Bitmap bitmap, Point location)
                {
                    if (_memory == IntPtr.Zero) throw new ObjectDisposedException("LayeredNative.Surface");
                    if (!Matches(bitmap.Width, bitmap.Height)) throw new ArgumentException("Bitmap size does not match the DIB surface.");
                    Rectangle bounds = new Rectangle(0, 0, _width, _height);
                    BitmapData data = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                    try
                    {
                        int rowBytes = checked(_width * 4);
                        if (data.Stride == rowBytes)
                        {
                            CopyMemory(_bits, data.Scan0, new IntPtr(_byteCount));
                        }
                        else
                        {
                            IntPtr source = data.Scan0;
                            IntPtr target = _bits;
                            for (int y = 0; y < _height; y++)
                            {
                                CopyMemory(target, source, new IntPtr(rowBytes));
                                source = IntPtr.Add(source, data.Stride);
                                target = IntPtr.Add(target, rowBytes);
                            }
                        }
                    }
                    finally { bitmap.UnlockBits(data); }

                    POINT top = new POINT { X = location.X, Y = location.Y };
                    POINT sourcePoint = new POINT { X = 0, Y = 0 };
                    SIZE size = new SIZE { Cx = _width, Cy = _height };
                    BLENDFUNCTION blend = new BLENDFUNCTION
                    {
                        BlendOp = 0,
                        BlendFlags = 0,
                        SourceConstantAlpha = 255,
                        AlphaFormat = 1
                    };
                    return UpdateLayeredWindow(handle, IntPtr.Zero, ref top, ref size,
                        _memory, ref sourcePoint, 0, ref blend, 2);
                }

                public void Dispose()
                {
                    if (_memory != IntPtr.Zero && _oldBitmap != IntPtr.Zero && _oldBitmap != new IntPtr(-1))
                        SelectObject(_memory, _oldBitmap);
                    if (_nativeBitmap != IntPtr.Zero) DeleteObject(_nativeBitmap);
                    if (_memory != IntPtr.Zero) DeleteDC(_memory);
                    _bits = _nativeBitmap = _oldBitmap = _memory = IntPtr.Zero;
                }
            }
        }
    }
}
