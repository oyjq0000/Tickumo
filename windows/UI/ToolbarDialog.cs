using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed class ToolbarDialog : ThemedDialog
    {
        private readonly CheckedListBox _list;
        private readonly List<string> _keys = new List<string>();
        private readonly RoundButton _up, _down;
        private readonly Label _hint;

        internal ToolbarDialog() : base("自定义月历工具栏", 400, 426)
        {
            ShowInTaskbar = false;
            Controls.Add(new Label { Text = "勾选常用入口，选中一项后可调整顺序。「更多」始终保留。",
                Font = _fSub, ForeColor = P.Sub, AutoSize = true, Location = new Point(Scale(21), Scale(53)) });
            _list = new CheckedListBox
            {
                AccessibleName = "月历工具栏入口", CheckOnClick = true, Font = _fText, BackColor = P.BtnBg,
                ForeColor = P.Text, BorderStyle = BorderStyle.None, IntegralHeight = false,
                Location = new Point(Scale(22), Scale(85)), Size = new Size(Scale(237), Scale(244))
            };
            Controls.Add(_list);
            _up = ButtonAt("上移", 277, 85, 100, false, delegate { MoveRow(-1); });
            _down = ButtonAt("下移", 277, 128, 100, false, delegate { MoveRow(1); });
            ButtonAt("显示 / 隐藏", 277, 171, 100, false, delegate
            {
                int i = _list.SelectedIndex;
                if (i >= 0) _list.SetItemChecked(i, !_list.GetItemChecked(i));
            });
            _hint = new Label { Font = _fSub, ForeColor = P.Sub, Size = new Size(Scale(360), Scale(24)),
                Location = new Point(Scale(20), Scale(337)), Text = "「回到今天」未固定时，翻月后会出现在月份旁。" };
            Controls.Add(_hint);
            ButtonAt("恢复默认", 22, 377, 94, false, delegate { LoadOrder(CalendarToolbar.Default); });
            ButtonAt("取消", 211, 377, 76, false, delegate { Close(); });
            ButtonAt("应用", 299, 377, 78, true, delegate { ApplyOrder(); });
            _list.SelectedIndexChanged += delegate
            {
                _up.Enabled = _list.SelectedIndex > 0;
                _down.Enabled = _list.SelectedIndex >= 0 && _list.SelectedIndex < _keys.Count - 1;
            };
            _list.ItemCheck += delegate(object sender, ItemCheckEventArgs e)
            {
                if (_keys[e.Index] == "more") e.NewValue = CheckState.Checked;
            };
            LoadOrder(Settings.ToolbarOrder);
        }

        private RoundButton ButtonAt(string title, int x, int y, int width, bool primary, EventHandler click)
        {
            var button = NewBtn(title, width, primary);
            button.Location = new Point(Scale(x), Scale(y));
            button.Click += click;
            Controls.Add(button);
            return button;
        }

        private void LoadOrder(string order)
        {
            _list.Items.Clear();
            _keys.Clear();
            var active = CalendarToolbar.Normalize(order).Split(',');
            // 两项默认布局里勾回「新建」时，直接放在「更多」之前。
            _keys.AddRange(order == CalendarToolbar.Default
                ? CalendarToolbar.PreviousDefault.Split(',') : active);
            _keys.AddRange(CalendarToolbar.Keys.Except(_keys).ToArray());
            foreach (var key in _keys) _list.Items.Add(CalendarToolbar.Label(key), active.Contains(key));
            _list.SelectedIndex = 0;
        }

        private void MoveRow(int direction)
        {
            int from = _list.SelectedIndex, to = from + direction;
            if (from < 0 || to < 0 || to >= _keys.Count) return;
            var key = _keys[from];
            bool active = _list.GetItemChecked(from);
            _list.Items.RemoveAt(from);
            _keys.RemoveAt(from);
            _keys.Insert(to, key);
            _list.Items.Insert(to, CalendarToolbar.Label(key));
            _list.SetItemChecked(to, active);
            _list.SelectedIndex = to;
            _list.Focus();
        }

        private void ApplyOrder()
        {
            string old = Settings.ToolbarOrder;
            Settings.ToolbarOrder = string.Join(",", _keys.Where((key, i) => _list.GetItemChecked(i)));
            lock (CalendarSync.SelectionGate)
            {
                if (!Settings.TrySave())
                {
                    Settings.ToolbarOrder = old;
                    _hint.Text = "设置保存失败，请检查目录权限后再试。";
                    _hint.ForeColor = P.Red;
                    return;
                }
            }
            DialogResult = DialogResult.OK;
        }
    }
}
