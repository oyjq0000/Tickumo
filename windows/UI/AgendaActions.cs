using System;
using System.Windows.Forms;

namespace ChinaClock
{
    internal static class AgendaActions
    {
        // 说明同步范围，不把远端尚未确认的改动标为“已同步”。
        internal static string Scope(AgendaItem row)
        {
            if (row.SourceLine == null) return row.SubscriptionColor.IsEmpty ? "CalDAV 只读" : "ICS 只读";
            if (row.LocalRule || row.LunarMonth > 0) return "仅本机";
            if (Settings.FeishuEnabled) return "飞书同步";
            if (Settings.CalDav.Writes) return "CalDAV 同步";
            return "本地";
        }

        internal static void Populate(ThemedMenu menu, AgendaItem row, Action edit, Action remove = null)
        {
            string scope = Scope(row);
            if (row.SourceLine == null)
            {
                menu.ActionItem("日历订阅", "\uE72E", delegate { }, scope).Enabled = false;
                return;
            }
            menu.ActionItem(row.Yearly || row.Repeat != "" ? "编辑整个系列…" : "编辑日程…",
                "\uE70F", edit, scope, newEntry: true);
            menu.ActionItem(ClockForm.PinLabel(row), "\uE718", () => ClockForm.PinAgenda(row));
            if (remove == null) return;
            menu.Divider();
            menu.ActionItem("删除…", "\uE74D", remove, close: true);
        }

        // 从跨天续日/重复实例进入编辑时，始终使用原始规则的日期与时间。
        internal static AgendaStore.ManagerEdit Prompt(Form owner, AgendaItem original, string source)
        {
            using (var dialog = new AgendaEditForm(original))
            {
                if (original.Yearly || original.Repeat != "") dialog.Text = "编辑日程 · 整个系列";
                if (dialog.ShowDialog(owner) != DialogResult.OK || dialog.Result == null) return null;
                if (dialog.Result.LocalRule && !original.LocalRule && original.LunarMonth <= 0 &&
                    (Settings.FeishuEnabled || Settings.CalDav.Writes || CalendarSync.FeishuBinding != ""))
                {
                    if (MessageBox.Show(owner, "该重复或分钟提醒规则仅保存在本地。保留原日程，另存为本地日程吗？",
                        "保留同步日程", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return null;
                    source = null;
                }
                return new AgendaStore.ManagerEdit { OrigLine = source, Item = dialog.Result };
            }
        }
    }
}
