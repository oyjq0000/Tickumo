using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ChinaClock
{
    internal static class CalendarDeleteApproval
    {
        // A repeated remote list does not establish that local data was intentionally removed.
        // Approval is for one exact file version and one exact reconciliation plan.
        internal static bool Require(AgendaSyncSnapshot snapshot, string binding, string context,
            Dictionary<string, string> previous, Dictionary<string, string> previousRevisions,
            Dictionary<string, string> remote, Dictionary<string, string> remoteRevisions,
            CalendarReconciler.CalPlan plan, bool hasEligibleLocal, bool invalidRows, string approval)
        {
            bool empty = !hasEligibleLocal && previous.Values.Any(line => line.Length != 0);
            if (!empty && !invalidRows && !plan.GuardTripped)
            {
                if (approval != null)
                    throw new InvalidOperationException("待确认的同步范围已变化，请重新发起同步。");
                return false;
            }

            if (!snapshot.HasVerifiedIdentity)
                throw new InvalidOperationException("无法确认本地日程文件的版本，已暂停需要确认的删除。");

            var evidence = new List<string> { "delete approval v1", binding, context, snapshot.Fingerprint };
            AddEntries(evidence, previous, previousRevisions);
            AddEntries(evidence, remote, remoteRevisions);
            AddSorted(evidence, plan.DeleteIds);
            AddSorted(evidence, plan.RemoveLocal);
            string fingerprint = CalendarSyncState.Fingerprint(evidence);
            snapshot.VerifyCurrent();
            if (approval != fingerprint)
                throw new CalendarDeleteGuardException(fingerprint, plan.RemoveLocal.Count, plan.DeleteIds.Count,
                    invalidRows, empty, approval != null);
            return true;
        }

        private static void AddEntries(List<string> evidence, Dictionary<string, string> lines,
            Dictionary<string, string> revisions)
        {
            evidence.Add(lines.Count.ToString(CultureInfo.InvariantCulture));
            foreach (string id in lines.Keys.OrderBy(id => id, StringComparer.Ordinal))
            {
                string revision;
                revisions.TryGetValue(id, out revision);
                evidence.Add(id);
                evidence.Add(lines[id]);
                evidence.Add(revision);
            }
        }

        private static void AddSorted(List<string> evidence, List<string> values)
        {
            evidence.Add(values.Count.ToString(CultureInfo.InvariantCulture));
            evidence.AddRange(values.OrderBy(value => value, StringComparer.Ordinal));
        }
    }
}
