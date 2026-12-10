using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ChinaClock
{
    internal static class CalDavSubscription
    {
        private static readonly string CachePath = Path.Combine(AgendaStore.DataDir, "caldav-subscription.txt");
        private static readonly string ProtectedPath = Path.Combine(AgendaStore.DataDir, "caldav-protected.txt");
        private const string DateFormat = "yyyyMMdd";
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private static readonly List<AgendaItem> Empty = new List<AgendaItem>();
        private static volatile Snapshot _snapshot;
        private static volatile Snapshot _protected;

        private sealed class Snapshot
        {
            public readonly CalDavProfile Profile;
            public readonly string Zone;
            public readonly List<AgendaItem> Items;

            public Snapshot(CalDavProfile profile, TimeZoneInfo zone, List<AgendaItem> items)
            {
                Profile = profile;
                Zone = zone.Id;
                Items = items;
            }
        }

        private static string Key(CalDavProfile profile, TimeZoneInfo zone, string url)
        {
            return CalendarSyncState.Fingerprint(new[] { "subscription-v1", profile.Binding(url), zone.Id });
        }

        internal static void Load(CalDavProfile profile, TimeZoneInfo zone)
        {
            _snapshot = profile.HasSubscription ? LoadOne(profile, zone, profile.SubscriptionUrl, CachePath) : null;
            _protected = profile.Writes ? LoadOne(profile, zone, profile.WriteUrl, ProtectedPath) : null;
        }

        private static Snapshot LoadOne(CalDavProfile profile, TimeZoneInfo zone, string url, string path)
        {
            try
            {
                string[] lines = File.ReadAllLines(path);
                if (lines.Length == 0 || lines[0] != Key(profile, zone, url)) return null;
                var items = lines.Skip(1).Select(DecodeRow).ToList();
                return new Snapshot(profile, zone, items);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (FormatException) { }
            return null;
        }

        internal static bool Refresh(CalDavClient client, CalDavProfile profile, TimeZoneInfo zone, ISet<string> only = null)
        {
            DateTime today = DateTime.UtcNow.Date;
            var rows = new List<AgendaItem>();
            bool protectedEvents = only != null;
            string url = protectedEvents ? profile.WriteUrl : profile.SubscriptionUrl;
            if (only == null || only.Count > 0)
                foreach (CalDavResource resource in client.ReadExpanded(url, today.AddDays(-62), today.AddDays(367)))
                    rows.AddRange(ICalendar.ReadOccurrences(resource.Body, zone, only));

            // Stable order across calendar-query responses. Identical VEVENTs
            // can still be distinct occurrences on the subscribed calendar.
            var ordered = rows.OrderBy(row => row.Date).ThenBy(row => row.Time, StringComparer.Ordinal)
                .ThenBy(row => row.Text, StringComparer.Ordinal).ThenBy(row => row.EndDate).ToList();
            var lines = new List<string> { Key(profile, zone, url) };
            lines.AddRange(ordered.Select(EncodeRow));
            lock (CalendarSync.SelectionGate)
            {
                if (!ReferenceEquals(profile, Settings.CalDav)) return false;
                Snapshot old = protectedEvents ? _protected : _snapshot;
                bool changed = old == null || old.Zone != zone.Id || !ReferenceEquals(old.Profile, profile)
                    || !old.Items.Select(EncodeRow).SequenceEqual(lines.Skip(1));
                // Avoid creating an empty supplemental cache for calendars with
                // only ordinary, editable events.
                if (!protectedEvents || only.Count != 0 || File.Exists(ProtectedPath))
                    CalendarSyncState.WriteAtomic(protectedEvents ? ProtectedPath : CachePath, lines);
                var snapshot = new Snapshot(profile, zone, ordered);
                if (protectedEvents) _protected = snapshot;
                else _snapshot = snapshot;
                return changed;
            }
        }

        private static string EncodeRow(AgendaItem item)
        {
            return item.Date.ToString(DateFormat, Invariant) + "\t" + item.EndDate.ToString(DateFormat, Invariant)
                + "\t" + (item.Time ?? "") + "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(item.Text));
        }

        private static AgendaItem DecodeRow(string row)
        {
            string[] parts = row.Split('\t');
            if (parts.Length != 4) throw new FormatException();
            return new AgendaItem {
                Date = DateTime.ParseExact(parts[0], DateFormat, Invariant),
                EndDate = DateTime.ParseExact(parts[1], DateFormat, Invariant),
                Time = parts[2].Length == 0 ? null : parts[2],
                Text = Encoding.UTF8.GetString(Convert.FromBase64String(parts[3]))
            };
        }

        private static List<AgendaItem> Current(Snapshot snapshot)
        {
            return snapshot != null && ReferenceEquals(snapshot.Profile, Settings.CalDav)
                && snapshot.Zone == MainClock.Zone.Id ? snapshot.Items : Empty;
        }

        internal static bool Has(DateTime date)
        {
            return Current(_snapshot).Any(item => Occurs(item, date.Date))
                || Current(_protected).Any(item => Occurs(item, date.Date));
        }

        internal static List<AgendaItem> On(DateTime date)
        {
            var items = new List<AgendaItem>();
            Append(items, Current(_snapshot), date.Date, "（订阅）");
            Append(items, Current(_protected), date.Date, "（远端只读）");
            return items;
        }

        private static void Append(List<AgendaItem> items, List<AgendaItem> source, DateTime date, string label)
        {
            foreach (AgendaItem item in source)
            {
                if (!Occurs(item, date)) continue;
                AgendaItem display = item.Copy(date);
                display.Text += label;
                items.Add(display);
            }
        }

        private static bool Occurs(AgendaItem item, DateTime date)
        {
            return item.Date.Date == date || (item.Date.Date < date && item.EndDate.Date >= date);
        }
    }
}
