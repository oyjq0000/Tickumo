using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;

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
        public static string CustomTimeFormat = "";  // 非空时优先生效（DateTime 格式串）
        public static string MainTzId = "China Standard Time"; // 主时区（F3）：时钟/日历/提醒跟随；特殊值 "Local"=跟随本机（Z2 兼容别名）
        public static bool MainTzFollowSystem = false; // Z1：主时区跟随系统；勾选后与 Windows 时区一致，MainTzId 仍保存用户选定的固定时区，取消勾选即恢复
        public static bool ShowSecondClock = false;  // 第二时区双时钟（A3）
        public static string SecondTzId = "UTC";     // Windows 时区 Id
        public static string SecondTzLabel = "UTC";
        public static bool ShowWeekNumbers = false;  // 日历左侧周数列（B2）
        public static bool CalendarWheelByMonth = true;
        internal const int MaxCalendarFontSize = 10;
        public static int CalendarFontSize = 0;      // 100% 起，每档增加 10%
        public static bool ShowLocalClock = true;    // 本机时间行（F2）：本机时区≠主时区时显示（一致自动隐藏）
        public static int ThemeMode = 0;             // 0=跟随系统 1=浅色 2=深色（C1）
        public static string Accent = "#4472C4";     // 强调色（C3）
        public static bool AutoFetchHolidays = true; // B1：每日自动更新假日数据
        public static string HolidaysFetchedAt = "";
        public static int ClickActionLeft = 0;       // 时钟左键单击：0=日历面板 1=设置 2=新建日程 3=无 4=通知中心
        public static int ClickActionMiddle = 1;     // 中键：0=日历面板 1=设置 2=新建日程 3=无 4=通知中心
        public static int RemindAdvanceMinutes = 0;  // 日程到点提醒提前量（分钟，0=到点才提醒）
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
        internal static bool CompactClock;
        internal static string CompactTime = "HH:mm:ss", CompactDate = "M/d {周}";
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
        // R3a：错误分类的持久化名（FeishuErrorKind.ToString()，如 FieldMissing）。
        // 仅凭文本重启进程后无法可靠区分"本地错误/网络错误"，所以分类结果本身落盘；
        // 界面判断是否提供修复按钮优先读它（FeishuSync.ParseErrorKind 还原）
        public static string FeishuLastErrorKind = "";
        internal static volatile CalDavProfile CalDav = CalDavProfile.Empty;
        internal static volatile bool CalendarSyncPausedAfterRestore;

        // 数据目录与 AgendaStore 同源（CHINA_CLOCK_DATA_DIR 可整体指向独立目录，审查 T15）
        public static readonly string FilePath = Path.Combine(AgendaStore.DataDir, "settings.ini");

        public static void Load()
        {
            lock (CalendarSync.SelectionGate) LoadCore();
        }

        private static void LoadCore()
        {
            try { LoadLines(File.ReadAllLines(FilePath, LocalDataFile.Utf8)); }
            catch (FileNotFoundException) { LoadMissingFile(); }
            catch (DirectoryNotFoundException) { LoadMissingFile(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (DecoderFallbackException) { }
        }

        private static void LoadMissingFile()
        {
            NextAgendaTip = 1;
            ClockFontSize = 0;
            CalendarWheelByMonth = true;
            CalendarFontSize = 0;
            ResetPanelPosition();
            ResetDesktopModules();
            ResetFeishu();
            FeishuApi.InvalidateToken();
            CalDav = CalDavProfile.Empty;
            CalendarSyncPausedAfterRestore = false;
        }

        internal static void LoadLines(IEnumerable<string> lines)
        {
            NextAgendaTip = 1;
            ClockFontSize = 0;
            CalendarWheelByMonth = true;
            CalendarFontSize = 0;
            ResetPanelPosition();
            ResetDesktopModules();
            string oldAppId = FeishuAppId, oldSecret = FeishuSecretEnc;
            ResetFeishu();
            CalendarSyncPausedAfterRestore = false;
            var calDav = new Dictionary<string, string>(StringComparer.Ordinal);
            string toolbarVersion = null;
            foreach (string raw in lines)
            {
                int i = raw.IndexOf('=');
                if (i <= 0) continue;
                string key = raw.Substring(0, i).Trim(), value = raw.Substring(i + 1).Trim();
                if (key == "ToolbarOrderVersion") toolbarVersion = value;
                else if (key.StartsWith("CalDav", StringComparison.Ordinal)) calDav[key] = value;
                else ApplyLine(key, value);
            }
            // 只迁移对应版本的默认布局，不覆盖用户自行固定或重排的入口。
            if ((toolbarVersion == null && ToolbarOrder == CalendarToolbar.LegacyDefault) ||
                (toolbarVersion == "2" && ToolbarOrder == CalendarToolbar.PreviousDefault))
                ToolbarOrder = CalendarToolbar.Default;
            CalDavProfile loaded = CalDavProfile.Load(calDav);
            if (!CalDav.SameAs(loaded)) CalDav = loaded;
            if (FeishuAppId != oldAppId || FeishuSecretEnc != oldSecret) FeishuApi.InvalidateToken();
            FinishLoad();
        }

        private static void ResetDesktopModules()
        {
            ToolbarOrder = CalendarToolbar.Default;
            CompactClock = false;
            CompactTime = "HH:mm:ss";
            CompactDate = "M/d {周}";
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
                case "CompactDate": if (ClockTemplate.IsValid(v)) CompactDate = v; break;
                case "CustomTimeFormat": CustomTimeFormat = v; break;
                case "MainTzId": if (v.Length > 0) MainTzId = v; break;
                case "MainTzFollowSystem": MainTzFollowSystem = GetBool(v, MainTzFollowSystem); break; // Z1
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
                case "ThemeMode": ThemeMode = GetInt(v, ThemeMode); break;
                case "Accent": if (v.Length > 0) Accent = v; break;
                case "AutoFetchHolidays": AutoFetchHolidays = GetBool(v, AutoFetchHolidays); break;
                case "HolidaysFetchedAt": HolidaysFetchedAt = v; break;
                case "ClickActionLeft": ClickActionLeft = GetInt(v, ClickActionLeft); break;
                case "ClickActionMiddle": ClickActionMiddle = GetInt(v, ClickActionMiddle); break;
                case "RemindAdvanceMinutes": RemindAdvanceMinutes = GetInt(v, RemindAdvanceMinutes); break;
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
            lock (CalendarSync.SelectionGate) TrySave();
        }

        internal static bool TrySave()
        {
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
                lines.Add("AutoFetchHolidays=" + AutoFetchHolidays);
                lines.Add("HolidaysFetchedAt=" + HolidaysFetchedAt);
                lines.Add("ClickActionLeft=" + ClickActionLeft);
                lines.Add("ClickActionMiddle=" + ClickActionMiddle);
                lines.Add("RemindAdvanceMinutes=" + RemindAdvanceMinutes);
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
                lines.Add("FeishuLastError=" + FeishuLastError);      // F2：失败状态持久化
                lines.Add("FeishuLastErrorAt=" + FeishuLastErrorAt);  // F2
                lines.Add("FeishuLastErrorKind=" + FeishuLastErrorKind); // R3a：分类名持久化
                CalDav.AddSettings(lines);
                lines.Add("CalendarSyncPausedAfterRestore=" + CalendarSyncPausedAfterRestore);
                LocalDataFile.Replace(FilePath, string.Join(Environment.NewLine, lines) + Environment.NewLine, LocalDataFile.ReadOptional(FilePath));
                return true;
            }
            catch { return false; }
        }

        private static bool GetBool(string v, bool fallback) { bool b; return bool.TryParse(v, out b) ? b : fallback; }
        private static int GetInt(string v, int fallback) { int i; return int.TryParse(v, out i) ? i : fallback; }

    // 恢复默认设置（只动 settings.ini 对应项；agenda.txt/holidays.txt 用户数据
    // 与飞书同步配置不受影响）
    public static void ResetToDefaults()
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
            Accent = "#4472C4";
            AutoFetchHolidays = true;
            HolidaysFetchedAt = "";
            ClickActionLeft = 0;
            ClickActionMiddle = 1;
            RemindAdvanceMinutes = 0;
            NextAgendaTip = 1;
            HotkeyEnabled = true;
            ResetPanelPosition();
            ResetDesktopModules();
            Save();
        }
    }
}
