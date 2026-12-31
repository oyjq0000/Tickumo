using System;
using System.Drawing;
using System.Windows.Forms;

namespace ChinaClock
{
    internal static class ClockTemplate
    {
        internal sealed class Preset
        {
            internal readonly string Name, Top, Bottom;
            internal Preset(string name, string top, string bottom) { Name = name; Top = top; Bottom = bottom; }
        }

        internal static readonly Preset[] Presets = {
            new Preset("系统格式", "", ""),
            new Preset("紧凑双行", "HH:mm:ss", "M/d {周}"),
            new Preset("标准 · 时间与星期", "HH:mm:ss {星期}", "yyyy/MM/dd"),
            new Preset("简洁", "HH:mm", "MM/dd {周}"),
            new Preset("大字", "HH:mm", ""),
            new Preset("农历", "HH:mm:ss", "{农历}"),
            new Preset("中式", "HH:mm:ss", "{干支年} {农历}"),
            new Preset("公历与农历", "HH:mm:ss {星期}", "yyyy年M月d日 {农历}"),
            new Preset("自定义", "", "")
        };
        internal static int CustomIndex { get { return Presets.Length - 1; } }
        internal static int CurrentIndex
        {
            get
            {
                if (!Settings.CompactClock) return 0;
                for (int i = 1; i < CustomIndex; i++)
                    if (Settings.CompactTime == Presets[i].Top && Settings.CompactDate == Presets[i].Bottom) return i;
                return CustomIndex;
            }
        }

        internal static Font CreateFont(int pixels)
        {
            string family = Settings.ClockFont.Length > 0 ? Settings.ClockFont : "Segoe UI";
            var style = Settings.ClockBold ? FontStyle.Bold : FontStyle.Regular;
            try { return new Font(family, pixels, style, GraphicsUnit.Pixel); }
            catch (ArgumentException) { return new Font("Segoe UI", pixels, style, GraphicsUnit.Pixel); }
        }

        internal static string TimePattern()
        {
            if (!string.IsNullOrEmpty(Settings.CustomTimeFormat)) return Settings.CustomTimeFormat;
            return SystemTimePattern(System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern,
                Settings.ShowSeconds);
        }

        // Insert after the minute field regardless of where the AM/PM designator appears.
        internal static string SystemTimePattern(string pattern, bool showSeconds)
        {
            if (!showSeconds) return pattern;
            int minuteEnd = -1;
            char quote = '\0';
            for (int i = 0; i < pattern.Length; i++)
            {
                char c = pattern[i];
                if (c == '\\') { i++; continue; }
                if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                if (c == '\'' || c == '"') { quote = c; continue; }
                if (c == 's') return pattern;
                if (c == 'm') minuteEnd = i + 1;
            }
            return minuteEnd < 0 ? pattern + ":ss" : pattern.Insert(minuteEnd, ":ss");
        }

        internal static string Format(DateTime date, string pattern)
        {
            if (pattern.Length == 0) return "";
            string day = "日一二三四五六"[(int)date.DayOfWeek].ToString();
            string format = pattern.Replace("{周}", "周" + day).Replace("{星期}", "星期" + day);
            if (format.Contains("{农历}") || format.Contains("{干支年}") || format.Contains("{干支}"))
            {
                var info = CalendarData.Get(date);
                string year = info.GanZhiYear ?? "";
                format = format.Replace("{农历}", info.LunarFullText)
                    .Replace("{干支年}", year.Length == 0 ? "" : year + "年").Replace("{干支}", year);
                if (string.IsNullOrWhiteSpace(format)) return "";
            }
            if (format.Contains("{") || format.Contains("}")) throw new FormatException();
            if (format == "M" || format == "d" || format == "H" || format == "m" || format == "s") format = "%" + format;
            return date.ToString(format).Trim();
        }

        internal static bool IsValid(string pattern)
        {
            if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > 48 || pattern.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                return false;
            try { return Format(new DateTime(2026, 12, 20, 18, 30, 40), pattern).Length > 0; }
            catch (FormatException) { return false; }
        }

        internal static string ShortenDate(string text, string pattern, DateTime day, Func<string, bool> fits)
        {
            if (text.Length == 0 || fits(text)) return text;
            if (pattern.Contains("{农历}"))
            {
                string lunar = CalendarData.Get(day).LunarFullText;
                return fits(lunar) ? lunar : "";
            }
            if (pattern.Contains("{干支")) return "";
            string week = Format(day, "{周}");
            string date = day.ToString("M/d");
            bool hasDay = text.Contains("星期") || text.Contains("周");
            if (hasDay && !System.Linq.Enumerable.Any(text, char.IsDigit)) return fits(week) ? week : "";
            if (hasDay && fits(date + " " + week)) return date + " " + week;
            if (fits(date)) return date;
            return hasDay && fits(week) ? week : "";
        }
    }

    internal sealed partial class ClockForm
    {
        internal int ClockTextWidth { get; private set; }
        internal string FitNote { get; private set; }
        private string _compactTop = "", _compactBottom = "";
        private DateTime _compactNow;

        // 先略微缩小字号。带星期的时间行优先保留星期，再按需简写、去秒。
        private string FitTimeText(int inner)
        {
            if (TextRenderer.MeasureText(_timeCore, _f1).Width <= inner) return _timeCore;
            if (Settings.CompactTime.Contains("{星期}") || Settings.CompactTime.Contains("{周}"))
            {
                string shorter = _timeCore.Replace("星期", "周");
                if (TextRenderer.MeasureText(shorter, _f1).Width <= inner) return shorter;
                shorter = ClockTemplate.Format(_compactNow, "HH:mm {周}");
                if (TextRenderer.MeasureText(shorter, _f1).Width <= inner) return shorter;
            }
            return _compactNow.ToString("HH:mm");
        }

        private void FitCompact(int width, int height, int maxHeight)
        {
            int inner = Math.Max(1, width - 8);
            _fontScale = 1f;
            RecalcFonts(height, _fontScale);
            int originalTime = (int)_f1.Size, originalDate = (int)_f2.Size;
            int floor = Math.Max(9, (int)Math.Round(height * .24));
            // 日期也要留出一行的最小高度，避免手选大字号直接挤掉第二行。
            int timeRoom = maxHeight - (_dateText.Length == 0 ? 0 : 1 + LineHeight(_dateText, 8));
            Size time = TextRenderer.MeasureText(_timeCore, _f1);
            if (time.Width > inner || time.Height > timeRoom)
            {
                int min = Math.Min(floor, originalTime);
                int size = LargerLineFontSize(_timeCore, min, originalTime - 1, new Size(inner, timeRoom));
                SetClockSize(ref _f1, size);
            }
            _compactTop = FitTimeText(inner);
            if (_compactTop != _timeCore)
                SetClockSize(ref _f1, LargerLineFontSize(_compactTop, 7, originalTime, new Size(inner, timeRoom)));
            time = TextRenderer.MeasureText(_compactTop, _f1);
            if (time.Width > inner || time.Height > timeRoom)
            {
                SetClockSize(ref _f1, LargerLineFontSize(_compactTop, 7, (int)_f1.Size - 1, new Size(inner, timeRoom)));
                time = TextRenderer.MeasureText(_compactTop, _f1);
            }

            if (_dateText.Length > 0)
            {
                Size room = new Size(inner, maxHeight - time.Height - 1);
                int min = Math.Min(originalDate, Math.Max(8, (int)Math.Round(height * .21)));
                int size = LargerLineFontSize(_dateText, min - 1, originalDate, room);
                // 原文无法完整放下时，用原字号尝试缩写，保留农历月日。
                if (size < min)
                {
                    string fallback = Settings.CompactDate.Contains("{农历}")
                        ? CalendarData.Get(_compactNow).LunarFullText : "月";
                    size = LargerLineFontSize(fallback, 7, originalDate, room);
                }
                SetClockSize(ref _f2, size);
            }
            Func<string, bool> fits = delegate(string s)
            {
                Size size = TextRenderer.MeasureText(s, _f2);
                return size.Width <= inner && time.Height + 1 + size.Height <= maxHeight;
            };
            _compactBottom = ClockTemplate.ShortenDate(_dateText, Settings.CompactDate, _compactNow, fits);
            _hideDate = _dateText.Length > 0 && _compactBottom.Length == 0;
            _hideTz = _tzText.Length > 0;
            if (_hideTz && Settings.CompactDate.Length > 0 && fits((_compactBottom + "  " + _tzText).Trim()))
            {
                _compactBottom = (_compactBottom + "  " + _tzText).Trim();
                _hideTz = false;
            }
            Size second = _compactBottom.Length == 0 ? Size.Empty : TextRenderer.MeasureText(_compactBottom, _f2);
            // 「自动」字号和只有时间一行时沿用原逻辑：时间用剩余空间放大，日期行保持基准字号。
            // 「大」「更大」两行一起定档：日期行随主时间放大（不低于时间字号的八成），
            // 放不下就少放大一档时间，剩余高度再让给日期行，上限见 MaximumDateFontSize。
            if (second.IsEmpty || Settings.ClockFontSize == 0 || Settings.ClockDatePixels > 0 || Settings.ClockTimePixels > 0)
            {
                Size enlargedSize;
                // 主动留空第二行时，三档字号都用上腾出的高度。临时隐藏日期不改变字号档位。
                int level = Settings.ClockFontSize + (Settings.CompactDate.Length == 0 ? 2 : 0);
                Font larger = FitLargerTimeFont(_compactTop, (int)_f1.Size, level, second.IsEmpty,
                    new Size(inner, maxHeight - (second.IsEmpty ? 0 : second.Height + 1)), out enlargedSize);
                if (larger != null)
                {
                    _f1.Dispose();
                    _f1 = larger;
                    _fontScaleCache = -1;
                    time = enlargedSize;
                }
            }
            else
            {
                int dateSize;
                Font balanced = FitBalancedTimeFont(_compactTop, _compactBottom, (int)_f1.Size, (int)_f2.Size,
                    PreferredTimeFontSize((int)_f1.Size, Settings.ClockFontSize, false), inner, maxHeight, out dateSize);
                bool enlarged = balanced.Size != _f1.Size;
                _f1.Dispose();
                _f1 = balanced;
                if (enlarged) _fontScaleCache = -1;
                time = TextRenderer.MeasureText(_compactTop, _f1);
                dateSize = LargerLineFontSize(_compactBottom, (int)_f2.Size, MaximumDateFontSize((int)_f1.Size, dateSize),
                    new Size(inner, maxHeight - time.Height - 1));
                SetClockSize(ref _f2, dateSize);
                second = TextRenderer.MeasureText(_compactBottom, _f2);
            }
            ClockTextWidth = Math.Max(time.Width, second.Width);
            FitNote = _hideDate ? "已隐藏日期" : _compactBottom.StartsWith(_dateText, StringComparison.Ordinal) ? ""
                : Settings.CompactDate.Contains("{干支") && Settings.CompactDate.Contains("{农历}") ? "已省略干支年"
                : (_dateText.Contains("星期") || _dateText.Contains("周")) && !_compactBottom.Contains("周") ? "已隐藏星期"
                : Settings.CompactDate.Contains("yyyy") ? "已省略年份"
                : "已精简日期";
            if (_compactTop != _timeCore)
            {
                string note = _timeCore.Contains("星期") || _timeCore.Contains("周")
                    ? (!_compactTop.Contains("周") ? "已隐藏星期" : "星期已简写") : "";
                if (_timeCore.Split(':').Length > _compactTop.Split(':').Length) note = AppendFitNote(note, "已隐藏秒");
                FitNote = AppendFitNote(note.Length == 0 ? "已简化时间" : note, FitNote);
            }
            if (_hideTz) FitNote = AppendFitNote(FitNote, "已隐藏第二时区");
        }

        private void SetClockSize(ref Font font, int pixels)
        {
            if ((int)font.Size == pixels) return;
            font.Dispose();
            font = ClockTemplate.CreateFont(pixels);
            _fontScaleCache = -1;
        }

        internal void RefreshClockStyle()
        {
            _lastStamp = -1;
            if (_keepTopRunning && Visible && IsWindowVisible(Handle)) RefreshClock();
            else UpdateTime(DateTime.UtcNow);
            FitToNativeClock(Rectangle.Empty);
            Invalidate();
        }
    }
}
