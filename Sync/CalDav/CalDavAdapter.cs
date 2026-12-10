using System;
using System.Collections.Generic;

namespace ChinaClock
{
    internal sealed class CalDavAdapter : ICalendarSyncAdapter
    {
        private readonly CalDavClient _client;
        private readonly string _url;
        private readonly TimeZoneInfo _zone;
        private readonly Dictionary<string, CalDavResource> _wire = new Dictionary<string, CalDavResource>(StringComparer.Ordinal);

        public CalDavAdapter(CalDavClient client, string url, TimeZoneInfo zone)
        {
            _client = client;
            _url = url;
            _zone = zone;
        }

        public Dictionary<string, CalendarSyncEntry> Read()
        {
            var entries = new Dictionary<string, CalendarSyncEntry>(StringComparer.Ordinal);
            _wire.Clear();
            foreach (CalDavResource resource in _client.ReadAll(_url))
            {
                ICalendarEvent item = ICalendar.Parse(resource.Body, _zone);
                if (entries.ContainsKey(item.Uid))
                    throw new FormatException("远端日历含重复 UID，已暂停同步。");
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
