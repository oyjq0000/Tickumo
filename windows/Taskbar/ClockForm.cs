using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ChinaClock
{
    // ============================ 任务栏时钟 ============================
    internal sealed partial class ClockForm : Form
    {
        private static readonly string[] Weekdays = { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" };
        // 时钟元素的名字形态随系统版本/语言差异很大，不能锚定开头（internal 供自测回归）：
        //   Win11 zh-CN（时间格式仍为 en-US 区域）：“时钟 5:33 PM\n11/19/2026”（带本地化“时钟”前缀，
        //     实测 26200 显示语言切中文后出现——此前只认“系统时钟”，导致 UIA 匹配失败、
        //     永久退回几何兜底，覆盖窗压住音量/网络图标，正是“切中文后图标重叠”的根源）
        //   Win11 zh-TW：“時鐘 …”同形态（未实测，按对称规则一并放行）
        //   Win11 en-US：“Clock 4:18 AM / 11/6/2026”（带本地化“Clock”前缀，实测 26200 en-US）
        //   Win10 22H2 zh-CN：“系统时钟, 17:22, ?2026/?11/?6”（带“系统时钟”前缀）
        //   Win10 en-US：“System clock, 17:22, 11/6/2026”
        //   早期 Win10 / 时间开头形态：“17:22” “19:06:13 星期一”
        // 故允许可选“Clock/System clock/时钟/系統时钟(繁)/系统时钟”标签和分隔符后接时间；
        // 纯日期/通知文本不匹配
        internal static readonly Regex TimeNameRx = new Regex(
            @"^\s*(?:(?:system\s+)?clock|系统时钟|系統時鐘|时钟|時鐘)?\s*[,，;；]?\s*(?:上午|下午|AM|PM)?\s*\d{1,2}:\d{2}",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // 日期行沿用系统短日期格式（与原时钟显示格式一致）
        private string _datePattern = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern;

        private readonly System.Windows.Forms.Timer _uiTimer = new System.Windows.Forms.Timer();  // 秒级刷新文字
        private readonly System.Windows.Forms.Timer _fitTimer = new System.Windows.Forms.Timer(); // 定期重新定位/保持置顶
        private readonly System.Windows.Forms.Timer _bgTimer = new System.Windows.Forms.Timer();  // 低频任务栏底色采样
        // 任务栏激活时 WM_TIMER 可能延迟。后台检查真实窗口状态，只在需要修复时唤醒 UI。
        private volatile bool _keepTopRunning;
        private IntPtr _keepTopHwnd;
        private int _topmostRepairPending;
        // G1：本窗自己作为所有者的模态框打开期间 >0，暂停上面的 C6 自愈（见 RunOwnedModal）
        private int _ownedModalPause;

        private volatile bool _nativeClockHidden; // Windows 已关闭时钟，原位置可能已被托盘图标占用
        private Rectangle _nativeRect;   // 系统时钟区域（物理像素）
        private Rectangle _trayRect;     // 任务栏区域
        private Rectangle _notifyRect;   // 托盘通知区（TrayNotifyWnd）区域：Win11 水平停靠时用作覆盖窗右缘锚点（取不到=空，走旧逻辑）
        private DockEdge _dock = DockEdge.Bottom; // 任务栏停靠边（F1，随 EnsureTrayRect 刷新）
        private Color _bg = SystemColors.Control;
        private int _backgroundSamplePending;
        private bool _lightTaskbar = true;
        private string _timeText = "", _dateText = "", _tzText = "";
        private long _lastStamp = -1, _lastTipMinute = -1;
        private long _tipAgendaRevision = -1;
        private string _timeCore = "", _weekText = ""; // C1：纯时间 / 星期（"  星期X"）。Inline 形态仍拼成 _timeText；Stacked/NoWeek 分行绘制
        private bool _hideDate, _hideTz; // 侧边窄栏放不下的行（F1 宽度自适应；本机时间不上任务栏，见 F2）
        private float _fontScale = 1f, _fontScaleCache = -1f;       // 窄栏时间行缩字号
        private ClockLineMode _lineMode = ClockLineMode.Inline;     // C3：FitToNativeClock 选定的排版形态（初始 Inline=旧行为）
        private string _lastFitSig = "";   // 上次 fit 的输入签名（差值检测用：输入没变就不重算、不动 Bounds）
        private Font _f1, _f2, _f3;
        private ToolTip _tip;            // A2：悬停显示 农历/节日/倒计时
        private string _lastTipText = "";
        private CalendarData.DayInfo _tipDayInfo;
        private TimeZoneInfo _tz2;       // A3：第二时区
        private string _tz2Id = "";
        private int _fontH = -1;
        private CalendarPanel _pressedPanel;
        private MouseButtons _pressedButton;
        private CalendarPanel _panel;
        internal readonly AppUpdates Updates;
        internal bool CheckForUpdates;

        private SettingsForm _settings;                 // C2：设置窗（非模态，单例）
        private DateTime _lastFetchDay = DateTime.MinValue; // B1：每日一次自动更新
        private NotifyIcon _icon;                       // N1：托盘图标（提醒气泡 + 备用菜单入口）
        private readonly List<ReminderNotice> _recentNotices = new List<ReminderNotice>();
        private DateTime _lastNoticeUtc;
        private bool _lastSnoozable, _choosingReminder, _journalWarning;
        private const int HotkeyId = 0xB00C;            // 全局热键 Ctrl+Alt+C
        private const int WM_HOTKEY = 0x0312;
        private const int WM_TIMECHANGE = 0x001E;       // Z2：系统时间/时区被改的广播
        private const int WM_SETTINGCHANGE = 0x001A;    // Z2：系统设置变更广播（含时区）
        private const int WM_POWERBROADCAST = 0x0218, PBT_APMRESUMEAUTOMATIC = 0x0012;
        private readonly ReminderSchedule _reminders;
        private WinEventDelegate _hookProc;  // 保持引用防 GC 回收，否则钩子会失效
        private IntPtr _hookFore = IntPtr.Zero, _hookReorder = IntPtr.Zero;
        private IntPtr _trayHwnd = IntPtr.Zero;
        private readonly uint _msgTaskbarCreated; // explorer 重启广播：托盘图标需重建
        private readonly bool _openPanel;
        private readonly int _openSettingsPage; // Z5：启动直开设置窗的页号（-1=不开；--settings:N 调试入口）
        private readonly bool _openAgendaDemo;
        private readonly bool _openListDemo;
        private readonly bool _openPickerDemo;
        private readonly bool _openDayDetail;
        private readonly bool _openFeishuDemo;
        private readonly bool _openFeishuDemoMore; // V2：--feishu-demo:more
        private readonly bool _openQuotaDemo;
        private QuotaService _quotaService;
        private DesktopOverlayForm _desktopOverlay;
        private bool _quotaDemoDismissed;
        private bool _quotaDemoInitialized;
        private bool _replacingOverlay;
        private bool _overlayFailureNotified;
        private bool _companionDisabledByOverlayFailure;
        private bool _quotaDisabledByOverlayFailure;

        public ClockForm(bool openPanel, int openSettingsPage, bool openAgendaDemo, bool openListDemo, bool openPickerDemo, bool openDayDetail, bool openFeishuDemo, bool openFeishuDemoMore, bool openQuotaDemo)
        {
            _openPanel = openPanel;
            _openSettingsPage = openSettingsPage;
            _openAgendaDemo = openAgendaDemo;
            _openListDemo = openListDemo;
            _openPickerDemo = openPickerDemo;
            _openDayDetail = openDayDetail;
            _openFeishuDemo = openFeishuDemo;
            _openFeishuDemoMore = openFeishuDemoMore;
            _openQuotaDemo = openQuotaDemo;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            Icon = AppIcon.Shared;          // Alt-Tab 处显示品牌图标

            Updates = new AppUpdates(this);
            Settings.Load(); // 全局设置（settings.ini）
            _reminders = new ReminderSchedule(new ReminderJournal(Path.Combine(AgendaStore.DataDir, "reminders.tsv")), ShowNotices);
            CalDavSync.Initialize();
            CalDavSync.ApplyUi = RefreshSubscriptions;
            // 飞书状态仅显示通知，不写入日程历史。
            // 日程变更后重载缓存并刷新面板（面板开着时重开一次即生效）
            FeishuSync.Notify = delegate(string title, string text) { ShowReminder(title, text); };
            FeishuSync.ApplyUi = delegate
            {
                AgendaStore.Reload();
                RefreshSettings();
            };
            BuildMenu();
            _tip = new ToolTip { InitialDelay = 400, ReshowDelay = 1000, ShowAlways = true };
            UpdateTime(DateTime.UtcNow);
            _msgTaskbarCreated = RegisterWindowMessage("TaskbarCreated");

            // 额度预览是独立的轻量演示：不创建第二个任务栏时钟，也不添加第二个托盘图标。
            // 正常模式仍由主菜单/设置启用同一个悬浮助手。
            if (!_openQuotaDemo) WireTrayIcon();

            _uiTimer.Tick += delegate { RefreshClock(); };
            _fitTimer.Interval = 4000;
            _fitTimer.Tick += delegate
            {
                string warning = Settings.TakePersistenceWarning();
                if (!string.IsNullOrEmpty(warning)) ShowReminder("设置文件需要检查", warning);
                PollSystemZoneFromUi(); // Z2：跟随系统时轮询 Windows 时区是否被改
                FitToNativeClock(Rectangle.Empty);
                if (!TaskbarLayout.PretendDock.HasValue) ReprobeAsync(false); // 失败自动重试/定期刷新
            };
            _bgTimer.Interval = 15000;
            _bgTimer.Tick += delegate
            {
                SampleBackgroundAsync();
                MaybeDailyFetch();
                CheckAgenda();
                CalendarSync.MaybePoll(this);
                if (CheckForUpdates) Updates.Check(false);
            };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void SetVisibleCore(bool value)
        {
            // 演示入口只显示独立悬浮窗。隐藏主窗会跳过 OnLoad，因此必须先主动初始化预览。
            if (_openQuotaDemo)
            {
                // Application.Run 的主窗即使不可见也必须有句柄：否则悬浮窗关闭后的
                // BeginInvoke(Close) 会失败，Close/FormClosed 清理和消息循环退出都不会发生。
                if (!IsHandleCreated) CreateHandle();
                if (value) InitializeQuotaDemo();
                base.SetVisibleCore(false);
                return;
            }
            base.SetVisibleCore(value);
        }

        private void InitializeQuotaDemo()
        {
            if (_quotaDemoInitialized) return;
            _quotaDemoInitialized = true;
            SyncDesktopOverlay();
            if (_openSettingsPage >= 0) ShowSettings(_openSettingsPage);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Interlocked.Exchange(ref _keepTopHwnd, Handle);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            RestoreWideClock();
            Interlocked.Exchange(ref _keepTopHwnd, IntPtr.Zero);
            Interlocked.Exchange(ref _topmostRepairPending, 0);
            base.OnHandleDestroyed(e);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (_keepTopRunning) RefreshClock();
        }

        private void RefreshClock()
        {
            _uiTimer.Stop();
            if (!Visible || !IsHandleCreated || !IsWindowVisible(Handle)) return;
            DateTime utc = DateTime.UtcNow;
            long previousStamp = _lastStamp;
            UpdateTime(utc);
            // 自定义格式可能含秒；系统短格式只有确知不含秒时才用分钟节拍。
            bool seconds = Settings.CompactClock || Settings.ShowSeconds || !string.IsNullOrEmpty(Settings.CustomTimeFormat)
                || CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.IndexOf('s') >= 0;
            long period = seconds ? TimeSpan.TicksPerSecond : TimeSpan.TicksPerMinute;
            // 以刚绘制的时刻为准。若渲染或消息循环已经跨界，下一拍立即补上。
            long next = utc.Ticks - utc.Ticks % period + period;
            long untilNext = (next - DateTime.UtcNow.Ticks) / TimeSpan.TicksPerMillisecond;
            _uiTimer.Interval = (int)Math.Max(20, Math.Min(untilNext, period / TimeSpan.TicksPerMillisecond));
            _uiTimer.Start();
            // Fit 也会检查计时器是否运行，先启动再排版，避免在恢复时重入 RefreshClock。
            if (Settings.CompactClock && previousStamp != _lastStamp) FitToNativeClock(Rectangle.Empty);
        }

        // explorer 重启时系统广播 TaskbarCreated：旧托盘图标随之消失且 NotifyIcon
        // 不会自动恢复，必须重建（此前无监听，重启 explorer 后托盘图标永久丢失）。
        // 另处理全局热键 WM_HOTKEY（Ctrl+Alt+C 开/关日历面板），
        // 以及 Z2 的 WM_TIMECHANGE/WM_SETTINGCHANGE（跟随系统时区变化）
        protected override void WndProc(ref Message m)
        {
            // C6 自愈：时钟窗是 NOACTIVATE 速览入口，设计上永不参与模态链、永不
            // 该被禁用——实测飞书弹窗链（设置窗 Show() 无 owner → 弹窗 ShowDialog
            // 禁 owner）打开后本窗被外部 EnableWindow(false)（WinForms 模态禁用的
            // 范围问题，代码内无任何显式禁用），禁用窗收不到全部鼠标消息 → 点时钟
            // "没反应"。v1 用 Control.Enabled 判断失效：那是 WinForms 内部缓存位，
            // 感知不到 Win32 层的外部禁用——必须查真实禁用位 IsWindowEnabled。
            // 非输入消息（WM_TIMER/WM_PAINT，时钟每秒重绘）仍会送达禁用窗，
            // 借它们检测恢复，延迟最多约 1 秒。
            // 例外（G1）：本窗自己作为所有者打开的模态框（RunOwnedModal 的两个调用点：
            // 稍后提醒选择框、悬浮窗失败提示框）打开期间 _ownedModalPause > 0，跳过自愈——
            // 模态机制此刻禁用本窗是刻意的，自愈会把对话框变成假模态（时钟仍可点开
            // 月历/菜单，对话框被压到下面）。对话框关闭后 WinForms 会恢复本窗启用位，
            // 暂停计数同时归零，外部禁用照常在约 1 秒内自愈。
            if (_ownedModalPause == 0 && !IsWindowEnabled(Handle) && !IsDisposed && !Disposing)
            {
                EnableWindow(Handle, true);
            }
            if (_msgTaskbarCreated != 0 && m.Msg == (int)_msgTaskbarCreated)
            {
                RestoreWideClock();
                RecreateTrayIcon();
                _nativeRect = Rectangle.Empty;
                _lastFitSig = "";
                FitToNativeClock(Rectangle.Empty);
                WatchTray();
                ReprobeAsync(true);
            }
            else if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HotkeyId) SmartPanelToggle(); // C6：弹窗组开着优先拉回
            else if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == PeekHotkeyId) ToggleWidgetPeek();
            else if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == QuickHotkeyId) ShowQuickEntry();
            else if (m.Msg == WM_POWERBROADCAST && m.WParam.ToInt32() == PBT_APMRESUMEAUTOMATIC && _keepTopRunning)
            {
                PollSystemZoneFromUi();
                RefreshClock();
                CheckAgenda();
            }
            else if (m.Msg == 0x007E && _keepTopRunning) Recalibrate(); // WM_DISPLAYCHANGE
            else if (m.Msg == WM_TIMECHANGE || m.Msg == WM_SETTINGCHANGE)
            {
                PollSystemZoneFromUi(); // Z2
                if (_keepTopRunning && m.Msg == WM_SETTINGCHANGE)
                {
                    _datePattern = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern;
                    _lastProbeAt = DateTime.MinValue;
                    _lastStamp = -1;
                }
                if (m.Msg == WM_SETTINGCHANGE && _keepTopRunning && _trayHwnd != IntPtr.Zero &&
                    !TaskbarLayout.PretendDock.HasValue && TaskbarLayout.NativeClockHidden() != _nativeClockHidden)
                    Recalibrate();
                if (m.Msg == WM_TIMECHANGE && _keepTopRunning && Visible)
                {
                    _lastStamp = _lastTipMinute = -1;
                    RefreshClock();
                    CheckAgenda();
                }
            }
            base.WndProc(ref m);
        }

        // Z2：「跟随系统」勾选时感知 Windows 时区变化——两条系统广播即时触发 + 4 秒
        // 定时器兜底轮询（广播不含时区变更的场合也覆盖）；检测到切换后 RefreshSettings
        // 重算时钟文本/面板/提醒
        private void PollSystemZoneFromUi()
        {
            if (!MainClock.FollowSystem) return; // 含旧版 MainTzId=Local 别名，与 Zone 判定同源
            try
            {
                if (MainClock.PollSystemZone()) RefreshSettings();
            }
            catch { }
        }

        private void WireTrayIcon()
        {
            _icon = new NotifyIcon();
            _icon.Icon = AppIcon.Shared;
            _icon.Text = Brand.FullName + " · 日历";
            _icon.Visible = true;
            // C6：托盘图标左键单击 = 时钟左键同语义（经 DispatchClick：弹窗组开着
            // 先拉回、否则按用户映射动作）。Win11 explorer 会对任务栏时钟区域的
            // 左键做系统级抢占（打开通知中心），覆盖窗经常收不到——托盘图标由
            // explorer 转发 Click 事件、不经任务栏时钟区域路由，100% 可达
            _icon.MouseDown += delegate(object sender, MouseEventArgs e) { RememberPanel(e.Button); };
            _icon.MouseClick += delegate(object sender, MouseEventArgs e) {
                if (e.Button == MouseButtons.Left) DispatchRelease(e.Button, Settings.ClickActionLeft);
            };
            _icon.ContextMenuStrip = ContextMenuStrip;
            _icon.BalloonTipClicked += delegate
            {
                // 日程提醒气泡点击 = 稍后提醒（5 分钟后重弹）；其余气泡打开日历面板。
                // 用显式 snoozable 标记而非标题字符串匹配（审查 T09）
                if (_lastSnoozable) SnoozeReminder();
                else if (_panel == null || _panel.IsDisposed || !_panel.Visible) TogglePanel();
            };
        }

        private void RecreateTrayIcon()
        {
            try
            {
                if (_icon != null) { _icon.Visible = false; _icon.Dispose(); }
            }
            catch { }
            try { WireTrayIcon(); } catch { }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80;        // WS_EX_TOOLWINDOW：不进任务栏/Alt+Tab，Win+D 也不影响
                cp.ExStyle |= 0x8;         // WS_EX_TOPMOST
                cp.ExStyle |= 0x08000000;  // WS_EX_NOACTIVATE：点击不抢焦点
                return cp;
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (_openQuotaDemo)
            {
                InitializeQuotaDemo();
                return;
            }
            // 先按几何估算立即定位显示（Empty 不入库，仅兜底展示）；实测矩形稍后在
            // 后台线程补一次微调，失败时 fitTimer 周期重试，成功后每 5 分钟刷新
            FitToNativeClock(Rectangle.Empty);
            _fitTimer.Start();
            _bgTimer.Start();
            ApplyBackground(ThemeBaseColor());
            HolidayFeed.LoadCache(); // 离线先用缓存
            MaybeDailyFetch();

            if (!TaskbarLayout.PretendDock.HasValue) // 调试模式（--pretend-dock）跳过实测，纯几何验证
                ReprobeAsync(true);

            // 前台切换或任务栏 Z 序变化时，立即同步全屏隐藏和任务栏时钟的层级。
            _trayHwnd = FindWindow("Shell_TrayWnd", null);
            _hookProc = WinEventProc;
            _hookFore = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _hookProc, 0, 0, WINEVENT_OUTOFCONTEXT);
            _hookReorder = SetWinEventHook(EVENT_OBJECT_REORDER, EVENT_OBJECT_REORDER, IntPtr.Zero, _hookProc, 0, 0, WINEVENT_OUTOFCONTEXT);
            ReapplyHotkey();

            // 任务栏移动时密集采样；稳定后每 100ms 检查全屏、显隐和层级。
            _keepTopRunning = true;
            WatchTray();
            System.Threading.Thread t = new System.Threading.Thread(KeepTopLoop);
            t.IsBackground = true;
            t.Start();
        }

        private void KeepTopLoop()
        {
            Rectangle previous = Rectangle.Empty;
            int burst = 0, lastCheck = Environment.TickCount;
            while (_keepTopRunning)
            {
                Thread.Sleep(burst > 0 ? 8 : 32);
                if (burst > 0) burst--;
                if (!_keepTopRunning || Interlocked.CompareExchange(ref _topmostRepairPending, 0, 0) != 0) continue;
                IntPtr hwnd = Interlocked.CompareExchange(ref _keepTopHwnd, IntPtr.Zero, IntPtr.Zero);
                if (hwnd == IntPtr.Zero) continue;
                RECT r;
                var tray = _trayHwnd;
                Rectangle sample = tray != IntPtr.Zero && GetWindowRect(tray, out r)
                    ? Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom) : Rectangle.Empty;
                if (sample != previous)
                {
                    previous = sample;
                    burst = 24;
                }
                else
                {
                    if (unchecked(Environment.TickCount - lastCheck) < 100) continue;
                    lastCheck = Environment.TickCount;
                    bool visible = IsWindowVisible(hwnd);
                    bool hide = _nativeClockHidden || _trayHidden || IsFullscreenOnWindowScreen(hwnd, GetForegroundWindow());
                    if (hide ? !visible : visible && IsWindowEnabled(hwnd) && !NeedsTopmostRepair(hwnd)) continue;
                }
                Interlocked.Exchange(ref _topmostRepairPending, 1);
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        try
                        {
                            UpdateClockVisibility(GetForegroundWindow());
                        }
                        finally { Interlocked.Exchange(ref _topmostRepairPending, 0); }
                    });
                }
                catch (InvalidOperationException) { Interlocked.Exchange(ref _topmostRepairPending, 0); }
            }
        }

        private void WinEventProc(IntPtr hHook, int evt, IntPtr hwnd, int idObject, int idChild, int dwEventThread, int dwmsEventTime)
        {
            // 前台切换（点任务栏、开关托盘浮层都会触发）或任务栏自身 Z 序变化
            if (evt == LocationChange && hwnd == _wideBridge && hwnd != IntPtr.Zero && idObject == 0 &&
                _keepTopRunning && !BridgeMatches(hwnd, TryTrayRect(), _wideShift))
            {
                FitToNativeClock(Rectangle.Empty);
                return;
            }
            if (evt != EVENT_SYSTEM_FOREGROUND && hwnd != _trayHwnd) return;
            if (evt == LocationChange && (idObject != 0 || idChild != 0)) return;
            UpdateClockVisibility(GetForegroundWindow());
        }

        private void UpdateClockVisibility(IntPtr foreground)
        {
            if (!_keepTopRunning || IsDisposed || Disposing || !IsHandleCreated) return;
            IntPtr hwnd = Handle;
            if (_nativeClockHidden || !SyncTray(hwnd) || IsFullscreenOnWindowScreen(hwnd, foreground))
            {
                _wideSuspended = true;
                RestoreWideClock();
                if (!IsWindowVisible(hwnd)) return;
                HideTip();
                _uiTimer.Stop();
                // 保留主窗口与消息循环，只隐藏覆盖层。
                ShowWindow(hwnd, SW_HIDE);
                return;
            }

            if (_wideSuspended)
            {
                _wideSuspended = false;
                if (Settings.WideClock && !_nativeRect.IsEmpty)
                {
                    // 在重新显示前按当前任务栏位置布局，避免旧覆盖窗压住已归位的图标。
                    FitToNativeClock(Rectangle.Empty);
                    return;
                }
            }
            if (!Visible) Show();
            // G1：与 WndProc 的 C6 自愈同步暂停，否则本窗自己的模态框一激活
            // （前台切换 WinEvent）就会被这里重新启用，模态性仍旧失效。
            if (_ownedModalPause == 0 && !IsWindowEnabled(hwnd)) EnableWindow(hwnd, true);
            if (!IsWindowVisible(hwnd)) ShowWindow(hwnd, SW_SHOWNOACTIVATE);
            // Show() 的 VisibleChanged 可能早于原生窗口可见，此时 RefreshClock 会提前返回。
            // 两条显示路径都结束后再检查计时器，避免停在全屏前的时间，也不打断正常节拍。
            if (!_uiTimer.Enabled) RefreshClock();
            if (NeedsTopmostRepair(hwnd))
                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        internal static bool IsFullscreenOnWindowScreen(IntPtr clock, IntPtr foreground)
        {
            if (foreground == IntPtr.Zero || foreground == clock) return false;
            Rectangle screen = Screen.FromHandle(clock).Bounds;

            // 游戏或播放器自有的弹窗拿到焦点时，沿所有者链检查仍在全屏的窗口。
            IntPtr window = foreground;
            for (int depth = 0; window != IntPtr.Zero && depth < 8; depth++, window = GetWindow(window, GW_OWNER))
            {
                if (IsFullscreenWindow(window, screen)) return true;
            }
            return false;
        }

        private static bool IsFullscreenWindow(IntPtr hwnd, Rectangle screen)
        {
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return false;
            var info = new WINDOWINFO { Size = WindowInfoSize };
            if (!GetWindowInfo(hwnd, ref info)) return false;

            // 参照 Windows 任务栏：客户区覆盖整屏才视为全屏，避免把最大化窗口的外边框算进去。
            RECT client = info.Client;
            if (!Rectangle.FromLTRB(client.Left, client.Top, client.Right, client.Bottom).Contains(screen))
            {
                RECT frame = info.Window;
                int state;
                if (!Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom).Contains(screen)
                    || SHQueryUserNotificationState(out state) != 0 || state != QUNS_RUNNING_D3D_FULL_SCREEN)
                    return false;
            }

            int cloaked;
            return hwnd != GetDesktopWindow() && hwnd != GetShellWindow() && GetProp(hwnd, "NonRudeHWND") == IntPtr.Zero
                && (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out cloaked, sizeof(int)) != 0 || cloaked == 0);
        }

        private static bool NeedsTopmostRepair(IntPtr hwnd)
        {
            // WS_EX_TOPMOST 仍可能被放到同层任务栏后。沿实际 Z 序查找与时钟重叠的可见窗口。
            if ((GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0) return true;
            IntPtr above = GetWindow(hwnd, GW_HWNDPREV);
            if (above == IntPtr.Zero) return false;
            RECT clock;
            if (!GetWindowRect(hwnd, out clock)) return true;
            for (int count = 0; above != IntPtr.Zero; count++, above = GetWindow(above, GW_HWNDPREV))
            {
                // 枚举期间 Z 序可能变化；无法确认时仍走原来的置顶操作。
                if (count == 64 || above == hwnd) return true;
                if (!IsWindowVisible(above)) continue;
                RECT other;
                if (!GetWindowRect(above, out other)) continue;
                if (other.Left >= clock.Right || other.Right <= clock.Left
                    || other.Top >= clock.Bottom || other.Bottom <= clock.Top) continue;
                int cloaked;
                if (DwmGetWindowAttribute(above, DWMWA_CLOAKED, out cloaked, sizeof(int)) != 0 || cloaked == 0)
                    return true;
            }
            return false;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_openQuotaDemo) return; // InitializeQuotaDemo 已显示悬浮预览及可选设置页；不启动任务栏逻辑。
            IcsSubscriptions.Changed += RefreshSubscriptions;
            IcsSubscriptions.Initialize(this);
            UpdateClockVisibility(GetForegroundWindow());
            RefreshClock();
            // 先完成所有常驻窗口的句柄创建和置顶，再打开需要焦点的月历或设置。
            // 否则 Form.CreateHandle 设置 TopMost 时可能在月历首次绘制前同步触发失焦。
            if (Settings.CompanionEnabled || Settings.QuotaEnabled) SyncDesktopOverlay();
            SyncWidgets();
            if (_openPanel) TogglePanel();
            if (_openSettingsPage >= 0) ShowSettings(_openSettingsPage); // Z5：--settings:N 直开指定页
            if (_openAgendaDemo)
            {
                TogglePanel(); // 日程编辑窗视觉测试入口：面板 + 当天编辑器
                if (_panel != null)
                    _panel.OpenAgenda(MainClock.Now.Date);
            }
            if (_openListDemo)
            {
                TogglePanel(); // 近期日程列表视觉测试入口
                if (_panel != null) _panel.ToggleList();
            }
            if (_openPickerDemo)
            {
                TogglePanel(); // 年月选择器视觉测试入口
                if (_panel != null) _panel.OpenPickerDemo();
            }
            if (_openDayDetail)
            {
                TogglePanel(); // 日期详情卡片视觉测试入口（F1）
                if (_panel != null) _panel.OpenCard(MainClock.Now.Date);
            }
            if (_openFeishuDemo)
            {
                // U6：飞书同步弹窗视觉验证入口（scripts/feishu-shots.ps1 用）。非模态打开；
                // 手动定位到主屏工作区中部——CenterParent 会把弹窗中心对到本时钟所在的任务栏
                // 区域，置顶保持循环会把时钟画到弹窗上层，截图会被盖住
                try
                {
                    FeishuSyncForm f = new FeishuSyncForm();
                    if (_openFeishuDemoMore) f.OpenMore(); // V2：--feishu-demo:more 展开「更多」折叠区
                    f.StartPosition = FormStartPosition.Manual;
                    Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                    f.Location = new Point(wa.Left + (wa.Width - f.Width) / 2, wa.Top + Math.Max(0, (wa.Height - f.Height) / 2));
                    f.Show(); // 非 owned：owned 弹窗不出现在 UIA 根子项里（截图脚本按窗口名查找会失败）
                }
                catch { }
            }
            CheckReminders(); // 启动即检查一次当天日程（带时间的到点后由 15s 定时器补发）
            SampleBackgroundAsync(); // 首次显示后立刻按"可见状态"重新采底色（不等 15s 定时器）
        }

        internal bool CalendarHotkeyUnavailable { get; private set; }

        private void ReapplyHotkey()
        {
            if (!IsHandleCreated) return;
            CalendarHotkeyUnavailable = false;
            try { UnregisterHotKey(Handle, HotkeyId); } catch { }
            if (Settings.HotkeyEnabled)
            {
                try { CalendarHotkeyUnavailable = !RegisterHotKey(Handle, HotkeyId, 0x1 | 0x2 | 0x4000, (uint)'C'); }
                catch { CalendarHotkeyUnavailable = true; }
            }
        }

        private void CheckAgenda()
        {
            bool changed = AgendaStore.CheckExternalChange();
            if (changed && _panel != null && !_panel.IsDisposed) _panel.RefreshAgenda();
            if (changed) UpdateWidgetData();
            CheckReminders();
        }

        private void CheckReminders()
        {
            try
            {
                _reminders.Check(DateTime.UtcNow, MainClock.Zone, Settings.RemindAdvanceMinutes);
            }
            catch { }
        }

        // NotifyIcon 的点击事件不携带原通知标识。短时间内有多条时让用户明确勾选。
        private void ShowNotices(List<ReminderNotice> batch)
        {
            DateTime now = DateTime.UtcNow;
            if (now - _lastNoticeUtc > TimeSpan.FromMinutes(5)) _recentNotices.Clear();
            _lastNoticeUtc = now;
            foreach (var notice in batch)
            {
                _recentNotices.RemoveAll(i => i.Id == notice.Id);
                _recentNotices.Add(notice);
            }
            string title = batch.Count == 1 ? batch[0].Title : "日程提醒 " + batch.Count + " 项";
            if (batch.TrueForAll(n => n.AllDay)) title = "今日日程 " + batch.Count + " 项";
            if (_recentNotices.Count > 1) title += " · 点击选择稍后提醒";
            if (_reminders.Journal.SaveFailed) title += " · 未保存提醒状态";
            ShowReminder(title, ReminderSchedule.Summary(batch), true);
        }

        // G1：以本窗为所有者的模态框打开期间暂停 C6 自愈，保住对话框的真模态性
        //（见 WndProc 例外说明）。计数器允许嵌套（模态框开着时再弹一层）；finally
        // 保证异常路径一定复位，暂停结束后外部禁用照常自愈。
        private TResult RunOwnedModal<TResult>(Func<TResult> show)
        {
            Interlocked.Increment(ref _ownedModalPause);
            try { return show(); }
            finally { Interlocked.Decrement(ref _ownedModalPause); }
        }

        private void SnoozeReminder()
        {
            if (_choosingReminder || _recentNotices.Count == 0) return;
            var choices = new List<ReminderNotice>(_recentNotices);
            if (choices.Count > 1)
            {
                _choosingReminder = true;
                try
                {
                    using (var dialog = new ReminderChoiceDialog(choices))
                    {
                        if (RunOwnedModal(() => dialog.ShowDialog(this)) != DialogResult.OK) return;
                        choices = dialog.Choices;
                    }
                }
                finally { _choosingReminder = false; }
            }
            _reminders.Journal.Snooze(choices, DateTime.UtcNow);
            foreach (var item in choices) _recentNotices.Remove(item);
            if (_reminders.Journal.SaveFailed && !_journalWarning)
            {
                _journalWarning = true;
                ShowReminder("稍后提醒仅在本次运行生效", "无法保存提醒状态，请检查数据目录权限。");
            }
        }

        private void ShowReminder(string title, string text)
        {
            ShowReminder(title, text, false);
        }

        // snoozable=true 的气泡（日程提醒类）点击后可"稍后"；同步状态等通知不进入该语义
        private void ShowReminder(string title, string text, bool snoozable)
        {
            _lastSnoozable = snoozable;
            if (snoozable && Settings.ReminderHistoryEnabled)
                AppendReminderHistory(AgendaStore.DataDir, title, text);
            try
            {
                if (snoozable && _desktopOverlay != null && !_desktopOverlay.IsDisposed)
                    _desktopOverlay.NotifyReminder();
            }
            catch { }
            try
            {
                _icon.BalloonTipTitle = title;
                _icon.BalloonTipIcon = ToolTipIcon.Info;
                _icon.BalloonTipText = text;
                _icon.ShowBalloonTip(6000);
            }
            catch { }
        }

        // Optional notification history is separate from the persistent snooze journal.
        internal static void AppendReminderHistory(string directory, string title, string text)
        {
            string path = Path.Combine(directory, "reminder-log.txt");
            string row = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                + " [" + title + "] " + text;
            row = row.Replace("\r", " ").Replace("\n", " / ");
            if (row.Length > 2048) row = row.Substring(0, 2048) + "…";
            try
            {
                var file = new FileInfo(path);
                if (file.Exists && file.Length >= 1024 * 1024)
                {
                    string previous = path + ".1";
                    if (File.Exists(previous)) File.Replace(path, previous, null);
                    else File.Move(path, previous);
                }
                File.AppendAllText(path, row + Environment.NewLine);
            }
            catch (IOException) { } // A locked history file must not suppress a notification.
            catch (UnauthorizedAccessException) { }
        }

        // B1：每个自然日自动拉一次假日数据（后台线程，失败静默）。
        // "今天"用主时区判定（与日历面板/提醒一致；本机时区≠主时区跨日时不误判）
        private void MaybeDailyFetch()
        {
            if (!Settings.AutoFetchHolidays) return;
            DateTime today = MainClock.Now.Date;
            if (_lastFetchDay == today) return;
            _lastFetchDay = today;
            HolidayFeed.FetchAsync(null, today);
        }

        // C2：设置窗（非模态单例——模态会卡住 UI 线程上的秒级时钟刷新）
        private void ShowSettings()
        {
            ShowSettings(0);
        }

        // Z5：可带初始页号（--settings:N 调试入口）；窗已开时仅激活，保持用户所在页
        private void ShowSettings(int startPage)
        {
            HideTip(); // 设置窗盖住时钟上方区域，先收掉悬停提示避免叠在设置窗上
            if (_settings == null || _settings.IsDisposed)
            {
                _settings = new SettingsForm(this, startPage);
                _settings.Show();
            }
            else
            {
                RaiseSettings();
            }
        }

        // C6：把弹窗组拉回最前。设置窗与弹窗已整体去置顶（可被浏览器等覆盖），
        // 再点时钟必须能可靠带回——Activate 对"本进程非前台"可能只闪任务栏，
        // 先临时置顶再撤回是最稳的 z 顶手段，拉回后仍保持可被覆盖的语义。
        // 设置窗上有模态/owned 弹窗时（设置窗此时被禁用），沿 owned 链找到最末端
        // 弹窗拉回：只拉设置窗的话弹窗会重新盖住它，看起来还是没响应
        private void RaiseSettings()
        {
            if (_settings == null || _settings.IsDisposed) return;
            Form f = _settings;
            // 遮罩在弹窗加载时才挂到同一个 owner，常是 OwnedForms 的最后一项。
            // 每一层都只拉回实际窗口，否则置顶遮罩会盖住弹窗的关闭按钮。
            while (true)
            {
                Form child = Array.FindLast(f.OwnedForms, owned => owned.Visible && !(owned is ThemedDialog.DialogShade) &&
                    !(f == _settings && owned is CalendarPanel));
                if (child == null) break;
                f = child;
            }
            f.TopMost = true;  // 拉 TOPMOST 层级：必然到达所有普通窗口之上（不受前台锁定限制）
            f.Activate();      // 拿前台（点击时钟已给本进程前台权限；拿不到也已在 z 顶）
            f.TopMost = false; // 回普通层级顶部：仍保持可被其他应用覆盖
        }

        // C6：面板开关 + 弹窗组拉回二合一（热键 Ctrl+Alt+C 用）——弹窗组开着先拉回，
        // 否则按原语义开/关日历面板
        private void SmartPanelToggle()
        {
            if (_settings != null && !_settings.IsDisposed) { RaiseSettings(); return; }
            TogglePanel();
        }

        // ---- 定位：找到系统时钟并覆盖 ----

        // 供设置窗「时钟」页调用：重新对位覆盖窗并重探任务栏（原右键菜单「重新校准位置」）
        internal void Recalibrate()
        {
            _wideFailed = false;
            _lastFitSig = "";
            _probeRetries = 0;
            _lastProbeAt = DateTime.MinValue;
            FitToNativeClock(Rectangle.Empty);
            ReprobeAsync(true);
        }

        // r 为空时使用缓存位置或几何估算
        private void FitToNativeClock(Rectangle r)
        {
            EnsureTrayRect();
            FitClockRect(r, _trayHwnd != IntPtr.Zero && !TaskbarLayout.PretendDock.HasValue &&
                TaskbarLayout.NativeClockHidden());
        }

        private void FitClockRect(Rectangle r, bool hidden)
        {
            if (hidden != _nativeClockHidden)
            {
                _nativeClockHidden = hidden;
                _nativeRect = _anchorTray = _anchorClock = Rectangle.Empty;
                _lastFitSig = "";
                _lastProbeAt = DateTime.MinValue;
            }
            if (hidden)
            {
                RestoreWideClock();
                // 任务栏仍在，保留托盘菜单、热键和提醒。启动时避免先闪出覆盖窗。
                if (!_keepTopRunning) Bounds = new Rectangle(-32000, -32000, 1, 1);
                UpdateClockVisibility(GetForegroundWindow());
                return;
            }
            if (TaskbarLayout.PretendDock.HasValue) r = GeometricGuess(); // 调试模式：纯几何定位，不用 UIA 实测
            else if (r.IsEmpty) r = _nativeRect.IsEmpty ? GeometricGuess() : _nativeRect;
            else _nativeRect = r;
            r = WideClockRect(r);
            if (r.IsEmpty || _trayRect.IsEmpty) return;

            // 差值检测：输入没变就不重算。fitTimer 每 4s 调一次，绝大多数时候输入完全相同
            // （矩形/任务栏/停靠边/右锚锚点/四段文本都没动），早退可省下 5 档字体测量。
            // 签名覆盖实测矩形、任务栏矩形、停靠边、右锚锚点、显示文本与字号设置。
            string sig = r.X + "," + r.Y + "," + r.Width + "," + r.Height
                + "|" + _trayRect.X + "," + _trayRect.Y + "," + _trayRect.Width + "," + _trayRect.Height
                + "|" + (int)_dock
                + "|" + _notifyRect.X + "," + _notifyRect.Y + "," + _notifyRect.Width + "," + _notifyRect.Height
                + "|" + Settings.ClockFontSize + "|" + Settings.CompactClock
                + "|" + Settings.ClockFont + "|" + Settings.ClockBold + "|" + Settings.ClockTimePixels
                + "|" + Settings.ClockDatePixels + "|" + Settings.ClockWidth + "|" + Settings.ClockOffset
                + "|" + Settings.CompactTime + "|" + Settings.CompactDate
                + (Settings.CompactClock ? "|" + _compactNow.ToString("yyyyMMddHHmm") : "")
                + "|" + _timeCore + "|" + _weekText + "|" + _timeText + "|" + _dateText + "|" + _tzText;
            if (sig == _lastFitSig) { UpdateClockVisibility(GetForegroundWindow()); return; }
            _shortTime = "";

            bool vertical = _dock == DockEdge.Left || _dock == DockEdge.Right;
            // 侧边窄栏的可用宽度；Win11 水平停靠同样限宽——上限=原生钟左缘到屏幕右缘
            // （内容过宽时向右扩盖铃带、不压左侧图标，见 FitTarget；放不下先缩字号/藏行）
            int maxW;
            if (vertical) maxW = _trayRect.Width - 6;
            else if (!TaskbarLayout.Win10StyleTaskbar)
                maxW = Math.Max(60, (_trayRect.Right - 2) - (r.Left - 4));
            else
            {
                // Win10 水平：右侧是操作中心按钮、不能像 Win11 那样向右扩盖铃带，可用宽度
                // 就只有原生钟槽位本身（+10 与下方 w 的下限 r.Width+10 一致，下限不被卡）。
                // 此前 int.MaxValue 让排版阶梯永远命中 Inline@1.0，秒+星期行右锚后向左扩
                // 60-70px，盖掉输入指示器旁的应用图标（实测 19045 zh-CN：1725-1840
                // 槽位被扩到约 1660-1844）。限宽后 Inline 放不下自动降级 Stacked/NoWeek
                // （星期仍在悬停提示与日历面板），覆盖窗最左只到原生钟左缘附近，不压托盘图标。
                maxW = Math.Max(60, r.Width + 10);
            }

            if (_wideShift > 0) maxW = _trayRect.Right - r.Left + 4;
            _coverWidth = _wideShift > 0 ? maxW : Math.Max(1, Math.Min(maxW, r.Width + 10));
            if (Settings.ClockWidth > 0) maxW = Math.Min(maxW, Settings.ClockWidth);
            // F1：窄栏宽度自适应——放不下的行隐藏（时间行必须保留），仍超宽则缩字号。
            // 缩字号/藏行的宽度阈值留白必须与下方 w 的 padding 完全一致：FitTarget 左移钳制的
            // 容纳上限恰为 maxW（=屏幕右缘-2 减 原生钟左缘-4），若阈值用更小的 +14，
            // 末轮字号可能比预算宽 2px，左移被拒回退右锚，正好压住音量按钮
            // （实测 26200 zh-CN：s1=100 时 114≤115 过检 → w=116 被拒 → 左缘 1764 压音量）。
            // C3：在此之上叠加“先缩字号、再换排版形态”的阶梯——原则：Inline（时间+星期
            // 同一行，现状形态）在 scale∈{1.00,0.95,0.90,0.85,0.80} 任一档放得下就绝不
            // 切换形态，宽槽位 1.00 直接命中、行为与旧版完全一致；只有 Inline 全部档位
            // 都放不下才降级 Stacked（时间/星期/日期三行，优效日历 Win11 专家模式同款
            // 思路：窄槽位优先保证可读而非把两行硬缩小），连 Stacked 都不行再 NoWeek
            // （去星期两行，星期仍在悬停提示与日历面板），最后才回旧版“-0.08 逐步缩到
            // 0.55”兜底——任何环境下都不比旧版差。
            bool timeOnly = _weekText.Length == 0 && _dateText.Length == 0 && _tzText.Length == 0;
            // 纯时间的手动大字号优先使用两侧留白，文字和覆盖窗仍受原有槽位宽度约束。
            int padding = timeOnly ? 16 - 6 * Settings.ClockFontSize : 16;
            int h = r.Height + 4;
            if (!vertical) h = Math.Min(h, _trayRect.Height - 2); // Win11 原生钟矩形=任务栏全高，+4 会顶出屏幕下缘
            _hideDate = _hideTz = false;

            // Stacked 的高度预算：水平停靠上下各留 2px（h-4）；垂直停靠按需加高、钳在
            // 任务栏内（见下 total 分支），预算再扣 4px 边距（total+4 与钳制值对齐）
            int maxHeight = vertical ? Math.Max(0, _trayRect.Height - 12) : Math.Max(0, h - 4);
            if (Settings.CompactClock)
            {
                int compactWidth = Settings.ClockWidth > 0 ? Math.Max(1, maxW) : _coverWidth;
                // 紧凑双行只有两行，上下各留 1px（h-2），给放大后的日期行留出高度
                FitCompact(compactWidth, h, Math.Max(0, h - 2));
                PlaceClock(r, vertical, compactWidth, h, sig);
                return;
            }
            float[] ladder = new float[] { 1.00f, 0.95f, 0.90f, 0.85f, 0.80f };
            int inlineIdx = -1, stackedIdx = -1, noWeekIdx = -1;   // 各形态命中的最大 scale 档位
            Size[] snapInline = new Size[ladder.Length];           // wInline：_timeText 整行
            Size[] snapCore = new Size[ladder.Length];             // wTime：_timeCore 纯时间
            Size[] snapWeek = new Size[ladder.Length];             // wWeek：星期单独一行（f2）
            Size[] snapDate = new Size[ladder.Length];             // wDate：日期行（f2）
            Size[] snapTz = new Size[ladder.Length];               // 第二时区行（f3）
            for (int i = 0; i < ladder.Length; i++)
            {
                RecalcFonts(h, ladder[i]);
                snapInline[i] = TextRenderer.MeasureText(_timeText, _f1);
                snapCore[i] = TextRenderer.MeasureText(_timeCore, _f1);
                string wk = _weekText.Trim();
                snapWeek[i] = wk.Length > 0 ? TextRenderer.MeasureText(wk, _f2) : Size.Empty;
                snapDate[i] = TextRenderer.MeasureText(_dateText, _f2);
                snapTz[i] = TextRenderer.MeasureText(_tzText, _f3);
                // 日期/第二时区放不下的隐藏判定与旧版一致（最终在选定档统一落 _hideDate/_hideTz）；
                // 隐藏行不参与宽度约束 → PickLineMode 传 wDate=0
                bool hd = _dateText.Length > 0 && snapDate[i].Width + padding > maxW;
                bool ht = _tzText.Length > 0 && snapTz[i].Width + padding > maxW;
                int wDate = hd ? 0 : snapDate[i].Width;
                // Stacked 高度按实际将绘制的行集合（OnPaint 的 total 算法：每行间 1px、末行不加）
                int stackH = snapCore[i].Height + snapWeek[i].Height;
                int rows = 1 + (snapWeek[i].Height > 0 ? 1 : 0);
                if (_dateText.Length > 0 && !hd) { stackH += snapDate[i].Height; rows++; }
                if (_tzText.Length > 0 && !ht) { stackH += snapTz[i].Height; rows++; }
                if (rows > 1) stackH += rows - 1;
                ClockLineMode m = TaskbarLayout.PickLineMode(Settings.ShowWeekday,
                    snapInline[i].Width, snapCore[i].Width, snapWeek[i].Width, wDate,
                    maxW, padding, stackH, maxHeight);
                int otherHeight = stackH - snapCore[i].Height - (snapWeek[i].Height > 0 ? snapWeek[i].Height + 1 : 0);
                if ((m == ClockLineMode.Inline ? snapInline[i].Height : snapCore[i].Height) + otherHeight > maxHeight)
                    continue;
                if (m == ClockLineMode.Inline) { inlineIdx = i; break; } // 档位从大到小，最先命中即最大可用档
                if (m == ClockLineMode.Stacked && stackedIdx < 0) stackedIdx = i; // 仅备选：更小档仍优先找 Inline
                if (m == ClockLineMode.NoWeek && noWeekIdx < 0) noWeekIdx = i;
            }

            ClockLineMode mode;
            Size s1, s2, s4;
            if (inlineIdx >= 0 || stackedIdx >= 0 || noWeekIdx >= 0)
            {
                // 阶段一/二命中：Inline 优先，其次 Stacked、NoWeek 各取最大 scale 档
                int sel = inlineIdx >= 0 ? inlineIdx : (stackedIdx >= 0 ? stackedIdx : noWeekIdx);
                mode = inlineIdx >= 0 ? ClockLineMode.Inline
                    : (stackedIdx >= 0 ? ClockLineMode.Stacked : ClockLineMode.NoWeek);
                _fontScale = ladder[sel];
                RecalcFonts(h, _fontScale); // 确保当前字体对象就是选定档（循环可能停在更小档）
                s1 = snapInline[sel];
                s2 = snapDate[sel];
                s4 = snapTz[sel];
            }
            else
            {
                // 阶段三兜底：五档连 NoWeek 都不行 → 旧版行为原样保留（内联文本 1.0 起
                // 每步 -0.08 缩到 0.55 下限），模式记 Inline，保证不比旧版差
                mode = ClockLineMode.Inline;
                _fontScale = 1f;
                RecalcFonts(h, 1f);
                s1 = TextRenderer.MeasureText(_timeText, _f1);
                while (s1.Width + padding > maxW && _fontScale > 0.55f)
                {
                    _fontScale = Math.Max(0.55f, _fontScale - 0.08f);
                    RecalcFonts(h, _fontScale);
                    s1 = TextRenderer.MeasureText(_timeText, _f1);
                }
                s2 = TextRenderer.MeasureText(_dateText, _f2);
                s4 = TextRenderer.MeasureText(_tzText, _f3);
            }
            _lineMode = mode;
            if (_dateText.Length > 0 && s2.Width + padding > maxW) _hideDate = true;
            if (_tzText.Length > 0 && s4.Width + padding > maxW) _hideTz = true;

            string timeRow = mode == ClockLineMode.Inline ? _timeText : _timeCore;
            Size timeSize = mode == ClockLineMode.Inline ? s1 : TextRenderer.MeasureText(timeRow, _f1);
            string weekRow = mode == ClockLineMode.Stacked ? _weekText.Trim() : "";
            Size weekSize = weekRow.Length > 0 ? TextRenderer.MeasureText(weekRow, _f2) : Size.Empty;
            int extraRowsHeight = weekSize.Height > 0 ? weekSize.Height + 1 : 0;
            if (_dateText.Length > 0 && !_hideDate) extraRowsHeight += s2.Height + 1;
            if (_tzText.Length > 0 && !_hideTz) extraRowsHeight += s4.Height + 1;

            // 先确定能完整显示的行，再用剩余空间放大主时间。「大」「更大」带日期行时两行
            // 一起定档：日期行随主时间放大（不低于时间字号的八成），放不下就少放大一档时间。
            // 「自动」字号不放大时间，各行沿用基准字号。
            bool hasDate = _dateText.Length > 0 && !_hideDate;
            if (timeSize.Width + padding > maxW)
            {
                _shortTime = MainClock.Now.ToString("HH:mm");
                timeRow = _shortTime;
                timeSize = TextRenderer.MeasureText(timeRow, _f1);
            }
            if (timeSize.Width + padding > maxW || timeSize.Height + extraRowsHeight > maxHeight)
            {
                SetClockSize(ref _f1, LargerLineFontSize(timeRow, 7, (int)_f1.Size,
                    new Size(maxW - padding, maxHeight - extraRowsHeight)));
                timeSize = TextRenderer.MeasureText(timeRow, _f1);
                if (timeSize.Height + extraRowsHeight > maxHeight && s4.Height > 0 && !_hideTz)
                {
                    _hideTz = true;
                    extraRowsHeight -= s4.Height + 1;
                }
                if (timeSize.Height + extraRowsHeight > maxHeight && hasDate)
                {
                    _hideDate = true;
                    hasDate = false;
                    extraRowsHeight -= s2.Height + 1;
                }
            }
            bool enlargeDate = Settings.ClockFontSize > 0 && Settings.ClockTimePixels == 0 &&
                Settings.ClockDatePixels == 0 && (hasDate || weekSize.Height > 0);
            int reservedDate = (int)_f2.Size;
            if (enlargeDate && hasDate)
            {
                int others = extraRowsHeight - (s2.Height + 1); // 星期行、第二时区行
                Font balanced = FitBalancedTimeFont(timeRow, _dateText, (int)_f1.Size, reservedDate,
                    PreferredTimeFontSize((int)_f1.Size, Settings.ClockFontSize, timeOnly),
                    maxW - padding, maxHeight - others, out reservedDate);
                if (balanced.Size != _f1.Size) _fontScaleCache = -1f;
                _f1.Dispose();
                _f1 = balanced;
                timeSize = TextRenderer.MeasureText(timeRow, _f1);
            }
            else
            {
                Size enlargedSize;
                Font enlargedFont = FitLargerTimeFont(timeRow, (int)_f1.Size, Settings.ClockFontSize, timeOnly,
                    new Size(maxW - padding, maxHeight - extraRowsHeight), out enlargedSize);
                if (enlargedFont != null)
                {
                    _f1.Dispose();
                    _f1 = enlargedFont;
                    _fontScaleCache = -1f; // 下一次测量重新生成基准字体
                    timeSize = enlargedSize;
                }
            }

            // 日期行连同分行的星期行用剩余空间放大到放得下的最大档，上限见 MaximumDateFontSize。
            if (enlargeDate)
            {
                for (int size = MaximumDateFontSize((int)_f1.Size, reservedDate); size > (int)_f2.Size; size--)
                {
                    Font candidate = ClockTemplate.CreateFont(size);
                    Size date = hasDate ? TextRenderer.MeasureText(_dateText, candidate) : Size.Empty;
                    Size week = weekRow.Length > 0 ? TextRenderer.MeasureText(weekRow, candidate) : Size.Empty;
                    int used = timeSize.Height + (week.Height > 0 ? week.Height + 1 : 0) + (date.Height > 0 ? date.Height + 1 : 0)
                        + (!_hideTz && s4.Height > 0 ? s4.Height + 1 : 0);
                    if (used > maxHeight || date.Width + padding > maxW || week.Width + padding > maxW)
                    {
                        candidate.Dispose();
                        break;
                    }
                    _f2.Dispose();
                    _f2 = candidate;
                    _fontScaleCache = -1f;
                    weekSize = week;
                }
            }
            Size dateExtent = hasDate ? TextRenderer.MeasureText(_dateText, _f2) : Size.Empty;
            extraRowsHeight = (weekSize.Height > 0 ? weekSize.Height + 1 : 0) + (dateExtent.Height > 0 ? dateExtent.Height + 1 : 0)
                + (!_hideTz && s4.Height > 0 ? s4.Height + 1 : 0);

            ClockTextWidth = Math.Max(Math.Max(timeSize.Width, weekSize.Width),
                Math.Max(dateExtent.Width, _hideTz ? 0 : s4.Width));
            FitNote = "";
            if (_shortTime.Length > 0) FitNote = AppendFitNote(FitNote, "已简化时间");
            if (_hideDate) FitNote = AppendFitNote(FitNote, "已隐藏日期");
            if (_hideTz) FitNote = AppendFitNote(FitNote, "已隐藏第二时区");
            if (mode == ClockLineMode.NoWeek && _weekText.Length > 0) FitNote = AppendFitNote(FitNote, "已隐藏星期");
            int w = Settings.ClockWidth > 0 ? maxW : Math.Min(maxW, Math.Max(_coverWidth, ClockTextWidth + padding));
            if (vertical)
            {
                // 侧边栏可按多行内容加高。
                int total = timeSize.Height > 0 ? timeSize.Height + extraRowsHeight : Math.Max(0, extraRowsHeight - 1);
                h = Math.Max(h, Math.Min(total + 4, _trayRect.Height - 8));
            }

            PlaceClock(r, vertical, w, h, sig);
        }

        private int _coverWidth, _clockOffset;
        private string _shortTime = "";
        internal int ClockContentWidth { get; private set; }
        internal int DisplayedTimePixels { get { return _f1 == null ? 0 : (int)_f1.Size; } }
        internal int DisplayedDatePixels { get { return _f2 == null ? 0 : (int)_f2.Size; } }

        // 预览下方的提示由若干条原因拼成，条目之间用「·」分隔。
        private static string AppendFitNote(string note, string part)
        {
            return part.Length == 0 ? note : note.Length == 0 ? part : note + " · " + part;
        }

        private void PlaceClock(Rectangle r, bool vertical, int w, int h, string sig)
        {
            // 右锚（Win11 水平停靠）：覆盖窗右缘改用托盘通知区（TrayNotifyWnd）右缘锚定，
            // 不再随实测矩形平移而切进原生钟文字；垂直停靠、Win10 式任务栏（时钟右侧是
            // 操作中心按钮）、取不到通知区时一律走旧逻辑（rightAnchor=0）。
            int rightAnchor = (!vertical && !TaskbarLayout.Win10StyleTaskbar && !_notifyRect.IsEmpty)
                ? _notifyRect.Right : 0;
            ClockContentWidth = Math.Max(1, w);
            var target = TaskbarLayout.FitTarget(r, _trayRect, _dock, Math.Max(w, _coverWidth), h,
                TaskbarLayout.Win10StyleTaskbar, rightAnchor);
            // 扩展部分没有原任务栏的背景，覆盖到上下边缘，避免露出桌面。
            if (_wideShift > 0) target = Rectangle.FromLTRB(r.Left - 4, _trayRect.Top, _trayRect.Right, _trayRect.Bottom);
            int room = Math.Max(0, (target.Width - ClockTextWidth) / 2 - 1);
            _clockOffset = Math.Max(-room, Math.Min(room, Settings.ClockOffset));
            if (Settings.ClockWidth > ClockContentWidth) FitNote = AppendFitNote(FitNote, "宽度已限制");
            if (_clockOffset != Settings.ClockOffset) FitNote = AppendFitNote(FitNote, "偏移已限制");
            if (Settings.ClockTimePixels > _f1.Size || (_dateText.Length > 0 && !_hideDate && Settings.ClockDatePixels > _f2.Size))
                FitNote = AppendFitNote(FitNote, "字号已缩小");
            _anchorClock = target;
            _anchorTray = _trayRect;
            if (Bounds != target) Bounds = target;
            Invalidate();
            UpdateClockVisibility(GetForegroundWindow());
            _lastFitSig = sig;
        }

        // 刷新任务栏矩形与停靠边（FindWindow/GetWindowRect 很快，可在 UI 线程调用；
        // explorer 重启、用户挪任务栏后 fitTimer 4 秒内自动跟上）
        private void EnsureTrayRect()
        {
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) { RestoreWideClock(); _trayHwnd = IntPtr.Zero; return; }
            _trayHwnd = tray;
            if (_keepTopRunning && _watchedTray != tray) WatchTray();
            RECT tr;
            if (!GetWindowRect(tray, out tr)) return;
            Rectangle current = Rectangle.FromLTRB(tr.Left, tr.Top, tr.Right, tr.Bottom);
            Rectangle previousNotify = _notifyRect;
            if (_trayRect.Size != current.Size) _lastProbeAt = DateTime.MinValue;
            if (!_nativeRect.IsEmpty && !_trayRect.IsEmpty && _trayRect.Size == current.Size)
                _nativeRect = Follow(_nativeRect, _trayRect, current);
            else if (_trayRect.Size != current.Size) _nativeRect = Rectangle.Empty;
            _trayRect = current;
            _dock = TaskbarLayout.PretendDock ?? TaskbarLayout.Detect(_trayRect, Screen.PrimaryScreen.Bounds);
            // 托盘通知区（TrayNotifyWnd）：Win11 水平停靠时用它的右缘锚定覆盖窗右缘——
            // 切虚拟桌面动画期间 UIA 报回的时钟矩形会整体平移（实测约 -26px），按实测
            // 矩形的右缘定位会把覆盖窗右缘切进原生钟文字中间（原生钟露出右半截）。
            // 取不到（部分 Win11 构建无此子窗口）时置空，回退旧的按实测矩形定位。
            _notifyRect = Rectangle.Empty;
            IntPtr notify = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
            if (notify != IntPtr.Zero)
            {
                RECT nr;
                if (GetWindowRect(notify, out nr))
                {
                    Rectangle n = Rectangle.FromLTRB(nr.Left, nr.Top, nr.Right, nr.Bottom);
                    if (n.Width > 0 && n.Height > 0) _notifyRect = n;
                }
            }
            if (previousNotify.Size != _notifyRect.Size) _lastProbeAt = DateTime.MinValue;
        }

        // 仅在 UI 线程调用：后台线程实测系统时钟矩形（Win32 类名路径优先，UIA 兜底）。
        // 旧版只在启动时探测一次，失败（如 UIA 阻塞超时、时钟名不认识）就永远停在
        // 几何兜底上——Win10 zh-CN 下兜底整体右偏、原生钟半截外露，因此这里：
        //   未实测到矩形时每 4 秒重试；实测到后每 5 分钟刷新一次（随日期文字变宽、
        //   explorer 重启、用户挪任务栏等自动跟上）。force=true 忽略节流立即探测。
        //   上一轮还没返回（UIA 阻塞）就不再排队，防止线程池堆积。
        // 探测结果：时钟矩形 + 该次测得的任务栏矩形 + 是否来自 Win32 路径
        // （任务栏矩形必须与探测同一时刻测量，才能判断“任务栏是否动过”）
        private struct ProbeResult
        {
            public Rectangle Rect;
            public Rectangle Tray;
            public bool FromWin32;
        }

        private DateTime _lastProbeAt = DateTime.MinValue;
        internal int CalibrationRevision { get; private set; }
        internal bool NativeClockHidden { get { return _nativeClockHidden; } }
        private Rectangle _pendingNative, _pendingTray;
        private int _probeInFlight;
        private int _probeRetries;                            // 连续被拒次数（达 3 次后不再快探，等正常节奏）
        private DateTime _probeRetryAt = DateTime.MinValue;   // 下次允许快探的时间（拒收后 800ms）

        private void ReprobeAsync(bool force)
        {
            if (_nativeClockHidden) return;
            DateTime now = DateTime.UtcNow;
            // 拒收后的快速重探：探测结果被判为不可信（多半是切虚拟桌面动画期的 UIA 瞬时
            // 失真）时，800ms 后允许绕过 300s 节流再探一次；否则错误矩形会被 4s 的
            // fitTimer 用缓存反复应用，而下一次真实重探又被 300s 节流 ⇒ 病态最长 5 分钟。
            // 连续被拒 3 次后不再快探（避免真出问题时无休止重探）。
            bool retry = _probeRetries > 0 && _probeRetries < 3 && now >= _probeRetryAt;
            if (!force && !retry && (now - _lastProbeAt).TotalSeconds < (_nativeRect.IsEmpty ? 4 : 300)) return;
            if (System.Threading.Interlocked.CompareExchange(ref _probeInFlight, 1, 0) != 0) return;
            _lastProbeAt = now;
            int generation = _wideGeneration;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    ProbeResult pr = new ProbeResult();
                    pr.Rect = TryWin32ClockRect();
                    pr.FromWin32 = !pr.Rect.IsEmpty;
                    if (pr.Rect.IsEmpty) pr.Rect = TryUiaRect();
                    pr.Tray = TryTrayRect();
                    if (!pr.Rect.IsEmpty && IsHandleCreated)
                    {
                        ProbeResult captured = pr;
                        try
                        {
                            BeginInvoke((MethodInvoker)delegate
                            {
                                if (!Disposing && !IsDisposed) AcceptWideProbe(captured, generation);
                            });
                        }
                        catch (InvalidOperationException) { } // 窗口已关闭或正在重建句柄
                    }
                }
                finally { System.Threading.Interlocked.Exchange(ref _probeInFlight, 0); }
            });
        }

        // 仅在 UI 线程调用：探测结果的准入校验与采纳。不可信的结果一律拒收——不改
        // _nativeRect、不动 Bounds（覆盖窗保持原位，不会被错误矩形带着左偏）；
        // 拒收后安排一次 800ms 后的快探。采纳时清零重试计数。
        private void ApplyProbeResult(ProbeResult pr)
        {
            if (pr.Rect.IsEmpty) return;
            Rectangle tray = pr.Tray.IsEmpty ? _trayRect : pr.Tray;
            // 系统格式、缩放改变后，真实位置也可能跨过稳定带。两个相同的独立读数
            // 才能替代历史位置，几何边界仍须通过，单次动画位移不改变覆盖窗。
            bool confirmed = _pendingNative == pr.Rect && _pendingTray == tray && _probeRetries > 0;
            if (!TaskbarLayout.ProbeRectPlausible(pr.Rect, tray, _dock, TaskbarLayout.Win10StyleTaskbar,
                pr.FromWin32, confirmed ? Rectangle.Empty : _nativeRect, _trayRect))
            {
                _pendingNative = pr.Rect;
                _pendingTray = tray;
                _probeRetryAt = DateTime.UtcNow.AddMilliseconds(800);
                _probeRetries++;
                return;
            }
            _probeRetries = 0;
            _probeRetryAt = DateTime.MinValue;
            var current = TryTrayRect();
            if (!current.IsEmpty && current.Size != tray.Size)
            {
                _lastProbeAt = DateTime.MinValue;
                return;
            }
            if (!current.IsEmpty) pr.Rect = Follow(pr.Rect, tray, current);
            FitToNativeClock(pr.Rect);
            if (!_nativeClockHidden && _nativeRect == pr.Rect) CalibrationRevision++;
        }

        // 仅在后台线程调用：取任务栏矩形（与探测同一时刻测量，便于比对“任务栏是否动过”）
        private static Rectangle TryTrayRect()
        {
            try
            {
                IntPtr tray = FindWindow("Shell_TrayWnd", null);
                if (tray == IntPtr.Zero) return Rectangle.Empty;
                RECT tr;
                if (!GetWindowRect(tray, out tr)) return Rectangle.Empty;
                Rectangle r = Rectangle.FromLTRB(tr.Left, tr.Top, tr.Right, tr.Bottom);
                if (r.Width <= 0 || r.Height <= 0) return Rectangle.Empty;
                return r;
            }
            catch { return Rectangle.Empty; }
        }

        // 仅在后台线程调用：Win10 原生任务栏的经典定位——Shell_TrayWnd → TrayNotifyWnd →
        // TrayClockWClass。窗口类名不随语言/主题变化，比 UIA 又快又稳（实测 Win10 22H2 zh-CN、
        // DPI 150% 命中且矩形与 UIA 完全一致）；Win11 无 TrayClockWClass（时钟是 XAML 元素），
        // 返回空、由 UIA 接手。ExplorerPatcher 装的 Win10 式任务栏同样有该类，也能命中。
        private Rectangle TryWin32ClockRect()
        {
            try
            {
                IntPtr tray = FindWindow("Shell_TrayWnd", null);
                if (tray == IntPtr.Zero) return Rectangle.Empty;
                IntPtr notify = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
                if (notify == IntPtr.Zero) return Rectangle.Empty;
                IntPtr clock = FindWindowEx(notify, IntPtr.Zero, "TrayClockWClass", null);
                if (clock == IntPtr.Zero) return Rectangle.Empty;
                RECT cr;
                if (!GetWindowRect(clock, out cr)) return Rectangle.Empty;
                Rectangle r = Rectangle.FromLTRB(cr.Left, cr.Top, cr.Right, cr.Bottom);
                if (r.Width <= 0 || r.Height <= 0) return Rectangle.Empty;
                return r;
            }
            catch { return Rectangle.Empty; }
        }

        // 仅在后台线程调用：用 UI Automation 在任务栏里找时钟元素（名字为时间形态、位于托盘区，
        // 匹配规则见 TimeNameRx——Win10 22H2 zh-CN 的名字带“系统时钟”前缀，不以时间开头）。
        // F1：过滤条件按停靠轴向泛化——水平停靠时钟贴任务栏右端，垂直停靠时钟贴底端。
        // 注意：explorer 偶尔会让 UIA 调用长时间阻塞，绝不能在 UI 线程上执行；
        // 阻塞只会卡住这个后台线程，不影响小程序正常显示。
        private Rectangle TryUiaRect()
        {
            try
            {
                IntPtr tray = FindWindow("Shell_TrayWnd", null);
                if (tray == IntPtr.Zero) return Rectangle.Empty;

                RECT tr;
                GetWindowRect(tray, out tr);
                Rectangle trayRect = Rectangle.FromLTRB(tr.Left, tr.Top, tr.Right, tr.Bottom);
                if (trayRect.IsEmpty) return Rectangle.Empty;
                DockEdge dock = TaskbarLayout.PretendDock ??
                    TaskbarLayout.Detect(trayRect, Screen.PrimaryScreen.Bounds);
                bool vertical = dock == DockEdge.Left || dock == DockEdge.Right;

                AutomationElement root = AutomationElement.FromHandle(tray);
                if (root == null) return Rectangle.Empty;
                AutomationElementCollection els = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                Rectangle best = Rectangle.Empty;
                int bestEnd = int.MinValue; // 水平停靠比右缘，垂直停靠比下缘
                foreach (AutomationElement el in els)
                {
                    try
                    {
                        string n = el.Current.Name;
                        if (string.IsNullOrEmpty(n) || !TimeNameRx.IsMatch(n)) continue;
                        System.Windows.Rect br = el.Current.BoundingRectangle;
                        if (br.IsEmpty) continue;
                        if (vertical)
                        {
                            if (br.Bottom < trayRect.Bottom - 320) continue;
                            if (br.Left < trayRect.Left - 4 || br.Right > trayRect.Right + 4) continue;
                            if (br.Bottom > bestEnd)
                            {
                                bestEnd = (int)br.Bottom;
                                best = Rectangle.Truncate(new RectangleF((float)br.X, (float)br.Y, (float)br.Width, (float)br.Height));
                            }
                        }
                        else
                        {
                            if (br.Right < trayRect.Right - 320) continue;
                            if (br.Top < trayRect.Top - 4 || br.Bottom > trayRect.Bottom + 4) continue;
                            if (br.Right > bestEnd)
                            {
                                bestEnd = (int)br.Right;
                                best = Rectangle.Truncate(new RectangleF((float)br.X, (float)br.Y, (float)br.Width, (float)br.Height));
                            }
                        }
                    }
                    catch { }
                }
                return best;
            }
            catch { return Rectangle.Empty; }
        }

        // 实测（Win32/UIA）不可用时的兜底：按任务栏几何位置估算时钟区域（F1：按停靠边分派）
        private Rectangle GeometricGuess()
        {
            if (_trayRect.IsEmpty) return Rectangle.Empty;
            return TaskbarLayout.GuessClockRect(_trayRect, _dock, TaskbarLayout.Win10StyleTaskbar);
        }

        // ---- 外观 ----

        private bool _compactFonts;
        private string _fontFamily;
        private bool _boldFonts;
        private int _timePixels, _datePixels;
        private void RecalcFonts(int h, float scale)
        {
            if (h == _fontH && scale == _fontScaleCache && _compactFonts == Settings.CompactClock && _f1 != null &&
                _fontFamily == Settings.ClockFont && _boldFonts == Settings.ClockBold &&
                _timePixels == Settings.ClockTimePixels && _datePixels == Settings.ClockDatePixels) return;
            _compactFonts = Settings.CompactClock;
            _fontFamily = Settings.ClockFont;
            _boldFonts = Settings.ClockBold;
            _timePixels = Settings.ClockTimePixels;
            _datePixels = Settings.ClockDatePixels;
            _fontH = h;
            _fontScaleCache = scale;
            if (_f1 != null) _f1.Dispose();
            if (_f2 != null) _f2.Dispose();
            if (_f3 != null) _f3.Dispose();
            // 窄栏缩字号（F1）：scale<1 时下限放宽到 7px，否则维持原下限
            int min1 = scale < 1f ? 7 : 10, min2 = scale < 1f ? 6 : 8, min3 = scale < 1f ? 5 : 7;
            float time = _timePixels > 0 ? _timePixels : h * 0.30f;
            float date = _datePixels > 0 ? _datePixels : h * (_compactFonts ? 0.26f : 0.22f);
            _f1 = ClockTemplate.CreateFont(Math.Max(_timePixels > 0 ? 7 : min1, (int)Math.Round(time * scale)));
            _f2 = ClockTemplate.CreateFont(Math.Max(min2, (int)Math.Round(date * scale)));
            _f3 = ClockTemplate.CreateFont(Math.Max(min3, (int)Math.Round(h * 0.17f * scale)));
        }

        internal static Font FitLargerTimeFont(string text, int baseSize, int fontSize, bool timeOnly,
            Size available, out Size measured)
        {
            measured = Size.Empty;
            if (text.Length == 0 || available.Width <= 0 || Settings.ClockTimePixels > 0) return null;
            int targetSize = Math.Min(available.Height, PreferredTimeFontSize(baseSize, fontSize, timeOnly));
            for (int size = targetSize; size > baseSize; size--)
            {
                Font candidate = ClockTemplate.CreateFont(size);
                Size extent = TextRenderer.MeasureText(text, candidate);
                if (extent.Width <= available.Width && extent.Height <= available.Height)
                {
                    measured = extent;
                    return candidate;
                }
                candidate.Dispose();
            }
            return null;
        }

        internal static int PreferredTimeFontSize(int baseSize, int fontSize, bool timeOnly)
        {
            float scale = (timeOnly ? 1.30f : 1f) + 0.18f * fontSize;
            return (int)Math.Round(baseSize * scale);
        }

        // 两行同显时日期行跟随主时间：日期行不低于时间字号的八成，最多到九成。
        // 基准字号已经超出这个范围时（窄栏缩放后）以基准为界，只放大不缩小。
        internal const float DateFloorRatio = 0.8f, DateCeilingRatio = 0.9f;

        internal static int MinimumDateFontSize(int timeSize, int dateSize)
        {
            return Math.Max(dateSize, (int)Math.Round(timeSize * DateFloorRatio, MidpointRounding.AwayFromZero));
        }

        internal static int MaximumDateFontSize(int timeSize, int dateSize)
        {
            return Math.Max(dateSize, (int)Math.Round(timeSize * DateCeilingRatio, MidpointRounding.AwayFromZero));
        }

        // 主时间从 preferred 逐档退到基准，取第一个连日期行一起放得下的档位：
        // 日期行按 MinimumDateFontSize 预留高度，空间不够时时间因此少放大几档。
        // 哪一档都带不动放大的日期行时退回原规则：时间照旧放大，日期行保持基准字号。
        // 返回该档的时间字体，reservedDateSize 是这一档下日期行的起始字号。
        internal static Font FitBalancedTimeFont(string timeText, string dateText, int timeSize, int dateSize,
            int preferred, int width, int height, out int reservedDateSize)
        {
            for (int size = preferred; size > timeSize; size--)
            {
                Font candidate = ClockTemplate.CreateFont(size);
                int need = MinimumDateFontSize(size, dateSize);
                if (FitsWithDate(timeText, candidate, dateText, need, width, height))
                {
                    reservedDateSize = need;
                    return candidate;
                }
                candidate.Dispose();
            }
            for (int size = preferred; size > timeSize; size--)
            {
                Font candidate = ClockTemplate.CreateFont(size);
                if (FitsWithDate(timeText, candidate, dateText, dateSize, width, height))
                {
                    reservedDateSize = dateSize;
                    return candidate;
                }
                candidate.Dispose();
            }
            reservedDateSize = dateSize;
            return ClockTemplate.CreateFont(timeSize);
        }

        private static bool FitsWithDate(string timeText, Font candidate, string dateText, int dateSize, int width, int height)
        {
            Size extent = TextRenderer.MeasureText(timeText, candidate);
            return extent.Width <= width && extent.Height + 1 + LineHeight(dateText, dateSize) <= height;
        }

        // 文字在 room 内放得下的最大字号：从 ceiling 逐档回落，都不行时保持 from。
        internal static int LargerLineFontSize(string text, int from, int ceiling, Size room)
        {
            for (int size = ceiling; size > from; size--)
            {
                using (Font font = ClockTemplate.CreateFont(size))
                {
                    Size extent = TextRenderer.MeasureText(text, font);
                    if (extent.Width <= room.Width && extent.Height <= room.Height) return size;
                }
            }
            return from;
        }

        private static int LineHeight(string text, int size)
        {
            using (Font font = ClockTemplate.CreateFont(size))
                return TextRenderer.MeasureText(text, font).Height;
        }

        // 任务栏底色采样：在后台线程用 CopyFromScreen 抓取任务栏像素条，取"均匀条"
        // （条内极差小 = 无图标/边框/窗口干扰）的平均色作为背景。
        // 两条铁律：
        //  1. 优先在紧贴任务栏上/下边缘的细条采样——托盘图标都画在垂直居中一带，
        //     贴边细条永远没有图标；旧版在垂直中线采样，图标密集时众数被带偏成
        //     深色，覆盖窗就"变黑"了。
        //  2. 干扰判定用"条内极差"，不能用"量化众数占比"：任务栏是 Mica 半透明
        //     材质，颜色随壁纸横向缓慢渐变，8 级量化会把渐变切进相邻桶、众数占比
        //     被稀释到阈值以下（实测只剩 52%），导致所有候选被误判失败、退回注册
        //     表兜底色，时钟底色变成刺眼的纯白。极差判定对渐变免疫。
        // 全部失败时退回注册表系统主题对应的任务栏标准色。
        // 注意：绝不能在 UI 线程逐点 GetPixel，会卡住界面。
        private void SampleBackgroundAsync()
        {
            if (!Visible || !IsHandleCreated || !IsWindowVisible(Handle) || _backgroundSamplePending != 0) return;
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) return;
            RECT tr;
            GetWindowRect(tray, out tr);
            bool vertical = TaskbarLayout.PretendDock.HasValue
                ? TaskbarLayout.PretendDock.Value == DockEdge.Left || TaskbarLayout.PretendDock.Value == DockEdge.Right
                : tr.Right - tr.Left < tr.Bottom - tr.Top;
            int trShort = vertical ? tr.Right - tr.Left : tr.Bottom - tr.Top;
            if (trShort < 20) return;
            // 任务栏自动隐藏收起后坐标已移出屏幕，采样会抓到无关窗口（如深色终端），直接跳过
            Rectangle screen = Screen.PrimaryScreen.Bounds;
            if (tr.Top >= screen.Bottom || tr.Bottom <= screen.Top || tr.Left >= screen.Right || tr.Right <= screen.Left) return;
            Rectangle clock = Bounds;
            Interlocked.Exchange(ref _backgroundSamplePending, 1);
            if (!ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    Color color = SampleBackground(tr, trShort, vertical, screen, clock);
                    if (IsHandleCreated)
                        BeginInvoke((MethodInvoker)delegate
                        {
                            if (!IsDisposed && !Disposing && IsHandleCreated && IsWindowVisible(Handle)) ApplyBackground(color);
                        });
                }
                catch (InvalidOperationException) { } // 窗口已关闭或正在重建句柄
                finally { Interlocked.Exchange(ref _backgroundSamplePending, 0); }
            }))
                Interlocked.Exchange(ref _backgroundSamplePending, 0);
        }

        private static Color SampleBackground(RECT tr, int trShort, bool vertical, Rectangle screen, Rectangle clock)
        {
            int wl = clock.Left, wrt = clock.Right, wt = clock.Top, wb = clock.Bottom;
            Color col;
            if (!vertical)
            {
                // 水平停靠（顶/底）：贴上/下边缘横条 + 沿中线从时钟往左横扫（原逻辑）
                int off = Math.Max(5, Math.Min(10, trShort / 8)); // 贴边 5~10px：避开顶/底边框线与图标带
                int yb = tr.Bottom - off, yt = tr.Top + off, ym = tr.Top + (tr.Bottom - tr.Top) / 2;
                int[][] xsNear =
                {
                    new[] { wl - 90, wl - 6 },       // 本窗口左侧附近（Mica 横向渐变时这里最接近）
                    new[] { wl - 180, wl - 90 },     // 稍远一点的左侧
                    new[] { wrt + 4, tr.Right - 8 }, // 右侧缝隙（避开最右"显示桌面"细条）
                };
                // 1) 上/下贴边细条（永远没有图标，最可靠）
                foreach (int y in new[] { yb, yt })
                {
                    if (y <= screen.Top || y >= screen.Bottom) continue;
                    foreach (int[] s in xsNear)
                    {
                        int x0 = Math.Max(tr.Left + 2, s[0]);
                        int x1 = Math.Min(tr.Right - 8, s[1]);
                        if (x1 - x0 + 1 < 30) continue;
                        if (TrySampleStrip(x0, y, x1 - x0 + 1, 1, out col)) return col;
                    }
                }
                // 2) 垂直中线从时钟往左按 48px 步进扫描（同一水平线的 Mica 色最一致；
                //    有图标/按钮的条极差巨大自动跳过，扫到第一个均匀条为止）
                if (ym > screen.Top && ym < screen.Bottom)
                {
                    for (int x1 = Math.Min(wl - 6, tr.Right - 8); x1 > tr.Left + 60; x1 -= 48)
                    {
                        int x0 = Math.Max(tr.Left + 2, x1 - 48);
                        if (TrySampleStrip(x0, ym, x1 - x0 + 1, 1, out col)) return col;
                    }
                }
            }
            else
            {
                // 垂直停靠（左/右，F1）：贴左/右边缘竖条 + 沿水平中线从时钟往上竖扫，
                // 与水平逻辑轴对称——图标带都在截面的中部，贴边条永远没有图标
                int off = Math.Max(5, Math.Min(10, trShort / 8));
                int xr = tr.Right - off, xl = tr.Left + off, xm = tr.Left + (tr.Right - tr.Left) / 2;
                int[][] ysNear =
                {
                    new[] { wt - 90, wt - 6 },       // 本窗口上方附近（Mica 纵向渐变时这里最接近）
                    new[] { wt - 180, wt - 90 },     // 稍远一点的上方
                    new[] { wb + 4, tr.Bottom - 8 }, // 下方缝隙
                };
                foreach (int x in new[] { xl, xr })
                {
                    if (x <= screen.Left || x >= screen.Right) continue;
                    foreach (int[] s in ysNear)
                    {
                        int y0 = Math.Max(tr.Top + 2, s[0]);
                        int y1 = Math.Min(tr.Bottom - 8, s[1]);
                        if (y1 - y0 + 1 < 30) continue;
                        if (TrySampleStrip(x, y0, 1, y1 - y0 + 1, out col)) return col;
                    }
                }
                if (xm > screen.Left && xm < screen.Right)
                {
                    for (int y1 = Math.Min(wt - 6, tr.Bottom - 8); y1 > tr.Top + 60; y1 -= 48)
                    {
                        int y0 = Math.Max(tr.Top + 2, y1 - 48);
                        if (TrySampleStrip(xm, y0, 1, y1 - y0 + 1, out col)) return col;
                    }
                }
            }
            // 3) 采样全部失败（如截屏被策略阻挡）时按系统主题取标准任务栏色
            return ThemeBaseColor();
        }

        // 读注册表系统主题（SystemUsesLightTheme），返回对应的任务栏标准底色（采样失败时兜底）
        private static Color ThemeBaseColor()
        {
            bool light = true;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k != null ? k.GetValue("SystemUsesLightTheme") : null;
                    if (v is int) light = (int)v == 1;
                }
            }
            catch { }
            return light ? Color.FromArgb(243, 243, 243) : Color.FromArgb(32, 32, 32);
        }

        // 采样一条 w×h 像素细条（水平停靠 w>1,h=1；垂直停靠 w=1,h>1）：条内颜色
        // 极差 ≤20 视为"均匀"（没有图标/边框线/窗口边缘等干扰），输出条内平均色。
        // Mica 渐变在几十 px 内变化只有几个色阶，极差判定完全免疫；
        // 而穿过图标的条极差动辄 200+，必然被拒。
        private static bool TrySampleStrip(int x0, int y0, int w, int h, out Color col)
        {
            col = Color.Empty;
            try
            {
                int minR = 255, maxR = 0, minG = 255, maxG = 0, minB = 255, maxB = 0;
                long sumR = 0, sumG = 0, sumB = 0;
                int n = w * h;
                using (var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(x0, y0, 0, 0, new Size(w, h));
                    var bd = bmp.LockBits(new Rectangle(0, 0, w, h),
                        System.Drawing.Imaging.ImageLockMode.ReadOnly,
                        System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    var buf = new int[n];
                    Marshal.Copy(bd.Scan0, buf, 0, n);
                    bmp.UnlockBits(bd);
                    foreach (int px in buf)
                    {
                        int r = (px >> 16) & 255, gg = (px >> 8) & 255, b = px & 255;
                        if (r < minR) minR = r;
                        if (r > maxR) maxR = r;
                        if (gg < minG) minG = gg;
                        if (gg > maxG) maxG = gg;
                        if (b < minB) minB = b;
                        if (b > maxB) maxB = b;
                        sumR += r; sumG += gg; sumB += b;
                    }
                }
                int range = Math.Max(maxR - minR, Math.Max(maxG - minG, maxB - minB));
                if (range > 20) return false; // 条内有干扰，不可信
                col = Color.FromArgb((int)(sumR / n), (int)(sumG / n), (int)(sumB / n));
                return true;
            }
            catch { return false; }
        }

        private void ApplyBackground(Color col)
        {
            if (col == _bg) return;
            _bg = col;
            BackColor = col;
            double lum = 0.299 * col.R + 0.587 * col.G + 0.114 * col.B;
            _lightTaskbar = lum > 140;
            Invalidate();
        }

        // ---- 时间文字 ----

        private void UpdateTime(DateTime utc)
        {
            DateTime now = TimeZoneInfo.ConvertTimeFromUtc(utc, MainClock.Zone);
            if (_lastStamp > 0 && _lastStamp / 86400 != now.Ticks / TimeSpan.TicksPerDay)
                _lastProbeAt = DateTime.MinValue;
            long stamp = now.Ticks / TimeSpan.TicksPerSecond;
            if (stamp == _lastStamp) return;
            _lastStamp = stamp;

            // A1：时间行格式——自定义格式串 > 系统 12/24 小时制预设（原为固定 24 小时制，
            // en-US 系统下与原生钟"4:18 PM"形态不一致且更宽）
            string tf = ClockTemplate.TimePattern();
            string t;
            try { t = now.ToString(tf); }
            catch { t = now.ToString("HH:mm:ss"); }
            // C1：拆分“纯时间”与“星期”两段文本——Inline 形态（默认）仍拼接为 _timeText
            // （测量与绘制行为不变，BuildTipText 也不受影响）；Stacked/NoWeek 形态
            // （C3/C4）用 _timeCore/_weekText 各自成行绘制。
            string week = Settings.ShowWeekday ? "  " + Weekdays[(int)now.DayOfWeek] : "";
            string date = Settings.ShowDateLine ? now.ToString(_datePattern) : "";
            // F2：本机时间不上任务栏（字号太小看不清）——悬停提示与日历面板展示
            string tz = Settings.ShowSecondClock ? SecondClockText(utc) : "";
            UpdateTip(now, utc);
            bool compactChanged = false;
            if (Settings.CompactClock)
            {
                compactChanged = _compactNow.Date != now.Date || _compactNow.Minute != now.Minute || _compactNow.Hour != now.Hour;
                _compactNow = now;
                week = "";
                t = ClockTemplate.Format(now, Settings.CompactTime);
                date = ClockTemplate.Format(now, Settings.CompactDate);
            }
            if (!compactChanged && t == _timeCore && week == _weekText && date == _dateText && tz == _tzText) return;
            _timeCore = t;
            _weekText = week;
            _timeText = t + week;
            _dateText = date;
            _tzText = tz;
            if (Visible) Invalidate();
        }

        // A3：第二时区行 "标签 HH:mm"
        private string SecondClockText(DateTime utc)
        {
            try
            {
                if (_tz2 == null || _tz2Id != Settings.SecondTzId)
                {
                    _tz2 = TimeZoneInfo.FindSystemTimeZoneById(Settings.SecondTzId);
                    _tz2Id = Settings.SecondTzId;
                }
                string label = Settings.SecondTzLabel.Length > 0 ? Settings.SecondTzLabel : Settings.SecondTzId;
                return label + " " + TimeZoneInfo.ConvertTimeFromUtc(utc, _tz2).ToString("HH:mm");
            }
            catch { return Settings.SecondTzLabel + " --:--"; }
        }

        // A2：悬停时钟气泡 = 完整日期 + 农历干支 + 今日节日/节气 + 假期倒计时；
        // 内容只按分钟变化刷新，避免每秒重置气泡
        private void UpdateTip(DateTime now, DateTime utc)
        {
            long minute = utc.Ticks / TimeSpan.TicksPerMinute;
            CalendarData.DayInfo di = CalendarData.Get(now);
            long revision = AgendaStore.Revision;
            if (minute == _lastTipMinute && revision == _tipAgendaRevision && ReferenceEquals(di, _tipDayInfo)) return;
            _tipAgendaRevision = revision;
            _lastTipMinute = minute;
            _tipDayInfo = di;
            string text = BuildTipText(now, di, utc);
            if (text == _lastTipText) return;
            _lastTipText = text;
            _tip.SetToolTip(this, text);
        }

        // 弹出菜单/面板/设置窗前收掉悬停提示：这些弹层都盖在时钟上方区域，
        // tooltip 不主动隐藏时会叠在其上互相遮挡
        private void HideTip()
        {
            if (_tip != null) _tip.Hide(this);
        }

        private string BuildTipText(DateTime now, CalendarData.DayInfo di, DateTime utc)
        {
            List<string> lines = new List<string>();
            lines.Add(now.ToString("yyyy年M月d日 ") + Weekdays[(int)now.DayOfWeek]);
            string next = AgendaView.NextTip(now, utc, Settings.NextAgendaTip);
            if (next.Length > 0) lines.Add(next);
            string info = "农历 " + di.LunarFullText + " · " + di.GanZhiYear + di.Animal + "年 · "
                + di.GanZhiMonth + "月 · " + di.GanZhiDay + "日";
            if (di.Badge != null) info += "　" + di.Badge;
            lines.Add(info);
            if (di.Festival != null) lines.Add("今天 " + di.Festival);
            else if (di.TermName != null) lines.Add("今天 " + di.TermName);
            DateTime hd; string hn;
            if (CalendarData.NextFestival(now.Date, out hd, out hn))
            {
                int cd = (int)(hd - now.Date).TotalDays;
                lines.Add(cd == 0 ? "今天 " + hn : "距 " + hn + " 还有 " + cd + " 天");
            }
            DateTime td; string tn;
            if (CalendarData.NextTerm(now.Date, out td, out tn) && td > now.Date) // 今日节气已在上面，避免重复
                lines.Add("距 " + tn + " 还有 " + (int)(td - now.Date).TotalDays + " 天");
            string season = CalendarData.SanFu(now.Date) ?? CalendarData.ShuJiu(now.Date);
            if (season != null) lines.Add(season);
            else
            {
                string hou = CalendarData.Hou(now.Date);
                if (hou != null) lines.Add("物候 · " + hou);
            }
            if (LocalClock.Enabled) lines.Add(LocalClock.PanelText); // F2：本机时间
            return string.Join("\n", lines.ToArray());
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_wideShift > 0)
            {
                int edge = _dock == DockEdge.Bottom ? 0 : ClientSize.Height - 1;
                using (var pen = new Pen(Color.FromArgb(46, _lightTaskbar ? Color.Black : Color.White)))
                    e.Graphics.DrawLine(pen, 0, edge, ClientSize.Width, edge);
            }
            DrawClockFace(e.Graphics, ClientRectangle);
            base.OnPaint(e);
        }

        internal void DrawClockFace(Graphics g, Rectangle bounds)
        {
            Color c1 = _lightTaskbar ? Color.FromArgb(26, 26, 26) : Color.FromArgb(242, 242, 242);
            Color c2 = _lightTaskbar ? Color.FromArgb(96, 96, 96) : Color.FromArgb(197, 197, 197);

            // 行集合按设置动态组装（A1/A3）：时间行 + 日期行 + 第二时区行，
            // 整体垂直居中；侧边窄栏放不下的行已由 FitToNativeClock 置隐藏标记（F1）。
            // 本机时间不上任务栏（F2）——字号太小看不清，悬停提示/日历面板展示。
            // C4：行集合再按 FitToNativeClock 选定的排版形态（C3）组装——
            // Inline=现状（时间+星期同一行）；Stacked=时间/星期/日期三行（窄槽位保可读）；
            // NoWeek=去星期两行。空字符串行跳过，_hideDate/_hideTz 继续生效。
            List<Line> ls = new List<Line>();
            if (Settings.CompactClock)
            {
                ls.Add(new Line(_compactTop.Length == 0 ? _timeCore : _compactTop, _f1, c1));
                if (_compactBottom.Length > 0) ls.Add(new Line(_compactBottom, _f2, c2));
            }
            else if (_lineMode == ClockLineMode.Stacked)
            {
                if (_timeCore.Length > 0) ls.Add(new Line(_shortTime.Length > 0 ? _shortTime : _timeCore, _f1, c1));
                string wk = _weekText.Trim();
                if (wk.Length > 0) ls.Add(new Line(wk, _f2, c2));
                if (_dateText.Length > 0 && !_hideDate) ls.Add(new Line(_dateText, _f2, c2));
                if (_tzText.Length > 0 && !_hideTz) ls.Add(new Line(_tzText, _f3, c2));
            }
            else if (_lineMode == ClockLineMode.NoWeek)
            {
                if (_timeCore.Length > 0) ls.Add(new Line(_shortTime.Length > 0 ? _shortTime : _timeCore, _f1, c1));
                if (_dateText.Length > 0 && !_hideDate) ls.Add(new Line(_dateText, _f2, c2));
                if (_tzText.Length > 0 && !_hideTz) ls.Add(new Line(_tzText, _f3, c2));
            }
            else
            {
                if (_timeText.Length > 0) ls.Add(new Line(_shortTime.Length > 0 ? _shortTime : _timeText, _f1, c1));
                if (_dateText.Length > 0 && !_hideDate) ls.Add(new Line(_dateText, _f2, c2));
                if (_tzText.Length > 0 && !_hideTz) ls.Add(new Line(_tzText, _f3, c2));
            }

            int total = 0;
            foreach (Line ln in ls) total += TextRenderer.MeasureText(ln.Text, ln.Font).Height + 1;
            if (ls.Count > 0) total -= 1;
            int y = bounds.Top + Math.Max(1, (bounds.Height - total) / 2);
            int shift = Math.Min(Math.Abs(_clockOffset), Math.Max(0, (bounds.Width - ClockTextWidth) / 2));
            if (_clockOffset > 0) bounds.X += shift * 2;
            bounds.Width -= shift * 2;
            foreach (Line ln in ls)
            {
                Size sz = TextRenderer.MeasureText(ln.Text, ln.Font);
                // 每行水平居中：与原生钟一致（原生 "17:26"/日期在槽位内居中）。此前左对齐
                // +7px，窄槽位限宽（Win10）后窗口比文字宽 ~35px，右侧整块留白、离操作中心
                // 很远而左边贴着托盘图标，观感左紧右松；居中后两侧对称紧凑。
                TextRenderer.DrawText(g, ln.Text, ln.Font,
                    new Rectangle(bounds.Left, y, bounds.Width, sz.Height), ln.Color,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                y += sz.Height + 1;
            }
        }

        private struct Line
        {
            public string Text; public Font Font; public Color Color;
            public Line(string t, Font f, Color c) { Text = t; Font = f; Color = c; }
        }

        internal static DesktopOverlayLayout? ResolveOverlayLayout(bool companion, bool quota)
        {
            if (companion && quota) return DesktopOverlayLayout.Combined;
            if (companion) return DesktopOverlayLayout.CompanionOnly;
            if (quota) return DesktopOverlayLayout.QuotaOnly;
            return null;
        }

        private DesktopOverlayLayout? DesiredOverlayLayout()
        {
            if (_openQuotaDemo && !_quotaDemoDismissed) return DesktopOverlayLayout.Combined;
            return ResolveOverlayLayout(Settings.CompanionEnabled, Settings.QuotaEnabled);
        }

        private void SyncDesktopOverlay()
        {
            DesktopOverlayLayout? desired = DesiredOverlayLayout();
            if (!desired.HasValue)
            {
                CloseDesktopOverlay();
                DisposeQuotaService();
                return;
            }
            DesktopOverlayLayout layout = desired.Value;
            if (_desktopOverlay != null && !_desktopOverlay.IsDisposed)
            {
                if (_desktopOverlay.OverlayLayout == layout)
                {
                    try
                    {
                        _desktopOverlay.ApplySettings();
                        return;
                    }
                    catch
                    {
                        // 应用设置可能遇到瞬时 GDI+ 异常：先原布局重建，只有重建失败才停用模块。
                        CloseDesktopOverlay();
                        if (_openQuotaDemo)
                        {
                            HandleOverlayFailure(layout != DesktopOverlayLayout.QuotaOnly, null);
                            return;
                        }
                    }
                }
                else CloseDesktopOverlay();
            }

            bool needsQuota = layout != DesktopOverlayLayout.CompanionOnly;
            if (!needsQuota) DisposeQuotaService();
            else if (_quotaService == null)
            {
                try { _quotaService = new QuotaService(_openQuotaDemo); }
                catch { HandleOverlayFailure(false, null); return; }
            }

            DesktopOverlayForm overlay = null;
            try
            {
                overlay = new DesktopOverlayForm(layout, needsQuota ? _quotaService : null);
                _desktopOverlay = overlay;
                overlay.OpenCalendarRequested += delegate { TogglePanel(); };
                overlay.CompanionSettingsRequested += delegate { OverlayPreferences(true); };
                overlay.QuotaSettingsRequested += delegate { OverlayPreferences(false); };
                overlay.DisableCompanionRequested += delegate { DisableOverlayModule(true); };
                overlay.DisableQuotaRequested += delegate { DisableOverlayModule(false); };
                overlay.FormClosed += delegate
                {
                    if (ReferenceEquals(_desktopOverlay, overlay)) _desktopOverlay = null;
                    if (_replacingOverlay || IsDisposed || Disposing) return;
                    if (_openQuotaDemo)
                    {
                        _quotaDemoDismissed = true;
                        try { BeginInvoke((MethodInvoker)Close); }
                        catch (InvalidOperationException) { }
                    }
                };
                overlay.Show();
                NoteOverlayCreated(layout);
            }
            catch { HandleOverlayFailure(layout != DesktopOverlayLayout.QuotaOnly, overlay); }
        }

        internal static bool OverlayFailureRecovered(DesktopOverlayLayout layout, bool companionDisabled, bool quotaDisabled)
        {
            return (layout != DesktopOverlayLayout.QuotaOnly && companionDisabled)
                || (layout != DesktopOverlayLayout.CompanionOnly && quotaDisabled);
        }

        private void NoteOverlayCreated(DesktopOverlayLayout layout)
        {
            // 只有曾被自动停用的模块由用户重新启用并创建成功，才重新允许失败提示。
            // 另一模块在级联恢复中创建成功不会重置标志，因此两个模块连续失败也只提示一次。
            bool recovered = OverlayFailureRecovered(layout,
                _companionDisabledByOverlayFailure, _quotaDisabledByOverlayFailure);
            if (layout != DesktopOverlayLayout.QuotaOnly) _companionDisabledByOverlayFailure = false;
            if (layout != DesktopOverlayLayout.CompanionOnly) _quotaDisabledByOverlayFailure = false;
            if (recovered) _overlayFailureNotified = false;
        }

        private void HandleOverlayFailure(bool companion, DesktopOverlayForm overlay)
        {
            if (overlay != null)
            {
                _replacingOverlay = true;
                try { overlay.Close(); }
                catch { try { overlay.Dispose(); } catch { } }
                finally { _replacingOverlay = false; }
            }
            if (ReferenceEquals(_desktopOverlay, overlay) || overlay == null) _desktopOverlay = null;
            if (!companion) DisposeQuotaService();

            if (_openQuotaDemo)
            {
                _quotaDemoDismissed = true;
                NotifyOverlayFailure(companion);
                try { BeginInvoke((MethodInvoker)Close); }
                catch (InvalidOperationException) { }
                return;
            }
            if (companion)
            {
                Settings.CompanionEnabled = false;
                _companionDisabledByOverlayFailure = true;
            }
            else
            {
                Settings.QuotaEnabled = false;
                _quotaDisabledByOverlayFailure = true;
            }
            Settings.Save();
            NotifyOverlayFailure(companion);
            // 组合布局中一个模块失败后，立即按剩余开关恢复另一个模块。
            // 每次调用都会再停用一个模块，最多级联两次，不会形成停用循环。
            SyncDesktopOverlay();
        }

        private void NotifyOverlayFailure(bool companion)
        {
            if (_overlayFailureNotified) return;
            _overlayFailureNotified = true;
            string module = companion ? "桌面伙伴" : "订阅额度";
            try
            {
                RunOwnedModal(() => MessageBox.Show(this, module + "初始化失败，已自动停用该模块。\n日历与时钟会继续正常运行；请检查自定义资源或额度来源后重新开启。",
                    Brand.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Warning));
            }
            catch { }
        }

        private void CloseDesktopOverlay()
        {
            if (_desktopOverlay == null || _desktopOverlay.IsDisposed) { _desktopOverlay = null; return; }
            _replacingOverlay = true;
            try { _desktopOverlay.Close(); }
            finally { _replacingOverlay = false; _desktopOverlay = null; }
        }

        private void DisableOverlayModule(bool companion)
        {
            if (_openQuotaDemo) { _quotaDemoDismissed = true; Close(); return; }
            if (companion) Settings.CompanionEnabled = false;
            else Settings.QuotaEnabled = false;
            Settings.Save();
            RefreshSettings();
        }

        private void DisposeQuotaService()
        {
            if (_quotaService == null) return;
            _quotaService.Dispose();
            _quotaService = null;
        }

        internal void RefreshQuota()
        {
            if (_quotaService != null && (Settings.QuotaEnabled || _openQuotaDemo)) _quotaService.Refresh();
        }

        internal void RestartQuotaRefresh()
        {
            if (_quotaService != null && (Settings.QuotaEnabled || _openQuotaDemo)) _quotaService.RestartRefresh();
        }

        internal string ReloadCompanionArt()
        {
            if (_desktopOverlay == null || _desktopOverlay.IsDisposed) return "自定义资源目录已就绪；开启桌面伙伴后会自动加载";
            return _desktopOverlay.ReloadCompanionArt();
        }

        internal string QuotaStatusText()
        {
            if (_quotaService != null) return _quotaService.StatusText;
            return Settings.QuotaEnabled ? "订阅额度正在初始化" : "订阅额度已停用 · 可预先勾选来源";
        }

        internal QuotaSourceInfo[] GetQuotaSources(out string error)
        {
            try
            {
                if (_quotaService != null) return _quotaService.GetAvailableSources(out error);
                // 停用额度时只读本地 CC Switch 来源供预先配置，不创建网络查询或保留后台服务。
                using (QuotaService discovery = new QuotaService(_openQuotaDemo))
                    return discovery.GetAvailableSources(out error);
            }
            catch (Exception ex)
            {
                // 本地数据库损坏、组件缺失或清单异常不应阻塞整个设置页。
                error = QuotaService.SafeError(ex);
                return new QuotaSourceInfo[0];
            }
        }

        internal bool QuotaIsRefreshing()
        {
            return _quotaService != null && _quotaService.IsRefreshing;
        }

        private void RefreshSubscriptions()
        {
            UpdateWidgetData();
            _lastTipMinute = -1;
            if (_panel != null && !_panel.IsDisposed) _panel.RefreshAgenda();
        }

        // 设置窗保存后调用：重置缓存并立即刷新
        public void RefreshSettings()
        {
            _tz2 = null; _tz2Id = "";
            _lastStamp = _lastTipMinute = -1; // 设置变更立即重算文本和提示
            if (_keepTopRunning)
            {
                IcsSubscriptions.MaybePoll(this, false);
                RefreshClock();
                FitToNativeClock(Rectangle.Empty);
            }
            else UpdateTime(DateTime.UtcNow);
            Invalidate();
            ReapplyHotkey(); // 热键开关即时生效
            SyncDesktopOverlay();
            SyncWidgets();
            // 主题/强调色在面板构造时读取：面板开着时关掉重开一次立即生效（原"下次打开才生效"）
            if (_panel != null && !_panel.IsDisposed && _panel.Visible && _panel.Enabled)
            {
                _panel.Close();
                OpenPanel();
            }
        }

        // 桌面页保存后调用：只同步桌面伙伴、订阅额度和组件，不像 RefreshSettings 那样重开月历面板。
        internal void SyncDesktopFeatures()
        {
            SyncDesktopOverlay();
            SyncWidgets();
        }

        // ---- 交互 ----

        protected override void OnMouseDown(MouseEventArgs e)
        {
            RememberPanel(e.Button);
            base.OnMouseDown(e);
        }

        private void RememberPanel(MouseButtons button)
        {
            _pressedButton = button;
            _pressedPanel = _panel != null && !_panel.IsDisposed && _panel.Visible ? _panel : null;
        }

        // 若按下时的面板已因失焦关闭，抬起时不再重开。下一次点击和热键立即可用。
        private void DispatchRelease(MouseButtons button, int action)
        {
            CalendarPanel pressed = _pressedButton == button ? _pressedPanel : null;
            _pressedPanel = null;
            _pressedButton = MouseButtons.None;
            if (action == 0 && pressed != null &&
                (pressed != _panel || pressed.IsDisposed || !pressed.Visible)) return;
            DispatchClick(action);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left) DispatchRelease(e.Button, Settings.ClickActionLeft);
            else if (e.Button == MouseButtons.Middle) DispatchRelease(e.Button, Settings.ClickActionMiddle);
        }

        private void DispatchClick(int action)
        {
            // C6：弹窗组（设置窗及其链上的模态/owned 弹窗）开着时，无论点击映射到
            // 哪个动作，先把组拉回最前——弹窗已整体去置顶，被浏览器/编辑器盖住时
            // 用户点时钟的意图就是"把弹窗还给我"；面板 toggle 等动作等下次点击
            if (_settings != null && !_settings.IsDisposed)
            {
                RaiseSettings();
                return;
            }
            switch (action)
            {
                case 1: ShowSettings(); break;
                case 2: QuickNewAgenda(); break;
                case 4: OpenNotifications(); break;
                case 3: break; // 无操作
                default: TogglePanel(); break;
            }
        }

        private void QuickNewAgenda()
        {
            OpenPanel();
            _panel.OpenNewAgenda();
        }

        private void TogglePanel()
        {
            if (_panel != null && !_panel.IsDisposed && _panel.Visible)
            {
                _panel.Close();
                return;
            }
            OpenPanel();
        }

        // 右键菜单明确要求打开时，不切换已显示的面板。
        private void OpenPanel()
        {
            HideTip();
            if (_panel == null || _panel.IsDisposed)
            {
                Settings.Load();
                _panel = new CalendarPanel { HostClock = this };
            }
            var panel = _panel;
            if (!panel.Visible) panel.Show();
            if (panel.IsDisposed || panel.Disposing || !panel.Visible) return;
            panel.Activate();
            // 激活也会同步分派窗口消息，不为已经关闭的窗口重新创建句柄。
            if (panel.IsHandleCreated && !panel.Disposing) SetForegroundWindow(panel.Handle);
        }

        private void BuildMenu()
        {
            var menu = new ClockMenu(OpenPanel, QuickNewAgenda, ShowSettings, Close);
            menu.Opening += delegate { HideTip(); };
            ContextMenuStrip = menu;
        }

        // ---- 开机自启（HKCU Run，无需管理员）----

        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunName = "ChinaClock";

        internal static bool IsAutoStart()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue(RunName) != null;
        }

        internal static void SetAutoStart(bool on)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue(RunName, false);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("设置开机自启失败：" + ex.Message, Brand.DisplayName,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            CalDavSync.ApplyUi = null;
            IcsSubscriptions.Changed -= RefreshSubscriptions;
            _keepTopRunning = false;
            RestoreWideClock();
            if (_motionHook != IntPtr.Zero) UnhookWinEvent(_motionHook);
            DisposeWidgets();
            _uiTimer.Dispose();
            _fitTimer.Dispose();
            _bgTimer.Dispose();
            try { UnregisterHotKey(Handle, HotkeyId); } catch { }
            if (_hookFore != IntPtr.Zero) UnhookWinEvent(_hookFore);
            if (_hookReorder != IntPtr.Zero) UnhookWinEvent(_hookReorder);
            _hookProc = null;
            if (_panel != null && !_panel.IsDisposed) _panel.Close();
            _replacingOverlay = true;
            if (_desktopOverlay != null && !_desktopOverlay.IsDisposed) _desktopOverlay.Close();
            _desktopOverlay = null;
            DisposeQuotaService();
            if (_tip != null) _tip.Dispose();
            if (_icon != null) { _icon.Visible = false; _icon.Dispose(); }
            if (ContextMenuStrip != null) ContextMenuStrip.Dispose();
            if (_f1 != null) _f1.Dispose();
            if (_f2 != null) _f2.Dispose();
            if (_f3 != null) _f3.Dispose();
            base.OnFormClosed(e);
        }
    }
}
