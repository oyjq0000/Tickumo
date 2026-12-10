using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ChinaClock
{
    // ============================ 假日数据源 ============================

    // B1：从 NateScarlet/holiday-cn（依据国务院公告整理的调休数据）拉取当年+次年
    // 休/班数据。jsDelivr/raw 多镜像逐个尝试，成功后写本地缓存；离线时用缓存，
    // 连缓存都没有时退回内置规则。角标优先级：holidays.txt 手动 > 在线 > 内置。
    internal static class HolidayFeed
    {
        public static Dictionary<DateTime, string> Data;  // null=尚未加载
        public static DateTime? LastFetch;
        private static bool _fetching;

        public static readonly string CachePath = Path.Combine(AgendaStore.DataDir, "holidays-cache.txt");

        private static readonly string[] Mirrors =
        {
            "https://cdn.jsdelivr.net/gh/NateScarlet/holiday-cn@master/{0}.json",
            "https://fastly.jsdelivr.net/gh/NateScarlet/holiday-cn@master/{0}.json",
            "https://raw.githubusercontent.com/NateScarlet/holiday-cn/master/{0}.json",
        };

        // 启动时用缓存先行（离线也有角标）；缓存 v2 格式 "yyyy-MM-dd|休|节日名"
        public static void LoadCache()
        {
            try
            {
                if (!File.Exists(CachePath)) return;
                var dict = new Dictionary<DateTime, string>();
                var names = new Dictionary<DateTime, string>();
                foreach (string raw in File.ReadAllLines(CachePath))
                {
                    string line = raw.Trim();
                    string[] parts = line.Split('|');
                    if (parts.Length < 2) continue;
                    DateTime d;
                    if (!DateTime.TryParseExact(parts[0], "yyyy-MM-dd",
                            CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) continue;
                    dict[d.Date] = parts[1] == "班" ? "班" : "休";
                    if (parts.Length >= 3 && parts[2].Length > 0 && !names.ContainsKey(d.Date)) names[d.Date] = parts[2];
                }
                if (dict.Count > 0) { Data = dict; CalendarData.SetOnlineData(dict, names); }
            }
            catch { }
        }

        public static void FetchAsync(Action<bool> done)
        {
            if (_fetching) return;
            _fetching = true;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = false;
                try { ok = FetchOnce(); } catch { }
                _fetching = false;
                if (done != null) done(ok);
            });
        }

        public static bool FetchOnce()
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | ServicePointManager.SecurityProtocol; }
            catch { }
            int y = DateTime.Now.Year;
            var merged = new Dictionary<DateTime, string>();
            var mergedNames = new Dictionary<DateTime, string>();
            foreach (int yy in new[] { y, y + 1 })
                foreach (string tpl in Mirrors)
                {
                    string json = HttpGet(string.Format(tpl, yy), 8000);
                    if (json == null) continue;
                    var part = CalendarData.ParseHolidayCn(json, mergedNames);
                    if (part.Count == 0) continue;
                    foreach (KeyValuePair<DateTime, string> kv in part) merged[kv.Key] = kv.Value;
                    break; // 该年成功即尝试下一年
                }
            if (merged.Count == 0) return false;

            Data = merged;
            CalendarData.SetOnlineData(merged, mergedNames);
            LastFetch = DateTime.Now;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CachePath));
                List<string> lines = new List<string>();
                foreach (KeyValuePair<DateTime, string> kv in merged)
                    lines.Add(kv.Key.ToString("yyyy-MM-dd") + "|" + kv.Value + "|" +
                        (mergedNames.ContainsKey(kv.Key) ? mergedNames[kv.Key] : ""));
                lines.Sort();
                File.WriteAllLines(CachePath, lines.ToArray());
            }
            catch { }
            Settings.HolidaysFetchedAt = LastFetch.Value.ToString("yyyy-MM-dd HH:mm") + "（" + merged.Count + " 条）";
            Settings.Save();
            return true;
        }

        private static string HttpGet(string url, int timeoutMs)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.UserAgent = "ChinaClock/1.0";
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream()))
                    return sr.ReadToEnd();
            }
            catch { return null; }
        }
    }
}
