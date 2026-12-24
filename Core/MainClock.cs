using System;
using System.Globalization;

namespace ChinaClock
{
    // ============================ 主时区 ============================

    // F3：主时区可指定（默认北京时间），任务栏时钟、日历面板、日程提醒全部跟随。
    // 旧版 Id "Local" 与主时区下拉框的「跟随系统」选项均使用 Windows 系统
    // 时区，且运行中被改时区要能察觉（.NET 把 TimeZoneInfo.Local 缓存到进程里，
    // 不 ClearCachedData 永远读到旧值，见 PollSystemZone）。settings.ini 里的 Id
    // 失效（系统升级改名、手改错字等）时回退北京时间，绝不抛异常。结果按 Id 缓存，
    // 设置变更即切换。
    internal static class MainClock
    {
        public const string LocalMarker = "Local";
        private static readonly object ZoneGate = new object();
        private static TimeZoneInfo _zone;
        private static string _requested;
        private static string _systemSig;            // Z2：跟随模式下已采用的系统时区签名
        private static readonly TimeZoneInfo Fallback = SafeFind("China Standard Time") ?? TimeZoneInfo.Utc;

        // 是否跟随只认这一处（ClockForm.PollSystemZoneFromUi 与 Zone 同源，避免口径不一）
        internal static bool FollowSystem { get { return Settings.MainTzFollowSystem || Settings.MainTzId == LocalMarker; } }

        public static TimeZoneInfo Zone
        {
            get
            {
                lock (ZoneGate)
                {
                    string id = FollowSystem ? LocalMarker : Settings.MainTzId;
                    if (_zone == null || _requested != id)
                    {
                        _zone = Resolve(id);
                        _requested = id;
                        _systemSig = ZoneSignature(_zone);
                    }
                    return _zone;
                }
            }
        }

        // 第一时区的当前时间及时刻换算入口：时钟、日程与额度共用，不依赖 Windows 系统时区。
        public static DateTime Now { get { return ConvertFromUtc(DateTime.UtcNow); } }

        public static DateTime ConvertFromUtc(DateTime utc)
        {
            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);
        }

        // Z2：时区签名——Id/基准偏移/是否夏令时/当前偏移/半年后偏移，任一变化都算
        // "系统时区变了"（供 PollSystemZone 与 --selftest 的 ShouldSwitchZone 判定）
        internal static string ZoneSignature(TimeZoneInfo z)
        {
            if (z == null) return null;
            try
            {
                DateTime now = DateTime.UtcNow;
                return z.Id + "|" + z.BaseUtcOffset + "|" + z.SupportsDaylightSavingTime
                    + "|" + z.GetUtcOffset(now) + "|" + z.GetUtcOffset(now.AddMonths(6));
            }
            catch { return z.Id; }
        }

        // Z2：纯函数判定——缓存签名与最新时区不一致 = 需要切换（任一输入为 null 不切换）
        internal static bool ShouldSwitchZone(string cachedSig, TimeZoneInfo fresh)
        {
            return fresh != null && cachedSig != null && ZoneSignature(fresh) != cachedSig;
        }

        // Z2：跟随模式下轮询系统时区是否被改（UI 定时器 4s 一拍 + WM_TIMECHANGE/
        // WM_SETTINGCHANGE 即时触发）；非跟随模式立即返回 false。检测到变化就换
        // _zone 并返回 true，调用方（ClockForm.PollSystemZoneFromUi）据此刷新界面。
        // 时区、请求 ID 和签名在同一个锁内发布，后台查询不能看到部分更新。
        public static bool PollSystemZone()
        {
            if (!FollowSystem) return false;
            try
            {
                TimeZoneInfo fresh = ReadSystemZone();
                lock (ZoneGate)
                {
                    if (!FollowSystem || !ShouldSwitchZone(_systemSig, fresh)) return false;
                    _systemSig = ZoneSignature(fresh);
                    _zone = fresh;
                    _requested = LocalMarker;
                    return true;
                }
            }
            catch { return false; }
        }

        // Z2：读当前系统时区。.NET 进程内缓存 TimeZoneInfo.Local，Windows 改时区后
        // 必须先 ClearCachedData 才能拿到新值
        private static TimeZoneInfo ReadSystemZone()
        {
            TimeZoneInfo z;
            return TryReadSystemZone(out z) ? z : Fallback;
        }

        private static bool TryReadSystemZone(out TimeZoneInfo z)
        {
            try { TimeZoneInfo.ClearCachedData(); z = TimeZoneInfo.Local; return true; }
            catch { z = null; return false; }
        }

        // Z2：时区展示名——本地化名称 + 当前 UTC 偏移（夏令时期间用夏令时名），
        // 如「太平洋标准时间（UTC-8）」；名称为空或以 @ 开头（MUI 资源串未展开）时回退时区 Id
        internal static string ZoneLabel(TimeZoneInfo z)
        {
            if (z == null) return "";
            string name;
            try { name = z.IsDaylightSavingTime(DateTime.UtcNow) ? z.DaylightName : z.StandardName; }
            catch { name = ""; }
            if (name == null || name.Length == 0 || name[0] == '@') name = z.Id;
            string off = OffsetText(z);
            return off.Length > 0 ? name + "（" + off + "）" : name;
        }

        // 当前系统时区的展示名（设置窗选择「跟随系统」后的说明文字用）。名称与偏移
        // 必须取自同一个系统时区——不能一处读 Local、一处取 Zone：未跟随时 Zone 是固定
        // 时区，两者不同（读不到系统时区返回空串，由调用方给兜底文案）
        public static string SystemZoneLabel()
        {
            TimeZoneInfo z;
            return TryReadSystemZone(out z) ? ZoneLabel(z) : "";
        }

        // Z2：UTC 偏移文本（含夏令时），如 UTC+8 / UTC-8:30（设置窗下拉项与系统时区
        // 描述共用同一份换算，避免两处口径漂移）；解析失败返回空串
        internal static string OffsetText(TimeZoneInfo z)
        {
            try
            {
                int m = (int)Math.Round(z.GetUtcOffset(DateTime.Now).TotalMinutes);
                string sign = m == 0 ? "±" : (m < 0 ? "-" : "+");
                m = Math.Abs(m);
                return "UTC" + sign + (m % 60 == 0 ? (m / 60).ToString() : (m / 60) + ":" + (m % 60).ToString("00"));
            }
            catch { return ""; }
        }

        // Z2：--selftest 用——清掉时区缓存，后续 Zone 按当前 Settings 重新解析
        internal static void ResetForTest() { lock (ZoneGate) { _zone = null; _requested = null; _systemSig = null; } }

        private static TimeZoneInfo Resolve(string id)
        {
            if (id == LocalMarker) return ReadSystemZone(); // Z2：先清 .NET 缓存再取本机时区
            return SafeFind(id) ?? Fallback;
        }

        private static TimeZoneInfo SafeFind(string id)
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch { return null; }
        }
    }

    // ============================ 本机时间 ============================

    // F2：本机时区与主时区不同时提供本机时间行；一致（时区相同或偏移相同）
    // 返回 Distinct=false，各显示处自动隐藏，避免主时钟与本机行重复显示同样时间。
    internal static class LocalClock
    {
        public static bool Distinct
        {
            get
            {
                try
                {
                    TimeZoneInfo main = MainClock.Zone;
                    if (string.Equals(main.Id, TimeZoneInfo.Local.Id, StringComparison.OrdinalIgnoreCase)) return false;
                    return main.GetUtcOffset(DateTime.UtcNow) != TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow);
                }
                catch { return false; }
            }
        }

        // 面板头部大时间右侧（紧凑）
        public static string ShortText { get { return "本地 " + DateTime.Now.ToString("HH:mm"); } }

        // 悬停提示（完整）
        public static string PanelText { get { return "本地时间 " + DateTime.Now.ToString("HH:mm"); } }

        // 三处显示统一开关：设置开关 + 时区确实不同
        public static bool Enabled { get { return Settings.ShowLocalClock && Distinct; } }
    }
}
