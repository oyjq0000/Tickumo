using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace ChinaClock
{
    internal static class UiAuditTests
    {
        internal static void Run(Action<string, bool, string> check)
        {
            Reminders(check);
            ScrolledCalendar(check);
            SavedPanelPosition(check);
            AgendaDefaults(check);
        }

        private static DateTime Utc(int year, int month, int day, int hour, int minute)
        {
            return new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Utc);
        }

        private static ReminderSchedule ForDay(DateTime date, List<string> notices, params string[] source)
        {
            return new ReminderSchedule(d =>
            {
                var items = new List<AgendaItem>();
                if (d == date)
                    foreach (string line in source) items.Add(AgendaStore.ParseLine(line).Copy(d));
                return items;
            }, d => new List<AgendaItem>(), (title, text) => notices.Add(title + "|" + text));
        }

        private static void Reminders(Action<string, bool, string> check)
        {
            TimeZoneInfo china = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
            DateTime newYear = new DateTime(2027, 1, 1);
            var notices = new List<string>();
            ReminderSchedule scheduler = ForDay(newYear, notices, "2027-01-01|00:05 元旦值班");
            scheduler.Check(Utc(2026, 12, 31, 15, 54), china, 10);
            bool quiet = notices.Count == 0;
            scheduler.Check(Utc(2026, 12, 31, 15, 55), china, 10);
            bool early = notices.Count == 1 && notices[0] == "即将开始 00:05|00:05 元旦值班";
            scheduler.Check(Utc(2026, 12, 31, 16, 0), china, 10);
            scheduler.Check(Utc(2026, 12, 31, 16, 5), china, 10);
            check("B04 23:55 提醒次年 00:05，午夜后不重复", quiet && early && notices.Count == 1, string.Join(", ", notices));

            notices.Clear();
            scheduler = ForDay(newYear.AddDays(-1), notices, "2026-12-31|23:58 休眠期间到点");
            scheduler.Check(Utc(2026, 12, 31, 15, 57), china, 0);
            quiet = notices.Count == 0;
            scheduler.Check(Utc(2026, 12, 31, 16, 20), china, 0);
            scheduler.Check(Utc(2026, 12, 31, 16, 21), china, 0);
            check("B04 模拟休眠跨日跳时，补发上一日到点提醒一次",
                quiet && notices.Count == 1 && notices[0] == "日程提醒|休眠期间到点", string.Join(", ", notices));

            notices.Clear();
            scheduler = ForDay(new DateTime(2028, 2, 29), notices, "每年 02-29|0:05 闰日");
            scheduler.Check(Utc(2028, 2, 28, 15, 55), china, 10);
            check("B04 闰日重复日程提前跨午夜，兼容一位数小时",
                notices.Count == 1 && notices[0] == "即将开始 0:05|0:05 闰日", string.Join(", ", notices));

            TimeZoneInfo pacific = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
            notices.Clear();
            scheduler = ForDay(new DateTime(2027, 3, 14), notices, "2027-03-14|03:05 夏令时");
            scheduler.Check(Utc(2027, 3, 14, 9, 54), pacific, 10);
            quiet = notices.Count == 0;
            scheduler.Check(Utc(2027, 3, 14, 9, 55), pacific, 10);
            check("B04 夏令时跳过一小时仍按实际提前 10 分钟",
                quiet && notices.Count == 1 && notices[0] == "即将开始 03:05|03:05 夏令时", string.Join(", ", notices));

            notices.Clear();
            scheduler = ForDay(new DateTime(2027, 11, 7), notices, "2027-11-07|01:30 重叠时刻");
            scheduler.Check(Utc(2027, 11, 7, 8, 20), pacific, 10);
            scheduler.Check(Utc(2027, 11, 7, 9, 20), pacific, 10);
            check("B04 夏令时回拨后，同一日程只在第一次 01:30 前提醒",
                notices.Count == 1 && notices[0] == "即将开始 01:30|01:30 重叠时刻", string.Join(", ", notices));

            notices.Clear();
            int dayReads = 0, advanceReads = 0;
            scheduler = new ReminderSchedule(d =>
            {
                dayReads++;
                return new List<AgendaItem> { new AgendaItem { Date = d, Text = "全天值班" } };
            }, d =>
            {
                advanceReads++;
                return new List<AgendaItem> { new AgendaItem { Date = d.AddDays(3), AdvanceDays = 3, Text = "复诊" } };
            }, (title, text) => notices.Add(title + "|" + text));
            scheduler.Check(Utc(2027, 1, 1, 1, 0), china, 10);
            scheduler.Check(Utc(2027, 1, 1, 1, 1), china, 10);
            check("B04 全天与按天提前提醒分别触发，稳定日程复用当天读取",
                dayReads == 1 && advanceReads == 1 && notices.Count == 2
                && notices[0] == "今日日程 1 项|全天值班" && notices[1] == "提前提醒|（3 天后）复诊",
                string.Join(", ", notices));
        }

        private static void ScrolledCalendar(Action<string, bool, string> check)
        {
            using (var panel = new CalendarPanel())
            {
                Rectangle viewport = Read<Rectangle>(panel, "_viewport");
                MethodInfo scale = panel.GetType().GetMethod("Scale", PrivateInstance);
                int heading = (int)scale.Invoke(panel, new object[] { 22 });
                int gap = (int)scale.Invoke(panel, new object[] { 12 });
                int cellHeight = Read<int>(panel, "_cellH");
                int step = 2 * heading + 6 * cellHeight + gap;
                int shift = step / 2 - 1;
                int monthX = viewport.Left + Read<int>(panel, "_pad") + 2;
                int dayX = monthX + Read<int>(panel, "_wkCol");
                // A synthetic full viewport makes the same scrolling cases usable on small CI displays.
                Write(panel, "_viewport", new Rectangle(viewport.X, viewport.Y, viewport.Width, step + 2 * heading));
                Write(panel, "_viewMonth", new DateTime(2027, 1, 1));
                Write(panel, "_scrollOffset", -shift);
                int tailY = viewport.Y - step + shift + 2 * heading + 4 * cellHeight + 2;
                Click(panel, dayX, tailY);
                check("B05 回滚后可点击上一月尾部日期格",
                    Read<DateTime>(panel, "_selected") == new DateTime(2026, 12, 28), "");

                panel.GetType().GetMethod("CloseCard", PrivateInstance).Invoke(panel, null);
                int gapY = viewport.Y + shift - 1;
                Click(panel, dayX, gapY);
                check("B05 相邻月份之间的空隙不命中日期",
                    !Read<bool>(panel, "_cardOpen"), "");

                Write(panel, "_viewMonth", new DateTime(2026, 12, 1));
                Write(panel, "_scrollOffset", shift);
                Click(panel, monthX, viewport.Y + step - shift + heading / 2);
                check("B05 向后滚动停驻后可点击下一年标题",
                    Read<int>(panel, "_pickMode") == 1 && Read<int>(panel, "_pickYear") == 2027, "");

                Write(panel, "_pickMode", 0);
                Write(panel, "_viewMonth", new DateTime(2026, 12, 1));
                Write(panel, "_scrollOffset", -shift);
                Click(panel, monthX, viewport.Y + shift + heading / 2);
                check("B05 向前滚动停驻后可点击移动后的标题",
                    Read<int>(panel, "_pickMode") == 1 && Read<int>(panel, "_pickYear") == 2026, "");
            }
        }

        private static void SavedPanelPosition(Action<string, bool, string> check)
        {
            Point? original = Settings.PanelPosition;
            try
            {
                Settings.ResetPanelPosition();
                bool defaultAnchored = !Settings.PanelPosition.HasValue;
                Settings.ApplyLine("PanelX", "123");
                Settings.ApplyLine("PanelY", "456");
                bool oldSaved = Settings.PanelPosition == new Point(123, 456);
                Settings.ApplyLine("PanelX", "-1");
                Settings.ApplyLine("PanelY", "-1");
                Settings.ApplyLine("PanelPositionSaved", "True");
                bool signedSaved = Settings.PanelPosition == new Point(-1, -1);
                Settings.ResetPanelPosition();
                check("B06 旧版默认值与已保存坐标兼容，新标记允许 (-1,-1)",
                    defaultAnchored && oldSaved && signedSaved && !Settings.PanelPosition.HasValue, "");
            }
            finally { Settings.PanelPosition = original; }

            Size size = new Size(600, 400);
            Rectangle primary = new Rectangle(0, 0, 1920, 1040);
            Rectangle[] secondary =
            {
                new Rectangle(-1920, 0, 1920, 1040), new Rectangle(1920, 0, 1920, 1040),
                new Rectangle(0, -1080, 1920, 1040), new Rectangle(0, 1080, 1920, 1040)
            };
            foreach (Rectangle screen in secondary)
            {
                Point saved = new Point(screen.X + 60, screen.Y + 90);
                Point restored = CalendarPanel.ClampPanelPosition(saved, size, screen);
                Point moved = CalendarPanel.ClampPanelPosition(saved, size, primary);
                check("B06 合成显示器拓扑 " + screen.Location + " 的保存及拔屏钳制",
                    restored == saved && primary.Contains(new Rectangle(moved, size)), moved.ToString());
            }
        }

        private static void AgendaDefaults(Action<string, bool, string> check)
        {
            DateTime utc = Utc(2026, 12, 10, 3, 20);
            DateTime china = TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById("China Standard Time"));
            DateTime pacific = TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time"));
            using (var form = new AgendaEditForm(null, china))
            {
                DateTime first = Read<DateTimePicker>(form, "_d1").Value;
                DateTime second = Read<DateTimePicker>(form, "_d2").Value;
                DateTime time = Read<DateTimePicker>(form, "_dTime").Value;
                check("B07 美西仍为 12 月 9 日时，北京主时区新建日程使用 12 月 10 日",
                    pacific.Day == 9 && first == new DateTime(2026, 12, 10)
                    && second == new DateTime(2026, 12, 11) && time.TimeOfDay == new TimeSpan(11, 20, 0), "");
            }

            using (var form = new AgendaEditForm(AgendaStore.ParseLine("2027-01-10|例会"), china))
            {
                Read<TextBox>(form, "_tbText").Text = "10:00 发布版本";
                Label preview = Read<Label>(form, "_preview");
                bool warned = preview.Text.Contains("全天标题不能以时间开头");
                Read<CheckBox>(form, "_cbTime").Checked = true;
                check("编辑窗口预览提示全天标题冲突，明确设置时间后保留完整标题",
                    warned && preview.Text.Contains("2027-01-10|11:20 10:00 发布版本"), preview.Text);
            }
        }

        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        private static T Read<T>(object target, string field)
        {
            return (T)target.GetType().GetField(field, PrivateInstance).GetValue(target);
        }

        private static void Write(object target, string field, object value)
        {
            target.GetType().GetField(field, PrivateInstance).SetValue(target, value);
        }

        private static void Click(CalendarPanel panel, int x, int y)
        {
            panel.GetType().GetMethod("OnMouseClick", PrivateInstance).Invoke(panel,
                new object[] { new MouseEventArgs(MouseButtons.Left, 1, x, y, 0) });
        }
    }
}
