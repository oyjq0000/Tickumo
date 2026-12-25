using System;
using System.Collections.Generic;
using System.Linq;

namespace ChinaClock
{
    internal sealed class CalDavAdapter : ICalendarSyncAdapter
    {
        private readonly CalDavClient _client;
        private readonly string _url;
        private readonly TimeZoneInfo _zone;
        private readonly Dictionary<string, CalDavResource> _wire = new Dictionary<string, CalDavResource>(StringComparer.Ordinal);
        private readonly List<string> _unreadable = new List<string>();

        public CalDavAdapter(CalDavClient client, string url, TimeZoneInfo zone)
        {
            _client = client;
            _url = url;
            _zone = zone;
        }

        // Names the resources the most recent Read could not parse, so the sync
        // status can point the user at the offending remote items.
        public string ReadNotice
        {
            get
            {
                if (_unreadable.Count == 0) return null;
                return "远端有 " + _unreadable.Count + " 条日程无法读取，已按只读保留（"
                    + string.Join("；", _unreadable.Take(3)) + (_unreadable.Count > 3 ? "；…" : "") + "）。";
            }
        }

        public Dictionary<string, CalendarSyncEntry> Read()
        {
            var entries = new Dictionary<string, CalendarSyncEntry>(StringComparer.Ordinal);
            _wire.Clear();
            _unreadable.Clear();
            foreach (CalDavResource resource in _client.ReadAll(_url))
            {
                ICalendarEvent item;
                try { item = ICalendar.Parse(resource.Body, _zone); }
                catch (FormatException)
                {
                    KeepUnreadable(entries, resource);
                    continue;
                }
                if (entries.ContainsKey(item.Uid))
                    throw new InvalidOperationException("远端日历含重复 UID，已暂停同步。");
                bool revision = CalDavClient.IsStrongETag(resource.ETag);
                entries.Add(item.Uid, new CalendarSyncEntry {
                    Line = item.CanWrite ? item.Line : "", Revision = resource.ETag,
                    StartUtc = item.StartUtc,
                    CanUpdate = item.CanWrite && revision, CanDelete = item.CanDelete && revision
                });
                _wire.Add(item.Uid, resource);
            }
            return entries;
        }

        // Failure-closed: an unreadable resource stays in the snapshot as an
        // unmanaged, unwriteable, undeletable placeholder. It is never treated as
        // deleted; deletion propagation waits until it becomes readable again.
        private void KeepUnreadable(Dictionary<string, CalendarSyncEntry> entries, CalDavResource resource)
        {
            string label = ICalendar.DescribeUnreadable(resource.Body);
            string key;
            if (label != null && label.StartsWith("UID: ", StringComparison.Ordinal)) key = label.Substring(5);
            else key = "\0unreadable:" + resource.Href;
            if (entries.ContainsKey(key))
                throw new InvalidOperationException("远端日历含重复 UID，已暂停同步。");
            entries.Add(key, new CalendarSyncEntry {
                Line = "", Revision = resource.ETag, CanUpdate = false, CanDelete = false, Unreadable = true
            });
            if (label == null)
            {
                string href = resource.Href;
                int slash = href.LastIndexOf('/');
                label = slash >= 0 && slash + 1 < href.Length ? href.Substring(slash + 1) : href;
            }
            _unreadable.Add(label);
        }

        public Action PrepareCreate(string id, string line)
        {
            string body = ICalendar.Create(id, line, _zone, DateTime.UtcNow);
            if (body == null) return null;
            return delegate { _client.Create(_url, id, body); };
        }

        public Action PrepareUpdate(string id, string line)
        {
            CalDavResource resource = _wire[id];
            string body;
            try { body = ICalendar.Update(resource.Body, line, _zone, DateTime.UtcNow); }
            catch (InvalidOperationException) { return null; }
            if (body == null) return null;
            return delegate { _client.Update(_url, resource.Href, resource.ETag, body); };
        }

        public void Delete(string id)
        {
            CalDavResource resource = _wire[id];
            _client.Delete(_url, resource.Href, resource.ETag);
        }
    }
}
