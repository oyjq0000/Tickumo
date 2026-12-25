using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ChinaClock
{
    // 保留原生菜单的键盘操作、屏幕边缘定位和失焦关闭，只替换绘制。
    internal sealed class ClockMenu : ContextMenuStrip
    {
        private readonly float _scale;
        private readonly Font _icons;
        private readonly Font _text;
        private PanelPalette _colors;

        public ClockMenu(Action open, Action add, Action settings, Action exit)
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) _scale = g.DpiX / 96f;
            _text = new Font("Microsoft YaHei UI", 9.5f);
            _icons = new Font("Segoe MDL2 Assets", S(16), GraphicsUnit.Pixel);
            ShowImageMargin = false;
            ShowCheckMargin = false;
            DropShadowEnabled = true;
            Renderer = new MenuRenderer(this);
            AutoSize = false;
            Padding = DefaultPadding;
            Width = S(170);
            AddCommand("打开日历", "\uE787", open);
            AddCommand("新建日程", "\uE710", add);
            AddCommand("设置", "\uE713", settings);
            Items.Add(new ToolStripSeparator { AutoSize = false, Size = new Size(Width, S(9)) });
            AddCommand("退出" + Brand.DisplayName, "\uE7E8", exit).AccessibleDescription = "退出后恢复系统时钟";
            Height = Padding.Vertical + 4 * S(34) + S(9);
            UiDraw.EnableCorners(this, () => S(9), () => _colors ?? PanelPalette.Load());
        }

        private int S(int value) { return (int)Math.Round(value * _scale); }

        protected override Padding DefaultPadding
        {
            get { return new Padding(0, S(5), 0, S(5)); }
        }

        private ToolStripMenuItem AddCommand(string label, string glyph, Action run)
        {
            var item = new ToolStripMenuItem(label)
            {
                Tag = glyph, AutoSize = false, Size = new Size(Width, S(34))
            };
            item.Click += delegate { run(); };
            Items.Add(item);
            return item;
        }

        protected override void OnOpening(CancelEventArgs e)
        {
            _colors = PanelPalette.Load();
            BackColor = _colors.Back;
            base.OnOpening(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _icons.Dispose();
                _text.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class MenuRenderer : ToolStripRenderer
        {
            private readonly ClockMenu _menu;
            public MenuRenderer(ClockMenu menu) { _menu = menu; }

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                if (_menu.Region == null) return;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                UiDraw.DrawWindowBorder(e.Graphics, _menu.ClientRectangle, _menu.S(9), _menu._colors);
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                int inset = _menu.S(12), y = e.Item.Height / 2;
                using (var pen = new Pen(_menu._colors.Border))
                    e.Graphics.DrawLine(pen, inset, y, e.Item.Width - inset, y);
            }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Selected) return;
                var bounds = Rectangle.Inflate(new Rectangle(Point.Empty, e.Item.Size), -_menu.S(4), -_menu.S(1));
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = UiDraw.RoundedPath(bounds, _menu.S(6)))
                using (var brush = new SolidBrush(_menu._colors.Hover)) e.Graphics.FillPath(brush, path);
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
                var icon = new Rectangle(_menu.S(12), 0, _menu.S(22), e.Item.Height);
                var label = new Rectangle(_menu.S(44), 0, e.Item.Width - _menu.S(52), e.Item.Height);
                TextRenderer.DrawText(e.Graphics, (string)e.Item.Tag, _menu._icons, icon, _menu._colors.Text,
                    flags | TextFormatFlags.HorizontalCenter);
                TextRenderer.DrawText(e.Graphics, e.Text, _menu._text, label, _menu._colors.Text, flags);
            }
        }
    }
}
