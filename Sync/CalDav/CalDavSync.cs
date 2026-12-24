using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed class CalDavRunResult
    {
        public string Message;
        public string GuardApproval;
        public bool Changed;
    }

    internal static class CalDavSync
    {
        private static int _running;
        internal static bool InProgress { get { return Volatile.Read(ref _running) != 0; } }
        private static int _due;
        private static long _lastPoll;
        private static volatile string _status = "";
        internal static Action ApplyUi;

        internal static string Status
        {
            get
            {
                string block = WriteBlock(Settings.CalDav);
                if (block != null) return block;
                if (_status.Length > 0) return _status;
                if (Settings.CalDav.IsConfigured) return "已配置 CalDAV，等待同步";
                return "订阅 iCloud 日历，或同步专用「刻豆」日历";
            }
        }

        internal static void Initialize()
        {
            CalDavSubscription.Load(Settings.CalDav, MainClock.Zone);
        }

        internal static void PushSoon()
        {
            if (CalendarSync.UseCalDavWriter && !CalendarSync.WritesPaused) Interlocked.Exchange(ref _due, 1);
        }

        internal static void MaybePoll(ClockForm clock)
        {
            CalDavProfile profile = Settings.CalDav;
            if (!profile.HasSubscription && (!profile.Writes || WriteBlock(profile) != null)) return;
            if (Volatile.Read(ref _running) != 0) return;
            if (Volatile.Read(ref _due) == 0 &&
                DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastPoll) < TimeSpan.FromMinutes(5).Ticks) return;
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                CalDavRunResult result = Run(profile, null);
                if (!result.Changed) return;
                try { clock.BeginInvoke((MethodInvoker)delegate { if (ApplyUi != null) ApplyUi(); }); }
                catch (InvalidOperationException) { }
            });
        }

        internal static CalDavRunResult SyncNow(string approval, CalDavProfile profile = null, bool resume = false)
        {
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
                return new CalDavRunResult { Message = "后台同步正在运行，请稍后重试。" };
            return Run(profile ?? Settings.CalDav, approval, resume);
        }

        internal static CalDavProfile SaveProfile(CalDavProfile profile)
        {
            lock (CalendarSync.WriteGate)
            lock (CalendarSync.SelectionGate)
            {
                CalDavProfile old = Settings.CalDav;
                bool writes = profile.IsConfigured && profile.WriteUrl.Length > 0;
                if (writes && Settings.FeishuEnabled) throw new InvalidOperationException(CalendarSync.FeishuActive);
                string oldBinding = old.Writes ? old.Binding(old.WriteUrl) : "";
                string binding = writes ? profile.Binding(profile.WriteUrl) : "";
                bool sameWriter = binding.Length > 0 && binding == oldBinding;
                if (old.Writes && !sameWriter)
                    CalendarSyncState.RememberContext(old.StatePath, oldBinding, old.WriteZoneId);
                if (writes)
                {
                    string pinned = CalendarSyncState.ReadContext(profile.StatePath, binding);
                    string zone = pinned.Length > 0 ? pinned : (sameWriter ? old.WriteZoneId : MainClock.Zone.Id);
                    profile = new CalDavProfile(profile.Endpoint, profile.Account, profile.PasswordEnc,
                        profile.SubscriptionUrl, profile.WriteUrl, zone);
                }
                Settings.CalDav = profile;
                if (!Settings.TrySave())
                {
                    Settings.CalDav = old;
                    throw new IOException("无法保存 CalDAV 设置。");
                }
                _status = "";
                Initialize();
                Interlocked.Exchange(ref _lastPoll, 0);
                return profile;
            }
        }

        internal static CalDavClient Client(CalDavProfile profile, string password = null)
        {
            string secret = string.IsNullOrEmpty(password) ? DpCred.Unprotect(profile.PasswordEnc) : password;
            if (string.IsNullOrEmpty(secret))
                throw new InvalidOperationException("已保存的 CalDAV 密码无法解密，请重新填写。");
            return new CalDavClient(profile.Endpoint, profile.Account, secret);
        }

        internal static string WriteBlock(CalDavProfile profile)
        {
            if (!profile.Writes) return null;
            if (CalendarSync.WritesPaused) return CalendarSync.RestorePaused;
            if (Settings.FeishuEnabled) return CalendarSync.FeishuActive;
            if (!string.Equals(MainClock.Zone.Id, profile.WriteZoneId, StringComparison.OrdinalIgnoreCase))
                return "主时区已与绑定时区（" + profile.WriteZoneId + "）不同。双向同步已暂停，请恢复原主时区后重试。";
            return null;
        }

        private static void RequireWriteContext(CalDavProfile profile)
        {
            if (!ReferenceEquals(profile, Settings.CalDav))
                throw new InvalidOperationException("连接已更改，请重新同步。");
            string block = WriteBlock(profile);
            if (block != null) throw new InvalidOperationException(block);
        }

        private static CalDavRunResult Run(CalDavProfile profile, string approval, bool resume = false)
        {
            var result = new CalDavRunResult();
            var messages = new List<string>();
            Interlocked.Exchange(ref _due, 0);
            Interlocked.Exchange(ref _lastPoll, DateTime.UtcNow.Ticks);
            try
            {
                if (!profile.IsConfigured) throw new InvalidOperationException("请先保存 CalDAV 配置。");
                var client = Client(profile);
                Dictionary<string, CalendarSyncEntry> synced = null;
                if (profile.Writes)
                {
                    try
                    {
                        lock (CalendarSync.WriteGate)
                        {
                            if (resume)
                            {
                                if (!ReferenceEquals(profile, Settings.CalDav) || !CalendarSync.UseCalDavWriter)
                                    throw new InvalidOperationException("双向同步服务已更改，请核对配置后重试。");
                                if (!CalendarSync.ResumeAfterRestore()) throw new IOException("无法保存恢复同步设置。");
                            }
                            RequireWriteContext(profile);
                            var zone = TimeZoneInfo.FindSystemTimeZoneById(profile.WriteZoneId);
                            string binding = profile.Binding(profile.WriteUrl);
                            messages.Add(CalendarSyncRound.Run(new CalDavAdapter(client, profile.WriteUrl, zone), profile.StatePath,
                                binding, approval, out result.Changed, out synced, profile.WriteZoneId,
                                delegate { RequireWriteContext(profile); }));
                        }
                    }
                    catch (CalendarDeleteGuardException ex)
                    {
                        result.GuardApproval = ex.Approval;
                        messages.Add(ex.Message);
                    }
                    catch (Exception ex) { synced = null; messages.Add(Failure("双向同步", ex)); }
                }
                if (synced != null && ReferenceEquals(profile, Settings.CalDav))
                {
                    var protectedUids = new HashSet<string>(synced.Where(row => row.Value.Line.Length == 0)
                        .Select(row => row.Key), StringComparer.Ordinal);
                    try
                    {
                        if (CalDavSubscription.Refresh(client, profile, MainClock.Zone, protectedUids)) result.Changed = true;
                    }
                    catch (Exception ex) { messages.Add(Failure("远端只读事件刷新", ex)); }
                }
                if (profile.HasSubscription && ReferenceEquals(profile, Settings.CalDav))
                {
                    try
                    {
                        if (CalDavSubscription.Refresh(client, profile, MainClock.Zone)) result.Changed = true;
                        messages.Add("订阅已刷新");
                    }
                    catch (Exception ex) { messages.Add(Failure("订阅刷新", ex)); }
                }
                if (messages.Count == 0) messages.Add("请选择订阅或同步日历。");
            }
            catch (Exception ex) { messages.Add(Failure("CalDAV", ex)); }
            finally { Interlocked.Exchange(ref _running, 0); }

            result.Message = string.Join("  ", messages.ToArray());
            if (ReferenceEquals(profile, Settings.CalDav))
                _status = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture) + "  " + result.Message;
            return result;
        }

        internal static string Failure(string operation, Exception ex)
        {
            var dav = ex as CalDavException;
            if (dav != null)
            {
                if (dav.StatusCode == 401) return operation + "失败：账号或应用专用密码无效。";
                if (dav.StatusCode == 412 || dav.StatusCode == 409)
                    return operation + "遇到远端版本冲突，已保留本地日程，稍后会重新对账。";
            }
            // The transport uses fixed diagnostic messages (no credentials or HTTP response body).
            if (dav != null || ex is InvalidOperationException || ex is InvalidDataException)
                return operation + "失败：" + ex.Message;
            if (ex is FormatException) return operation + "失败：远端日历包含无法读取的事件。";
            if (ex is TimeZoneNotFoundException) return operation + "失败：同步时区不可用。";
            if (ex is IOException || ex is UnauthorizedAccessException) return operation + "失败：本地文件无法读写。";
            return operation + "失败，请稍后重试。";
        }
    }
}
