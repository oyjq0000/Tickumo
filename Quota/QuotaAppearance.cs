using System;
using System.Drawing;
using System.Globalization;

namespace ChinaClock
{
    // 空颜色表示跟随当前深浅主题；持久化只接受规范 #RRGGBB，避免任意颜色名或异常配置进入绘制路径。
    internal static class QuotaAppearance
    {
        internal static string NormalizeColor(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            if (raw.Length != 7 || raw[0] != '#') return "";
            for (int i = 1; i < raw.Length; i++)
            {
                char c = raw[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))) return "";
            }
            int r = int.Parse(raw.Substring(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            int g = int.Parse(raw.Substring(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            int b = int.Parse(raw.Substring(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return Html(Color.FromArgb(r, g, b));
        }

        internal static string Html(Color color)
        {
            return "#" + color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2");
        }

        internal static Color Resolve(string raw, Color fallback)
        {
            string value = NormalizeColor(raw);
            return value.Length == 0 ? fallback : ColorTranslator.FromHtml(value);
        }

        internal static Color ForHealth(QuotaHealth health, PanelPalette palette)
        {
            if (health == QuotaHealth.Stale) return palette.Sub;
            if (health == QuotaHealth.Depleted) return Resolve(Settings.QuotaDepletedColor, palette.Red);
            if (health == QuotaHealth.Warning) return Resolve(Settings.QuotaWarningColor, palette.WorkFg);
            return Resolve(Settings.QuotaNormalColor, palette.Good);
        }
    }
}
