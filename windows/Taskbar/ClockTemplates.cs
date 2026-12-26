using System;
using System.Drawing;
using System.Windows.Forms;

namespace ChinaClock
{
    internal static class ClockTemplate
    {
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
            string day = "日一二三四五六"[(int)date.DayOfWeek].ToString();
            string format = pattern.Replace("{周}", "周" + day).Replace("{星期}", "星期" + day);
            if (format.Contains("{") || format.Contains("}")) throw new FormatException();
            return date.ToString(format).Trim();
        }

        internal static bool IsValid(string pattern)
        {
            if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > 48 || pattern.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                return false;
            try { return Format(new DateTime(2026, 12, 20, 18, 30, 40), pattern).Length > 0; }
            catch (FormatException) { return false; }
        }

        internal static string ShortenDate(string text, DateTime day, Func<string, bool> fits)
        {
            if (fits(text)) return text;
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

        // 两行模板严格沿用原生槽位。优先保住主时间，次行依宽度缩短，绝不新增第三行。
        private void FitCompact(int width, int height, int maxHeight)
        {
            int inner = Math.Max(1, width - 8);
            _fontScale = 1f;
            RecalcFonts(height, _fontScale);
            _compactTop = _timeCore;
            Size time = TextRenderer.MeasureText(_compactTop, _f1);
            if (time.Width > inner)
            {
                _compactTop = _compactNow.ToString("HH:mm");
                time = TextRenderer.MeasureText(_compactTop, _f1);
            }
            while ((time.Width > inner || time.Height > maxHeight) && _fontScale > .55f)
            {
                _fontScale = Math.Max(.55f, _fontScale - .08f);
                RecalcFonts(height, _fontScale);
                time = TextRenderer.MeasureText(_compactTop, _f1);
            }

            Func<string, bool> fits = delegate(string s)
            {
                Size size = TextRenderer.MeasureText(s, _f2);
                return size.Width <= inner && time.Height + 1 + size.Height <= maxHeight;
            };
            _compactBottom = ClockTemplate.ShortenDate(_dateText, _compactNow, fits);
            _hideDate = _compactBottom.Length == 0;
            _hideTz = _tzText.Length > 0;
            if (_hideTz && fits((_compactBottom + "  " + _tzText).Trim()))
            {
                _compactBottom = (_compactBottom + "  " + _tzText).Trim();
                _hideTz = false;
            }
            Size second = _compactBottom.Length == 0 ? Size.Empty : TextRenderer.MeasureText(_compactBottom, _f2);
            // 「自动」字号和只有时间一行时沿用原逻辑：时间用剩余空间放大，日期行保持基准字号。
            // 「大」「更大」两行一起定档：日期行随主时间放大（不低于时间字号的八成），
            // 放不下就少放大一档时间，剩余高度再让给日期行，上限见 MaximumDateFontSize。
            if (second.IsEmpty || Settings.ClockFontSize == 0)
            {
                Size enlargedSize;
                Font larger = FitLargerTimeFont(_compactTop, (int)_f1.Size, Settings.ClockFontSize, second.IsEmpty,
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
                if (dateSize != (int)_f2.Size)
                {
                    _f2.Dispose();
                    _f2 = new Font("Segoe UI", dateSize, FontStyle.Regular, GraphicsUnit.Pixel);
                    _fontScaleCache = -1;
                }
                second = TextRenderer.MeasureText(_compactBottom, _f2);
            }
            ClockTextWidth = Math.Max(time.Width, second.Width);
            FitNote = _hideDate ? "已隐藏日期" : !_compactBottom.StartsWith(_dateText, StringComparison.Ordinal) ? "已精简日期" : "";
            if (_compactTop != _timeCore) FitNote = ("已简化时间 " + FitNote).Trim();
            if (_hideTz) FitNote = (FitNote + " 已隐藏第二时区").Trim();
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
