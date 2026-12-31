using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace ChinaClock
{
    // ============================ 设置 ============================

    // settings.ini（%APPDATA%\ChinaClock\settings.ini），零依赖 key=value；
    // 各窗体直接读静态字段，设置窗保存后立即生效
    internal static class Settings
    {
        public static bool ShowSeconds = true;
        public static bool ShowWeekday = true;
        public static bool ShowDateLine = true;
        public static int ClockFontSize = 0;        // 0=自动 1=大 2=更大
        internal static string ClockFont = "";
        internal static bool ClockBold;
        internal static int ClockTimePixels, ClockDatePixels, ClockWidth, ClockOffset;
        public static string CustomTimeFormat = "";  // 非空时优先生效（DateTime 格式串）
        public static string MainTzId = "China Standard Time"; // 主时区（F3）：时钟/日历/提醒跟随；特殊值 "Local"=跟随本机（Z2 兼容别名）
        public static bool MainTzFollowSystem = false; // 选择「跟随系统」时仍保留上次选定的固定时区。
        public static bool ShowSecondClock = false;  // 第二时区双时钟（A3）
        public static string SecondTzId = "UTC";     // Windows 时区 Id
        public static string SecondTzLabel = "UTC";
        public static bool ShowWeekNumbers = false;  // 日历左侧周数列（B2）
        public static bool CalendarWheelByMonth = true;
        internal const int MaxCalendarFontSize = 10;
        public static int CalendarFontSize = 0;      // 100% 起，每档增加 10%
        public static bool ShowLocalClock = true;    // 本机时间行（F2）：本机时区≠主时区时显示（一致自动隐藏）
        public static int ThemeMode = 0;             // 0=跟随系统 1=浅色 2=深色（C1）
        internal const string DefaultAccent = "#FF6B28"; // 品牌亮橙（docs/brand）
        private const string LegacyAccent = "#4472C4";   // v1.14.2 及更早版本的默认蓝
        public static string Accent = DefaultAccent;     // 强调色（C3）
        public static bool AutoFetchHolidays = true; // B1：每日自动更新假日数据
        public static string HolidaysFetchedAt = "";
        public static int ClickActionLeft = 0;       // 时钟左键单击：0=日历面板 1=设置 2=新建日程 3=无 4=通知中心
        public static int ClickActionMiddle = 1;     // 中键：0=日历面板 1=设置 2=新建日程 3=无 4=通知中心
        public static int RemindAdvanceMinutes = 0;  // 日程到点提醒提前量（分钟，0=到点才提醒）
        public static bool ReminderHistoryEnabled = false; // 仅按用户选择写入明文提醒历史。
        public static int NextAgendaTip = 1; // 0=关闭 1=仅时间 2=时间和标题
        public static bool HotkeyEnabled = true;     // 全局热键 Ctrl+Alt+C 开/关日历面板
        private static int PanelX = -1, PanelY = -1;
        private static bool? _panelPositionSaved;
        internal static Point? PanelPosition
        {
            get
            {
                bool saved = _panelPositionSaved ?? (PanelX >= 0 && PanelY >= 0);
                return saved ? new Point(PanelX, PanelY) : (Point?)null;
            }
            set
            {
                _panelPositionSaved = value.HasValue;
                Point p = value ?? new Point(-1, -1);
                PanelX = p.X;
                PanelY = p.Y;
            }
        }
        // 桌面伙伴与订阅额度独立启停；--quota-demo 临时同时预览，不修改这些设置。
        internal static string ToolbarOrder = CalendarToolbar.Default;
        internal static bool CompactClock, WideClock;
        internal static string CompactTime = "HH:mm:ss", CompactDate = "M/d {周}";
        internal static string CustomClockTop = "", CustomClockBottom = "";
        internal static WidgetSettings Widgets = new WidgetSettings();
        public static bool CompanionEnabled = false;
        public static int CompanionActivity = 1; // 0=安静 1=标准 2=活泼
        public static bool QuotaEnabled = false;
        public static int QuotaRefreshMinutes = 1;
        public static int QuotaWarningPercent = 20; // 0 表示只对耗尽预警；周期额度低于该值进入偏低状态。
        public static string QuotaNormalColor = ""; // 空=跟随主题；非空固定为 #RRGGBB。
        public static string QuotaWarningColor = "";
        public static string QuotaDepletedColor = "";
        public static int OverlayX = -1, OverlayY = -1;
        public static bool OverlayPositionSaved = false;
        // 新功能直接使用 ProviderInstanceID v1；不读取未发布实验版本的旧来源键。
        // SelectionSaved=false 表示首次使用（默认最多 3 个）；true + 空数组表示用户主动全不选。
        public static string[] QuotaProviderInstanceIds = new string[0];
        public static bool QuotaProviderSelectionSaved = false;
        public static string CompanionLastNightReminder = ""; // 每个夜晚只提醒一次，跨午夜沿用前一晚日期
        public static string CompanionLastBirthdayReminder = ""; // 每个自然日最多一次生日动作
        // 飞书多端同步（B10）：App Secret 经 DPAPI 加密后存 FeishuSecretEnc（明文不落盘）
        public static bool FeishuEnabled = false;
        public static string FeishuAppId = "";
        public static string FeishuSecretEnc = "";
        public static string FeishuCalId = "";      // 共享日历 calendar_id（v1.5 起同步目标=飞书日历）
        public static string FeishuOpenId = "";     // 授权用户 open_id（非敏感；重连/修复时补授权用）
        public static int FeishuPollMinutes = 10;   // 轮询间隔（分钟，1/2/5/10/30；默认 10——免费版 1 万次/月额度友好）
        public static string FeishuLastSync = "";
        // F2：最近一次同步失败的持久化状态（此前失败只靠气泡、30 分钟节流即逝，
        // 设置窗完全看不到故障）。时间统一 yyyy-MM-dd HH:mm，与 FeishuLastSync 同格式；
        // 成功轮会清空（见 FeishuSync.ClearErrorState），断开连接也会清空
        public static string FeishuLastError = "";
        public static string FeishuLastErrorAt = "";
        // 错误分类的持久化名（FeishuErrorKind.ToString()，如 Permission）。
        // 仅凭文本重启进程后无法可靠区分"本地错误/网络错误"，所以分类结果本身落盘；
        // 界面判断是否提供修复按钮优先读它（FeishuSync.ParseErrorKind 还原）
        public static string FeishuLastErrorKind = "";
        internal static volatile CalDavProfile CalDav = CalDavProfile.Empty;
        internal static volatile bool CalendarSyncPausedAfterRestore;

        // 数据目录与 AgendaStore 同源（CHINA_CLOCK_DATA_DIR 可整体指向独立目录，审查 T15）
        public static readonly string FilePath = Path.Combine(AgendaStore.DataDir, "settings.ini");

        // Only a successful load, import or save can establish a new write baseline.
        // A null baseline allows creating a missing file, never replacing an existing one.
        private static byte[] _loadedBytes;
        private static bool _readBlocked, _preserveOriginal;
        private static string _lastWarning, _pendingWarning;

        internal static string TakePersistenceWarning()
        {
            return Interlocked.Exchange(ref _pendingWarning, null);
        }

        private static void Warn(string message)
        {
            if (_lastWarning == message) return;
            _lastWarning = message;
            Interlocked.Exchange(ref _pendingWarning, message);
        }

        private static void AcceptBytes(byte[] bytes, bool preserve)
        {
            _loadedBytes = bytes;
            _readBlocked = false;
            _preserveOriginal = preserve;
            _lastWarning = null;
            Interlocked.Exchange(ref _pendingWarning, null);
        }

        public static void Load()
        {
            lock (CalendarSync.SelectionGate) LoadCore();
        }

        private static void LoadCore()
        {
            try
            {
                byte[] original = LocalDataFile.ReadOptional(FilePath);
                string text = LocalDataFile.ReadText(original);
                string normalized = NormalizeFeishuHistory(text);
                if (!ValidIni(normalized)) throw new InvalidDataException();
                LoadLines(Lines(normalized));
                AcceptBytes(original, normalized != text);
            }
            catch (IOException) { BlockWrites(); }
            catch (UnauthorizedAccessException) { BlockWrites(); }
            catch (InvalidDataException) { BlockWrites(); }
            catch (DecoderFallbackException) { BlockWrites(); }
        }

        private static void BlockWrites()
        {
            _readBlocked = true;
            Warn("无法读取 settings.ini，已暂停保存设置。请检查文件占用、权限、格式和编码后重启刻豆。");
        }

        // ConfigBundle has committed this exact UTF-8 payload while holding SelectionGate.
        internal static void ApplyImported(string contents)
        {
            LoadLines(Lines(contents));
            AcceptBytes(LocalDataFile.Utf8.GetBytes(contents), false);
        }

        private static IEnumerable<string> Lines(string text)
        {
            using (var reader = new StringReader(text))
            {
                string line;
                while ((line = reader.ReadLine()) != null) yield return line;
            }
        }

        internal static bool ValidIni(string text)
        {
            if (text.IndexOf('\0') >= 0) return false;
            foreach (string row in Lines(text))
            {
                string trimmed = row.Trim();
                if (trimmed.Length > 0 && trimmed[0] != '#' && trimmed[0] != ';' && trimmed.IndexOf('=') <= 0)
                    return false;
            }
            return true;
        }

        // Older writers inserted a raw response between these adjacent generated keys.
        // Only fold continuations inside this block. Other invalid INI rows must still
        // fail backup validation. The first subsequent save preserves the original file.
        internal static string NormalizeFeishuHistory(string text)
        {
            const string error = "FeishuLastError=", at = "FeishuLastErrorAt=", kind = "FeishuLastErrorKind=";
            if (text.IndexOf(error, StringComparison.Ordinal) < 0) return text;
            var rows = new List<string>(Lines(text));
            int first = rows.FindIndex(row => row.StartsWith(error, StringComparison.Ordinal));
            if (first < 0) return text;
            int end = rows.FindLastIndex(row => row.StartsWith(at, StringComparison.Ordinal));
            bool generated = first > 0 && rows[first - 1].StartsWith("FeishuLastSync=", StringComparison.Ordinal)
                && end > first && end + 1 < rows.Count && rows[end + 1].StartsWith(kind, StringComparison.Ordinal);
            string category = generated ? rows[end + 1].Substring(kind.Length) : "";
            if (!generated)
            {
                end = first + 1;
                if (end < rows.Count && rows[end] == "缺少 API 权限：开发者后台 → 权限管理，开通权限清单后重试")
                {
                    end++;
                    category = "Permission";
                }
            }
            string message = rows[first].Substring(error.Length);
            if (message.Length == 0 && category.Length == 0) return text;
            if (end > first + 1) message += "\n" + rows[first + 1];
            string safe = error + FeishuSync.StoredError(message, category);
            if (end == first + 1 && rows[first] == safe) return text;
            rows[first] = safe;
            rows.RemoveRange(first + 1, end - first - 1);
            return string.Join(Environment.NewLine, rows) + Environment.NewLine;
        }

        internal static void LoadLines(IEnumerable<string> lines)
        {
            ResetPreferences();
            string oldAppId = FeishuAppId, oldSecret = FeishuSecretEnc;
            ResetFeishu();
            CalendarSyncPausedAfterRestore = false;
            var calDav = new Dictionary<string, string>(StringComparer.Ordinal);
            string toolbarVersion = null, accentDefault = null;
            foreach (string raw in lines)
            {
                int i = raw.IndexOf('=');
                if (i <= 0) continue;
                string key = raw.Substring(0, i).Trim(), value = raw.Substring(i + 1).Trim();
                if (key == "ToolbarOrderVersion") toolbarVersion = value;
                else if (key == "AccentDefaultVersion") accentDefault = value;
                else if (key.StartsWith("CalDav", StringComparison.Ordinal)) calDav[key] = value;
                else ApplyLine(key, value);
            }
            // 只迁移对应版本的默认布局，不覆盖用户自行固定或重排的入口。
            if ((toolbarVersion == null && ToolbarOrder == CalendarToolbar.LegacyDefault) ||
                (toolbarVersion == "2" && ToolbarOrder == CalendarToolbar.PreviousDefault))
                ToolbarOrder = CalendarToolbar.Default;
            // 旧默认蓝一次性换成橙色默认；之后仍可在色板里选回蓝色。
            if (accentDefault == null && string.Equals(Accent, LegacyAccent, StringComparison.OrdinalIgnoreCase))
                Accent = DefaultAccent;
            CalDavProfile loaded = CalDavProfile.Load(calDav);
            if (!CalDav.SameAs(loaded)) CalDav = loaded;
            if (FeishuAppId != oldAppId || FeishuSecretEnc != oldSecret) FeishuApi.InvalidateToken();
            FinishLoad();
        }

        private static void ResetDesktopModules()
        {
            ToolbarOrder = CalendarToolbar.Default;
            CompactClock = WideClock = false;
            CompactTime = "HH:mm:ss";
            CompactDate = "M/d {周}";
            CustomClockTop = CustomClockBottom = ClockFont = "";
            ClockBold = false;
            ClockTimePixels = ClockDatePixels = ClockWidth = ClockOffset = 0;
            Widgets = new WidgetSettings();
            CompanionEnabled = false;
            CompanionActivity = 1;
            QuotaEnabled = false;
            QuotaRefreshMinutes = 1;
            QuotaWarningPercent = 20;
            QuotaNormalColor = QuotaWarningColor = QuotaDepletedColor = "";
            OverlayX = OverlayY = -1;
            OverlayPositionSaved = false;
            QuotaProviderInstanceIds = new string[0];
            QuotaProviderSelectionSaved = false;
            CompanionLastNightReminder = "";
            CompanionLastBirthdayReminder = "";
        }

        private static void ResetFeishu()
        {
            FeishuEnabled = false;
            FeishuAppId = FeishuSecretEnc = FeishuCalId = FeishuOpenId = FeishuLastSync = "";
            FeishuLastError = FeishuLastErrorAt = FeishuLastErrorKind = "";
            FeishuPollMinutes = 10;
        }

        // Z1：settings.ini 单行解析（Load 的循环体提出来，--selftest 可直接喂键值，
        // 不触碰磁盘上的真实配置）
        internal static void ApplyLine(string k, string v)
        {
            if (k.StartsWith("Widget", StringComparison.Ordinal)) { Widgets.Read(k, v); return; }
            switch (k)
            {
                case "ShowSeconds": ShowSeconds = GetBool(v, ShowSeconds); break;
                case "ShowWeekday": ShowWeekday = GetBool(v, ShowWeekday); break;
                case "ShowDateLine": ShowDateLine = GetBool(v, ShowDateLine); break;
                case "ClockFontSize":
                    int fontSize = GetInt(v, 0);
                    ClockFontSize = fontSize >= 0 && fontSize <= 2 ? fontSize : 0;
                    break;
                case "ToolbarOrder": ToolbarOrder = CalendarToolbar.Normalize(v); break;
                case "CompactClock": CompactClock = GetBool(v, false); break;
                case "CompactTime": if (ClockTemplate.IsValid(v)) CompactTime = v; break;
                case "CompactDate": if (v.Length == 0 || ClockTemplate.IsValid(v)) CompactDate = v; break;
                case "CustomClockTop": if (ClockTemplate.IsValid(v)) CustomClockTop = v; break;
                case "CustomClockBottom": if (v.Length == 0 || ClockTemplate.IsValid(v)) CustomClockBottom = v; break;
                case "ClockFont": ClockFont = v.Length <= 64 && v.IndexOf('\0') < 0 ? v : ""; break;
                case "ClockBold": ClockBold = GetBool(v, false); break;
                case "ClockTimePixels": ClockTimePixels = ClockValue(v, 8, 48); break;
                case "ClockDatePixels": ClockDatePixels = ClockValue(v, 8, 48); break;
                case "WideClock": WideClock = GetBool(v, false); break;
                case "ClockWidth": ClockWidth = ClockValue(v, 60, 320); break;
                case "ClockOffset": ClockOffset = ClockValue(v, -24, 24); break;
                case "CustomTimeFormat": CustomTimeFormat = v; break;
                case "MainTzId": if (v.Length > 0) MainTzId = v; break;
                case "MainTzFollowSystem": MainTzFollowSystem = v == "1" || GetBool(v, false); break;
                case "ShowSecondClock": ShowSecondClock = GetBool(v, ShowSecondClock); break;
                case "SecondTzId": if (v.Length > 0) SecondTzId = v; break;
                case "SecondTzLabel": SecondTzLabel = v; break;
                case "ShowWeekNumbers": ShowWeekNumbers = GetBool(v, ShowWeekNumbers); break;
                case "CalendarWheelByMonth": CalendarWheelByMonth = GetBool(v, CalendarWheelByMonth); break;
                case "CalendarFontSize":
                    int calendarFontSize = GetInt(v, 0);
                    CalendarFontSize = calendarFontSize >= 0 && calendarFontSize <= MaxCalendarFontSize ? calendarFontSize : 0;
                    break;
                case "ShowLocalClock": ShowLocalClock = GetBool(v, ShowLocalClock); break;
                case "ThemeMode":
                    int theme = GetInt(v, ThemeMode);
                    ThemeMode = theme >= 0 && theme <= 2 ? theme : 0; // 越界回退「跟随系统」，与 PanelPalette 一致
                    break;
                case "Accent": if (v.Length > 0) Accent = v; break;
                case "AutoFetchHolidays": AutoFetchHolidays = GetBool(v, AutoFetchHolidays); break;
                case "HolidaysFetchedAt": HolidaysFetchedAt = v; break;
                case "ClickActionLeft": ClickActionLeft = GetInt(v, ClickActionLeft); break;
                case "ClickActionMiddle": ClickActionMiddle = GetInt(v, ClickActionMiddle); break;
                case "RemindAdvanceMinutes": RemindAdvanceMinutes = GetInt(v, RemindAdvanceMinutes); break;
                case "ReminderHistoryEnabled": ReminderHistoryEnabled = GetBool(v, false); break;
                case "NextAgendaTip":
                    int tip = GetInt(v, 1);
                    NextAgendaTip = tip >= 0 && tip <= 2 ? tip : 1;
                    break;
                case "HotkeyEnabled": HotkeyEnabled = GetBool(v, HotkeyEnabled); break;
                case "PanelX": PanelX = GetInt(v, PanelX); break;
                case "PanelY": PanelY = GetInt(v, PanelY); break;
                case "PanelPositionSaved":
                    bool saved;
                    if (bool.TryParse(v, out saved)) _panelPositionSaved = saved;
                    break;
                case "CompanionEnabled": CompanionEnabled = GetBool(v, CompanionEnabled); break;
                case "CompanionActivity":
                    int activity = GetInt(v, 1);
                    CompanionActivity = activity >= 0 && activity <= 2 ? activity : 1;
                    break;
                case "QuotaEnabled": QuotaEnabled = GetBool(v, QuotaEnabled); break;
                case "QuotaRefreshMinutes": QuotaRefreshMinutes = Math.Max(1, Math.Min(1440, GetInt(v, 1))); break;
                case "QuotaWarningPercent": QuotaWarningPercent = Math.Max(0, Math.Min(99, GetInt(v, 20))); break;
                case "QuotaNormalColor": QuotaNormalColor = QuotaAppearance.NormalizeColor(v); break;
                case "QuotaWarningColor": QuotaWarningColor = QuotaAppearance.NormalizeColor(v); break;
                case "QuotaDepletedColor": QuotaDepletedColor = QuotaAppearance.NormalizeColor(v); break;
                case "OverlayX": OverlayX = GetInt(v, OverlayX); break;
                case "OverlayY": OverlayY = GetInt(v, OverlayY); break;
                case "OverlayPositionSaved": OverlayPositionSaved = GetBool(v, OverlayPositionSaved); break;
                case "QuotaProviderInstanceIds": QuotaProviderInstanceIds = QuotaSourceSelection.NormalizeIds(v.Split(',')); break;
                case "QuotaProviderSelectionSaved": QuotaProviderSelectionSaved = GetBool(v, QuotaProviderSelectionSaved); break;
                case "CompanionLastNightReminder": CompanionLastNightReminder = v; break;
                case "CompanionLastBirthdayReminder": CompanionLastBirthdayReminder = v; break;
                case "FeishuEnabled": FeishuEnabled = GetBool(v, FeishuEnabled); break;
                case "FeishuAppId": FeishuAppId = v; break;
                case "FeishuSecretEnc": FeishuSecretEnc = v; break;
                case "FeishuCalId": FeishuCalId = v; break;   // v1.5：旧键 FeishuTableApp/TableId/DocUrl 不再读取（ini 未知键自然忽略）
                case "FeishuOpenId": FeishuOpenId = v; break;
                case "FeishuPollMinutes": FeishuPollMinutes = GetInt(v, FeishuPollMinutes); break;
                case "FeishuLastSync": FeishuLastSync = v; break;
                case "FeishuLastError": FeishuLastError = v; break;      // F2
                case "FeishuLastErrorAt": FeishuLastErrorAt = v; break;  // F2
                case "FeishuLastErrorKind": FeishuLastErrorKind = v; break; // R3a
                case "CalendarSyncPausedAfterRestore": CalendarSyncPausedAfterRestore = GetBool(v, CalendarSyncPausedAfterRestore); break;
            }
        }

        // Z1：载入收尾的旧数据迁移——老版本用 MainTzId="Local" 表达"跟随本机"，
        // 新模型改用 MainTzFollowSystem=true；老格式会覆盖掉固定时区 Id，迁回北京默认
        internal static void FinishLoad()
        {
            if (MainTzId == MainClock.LocalMarker) { MainTzFollowSystem = true; MainTzId = "China Standard Time"; }
        }

        internal static void ResetPanelPosition()
        {
            PanelX = PanelY = -1;
            _panelPositionSaved = null; // 没有新标记时仍用旧版的非负坐标规则。
        }

        // 解密缓存：轮询频繁，避免每次都做 DPAPI 解密
        private static string _secretCache, _secretCacheFrom;
        public static string FeishuSecret
        {
            get
            {
                string encrypted = FeishuSecretEnc;
                if (encrypted.Length == 0) return "";
                if (_secretCacheFrom == encrypted && _secretCache != null) return _secretCache;
                _secretCache = DpCred.Unprotect(encrypted);
                _secretCacheFrom = encrypted;
                return _secretCache;
            }
        }

        public static void Save()
        {
            TrySave();
        }

        internal static bool TrySave()
        {
            lock (CalendarSync.SelectionGate) return TrySaveCore();
        }

        private static bool TrySaveCore()
        {
            if (_readBlocked) return false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                List<string> lines = new List<string>();
                lines.Add("ShowSeconds=" + ShowSeconds);
                lines.Add("ShowWeekday=" + ShowWeekday);
                lines.Add("ShowDateLine=" + ShowDateLine);
                lines.Add("ClockFontSize=" + ClockFontSize);
                lines.Add("ToolbarOrderVersion=3");
                lines.Add("ToolbarOrder=" + ToolbarOrder);
                lines.Add("CompactClock=" + CompactClock);
                lines.Add("CompactTime=" + CompactTime);
                lines.Add("CompactDate=" + CompactDate);
                lines.Add("CustomClockTop=" + CustomClockTop);
                lines.Add("CustomClockBottom=" + CustomClockBottom);
                lines.Add("ClockFont=" + ClockFont);
                lines.Add("ClockBold=" + ClockBold);
                lines.Add("ClockTimePixels=" + ClockTimePixels);
                lines.Add("ClockDatePixels=" + ClockDatePixels);
                lines.Add("WideClock=" + WideClock);
                lines.Add("ClockWidth=" + ClockWidth);
                lines.Add("ClockOffset=" + ClockOffset);
                lines.Add("CustomTimeFormat=" + CustomTimeFormat);
                lines.Add("MainTzId=" + MainTzId);
                lines.Add("MainTzFollowSystem=" + MainTzFollowSystem); // Z1
                lines.Add("ShowSecondClock=" + ShowSecondClock);
                lines.Add("SecondTzId=" + SecondTzId);
                lines.Add("SecondTzLabel=" + SecondTzLabel);
                lines.Add("ShowWeekNumbers=" + ShowWeekNumbers);
                lines.Add("CalendarWheelByMonth=" + CalendarWheelByMonth);
                lines.Add("CalendarFontSize=" + CalendarFontSize);
                lines.Add("ShowLocalClock=" + ShowLocalClock);
                lines.Add("ThemeMode=" + ThemeMode);
                lines.Add("Accent=" + Accent);
                lines.Add("AccentDefaultVersion=2");
                lines.Add("AutoFetchHolidays=" + AutoFetchHolidays);
                lines.Add("HolidaysFetchedAt=" + HolidaysFetchedAt);
                lines.Add("ClickActionLeft=" + ClickActionLeft);
                lines.Add("ClickActionMiddle=" + ClickActionMiddle);
                lines.Add("RemindAdvanceMinutes=" + RemindAdvanceMinutes);
                lines.Add("ReminderHistoryEnabled=" + ReminderHistoryEnabled);
                lines.Add("NextAgendaTip=" + NextAgendaTip);
                lines.Add("HotkeyEnabled=" + HotkeyEnabled);
                Widgets.Write(lines);
                lines.Add("PanelX=" + PanelX);
                lines.Add("PanelY=" + PanelY);
                lines.Add("PanelPositionSaved=" + PanelPosition.HasValue);
                lines.Add("CompanionEnabled=" + CompanionEnabled);
                lines.Add("CompanionActivity=" + CompanionActivity);
                lines.Add("QuotaEnabled=" + QuotaEnabled);
                lines.Add("QuotaRefreshMinutes=" + QuotaRefreshMinutes);
                lines.Add("QuotaWarningPercent=" + QuotaWarningPercent);
                lines.Add("QuotaNormalColor=" + QuotaNormalColor);
                lines.Add("QuotaWarningColor=" + QuotaWarningColor);
                lines.Add("QuotaDepletedColor=" + QuotaDepletedColor);
                lines.Add("OverlayX=" + OverlayX);
                lines.Add("OverlayY=" + OverlayY);
                lines.Add("OverlayPositionSaved=" + OverlayPositionSaved);
                lines.Add("QuotaProviderInstanceIds=" + string.Join(",", QuotaSourceSelection.NormalizeIds(QuotaProviderInstanceIds)));
                lines.Add("QuotaProviderSelectionSaved=" + QuotaProviderSelectionSaved);
                lines.Add("CompanionLastNightReminder=" + CompanionLastNightReminder);
                lines.Add("CompanionLastBirthdayReminder=" + CompanionLastBirthdayReminder);
                lines.Add("FeishuEnabled=" + FeishuEnabled);
                lines.Add("FeishuAppId=" + FeishuAppId);
                lines.Add("FeishuSecretEnc=" + FeishuSecretEnc);
                lines.Add("FeishuCalId=" + FeishuCalId);
                lines.Add("FeishuOpenId=" + FeishuOpenId);
                lines.Add("FeishuPollMinutes=" + FeishuPollMinutes);
                lines.Add("FeishuLastSync=" + FeishuLastSync);
                lines.Add("FeishuLastError=" + FeishuSync.StoredError(FeishuLastError, FeishuLastErrorKind));
                lines.Add("FeishuLastErrorAt=" + FeishuLastErrorAt);  // F2
                lines.Add("FeishuLastErrorKind=" + FeishuLastErrorKind); // R3a：分类名持久化
                CalDav.AddSettings(lines);
                lines.Add("CalendarSyncPausedAfterRestore=" + CalendarSyncPausedAfterRestore);
                foreach (string line in lines)
                    if (line.IndexOfAny(LineBreaks) >= 0)
                        throw new InvalidDataException("设置项含换行或空字符。");
                string contents = string.Join(Environment.NewLine, lines) + Environment.NewLine;
                string backup = _preserveOriginal ? FilePath + ".before-error-migration-" + Guid.NewGuid().ToString("N") + ".bak" : null;
                LocalDataFile.Replace(FilePath, contents, _loadedBytes, backup);
                AcceptBytes(LocalDataFile.Utf8.GetBytes(contents), false);
                return true;
            }
            catch (Exception)
            {
                Warn("未能保存设置。请检查 settings.ini 是否被修改或占用，核对文件后重启刻豆。");
                return false;
            }
        }

        private static readonly char[] LineBreaks = { '\r', '\n', '\0' };

        private static bool GetBool(string v, bool fallback) { bool b; return bool.TryParse(v, out b) ? b : fallback; }
        private static int ClockValue(string value, int min, int max)
        {
            int pixels = GetInt(value, 0);
            return pixels >= min && pixels <= max ? pixels : 0;
        }

        private static int GetInt(string v, int fallback) { int i; return int.TryParse(v, out i) ? i : fallback; }

        // 恢复界面偏好，不改日程、假日文件和同步配置。
        public static void ResetToDefaults()
        {
            ResetPreferences();
            Save();
        }

        private static void ResetPreferences()
        {
            ShowSeconds = true;
            ShowWeekday = true;
            ShowDateLine = true;
            ClockFontSize = 0;
            CustomTimeFormat = "";
            MainTzId = "China Standard Time";
            MainTzFollowSystem = false; // Z1：默认不跟随系统（保持原默认行为不变）
            ShowSecondClock = false;
            SecondTzId = "UTC";
            SecondTzLabel = "UTC";
            ShowWeekNumbers = false;
            CalendarWheelByMonth = true;
            CalendarFontSize = 0;
            ShowLocalClock = true;
            ThemeMode = 0;
            Accent = DefaultAccent;
            AutoFetchHolidays = true;
            HolidaysFetchedAt = "";
            ClickActionLeft = 0;
            ClickActionMiddle = 1;
            RemindAdvanceMinutes = 0;
            ReminderHistoryEnabled = false;
            NextAgendaTip = 1;
            HotkeyEnabled = true;
            ResetPanelPosition();
            ResetDesktopModules();
        }
    }
}
