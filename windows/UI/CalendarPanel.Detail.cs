using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed partial class CalendarPanel
    {
        private Rectangle _btnAlmanac;
        private DateTime _layoutDay;
        private bool _showAlmanac;
        private int _cardScroll = -1, _cardFirst, _cardScrollMax, _cardWheel;

        // 自定义强调色可能很浅，文字稍向前景色靠拢。
        private Color AccentInk { get { return P.ReadableInk(_cAccent, _cSelBg); } }

        private static void DrawLabel(Graphics g, string text, Font font, Rectangle bounds, Color color,
            TextFormatFlags align = TextFormatFlags.Left)
        {
            if (string.IsNullOrEmpty(text) || bounds.Width <= 0 || bounds.Height <= 0) return;
            TextRenderer.DrawText(g, text, font, bounds, color, align | TextFormatFlags.VerticalCenter |
                TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }

        private void DrawRule(Graphics g, int x, int y, int width)
        {
            using (var pen = new Pen(_cBorder)) g.DrawLine(pen, x, y, x + width, y);
        }

        private void ToggleAlmanac()
        {
            _showAlmanac = !_showAlmanac;
            _cardScroll = -1;
            _cardWheel = _cardHot = 0;
            _btnCardEdit = _btnAlmanac = Rectangle.Empty;
            Invalidate(_cardRect);
        }

        // 日程区与黄历详情共用滚轮，滚到边界时不带动右侧翻月。
        private void ScrollCard(int delta)
        {
            _cardWheel += delta;
            int steps = _cardWheel / WheelDeltaPerDetent;
            _cardWheel %= WheelDeltaPerDetent;
            if (steps == 0) return;
            _locatedItem = null;
            _cardScroll = Math.Max(0, Math.Min(_cardScrollMax, _cardFirst - steps));
            Invalidate(_cardRect);
        }

        private void DrawCard(Graphics g)
        {
            GraphicsState state = g.Save();
            try
            {
                g.IntersectClip(_cardRect);
                DateTime utc = DateTime.UtcNow;
                DateTime now = MainClock.ConvertFromUtc(utc), day = _cardDay.Date;
                bool today = day == now.Date;
                var di = CalendarData.Get(day);
                if (_layoutDay != day)
                {
                    _layoutDay = day;
                    _locatedItem = null;
                    _cardScroll = -1;
                    _cardWheel = 0;
                }
                _cardScrollMax = _cardFirst = 0;
                int pad = Scale(18), x = _cardRect.Left + pad, width = _cardRect.Width - pad * 2;
                int right = x + width;
                int btn = Scale(27), gap = Scale(3);
                _btnCardClose = new Rectangle(right - btn + Scale(5), Scale(20), btn, btn);
                _btnCardNext = new Rectangle(_btnCardClose.Left - gap - btn, Scale(20), btn, btn);
                _btnCardPrev = new Rectangle(_btnCardNext.Left - gap - btn, Scale(20), btn, btn);
                DrawGlyphButton(g, _btnCardPrev, "‹", _cardHot == 1);
                DrawGlyphButton(g, _btnCardNext, "›", _cardHot == 2);
                DrawGlyphButton(g, _btnCardClose, "×", _cardHot == 3);

                string title = today ? "今天" : day.ToString("M月d日");
                string subtitle = di.LunarDateText;
                if (!today)
                {
                    string weekday = WeekFull[(int)day.DayOfWeek];
                    string dated = weekday + " · " + subtitle;
                    subtitle = subtitle.Length == 0 ? weekday : TextRenderer.MeasureText(g, dated, _fInfo).Width <= width
                        ? dated : "周" + WeekNames[((int)day.DayOfWeek + 6) % 7] + " · " + subtitle;
                }
                string phase = di.Festival == "春节" ? "春节" : CalendarData.MoonPhase(day);
                if (subtitle.Length > 0 && TextRenderer.MeasureText(g, subtitle + " · " + phase, _fInfo).Width <= width)
                    subtitle += " · " + phase;
                DrawLabel(g, title, _fCardDate, new Rectangle(x, Scale(17), _btnCardPrev.Left - x, Scale(34)), _cText);
                DrawLabel(g, subtitle, _fInfo, new Rectangle(x, _offDate, width, Scale(27)), _cSub);
                DrawRule(g, x, _headerH, width);
                bool compact = Height < Scale(550);
                int footer = ClientSize.Height - Scale(today && !compact ? 101 : 53);
                var body = new Rectangle(x, _headerH, width, footer - _headerH);
                if (_showAlmanac) DrawAlmanacDetails(g, body, day, di, now);
                else DrawDaySummary(g, body, day, di, now, utc);
                DrawProgress(g, x, footer, width, day, now, compact);
            }
            finally { g.Restore(state); }
        }

        private void DrawDaySummary(Graphics g, Rectangle body, DateTime day, CalendarData.DayInfo di, DateTime now, DateTime utc)
        {
            int x = body.X, width = body.Width, right = body.Right;
            bool tight = body.Height < Scale(240);
            int inset = Scale(tight ? 8 : 12), gap = Scale(tight ? 4 : 6);
            int y = body.Top + inset, buttonH = Scale(tight ? 26 : 28);
            var items = AgendaView.Day(day);
            var upcoming = day == now.Date ? AgendaView.FindNext(items, utc, MainClock.Zone) : null;
            int next = upcoming == null ? -1 : items.IndexOf(upcoming.Item);
            // 按钮文案与编辑框实际预填一致：ForEditable 排除重复/农历/跨天/倒数/提前提醒，
            // 只有这类条目的一天打开是空编辑框，应显示「＋ 添加」而不是「编辑」。
            bool editable = AgendaStore.ForEditable(day).Count > 0;
            _btnCardEdit = new Rectangle(right - Scale(64), y, Scale(64), buttonH);
            using (var b = new SolidBrush(_cardHot == 4 ? _cHover : _cSelBg))
                FillRounded(g, b, _btnCardEdit, Scale(7));
            DrawLabel(g, editable ? "编辑" : "＋ 添加", _fInfo, _btnCardEdit, AccentInk, TextFormatFlags.HorizontalCenter);
            DrawCardHeading(g, "日程", x, y, buttonH);

            int rowH = Scale(tight ? 27 : 32), rowTop = y + buttonH + gap;
            // 优先保证添加入口、当日下一项和黄历详情入口。短屏下只显示能完整画下的行。
            int capacity = Math.Max(1, Math.Min(6, (body.Bottom - rowTop - Scale(154)) / rowH));
            int count = Math.Min(items.Count, capacity);
            _cardScrollMax = items.Count - count;
            int located = _locatedItem == null ? -1 : items.FindIndex(i => SameRow(i, _locatedItem));
            if (located >= 0) _cardScroll = Math.Max(0, located - (capacity > 1 ? 1 : 0));
            int autoFirst = next < capacity ? 0 : next - (capacity > 1 ? 1 : 0);
            _cardFirst = Math.Min(_cardScrollMax, _cardScroll < 0 ? autoFirst : _cardScroll);
            string counter = _cardScrollMax > 0 ? (_cardFirst + 1) + (count > 1 ? "–" + (_cardFirst + count) : "") + " / " + items.Count
                : count == 0 ? "" : count + " 项";
            DrawLabel(g, counter, _fSmall, new Rectangle(x + Scale(50), y, width - Scale(118), buttonH), _cSub);

            if (count == 0)
                DrawLabel(g, "暂无日程", _fWeek, new Rectangle(x, rowTop, width, rowH), _cSub);
            for (int k = 0; k < count; k++)
            {
                int index = _cardFirst + k;
                DrawAgendaRow(g, new Rectangle(x, rowTop + k * rowH, width, rowH), items[index], now,
                    index == next ? upcoming.CompactRemaining : null);
            }
            if (_cardScrollMax > 0) DrawCardScroll(g, right, rowTop, rowH * count, count);

            y = rowTop + Math.Max(1, count) * rowH + inset;
            DrawRule(g, x, y, width);
            y += inset;
            DrawCardHeading(g, "黄历", x, y, buttonH);
            _btnAlmanac = new Rectangle(right - Scale(60), y, Scale(60), buttonH);
            if (_cardHot == 5) FillHover(g, _btnAlmanac);
            DrawLabel(g, "详情  ›", _fInfo, _btnAlmanac, AccentInk, TextFormatFlags.Right);
            y += buttonH + gap;

            string officer = Almanac.Officer(di.GanZhiDay, di.GanZhiMonth);
            DrawAdvice(g, body, ref y, "宜", Almanac.Yi(officer), _cGood);
            DrawAdvice(g, body, ref y, "忌", Almanac.Ji(officer), _cRed);
            // 先排日程和宜忌。空间足够时给整首诗留一块独立区域，更多黄历信息仍可在详情滚动查看。
            bool quote = body.Bottom - y >= Scale(158);
            Rectangle facts = body;
            if (quote) facts.Height -= Scale(122);
            string occasion = Occasion(day, di);
            if (occasion != null) DrawFact(g, facts, ref y, "节令", occasion);
            string season = CalendarData.SanFu(day) ?? CalendarData.ShuJiu(day);
            DrawFact(g, facts, ref y, "物候", season ?? CalendarData.Hou(day));
            DrawFact(g, facts, ref y, "冲煞", Almanac.ChongSha(di.GanZhiDay));
            if (quote) DrawQuote(g, new Rectangle(x, y + Scale(12), width, Scale(104)), day);
        }

        private void DrawCardHeading(Graphics g, string label, int x, int y, int height)
        {
            int bar = Scale(14);
            using (var b = new SolidBrush(_cAccent))
                FillRounded(g, b, new Rectangle(x, y + (height - bar) / 2, Scale(3), bar), Scale(1));
            DrawLabel(g, label, _fHeading, new Rectangle(x + Scale(10), y, Scale(38), height), _cText);
        }

        private void DrawAgendaRow(Graphics g, Rectangle row, AgendaItem item, DateTime now, string remaining)
        {
            _pinRows[row] = item;
            Color ink = remaining != null ? AccentInk : AgendaInk(item, now, false);
            bool selected = SameRow(_contextItem ?? _locatedItem, item);
            if (selected || remaining != null)
            {
                var highlight = Rectangle.Inflate(row, Scale(6), -Scale(1));
                using (var b = new SolidBrush(_cSelBg)) FillRounded(g, b, highlight, Scale(7));
                if (selected)
                    using (var pen = new Pen(AccentInk, Math.Max(2, Scale(2))))
                        g.DrawLine(pen, highlight.Left, row.Top + Scale(6), highlight.Left, row.Bottom - Scale(6));
            }
            int timeWidth = Scale(51);
            string time = item.Continuation ? "跨天" : item.Time ?? "全天";
            DrawLabel(g, time, _fWeek, new Rectangle(row.X, row.Y, timeWidth, row.Height), ink);
            int dx = timeWidth + DrawSubscriptionDot(g, item, row.X + timeWidth, row.Y + row.Height / 2);
            if (remaining != null)
            {
                // 窄卡片优先给标题留出空间，倒计时宽度随内容和字号变化。
                if (row.Width - dx < Scale(120) && remaining.EndsWith("分后")) remaining = remaining.Replace("小时", "时");
                int width = TextRenderer.MeasureText(g, remaining, _fSmall, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
                DrawLabel(g, remaining, _fSmall, row, ink, TextFormatFlags.Right);
                row.Width -= width + Scale(6);
            }
            DrawLabel(g, item.Text, _fWeek, new Rectangle(row.X + dx, row.Y, row.Width - dx, row.Height), ink);
        }

        private void DrawCardScroll(Graphics g, int right, int top, int height, int capacity)
        {
            int h = Math.Max(Scale(12), height * capacity / (capacity + _cardScrollMax));
            int y = top + (height - h) * _cardFirst / _cardScrollMax;
            using (var b = new SolidBrush(_cDim))
                FillRounded(g, b, new Rectangle(right + Scale(10), y, Math.Max(2, Scale(3)), h), Scale(1));
        }

        private static string Occasion(DateTime day, CalendarData.DayInfo di)
        {
            string reason = CalendarData.BadgeReason(day, di.Badge, di.Festival);
            var parts = new[] { di.Festival, di.OtherFestival, di.TermName, reason == "周末" ? null : reason }
                .Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToArray();
            return parts.Length == 0 ? null : string.Join(" · ", parts);
        }

        private void DrawAdvice(Graphics g, Rectangle body, ref int y, string label, string text, Color color)
        {
            int step = Scale(31);
            if (y + step > body.Bottom) return;
            var chip = new Rectangle(body.Left, y + Scale(5), Scale(22), Scale(21));
            using (var b = new SolidBrush(PanelPalette.Blend(P.Back, color, 0.12f))) FillRounded(g, b, chip, Scale(5));
            DrawLabel(g, label, _fSection, chip, color, TextFormatFlags.HorizontalCenter);
            DrawLabel(g, text, _fInfo, new Rectangle(body.Left + Scale(31), y, body.Width - Scale(31), step), _cText);
            y += step;
        }

        private void DrawFact(Graphics g, Rectangle body, ref int y, string key, string value)
        {
            int step = Scale(30);
            if (string.IsNullOrEmpty(value) || y + step > body.Bottom - Scale(6)) return;
            DrawLabel(g, key, _fInfo, new Rectangle(body.Left, y, Scale(40), step), _cSub);
            DrawLabel(g, value, _fInfo, new Rectangle(body.Left + Scale(45), y, body.Width - Scale(45), step), _cText);
            y += step;
        }

        private static IEnumerable<string> VerseLines(DateTime day)
        {
            string quote = CalendarData.DailyQuote(day);
            if (string.IsNullOrEmpty(quote)) yield break;
            string[] parts = quote.Split(new[] { "」—— " }, StringSplitOptions.None);
            string verse = parts[0].TrimStart('「');
            int split = verse.IndexOf('，');
            if (split >= 0)
            {
                yield return verse.Substring(0, split + 1);
                verse = verse.Substring(split + 1);
            }
            yield return verse + "。";
            if (parts.Length > 1) yield return "—— " + parts[1];
        }

        private void DrawQuote(Graphics g, Rectangle area, DateTime day)
        {
            int h = Scale(21), y = area.Y + Scale(8);
            using (var fill = new SolidBrush(PanelPalette.Blend(P.Back, P.Accent, P.Dark ? .12f : .065f)))
                FillRounded(g, fill, area, Scale(9));
            area.Inflate(-Scale(10), 0);
            DrawLabel(g, "每日一句", _fSection, new Rectangle(area.X, y, area.Width, h), AccentInk);
            y += h + Scale(3);
            foreach (string line in VerseLines(day))
            {
                bool author = line.StartsWith("——");
                if (author) y = area.Bottom - Scale(8) - h;
                DrawLabel(g, line, author ? _fSmall : _fWeek, new Rectangle(area.X, y, area.Width, h),
                    author ? _cSub : _cText, author ? TextFormatFlags.Right : TextFormatFlags.Left);
                y += h;
            }
        }

        // 详情使用同一块侧栏，行数超过容量时分行滚动，日期、返回和进度区始终固定。
        private void DrawAlmanacDetails(Graphics g, Rectangle body, DateTime day, CalendarData.DayInfo di, DateTime now)
        {
            int y = body.Top + Scale(16), h = Scale(28);
            _btnCardEdit = Rectangle.Empty;
            _btnAlmanac = new Rectangle(body.Right - Scale(60), y, Scale(60), h);
            DrawLabel(g, "黄历详情", _fHeading, new Rectangle(body.X, y, body.Width - _btnAlmanac.Width, h), _cText);
            if (_cardHot == 5) FillHover(g, _btnAlmanac);
            DrawLabel(g, "‹  返回", _fInfo, _btnAlmanac, AccentInk, TextFormatFlags.Right);

            string officer = Almanac.Officer(di.GanZhiDay, di.GanZhiMonth);
            bool yellow;
            string zs = Almanac.ZhiShen(di.GanZhiDay, di.GanZhiMonth, out yellow);
            string pillars = di.LunarYearText + " · " + di.GanZhiMonth + "月 · " + di.GanZhiDay + "日";
            if (day == now.Date) pillars += " · " + Almanac.HourPillar(di.GanZhiDay, now.Hour) + "时";
            var lines = new List<string>();
            Action<string> append = delegate(string value)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                // 按实测宽度换行，窄屏仍可读完长文本。
                string part = "";
                foreach (string word in value.Split(' '))
                {
                    string t = part.Length == 0 ? word : part + " " + word;
                    if (part.Length > 0 && TextRenderer.MeasureText(g, t, _fInfo).Width > body.Width)
                    {
                        lines.Add(part);
                        t = word;
                    }
                    part = t;
                }
                if (part.Length > 0) lines.Add(part);
            };
            append(Occasion(day, di));
            append(pillars);
            append("宜  " + Almanac.Yi(officer));
            append("忌  " + Almanac.Ji(officer));
            append(Almanac.ChongSha(di.GanZhiDay) + " · " + CalendarData.Xiu(day));
            append(Almanac.Nayin(di.GanZhiDay) + " · " + officer + "日 · " + zs + (yellow ? "（黄道）" : "（黑道）"));
            append("喜神 " + Almanac.XiShen(di.GanZhiDay) + " · 财神 " + Almanac.CaiShen(di.GanZhiDay));
            append("百忌 " + Almanac.PengZu(di.GanZhiDay));
            append(CalendarData.SanFu(day) ?? CalendarData.ShuJiu(day));
            append("物候 " + CalendarData.Hou(day) + " · " + CalendarData.MoonPhase(day));
            append(HolidayLine(day, HolidayFeed.Data));
            foreach (string line in VerseLines(day)) append(line);
            y += h + Scale(9);
            int capacity = Math.Max(1, (body.Bottom - y - Scale(8)) / h);
            _cardScrollMax = Math.Max(0, lines.Count - capacity);
            _cardFirst = Math.Max(0, Math.Min(_cardScroll, _cardScrollMax));
            for (int i = 0; i < capacity && i + _cardFirst < lines.Count; i++)
            {
                string line = lines[i + _cardFirst];
                DrawLabel(g, line, _fInfo, new Rectangle(body.X, y + h * i, body.Width, h),
                    line.StartsWith("宜 ") ? _cGood : line.StartsWith("忌 ") ? _cRed : _cText);
            }
            if (_cardScrollMax > 0) DrawCardScroll(g, body.Right, y, h * capacity, capacity);
        }

        private void DrawProgress(Graphics g, int x, int y, int width, DateTime day, DateTime now, bool compact)
        {
            DrawRule(g, x, y, width);
            int pct = (int)Math.Round(day.DayOfYear * 100.0 / (DateTime.IsLeapYear(day.Year) ? 366 : 365));
            int h = Scale(24), rightWidth = Scale(78);
            string year = "年进度 " + pct + "%";
            y += Scale(12);
            string info = "第" + CalendarData.IsoWeek(day) + "周 · 第" + day.DayOfYear + "天";
            string left = "剩余 " + (day.AddDays(1) - now).ToString(@"hh\:mm");
            if (compact && day == now.Date) info = left;
            DrawLabel(g, info, _fSmall, new Rectangle(x, y, width - rightWidth, h), _cSub);
            DrawLabel(g, year, _fSmall, new Rectangle(x + width - rightWidth, y, rightWidth, h), _cSub, TextFormatFlags.Right);
            if (day != now.Date || compact) return;
            y += Scale(33);
            DrawLabel(g, "今日已过 " + now.ToString("HH:mm"), _fSmall, new Rectangle(x, y, width - rightWidth, h), _cSub);
            DrawLabel(g, left, _fSmall, new Rectangle(x + width - rightWidth, y, rightWidth, h), _cText, TextFormatFlags.Right);
            y += Scale(30);
            int filled = (int)Math.Round(width * now.TimeOfDay.TotalDays);
            using (var b = new SolidBrush(_cBorder))
                FillRounded(g, b, new Rectangle(x, y, width, Scale(4)), Scale(2));
            if (filled >= Scale(4))
                using (var b = new SolidBrush(_cAccent))
                    FillRounded(g, b, new Rectangle(x, y, filled, Scale(4)), Scale(2));
        }
    }
}
