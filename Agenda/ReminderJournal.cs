using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ChinaClock
{
    internal sealed class ReminderNotice
    {
        internal string Id, Title, Text, Time;
        internal DateTime Day;
        internal bool AllDay;
        public override string ToString()
        {
            return Day.ToString("M/d") + "  " + (Time ?? Title) + "   " + Text.Replace("\n", " ");
        }
    }

    // UI 线程独占。只记发生日、规则摘要和延后期限，显示文字每次从仍有效的日程重建。
    internal sealed class ReminderJournal
    {
        private sealed class Entry
        {
            internal DateTime Day;
            internal long Due;
        }

        private readonly string _path;
        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>();
        private readonly HashSet<string> _pending = new HashSet<string>();
        private byte[] _original;
        private bool _dirty;
        internal bool SaveFailed { get; private set; }

        internal ReminderJournal(string path)
        {
            _path = path;
            if (path == null) return;
            try
            {
                _original = LocalDataFile.ReadOptional(path);
                foreach (string line in LocalDataFile.ReadText(_original).Split('\n'))
                {
                    string[] parts = line.TrimEnd('\r').Split('\t');
                    DateTime day;
                    long due;
                    if (parts.Length != 3 || parts[1].Length != 64 ||
                        !DateTime.TryParseExact(parts[0], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day) ||
                        !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out due) || due > DateTime.MaxValue.Ticks) continue;
                    _entries[parts[1]] = new Entry { Day = day, Due = due };
                }
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException || ex is DecoderFallbackException)) throw;
                SaveFailed = true;
            }
        }

        internal static string Identity(DateTime day, string key)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(
                    day.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "|" + key))).Replace("-", "");
        }

        internal bool HasPending(DateTime day)
        {
            return _entries.Values.Any(e => e.Due != 0 && e.Day == day);
        }

        internal bool Due(DateTime utc)
        {
            return _entries.Values.Any(e => e.Due > 0 && e.Due <= utc.Ticks);
        }

        internal void Begin(DateTime today)
        {
            _pending.Clear();
            foreach (string id in _entries.Keys.ToArray())
            {
                var item = _entries[id];
                if (item.Day < today.AddDays(-1) || item.Day > today.AddDays(2))
                {
                    _entries.Remove(id);
                    _dirty = true;
                }
                else if (item.Due > 0) _pending.Add(id);
            }
        }

        // 每个候选项都要核对，包括提前触发过、此刻还未到原时间的事项。
        internal bool Take(DateTime day, string id, DateTime utc, bool canStart, out bool delayed)
        {
            delayed = false;
            Entry item;
            if (!_entries.TryGetValue(id, out item))
            {
                if (!canStart) return false;
                _entries[id] = new Entry { Day = day };
            }
            else
            {
                _pending.Remove(id);
                if (item.Due == 0 || item.Due > utc.Ticks) return false;
                delayed = true;
                item.Due = 0;
            }
            _dirty = true;
            return true;
        }

        internal void Complete()
        {
            // 只有整批数据读取成功，才取消已经删除或改期的旧提醒。
            foreach (string id in _pending)
            {
                _entries[id].Due = 0;
                _dirty = true;
            }
            _pending.Clear();
            Save();
        }

        internal void Snooze(IEnumerable<ReminderNotice> choices, DateTime utc)
        {
            foreach (var choice in choices)
            {
                Entry item;
                if (!_entries.TryGetValue(choice.Id, out item)) continue;
                item.Due = utc.AddMinutes(5).Ticks;
                _dirty = true;
            }
            Save();
        }

        private void Save()
        {
            if (!_dirty || _path == null) return;
            var text = new StringBuilder();
            foreach (var pair in _entries)
                text.Append(pair.Value.Day.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append('\t')
                    .Append(pair.Key).Append('\t').AppendLine(pair.Value.Due.ToString(CultureInfo.InvariantCulture));
            string next = text.ToString();
            try
            {
                LocalDataFile.Replace(_path, next, _original);
                _original = LocalDataFile.Utf8.GetBytes(next);
                _dirty = SaveFailed = false;
            }
            catch (IOException) { SaveFailed = true; }
            catch (UnauthorizedAccessException) { SaveFailed = true; }
        }
    }
}
