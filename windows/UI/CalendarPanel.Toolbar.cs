using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed partial class CalendarPanel
    {
        internal ClockForm HostClock;
        private List<string> _tools = new List<string>();
        private readonly List<Rectangle> _toolBounds = new List<Rectangle>();
        private int _focusTool = -1;
        private Rectangle _openTool;

        private int ToolAt(Point p) { return _toolBounds.FindIndex(r => r.Contains(p)); }

        private string ToolHint(string key)
        {
            if (key == "add") return "新建日程、生日或倒数日  ·  " + _selected.ToString("M月d日");
            if (key == "widgets") return "管理桌面组件";
            if (key == "more") return _tools.Contains("add") || _tools.Contains("quick")
                ? "更多操作与工具栏设置" : "新建日程、生日与倒数日等";
            if (key == "recent" && _pickMode == 3) return "返回月历";
            return CalendarToolbar.Label(key);
        }

        private void DrawToolbar(Graphics g, int y)
        {
            int room = _calW - 2 * _pad;
            _toolBounds.Clear();
            int width = _tools.Sum(k => Scale(CalendarToolbar.Width(k)));
            int x = _calX + _pad;
            bool compact = _tools.Count == 3 && _tools[0] == "recent" && _tools[1] == "add" && _tools[2] == "more";
            for (int i = 0; i < _tools.Count; i++)
            {
                string key = _tools[i];
                int w = Scale(CalendarToolbar.Width(key));
                int gap = _tools.Count == 1 ? (room - width) / 2 : (room - width) * i / (_tools.Count - 1);
                // 勾回「新建」时仍与「更多」靠右成组，保留原有的命中高度。
                if (compact && i == 1) gap = room - width - Scale(8);
                var r = new Rectangle(x + gap, y, w, Scale(28));
                _toolBounds.Add(r);
                x += w;
                bool hot = _hot == 40 + i || r == _openTool;
                if (key != "add" && key != "widgets" && key != "more")
                    DrawMiniButton(g, r, key == "recent" && _pickMode == 3 ? "返回月历" : CalendarToolbar.Label(key), hot);
                else
                    DrawToolIcon(g, r, key, hot);
                if (_focusTool == i)
                    using (var pen = new Pen(AccentInk, Scale(1)))
                    using (var outline = RoundedPath(Rectangle.Inflate(r, Scale(2), Scale(2)), Scale(8)))
                        g.DrawPath(pen, outline);
            }
        }

        private void DrawToolIcon(Graphics g, Rectangle r, string key, bool hot)
        {
            bool add = key == "add";
            Color fg = _cText;
            if (hot) FillHover(g, r);
            int cx = r.Left + Scale(20), cy = r.Top + r.Height / 2;
            if (key == "more")
            {
                int d = Scale(4);
                using (var brush = new SolidBrush(fg))
                    for (int n = -1; n <= 1; n++)
                        g.FillEllipse(brush, r.Left + r.Width / 2 + n * Scale(7) - d / 2, cy - d / 2, d, d);
                return;
            }
            if (add)
            {
                using (var pen = new Pen(fg, Math.Max(1f, 1.4f * _s)))
                {
                    g.DrawLine(pen, cx - Scale(6), cy, cx + Scale(6), cy);
                    g.DrawLine(pen, cx, cy - Scale(6), cx, cy + Scale(6));
                }
            }
            else
                using (var pen = new Pen(fg, Math.Max(1, _s)))
                    for (int i = 0; i < 4; i++)
                        g.DrawRectangle(pen, cx - Scale(6) + (i % 2) * Scale(7),
                            cy - Scale(6) + (i / 2) * Scale(7), Scale(5), Scale(5));
            var label = new Rectangle(r.Left + Scale(28), r.Y, r.Width - Scale(34), r.Height);
            TextRenderer.DrawText(g, CalendarToolbar.Label(key), _fFoot, label, fg,
                TextFormatFlags.NoPadding | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (_fontPreview || _tools.Count == 0) return base.ProcessCmdKey(ref msg, key);
            if (key == Keys.Tab || key == (Keys.Shift | Keys.Tab))
            {
                _focusTool += key == Keys.Tab ? 1 : -1;
                if (_focusTool >= _tools.Count) _focusTool = -1;
                if (_focusTool < -1) _focusTool = _tools.Count - 1;
                Invalidate();
                return true;
            }
            if (key == (Keys.Control | Keys.N)) { RunTool("quick", Rectangle.Empty); return true; }
            if (_focusTool >= 0 && _focusTool < _tools.Count)
            {
                if (key == Keys.Enter || key == Keys.Space)
                {
                    RunTool(_tools[_focusTool], _toolBounds[_focusTool]);
                    return true;
                }
                if (key == Keys.Left || key == Keys.Right)
                {
                    _focusTool = (_focusTool + (key == Keys.Left ? -1 : 1) + _tools.Count) % _tools.Count;
                    Invalidate();
                    return true;
                }
                if (key == Keys.Escape) { _focusTool = -1; Invalidate(); return true; }
            }
            return base.ProcessCmdKey(ref msg, key);
        }

        private void RunTool(string key, Rectangle anchor)
        {
            if (_editOpen || _fontPreview) return;
            _tipPanel.SetToolTip(this, "");
            if (key == "recent") { ToggleList(); return; }
            if (key == "today") { GoToday(); return; }
            if (key == "add" || key == "occasions" || key == "widgets" || key == "more")
            {
                ShowToolMenu(key, anchor);
                return;
            }
            if (key == "settings" || key == "sync" || key == "preferences" || key == "peek" || key == "quick")
            {
                var clock = HostClock;
                if (clock == null || clock.IsDisposed) return;
                DateTime day = _selected.Date;
                Close();
                clock.BeginInvoke((Action)delegate
                {
                    if (key == "quick") clock.QuickEntryOn(day);
                    else if (key == "peek") clock.PeekFromPanel();
                    else clock.NavigateSettings(key == "preferences" ? SettingsForm.DesktopPage
                        : key == "sync" ? SettingsForm.SyncPage : SettingsForm.AppearancePage);
                });
                return;
            }
            _editOpen = true;
            bool wasTopMost = TopMost;
            try
            {
                // 模态期间月历与弹窗同在普通窗口层，保证弹窗在前，切到别的应用时也能整组让开。
                TopMost = false;
                if (key == "custom")
                {
                    using (var f = new ToolbarDialog()) f.ShowDialog(this);
                    _focusTool = _hot = -1;
                }
                else if (key == "manager")
                {
                    using (var f = new AgendaManagerForm()) f.ShowDialog(this);
                }
                else if (key == "birthday" || key == "lunar" || key == "countdown")
                {
                    using (var f = AgendaEditForm.NewForDay(_selected.Date, key == "countdown" ? 4 : key == "lunar" ? 3 : 2))
                    {
                        while (f.ShowDialog(this) == DialogResult.OK)
                        {
                            var edits = new List<AgendaStore.ManagerEdit> { new AgendaStore.ManagerEdit { Item = f.Result } };
                            AgendaStore.EnsureFile();
                            string error = AgendaStore.SaveManagerEdits(edits);
                            if (error == null) { AgendaManagerForm.NotifySaved(edits); break; }
                            MessageBox.Show(this, error, f.Text);
                        }
                    }
                }
            }
            finally
            {
                if (!IsDisposed && !Disposing) TopMost = wasTopMost;
                _editOpen = false;
                RefreshAgenda();
                if (key != "custom" && HostClock != null && !HostClock.IsDisposed) HostClock.UpdateWidgetData();
            }
        }

        private void AddQuickCommand(ThemedMenu menu, Rectangle anchor)
        {
            string date = _selected.ToString(_selected.Year == Now().Year ? "M月d日" : "yyyy年M月d日");
            menu.ActionItem("新建日程", "\uE710", () => RunTool("quick", anchor), date,
                hint: "Ctrl+N", newEntry: true);
        }

        private void AddLunarBirthday(ThemedMenu menu, Rectangle anchor)
        {
            string lunar = CalendarData.Get(_selected).LunarFullText;
            menu.ActionItem("农历生日", "\uE708", () => RunTool("lunar", anchor),
                lunar.Length == 0 ? "超出农历范围" : "每年 " + lunar.TrimStart('闰'),
                hint: lunar.StartsWith("闰", StringComparison.Ordinal) ? "生日按同名的非闰月记录" : "").Enabled = lunar.Length != 0;
        }

        private void AddCreationCommands(ThemedMenu menu, Rectangle anchor, bool full)
        {
            if (full)
            {
                AddQuickCommand(menu, anchor);
                menu.Divider();
            }
            if (full || !_tools.Contains("birthday"))
                menu.ActionItem("公历生日", "\uE787", () => RunTool("birthday", anchor), "每年 " + _selected.ToString("M月d日"));
            AddLunarBirthday(menu, anchor);
            if (full || !_tools.Contains("countdown"))
                menu.ActionItem("倒数日", "\uE916", () => RunTool("countdown", anchor),
                    new WidgetCountdown { Day = _selected }.Distance(Now().Date));
        }

        private void AddMoreCommands(ThemedMenu menu, Rectangle anchor)
        {
            // 以屏幕上实际放得下的按钮为准。即使自定义入口溢出，也不重复列出整组与子项。
            if (!_tools.Contains("add"))
            {
                if (!_tools.Contains("quick")) AddQuickCommand(menu, anchor);
                bool solar = !_tools.Contains("birthday"), countdown = !_tools.Contains("countdown");
                if (!solar && !countdown) AddLunarBirthday(menu, anchor);
                else
                {
                    string label = (solar ? "生日" : "农历生日") + (countdown ? "与倒数日" : "");
                    menu.ActionItem(label, "\uE787", () => RunTool("occasions", anchor), "›");
                }
                menu.Divider();
            }
            foreach (string k in CalendarToolbar.Keys)
            {
                if (k == "add" || k == "quick" || k == "birthday" || k == "countdown") continue;
                if (_tools.Contains(k) || (k == "today" && !NeedsTodayInMenu())) continue;
                string label = k == "sync" ? "日历订阅与同步" : k == "widgets" ? "桌面组件" :
                    k == "recent" && _pickMode == 3 ? "返回月历" : CalendarToolbar.Label(k);
                menu.ActionItem(label, ToolGlyph(k), () => RunTool(k, anchor), k == "widgets" ? "›" : "");
            }
            if (menu.Items.Count > 0) menu.Divider();
            menu.ActionItem("自定义工具栏", "\uE70F", () => RunTool("custom", anchor));
        }

        private ThemedMenu BuildToolMenu(string key, Rectangle anchor)
        {
            var menu = new ThemedMenu(this);
            menu.ResetItems(P, Math.Max(_dpiScale, Math.Min(_s, 1.10f * _dpiScale)));
            if (key == "add" || key == "occasions") AddCreationCommands(menu, anchor, key == "add");
            else if (key == "widgets") AddWidgetCommands(menu, anchor);
            else AddMoreCommands(menu, anchor);
            menu.MeasureMenu();
            return menu;
        }

        private static string ToolGlyph(string key)
        {
            switch (key)
            {
                case "widgets": return "\uECA5";
                case "recent": return "\uE8FD";
                case "today": return "\uE823";
                case "manager": return "\uE9D5";
                case "sync": return "\uE895";
                case "settings": return "\uE713";
                default: return "\uE787";
            }
        }

        private void AddWidgetCommands(ThemedMenu menu, Rectangle anchor)
        {
            var w = Settings.Widgets;
            var enabled = (bool[])w.Enabled.Clone();
            string[] icons = { "\uE823", "\uE916", "\uE787" };
            string shortcut = w.PeekKey == "" || (HostClock != null && HostClock.PeekUnavailable)
                ? "" : "Ctrl+Alt+" + w.PeekKey;
            var commands = new ToolStripMenuItem[enabled.Length];
            ToolStripMenuItem peek = null, arrange = null;
            Action refresh = delegate
            {
                int count = enabled.Count(v => v);
                peek.Enabled = count > 0;
                arrange.Enabled = count > 1;
            };
            for (int i = 0; i < commands.Length; i++)
            {
                int index = i;
                commands[i] = menu.ActionItem(DesktopWidgetForm.Names[i], icons[i], delegate
                {
                    enabled[index] = !enabled[index];
                    commands[index].Checked = enabled[index];
                    refresh();
                }, active: enabled[i], keepOpen: true);
            }
            menu.Divider();
            peek = menu.ActionItem("临时查看", "\uE7B3", () => RunTool("peek", anchor), shortcut);
            arrange = menu.ActionItem("排成一列", "\uE8FD", delegate { if (HostClock != null) HostClock.ArrangeWidgets(); },
                hint: "排列后，按住 Shift 拖动任意卡片可移动整组");
            menu.Divider();
            menu.ActionItem("桌面组件设置", "\uE713", () => RunTool("preferences", anchor));
            refresh();

            // 在菜单里连续勾选，收起后一次性刷新窗口，避免新出现的卡片打断菜单焦点。
            menu.Closed += delegate
            {
                if (enabled.SequenceEqual(w.Enabled) || Settings.Widgets != w) return;
                enabled.CopyTo(w.Enabled, 0);
                Settings.Save();
                if (HostClock != null && !HostClock.IsDisposed) HostClock.WidgetChanged();
            };
        }

        private Point ToolMenuPosition(Rectangle anchor, Size size)
        {
            Rectangle work = Screen.FromRectangle(RectangleToScreen(anchor)).WorkingArea;
            Rectangle calendar = CalendarScreenBounds;
            Rectangle button = RectangleToScreen(anchor);
            int x = button.Left + (button.Width - size.Width) / 2;
            if (calendar.Width >= size.Width + 2 * _pad)
                x = Math.Max(calendar.Left + _pad, Math.Min(calendar.Right - _pad - size.Width, x));
            int gap = Scale(5);
            int y = button.Top - gap - size.Height;
            if (y < work.Top && button.Bottom + gap + size.Height <= work.Bottom) y = button.Bottom + gap;
            return PointToClient(new Point(Math.Max(work.Left, Math.Min(work.Right - size.Width, x)),
                Math.Max(work.Top, Math.Min(work.Bottom - size.Height, y))));
        }

        private ContextMenuStrip ShowToolMenu(string key, Rectangle anchor)
        {
            var menu = BuildToolMenu(key, anchor);
            _pinMenuOpen = true;
            _openTool = anchor;
            Invalidate(anchor);
            menu.Closed += delegate(object sender, ToolStripDropDownClosedEventArgs e)
            {
                _pinMenuOpen = false;
                _openTool = Rectangle.Empty;
                Invalidate(anchor);
                if (!IsHandleCreated) { menu.Dispose(); return; }
                BeginInvoke((Action)delegate
                {
                    menu.Dispose();
                    if (e.CloseReason == ToolStripDropDownCloseReason.AppFocusChange && !ContainsFocus &&
                        !_editOpen && !_pinMenuOpen && Form.ActiveForm != this) Close();
                });
            };
            menu.Show(this, ToolMenuPosition(anchor, menu.Size), ToolStripDropDownDirection.BelowRight);
            return menu;
        }
    }
}
