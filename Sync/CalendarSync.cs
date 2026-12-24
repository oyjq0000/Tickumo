namespace ChinaClock
{
    internal static class CalendarSync
    {
        internal static readonly object WriteGate = new object();
        internal static readonly object SelectionGate = new object();
        internal const string FeishuActive = "请先暂停飞书自动同步，再启用 CalDAV 双向同步。";
        internal const string CalDavActive = "请先在 CalDAV 设置中停用双向同步，再使用飞书同步。";
        internal const string RestorePaused = "恢复备份后已暂停双向同步。请核对两端日程，再在同步设置中确认恢复。";
        internal const string ResumePrompt = "恢复双向同步后，备份中的本地日程将按原规则与远端对账，可能产生更新或删除。请核对两端日程。";
        internal static bool WritesPaused { get { return Settings.CalendarSyncPausedAfterRestore; } }
        internal static string FeishuBinding
        {
            get
            {
                string appId = Settings.FeishuAppId, calendarId = Settings.FeishuCalId;
                return appId.Length == 0 || calendarId.Length == 0 ? ""
                    : CalendarSyncState.Fingerprint(new[] { "feishu", appId, calendarId });
            }
        }

        // A hand-edited/imported INI that enables both falls back to Feishu.
        internal static bool UseCalDavWriter { get { return Settings.CalDav.Writes && !Settings.FeishuEnabled; } }

        // The editor records an explicit row replacement for one calendar only.
        internal static string EditBinding
        {
            get
            {
                CalDavProfile profile = Settings.CalDav;
                return profile.Writes && !Settings.FeishuEnabled ? profile.Binding(profile.WriteUrl) : FeishuBinding;
            }
        }

        internal static bool ResumeAfterRestore()
        {
            lock (WriteGate)
            lock (SelectionGate)
            {
                if (!WritesPaused) return true;
                Settings.CalendarSyncPausedAfterRestore = false;
                if (Settings.TrySave()) return true;
                Settings.CalendarSyncPausedAfterRestore = true;
                return false;
            }
        }

        internal static bool SetFeishuAutomatic(bool enabled, out string failure)
        {
            lock (WriteGate)
            lock (SelectionGate)
            {
                failure = null;
                if (enabled && Settings.CalDav.Writes) { failure = CalDavActive; return false; }
                bool previous = Settings.FeishuEnabled;
                Settings.FeishuEnabled = enabled;
                if (Settings.TrySave()) return true;
                Settings.FeishuEnabled = previous;
                failure = "无法保存飞书自动同步设置，请检查 settings.ini 后重试。";
                return false;
            }
        }

        internal static void PushSoon()
        {
            FeishuSync.PushSoon();
            CalDavSync.PushSoon();
        }

        internal static void MaybePoll(ClockForm clock)
        {
            FeishuSync.MaybePoll(clock);
            CalDavSync.MaybePoll(clock);
            IcsSubscriptions.MaybePoll(clock, false);
        }
    }
}
