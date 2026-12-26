using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace ChinaClock
{
    internal enum WidgetKind { Today, Countdown, Month }

    internal sealed class WidgetStyle
    {
        internal bool Custom, Pinned, AutoHide, ClickThrough;
        internal int Opacity = 100, Size = 100, Font = 100, Radius = 15;
        // 独立于预设档位，使用 96 DPI 逻辑尺寸。空值表示跟随内容自动计算。
        internal Size ManualSize;
        internal WidgetStyle Copy() { return (WidgetStyle)MemberwiseClone(); }

        internal string Encode()
        {
            return string.Join(",", Custom, Pinned, AutoHide, ClickThrough, Opacity, Size, Font, Radius);
        }

        internal void Read(string text)
        {
            string[] parts = text.Split(',');
            bool custom, pin, hide, pass;
            int alpha, size, font, radius;
            if (parts.Length != 8 || !bool.TryParse(parts[0], out custom) || !bool.TryParse(parts[1], out pin)
                || !bool.TryParse(parts[2], out hide) || !bool.TryParse(parts[3], out pass)
                || !int.TryParse(parts[4], out alpha) || !int.TryParse(parts[5], out size)
                || !int.TryParse(parts[6], out font) || !int.TryParse(parts[7], out radius)) return;
            Custom = custom; Pinned = pin; AutoHide = hide; ClickThrough = pass;
            Opacity = Math.Max(30, Math.Min(100, alpha));
            Size = new[] { 85, 100, 115, 130 }.Contains(size) ? size : 100;
            Font = new[] { 90, 100, 110 }.Contains(font) ? font : 100;
            Radius = new[] { 0, 8, 15, 24 }.Contains(radius) ? radius : 15;
        }
    }

    internal sealed class WidgetSettings
    {
        internal readonly bool[] Enabled = new bool[3];
        internal readonly Point?[] Locations = new Point?[3];
        internal readonly string[] Devices = new string[3];
        internal readonly Point[] Offsets = new Point[3];
        internal readonly Size[] SavedWork = new Size[3];
        internal readonly WidgetStyle[] Styles = { new WidgetStyle(), new WidgetStyle(), new WidgetStyle() };
        // 磁吸形成一列，顺序按组件索引记录，未加入的组件独立移动。
        internal string Column = "";
        internal bool Pinned, AutoHide, ClickThrough, ImportantList;
        // 「显示日程标题」按组件各存一份。旧版只有一个总开关 Titles（WidgetTitles），
        // 没有单项记录的组件沿用它；新版本只写出两个单项开关。
        private bool? _todayTitles, _monthTitles;
        internal bool Titles;
        internal bool TodayTitles { get { return _todayTitles ?? Titles; } set { _todayTitles = value; } }
        internal bool MonthTitles { get { return _monthTitles ?? Titles; } set { _monthTitles = value; } }
        internal int Opacity = 100, View;
        internal string Target = "festival", Previous = "", PeekKey = "K", QuickKey = "";
        internal bool Any { get { return Enabled[0] || Enabled[1] || Enabled[2]; } }
        internal static bool IsKey(string value)
        {
            return value.Length == 1 && value[0] >= 'A' && value[0] <= 'Z' && value != "C";
        }

        internal WidgetStyle Style(int i)
        {
            var result = Styles[i].Copy();
            if (!result.Custom)
            {
                result.Pinned = Pinned; result.AutoHide = AutoHide;
                result.ClickThrough = ClickThrough; result.Opacity = Opacity;
            }
            return result;
        }

        internal static bool ValidTarget(string value)
        {
            return value == "festival" || value == "next" || (value.Length == 64 && value.All(Uri.IsHexDigit));
        }

        private static bool TryPoint(string value, out Point point)
        {
            point = Point.Empty;
            string[] pair = value.Split(',');
            int x, y;
            if (pair.Length != 2 || !int.TryParse(pair[0], out x) || !int.TryParse(pair[1], out y)
                || Math.Abs((long)x) > 1000000 || Math.Abs((long)y) > 1000000) return false;
            point = new Point(x, y);
            return true;
        }

        internal void Read(string key, string value)
        {
            bool flag;
            bool.TryParse(value, out flag);
            switch (key)
            {
                case "WidgetPinned": Pinned = flag; return;
                case "WidgetAutoHide": AutoHide = flag; return;
                case "WidgetClickThrough": ClickThrough = flag; return;
                case "WidgetImportantList": ImportantList = flag; return;
                case "WidgetTitles": Titles = flag; return;
                case "WidgetTodayTitles": TodayTitles = flag; return;
                case "WidgetMonthTitles": MonthTitles = flag; return;
                case "WidgetView": View = value == "3" ? 3 : value == "7" ? 7 : 0; return;
                case "WidgetColumn":
                    if (value.Length <= 3 && value.All(c => c >= '0' && c <= '2') && value.Distinct().Count() == value.Length)
                        Column = value;
                    return;
                case "WidgetTarget": if (ValidTarget(value)) Target = value; return;
                case "WidgetPrevious": if (ValidTarget(value)) Previous = value; return;
                case "WidgetOpacity":
                    int n;
                    if (int.TryParse(value, out n) && n >= 30 && n <= 100) Opacity = n;
                    return;
                case "WidgetPeekKey": if (value == "" || IsKey(value)) PeekKey = value; return;
                case "WidgetQuickKey": if (value == "" || IsKey(value)) QuickKey = value; return;
            }
            for (int i = 0; i < 3; ++i)
            {
                string prefix = "Widget" + (WidgetKind)i;
                Point pos;
                if (key == prefix) Enabled[i] = flag;
                if (key == prefix + "Position" && TryPoint(value, out pos)) Locations[i] = pos;
                if (key == prefix + "Style") Styles[i].Read(value);
                if (key == prefix + "Dimensions" && TryPoint(value, out pos) &&
                    pos.X > 0 && pos.Y > 0 && pos.X <= 32768 && pos.Y <= 32768)
                    Styles[i].ManualSize = new Size(pos.X, pos.Y);
                if (key == prefix + "WorkArea" && TryPoint(value, out pos) && pos.X > 0 && pos.Y > 0)
                    SavedWork[i] = new Size(pos.X, pos.Y);
                if (key == prefix + "Display")
                {
                    int bar = value.IndexOf('|');
                    if (bar > 0 && TryPoint(value.Substring(bar + 1), out pos))
                    { Devices[i] = value.Substring(0, bar); Offsets[i] = pos; }
                }
            }
        }

        internal void Write(List<string> lines)
        {
            for (int i = 0; i < 3; ++i)
            {
                string prefix = "Widget" + (WidgetKind)i;
                lines.Add(prefix + "=" + Enabled[i]);
                Point? p = Locations[i];
                if (p.HasValue) lines.Add(prefix + "Position=" + p.Value.X + "," + p.Value.Y);
                if (p.HasValue && !string.IsNullOrEmpty(Devices[i]))
                    lines.Add(prefix + "Display=" + Devices[i] + "|" + Offsets[i].X + "," + Offsets[i].Y);
                if (p.HasValue && !SavedWork[i].IsEmpty)
                    lines.Add(prefix + "WorkArea=" + SavedWork[i].Width + "," + SavedWork[i].Height);
                lines.Add(prefix + "Style=" + Styles[i].Encode());
                Size size = Styles[i].ManualSize;
                if (!size.IsEmpty) lines.Add(prefix + "Dimensions=" + size.Width + "," + size.Height);
            }
            lines.Add("WidgetColumn=" + Column);
            lines.Add("WidgetPinned=" + Pinned);
            lines.Add("WidgetAutoHide=" + AutoHide);
            lines.Add("WidgetClickThrough=" + ClickThrough);
            lines.Add("WidgetImportantList=" + ImportantList);
            lines.Add("WidgetTodayTitles=" + TodayTitles);
            lines.Add("WidgetMonthTitles=" + MonthTitles);
            lines.Add("WidgetView=" + View);
            lines.Add("WidgetOpacity=" + Opacity);
            lines.Add("WidgetTarget=" + Target);
            lines.Add("WidgetPrevious=" + Previous);
            lines.Add("WidgetPeekKey=" + PeekKey);
            lines.Add("WidgetQuickKey=" + QuickKey);
        }
    }
}
