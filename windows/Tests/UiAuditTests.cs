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
            DropdownList(check);
            SyncEntries(check);
            ScrolledCalendar(check);
            LunarYears(check);
            CalendarWheelPaging(check);
            CalendarFontSizing(check);
            CalendarRendering(check);
            CalendarMonthRows(check);
            CalendarTodayBadgeRendering(check);
            SettingsHeaderRendering(check);
            SettingsSmallScreen(check);
            ColorDialogPlacement(check);
            SettingsFontPreviews(check);
            TaskbarFormatRollback(check);
            SecondTimezoneSetting(check);
            SettingsTextSpacing(check);
            SettingsThemeSwitch(check);
            SettingsColors(check);
            SettingsCheckRepaint(check);
            SubscriptionRows(check);
            SettingsControlConsistency(check);
            SettingsPages(check);
            HolidayHeaderLayout(check);
            SavedPanelPosition(check);
            AgendaEditorPosition(check);
            AgendaDefaults(check);
            WidgetCases(check);
            WidgetLayoutCases(check);
            WidgetWeekNumbers(check);
        }

        private static void WidgetWeekNumbers(Action<string, bool, string> check)
        {
            var widgets = Settings.Widgets;
            bool show = Settings.ShowWeekNumbers;
            try
            {
                Settings.Widgets = new WidgetSettings();
                var type = typeof(DesktopWidgetForm);
                var slot = type.GetMethod("MonthSlot", PrivateInstance);
                var numberBounds = type.GetMethod("MonthNumberBounds", PrivateInstance);
                var hit = type.GetMethod("HitDay", PrivateInstance);
                var first = new DateTime(2027, 1, 1); // 首行是上一年的第 53 周，第二行是第 1 周。
                foreach (int size in new[] { 85, 115 })
                using (var card = new DesktopWidgetForm(null, WidgetKind.Month))
                {
                    var style = Settings.Widgets.Styles[(int)WidgetKind.Month];
                    style.Size = size;
                    style.Font = 110;
                    Settings.ShowWeekNumbers = false;
                    card.Configure();
                    Write(card, "_month", first);
                    type.GetMethod("RefreshMonth", PrivateInstance).Invoke(card, null);
                    Func<int, int, Rectangle> box = (col, row) => (Rectangle)slot.Invoke(card, new object[] { col, row });
                    Func<Rectangle, DateTime> dateAt = r => (DateTime)hit.Invoke(card,
                        new object[] { new Point(r.Left + r.Width / 2, r.Top + r.Height / 2) });
                    Size original = card.Size;
                    Rectangle monday = box(0, 1);
                    Settings.ShowWeekNumbers = true;
                    bool clicks = monday.Left == box(-1, 1).Left && box(-1, 1).Right == box(0, 1).Left;
                    for (int day = 0; day < 31; day++)
                    {
                        int index = day + 4;
                        Rectangle cell = box(index % 7, index / 7), heading = box(index % 7, -1);
                        clicks &= cell.Left == heading.Left && cell.Right == heading.Right
                            && dateAt(cell) == first.AddDays(day) && dateAt(box(-1, index / 7)) == DateTime.MinValue;
                    }
                    bool aligned = true;
                    using (var image = new Bitmap(card.Width, card.Height))
                    {
                        card.DrawToBitmap(image, card.ClientRectangle);
                        int bg = card.BackColor.ToArgb();
                        Rectangle title = InkBounds(image, box(-1, -1), bg);
                        int badgeWidth = (int)Math.Round(12 * Read<float>(card, "_scale"));
                        for (int row = 0; row < 5; row++)
                        {
                            var number = InkBounds(image, box(-1, row), bg);
                            var day = box(4, row); // 每行的周五都在当月，首行元旦有「休」角标。
                            var bounds = (Rectangle)numberBounds.Invoke(card, new object[] { day });
                            bounds.Width -= badgeWidth;
                            bounds.Inflate(0, -2);
                            var digits = InkBounds(image, bounds, bg);
                            int tolerance = Math.Max(4, day.Width / 9);
                            aligned &= !title.IsEmpty && !number.IsEmpty && !digits.IsEmpty
                                && Math.Abs(number.Left + number.Right - title.Left - title.Right) <= tolerance
                                && Math.Abs(number.Top + number.Bottom - digits.Top - digits.Bottom) <= tolerance;
                        }
                    }
                    check("常驻月历周数与标题、公历数字对齐 " + size + "%", aligned, "");
                    Settings.ShowWeekNumbers = false;
                    check("常驻月历周数列不误选日期，关闭后恢复原网格 " + size + "%",
                        clicks && card.Size == original && box(0, 1) == monday && dateAt(monday) == first.AddDays(3), "");
                }
            }
            finally { Settings.ShowWeekNumbers = show; Settings.Widgets = widgets; }
        }

        private static void WidgetLayoutCases(Action<string, bool, string> check)
        {
            var opts = new WidgetSettings();
            opts.Read("WidgetMonthStyle", "True,True,False,True,75,115,110,8");
            opts.Read("WidgetTodayStyle", "False,True,True,True,100,100,100,15");
            opts.Read("WidgetMonthDimensions", "481,386");
            opts.Read("WidgetColumn", "210");
            opts.Read("WidgetView", "7");
            opts.Read("WidgetMonthPosition", "-400,40");
            opts.Read("WidgetMonthDisplay", "Screen 2|992,40");
            opts.Read("WidgetMonthWorkArea", "1920,1040");
            opts.Read("WidgetMonthTitles", "True");
            var lines = new List<string>();
            opts.Write(lines);
            var restored = new WidgetSettings();
            foreach (string line in lines)
            {
                int split = line.IndexOf('=');
                restored.Read(line.Substring(0, split), line.Substring(split + 1));
            }
            var month = restored.Style(2);
            var smaller = new Rectangle(-1280, -80, 1280, 680);
            var cardSize = new Size(360, 300);
            Point farCorner = DesktopWidgetForm.RestoreHome(smaller, restored.SavedWork[2], new Point(1560, 740), cardSize);
            check("P2 副屏分辨率改变，保留右下对齐，跨屏负坐标可还原", restored.SavedWork[2] == new Size(1920, 1040)
                && farCorner == new Point(-360, 300) && smaller.Contains(new Rectangle(farCorner, cardSize)), farCorner.ToString());
            Point scaled = DesktopWidgetForm.RestoreHome(smaller, restored.SavedWork[2], new Point(780, 370), cardSize);
            check("P2 工作区变小后中间锚点保持相对位置，旧配置也能找回", scaled == new Point(-820, 110)
                && DesktopWidgetForm.RestoreHome(smaller, Size.Empty, new Point(2000, 410), cardSize) == farCorner, scaled.ToString());
            check("单卡交互、尺度和显示器位置可恢复，默认卡仍继承全局", !restored.Style(0).Pinned &&
                month.Pinned && month.ClickThrough && month.Size == 115 && month.Font == 110 && month.Radius == 8 &&
                month.Opacity == 75 && restored.Offsets[2] == new Point(992, 40) && restored.Devices[2] == "Screen 2" &&
                restored.View == 7 && restored.MonthTitles && !restored.TodayTitles && restored.Column == "210", "");
            // 「显示日程标题」按组件各存一份：旧版只有一个总开关，没有单项记录的组件沿用它的值。
            bool perWidgetKeys = false, noSharedKey = true;
            foreach (string line in lines)
            {
                if (line.StartsWith("WidgetTodayTitles=", StringComparison.Ordinal)) perWidgetKeys = true;
                if (line.StartsWith("WidgetTitles=", StringComparison.Ordinal)) noSharedKey = false;
            }
            var legacy = new WidgetSettings();
            legacy.Read("WidgetTitles", "True");
            bool legacyApplies = legacy.TodayTitles && legacy.MonthTitles;
            legacy.Read("WidgetMonthTitles", "False");
            check("日程标题按组件各存一份，旧版总开关沿用为默认值",
                perWidgetKeys && noSharedKey && legacyApplies && legacy.TodayTitles && !legacy.MonthTitles, "");
            check("拖边调整的尺寸独立保存，不改变原大小档位", month.ManualSize == new Size(481, 386) &&
                restored.Style(0).ManualSize.IsEmpty && month.Size == 115, "");
            restored.Read("WidgetTodayDimensions", "-60,200");
            restored.Read("WidgetCountdownDimensions", "200,999999");
            check("异常尺寸回退到预设", restored.Style(0).ManualSize.IsEmpty && restored.Style(1).ManualSize.IsEmpty, "");
            restored.Read("WidgetColumn", "002");
            restored.Read("WidgetMonthStyle", "True,False,True,False,0,-99,800,100");
            check("非法组件偏好不会导致重复窗口或失去点击区域", restored.Column == "210" &&
                restored.Style(2).Size == 100 && restored.Style(2).Opacity == 30 && restored.Style(2).Radius == 15, "");
            bool stack;
            var a = new Rectangle(-500, 80, 288, 106);
            var snapped = ClockForm.SnapCard(new Rectangle(-492, 196, 288, 150), a, 14, 8, out stack);
            check("副屏负坐标吸附，距离 8 像素对齐", stack && snapped == new Point(-500, 200), snapped.ToString());
            ClockForm.SnapCard(new Rectangle(-491, 196, 288, 150), a, 14, 8, out stack);
            check("超过吸附距离时允许独立拖动", !stack, "");
            var sizes = new[] { new Size(288, 213), new Size(288, 179), new Size(374, 490) };
            var work = new Rectangle(-1280, -80, 1280, 730);
            var pos = ClockForm.ArrangeColumn(new Point(-300, 600), work, sizes, 14);
            bool fits = true;
            for (int i = 0; i < sizes.Length; i++)
            {
                var r = new Rectangle(pos[i], sizes[i]);
                if (!work.Contains(r)) fits = false;
                for (int j = 0; j < i; j++) if (r.IntersectsWith(new Rectangle(pos[j], sizes[j]))) fits = false;
            }
            check("短屏展开、放大后分列显示，不遮挡下一卡", fits && pos[1].Y == pos[0].Y + 227, "");
            // E3: 卡片宽超过工作区一半时，折行不得被钳回第一列的 x 上。
            var half = new Rectangle(0, 0, 1000, 700);
            var wide = new[] { new Size(600, 213), new Size(600, 179), new Size(600, 490) };
            var spread = ClockForm.ArrangeColumn(new Point(400, 0), half, wide, 14);
            bool disjoint = true;
            for (int i = 0; i < wide.Length; i++)
                for (int j = 0; j < i; j++)
                    if (new Rectangle(spread[i], wide[i]).IntersectsWith(new Rectangle(spread[j], wide[j]))) disjoint = false;
            check("E3 宽卡两侧都放不下时保持单列向下溢出，不与已放置的卡重叠",
                disjoint && spread[0] == new Point(400, 0) && spread[1] == new Point(400, 227) &&
                spread[2] == new Point(400, 420) && new Rectangle(spread[2], wide[2]).Bottom > half.Bottom,
                string.Join(";", spread));
            var midSizes = new[] { new Size(450, 213), new Size(450, 179), new Size(450, 490) };
            var middle = ClockForm.ArrangeColumn(new Point(0, 0), half, midSizes, 14);
            bool sideClean = true;
            for (int i = 0; i < midSizes.Length; i++)
                for (int j = 0; j < i; j++)
                    if (new Rectangle(middle[i], midSizes[i]).IntersectsWith(new Rectangle(middle[j], midSizes[j]))) sideClean = false;
            check("E3 右邻列放得下时仍折行，且不与第一列相交",
                sideClean && middle[0] == new Point(0, 0) && middle[1] == new Point(0, 227) &&
                middle[2] == new Point(464, 0) && half.Contains(new Rectangle(middle[2], midSizes[2])),
                string.Join(";", middle));
            var original = new Rectangle(-900, 60, 360, 300);
            Size minimum = new Size(245, 215);
            int verified = 0;
            foreach (var horizontal in new[] { AnchorStyles.Left, AnchorStyles.None, AnchorStyles.Right })
                foreach (var vertical in new[] { AnchorStyles.Top, AnchorStyles.None, AnchorStyles.Bottom })
                {
                    AnchorStyles handle = horizontal | vertical;
                    Point point = new Point(horizontal == AnchorStyles.Left ? 4 : horizontal == AnchorStyles.Right ? 355 : 180,
                        vertical == AnchorStyles.Top ? 4 : vertical == AnchorStyles.Bottom ? 295 : 150);
                    AnchorStyles hit = DesktopWidgetForm.ResizeHit(original.Size, point, 6, 16);
                    var moved = DesktopWidgetForm.ResizeBounds(original, hit, new Point(-21, 37), minimum, work);
                    if (hit == handle && moved.Left == original.Left - (horizontal == AnchorStyles.Left ? 21 : 0)
                        && moved.Right == original.Right - (horizontal == AnchorStyles.Right ? 21 : 0)
                        && moved.Top == original.Top + (vertical == AnchorStyles.Top ? 37 : 0)
                        && moved.Bottom == original.Bottom + (vertical == AnchorStyles.Bottom ? 37 : 0)) verified++;
                }
            check("四边四角固定对侧，中心不触发缩放", verified == 9, verified.ToString());
            var corner = AnchorStyles.Top | AnchorStyles.Left;
            var shrink = DesktopWidgetForm.ResizeBounds(original, corner, new Point(3000, 3000), minimum, work);
            var grow = DesktopWidgetForm.ResizeBounds(original, corner, new Point(-3000, -3000), minimum, work);
            check("负坐标副屏放大不越界，缩小不低于可读尺寸", shrink.Size == minimum && grow.Location == work.Location &&
                shrink.Bottom == original.Bottom && grow.Right == original.Right, "");
            var yearly = AgendaStore.ParseLine("每年 02-29|纪念日");
            var lunar = AgendaStore.ParseLine("农历 12-15|生日");
            DateTime today = new DateTime(2027, 1, 19);
            check("桌面生日按下一次公历闰日和春节前的农历年计算",
                WidgetCountdown.From(yearly, today).Day == new DateTime(2028, 2, 29) &&
                WidgetCountdown.From(lunar, today).Day == new DateTime(2027, 1, 22) &&
                WidgetCountdown.From(lunar, new DateTime(2027, 1, 23)).Day.Year == 2028, "");
            var literal = QuickAgenda.Parse(today, new[] { "明天下午三点开会" }, null, today, TimeZoneInfo.Utc, false);
            check("关闭识别后保留标题及所选日期", literal.Items.Count == 1 &&
                literal.Items[0].Date == today && literal.Items[0].Time == null && literal.Items[0].Text == "明天下午三点开会", "");
        }

        private static void WidgetCases(Action<string, bool, string> check)
        {
            var prefs = new WidgetSettings();
            check("旧版升级不自动显示桌面组件", !prefs.Any && !prefs.ClickThrough && prefs.QuickKey == "", "");
            prefs.Read("WidgetCountdown", "True");
            prefs.Read("WidgetCountdownPosition", "-1280,-56");
            prefs.Read("WidgetOpacity", "0");
            prefs.Read("WidgetQuickKey", "C");
            check("透明度有下限且保留原月历热键", prefs.Opacity == 100 && prefs.QuickKey == "", "");
            prefs.Read("WidgetOpacity", "65");
            prefs.Read("WidgetQuickKey", "N");
            prefs.Read("WidgetAutoHide", "True");
            prefs.Read("WidgetClickThrough", "True");
            var first = AgendaStore.ParseLine("倒数 2027-02-01|样例目标");
            var other = AgendaStore.ParseLine("倒数 2027-02-01|另一个目标");
            prefs.Target = WidgetCountdown.Key(first);
            var lines = new List<string>();
            prefs.Write(lines);
            var restored = new WidgetSettings();
            foreach (string line in lines)
            {
                int i = line.IndexOf('=');
                restored.Read(line.Substring(0, i), line.Substring(i + 1));
            }
            check("桌面组件开关、跨屏坐标、热键与穿透往返", restored.Any && restored.Enabled[1] && !restored.Enabled[0] &&
                restored.Locations[1] == new Point(-1280, -56) && restored.Opacity == 65 && restored.AutoHide &&
                restored.QuickKey == "N" && restored.ClickThrough, "");
            check("同日不同目标可区分且设置不含标题", restored.Target == prefs.Target && restored.Target != WidgetCountdown.Key(other)
                && !string.Join("", lines).Contains(first.Text), "");
            Rectangle work = new Rectangle(-1280, -300, 1280, 980);
            check("组件移除副屏后回到可见区域", DesktopWidgetForm.Clamp(new Point(4500, 1600),
                new Size(288, 300), work) == new Point(-288, 380), "");
            var target = new WidgetCountdown { Day = first.Date };
            check("倒数日跨日与过期显示", target.Distance(first.Date.AddMinutes(-1)) == "还有 1 天"
                && target.Distance(first.Date.AddHours(3)) == "就在今天" && target.Distance(first.Date.AddDays(1)) == "已过 1 天", "");
            DateTime utc = Utc(2026, 12, 19, 8, 5);
            var next = AgendaView.FindNext(new[] { AgendaStore.ParseLine("2026-12-19|全天"),
                AgendaStore.ParseLine("2026-12-19|07:00 已过"), AgendaStore.ParseLine("2026-12-19|09:06 下一项"),
                AgendaStore.ParseLine("2026-12-19|09:06 同时") }, utc, TimeZoneInfo.Utc);
            check("小卡下一项忽略全天和过期安排、合并同时项", next != null && next.Count == 2
                && next.Time == "09:06" && next.Remaining == "1 小时 1 分钟后", "");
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

            // 1080p 100% 紧凑双行「更大」：时间 15px 时日期行跟到 12px，而不是停在基准的 10px
            int date, tighterDate, narrowDate, fallbackDate;
            using (Font larger = ClockForm.FitBalancedTimeFont("14:34:49", "12/26 周六", 11, 10, 15, 78, 36, out date))
            using (Font tighter = ClockForm.FitBalancedTimeFont("14:34:49", "12/26 周六", 11, 10, 15, 78, 34, out tighterDate))
            using (Font narrowSlot = ClockForm.FitBalancedTimeFont("14:34:49", "12/26 周六", 11, 10, 15, 60, 36, out narrowDate))
            {
                check("放大任务栏时间时日期行跟着放大并保持八成以上",
                    larger.Size == 15F && date == 12 && tighter.Size == 14F && tighterDate == 11
                    && narrowSlot.Size == 13F && narrowDate == 10
                    && ClockForm.MinimumDateFontSize(17, 12) == 14 && ClockForm.MaximumDateFontSize(15, 10) == 14
                    && ClockForm.MaximumDateFontSize(17, 15) == 15 && ClockForm.MaximumDateFontSize(9, 12) == 12, "");
            }
            check("日期行用剩余高度和宽度继续放大",
                ClockForm.LargerLineFontSize("12/26 周六", 10, 14, new Size(78, 15)) == 12
                && ClockForm.LargerLineFontSize("12/26 周六", 10, 12, new Size(200, 30)) == 12
                && ClockForm.LargerLineFontSize("12/26 周六", 11, 14, new Size(54, 30)) == 11, "");
            using (Font fallback = ClockForm.FitBalancedTimeFont("14:34:49", "2026/12/26", 15, 11, 18, 109, 38, out fallbackDate))
            {
                check("哪一档都放不下放大的日期行时时间照旧放大", fallback.Size == 17F && fallbackDate == 11, "");
            }
        }

        // 自绘下拉列表的纯计算；展开、键盘、鼠标和收起在 ClockResumeTest 的隔离桌面里验证
        private static void DropdownList(Action<string, bool, string> check)
        {
            check("下拉列表的高亮行始终留在可视范围内",
                RoundComboBox.KeepVisible(0, 3, 8, 14) == 0 && RoundComboBox.KeepVisible(5, 3, 8, 14) == 3
                && RoundComboBox.KeepVisible(11, 3, 8, 14) == 4 && RoundComboBox.KeepVisible(13, 0, 8, 14) == 6
                && RoundComboBox.KeepVisible(0, 0, 14, 3) == 0, "");
            check("下拉列表按行命中，上下内边距外不算",
                RoundComboBox.RowAt(5, 28, 4, 8) == 0 && RoundComboBox.RowAt(60, 28, 4, 8) == 2
                && RoundComboBox.RowAt(2, 28, 4, 8) == -1 && RoundComboBox.RowAt(300, 28, 4, 8) == -1, "");
            foreach (int dpi in new[] { 96, 120, 144 })
            {
                Func<int, int> scale = n => (int)Math.Round(n * dpi / 96.0);
                Rectangle area = new Rectangle(-1280, 0, 1280, 720);
                int pad = scale(4), gap = scale(4), row = scale(32);
                var anchor = new Rectangle(-200, 720 - (5 * row + 2 * pad + gap) - scale(30), scale(118), scale(30));
                bool upward;
                int shown = RoundComboBox.FitRows(area, anchor, 8, row, pad, gap, out upward);
                bool below = !upward && shown == 5 && anchor.Bottom + gap + shown * row + pad * 2 <= area.Bottom;
                anchor.Y = area.Bottom - anchor.Height - scale(8);
                shown = RoundComboBox.FitRows(area, anchor, 8, row, pad, gap, out upward);
                check("下拉菜单按可用空间缩短或向上展开 " + dpi + " DPI",
                    below && upward && shown == 8 && anchor.Top - gap - shown * row - pad * 2 >= area.Top, "");
                using (var normal = new RoundComboBox(PanelPalette.Load(), scale(30)))
                using (var compact = new RoundComboBox(PanelPalette.Load(), scale(26)))
                {
                    normal.CreateControl();
                    compact.CreateControl();
                    check("下拉框普通和紧凑高度 " + dpi + " DPI",
                        normal.Height == scale(30) && compact.Height == scale(26), normal.Height + "/" + compact.Height);
                }
            }
            check("F4 和 Alt+↓ 展开下拉列表，Alt+F4 和单独的 ↓ 不展开",
                RoundComboBox.OpensList(0x73, false) && RoundComboBox.OpensList(0x28, true)
                && !RoundComboBox.OpensList(0x73, true) && !RoundComboBox.OpensList(0x28, false), "");
        }

        // 「备份与同步」页的两个入口：MCP 提示词和预览版的更新提示文案
        private static void SyncEntries(Action<string, bool, string> check)
        {
            string prompt = SettingsForm.McpSetupPrompt(@"C:\App\ChinaClockMcpBridge.exe", null);
            string portable = SettingsForm.McpSetupPrompt(@"C:\App\ChinaClockMcpBridge.exe", @"D:\Data");
            check("MCP 接入提示词带桥接程序路径，便携目录时才带数据目录",
                prompt.Contains(@"C:\App\ChinaClockMcpBridge.exe") && prompt.Contains("china-clock")
                && !prompt.Contains("CHINA_CLOCK_DATA_DIR")
                && portable.Contains("CHINA_CLOCK_DATA_DIR") && portable.Contains(@"D:\Data"), "");
            using (var dialog = new McpPromptDialog(@"C:\App\ChinaClockMcpBridge.exe", @"D:\Data"))
            {
                var text = Read<TextBox>(dialog, "_prompt");
                var status = Read<Label>(dialog, "_status");
                check("MCP 弹窗先只读预览完整提示词", text.ReadOnly && text.Multiline
                    && text.Text == portable && status.Text == "", "");
                string copied = null;
                dialog.CopyPrompt(value => copied = value);
                check("MCP 一键复制与预览一致并在原弹窗显示结果",
                    copied == portable && status.Text.Contains("已复制"), status.Text);
                dialog.CopyPrompt(delegate { throw new System.Runtime.InteropServices.ExternalException(); });
                check("剪贴板被占用时保留提示词并可手动复制",
                    text.SelectedText == portable && status.Text.Contains("Ctrl+C"), status.Text);
            }
            check("假日设置只显示上次更新时间，兼容已有的更新年份记录",
                SettingsForm.FetchStateText("2026-12-27 12:20（更新 2026、2027 年）") == "上次更新 2026-12-27 12:20"
                && SettingsForm.FetchStateText("2026-12-27 12:20") == "上次更新 2026-12-27 12:20"
                && SettingsForm.FetchStateText("") == "尚未更新", "");
            bool preview = BuildVersion.Label.EndsWith("-preview", StringComparison.Ordinal);
            check("同版本号的正式版不写成「发现新版本」",
                SettingsForm.ReleaseNotice("v" + BuildVersion.Number) == (preview ? "正式版 v" + BuildVersion.Number + " 已发布" : "发现新版本 v" + BuildVersion.Number)
                && SettingsForm.ReleaseNotice("v99.0") == "发现新版本 v99.0", "");
        }

        private static void ScrolledCalendar(Action<string, bool, string> check)
        {
            using (var panel = new CalendarPanel())
            {
                Rectangle viewport = Read<Rectangle>(panel, "_viewport");
                MethodInfo scale = panel.GetType().GetMethod("Scale", PrivateInstance);
                int heading = Read<int>(panel, "_monthLabelH");
                int gap = (int)scale.Invoke(panel, new object[] { 12 });
                int step = (int)panel.GetType().GetMethod("ViewportStep", PrivateInstance).Invoke(panel, null);
                int gridHeight = step - gap - 2 * heading;
                int shift = step / 2 - 1;
                int monthX = viewport.Left + Read<int>(panel, "_pad") + 2;
                int dayX = monthX + Read<int>(panel, "_wkCol");
                // A synthetic full viewport makes the same scrolling cases usable on small CI displays.
                Write(panel, "_viewport", new Rectangle(viewport.X, viewport.Y, viewport.Width, step + 2 * heading));
                Write(panel, "_viewMonth", new DateTime(2027, 1, 1));
                Write(panel, "_scrollOffset", -shift);
                int tailY = viewport.Y - step + shift + 2 * heading + 4 * gridHeight / 5 + 2;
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

                // H5：近期日程列表的命中与绘制一致——整行放得下才可点、可悬停
                var rows = new List<AgendaItem>();
                for (int i = 1; i <= 40; i++)
                    rows.Add(AgendaStore.ParseLine("2027-01-" + (i < 10 ? "0" + i : i.ToString()) + "|09:30 条目"));
                Write(panel, "_listItems", rows);
                Write(panel, "_listScroll", 0);
                Write(panel, "_pickMode", 3);
                Rectangle list = InvokeRectangle(panel, "PickArea");
                int rowH = (int)scale.Invoke(panel, new object[] { 26 });
                int head = (int)scale.Invoke(panel, new object[] { 6 });
                int shown = (list.Height - head) / rowH; // 与 DrawAgendaList 相同的整行容量
                DateTime anchor = new DateTime(2026, 12, 11);
                Write(panel, "_selected", anchor);
                Click(panel, list.Left + 10, list.Y + head + shown * rowH + rowH / 2);
                bool gapSafe = Read<DateTime>(panel, "_selected") == anchor;
                Write(panel, "_pickMode", 3);
                Write(panel, "_selected", anchor);
                Click(panel, list.Left + 10, list.Y + head + (shown - 1) * rowH + rowH / 2);
                bool lastHits = Read<DateTime>(panel, "_selected") == rows[shown - 1].Date;
                Write(panel, "_pickMode", 3);
                MethodInfo hitHot = panel.GetType().GetMethod("HitHot", PrivateInstance);
                object[] onRow = { new Point(list.Left + 10, list.Y + head + (shown - 1) * rowH + rowH / 2) };
                object[] onGap = { new Point(list.Left + 10, list.Y + head + shown * rowH + rowH / 2) };
                object[] below = { new Point(list.Left + 10, list.Bottom + 10) };
                bool hover = (int)hitHot.Invoke(panel, onRow) == 200 + shown - 1 &&
                    (int)hitHot.Invoke(panel, onGap) == -1 && (int)hitHot.Invoke(panel, below) == -1;
                check("H5 列表最后一个可见行可点可悬停，行下缝隙与工具栏空隙不命中",
                    gapSafe && lastHits && hover, shown + " rows");
            }
        }

        private static void LunarYears(Action<string, bool, string> check)
        {
            var spring = new DateTime(2027, 2, 6);
            var eve = spring.AddDays(-1);
            check("元旦、立春、除夕仍按农历显示马年",
                CalendarData.Get(new DateTime(2027, 1, 1)).LunarYearText == "丙午马年" &&
                CalendarData.Get(spring.AddDays(-2)).LunarYearText == "丙午马年" &&
                CalendarData.Get(eve).LunarDateText == "丙午马年 腊月廿九", "");
            check("正月初一进入羊年，常驻月历悬停也能查到",
                CalendarData.Get(spring).LunarDateText == "丁未羊年 正月初一" &&
                DesktopWidgetForm.PreviewText(spring, false).Contains("丁未羊年 正月初一"), "");
            var overlap = CalendarData.Get(new DateTime(2037, 2, 14));
            check("情人节遇上除夕或春节，日期格优先显示换年节点并保留两个节日",
                overlap.Festival == "除夕" && overlap.OtherFestival == "情人节" &&
                CalendarData.Get(new DateTime(2048, 2, 14)).Festival == "春节" &&
                DesktopWidgetForm.PreviewText(new DateTime(2048, 2, 14), false).Contains("春节 · 情人节"), "");
            check("春节月标题标注切换日，覆盖一月春节和月初春节",
                CalendarData.MonthYearText(eve, false) == "2月6日起为丁未羊年" &&
                CalendarData.MonthYearText(spring, true) == "2月6日起为羊年" &&
                CalendarData.MonthYearText(new DateTime(2028, 1, 1), false) == "1月26日起为戊申猴年" &&
                CalendarData.MonthYearText(new DateTime(2022, 2, 1), false) == "壬寅虎年", "");
            check("农历范围外不显示虚假生肖，支持首尾年份",
                CalendarData.MonthYearText(new DateTime(1901, 1, 1), false) == "" &&
                CalendarData.CnyDate(1901) == new DateTime(1901, 2, 19) &&
                CalendarData.MonthYearText(new DateTime(2100, 12, 1), false) == "庚申猴年", "");
            check("节日倒计时保留元旦，临近春节提示下一个生肖",
                CalendarPanel.HolidayLine(new DateTime(2026, 12, 22), null) == "距元旦 10 天" &&
                CalendarPanel.HolidayLine(eve, null) == "距春节 1 天 · 迎羊年" &&
                CalendarPanel.HolidayLine(spring, null) == "春节 · 新春快乐" &&
                WidgetCountdown.Resolve(eve, "festival").Title == "春节 · 羊年", "");
            var holidays = new Dictionary<DateTime, string> { { eve, "休" }, { spring, "休" }, { spring.AddDays(1), "休" } };
            check("有调休数据时保留假期进度，初一祝福只显示一天",
                CalendarPanel.HolidayLine(eve, holidays) == "春节假期 1/3 天 · 距羊年 1 天" &&
                CalendarPanel.HolidayLine(spring, holidays) == "春节假期 2/3 天 · 新春快乐" &&
                CalendarPanel.HolidayLine(spring.AddDays(1), holidays) == "春节假期 3/3 天", "");
            using (var panel = new CalendarPanel(new Rectangle(0, 0, 4096, 4096)))
            {
                panel.SelectDate(eve);
                Write(panel, "_lastToday", eve);
                panel.FollowToday(spring);
                check("除夕跨午夜跟随今天", Read<DateTime>(panel, "_selected") == spring, "");
                panel.OpenCard(eve);
                panel.FollowToday(spring.AddDays(1));
                check("跨日不改正在查看的除夕卡片", Read<DateTime>(panel, "_cardDay") == eve
                    && Read<DateTime>(panel, "_selected") == eve, "");
                panel.GetType().GetMethod("CloseCard", PrivateInstance).Invoke(panel, null);
                Rectangle title = InvokeRectangle(panel, "PickerTitle");
                int x = title.Left + title.Height, y = title.Top + title.Height / 2;
                Click(panel, x, y);
                Click(panel, x, y);
                check("从可见月份标题点进年份选择器", Read<int>(panel, "_pickMode") == 2 &&
                    Read<int>(panel, "_pickYear") == 2027, "");
                var cell = panel.GetType().GetMethod("PickCell", PrivateInstance);
                var year = (Rectangle)cell.Invoke(panel, new object[] { 9 });
                using (var image = new Bitmap(panel.Width, panel.Height))
                {
                    panel.DrawToBitmap(image, panel.ClientRectangle);
                    Rectangle ink = InkBounds(image, year, panel.BackColor.ToArgb());
                    check("年份格可见生肖与起始日", year.Top >= title.Bottom && ink.Height > title.Height, "");
                }
                Click(panel, year.Left + year.Width / 2, year.Top + year.Height / 2);
                var january = (Rectangle)cell.Invoke(panel, new object[] { 0 });
                Click(panel, january.Left + january.Width / 2, january.Top + january.Height / 2);
                check("选年后选月进入目标月，保留原先选中日期", Read<int>(panel, "_pickMode") == 0 &&
                    Read<DateTime>(panel, "_viewMonth") == new DateTime(2028, 1, 1) &&
                    Read<DateTime>(panel, "_selected") == eve, "");
                panel.SelectDate(new DateTime(2100, 12, 1));
                panel.OpenPickerDemo();
                Click(panel, x, y);
                var last = (Rectangle)cell.Invoke(panel, new object[] { 11 });
                Wheel(panel, 120);
                bool previous = Read<int>(panel, "_pickYear") == 2080;
                Wheel(panel, -120);
                Click(panel, last.Left + last.Width / 2, last.Top + last.Height / 2);
                check("年份上限和 2090 年代共用一页，翻回末页可点 2100 年",
                    previous && Read<int>(panel, "_pickMode") == 1 && Read<int>(panel, "_pickYear") == 2100, "");

                // H3：选择器打开时方向键不移动背后的选中日期；PgUp/PgDn 仍翻页
                panel.SelectDate(new DateTime(2027, 3, 15));
                panel.OpenPickerDemo();
                MethodInfo keyDown = panel.GetType().GetMethod("OnKeyDown", PrivateInstance);
                DateTime picked = Read<DateTime>(panel, "_selected");
                keyDown.Invoke(panel, new object[] { new KeyEventArgs(Keys.Left) });
                keyDown.Invoke(panel, new object[] { new KeyEventArgs(Keys.Down) });
                bool monthKept = Read<int>(panel, "_pickMode") == 1 && Read<DateTime>(panel, "_selected") == picked;
                Click(panel, x, y); // 点标题上钻到选年
                keyDown.Invoke(panel, new object[] { new KeyEventArgs(Keys.Up) });
                bool yearKept = Read<int>(panel, "_pickMode") == 2 && Read<DateTime>(panel, "_selected") == picked;
                keyDown.Invoke(panel, new object[] { new KeyEventArgs(Keys.PageDown) });
                bool paging = Read<int>(panel, "_pickYear") == 2037 && Read<DateTime>(panel, "_selected") == picked;
                check("H3 年月选择器打开时方向键不移动选中日期，PgUp/PgDn 仍翻页",
                    monthKept && yearKept && paging,
                    Read<DateTime>(panel, "_selected").ToString("yyyy-MM-dd") + " " + Read<int>(panel, "_pickYear"));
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
                    int heading = Read<int>(panel, "_monthLabelH");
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
                int headings = 2 * Read<int>(panel, "_monthLabelH");
                int cellHeight = ((int)panel.GetType().GetMethod("MonthHeight", PrivateInstance).Invoke(panel, null) - headings) / 5;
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
                Write(panel, "_scrollOffset", 0);
                // 标题和底栏现在都有固定分隔线。逐像素比较滚动前后的视口外区域，分隔线也不能被覆盖。
                using (var stationary = new Bitmap(bitmap.Width, bitmap.Height))
                {
                    panel.DrawToBitmap(stationary, panel.ClientRectangle);
                    bool scrolled = drawsDates && !SamePixels(bitmap, stationary, visible);
                    check("滚动月历裁剪顶部的日期和角标", scrolled && SamePixels(bitmap, stationary, above), "");
                    check("滚动月历裁剪底部的农历和节日", scrolled && SamePixels(bitmap, stationary, below), "");
                }
                Write(panel, "_viewport", viewport);
                panel.DrawToBitmap(bitmap, panel.ClientRectangle);
                int captionY = viewport.Top + headings + (cellHeight - (int)scale.Invoke(panel, new object[] { 58 })) / 2;
                int festivalTop = captionY + (int)scale.Invoke(panel, new object[] { 28 });
                Rectangle newYearCell = Rectangle.FromLTRB(gridLeft + 4 * cellWidth, festivalTop,
                    gridLeft + 5 * cellWidth, captionY + (int)scale.Invoke(panel, new object[] { 46 }));
                Rectangle label = InkBounds(bitmap, newYearCell, background);
                double offset = (label.Left + label.Right - newYearCell.Left - newYearCell.Right) / 2.0;
                check("带休假角标的元旦节日文字仍在日期格内居中",
                    !label.IsEmpty && Math.Abs(offset) <= cellWidth / 16.0, offset.ToString("0.0") + " px");

                panel.OpenCard(new DateTime(2027, 1, 1));
                panel.DrawToBitmap(bitmap, panel.ClientRectangle);
                Rectangle calendar = new Rectangle(viewport.Left, 0, viewport.Width, bitmap.Height);
                Rectangle card = Read<Rectangle>(panel, "_cardRect");
                Color outline = Read<PanelPalette>(panel, "P").WindowBorder;
                check("月历和详情卡的外框都在可见区域内",
                    HasWindowBorder(panel, bitmap, calendar, outline) && HasWindowBorder(panel, bitmap, card, outline), "");

                // H4：按钮文案与编辑框实际预填一致——只有重复类日程的一天显示「＋ 添加」
                string agendaPath = AgendaStore.FilePath;
                byte[] agendaBackup = System.IO.File.Exists(agendaPath) ? System.IO.File.ReadAllBytes(agendaPath) : null;
                try
                {
                    DateTime only = new DateTime(2027, 1, 4);
                    System.IO.File.WriteAllText(agendaPath, "每天 2027-01-04|09:30 例会\r\n", System.Text.Encoding.UTF8);
                    AgendaStore.Reload();
                    panel.OpenCard(only);
                    panel.DrawToBitmap(bitmap, panel.ClientRectangle);
                    int recurring = CardEditInkWidth(panel, bitmap);
                    bool recurringExcluded = AgendaStore.ForEditable(only).Count == 0;
                    System.IO.File.WriteAllText(agendaPath, "2027-01-04|09:30 例会\r\n", System.Text.Encoding.UTF8);
                    AgendaStore.Reload();
                    panel.DrawToBitmap(bitmap, panel.ClientRectangle);
                    int plain = CardEditInkWidth(panel, bitmap);
                    bool plainEditable = AgendaStore.ForEditable(only).Count > 0;
                    check("H4 仅重复日程的详情卡显示添加入口，普通日程显示编辑",
                        recurringExcluded && plainEditable && recurring > plain, recurring + " vs " + plain);
                }
                finally
                {
                    if (agendaBackup == null) System.IO.File.Delete(agendaPath);
                    else System.IO.File.WriteAllBytes(agendaPath, agendaBackup);
                    AgendaStore.Reload();
                }
            }
        }

        // H4：详情卡「编辑 / ＋ 添加」按钮的文字宽度。按钮底色和圆角统一，只统计
        // 既非窗体背景也非选中底色的像素，向内收边避开圆角抗锯齿。
        private static int CardEditInkWidth(CalendarPanel panel, Bitmap bitmap)
        {
            Rectangle button = Read<Rectangle>(panel, "_btnCardEdit");
            int inset = Math.Max(3, button.Width / 8);
            Rectangle area = Rectangle.FromLTRB(button.Left + inset, button.Top + inset,
                button.Right - inset, button.Bottom - inset);
            int background = panel.BackColor.ToArgb();
            int fill = Read<PanelPalette>(panel, "P").SelBg.ToArgb();
            int left = area.Right, right = area.Left;
            for (int y = area.Top; y < area.Bottom; y++)
                for (int x = area.Left; x < area.Right; x++)
                {
                    int c = bitmap.GetPixel(x, y).ToArgb();
                    if (c == background || c == fill) continue;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x + 1);
                }
            return left < right ? right - left : 0;
        }

        private static void CalendarMonthRows(Action<string, bool, string> check)
        {
            int original = Settings.CalendarFontSize;
            bool weekNumbers = Settings.ShowWeekNumbers;
            try
            {
                foreach (int size in new[] { 0, 4, Settings.MaxCalendarFontSize })
                {
                    Settings.CalendarFontSize = size;
                    Settings.ShowWeekNumbers = size == 4;
                    using (var panel = new CalendarPanel(new Rectangle(0, 0, 4096, 4096)))
                    {
                        var viewport = Read<Rectangle>(panel, "_viewport");
                        int x = viewport.Left + Read<int>(panel, "_pad") + Read<int>(panel, "_wkCol");
                        int heading = Read<int>(panel, "_monthLabelH");
                        int top = viewport.Top + 2 * heading;
                        int width = Read<int>(panel, "_cellW");
                        MethodInfo hitCell = panel.GetType().GetMethod("HitDayCell", PrivateInstance);
                        bool exact = true;
                        // 2027 年 2 月从周一开始，12 月五周，5 月跨六周。
                        foreach (var month in new[] { new DateTime(2027, 2, 1), new DateTime(2026, 12, 1), new DateTime(2027, 5, 1) })
                        {
                            panel.SelectDate(month);
                            int rows = month.Month == 2 ? 4 : month.Month == 12 ? 5 : 6;
                            DateTime start = month.AddDays(-(((int)month.DayOfWeek + 6) % 7));
                            if (Settings.ShowWeekNumbers)
                                check("周标题与周数居中，周数与公历日期同行 " + month.ToString("yyyy-MM"),
                                    WeekNumbersAligned(panel, start, rows), "");
                            for (int row = 0; row < rows; row++)
                                for (int col = 0; col < 7; col++)
                                    foreach (int y in new[] { top + row * (viewport.Bottom - top) / rows,
                                        top + (row + 1) * (viewport.Bottom - top) / rows - 1 })
                                    {
                                        object[] args = { new Point(x + col * width + width / 2, y), DateTime.MinValue };
                                        exact &= (bool)hitCell.Invoke(panel, args) && (DateTime)args[1] == start.AddDays(row * 7 + col);
                                    }
                        }
                        check("月历四、五、六周每格上下边界均命中正确日期 " + (100 + 10 * size) + "%", exact, "");
                        int nextX = viewport.Right - Read<int>(panel, "_pad") - heading / 2;
                        Click(panel, nextX, viewport.Top + heading / 2);
                        FinishCalendarAnimation(panel);
                        check("月份箭头翻到次月且保留月历模式 " + (100 + 10 * size) + "%",
                            Read<DateTime>(panel, "_viewMonth") == new DateTime(2027, 6, 1)
                            && Read<int>(panel, "_pickMode") == 0, "");
                    }
                }
            }
            finally
            {
                Settings.CalendarFontSize = original;
                Settings.ShowWeekNumbers = weekNumbers;
            }
        }

        // 直接检查绘制出的文字，覆盖个位数、两位数周数和不同高度的日期行。
        private static bool WeekNumbersAligned(CalendarPanel panel, DateTime start, int rows)
        {
            Rectangle view = Read<Rectangle>(panel, "_viewport");
            int left = view.Left + Read<int>(panel, "_pad"), week = Read<int>(panel, "_wkCol");
            int heading = Read<int>(panel, "_monthLabelH"), width = Read<int>(panel, "_cellW");
            int top = view.Top + heading * 2, background = panel.BackColor.ToArgb();
            double tolerance = Math.Max(2, week / 12.0);
            // 测试模拟 4096×4096 的工作区，Windows 仍会按真实屏幕限制顶层窗体大小。
            // 按完整视口离屏绘制同一个月份，避免在小屏构建机上截掉末行。
            using (var frame = new Bitmap(view.Right, view.Bottom))
            {
                using (var g = Graphics.FromImage(frame))
                {
                    g.Clear(panel.BackColor);
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    object[] args = { 0, null };
                    if (!(bool)typeof(CalendarPanel).GetMethod("TryVisibleMonthBlock", PrivateInstance).Invoke(panel, args))
                        return false;
                    typeof(CalendarPanel).GetMethod("DrawBlock", PrivateInstance).Invoke(panel, new[] { g, args[1] });
                }
                var title = InkBounds(frame, new Rectangle(left, top - heading, week, heading), background);
                double center = left + week / 2.0;
                if (title.IsEmpty || Math.Abs((title.Left + title.Right) / 2.0 - center) > tolerance) return false;
                for (int row = 0; row < rows; row++)
                {
                    int y = top + row * (view.Bottom - top) / rows;
                    int height = top + (row + 1) * (view.Bottom - top) / rows - y;
                    var number = InkBounds(frame, new Rectangle(left, y, week, height), background);
                    // 只取日期格上半部中央的数字，避开选中底色、今天圆标与右侧休班角标。
                    int col = 0;
                    while (start.AddDays(row * 7 + col) == Read<DateTime>(panel, "_selected")
                        || start.AddDays(row * 7 + col) == Read<DateTime>(panel, "_todayCache")) col++;
                    int x = left + week + col * width + width / 4;
                    var day = InkBounds(frame, new Rectangle(x, y, width / 2, height / 2 - week / 12), background);
                    if (number.IsEmpty || day.IsEmpty || Math.Abs((number.Left + number.Right) / 2.0 - center) > tolerance
                        || Math.Abs(number.Top + number.Bottom - day.Top - day.Bottom) > 2 * tolerance) return false;
                }
            }
            return true;
        }

        private static void CalendarTodayBadgeRendering(Action<string, bool, string> check)
        {
            var rest = new CalendarData.DayInfo { Badge = "休", WeekendOnly = true };
            var holiday = new CalendarData.DayInfo { Badge = "休" };
            var work = new CalendarData.DayInfo { Badge = "班" };
            check("角标区分假期、周末和补班，原始休班值不变", rest.DisplayBadge == "休" &&
                holiday.DisplayBadge == "假" && holiday.Badge == "休" && work.DisplayBadge == "班" &&
                new CalendarData.DayInfo().DisplayBadge == null, "");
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
                            panel.SelectDate(saturday.AddDays(-1));
                            graphics.Clear(panel.BackColor);
                            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                            MethodInfo draw = panel.GetType().GetMethod("DrawCell", PrivateInstance);
                            Action paintToday = () => draw.Invoke(panel, new object[] { graphics, cell, saturday, saturday });
                            paintToday();

                            int background = panel.BackColor.ToArgb();
                            // GDI+ antialiasing can paint the pixel at the circle's right edge.
                            var gapArea = new Rectangle(circleRight + 1, 0, gap - 1, badgeBottom);
                            var badgeArea = Rectangle.FromLTRB(gapArea.Right, 0, cell.Right, badgeBottom);
                            check("今天圆圈与休假角标保留间距 " + (100 + size * 10) + "%",
                                InkBounds(bitmap, gapArea, background).IsEmpty && !InkBounds(bitmap, badgeArea, background).IsEmpty, "");

                            var colors = Read<PanelPalette>(panel, "P");
                            var sample = new Point(cell.Width / 8, cell.Height / 4);
                            Write(panel, "_hotDate", saturday);
                            paintToday();
                            bool hovered = bitmap.GetPixel(sample.X, sample.Y).ToArgb() == colors.Hover.ToArgb();
                            panel.GetType().GetMethod("HandleGridClick", PrivateInstance).Invoke(panel, new object[] { saturday });
                            paintToday();
                            bool selected = bitmap.GetPixel(sample.X, sample.Y).ToArgb() == colors.SelBg.ToArgb();
                            bool marked = bitmap.GetPixel(cell.Width / 2, (int)Math.Round(5 * scale)).ToArgb() == colors.Accent.ToArgb();
                            check("点击今天时选中底色优先于悬停，保留今日圆标 " + (100 + size * 10) + "%",
                                hovered && selected && marked && Read<DateTime>(panel, "_cardDay") == saturday, "");
                        }
                    }
                }
            }
            finally { Settings.CalendarFontSize = savedSize; }
        }

        private static bool SamePixels(Bitmap a, Bitmap b, Rectangle area)
        {
            for (int y = area.Top; y < area.Bottom; y++)
                for (int x = area.Left; x < area.Right; x++)
                    if (a.GetPixel(x, y) != b.GetPixel(x, y)) return false;
            return true;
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

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

        // DWM 的合成外框不出现在 DrawToBitmap，检查实际窗口属性。自绘窗口仍检查四边。
        private static bool HasWindowBorder(Form form, Bitmap frame, Rectangle bounds, Color color)
        {
            int left = bounds.Left, right = bounds.Right - 1, top = bounds.Top, bottom = bounds.Bottom - 1;
            int inset = Math.Min(bounds.Width, bounds.Height) / 8;
            if (form is SettingsForm && form.Region == null)
            {
                // DWMWA_BORDER_COLOR 只可设置；若设置失败 EnableCorners 会回退到 Region。
                int round;
                return DwmGetWindowAttribute(form.Handle, 33, out round, 4) == 0 && round == 2 &&
                    Read<Panel>(form, "_content").Right < bounds.Right && Read<Panel>(form, "_nav").Left > 0;
            }
            Func<int, int, bool> visible = (x, y) => (form.Region == null || form.Region.IsVisible(x, y))
                && frame.GetPixel(x, y).ToArgb() == color.ToArgb();
            for (int x = left + inset; x <= right - inset; x++)
                if (!visible(x, top) || !visible(x, bottom)) return false;
            for (int y = top + inset; y <= bottom - inset; y++)
                if (!visible(left, y) || !visible(right, y)) return false;
            return true;
        }

        private static void SettingsHeaderRendering(Action<string, bool, string> check)
        {
            using (var form = new SettingsForm(null, SettingsForm.ClockPage))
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
                    var colors = Read<PanelPalette>(form, "P");
                    check("设置页导航与滚动区不覆盖外框，外框比内部分隔线更清晰",
                        HasWindowBorder(form, frame, form.ClientRectangle, colors.WindowBorder)
                        && Math.Abs(colors.WindowBorder.R - colors.Back.R) > Math.Abs(colors.Border.R - colors.Back.R), "");
                }
            }
        }

        private static void ColorDialogPlacement(Action<string, bool, string> check)
        {
            foreach (int dpi in new[] { 96, 120, 144 })
            {
                Func<int, int> s = n => (int)Math.Round(n * dpi / 96.0);
                var area = new Rectangle(-s(1920), -60, s(1920), s(1040));
                var size = new Size(s(526), s(418));
                var button = new Rectangle(-s(102), area.Bottom - s(356), s(76), s(30));
                int gap = s(6);
                Func<Rectangle> popup = () => new Rectangle(AnchoredColorDialog.Position(button, size, area, gap), size);
                Rectangle above = popup();
                check("右下角选色框贴在按钮上方 " + dpi + " DPI", area.Contains(above)
                    && above.Right == button.Right && above.Bottom == button.Top - gap, above.ToString());
                button.Location = area.Location;
                Rectangle below = popup();
                check("副屏左上角选色框向下展开 " + dpi + " DPI", area.Contains(below)
                    && below.Left == area.Left && below.Top == button.Bottom + gap, below.ToString());
                area.Height = s(600);
                button.Location = new Point(-s(102), area.Top + s(280));
                Rectangle side = popup();
                check("矮屏选色框移至按钮左边 " + dpi + " DPI", area.Contains(side)
                    && side.Right == button.Left - gap, side.ToString());
            }
        }

        private static void SettingsSmallScreen(Action<string, bool, string> check)
        {
            // 模拟小屏、副屏负坐标以及仅默认外边距放不下的工作区。
            float scale;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            bool fits = true, reachable = true, readable = true;
            string alignmentError = "";
            foreach (Size size in new[] { new Size(640, 336), new Size(640, 400), new Size(735, 540), new Size(1366, 720) })
            {
                int w = (int)Math.Round(size.Width * scale), h = (int)Math.Round(size.Height * scale);
                var area = new Rectangle(-w, -60, w, h);
                for (int page = 0; page <= SettingsForm.AboutPage; page++)
                using (var form = new SettingsForm(null, page, area))
                {
                    fits &= area.Contains(form.Bounds) && form.ClientRectangle.Contains(Read<Rectangle>(form, "_closeRect"));
                    var content = Read<Panel>(form, "_content");
                    foreach (Control control in content.Controls)
                    {
                        fits &= control.Left >= 0 && control.Right <= content.Width - SystemInformation.VerticalScrollBarWidth;
                        // 组合行的子控件共用中心线。独立滚动的更新日志按段落从顶部排版。
                        var group = control as Panel;
                        if (group != null && !group.AutoScroll && alignmentError.Length == 0)
                        {
                            string issue = GroupAlignmentError(group);
                            if (issue.Length > 0) alignmentError = page + " " + size + " " + issue;
                        }
                    }
                    if (page == SettingsForm.AppearancePage)
                    {
                        var palette = Read<Button[]>(form, "_swatchBtns")[0].Parent;
                        foreach (Control button in palette.Controls) fits &= palette.ClientRectangle.Contains(button.Bounds);
                    }
                    if (page == SettingsForm.DesktopPage)
                    {
                        var status = Read<Label>(form, "_keyStatus");
                        readable &= TextRenderer.MeasureText("两个快捷键不能相同", status.Font).Width <= status.Width;
                    }
                    if (page != SettingsForm.AppearancePage) continue;
                    var nav = Read<Panel>(form, "_nav");
                    var footer = nav.Controls[0];
                    var rect = form.GetType().GetMethod("NavRect", PrivateInstance);
                    var hit = form.GetType().GetMethod("NavHit", PrivateInstance);
                    int bottom = 0;
                    for (int i = 0; i <= SettingsForm.AboutPage; i++)
                    {
                        var item = (Rectangle)rect.Invoke(form, new object[] { i });
                        var center = new Point(item.Left + item.Width / 2, item.Top + item.Height / 2);
                        reachable &= item.Top >= bottom && nav.ClientRectangle.Contains(item)
                            && (int)hit.Invoke(form, new object[] { center }) == i;
                        bottom = item.Bottom;
                    }
                    reachable &= bottom < footer.Top && nav.ClientRectangle.Contains(footer.Bounds);
                }
            }
            check("小屏和负坐标工作区完整显示设置窗口和关闭按钮", fits, "");
            check("设置导航缩短后六个入口仍可点击且不遮挡版本号", reachable, "");
            check("窄屏完整显示桌面快捷键冲突提示", readable, "");
            check("六个设置页的组合控件随窗口宽度变化仍垂直居中", alignmentError.Length == 0, alignmentError);
        }

        private static string GroupAlignmentError(Control group)
        {
            foreach (Control part in group.Controls)
                if (Math.Abs(part.Top + part.Height / 2 - group.Height / 2) > 1
                    || !group.ClientRectangle.Contains(part.Bounds))
                    return part.GetType().Name + " " + part.Text + " " + part.Bounds + " in " + group.ClientSize;
            return "";
        }

        private static bool CenteredLabel(Control field, string title)
        {
            foreach (Control c in field.Parent.Controls)
                if (c is Label && c.Text == title)
                    return Math.Abs(c.Top + c.Height / 2 - field.Top - field.Height / 2) <= 1;
            return false;
        }

        private static void SettingsFontPreviews(Action<string, bool, string> check)
        {
            using (var clock = new TaskbarTimeDialog(null))
            using (var calendar = new SettingsForm(null, SettingsForm.AppearancePage))
            {
                ComboBox clockSize = Read<ComboBox>(clock, "_cboClockFontSize");
                ComboBox template = Read<ComboBox>(clock, "_template");
                check("任务栏时间的模板、字号和显示选项与标题对齐",
                    template.Left == clockSize.Left && template.Right == clockSize.Right
                    && CenteredLabel(template, "时钟模板") && CenteredLabel(clockSize, "字号")
                    && CenteredLabel(Read<CheckBox>(clock, "_cbSeconds"), "显示"), "");
                int savedClockSize = Settings.ClockFontSize;
                var widthEditor = Read<ClockPixelEditor>(clock, "_contentWidth");
                var widthInput = Read<TextBox>(widthEditor, "_input");
                bool pendingWidth = widthInput.Text == "—" && widthEditor.Value == 0;
                widthEditor.ShowAutomatic(157);
                check("任务栏自动宽度等待实测，不把实测值写成手动配置",
                    pendingWidth && widthInput.Text == "157 px" && widthEditor.Value == 0, widthInput.Text);
                bool savedSeconds = Settings.ShowSeconds, savedWeekday = Settings.ShowWeekday, savedDateLine = Settings.ShowDateLine;
                string savedFormat = Settings.CustomTimeFormat;
                bool loadsClockSize = clockSize.SelectedIndex == savedClockSize;
                int previewCount = 0;
                foreach (Control control in clockSize.Parent.Controls)
                    if (control.AccessibleName == "任务栏时钟预览") previewCount++;
                try
                {
                    clockSize.SelectedIndex = (savedClockSize + 1) % 3;
                    check("任务栏时间弹窗使用一个预览框，切换三档字号立即应用",
                        previewCount == 1 && loadsClockSize && clockSize.Items.Count == 3
                        && Settings.ClockFontSize == clockSize.SelectedIndex, "");

                    CheckBox seconds = Read<CheckBox>(clock, "_cbSeconds");
                    CheckBox weekday = Read<CheckBox>(clock, "_cbWeekday");
                    CheckBox dateLine = Read<CheckBox>(clock, "_cbDateLine");
                    TextBox format = Read<TextBox>(clock, "_tbFormat");
                    TextBox dateFormat = Read<TextBox>(clock, "_tbDate");
                    check("任务栏两行格式输入框用满圆角容器内宽",
                        FillsTextBox(format) && FillsTextBox(dateFormat), "");
                    seconds.Checked = !savedSeconds;
                    weekday.Checked = !savedWeekday;
                    dateLine.Checked = !savedDateLine;
                    format.Text = "HH:mm";
                    check("任务栏时间弹窗整合显示选项与自定义格式并即时应用",
                        Settings.ShowSeconds == seconds.Checked && Settings.ShowWeekday == weekday.Checked
                        && Settings.ShowDateLine == dateLine.Checked && Settings.CustomTimeFormat == "HH:mm", "");

                    RoundButton[] quickFormats = Read<RoundButton[]>(clock, "_formatButtons");
                    typeof(Control).GetMethod("OnClick", PrivateInstance).Invoke(quickFormats[2], new object[] { EventArgs.Empty });
                    check("快捷时间格式点击后立即生效并显示选中态",
                        Settings.CustomTimeFormat == "HH:mm:ss" && format.Text == "HH:mm:ss"
                        && quickFormats[2].Primary && !quickFormats[1].Primary, "");
                }
                finally
                {
                    Settings.ClockFontSize = savedClockSize;
                    Settings.ShowSeconds = savedSeconds;
                    Settings.ShowWeekday = savedWeekday;
                    Settings.ShowDateLine = savedDateLine;
                    Settings.CustomTimeFormat = savedFormat;
                    Settings.Save();
                }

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
                    int heading = Read<int>(preview, "_monthLabelH");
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

        private static void TaskbarFormatRollback(Action<string, bool, string> check)
        {
            bool savedCompact = Settings.CompactClock;
            string savedTime = Settings.CompactTime, savedDate = Settings.CompactDate;
            string savedCustomTime = Settings.CustomTimeFormat, savedTop = Settings.CustomClockTop, savedBottom = Settings.CustomClockBottom;
            try
            {
                Settings.CompactClock = true;
                Settings.CompactTime = "HH:mm:ss {星期}";
                Settings.CompactDate = "yyyy/MM/dd";
                Settings.CustomTimeFormat = "";
                Settings.CustomClockTop = Settings.CustomClockBottom = "";
                using (var dialog = new TaskbarTimeDialog(null))
                {
                    TextBox format = Read<TextBox>(dialog, "_tbFormat");
                    TextBox dateFormat = Read<TextBox>(dialog, "_tbDate");
                    RoundButton done = Read<RoundButton>(dialog, "_done");
                    format.Text = "HH:";
                    bool prefixSaved = Settings.CompactTime == "HH:";
                    format.Text = "HH:{bad}";
                    check("自定义格式无效时回滚到编辑前的完整格式而不是合法中间前缀",
                        prefixSaved && Read<bool>(dialog, "_invalid") && !done.Enabled
                        && Settings.CompactTime == "HH:mm:ss {星期}" && Settings.CompactDate == "yyyy/MM/dd"
                        && Settings.CustomClockTop == "" && Settings.CustomClockBottom == ""
                        && format.Text == "HH:{bad}", Settings.CompactTime);
                    format.Text = "HH:mm:ss {星期}";
                    dateFormat.Text = "M/d";
                    bool datePrefixSaved = Settings.CompactDate == "M/d";
                    dateFormat.Text = "M/d {周";
                    check("第二行格式无效时也回滚到编辑前的完整日期格式",
                        datePrefixSaved && Settings.CompactDate == "yyyy/MM/dd"
                        && Settings.CompactTime == "HH:mm:ss {星期}" && format.Text == "HH:mm:ss {星期}",
                        Settings.CompactDate);
                    dateFormat.Text = "yyyy/MM/dd";
                    format.Text = "HH:mm";
                    check("格式改正为有效后继续即时应用并恢复完成按钮",
                        !Read<bool>(dialog, "_invalid") && done.Enabled
                        && Settings.CompactTime == "HH:mm" && Settings.CompactDate == "yyyy/MM/dd", Settings.CompactTime);
                }
            }
            finally
            {
                Settings.CompactClock = savedCompact;
                Settings.CompactTime = savedTime;
                Settings.CompactDate = savedDate;
                Settings.CustomTimeFormat = savedCustomTime;
                Settings.CustomClockTop = savedTop;
                Settings.CustomClockBottom = savedBottom;
                Settings.Save();
            }
        }

        private static void SecondTimezoneSetting(Action<string, bool, string> check)
        {
            bool savedVisible = Settings.ShowSecondClock, savedMainFollow = Settings.MainTzFollowSystem;
            string savedId = Settings.SecondTzId, savedLabel = Settings.SecondTzLabel, savedMainId = Settings.MainTzId;
            try
            {
                Settings.ShowSecondClock = false;
                Settings.MainTzFollowSystem = false;
                Settings.MainTzId = "China Standard Time";
                Settings.SecondTzId = "GMT Standard Time";
                Settings.SecondTzLabel = "伦敦";
                using (var form = new SettingsForm(null, SettingsForm.ClockPage))
                {
                    ComboBox main = Read<ComboBox>(form, "_cboMainTz");
                    ComboBox second = Read<ComboBox>(form, "_cboTz");
                    bool singleChoice = main.Items.Count == 13 && main.GetItemText(main.Items[0]) == "跟随系统"
                        && main.SelectedIndex == 1 && second.Items.Count == 12
                        && second.GetItemText(second.Items[0]) == "不显示" && second.SelectedIndex == 0;
                    main.SelectedIndex = 0;
                    bool mainFollows = Settings.MainTzFollowSystem && Settings.MainTzId == "China Standard Time";
                    main.SelectedIndex = 1;
                    bool mainFixed = !Settings.MainTzFollowSystem;
                    second.SelectedIndex = 1;
                    bool enabled = Settings.ShowSecondClock && Settings.SecondTzId == "UTC"
                        && Settings.SecondTzLabel == "协调世界时";
                    second.SelectedIndex = 0;
                    check("主时区和第二时区均用单个下拉完成切换与关闭",
                        singleChoice && mainFollows && mainFixed && enabled && !Settings.ShowSecondClock, "");
                }
            }
            finally
            {
                Settings.ShowSecondClock = savedVisible;
                Settings.MainTzFollowSystem = savedMainFollow;
                Settings.MainTzId = savedMainId;
                Settings.SecondTzId = savedId;
                Settings.SecondTzLabel = savedLabel;
                Settings.Save();
            }
        }

        private static void SettingsTextSpacing(Action<string, bool, string> check)
        {
            using (var form = new CompanionDialog(null))
            {
                Panel content = Base<Panel>(form, "Content");
                Label title = null;
                Panel buttons = null;
                foreach (Control control in content.Controls)
                {
                    Label label = control as Label;
                    if (label != null && label.Text == "自定义形象") title = label;
                    Panel panel = control as Panel;
                    if (panel == null || panel.Controls.Count != 2) continue;
                    if (panel.Controls[0] is RoundButton && panel.Controls[1] is RoundButton) buttons = panel;
                }
                check("单行设置名称与按钮组垂直居中，省去重复说明",
                    title != null && buttons != null && title.Right + 8 <= buttons.Left && GroupAlignmentError(buttons) == ""
                    && Math.Abs(title.Top + title.Height / 2 - buttons.Top - buttons.Height / 2) <= 1
                    && !HasRow(content, "替换人物图片与动作"), "");
            }
            using (var dav = new CalDavForm())
            {
                var address = Read<TextBox>(dav, "_endpoint").Parent;
                check("CalDAV 的字段标题、输入框、操作按钮和下拉框对齐",
                    address.Left == Read<RoundButton>(dav, "_test").Left
                    && CenteredLabel(address, "服务器地址") && CenteredLabel(Read<TextBox>(dav, "_account").Parent, "账号")
                    && CenteredLabel(Read<TextBox>(dav, "_password").Parent, "密码")
                    && CenteredLabel(Read<ComboBox>(dav, "_subscription"), "只读订阅")
                    && CenteredLabel(Read<ComboBox>(dav, "_writer"), "双向同步"), "");
            }
            using (var clock = new SettingsForm(null, SettingsForm.ClockPage))
            {
                Panel rows = Read<Panel>(clock, "_content");
                var names = new List<string>();
                foreach (Control control in rows.Controls)
                    if (control is SettingsHelp && control.TabStop && !string.IsNullOrEmpty(control.AccessibleDescription))
                        names.Add(control.AccessibleName);
                check("时钟页只在主时区、本地时间和下一项日程提供可聚焦的帮助",
                    names.Count == 3 && names.Contains("主时区说明") && names.Contains("显示本地时间说明")
                    && names.Contains("下一项日程说明") && !HasRow(rows, "单击后的操作")
                    && !string.IsNullOrEmpty(Read<Label>(clock, "_lblTaskbarTime").Text), "");
            }
        }

        private static void SettingsThemeSwitch(Action<string, bool, string> check)
        {
            int saved = Settings.ThemeMode;
            string savedAccent = Settings.Accent;
            try
            {
                Settings.ThemeMode = 1;
                using (var form = new SettingsForm(null, 0))
                {
                    var nav = Read<Panel>(form, "_nav");
                    int fontCount = Read<List<Font>>(form, "_fonts").Count;
                    bool matched = true;
                    foreach (string radio in new[] { "_rbDark", "_rbLight" })
                    {
                        Read<RadioButton>(form, radio).Checked = true;
                        var p = Read<PanelPalette>(form, "P");
                        matched &= p.Dark == (radio == "_rbDark") && nav.BackColor == p.Back &&
                            nav.Controls[0].ForeColor == p.Sub && Read<Panel>(form, "_content").BackColor == p.Back;
                    }
                    check("设置切换深浅色时导航、内容和版本文字同步换色", matched, "");
                    check("切换主题复用设置窗口字体", Read<List<Font>>(form, "_fonts").Count == fontCount, "");
                    Settings.Accent = "#0F8A8A";
                    form.GetType().GetMethod("Retheme", PrivateInstance).Invoke(form, null);
                    Read<RadioButton>(form, "_rbDark").Checked = true;
                    check("还原配置后切换主题保留刚载入的强调色", Settings.Accent == "#0F8A8A", "");
                    var keys = form.GetType().GetMethod("ProcessCmdKey", PrivateInstance);
                    keys.Invoke(form, new object[] { new Message(), Keys.Control | Keys.Shift | Keys.Tab });
                    bool last = Read<int>(form, "_page") == SettingsForm.AboutPage;
                    keys.Invoke(form, new object[] { new Message(), Keys.Control | Keys.Tab });
                    check("Ctrl+Tab 与 Ctrl+Shift+Tab 在设置首尾页循环切换",
                        last && Read<int>(form, "_page") == SettingsForm.AppearancePage
                        && Read<List<Font>>(form, "_fonts").Count == fontCount, "");
                }
                check("亮橙与浅色按钮使用黑字，深色按钮使用白字",
                    PanelPalette.ContrastText(ColorTranslator.FromHtml(Settings.DefaultAccent)) == Color.Black
                    && PanelPalette.ContrastText(Color.White) == Color.Black && PanelPalette.ContrastText(Color.Navy) == Color.White, "");
            }
            finally { Settings.ThemeMode = saved; Settings.Accent = savedAccent; Settings.Save(); }
        }

        private static void SettingsColors(Action<string, bool, string> check)
        {
            int mode = Settings.ThemeMode;
            string accent = Settings.Accent;
            try
            {
                bool readable = true, brand = true, custom = true;
                foreach (int theme in new[] { 1, 2 })
                foreach (string color in new[] { Settings.DefaultAccent, "#FFFFFF", "#000000", "#4472C4", "#FFFF00" })
                {
                    Settings.ThemeMode = theme;
                    Settings.Accent = color;
                    var p = PanelPalette.ForSettings();
                    foreach (Color ink in new[] { p.Text, p.Sub, p.Link, p.Red, p.Warning })
                        readable &= PanelPalette.Contrast(ink, p.Back) >= 4.5;
                    readable &= PanelPalette.Contrast(p.Link, p.SelBg) >= 4.5;
                    foreach (Color fill in new[] { p.ActionFill, p.ActionHover, p.ActionPressed })
                    {
                        Color ink = PanelPalette.ButtonInk(fill);
                        readable &= PanelPalette.Contrast(ink, fill) >= 4.5;
                        if (color == Settings.DefaultAccent) brand &= ink == Color.White;
                    }
                    if (color == Settings.DefaultAccent)
                        brand &= p.Accent.ToArgb() == ColorTranslator.FromHtml(color).ToArgb() &&
                            p.ActionFill.ToArgb() == ColorTranslator.FromHtml(p.Dark ? "#C83F0B" : "#D0430D").ToArgb();
                    else custom &= p.ActionFill.ToArgb() == ColorTranslator.FromHtml(color).ToArgb();
                }
                check("深浅主题和自选强调色下设置文字与按钮对比度至少为 4.5", readable, "");
                check("深浅主题使用暖橙实底和白字，保留亮橙强调色", brand, "");
                check("自选强调色保留原色", custom, "");
            }
            finally { Settings.ThemeMode = mode; Settings.Accent = accent; }
        }

        // 正常切页时 CheckBox 会拿到其他控件用过的缓冲区，空白位图无法复现残字。
        private static void SettingsCheckRepaint(Action<string, bool, string> check)
        {
            var paint = typeof(SettingsCheck).GetMethod("OnPaint", PrivateInstance);
            bool clean = true;
            foreach (bool toggle in new[] { true, false })
            using (var box = new SettingsCheck(PanelPalette.ForSettings(), n => n, toggle))
            using (var image = new Bitmap(160, 26))
            using (var graphics = Graphics.FromImage(image))
            {
                box.Size = image.Size;
                box.BackColor = Color.White;
                foreach (bool on in new[] { true, false })
                {
                    box.Checked = on;
                    box.Text = on ? "每日自动更新" : "";
                    graphics.Clear(Color.Magenta);
                    using (var args = new PaintEventArgs(graphics, box.ClientRectangle))
                        paint.Invoke(box, new object[] { args });
                    clean &= image.GetPixel(0, 0).ToArgb() == box.BackColor.ToArgb()
                        && image.GetPixel(145, 13).ToArgb() == box.BackColor.ToArgb();
                }
            }
            check("设置开关和复选框在复用的绘图缓冲区上不残留旧文字", clean, "");
        }

        private static void SubscriptionRows(Action<string, bool, string> check)
        {
            var sources = (List<IcsSource>)typeof(IcsSubscriptions).GetField("Sources",
                BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            var saved = sources.ToArray();
            try
            {
                sources.Clear();
                var first = new IcsSource("", null, "测试日历", 0) {
                    UpdatedUtc = DateTime.UtcNow,
                    View = new IcsView("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:one\r\n" +
                        "DTSTART;VALUE=DATE:20261229\r\nSUMMARY:测试\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n",
                        TimeZoneInfo.Utc, new DateTime(2026, 12, 29))
                };
                sources.Add(first);
                using (var list = new IcsForm(null))
                {
                    var panel = Read<Panel>(list, "_list");
                    var refresh = Read<RoundButton>(list, "_refresh");
                    var p = PanelPalette.ForSettings();
                    bool muted = false, view = false, menu = false;
                    foreach (Control c in panel.Controls[0].Controls)
                    {
                        if (c is Label && c.Text.Contains("1 条日程")) muted = c.ForeColor == p.Sub;
                        var b = c as RoundButton;
                        if (b == null || !b.Quiet || !b.TabStop) continue;
                        if (b.Text == "查看日程") view = b.TextC == p.Link;
                        if (b.AccessibleName.Contains("更多操作")) menu = true;
                    }
                    check("单订阅保留日程和更多操作，正常状态不整行染色",
                        muted && view && menu && refresh.Text == "刷新", "");
                    first.Error = "无法连接";
                    sources.Add(new IcsSource("", null, "新日历", 1) { Error = "链接错误" });
                    typeof(IcsForm).GetMethod("Rebuild", PrivateInstance).Invoke(list, null);
                    bool cached = false, missing = false;
                    foreach (Control c in panel.Controls[0].Controls)
                        if (c.Text.Contains("仍显示上次的日程")) cached = c.ForeColor == p.Warning;
                    foreach (Control c in panel.Controls[1].Controls)
                        if (c.Text == "链接错误") missing = c.ForeColor == p.Red;
                    check("多订阅区分旧日程可用与首次读取失败", cached && missing && refresh.Text == "全部刷新", "");
                }
            }
            finally { sources.Clear(); sources.AddRange(saved); }
        }

        private static void SettingsControlConsistency(Action<string, bool, string> check)
        {
            using (var clockPage = new SettingsForm(null, SettingsForm.ClockPage))
            using (var agendaPage = new SettingsForm(null, SettingsForm.AgendaPage))
            using (var quota = new QuotaDialog(null))
            {
                ComboBox left = Read<ComboBox>(clockPage, "_cboClickL");
                ComboBox middle = Read<ComboBox>(clockPage, "_cboClickM");
                ComboBox advance = Read<ComboBox>(agendaPage, "_cboAdv");
                check("鼠标动作和提醒提前的下拉框保持等宽",
                    left.Width == middle.Width && middle.Width == advance.Width, "");
                Control group = left.Parent;
                bool aligned = middle.Parent == group && left.Right < middle.Left && middle.Right == group.Width;
                int captions = 0;
                foreach (Control part in group.Controls)
                {
                    if (part is Label) captions++;
                    aligned &= part.Top + part.Height / 2 == group.Height / 2;
                }
                check("点击时钟的左键、中键和下拉框共用同一条中心线",
                    aligned && captions == 2 && group.Right == Read<ComboBox>(clockPage, "_cboMainTz").Right, "");
                int available = left.Width - (int)Math.Round(32 * Read<float>(clockPage, "_s")) - 4;
                bool fits = true;
                foreach (string action in left.Items)
                    fits &= TextRenderer.MeasureText(action, left.Font).Width <= available;
                check("点击时钟的动作名称在收起的下拉框内完整可见", fits, "");

                RoundNumericUpDown threshold = Read<NumericUpDown>(quota, "_numQuotaWarning") as RoundNumericUpDown;
                RoundButton[] colors = Read<RoundButton[]>(quota, "_quotaColorButtons");
                bool rounded = threshold != null && colors.Length == 3;
                foreach (RoundButton button in colors)
                    if (button == null || !button.Primary) rounded = false;
                check("订阅阈值输入框和三种状态配色按钮使用统一圆角控件", rounded, "");
                check("额度配色和刷新按钮与标题对齐", GroupAlignmentError(colors[0].Parent) == ""
                    && CenteredLabel(colors[0].Parent, "能量条配色")
                    && CenteredLabel(Read<RoundButton>(quota, "_quotaRefreshButton"), "额度数据"), "");

                // 提醒历史在「日程与提醒」页：只按用户的选择启用，并能关掉。
                var history = Read<CheckBox>(agendaPage, "_cbReminderHistory");
                bool historySaved = Settings.ReminderHistoryEnabled;
                history.Checked = !historySaved;
                bool historyApplied = Settings.ReminderHistoryEnabled == !historySaved;
                history.Checked = historySaved;
                check("提醒历史仅按设置页选择启用并可关闭",
                    historyApplied && Settings.ReminderHistoryEnabled == historySaved, "");
            }

            // H1：列表外的提前量（如 7 分钟）原值保留、下拉如实显示，改同页其他设置不写回。
            int savedAdv = Settings.RemindAdvanceMinutes;
            bool savedFetch = Settings.AutoFetchHolidays;
            try
            {
                Settings.RemindAdvanceMinutes = 7;
                using (var form = new SettingsForm(null, SettingsForm.AgendaPage))
                {
                    ComboBox adv = Read<ComboBox>(form, "_cboAdv");
                    bool truthy = adv.SelectedItem as string == "7 分钟" && adv.Items.Count == 8;
                    Read<CheckBox>(form, "_cbAutoFetch").Checked = !savedFetch;
                    bool untouched = Settings.RemindAdvanceMinutes == 7;
                    Read<CheckBox>(form, "_cbAutoFetch").Checked = savedFetch;
                    int plain = adv.Items.IndexOf("5 分钟");
                    adv.SelectedIndex = plain;
                    bool rechosen = plain >= 0 && Settings.RemindAdvanceMinutes == 5;
                    check("H1 列表外提前量原值保留且如实显示，改其他设置不写回", truthy && untouched && rechosen,
                        adv.SelectedItem as string);
                }
            }
            finally
            {
                Settings.RemindAdvanceMinutes = savedAdv;
                Settings.AutoFetchHolidays = savedFetch;
                Settings.Save();
            }

            // H6：主题模式越界读入归一到 0（跟随系统），外观页单选不再全部落空。
            int savedTheme = Settings.ThemeMode;
            try
            {
                Settings.ApplyLine("ThemeMode", "2");
                bool dark = Settings.ThemeMode == 2;
                Settings.ApplyLine("ThemeMode", "9");
                bool high = Settings.ThemeMode == 0;
                Settings.ApplyLine("ThemeMode", "-1");
                bool negative = Settings.ThemeMode == 0;
                Settings.ApplyLine("ThemeMode", "5");
                using (var look = new SettingsForm(null, SettingsForm.AppearancePage))
                    check("H6 主题模式越界读入回退跟随系统且单选如实选中",
                        dark && high && negative && Read<RadioButton>(look, "_rbFollow").Checked,
                        Settings.ThemeMode.ToString());
            }
            finally { Settings.ThemeMode = savedTheme; }
        }

        // 导航六页：每页一屏放得下；低频设置各归其位，桌面页的显示开关即时保存。
        private static void SettingsPages(Action<string, bool, string> check)
        {
            bool companionSaved = Settings.CompanionEnabled, quotaSaved = Settings.QuotaEnabled;
            try
            {
                Settings.CompanionEnabled = false;
                Settings.QuotaEnabled = false;
                string[] items = (string[])typeof(SettingsForm).GetField("NavItems", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                for (int page = 0; page <= SettingsForm.AboutPage; page++)
                {
                    using (var form = new SettingsForm(null, page))
                    {
                        Panel content = Read<Panel>(form, "_content");
                        check("「" + items[page] + "」页一屏放得下，不用滚动",
                            (int)Read<object>(form, "_page") == page && items.Length == SettingsForm.AboutPage + 1
                            && content.DisplayRectangle.Height <= content.ClientSize.Height && !content.VerticalScroll.Visible, "");
                    }
                }

                using (var form = new SettingsForm(null, SettingsForm.AboutPage))
                {
                    var nav = Read<Panel>(form, "_nav");
                    var rect = typeof(SettingsForm).GetMethod("NavRect", PrivateInstance);
                    var click = typeof(Control).GetMethod("OnMouseClick", PrivateInstance);
                    var keys = typeof(SettingsForm).GetMethod("ProcessCmdKey", PrivateInstance);
                    // 侧栏第三项是桌面，已有 --settings:N 入口仍使用原页号。
                    int[] pages = { 0, 1, 4, 2, 3, 5 };
                    bool clicks = true, cycling = true;
                    for (int row = 0; row < pages.Length; row++)
                    {
                        var r = (Rectangle)rect.Invoke(form, new object[] { row });
                        var mouse = new MouseEventArgs(MouseButtons.Left, 1, r.Left + r.Width / 2, r.Top + r.Height / 2, 0);
                        click.Invoke(nav, new object[] { mouse });
                        clicks &= Read<int>(form, "_page") == pages[row]
                            && HasRow(Read<Panel>(form, "_content"), pages[row] == SettingsForm.DesktopPage ? "桌面显示" : items[pages[row]]);
                        keys.Invoke(form, new object[] { new Message(), Keys.Control | Keys.Tab });
                        cycling &= Read<int>(form, "_page") == pages[(row + 1) % pages.Length];
                        keys.Invoke(form, new object[] { new Message(), Keys.Control | Keys.Shift | Keys.Tab });
                        cycling &= Read<int>(form, "_page") == pages[row];
                    }
                    check("设置侧栏第三项为桌面，六处点击与原有直达页号一致", clicks, "");
                    check("设置快捷键按侧栏顺序双向切换", cycling, "");
                }

                using (var form = new SettingsForm(null, SettingsForm.DesktopPage))
                {
                    CheckBox[] show = Read<CheckBox[]>(form, "_widgetChecks");
                    RoundButton[] adjust = Read<RoundButton[]>(form, "_widgetAdjust");
                    CheckBox companion = Read<CheckBox>(form, "_cbCompanion"), quota = Read<CheckBox>(form, "_cbQuota");
                    companion.Checked = true;
                    quota.Checked = true;
                    check("桌面页的显示开关样式一致，勾选桌面伙伴和订阅额度即时保存",
                        show.Length == 3 && adjust.Length == 3 && companion.Text == show[0].Text && quota.Text == show[0].Text
                        && Settings.CompanionEnabled && Settings.QuotaEnabled, "");
                    check("「显示日程标题」不再放在桌面页，由各组件自己的弹窗负责",
                        !HasRow(Read<Panel>(form, "_content"), "显示日程标题"), "");
                }

                // 「显示日程标题」跟着单张卡走：今日小卡和常驻月历各有开关，倒数日不需要。
                bool todayTitles = Settings.Widgets.TodayTitles, monthTitles = Settings.Widgets.MonthTitles;
                WidgetStyle todayStyle = Settings.Widgets.Styles[0].Copy(), monthStyle = Settings.Widgets.Styles[2].Copy();
                try
                {
                    using (var countdown = new WidgetStyleDialog(WidgetKind.Countdown))
                        check("倒数日的设置里没有日程标题开关", Read<CheckBox>(countdown, "_titles") == null, "");
                    foreach (WidgetKind kind in new[] { WidgetKind.Today, WidgetKind.Month })
                    {
                        bool own = kind == WidgetKind.Today ? Settings.Widgets.TodayTitles : Settings.Widgets.MonthTitles;
                        bool other = kind == WidgetKind.Today ? Settings.Widgets.MonthTitles : Settings.Widgets.TodayTitles;
                        using (var dialog = new WidgetStyleDialog(kind))
                        {
                            Read<CheckBox>(dialog, "_titles").Checked = !own;
                            dialog.Commit();
                        }
                        bool ownNow = kind == WidgetKind.Today ? Settings.Widgets.TodayTitles : Settings.Widgets.MonthTitles;
                        bool otherNow = kind == WidgetKind.Today ? Settings.Widgets.MonthTitles : Settings.Widgets.TodayTitles;
                        check(DesktopWidgetForm.Names[(int)kind] + "的日程标题开关只作用于这一张卡", ownNow == !own && otherNow == other, "");
                    }
                }
                finally
                {
                    // Commit 会把这张卡标成单独设置，样式和标题都还原，不影响后面的检查。
                    Settings.Widgets.Styles[0] = todayStyle;
                    Settings.Widgets.Styles[2] = monthStyle;
                    Settings.Widgets.TodayTitles = todayTitles;
                    Settings.Widgets.MonthTitles = monthTitles;
                    Settings.Save();
                }

                using (var companion = new CompanionDialog(null))
                using (var quota = new QuotaDialog(null))
                    check("桌面伙伴和订阅额度的设置各自在弹窗里",
                        Read<ComboBox>(companion, "_cboCompanionActivity").Items.Count == 3
                        && Read<RoundButton[]>(quota, "_quotaColorButtons").Length == 3, "");

                // 各页的行各归其位。
                using (var clock = new SettingsForm(null, SettingsForm.ClockPage))
                using (var agenda = new SettingsForm(null, SettingsForm.AgendaPage))
                using (var sync = new SettingsForm(null, SettingsForm.SyncPage))
                using (var about = new SettingsForm(null, SettingsForm.AboutPage))
                {
                    Panel clockRows = Read<Panel>(clock, "_content"), agendaRows = Read<Panel>(agenda, "_content");
                    Panel syncRows = Read<Panel>(sync, "_content"), aboutRows = Read<Panel>(about, "_content");
                    check("系统时间设置的入口并在时钟页「显示本地时间」一行",
                        HasRow(clockRows, "显示本地时间") && HasRow(clockRows, "任务栏时间")
                        && !HasRow(clockRows, "系统时间设置") && HasButton(clockRows, "系统时间设置"), "");
                    check("日程与提醒页留提醒、日程和假日，同步入口去了备份与同步页",
                        HasRow(agendaRows, "保存提醒历史") && HasRow(agendaRows, "提前提醒") && HasRow(agendaRows, "本地日程")
                        && HasRow(agendaRows, "节假日标记") && HasRow(agendaRows, "假日数据") && !HasRow(agendaRows, "飞书同步")
                        && HasRow(syncRows, "日历订阅（ICS）") && HasRow(syncRows, "飞书同步") && HasRow(syncRows, "CalDAV · iCloud")
                        && HasRow(syncRows, "导出配置") && HasRow(syncRows, "导入配置") && HasRow(syncRows, "MCP 接入（本地 AI）")
                        && HasButton(syncRows, "预览提示词") && RowCount(syncRows) == 6, "");
                    check("关于页只留官网、重置和开机自启，其余入口去掉",
                        HasRow(aboutRows, "当前版本") && HasRow(aboutRows, "自动检查更新") && HasRow(aboutRows, "开机自启")
                        && HasRow(aboutRows, "官网") && HasRow(aboutRows, "重置") && !HasRow(aboutRows, "发布页")
                        && !HasRow(aboutRows, "使用指南") && !HasRow(aboutRows, "问题反馈") && !HasRow(aboutRows, "诊断信息")
                        && Read<Panel>(about, "_nav").Controls.Count == 1 && Read<Panel>(about, "_nav").Controls[0] is Label, "");
                }

                // 重置弹窗：勾哪项重置哪项；「全部设置」包含三个位置。
                using (var reset = new ResetDialog(null, null))
                {
                    RoundButton button = Read<RoundButton>(reset, "_reset");
                    CheckBox clockPosition = Read<CheckBox>(reset, "_clockPosition");
                    CheckBox widgetPositions = Read<CheckBox>(reset, "_widgetPositions");
                    CheckBox overlayPosition = Read<CheckBox>(reset, "_overlayPosition");
                    CheckBox everything = Read<CheckBox>(reset, "_everything");
                    bool anyWidgets = Settings.Widgets.Any;
                    bool idle = !button.Enabled && !clockPosition.Checked && !widgetPositions.Checked && !overlayPosition.Checked
                        && !everything.Checked && widgetPositions.Enabled == anyWidgets;
                    Label title = null;
                    foreach (Control c in clockPosition.Parent.Controls)
                        if (c is Label && c.Text == "任务栏时钟位置") title = (Label)c;
                    var click = typeof(Control).GetMethod("OnMouseClick", PrivateInstance);
                    var left = new MouseEventArgs(MouseButtons.Left, 1, 4, 4, 0);
                    click.Invoke(title, new object[] { left });
                    bool oneItem = button.Enabled;
                    everything.Checked = true;
                    click.Invoke(title, new object[] { left });
                    bool allOn = button.Enabled && clockPosition.Checked && widgetPositions.Checked && overlayPosition.Checked
                        && !clockPosition.Enabled && !widgetPositions.Enabled && !overlayPosition.Enabled;
                    everything.Checked = false;
                    check("重置弹窗按勾选执行，全部设置包含三个位置，取消后还原",
                        idle && oneItem && allOn && button.Enabled && clockPosition.Checked && !overlayPosition.Checked
                        && clockPosition.Enabled && overlayPosition.Enabled && widgetPositions.Enabled == anyWidgets, "");
                }
            }
            finally
            {
                Settings.CompanionEnabled = companionSaved;
                Settings.QuotaEnabled = quotaSaved;
                Settings.Save();
            }
        }

        private static bool HasRow(Panel content, string title)
        {
            foreach (Control c in content.Controls)
                if (c is Label && c.Text == title) return true;
            return false;
        }

        private static bool HasButton(Panel content, string text)
        {
            foreach (Control c in content.Controls)
            {
                RoundButton button = c as RoundButton;
                if (button != null && button.Text == text) return true;
                Panel panel = c as Panel;
                if (panel == null) continue;
                foreach (Control inner in panel.Controls)
                    if (inner is RoundButton && inner.Text == text) return true;
            }
            return false;
        }

        private static int RowCount(Panel content)
        {
            int rows = 0;
            foreach (Control c in content.Controls) if (c is Label && c.Height == 1) rows++;
            return rows;
        }

        private static void HolidayHeaderLayout(Action<string, bool, string> check)
        {
            using (var form = new HolidayOverrideForm())
            {
                Rectangle previous = InvokeRectangle(form, "TopPrev");
                Rectangle title = InvokeRectangle(form, "TopTitle");
                Rectangle next = InvokeRectangle(form, "TopNext");
                check("节假日月份标题在箭头之间居中且互不重叠",
                    previous.Right <= title.Left && title.Right <= next.Left
                    && title.Left + title.Width / 2 == (previous.Right + next.Left) / 2, "");

                check("节假日标题可完整显示双位月份",
                    TextRenderer.MeasureText("2026年12月", Base<Font>(form, "_fHeading")).Width <= title.Width, "");
                DateTime before = Read<DateTime>(form, "_viewMonth");
                form.GetType().GetMethod("TopClick", PrivateInstance).Invoke(form,
                    new object[] { null, new MouseEventArgs(MouseButtons.Left, 1, next.X + 2, next.Y + 2, 0) });
                check("节假日点击下一月立即更新月份状态",
                    Read<DateTime>(form, "_viewMonth") == before.AddMonths(1), "");

                var grid = Read<Panel>(form, "_cal");
                var list = Read<Panel>(form, "_list");
                var edit = Read<RoundButton>(form, "_edit");
                var tip = Read<Label>(form, "_tip");
                var cell = typeof(HolidayOverrideForm).GetMethod("CalCell", PrivateInstance);
                var hit = typeof(HolidayOverrideForm).GetMethod("CellAt", PrivateInstance);
                bool fits = true;
                foreach (DateTime month in new[] { new DateTime(2027, 2, 1), new DateTime(2026, 12, 1), new DateTime(2026, 3, 1) })
                {
                    Write(form, "_viewMonth", month);
                    int start = ((int)month.DayOfWeek + 6) % 7, days = DateTime.DaysInMonth(month.Year, month.Month);
                    for (int i = start; i < start + days; i++)
                    {
                        var r = (Rectangle)cell.Invoke(form, new object[] { i });
                        var center = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
                        fits &= grid.ClientRectangle.Contains(r) && (int)hit.Invoke(form, new object[] { center }) == i;
                        if (i == start + days - 1) fits &= grid.Height - r.Bottom < r.Height / 2;
                    }
                    if (start > 0)
                    {
                        var blank = (Rectangle)cell.Invoke(form, new object[] { 0 });
                        fits &= (int)hit.Invoke(form, new object[] { blank.Location }) == -1;
                    }
                }
                check("四至六周的月份都铺满月历，绘制与点击范围一致，空格不可点", fits, "");

                // 只切换内存快照，不写入用户的节假日文件。
                Action<string> show = delegate(string text)
                {
                    var snapshot = new HolidayOverrides.Snapshot(System.Text.Encoding.UTF8.GetBytes(text));
                    typeof(HolidayOverrideForm).GetMethod("ShowSnapshot", PrivateInstance).Invoke(form, new object[] { snapshot });
                    typeof(HolidayOverrideForm).GetMethod("RebuildList", PrivateInstance).Invoke(form, null);
                };
                show("");
                int compact = form.Height;
                check("没有休班标记时收起汇总，提示与文本编辑按钮共用底栏",
                    list.Height == 0 && edit.Right == grid.Right && tip.Top == edit.Top && tip.Bottom == edit.Bottom
                    && tip.Right < edit.Left && edit.Top > grid.Bottom && edit.Top - grid.Bottom < edit.Height, "");
                string one = "休 2026-12-07\n休 2026-12-08 2026-12-09\n";
                show(one);
                int unit = list.Height;
                show(one + "班 2026-12-10\n休 2026-12-13\n班 2026-12-28\n");
                check("相邻同类标记合并，四段休班只显示三行并保留滚动范围",
                    unit > 0 && Math.Abs(list.Height - 3 * unit) <= 2
                    && list.AutoScrollMinSize.Height > list.Height && list.Top > grid.Bottom && list.Bottom < edit.Top, "");
                show("");
                check("清空休班恢复紧凑高度并移除滚动区域",
                    form.Height == compact && list.AutoScrollMinSize.IsEmpty && list.Height == 0, "");

                bool oldWeeks = Settings.ShowWeekNumbers;
                try
                {
                    Write(form, "_viewMonth", new DateTime(2027, 1, 1));
                    var weekCell = typeof(HolidayOverrideForm).GetMethod("WeekCell", PrivateInstance);
                    Func<int, Rectangle> dayAt = i => (Rectangle)cell.Invoke(form, new object[] { i });
                    Func<int, Rectangle> weekAt = row => (Rectangle)weekCell.Invoke(form, new object[] { row });
                    Func<Rectangle, int> clickAt = r => (int)hit.Invoke(form,
                        new object[] { new Point(r.Left + r.Width / 2, r.Top + r.Height / 2) });
                    Settings.ShowWeekNumbers = false;
                    Rectangle original = dayAt(7);
                    Settings.ShowWeekNumbers = true;
                    bool aligned = true, clicks = true;
                    using (var image = new Bitmap(grid.Width, grid.Height))
                    {
                        grid.DrawToBitmap(image, grid.ClientRectangle);
                        int bg = grid.BackColor.ToArgb();
                        Rectangle first = weekAt(0);
                        var weekTitle = InkBounds(image, new Rectangle(first.Left, 0, first.Width, first.Top), bg);
                        for (int row = 0; row < 5; row++)
                        {
                            int friday = row * 7 + 4; // 跨年首行至末行的周五均在一月内。
                            Rectangle week = weekAt(row), day = dayAt(friday);
                            var number = InkBounds(image, week, bg);
                            var digits = InkBounds(image, day, bg);
                            int tolerance = Math.Max(4, week.Width / 6);
                            aligned &= !weekTitle.IsEmpty && !number.IsEmpty && !digits.IsEmpty
                                && Math.Abs(number.Left + number.Right - weekTitle.Left - weekTitle.Right) <= tolerance
                                && Math.Abs(number.Top + number.Bottom - digits.Top - digits.Bottom) <= tolerance;
                            clicks &= week.Right <= dayAt(row * 7).Left && clickAt(week) == -1 && clickAt(day) == friday;
                        }
                    }
                    check("节假日周数与列标题、公历日期对齐", aligned, "");
                    Settings.ShowWeekNumbers = false;
                    check("节假日周数列不误标日期，关闭后恢复原网格",
                        clicks && weekAt(0).Width == 0 && dayAt(7) == original && clickAt(original) == 7, "");
                }
                finally { Settings.ShowWeekNumbers = oldWeeks; }
            }
        }

        private static Rectangle InvokeRectangle(object target, string method)
        {
            return (Rectangle)target.GetType().GetMethod(method, PrivateInstance).Invoke(target, null);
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

        private static void AgendaEditorPosition(Action<string, bool, string> check)
        {
            var size = new Size(408, 362);
            var screen = new Rectangle(0, 0, 3440, 1392);
            var calendar = new Rectangle(2820, 484, 606, 897);
            var editor = new Rectangle(AgendaEditor.CenterOnCalendar(calendar, size, screen), size);
            check("大字号编辑窗在月历内居中，避开左侧日期详情",
                editor.Location == new Point(2919, 751) && calendar.Contains(editor), editor.ToString());

            var secondary = new Rectangle(-1920, -120, 1920, 1040);
            var left = new Rectangle(-1900, -100, 434, 642);
            var other = AgendaEditor.CenterOnCalendar(left, size, secondary);
            check("负坐标副屏上月历靠左时，编辑窗不占用右侧详情",
                other == new Point(-1887, 40) && left.Contains(new Rectangle(other, size)), other.ToString());

            var small = new Rectangle(0, 0, 480, 400);
            var clipped = new Rectangle(AgendaEditor.CenterOnCalendar(new Rectangle(110, 60, 368, 340), size, small), size);
            check("小屏边缘打开日程时保留工作区边距",
                clipped.Right == small.Right - 4 && clipped.Bottom == small.Bottom - 4 && small.Contains(clipped), clipped.ToString());
        }

        private static bool FillsTextBox(TextBox text)
        {
            return text.Left > 0 && text.Parent.ClientSize.Width == text.Width + 2 * text.Left;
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
                var kind = Read<ComboBox>(form, "_cboKind");
                var dates = Read<Panel>(form, "_dyn");
                var start = Read<DateTimePicker>(form, "_d1");
                var end = Read<DateTimePicker>(form, "_d2");
                var lead = Read<ComboBox>(form, "_lead");
                bool aligned = kind.Left == dates.Left && kind.Right == dates.Right
                    && kind.Left == lead.Left && kind.Right == lead.Right
                    && kind.Left == Read<NumericUpDown>(form, "_nudAdv").Left
                    && kind.Left == Read<CheckBox>(form, "_cbTime").Left
                    && kind.Right == Read<DateTimePicker>(form, "_dTime").Right;
                for (int i = 0; i < kind.Items.Count; i++)
                {
                    kind.SelectedIndex = i;
                    Control left = i == 2 || i == 3 ? (Control)Read<NumericUpDown>(form, i == 2 ? "_nudSM" : "_nudLM") : start;
                    Control right = i == 2 || i == 3 ? (Control)Read<NumericUpDown>(form, i == 2 ? "_nudSD" : "_nudLD") : i == 1 ? end : start;
                    aligned &= left.Left == 0 && right.Right == dates.Width && (left == right || left.Right < right.Left);
                }
                check("各类日程的起止日期、月日与时间都对齐输入栏", aligned, "");
            }

            using (var form = new AgendaEditForm(AgendaStore.ParseLine("2027-01-10|例会"), china))
            {
                Read<TextBox>(form, "_tbText").Text = "10:00 发布版本";
                Label preview = Read<Label>(form, "_preview");
                bool warned = preview.Text.Contains("全天标题不能以时间开头");
                Read<CheckBox>(form, "_cbTime").Checked = true;
                check("编辑窗口预览提示全天标题冲突，明确设置时间后保留完整标题",
                    warned && preview.Text.Contains("2027-01-10|11:20 10:00 发布版本"), preview.Text);
                var input = Read<TextBox>(form, "_tbText");
                check("日程标题占满输入框，长预览支持省略且保留 & 字符",
                    FillsTextBox(input) && preview.AutoEllipsis && !preview.UseMnemonic, "");
                var thread = System.Threading.Thread.CurrentThread;
                var saved = thread.CurrentCulture;
                try
                {
                    var custom = (System.Globalization.CultureInfo)saved.Clone();
                    custom.DateTimeFormat.TimeSeparator = ".";
                    thread.CurrentCulture = custom;
                    input.Text = "R&D 例会";
                    check("非冒号时间分隔符下定时日程可按标准格式保存",
                        preview.Text.Contains("2027-01-10|11:20 R&D 例会"), preview.Text);
                    form.GetType().GetMethod("ProcessCmdKey", PrivateInstance).Invoke(form,
                        new object[] { new Message(), Keys.Control | Keys.Enter });
                    check("Ctrl+Enter 保存日程与预览一致", form.DialogResult == DialogResult.OK
                        && form.Result != null && form.Result.Time == "11:20" && form.Result.Text == input.Text, "");
                }
                finally { thread.CurrentCulture = saved; }
            }
        }

        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        private static T Read<T>(object target, string field)
        {
            return (T)target.GetType().GetField(field, PrivateInstance).GetValue(target);
        }

        // 行式面板声明在弹窗基类 RowDialog 上。
        private static T Base<T>(object target, string field)
        {
            return (T)target.GetType().BaseType.GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);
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
