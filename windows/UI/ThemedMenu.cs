using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Windows.Forms.Layout;

namespace ChinaClock
{
    // 桌面组件和月历底栏共用原生菜单项，保留键盘操作、焦点和辅助功能。
    internal sealed class ThemedMenu : ContextMenuStrip
    {
        private sealed class Command : ToolStripMenuItem
        {
            internal string Icon, Detail;
            internal bool View, NewEntry, CloseCard, StartsGroup, KeepOpen;
            internal void Place(Rectangle bounds) { SetBounds(bounds); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var menu = Owner as ThemedMenu;
                if (menu != null) menu.PaintCommand(e.Graphics, this);
            }
        }

        private sealed class MenuLayout : LayoutEngine
        {
            public override bool Layout(object container, LayoutEventArgs args)
            {
                var menu = (ThemedMenu)container;
                if (menu._colors != null) menu.Arrange();
                return false;
            }
        }

        private sealed class MenuRenderer : ToolStripRenderer
        {
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                var menu = (ThemedMenu)e.ToolStrip;
                if (menu._colors == null || menu.Region == null) return;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                UiDraw.DrawWindowBorder(e.Graphics, menu.ClientRectangle, menu.S(12), menu._colors);
            }
        }

        private static readonly MenuLayout LayoutManager = new MenuLayout();
        public override LayoutEngine LayoutEngine { get { return LayoutManager; } }
        protected override Padding DefaultPadding { get { return Padding.Empty; } }

        private readonly List<int> _rules = new List<int>();
        private PanelPalette _colors;
        private float _scale;
        private Font _label, _sub, _icon;
        private bool _newGroup, _keepOpen;
        private readonly Control _actionOwner;
        private readonly int _width;

        internal ThemedMenu(Control actionOwner, int width = 248)
        {
            _actionOwner = actionOwner;
            _width = width;
            AutoSize = false;
            ShowImageMargin = ShowCheckMargin = false;
            Renderer = new MenuRenderer();
            DropShadowEnabled = true;
            ShowItemToolTips = true;
            Padding = Padding.Empty;
            UiDraw.EnableCorners(this, () => S(12), () => _colors ?? PanelPalette.Load());
        }

        private int S(int n) { return (int)Math.Round(n * _scale); }

        internal void ResetItems(PanelPalette colors, float scale)
        {
            while (Items.Count > 0)
            {
                var old = Items[Items.Count - 1];
                Items.RemoveAt(Items.Count - 1);
                old.Dispose();
            }
            _newGroup = false;
            _colors = colors;
            BackColor = colors.Back;
            ForeColor = colors.Text;
            if (_scale == scale) return;
            DisposeFonts();
            _scale = scale;
            _label = new Font("Microsoft YaHei UI", S(14), GraphicsUnit.Pixel);
            _sub = new Font("Microsoft YaHei UI", S(13), GraphicsUnit.Pixel);
            _icon = new Font("Segoe MDL2 Assets", S(16), GraphicsUnit.Pixel);
        }

        internal void Divider() { _newGroup = true; }

        internal ToolStripMenuItem ActionItem(string text, string icon, Action action, string detail = "", bool active = false,
            string hint = "", bool view = false, bool newEntry = false, bool close = false, bool keepOpen = false)
        {
            var item = new Command
            {
                Text = text, Icon = icon, Detail = detail, Checked = active,
                NewEntry = newEntry, View = view, CloseCard = close, StartsGroup = _newGroup, KeepOpen = keepOpen,
                AutoSize = false, AutoToolTip = false, ToolTipText = hint,
                AccessibleName = detail == "" ? text : text + " " + detail, AccessibleDescription = hint
            };
            _newGroup = false;
            item.Click += delegate
            {
                if (_actionOwner.IsDisposed || !_actionOwner.IsHandleCreated) return;
                // 底栏菜单关闭即释放，需由宿主窗口投递后续操作。
                if (keepOpen) action();
                else _actionOwner.BeginInvoke((Action)delegate { if (!_actionOwner.IsDisposed) action(); });
            };
            Items.Add(item);
            return item;
        }

        protected override void OnItemClicked(ToolStripItemClickedEventArgs e)
        {
            var item = e.ClickedItem as Command;
            _keepOpen = item != null && item.KeepOpen;
            base.OnItemClicked(e);
        }

        protected override void OnClosing(ToolStripDropDownClosingEventArgs e)
        {
            if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked && _keepOpen) e.Cancel = true;
            _keepOpen = false;
            base.OnClosing(e);
        }

        // 月历按钮弹出前需要精确尺寸，用于将菜单对准按钮并避开屏幕边缘。
        internal void MeasureMenu()
        {
            Size size = new Size(S(_width), Arrange());
            if (Size != size) Size = size;
        }

        protected override void OnOpening(CancelEventArgs e)
        {
            SuspendLayout();
            try
            {
                base.OnOpening(e);
                if (e.Cancel || Items.Count == 0) return;
                MeasureMenu();
            }
            finally { ResumeLayout(true); }
        }

        private int Arrange()
        {
            int x = S(7), width = S(_width) - 2 * x, y = S(7), viewIndex = 0;
            _rules.Clear();
            foreach (Command item in Items)
            {
                if (item.StartsGroup) { _rules.Add(y + S(5)); y += S(11); }
                if (item.View)
                {
                    int gap = S(4), part = width + gap;
                    int left = x + part * viewIndex / 3;
                    int right = x + part * (viewIndex + 1) / 3 - gap;
                    item.Place(new Rectangle(left, y + S(4), right - left, S(32)));
                    if (++viewIndex == 3) y += S(40);
                }
                else
                {
                    int h = S(item.NewEntry ? 38 : 35);
                    item.Place(new Rectangle(x, y, width, h));
                    y += h;
                }
            }
            return y + S(7);
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            if (keyData == Keys.Left || keyData == Keys.Right)
            {
                for (int i = 0; i < Items.Count; i++)
                {
                    var item = (Command)Items[i];
                    if (!item.View || !item.Selected) continue;
                    int next = i + (keyData == Keys.Left ? -1 : 1);
                    if (next >= 0 && next < Items.Count && ((Command)Items[next]).View) Items[next].Select();
                    return true;
                }
            }
            return base.ProcessDialogKey(keyData);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (_colors == null) return;
            Graphics g = e.Graphics;
            g.Clear(_colors.Back);
            using (var pen = new Pen(_colors.Border))
                foreach (int y in _rules) g.DrawLine(pen, S(16), y, Width - S(16), y);
        }

        private void PaintCommand(Graphics g, Command item)
        {
            var p = _colors;
            Color accent = PanelPalette.Blend(p.Accent, p.Text, p.Dark ? .32f : .30f);
            int h = item.Height, w = item.Width;
            const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            const TextFormatFlags center = flags | TextFormatFlags.HorizontalCenter;
            if (item.View || (item.Enabled && item.Selected))
            {
                Color fill = item.View && item.Checked ? p.SelBg : item.Selected ? p.Hover : p.BtnBg;
                if (item.CloseCard) fill = p.RestBg;
                var box = new Rectangle(0, item.View ? 0 : S(1), w, item.View ? h : h - 2 * S(1));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = UiDraw.RoundedPath(box, S(7)))
                using (var brush = new SolidBrush(fill))
                {
                    g.FillPath(brush, path);
                    if (item.View && item.Selected)
                        using (var pen = new Pen(p.Accent)) g.DrawPath(pen, path);
                }
            }
            if (item.View)
            {
                int offset = item.Checked ? S(14) : 0;
                if (item.Checked)
                {
                    using (var pen = new Pen(accent, Math.Max(1.5f, _scale * 1.5f)))
                    {
                        pen.StartCap = pen.EndCap = LineCap.Round;
                        int cx = (w - TextRenderer.MeasureText(item.Text, _sub, Size.Empty, flags).Width - offset) / 2;
                        g.DrawLines(pen, new[] { new Point(cx, h / 2), new Point(cx + S(3), h / 2 + S(3)),
                            new Point(cx + S(9), h / 2 - S(3)) });
                    }
                }
                TextRenderer.DrawText(g, item.Text, _sub, new Rectangle(offset, 0, w - offset, h),
                    item.Checked ? accent : p.Text, center);
                return;
            }

            Color disabled = PanelPalette.Blend(p.Back, p.Text, .45f);
            Color icon = !item.Enabled ? disabled : item.NewEntry ? accent : item.CloseCard ? p.Red : p.Sub;
            Color ink = !item.Enabled ? disabled : item.CloseCard && item.Selected ? p.RestFg : p.Text;
            if (item.Enabled && item.CloseCard && _actionOwner is ThemedDialog) ink = p.Red;
            TextRenderer.DrawText(g, item.Icon, _icon, new Rectangle(S(7), 0, S(22), h), icon, center);
            int right = w - S(10);
            if (item.Detail.Length > 0 || item.Checked)
            {
                string detail = item.Checked ? "\uE73E" : item.Detail;
                Font font = item.Checked ? _icon : _sub;
                int width = TextRenderer.MeasureText(g, detail, font, Size.Empty, flags).Width + S(2);
                TextRenderer.DrawText(g, detail, font, new Rectangle(right - width, 0, width, h),
                    !item.Enabled ? disabled : item.Checked || item.NewEntry ? accent : p.Sub, flags | TextFormatFlags.Right);
                right -= width + S(6);
            }
            TextRenderer.DrawText(g, item.Text, _label, new Rectangle(S(38), 0, right - S(38), h), ink,
                flags | TextFormatFlags.EndEllipsis);
        }

        private void DisposeFonts()
        {
            if (_label != null) _label.Dispose();
            if (_sub != null) _sub.Dispose();
            if (_icon != null) _icon.Dispose();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) DisposeFonts();
            base.Dispose(disposing);
        }
    }
}
