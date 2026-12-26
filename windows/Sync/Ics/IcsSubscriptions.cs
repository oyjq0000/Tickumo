using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace ChinaClock
{
    // One encrypted file per calendar. Keeping these outside settings.ini keeps
    // private URLs and remote events out of configuration exports and agenda.txt.
    internal sealed class IcsSource
    {
        internal readonly string Path;
        internal readonly Uri Url;
        internal readonly int ColorIndex;
        internal string Name, Error = "";
        internal DateTime UpdatedUtc, NextUtc;
        internal bool Busy;
        internal IcsView View;

        internal IcsSource(string path, Uri url, string name, int color)
        {
            Path = path;
            Url = url;
            Name = name;
            ColorIndex = color;
        }

        internal static IcsSource ReadHeader(string path)
        {
            string[] fields = DpCred.Unprotect(File.ReadLines(path).First()).Split('\n');
            int color;
            long ticks;
            if (fields.Length != 5 || fields[0] != "ICS1"
                || !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out color)
                || color < 0 || color >= IcsSubscriptions.Colors.Length
                || !long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out ticks))
                throw new FormatException();
            return new IcsSource(path, IcsClient.Address(fields[3]), fields[4], color)
                { UpdatedUtc = new DateTime(ticks, DateTimeKind.Utc) };
        }

        internal static string CleanName(string name)
        {
            string text = (name ?? "").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ').Trim();
            return text.Length <= 48 ? text : text.Substring(0, 48);
        }

        internal IcsView Prepare(bool offline, TimeZoneInfo zone)
        {
            string data = offline ? DpCred.Unprotect(File.ReadLines(Path).Skip(1).First()) : IcsClient.Download(Url);
            DateTime now = DateTime.UtcNow;
            DateTime today = TimeZoneInfo.ConvertTimeFromUtc(now, zone).Date;
            var result = new IcsView(data, zone, today);
            result.Title = Name.Length > 0 ? Name : CleanName(result.Title);
            if (result.Title.Length == 0) result.Title = Url.Host;
            result.UpdatedUtc = offline ? UpdatedUtc : now;
            if (!offline)
            {
                string header = DpCred.Protect(string.Join("\n", "ICS1", ColorIndex.ToString(CultureInfo.InvariantCulture),
                    now.Ticks.ToString(CultureInfo.InvariantCulture), Url.AbsoluteUri, result.Title));
                string body = DpCred.Protect(data);
                if (header.Length == 0 || body.Length == 0) throw new IOException();
                // Flush the encrypted feed on the worker. Only the final rename
                // needs to be serialized with removal and editing on the UI thread.
                result.Pending = LocalDataFile.Stage(Path, LocalDataFile.Utf8.GetBytes(header + "\n" + body));
            }
            return result;
        }

        internal void Accept(IcsView view)
        {
            if (view.Pending != null)
            {
                if (File.Exists(Path)) File.Replace(view.Pending, Path, null);
                else File.Move(view.Pending, Path);
                view.Pending = null;
            }
            View = view;
            Name = view.Title;
            UpdatedUtc = view.UpdatedUtc;
            NextUtc = UpdatedUtc.AddMinutes(30);
            Error = "";
        }
    }

    internal sealed class IcsView
    {
        // Keep one row per occurrence for the subscription preview. Days indexes
        // the same rows once per covered date for the calendar grid.
        internal readonly IList<AgendaItem> Items;
        internal readonly Dictionary<DateTime, List<AgendaItem>> Days = new Dictionary<DateTime, List<AgendaItem>>();
        internal readonly string Zone;
        internal readonly DateTime Today, FirstDate, LastDate;
        internal readonly int Skipped, Count;
        internal string Title;
        internal DateTime UpdatedUtc;
        internal string Pending;

        internal IcsView(string data, TimeZoneInfo zone, DateTime today)
        {
            Today = today;
            Zone = zone.Id;
            FirstDate = today.AddDays(-62);
            LastDate = today.AddDays(366);
            var feed = ICalendar.ReadFeed(data, zone, FirstDate, LastDate.AddDays(1));
            Items = feed.Items.AsReadOnly();
            Skipped = feed.Skipped;
            Count = feed.Items.Count;
            Title = feed.Name;
            int entries = 0;
            foreach (AgendaItem item in feed.Items)
            {
                DateTime last = item.EndDate > item.Date ? item.EndDate : item.Date;
                for (DateTime day = DisplayDate(item, false); day <= last && day <= LastDate; day = day.AddDays(1))
                {
                    if (++entries > 60000) throw new InvalidDataException();
                    List<AgendaItem> rows;
                    if (!Days.TryGetValue(day, out rows)) Days.Add(day, rows = new List<AgendaItem>());
                    rows.Add(item);
                }
            }
        }

        internal IEnumerable<AgendaItem> Upcoming()
        {
            return Items.Where(item => item.Date >= Today || item.EndDate >= Today);
        }

        // Open an ongoing event on a date actually shown in the current filter.
        internal DateTime DisplayDate(AgendaItem item, bool upcoming)
        {
            DateTime first = upcoming ? Today : FirstDate;
            return item.Date < first ? first : item.Date;
        }
    }

    // State belongs to the WinForms thread. Workers return a complete replacement
    // snapshot. A removed/replaced subscription can never be resurrected by a late reply.
    internal static class IcsSubscriptions
    {
        internal static readonly Color[] Colors = { Color.FromArgb(57, 117, 211), Color.FromArgb(31, 154, 113),
            Color.FromArgb(154, 97, 207), Color.FromArgb(225, 114, 44), Color.FromArgb(213, 77, 104),
            Color.FromArgb(0, 152, 174) };
        private static readonly List<IcsSource> Sources = new List<IcsSource>();
        internal static event Action Changed;
        internal static IEnumerable<IcsSource> All { get { return Sources.AsReadOnly(); } }
        internal static bool Any { get { return Sources.Count != 0; } }
        internal static string Summary
        {
            get { return Any ? "已订阅 " + Sources.Count + " 个日历 · 每 30 分钟刷新" : "通过链接订阅 Google 日历、课程表等，只读显示"; }
        }

        internal static void Initialize(Control host)
        {
            Sources.Clear();
            try
            {
                if (Directory.Exists(AgendaStore.DataDir))
                    foreach (string path in Directory.GetFiles(AgendaStore.DataDir, "ics-*.dat").OrderBy(x => x))
                    {
                        Guid id;
                        if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path).Substring(4), "N", out id)) continue;
                        try { Sources.Add(IcsSource.ReadHeader(path)); }
                        catch (Exception) { Sources.Add(new IcsSource(path, null, "无法读取的订阅", 0) { Error = "请重新添加或移除此订阅。" }); }
                    }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            MaybePoll(host, false);
        }

        internal static void MaybePoll(Control host, bool force)
        {
            if (!Any) return;
            var zone = MainClock.Zone;
            var now = DateTime.UtcNow;
            var today = TimeZoneInfo.ConvertTimeFromUtc(now, zone).Date;
            bool started = false;
            foreach (IcsSource source in Sources)
            {
                if (source.Busy || source.Url == null) continue;
                bool reindex = source.View != null && (source.View.Zone != zone.Id || source.View.Today != today);
                if (!force && source.Error.Length > 0 && now < source.NextUtc) continue;
                bool useCache = !force && (reindex || (source.View == null && source.Error.Length == 0));
                if (!useCache && !force && now < source.NextUtc) continue;
                Run(host, source, source, useCache, null);
                started = true;
            }
            if (started) Notify();
        }

        internal static bool Duplicate(Uri url, IcsSource except)
        {
            return Sources.Any(s => s != except && s.Url == url);
        }

        internal static void Save(Control host, IcsSource old, Uri uri, string name, int color, Action<IcsSource, string> done)
        {
            string path = old != null ? old.Path : Path.Combine(AgendaStore.DataDir, "ics-" + Guid.NewGuid().ToString("N") + ".dat");
            var source = new IcsSource(path, uri, IcsSource.CleanName(name), color);
            Run(host, old, source, false, error => done(error == null ? source : null, error));
        }

        private static void Run(Control host, IcsSource old, IcsSource source, bool offline, Action<string> done)
        {
            var zone = MainClock.Zone;
            source.Busy = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                IcsView view = null;
                string error = null;
                try { view = source.Prepare(offline, zone); }
                catch (Exception ex) { error = IcsClient.Error(ex); }
                try
                {
                    host.Invoke((MethodInvoker)delegate
                    {
                        if (host.IsDisposed || host.Disposing) return;
                        source.Busy = false;
                        if (old != null && !Sources.Contains(old)) return;
                        if (Duplicate(source.Url, old)) error = "这个日历已订阅。";
                        if (error == null)
                        {
                            try
                            {
                                source.Accept(view);
                                if (old == null) Sources.Add(source);
                                else if (source != old) Sources[Sources.IndexOf(old)] = source;
                            }
                            catch (Exception ex) { error = IcsClient.Error(ex); }
                        }
                        if (offline && (error != null || source.NextUtc <= DateTime.UtcNow))
                        {
                            Run(host, source, source, false, null);
                            if (error == null) Notify();
                            return;
                        }
                        if (error != null)
                        {
                            source.Error = error;
                            source.NextUtc = DateTime.UtcNow.AddMinutes(5);
                        }
                        Notify();
                        if (done != null) done(error);
                    });
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.InvalidAsynchronousStateException) { }
                finally
                {
                    // A cancelled editor or a subscription removed mid-download
                    // must not leave a second copy of the feed on disk.
                    if (view != null && view.Pending != null) LocalDataFile.DeleteTemp(view.Pending);
                }
            });
        }

        internal static void Remove(IcsSource source)
        {
            if (!Sources.Contains(source)) return;
            File.Delete(source.Path);
            Sources.Remove(source);
            Notify();
        }

        private static void Notify()
        {
            if (Changed != null) Changed();
        }

        internal static IEnumerable<Color> Marks(DateTime day)
        {
            foreach (var s in Sources)
                if (s.View != null && s.View.Zone == MainClock.Zone.Id && s.View.Days.ContainsKey(day.Date))
                    yield return Colors[s.ColorIndex];
        }

        internal static IEnumerable<AgendaItem> On(DateTime day)
        {
            foreach (var s in Sources)
            {
                List<AgendaItem> rows;
                if (s.View == null || s.View.Zone != MainClock.Zone.Id || !s.View.Days.TryGetValue(day.Date, out rows)) continue;
                foreach (var row in rows)
                {
                    var item = row.Copy(day.Date);
                    if (row.Date != day.Date) item.Time = null;
                    item.Text += "（" + s.Name + "）";
                    item.SubscriptionColor = Colors[s.ColorIndex];
                    yield return item;
                }
            }
        }
    }
}
