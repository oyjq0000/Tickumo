using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Threading;

namespace ChinaClock
{
    // ============================ 假日数据源 ============================

    // B1：从 NateScarlet/holiday-cn（依据国务院公告整理的调休数据）拉取当年+次年
    // 休/班数据。jsDelivr/raw 多镜像逐个尝试，成功后写本地缓存；离线时用缓存，
    // 连缓存都没有时退回内置规则。角标优先级：holidays.txt 手动 > 在线 > 内置。
    internal static class HolidayFeed
    {
        private static readonly object FetchGate = new object();
        private static readonly object PublicationGate = new object();
        private static volatile Snapshot _snapshot;
        private static bool _fetching;
        private static Action<bool> _onFetched;

        // Published dictionaries are complete snapshots. Callers only read these values.
        public static Dictionary<DateTime, string> Data
        {
            get { Snapshot snapshot = _snapshot; return snapshot == null ? null : snapshot.Badges; }
        }

        public static readonly string CachePath = Path.Combine(AgendaStore.DataDir, "holidays-cache.txt");
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        internal sealed class Snapshot
        {
            internal readonly Dictionary<DateTime, string> Badges = new Dictionary<DateTime, string>();
            internal readonly Dictionary<DateTime, string> Names = new Dictionary<DateTime, string>();
            internal readonly List<int> UpdatedYears = new List<int>();

            internal void ReplaceYear(int year, Dictionary<DateTime, string> badges, Dictionary<DateTime, string> names)
            {
                foreach (DateTime date in new List<DateTime>(Badges.Keys))
                    if (date.Year == year) { Badges.Remove(date); Names.Remove(date); }
                foreach (KeyValuePair<DateTime, string> row in badges) Badges.Add(row.Key, row.Value);
                foreach (KeyValuePair<DateTime, string> row in names) Names.Add(row.Key, row.Value);
                UpdatedYears.Add(year);
            }
        }

        private static readonly string[] Mirrors =
        {
            "https://cdn.jsdelivr.net/gh/NateScarlet/holiday-cn@master/{0}.json",
            "https://fastly.jsdelivr.net/gh/NateScarlet/holiday-cn@master/{0}.json",
            "https://raw.githubusercontent.com/NateScarlet/holiday-cn/master/{0}.json",
        };

        // 启动时用缓存先行（离线也有角标）；缓存 v2 格式 "yyyy-MM-dd|休|节日名"
        public static void LoadCache()
        {
            lock (PublicationGate)
            {
                try
                {
                    Snapshot snapshot = ParseCache(LocalDataFile.ReadOptional(CachePath));
                    if (snapshot.Badges.Count > 0) Publish(snapshot);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (System.Text.DecoderFallbackException) { }
            }
        }

        public static void FetchAsync(Action<bool> done)
        {
            FetchAsync(done, MainClock.Now.Date);
        }

        internal static void FetchAsync(Action<bool> done, DateTime mainDay)
        {
            if (BeginFetch(done)) ThreadPool.QueueUserWorkItem(delegate { CompleteFetch(mainDay.Year); });
        }

        private static bool BeginFetch(Action<bool> done)
        {
            lock (FetchGate)
            {
                _onFetched += done;
                if (_fetching) return false;
                _fetching = true;
                return true;
            }
        }

        private static bool CompleteFetch(int firstYear)
        {
            bool ok = false;
            try { ok = FetchCore(firstYear); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Text.DecoderFallbackException) { }
            Action<bool> notify;
            lock (FetchGate)
            {
                notify = _onFetched;
                _onFetched = null;
                _fetching = false;
            }
            if (notify != null)
                foreach (Action<bool> callback in notify.GetInvocationList())
                    try { callback(ok); } catch { }
            return ok;
        }

        public static bool FetchOnce() { return BeginFetch(null) && CompleteFetch(MainClock.Now.Year); }

        private static bool FetchCore(int firstYear)
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | ServicePointManager.SecurityProtocol; }
            catch { }
            Snapshot snapshot = UpdateCache(CachePath, firstYear, DownloadCandidates, Publish);
            if (snapshot == null) return false;
            lock (CalendarSync.SelectionGate)
            {
                Settings.HolidaysFetchedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm", Invariant) + "（更新 "
                    + string.Join("、", snapshot.UpdatedYears) + " 年）";
                Settings.Save();
            }
            return true;
        }

        private static IEnumerable<string> DownloadCandidates(int year)
        {
            foreach (string mirror in Mirrors)
                yield return HttpGet(string.Format(Invariant, mirror, year), 8000);
        }

        // Network and parsing happen without a publication lock. The commit merges successful
        // years into the latest readable cache and keeps all other years as they were.
        internal static Snapshot UpdateCache(string path, int firstYear, Func<int, IEnumerable<string>> candidates,
            Action<Snapshot> publish = null)
        {
            var downloads = new Dictionary<int, Snapshot>();
            foreach (int year in new[] { firstYear, firstYear + 1 })
                foreach (string candidate in candidates(year))
                {
                    var names = new Dictionary<DateTime, string>();
                    Dictionary<DateTime, string> part = CalendarData.ParseHolidayCn(candidate, names, year);
                    if (part.Count == 0) continue;
                    var data = new Snapshot();
                    data.ReplaceYear(year, part, names);
                    downloads.Add(year, data);
                    break;
                }
            if (downloads.Count == 0) return null;
            lock (PublicationGate)
            {
                byte[] original = LocalDataFile.ReadOptional(path);
                Snapshot merged = ParseCache(original);
                foreach (KeyValuePair<int, Snapshot> year in downloads)
                    merged.ReplaceYear(year.Key, year.Value.Badges, year.Value.Names);
                var lines = new List<string>();
                foreach (KeyValuePair<DateTime, string> row in merged.Badges)
                {
                    string name;
                    merged.Names.TryGetValue(row.Key, out name);
                    lines.Add(row.Key.ToString("yyyy-MM-dd", Invariant) + "|" + row.Value + "|" + name);
                }
                lines.Sort(StringComparer.Ordinal);
                LocalDataFile.Replace(path, string.Join(Environment.NewLine, lines) + Environment.NewLine, original);
                if (publish != null) publish(merged);
                return merged;
            }
        }

        private static Snapshot ParseCache(byte[] bytes)
        {
            var snapshot = new Snapshot();
            using (var reader = new StringReader(LocalDataFile.ReadText(bytes)))
            {
                string raw;
                while ((raw = reader.ReadLine()) != null)
                {
                    string[] fields = raw.Trim().Split(new[] { '|' }, 3);
                    DateTime day;
                    if (fields.Length < 2 || !DateTime.TryParseExact(fields[0], "yyyy-MM-dd", Invariant, DateTimeStyles.None, out day))
                        continue;
                    snapshot.Badges[day] = fields[1] == "班" ? "班" : "休";
                    if (fields.Length == 3 && fields[2].Length > 0) snapshot.Names[day] = fields[2];
                }
            }
            return snapshot;
        }

        private static void Publish(Snapshot snapshot)
        {
            CalendarData.SetOnlineData(snapshot.Badges, snapshot.Names);
            _snapshot = snapshot;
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
                using (var input = resp.GetResponseStream())
                    return Json.ReadLimited(input, 2 * 1024 * 1024);
            }
            catch { return null; }
        }
    }
}
