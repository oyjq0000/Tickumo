using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ChinaClock
{
    // The editable agenda carries wall times. Store verified UTC starts separately and
    // use them only with the exact agenda revision and provider state that produced them.
    internal sealed class AgendaReminderSource
    {
        internal readonly string Binding, StatePath;

        private AgendaReminderSource(string binding, string statePath)
        {
            Binding = binding;
            StatePath = statePath;
        }

        internal string TimesPath { get { return StatePath + ".reminder-times"; } }

        internal static AgendaReminderSource Feishu(string binding)
        {
            return new AgendaReminderSource(binding, FeishuSync.CalStatePath);
        }

        internal static AgendaReminderSource CalDav(CalDavProfile profile)
        {
            return CalDav(profile.Binding(profile.WriteUrl), profile.StatePath);
        }

        internal static AgendaReminderSource CalDav(string binding, string statePath)
        {
            return new AgendaReminderSource("caldav:" + binding, statePath);
        }

        internal static AgendaReminderSource Current()
        {
            CalDavProfile profile = Settings.CalDav;
            if (profile.Writes && !Settings.FeishuEnabled) return CalDav(profile);
            string binding = CalendarSync.FeishuBinding;
            return binding.Length == 0 || Settings.FeishuSecretEnc.Length == 0 ? null : Feishu(binding);
        }

        // A Settings value comparison is sufficient to notice a binding change on the reminder tick.
        internal static string CurrentKey()
        {
            CalDavProfile profile = Settings.CalDav;
            if (profile.Writes && !Settings.FeishuEnabled)
                return "caldav\n" + profile.Account + "\n" + profile.WriteUrl + "\n" + profile.WriteZoneId;
            string app = Settings.FeishuAppId, calendar = Settings.FeishuCalId;
            return app.Length == 0 || calendar.Length == 0 || Settings.FeishuSecretEnc.Length == 0
                ? null : "feishu\n" + app + "\n" + calendar;
        }
    }

    internal static class AgendaReminderTimes
    {
        private const string Header = "# Tickumo agenda reminder times v1";
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        private static string Digest(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }

        private static string RowKey(string canonical)
        {
            return Digest(LocalDataFile.Utf8.GetBytes(canonical));
        }

        // The committed bytes must have come from this transaction. A program that
        // bypasses the shared mutex can replace the file before this read.
        internal static AgendaSyncSnapshot CaptureWrite(IList<string> written)
        {
            try
            {
                AgendaSyncSnapshot snapshot = AgendaSyncSnapshot.Read();
                string expected = written.Count == 0 ? "" : string.Join(Environment.NewLine, written) + Environment.NewLine;
                return snapshot.MatchesBytes(LocalDataFile.Utf8.GetBytes(expected)) ? snapshot : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (DecoderFallbackException) { return null; }
            catch (EncoderFallbackException) { return null; }
        }

        internal static Dictionary<string, List<DateTime>> Read(AgendaSyncSnapshot agenda,
            AgendaReminderSource source, string zoneId)
        {
            var matches = new Dictionary<string, List<DateTime>>(StringComparer.Ordinal);
            if (!agenda.HasVerifiedIdentity || source == null) return matches;
            try
            {
                string[] lines = File.ReadAllLines(source.TimesPath, LocalDataFile.Utf8);
                if (lines.Length < 5 || lines[0] != Header || lines[1] != source.Binding || lines[2] != zoneId
                    || lines[3] != agenda.Fingerprint || lines[4] != Digest(File.ReadAllBytes(source.StatePath))) return matches;
                for (int i = 5; i < lines.Length; i++)
                {
                    string[] fields = lines[i].Split('\t');
                    long ticks;
                    if (fields.Length != 2 || fields[0].Length != 64
                        || !long.TryParse(fields[1], NumberStyles.None, Invariant, out ticks) || ticks > DateTime.MaxValue.Ticks)
                    {
                        matches.Clear();
                        break;
                    }
                    List<DateTime> times;
                    if (!matches.TryGetValue(fields[0], out times))
                    {
                        times = new List<DateTime>();
                        matches.Add(fields[0], times);
                    }
                    times.Add(new DateTime(ticks, DateTimeKind.Utc));
                }
            }
            catch (IOException) { matches.Clear(); }
            catch (UnauthorizedAccessException) { matches.Clear(); }
            catch (DecoderFallbackException) { matches.Clear(); }
            return matches;
        }

        internal static bool Publish(AgendaSyncSnapshot agenda, AgendaReminderSource source, string zoneId,
            IEnumerable<KeyValuePair<string, DateTime>> starts)
        {
            if (!agenda.HasVerifiedIdentity) return true;
            var rows = new HashSet<string>(AgendaStore.FilterLines(agenda.Lines).Select(AgendaStore.CanonicalLine),
                StringComparer.Ordinal);
            return Write(agenda, source, zoneId, starts.Where(pair => rows.Contains(pair.Key))
                .Select(pair => Entry(RowKey(pair.Key), pair.Value)));
        }

        internal static void Preserve(AgendaSyncSnapshot before, AgendaSyncSnapshot after, AgendaReminderSource source,
            string zoneId, HashSet<string> changedRows, List<KeyValuePair<string, string>> replacements)
        {
            if (after == null || !after.HasVerifiedIdentity || source == null) return;
            var known = Read(before, source, zoneId);
            if (known.Count == 0) return;
            var retained = new HashSet<string>(after.Lines, StringComparer.Ordinal);
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (string line in before.Lines)
            {
                if (!retained.Contains(line) || AgendaStore.ParseLine(line) == null) continue;
                string canonical = AgendaStore.CanonicalLine(line);
                if (changedRows == null || !changedRows.Contains(canonical)) keys.Add(RowKey(canonical));
            }
            var entries = known.Where(row => keys.Contains(row.Key))
                .SelectMany(row => row.Value.Select(start => Entry(row.Key, start))).ToList();
            if (replacements != null)
                foreach (var edit in replacements)
                {
                    List<DateTime> starts;
                    if (!known.TryGetValue(RowKey(edit.Key), out starts)) continue;
                    AgendaItem from = AgendaStore.ParseLine(edit.Key), to = AgendaStore.ParseLine(edit.Value);
                    if (from == null || to == null || from.Time == null || to.Time == null || !from.SameDateRule(to)
                        || from.Time.PadLeft(5, '0') != to.Time.PadLeft(5, '0')) continue;

                    // A single agenda row can represent multiple UTC starts on the day clocks roll back.
                    string key = RowKey(edit.Value);
                    entries.AddRange(starts.Select(start => Entry(key, start)));
                }
            Write(after, source, zoneId, entries);
        }

        private static bool Write(AgendaSyncSnapshot agenda, AgendaReminderSource source, string zoneId, IEnumerable<string> entries)
        {
            try
            {
                string[] records = entries.Distinct(StringComparer.Ordinal).OrderBy(line => line, StringComparer.Ordinal).ToArray();
                if (records.Length == 0)
                {
                    if (!File.Exists(source.TimesPath)) return false;
                    File.Delete(source.TimesPath);
                    return true;
                }
                var lines = new List<string> { Header, source.Binding, zoneId, agenda.Fingerprint,
                    Digest(File.ReadAllBytes(source.StatePath)) };
                lines.AddRange(records);
                if (File.Exists(source.TimesPath) && File.ReadAllLines(source.TimesPath).SequenceEqual(lines)) return false;
                agenda.VerifyCurrent();
                CalendarSyncState.WriteAtomic(source.TimesPath, lines);
            }
            catch (InvalidOperationException) { } // File changed outside the shared mutex, so leave the old version unbound.
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (DecoderFallbackException) { }
            return true; // Recheck an old cache even if publishing its replacement failed.
        }

        private static string Entry(string key, DateTime start)
        {
            return key + "\t" + start.Ticks.ToString(Invariant);
        }

        internal static List<AgendaItem> Expand(List<AgendaItem> rows, Dictionary<string, List<DateTime>> fromRemote,
            DateTime day, TimeZoneInfo zone)
        {
            if (fromRemote.Count == 0) return rows;
            var expanded = new List<AgendaItem>();
            foreach (AgendaItem row in rows)
            {
                List<DateTime> starts;
                DateTime time;
                string key = RowKey(AgendaStore.CanonicalLine(row.SourceLine));
                int count = expanded.Count;
                if (row.Time != null && fromRemote.TryGetValue(key, out starts)
                    && DateTime.TryParseExact(row.Time, "H:mm", Invariant, DateTimeStyles.None, out time))
                {
                    foreach (DateTime start in starts)
                    {
                        DateTime wall = TimeZoneInfo.ConvertTimeFromUtc(start, zone);
                        if (wall.Date != day.Date || wall.Hour != time.Hour || wall.Minute != time.Minute) continue;
                        AgendaItem occurrence = row.Copy(day);
                        occurrence.ReminderStartUtc = start;
                        expanded.Add(occurrence);
                    }
                }
                if (count == expanded.Count) expanded.Add(row);
            }
            return expanded;
        }
    }
}
