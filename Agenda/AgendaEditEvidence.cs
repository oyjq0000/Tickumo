using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ChinaClock
{
    // Only the structured editor knows whether it changed an existing row or
    // removed one and added another. The sidecar is accepted solely for its own
    // committed agenda version and calendar, and is safe to ignore when stale.
    internal static class AgendaEditEvidence
    {
        private const string Header = "# Tickumo agenda edits v1";
        private static readonly string PathName = Path.Combine(AgendaStore.DataDir, "agenda-sync-edits.txt");

        internal static List<KeyValuePair<string, string>> FindManagerReplacements(IList<string> before,
            IList<string> after, List<AgendaStore.ManagerEdit> edits)
        {
            var replacements = new List<KeyValuePair<string, string>>();
            if (edits == null) return replacements;

            var touched = edits.Where(edit => edit != null && edit.OrigLine != null)
                .GroupBy(edit => AgendaStore.CanonicalLine(edit.OrigLine), StringComparer.Ordinal).ToList();
            if (touched.Count == 0) return replacements;
            var oldCounts = Counts(before);
            var newCounts = Counts(after);
            var originals = new HashSet<string>(before.Select(row => row.Trim()), StringComparer.Ordinal);
            foreach (var group in touched)
            {
                if (group.Count() != 1) continue;
                AgendaStore.ManagerEdit edit = group.Single();
                if (edit.Item == null || !originals.Contains(edit.OrigLine)) continue;
                string from = group.Key;
                string to = AgendaStore.CanonicalLine(AgendaStore.BuildLine(edit.Item));
                int count;
                // Require a one-to-one edit. If only the spelling of the row changes,
                // its canonical identity can stay the same.
                if (oldCounts.TryGetValue(from, out count) && count == 1 && newCounts.TryGetValue(to, out count) && count == 1
                    && (from == to || (!newCounts.ContainsKey(from) && !oldCounts.ContainsKey(to))))
                    replacements.Add(new KeyValuePair<string, string>(from, to));
            }
            return replacements;
        }

        internal static void RecordManagerEdits(string binding, List<KeyValuePair<string, string>> replacements,
            AgendaSyncSnapshot written)
        {
            if (!written.HasVerifiedIdentity || binding.Length == 0 || binding != CalendarSync.FeishuBinding)
                return;
            try
            {
                var candidates = replacements.Where(pair => pair.Key != pair.Value).ToList();
                if (candidates.Count == 0) { LocalDataFile.DeleteTemp(PathName); return; }
                written.VerifyCurrent();
                if (binding != CalendarSync.FeishuBinding) return;
                var lines = new List<string> { Header, binding, written.Fingerprint };
                foreach (var pair in candidates)
                    lines.Add(Encode(pair.Key) + "\t" + Encode(pair.Value));
                CalendarSyncState.WriteAtomic(PathName, lines);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Text.DecoderFallbackException) { }
            catch (InvalidOperationException) { }
        }

        internal static Dictionary<string, string> Read(AgendaSyncSnapshot snapshot, string binding)
        {
            var edits = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!snapshot.HasVerifiedIdentity) return edits;
            try
            {
                string[] records = File.ReadAllLines(PathName, LocalDataFile.Utf8);
                if (records.Length < 3 || records[0] != Header || records[1] != binding
                    || records[2] != snapshot.Fingerprint) return edits;
                var targets = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 3; i < records.Length; i++)
                {
                    string[] fields = records[i].Split('\t');
                    if (fields.Length != 2) throw new FormatException();
                    string from = Decode(fields[0]), to = Decode(fields[1]);
                    if (AgendaStore.ParseLine(from) == null || AgendaStore.ParseLine(to) == null
                        || edits.ContainsKey(from) || !targets.Add(to)) throw new FormatException();
                    edits.Add(from, to);
                }
            }
            catch (IOException) { edits.Clear(); }
            catch (UnauthorizedAccessException) { edits.Clear(); }
            catch (FormatException) { edits.Clear(); }
            catch (System.Text.DecoderFallbackException) { edits.Clear(); }
            return edits;
        }

        private static Dictionary<string, int> Counts(IEnumerable<string> rows)
        {
            return rows.Select(AgendaStore.CanonicalLine).GroupBy(row => row, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        }

        private static string Encode(string line) { return Convert.ToBase64String(LocalDataFile.Utf8.GetBytes(line)); }
        private static string Decode(string field) { return LocalDataFile.Utf8.GetString(Convert.FromBase64String(field)); }
    }
}
