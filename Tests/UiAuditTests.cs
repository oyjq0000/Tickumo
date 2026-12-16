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
            ClockFontSizing(check);
            ScrolledCalendar(check);
            CalendarWheelPaging(check);
            CalendarFontSizing(check);
            CalendarRendering(check);
            CalendarTodayBadgeRendering(check);
            SettingsHeaderRendering(check);
            TaskbarSettings(check);
            SettingsFontPreviews(check);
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

        private static void ClockFontSizing(Action<string, bool, string> check)
        {
            const string sample = "11:59:59 PM";
            const int baseSize = 12;
            Size room = new Size(180, 42);
            Size measured;
            using (Font normal = ClockForm.FitLargerTimeFont(sample, baseSize, 0, false, room, out measured))
            using (Font automatic = ClockForm.FitLargerTimeFont(sample, baseSize, 0, true, room, out measured))
            using (Font large = ClockForm.FitLargerTimeFont(sample, baseSize, 1, true, room, out measured))
            using (Font larger = ClockForm.FitLargerTimeFont(sample, baseSize, 2, true, room, out measured))
            {
                check("任务栏自动字号放大纯时间，其他字号档位逐级增大",
                    normal == null && automatic != null && large != null && larger != null
                    && automatic.Size > baseSize && large.Size > automatic.Size && larger.Size > large.Size, "");
            }

            using (var baseline = new Font("Segoe UI", baseSize, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                Size baselineSize = TextRenderer.MeasureText(sample, baseline);
                using (Font narrow = ClockForm.FitLargerTimeFont(sample, baseSize, 2, true,
                    new Size(baselineSize.Width - 1, room.Height), out measured))
                using (Font shortSlot = ClockForm.FitLargerTimeFont(sample, baseSize, 2, true,
                    new Size(room.Width, baselineSize.Height - 1), out measured))
                {
                    check("放大任务栏字号时受槽位宽度和剩余行高限制", narrow == null && shortSlot == null, "");
                }
            }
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

        private static void CalendarWheelPaging(Action<string, bool, string> check)
        {
            bool saved = Settings.CalendarWheelByMonth;
            try
            {
                Settings.CalendarWheelByMonth = true;
                using (var panel = new CalendarPanel())
                {
                    Write(panel, "_viewMonth", new DateTime(2026, 12, 1));
                    Wheel(panel, -60);
                    bool waitsForDetent = !Read<Timer>(panel, "_anim").Enabled;
                    Wheel(panel, -60);
                    FinishCalendarAnimation(panel);
                    check("滚轮累计一格后跨年翻月并对齐月首", waitsForDetent
                        && Read<DateTime>(panel, "_viewMonth") == new DateTime(2027, 1, 1)
                        && Read<int>(panel, "_scrollOffset") == 0, "");

                    Wheel(panel, -360);
                    Wheel(panel, -120);
                    int step = (int)panel.GetType().GetMethod("ViewportStep", PrivateInstance).Invoke(panel, null);
                    Write(panel, "_scrollOffset", 3 * step);
                    Rectangle viewport = Read<Rectangle>(panel, "_viewport");
                    MethodInfo scale = panel.GetType().GetMethod("Scale", PrivateInstance);
                    int heading = (int)scale.Invoke(panel, new object[] { 22 });
                    int x = viewport.Left + Read<int>(panel, "_pad") + Read<int>(panel, "_wkCol")
                        + 3 * Read<int>(panel, "_cellW") + 2;
                    object[] hit = { new Point(x, viewport.Top + 2 * heading + 2), DateTime.MinValue };
                    bool visibleDate = (bool)panel.GetType().GetMethod("HitDayCell", PrivateInstance).Invoke(panel, hit)
                        && (DateTime)hit[1] == new DateTime(2027, 4, 1);
                    FinishCalendarAnimation(panel);
                    check("连拨滚轮累加翻月，动画中仍能命中可见日期", visibleDate
                        && Read<DateTime>(panel, "_viewMonth") == new DateTime(2027, 5, 1)
                        && Read<int>(panel, "_scrollOffset") == 0, "");

                    Wheel(panel, -120);
                    Wheel(panel, 120);
                    check("立即反向拨轮可以取消待执行的翻页", !Read<Timer>(panel, "_anim").Enabled
                        && Read<DateTime>(panel, "_viewMonth") == new DateTime(2027, 5, 1), "");

                    Write(panel, "_viewMonth", new DateTime(2100, 11, 1));
                    Wheel(panel, -480);
                    FinishCalendarAnimation(panel);
                    check("快速翻到农历结束边界时停在最后一个月",
                        Read<DateTime>(panel, "_viewMonth") == new DateTime(2100, 12, 1)
                        && Read<int>(panel, "_scrollOffset") == 0, "");

                    Settings.CalendarWheelByMonth = false;
                    Write(panel, "_viewMonth", new DateTime(2027, 1, 1));
                    Wheel(panel, -120);
                    check("连续滚动模式可以停在当前月的中途", Read<int>(panel, "_scrollOffset") == step / 3
                        && Read<DateTime>(panel, "_viewMonth") == new DateTime(2027, 1, 1), "");
                    Read<Timer>(panel, "_wheelHint").Stop();
                }
            }
            finally { Settings.CalendarWheelByMonth = saved; }
        }

        private static void Wheel(CalendarPanel panel, int delta)
        {
            panel.GetType().GetMethod("OnMouseWheel", PrivateInstance).Invoke(panel,
                new object[] { new MouseEventArgs(MouseButtons.None, 0, 0, 0, delta) });
        }

        private static void FinishCalendarAnimation(CalendarPanel panel)
        {
            Write(panel, "_animStart", DateTime.Now.AddSeconds(-1));
            panel.GetType().GetMethod("TickAnim", PrivateInstance).Invoke(panel, null);
        }

        private static void CalendarFontSizing(Action<string, bool, string> check)
        {
            int savedSize = Settings.CalendarFontSize;
            bool savedPaging = Settings.CalendarWheelByMonth, savedWeekNumbers = Settings.ShowWeekNumbers;
            try
            {
                Settings.CalendarWheelByMonth = true;
                Settings.ShowWeekNumbers = true;
                Rectangle spacious = new Rectangle(0, 0, 4096, 4096);
                Size standard = Size.Empty;
                float previousFontSize = 0;
                int previousWidth = 0, previousHeight = 0;
                bool grows = true;
                foreach (int size in new[] { 0, 1, 2, 5, Settings.MaxCalendarFontSize })
                {
                    Settings.CalendarFontSize = size;
                    using (var panel = new CalendarPanel(spacious))
                    {
                        if (size == 0) standard = panel.Size;
                        Font small = Read<Font>(panel, "_fSmall");
                        int width = Read<int>(panel, "_cellW"), height = Read<int>(panel, "_cellH");
                        grows &= small.Size > previousFontSize && width > previousWidth && height > previousHeight
                            && TextRenderer.MeasureText("闰十一月", small).Width <= width;
                        previousFontSize = small.Size;
                        previousWidth = width;
                        previousHeight = height;
                    }
                }
                check("最大 200% 的日历字号同步放大文字、格宽与行高", grows, "");

                Settings.ApplyLine("CalendarFontSize", "2");
                bool legacy = CalendarPanel.PreferredFontScale(Settings.CalendarFontSize) == 1.2f;
                Settings.ApplyLine("CalendarFontSize", Settings.MaxCalendarFontSize.ToString());
                check("原有字号选择保持 120%，配置可读取新上限 200%",
                    legacy && CalendarPanel.PreferredFontScale(Settings.CalendarFontSize) == 2f, "");

                Rectangle compact = new Rectangle(-1024, 0, standard.Width * 3 / 5, standard.Height * 9 / 10);
                using (var panel = new CalendarPanel(compact))
                {
                    Write(panel, "_viewMonth", new DateTime(2027, 5, 1));
                    Rectangle viewport = Read<Rectangle>(panel, "_viewport");
                    int monthHeight = (int)panel.GetType().GetMethod("MonthHeight", PrivateInstance).Invoke(panel, null);
                    int x = viewport.Left + Read<int>(panel, "_pad") + Read<int>(panel, "_wkCol") + 2;
                    int y = viewport.Top + monthHeight - Read<int>(panel, "_cellH") / 2;
                    object[] hit = { new Point(x, y), DateTime.MinValue };
                    bool lastWeek = (bool)panel.GetType().GetMethod("HitDayCell", PrivateInstance).Invoke(panel, hit)
                        && (DateTime)hit[1] == new DateTime(2027, 5, 31);
                    check("小屏放大日历时面板留在工作区，按月翻页可看到并点击最后一周",
                        compact.Contains(panel.Bounds) && viewport.Height >= monthHeight && lastWeek, panel.Bounds.ToString());
                }
            }
            finally
            {
                Settings.CalendarFontSize = savedSize;
                Settings.CalendarWheelByMonth = savedPaging;
                Settings.ShowWeekNumbers = savedWeekNumbers;
            }
        }

        private static void CalendarRendering(Action<string, bool, string> check)
        {
            using (var panel = new CalendarPanel())
            using (var bitmap = new Bitmap(panel.ClientSize.Width, panel.ClientSize.Height))
            {
                Rectangle viewport = Read<Rectangle>(panel, "_viewport");
                MethodInfo scale = panel.GetType().GetMethod("Scale", PrivateInstance);
                int headings = 2 * (int)scale.Invoke(panel, new object[] { 22 });
                int cellHeight = Read<int>(panel, "_cellH");
                int cellWidth = Read<int>(panel, "_cellW");
                int gridLeft = viewport.Left + Read<int>(panel, "_pad") + Read<int>(panel, "_wkCol");
                int background = panel.BackColor.ToArgb();
                Write(panel, "_viewMonth", new DateTime(2027, 1, 1));
                Write(panel, "_selected", new DateTime(2026, 12, 11));

                // Keep parts of two date rows visible. Sample the middle columns, clear of the footer buttons.
                int trim = cellHeight / 3;
                Write(panel, "_scrollOffset", headings + trim);
                Write(panel, "_viewport", new Rectangle(viewport.Left, viewport.Top, viewport.Width, cellHeight));
                panel.DrawToBitmap(bitmap, panel.ClientRectangle);
                Rectangle visible = new Rectangle(gridLeft + 2 * cellWidth, viewport.Top, 3 * cellWidth, cellHeight);
                Rectangle above = new Rectangle(visible.X, visible.Top - trim, visible.Width, trim);
                Rectangle below = new Rectangle(visible.X, visible.Bottom, visible.Width, cellHeight - trim);
                bool drawsDates = !InkBounds(bitmap, visible, background).IsEmpty;
                check("滚动月历裁剪顶部的日期和角标", drawsDates && InkBounds(bitmap, above, background).IsEmpty, "");
                check("滚动月历裁剪底部的农历和节日", drawsDates && InkBounds(bitmap, below, background).IsEmpty, "");

                Write(panel, "_scrollOffset", 0);
                Write(panel, "_viewport", viewport);
                panel.DrawToBitmap(bitmap, panel.ClientRectangle);
                int festivalTop = viewport.Top + headings + (int)scale.Invoke(panel, new object[] { 43 });
                Rectangle newYearCell = Rectangle.FromLTRB(gridLeft + 4 * cellWidth, festivalTop,
                    gridLeft + 5 * cellWidth, viewport.Top + headings + cellHeight);
                Rectangle label = InkBounds(bitmap, newYearCell, background);
                double offset = (label.Left + label.Right - newYearCell.Left - newYearCell.Right) / 2.0;
                check("带休假角标的元旦节日文字仍在日期格内居中",
                    !label.IsEmpty && Math.Abs(offset) <= cellWidth / 16.0, offset.ToString("0.0") + " px");
            }
        }

        private static void CalendarTodayBadgeRendering(Action<string, bool, string> check)
        {
            int savedSize = Settings.CalendarFontSize;
            DateTime saturday = new DateTime(2026, 12, 12);
            try
            {
                foreach (int size in new[] { 0, 4, Settings.MaxCalendarFontSize })
                {
                    Settings.CalendarFontSize = size;
                    using (var panel = new CalendarPanel(new Rectangle(0, 0, 4096, 4096)))
                    {
                        var cell = new Rectangle(0, 0, Read<int>(panel, "_cellW"), Read<int>(panel, "_cellH"));
                        float scale = Read<float>(panel, "_s");
                        int circleRight = (cell.Width + (int)Math.Round(24 * scale)) / 2;
                        int gap = Math.Max(2, (int)Math.Round(2 * scale));
                        int badgeBottom = (int)Math.Round(2 * scale) + (int)Math.Round(15 * scale);
                        using (var bitmap = new Bitmap(cell.Width, cell.Height))
                        using (Graphics graphics = Graphics.FromImage(bitmap))
                        {
                            Write(panel, "_todayCache", saturday);
                            Write(panel, "_selected", DateTime.MinValue);
                            graphics.Clear(panel.BackColor);
                            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                            panel.GetType().GetMethod("DrawCell", PrivateInstance)
                                .Invoke(panel, new object[] { graphics, cell, saturday, saturday });

                            int background = panel.BackColor.ToArgb();
                            // GDI+ antialiasing can paint the pixel at the circle's right edge.
                            var gapArea = new Rectangle(circleRight + 1, 0, gap - 1, badgeBottom);
                            var badgeArea = Rectangle.FromLTRB(gapArea.Right, 0, cell.Right, badgeBottom);
                            check("今天圆圈与休假角标保留间距 " + (100 + size * 10) + "%",
                                InkBounds(bitmap, gapArea, background).IsEmpty && !InkBounds(bitmap, badgeArea, background).IsEmpty, "");
                        }
                    }
                }
            }
            finally { Settings.CalendarFontSize = savedSize; }
        }

        private static Rectangle InkBounds(Bitmap bitmap, Rectangle area, int background)
        {
            int left = area.Right, top = area.Bottom, right = area.Left, bottom = area.Top;
            for (int y = area.Top; y < area.Bottom; y++)
            {
                for (int x = area.Left; x < area.Right; x++)
                {
                    if (bitmap.GetPixel(x, y).ToArgb() == background) continue;
                    left = Math.Min(left, x);
                    top = Math.Min(top, y);
                    right = Math.Max(right, x + 1);
                    bottom = Math.Max(bottom, y + 1);
                }
            }
            return left < right ? Rectangle.FromLTRB(left, top, right, bottom) : Rectangle.Empty;
        }

        private static void SettingsHeaderRendering(Action<string, bool, string> check)
        {
            using (var form = new SettingsForm(null, 1))
            {
                Panel content = Read<Panel>(form, "_content");
                using (var frame = new Bitmap(form.ClientSize.Width, form.ClientSize.Height))
                using (var page = new Bitmap(content.ClientSize.Width, content.ClientSize.Height))
                {
                    form.DrawToBitmap(frame, form.ClientRectangle);
                    content.DrawToBitmap(page, content.ClientRectangle);
                    int headerHeight = Read<int>(form, "_headH");
                    int border = Read<PanelPalette>(form, "P").Border.ToArgb();
                    check("设置页顶部分隔线固定在滚动区域外",
                        content.Top == headerHeight + 1 && frame.GetPixel(content.Left + 4, headerHeight).ToArgb() == border
                        && page.GetPixel(4, 0).ToArgb() == content.BackColor.ToArgb(), "");
                }
            }
        }

        private static void TaskbarSettings(Action<string, bool, string> check)
        {
            Settings.Save();
            try
            {
                Settings.LoadLines(new[] { "EmbedInTaskbar=True", "TaskbarWidth=200" });
                Settings.LoadLines(new[] { "ShowSeconds=False" });
                check("旧配置默认漂浮，植入宽度默认 160", !Settings.EmbedInTaskbar && Settings.TaskbarWidth == 160, "");
                Settings.LoadLines(new[] { "EmbedInTaskbar=bad", "TaskbarWidth=-5" });
                check("非法植入设置恢复默认值", !Settings.EmbedInTaskbar && Settings.TaskbarWidth == 160, "");
            }
            finally { Settings.Load(); }

            bool savedMode = Settings.EmbedInTaskbar;
            int savedWidth = Settings.TaskbarWidth;
            try
            {
                Settings.EmbedInTaskbar = false;
                using (var page = new SettingsForm(null, 5))
                {
                    var enabled = Read<CheckBox>(page, "_cbEmbed");
                    var widths = Read<ComboBox>(page, "_cboTaskbarWidth");
                    check("漂浮模式禁用植入宽度", !enabled.Checked && !widths.Enabled, "");
                    enabled.Checked = true;
                    widths.SelectedIndex = 2;
                    Settings.Load();
                    check("植入开关和宽度即时保存", Settings.EmbedInTaskbar && widths.Enabled
                        && widths.Items.Count == 3 && Settings.TaskbarWidth == 200, "");
                    enabled.Checked = false;
                    Settings.Load();
                    check("关闭植入保留宽度", !Settings.EmbedInTaskbar && !widths.Enabled && Settings.TaskbarWidth == 200, "");
                }
            }
            finally
            {
                Settings.EmbedInTaskbar = savedMode;
                Settings.TaskbarWidth = savedWidth;
                Settings.Save();
            }
        }

        private static void SettingsFontPreviews(Action<string, bool, string> check)
        {
            using (var clock = new SettingsForm(null, 1))
            using (var calendar = new SettingsForm(null, 0))
            {
                ComboBox clockSize = Read<ComboBox>(clock, "_cboClockFontSize");
                int savedClockSize = Settings.ClockFontSize;
                bool loadsClockSize = clockSize.SelectedIndex == savedClockSize;
                int previewCount = 0;
                foreach (Control control in clockSize.Parent.Controls)
                    if (control.AccessibleName == "任务栏时钟预览") previewCount++;
                try
                {
                    clockSize.SelectedIndex = (savedClockSize + 1) % 3;
                    check("时钟设置使用一个预览框，切换三档字号立即应用",
                        previewCount == 1 && loadsClockSize && clockSize.Items.Count == 3
                        && Settings.ClockFontSize == clockSize.SelectedIndex, "");
                }
                finally { Settings.ClockFontSize = savedClockSize; Settings.Save(); }

                TrackBar slider = Read<TrackBar>(calendar, "_calendarFontSlider");
                Label fontValue = Read<Label>(calendar, "_calendarFontValue");
                bool loadsSavedFont = slider.Value == Settings.CalendarFontSize;
                slider.Value = slider.Maximum;
                check("日历字号滑杆加载已保存的字号并实时显示百分比",
                    loadsSavedFont && slider.Maximum == Settings.MaxCalendarFontSize && fontValue.Text == "200%", "");
            }

            int savedSize = Settings.CalendarFontSize;
            try
            {
                Rectangle screen = new Rectangle(0, 0, 4096, 4096);
                Settings.CalendarFontSize = Settings.MaxCalendarFontSize;
                using (var panel = new CalendarPanel(screen))
                using (var preview = new CalendarPanel(screen, 0))
                {
                    float start = Read<Font>(preview, "_fSmall").Size;
                    preview.ResizeFontPreview(Settings.MaxCalendarFontSize, screen.Size);
                    check("字号预览与任务栏日历显示同一个月和实际的日期格字号",
                        Read<DateTime>(preview, "_viewMonth") == Read<DateTime>(panel, "_viewMonth")
                        && Read<DateTime>(preview, "_selected") == Read<DateTime>(panel, "_selected")
                        && !preview.Enabled && !preview.TopMost && !preview.ShowInTaskbar
                        && Read<Font>(preview, "_fSmall").Size > start
                        && Read<Font>(preview, "_fSmall").Size == Read<Font>(panel, "_fSmall").Size
                        && Read<Font>(preview, "_fDay").Size == Read<Font>(panel, "_fDay").Size
                        && Read<Rectangle>(preview, "_viewport").Size == Read<Rectangle>(panel, "_viewport").Size, "");

                    Rectangle viewport = Read<Rectangle>(preview, "_viewport");
                    int heading = (int)preview.GetType().GetMethod("Scale", PrivateInstance).Invoke(preview, new object[] { 22 });
                    int x = viewport.Left + Read<int>(preview, "_pad") + Read<int>(preview, "_wkCol") + 2;
                    int y = viewport.Top + 2 * heading + 2;
                    try
                    {
                        preview.GetType().GetMethod("OnMouseMove", PrivateInstance).Invoke(preview,
                            new object[] { new MouseEventArgs(MouseButtons.None, 0, x, y, 0) });
                        check("字号预览收到日格鼠标消息时不处理悬停和提示", Read<DateTime>(preview, "_hotDate") == DateTime.MinValue, "");
                    }
                    catch (TargetInvocationException error)
                    {
                        check("字号预览收到日格鼠标消息时不处理悬停和提示", false, (error.InnerException ?? error).Message);
                    }
                }
            }
            finally { Settings.CalendarFontSize = savedSize; }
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
