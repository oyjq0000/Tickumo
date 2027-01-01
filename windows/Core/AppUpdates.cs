using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace ChinaClock
{
    // Stored separately from the calendar so a background check never rewrites settings or user data.
    internal sealed class UpdateState
    {
        internal bool Automatic;        // 默认关闭：只有用户在设置里打开过，才每天自动检查
        private bool automaticChosen;   // updates.json 里记录用户是否明确打开过自动检查
        internal long CheckedAt, RemindAt;
        internal string Known = "", Skipped = "", Later = "";
        private readonly string path;

        internal UpdateState(string file)
        {
            path = file;
            try
            {
                if (!File.Exists(path)) return;
                var d = Json.Obj(Json.Parse(File.ReadAllText(path)));
                if (d == null) return;
                // 旧版本不问用户就写入 auto:true；没有明确选择的记录时，按新的默认关闭处理。
                automaticChosen = object.Equals(Json.Val(d, "autoChosen"), true);
                Automatic = automaticChosen && object.Equals(Json.Val(d, "auto"), true);
                long.TryParse(Json.Str(d, "checked"), out CheckedAt);
                long.TryParse(Json.Str(d, "remind"), out RemindAt);
                Known = Tag(Json.Str(d, "known"));
                Skipped = Tag(Json.Str(d, "skip"));
                Later = Tag(Json.Str(d, "later"));
            }
            catch (Exception) { Automatic = automaticChosen = false; }
        }

        private static string Tag(string value) { return AppRelease.ParseTag(value) == null ? "" : value; }

        // 只有用户在设置里切换过，自动检查的选择才会在重启后保留。
        internal void SetAutomatic(bool value) { Automatic = value; automaticChosen = true; }

        internal bool Save()
        {
            try
            {
                string contents = "{\"auto\":" + (Automatic ? "true" : "false") + ",\"autoChosen\":" + (automaticChosen ? "true" : "false") +
                    ",\"checked\":\"" + CheckedAt + "\",\"remind\":\"" + RemindAt +
                    "\",\"known\":" + Json.Encode(Known) + ",\"skip\":" + Json.Encode(Skipped) +
                    ",\"later\":" + Json.Encode(Later) + "}";
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                LocalDataFile.Replace(path, contents, LocalDataFile.ReadOptional(path));
                return true;
            }
            catch (Exception) { return false; }
        }

        internal bool Due(long now)
        {
            return Automatic && (CheckedAt <= 0 || CheckedAt > now || now - CheckedAt >= TimeSpan.TicksPerDay);
        }

        internal bool Available
        {
            get { return Known.Length != 0 && new AppRelease(Known, null).NewerThan(BuildVersion.Label); }
        }

        internal bool Notify(long now)
        {
            return Available && Known != Skipped && (Known != Later || RemindAt <= now);
        }
    }

    internal sealed class AppUpdates
    {
        internal readonly UpdateState State = new UpdateState(Path.Combine(AgendaStore.DataDir, "updates.json"));
        internal AppRelease Latest;
        internal bool Checking, Installing;
        internal bool CancelRestart;
        internal string Status;
        internal event Action Changed;
        private long lastAutomatic;
        private readonly ClockForm clock;
        internal AppUpdates(ClockForm owner) { clock = owner; }

        internal void Refresh()
        {
            if (Changed != null) Changed();
        }

        internal bool Save()
        {
            if (State.Save()) return true;
            Status = "无法保存更新偏好，请检查数据目录权限";
            return false;
        }

        internal void Post(Action done, Action abandoned)
        {
            try
            {
                clock.BeginInvoke((MethodInvoker)delegate {
                    if (!clock.IsDisposed && !clock.Disposing) done();
                    else if (abandoned != null) abandoned();
                });
            }
            catch (InvalidOperationException) { if (abandoned != null) abandoned(); }
        }

        internal void Check(bool manual)
        {
            long now = DateTime.UtcNow.Ticks;
            if (Checking || Installing || clock == null || clock.IsDisposed) return;
            if (!manual && (!State.Due(now) || now - lastAutomatic < TimeSpan.TicksPerDay)) return;
            if (!manual) lastAutomatic = now;
            Checking = true;
            Status = null;
            Refresh();
            ThreadPool.QueueUserWorkItem(delegate {
                AppRelease result = null;
                string error = null;
                try { result = AppRelease.Latest(); }
                catch (WebException ex)
                {
                    using (var response = ex.Response as HttpWebResponse)
                        error = response != null && ((int)response.StatusCode == 403 || (int)response.StatusCode == 429)
                            ? "GitHub 请求受限，请稍后再试或手动下载" : "连接失败，请检查网络或手动下载";
                }
                catch (Exception) { error = "无法核对发布信息，请稍后再试或手动下载"; }
                Post(delegate {
                    Checking = false;
                    if (manual || State.Automatic)
                    {
                        State.CheckedAt = DateTime.UtcNow.Ticks;
                        Latest = result;
                        if (result != null)
                        {
                            State.Known = result.Tag;
                        }
                        Status = error;
                        Save();
                    }
                    Refresh();
                }, null);
            });
        }

        internal void Defer(bool skip)
        {
            if (skip) State.Skipped = State.Known;
            else
            {
                State.Skipped = "";
                State.Later = State.Known;
                State.RemindAt = DateTime.UtcNow.AddDays(1).Ticks;
            }
            Status = null;
            Save();
            Refresh();
        }

        internal string CheckTime
        {
            get { return FormatCheckTime(State.CheckedAt); }
        }

        // Shown in the main time zone like every other timestamp, not the system zone.
        internal static string FormatCheckTime(long t)
        {
            if (t <= 0 || t > DateTime.MaxValue.Ticks) return "尚未检查";
            return MainClock.ConvertFromUtc(new DateTime(t, DateTimeKind.Utc)).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        internal static bool Editing()
        {
            foreach (Form form in Application.OpenForms)
                if (!form.IsDisposed && !(form is ClockForm || form is SettingsForm || form is CalendarPanel ||
                    form is UpdateDialog || form is ThemedDialog.DialogShade ||
                    form is DesktopWidgetForm || form is DesktopOverlayForm)) return true;
            foreach (var source in IcsSubscriptions.All) if (source.Busy) return true;
            return FeishuSync.InProgress || CalDavSync.InProgress;
        }

        private static string Failure(Exception ex)
        {
            if (ex is InvalidDataException) return "校验未通过，已停止更新。请手动下载";
            if (ex is WebException) return "下载失败，请检查网络或手动下载";
            if (ex is InvalidOperationException && ex.Message.StartsWith("请用")) return ex.Message;
            if (ex is InvalidOperationException && ex.Message.StartsWith("桥接")) return ex.Message;
            return "程序目录不可写或文件被占用，请手动下载";
        }

        // 下载期间关闭更新弹窗或设置窗就取消重启。提交成功后再退出模态循环、关闭设置与时钟。
        internal void Install(Form owner, Action restart)
        {
            if (clock == null || Checking || Installing || Latest == null || Latest.Digest == null ||
                !Latest.NewerThan(BuildVersion.Label)) return;
            if (Editing()) { Status = "请先完成编辑、关闭其他对话框并等待同步结束"; Refresh(); return; }
            try { UpdateJob.Preflight(); }
            catch (Exception ex) { Status = Failure(ex); Refresh(); return; }
            var release = Latest;
            CancelRestart = false;
            Installing = true;
            Status = null;
            Refresh();
            ThreadPool.QueueUserWorkItem(delegate {
                UpdateJob job = null;
                string error = null;
                try { job = UpdateJob.Prepare(release); }
                catch (Exception ex) { error = Failure(ex); }
                Post(delegate {
                    Installing = false;
                    if (job != null)
                    {
                        try
                        {
                            if (CancelRestart || owner.IsDisposed || !owner.Visible || Editing())
                                error = "已取消重启，请结束编辑后重试";
                            else
                            {
                                UpdateJob.Preflight();
                                job.Commit();
                                restart();
                                return;
                            }
                        }
                        catch (Exception ex) { error = Failure(ex); }
                        job.Discard();
                    }
                    Status = error;
                    Refresh();
                }, delegate { if (job != null) job.Discard(); });
            });
        }
    }
}
