namespace ChinaClock
{
    internal static class CalendarSync
    {
        internal static readonly object WriteGate = new object();
        internal static readonly object SelectionGate = new object();
        internal const string FeishuActive = "请先暂停飞书自动同步，再启用 CalDAV 双向同步。";
        internal const string CalDavActive = "请先在 CalDAV 设置中停用双向同步，再使用飞书同步。";

        // A hand-edited/imported INI that enables both falls back to Feishu.
        internal static bool UseCalDavWriter { get { return Settings.CalDav.Writes && !Settings.FeishuEnabled; } }

        internal static bool SetFeishuAutomatic(bool enabled)
        {
            lock (SelectionGate)
            {
                if (enabled && Settings.CalDav.Writes) return false;
                Settings.FeishuEnabled = enabled;
                Settings.Save();
                return true;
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
        }
    }
}
