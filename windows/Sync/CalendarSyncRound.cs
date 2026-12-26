using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ChinaClock
{
    // A provider supplies stable event IDs, revisions and conditional writes.
    // Preparing a write lets the adapter reject a lossy conversion before any
    // event is changed. A prepared action uses the revision from this snapshot.
    internal interface ICalendarSyncAdapter
    {
        Dictionary<string, CalendarSyncEntry> Read();
        // null when every resource was readable; otherwise a short status line
        // naming the resources the last Read had to keep as protected placeholders.
        string ReadNotice { get; }
        Action PrepareCreate(string id, string line);
        Action PrepareUpdate(string id, string line);
        void Delete(string id);
    }

    internal sealed class CalendarSyncEntry
    {
        public string Line;
        public string Revision;
        public DateTime? StartUtc;
        public bool CanUpdate;
        public bool CanDelete;
        public bool Unreadable; // 远端资源本轮无法解析：失败即关闭的占位，不可写不可删
    }

    internal sealed class CalendarDeleteGuardException : InvalidOperationException
    {
        public readonly string Approval;

        public CalendarDeleteGuardException(string approval, int local, int remote, bool invalidRows, bool empty, bool stale)
            : base((stale ? "同步范围已变化，先前确认已失效。" : "")
                + "已暂停同步（本地移除 " + local + " 条，远端删除 " + remote + " 条）。"
                + (empty ? "本地没有可同步的日程。" : "")
                + (invalidRows ? "本地日程有无法解析的行，请先核对。"
                    : "请核对两端日程后确认。"))
        {
            Approval = approval;
        }
    }

    internal static class CalendarSyncRound
    {
        public static string Run(ICalendarSyncAdapter adapter, string statePath, string binding, string approval,
            out bool localChanged, out Dictionary<string, CalendarSyncEntry> current, string context = "",
            Action requireWriteContext = null)
        {
            localChanged = false;
            current = null;
            AgendaSyncSnapshot snapshot = AgendaSyncSnapshot.Read();
            if (!snapshot.Exists) throw new InvalidOperationException("未找到本地日程文件，已暂停同步。");
            string[] raw = snapshot.Lines;
            List<string> local = AgendaStore.CanonicalLines(AgendaStore.FilterLines(raw));
            Dictionary<string, CalendarSyncEntry> previous = CalendarSyncState.Read(statePath, binding, context);
            Dictionary<string, CalendarSyncEntry> remote = adapter.Read();
            var baseline = previous.ToDictionary(row => row.Key, row => row.Value.Line, StringComparer.Ordinal);
            var input = new List<CalendarReconciler.RemoteEvent>();
            foreach (var row in remote)
            {
                CalendarSyncEntry old;
                input.Add(new CalendarReconciler.RemoteEvent {
                    Id = row.Key, Line = row.Value.Line, PreventUpdate = !row.Value.CanUpdate,
                    PreventDelete = !row.Value.CanDelete, Unreadable = row.Value.Unreadable,
                    RevisionChanged = previous.TryGetValue(row.Key, out old) && old.Revision != row.Value.Revision
                });
            }
            var plan = CalendarReconciler.Reconcile(local, input, baseline, true,
                AgendaEditEvidence.Read(snapshot, binding));
            var writes = new List<Action>();
            var touched = new HashSet<string>(StringComparer.Ordinal);
            var create = new List<string>(plan.CreateLines);
            for (int i = 0; i < plan.PatchIds.Count; i++)
            {
                string id = plan.PatchIds[i], row = plan.PatchLines[i];
                Action write = adapter.PrepareUpdate(id, row);
                if (write == null)
                {
                    // Keep the original resource and sync the edited row separately.
                    string old = remote[id].Line;
                    plan.NewState[id] = old;
                    if (!local.Contains(old) && !plan.AddLocal.Contains(old)) plan.AddLocal.Add(old);
                    create.Add(row);
                    continue;
                }
                touched.Add(id);
                writes.Add(write);
            }
            int uploaded = 0;
            foreach (string row in create)
            {
                string key = CalendarSyncState.Fingerprint(new[] { binding, row });
                string id = "tickumo-" + key + "@tickumo";
                for (int i = 1; remote.ContainsKey(id) || plan.NewState.ContainsKey(id); i++)
                {
                    if (remote.ContainsKey(id) && !previous.ContainsKey(id) && remote[id].Line != row)
                        throw new InvalidOperationException("服务端改变了上次上传的事件，已暂停重试以免创建重复项。");
                    id = "tickumo-" + key + "-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "@tickumo";
                }
                Action write = adapter.PrepareCreate(id, row);
                if (write == null) continue; // Local-only format or date.
                uploaded++;
                touched.Add(id);
                plan.NewState.Add(id, row);
                writes.Add(write);
            }

            bool invalidRows = plan.DeleteIds.Count > 0 && raw.Any(line =>
            {
                string text = line.Trim();
                return text.Length > 0 && !text.StartsWith("#", StringComparison.Ordinal) && AgendaStore.ParseLine(text) == null;
            });
            var localSet = new HashSet<string>(local, StringComparer.Ordinal);
            bool hasEligibleLocal = writes.Count > 0 || previous.Values.Any(row => localSet.Contains(row.Line))
                || remote.Values.Any(row => localSet.Contains(row.Line));
            if (CalendarDeleteApproval.Require(snapshot, binding, context, baseline,
                previous.ToDictionary(row => row.Key, row => row.Value.Revision, StringComparer.Ordinal),
                remote.ToDictionary(row => row.Key, row => row.Value.Line, StringComparer.Ordinal),
                remote.ToDictionary(row => row.Key, row => row.Value.Revision, StringComparer.Ordinal),
                plan, hasEligibleLocal, invalidRows, approval))
            {
                if (!Matches(adapter.Read(), remote))
                    throw new InvalidOperationException("两次远端列表有差异，已暂停删除，请重新同步。");
            }
            else if (plan.RemoveLocal.Count > 0 && previous.Any(row =>
                !remote.ContainsKey(row.Key) && plan.RemoveLocal.Contains(row.Value.Line)) && !Matches(adapter.Read(), remote))
            {
                throw new InvalidOperationException("两次远端列表有差异，已暂停删除，请重新同步。");
            }

            if (writes.Count > 0 || plan.DeleteIds.Count > 0)
            {
                snapshot.VerifyCurrent();
                foreach (Action write in writes)
                {
                    if (requireWriteContext != null) requireWriteContext();
                    write();
                }
                if (plan.DeleteIds.Count > 0)
                {
                    bool held;
                    using (AgendaStore.TryAcquireFileLock(out held))
                    {
                        if (!held) throw new IOException("日程文件正在使用，请稍后重试。");
                        using (snapshot.VerifyAndHold())
                        foreach (string id in plan.DeleteIds)
                        {
                            if (requireWriteContext != null) requireWriteContext();
                            adapter.Delete(id);
                        }
                    }
                }
                var verified = adapter.Read();
                if (verified.Count != plan.NewState.Count || plan.NewState.Any(row =>
                {
                    CalendarSyncEntry result;
                    return !verified.TryGetValue(row.Key, out result) || result.Line != row.Value
                        || (!touched.Contains(row.Key) && result.Revision != remote[row.Key].Revision);
                }))
                    throw new InvalidOperationException("同步期间远端发生变化，已保留本地日程，稍后会重新对账。");
                current = verified;
            }
            else current = remote;

            if (requireWriteContext != null) requireWriteContext();
            Dictionary<string, CalendarSyncEntry> committed = current;
            var starts = committed.Values.Where(row => row.Line.Length != 0 && row.StartUtc.HasValue)
                .Select(row => new KeyValuePair<string, DateTime>(row.Line, row.StartUtc.Value));
            AgendaStore.ApplySyncChanges(snapshot, plan.RemoveLocal, plan.AddLocal, agenda =>
            {
                CalendarSyncState.Write(statePath, binding, committed, context);
                return context.Length != 0 && AgendaReminderTimes.Publish(agenda,
                    AgendaReminderSource.CalDav(binding, statePath), context, starts);
            }, out localChanged);
            string message = "已同步，上载 " + uploaded + " 条，更新 " + (touched.Count - uploaded) + " 条，导入 "
                + plan.AddLocal.Count + " 条，删除 " + plan.DeleteIds.Count + " 条远端日程。";
            if (plan.HeldLocalDeletes > 0)
                message += " " + plan.HeldLocalDeletes + " 条本地删除未同步，已保留，请核对。";
            string notice = adapter.ReadNotice;
            if (!string.IsNullOrEmpty(notice)) message += " " + notice;
            return message;
        }

        private static bool Matches(Dictionary<string, CalendarSyncEntry> first, Dictionary<string, CalendarSyncEntry> second)
        {
            return first.Count == second.Count && first.All(row =>
            {
                CalendarSyncEntry result;
                return second.TryGetValue(row.Key, out result) && result.Line == row.Value.Line
                    && result.Revision == row.Value.Revision;
            });
        }
    }
}
