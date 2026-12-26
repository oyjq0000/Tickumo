using System;
using System.Drawing;
using System.Windows.Forms;

namespace ChinaClock
{
    // 「重置」弹窗（「关于与更新」页）：勾选要重置的项——任务栏时钟、桌面组件和悬浮窗的位置，
    // 或者恢复全部设置。勾完点「重置」才执行。
    internal sealed class ResetDialog : RowDialog
    {
        private const int DialogWidth = 460, DialogHeight = 372;
        private readonly ClockForm _clock;
        private readonly Action _retheme; // 恢复全部设置会改主题和强调色：设置窗跟着换肤
        private CheckBox _clockPosition, _widgetPositions, _overlayPosition, _everything;
        private RoundButton _reset;
        private bool[] _before; // 勾「全部设置」之前三个位置项的状态，取消后还原

        internal ResetDialog(ClockForm clock, Action retheme) : base("重置", DialogWidth, DialogHeight)
        {
            _clock = clock;
            _retheme = retheme;
            Content.Height -= Scale(54); // 底部留一条放「取消」和「重置」
            Build();
        }

        private void Build()
        {
            _building = true;
            try
            {
                _clockPosition = NewCheck(false);
                _clockPosition.AccessibleName = "重置任务栏时钟位置";
                AddRow("任务栏时钟位置", "时钟与任务栏系统时钟错位后重新对位", _clockPosition, false);

                _widgetPositions = NewCheck(false);
                _widgetPositions.AccessibleName = "重置桌面组件位置";
                _widgetPositions.Enabled = Settings.Widgets.Any; // 没有开启的组件时无事可做
                AddRow("桌面组件位置", "恢复默认排列，清除贴边状态", _widgetPositions, false);

                _overlayPosition = NewCheck(false);
                _overlayPosition.AccessibleName = "重置悬浮窗位置";
                AddRow("悬浮窗位置", "桌面伙伴与订阅额度回到屏幕右下角", _overlayPosition, false);

                _everything = NewCheck(false);
                _everything.AccessibleName = "恢复全部设置";
                AddRow("全部设置", "仅重置设置项；保留日程、节假日与同步配置", _everything, true);

                RoundButton cancel = NewButton("取消", Scale(84), false);
                cancel.Location = new Point(ClientSize.Width - Scale(24) - cancel.Width - Scale(12) - Scale(96),
                    ClientSize.Height - Scale(10) - cancel.Height);
                cancel.Click += delegate { Close(); };
                _reset = NewButton("重置", Scale(96), true);
                _reset.Location = new Point(ClientSize.Width - Scale(24) - _reset.Width, ClientSize.Height - Scale(10) - _reset.Height);
                _reset.Click += delegate { Reset(); };
                Controls.Add(cancel);
                Controls.Add(_reset);

                foreach (CheckBox box in new[] { _clockPosition, _widgetPositions, _overlayPosition, _everything })
                    box.CheckedChanged += delegate { UpdateResetButton(); };
                _everything.CheckedChanged += delegate { FollowEverything(); };
                UpdateResetButton();
                FinishSheet();
            }
            finally { _building = false; }
        }

        // 这个弹窗里没有即时保存的项：勾选只在点「重置」时生效。
        protected override void Apply() { }

        private void UpdateResetButton()
        {
            _reset.Enabled = _everything.Checked || _clockPosition.Checked || _widgetPositions.Checked || _overlayPosition.Checked;
        }

        // 「全部设置」包含三个位置：勾上后三项跟着勾上并置灰，取消后还原成勾之前的样子。
        private void FollowEverything()
        {
            if (_building) return;
            CheckBox[] positions = { _clockPosition, _widgetPositions, _overlayPosition };
            if (_everything.Checked)
            {
                _before = new[] { _clockPosition.Checked, _widgetPositions.Checked, _overlayPosition.Checked };
                foreach (CheckBox box in positions) { box.Enabled = false; box.Checked = true; }
            }
            else
            {
                for (int i = 0; i < positions.Length; i++) positions[i].Checked = _before != null && _before[i];
                _clockPosition.Enabled = _overlayPosition.Enabled = true;
                _widgetPositions.Enabled = Settings.Widgets.Any;
            }
        }

        private void Reset()
        {
            bool all = _everything.Checked;
            if (all && MessageBox.Show(this, "恢复默认设置？\n日程、节假日与同步配置会保留。", Brand.DisplayName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            bool widgets = all || _widgetPositions.Checked, overlay = all || _overlayPosition.Checked;
            if (all || _clockPosition.Checked)
            {
                if (_clock != null && !_clock.IsDisposed) _clock.Recalibrate();
            }
            if (widgets)
            {
                Array.Clear(Settings.Widgets.Locations, 0, 3);
                Array.Clear(Settings.Widgets.Devices, 0, 3);
                Settings.Widgets.Column = "012";
            }
            if (overlay)
            {
                Settings.OverlayX = Settings.OverlayY = -1;
                Settings.OverlayPositionSaved = false;
            }
            if (all) Settings.ResetToDefaults(); // 自己会写盘
            else if (widgets || overlay) Settings.Save();
            if (_clock != null && !_clock.IsDisposed)
            {
                // RefreshSettings 已经包含组件同步；只重置组件时不必重开月历面板。
                if (overlay || all) _clock.RefreshSettings();
                else if (widgets) _clock.SyncWidgets();
            }
            if (all && _retheme != null) _retheme();
            Close();
        }
    }
}
