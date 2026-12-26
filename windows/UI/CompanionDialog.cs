using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace ChinaClock
{
    // 「桌面伙伴」弹窗：活跃度和自定义形象。显示开关在设置窗的「桌面」页上。
    internal sealed class CompanionDialog : RowDialog
    {
        private readonly ClockForm _clock;
        private ComboBox _cboCompanionActivity;

        internal CompanionDialog(ClockForm clock) : base("桌面伙伴", 460, 196)
        {
            _clock = clock;
            Build();
        }

        private void Build()
        {
            _building = true;
            try
            {
                _cboCompanionActivity = NewCombo(Scale(160), Settings.CompanionActivity,
                    new[] { "安静 · 2 分钟", "标准 · 45 秒", "活泼 · 30 秒" });
                _cboCompanionActivity.AccessibleName = "伙伴活跃度";
                AddRow("活跃度", "控制待机时自动做小动作的间隔", _cboCompanionActivity, false);

                var buttons = new Panel { Size = new Size(Scale(218), Scale(36)), BackColor = P.Back };
                RoundButton open = NewButton("打开目录", Scale(104), false);
                RoundButton reload = NewButton("重新加载", Scale(104), false);
                reload.Location = new Point(open.Width + Scale(10), 0);
                buttons.Controls.Add(open);
                buttons.Controls.Add(reload);
                AddRow("自定义形象", "替换人物图片与动作", buttons, false);
                open.Click += delegate
                {
                    try { Process.Start("explorer.exe", "\"" + CompanionArt.EnsureExternalDirectory() + "\""); }
                    catch { MessageBox.Show(this, "无法打开资源目录，请检查系统文件管理器。", Brand.DisplayName); }
                };
                reload.Click += delegate
                {
                    try
                    {
                        CompanionArt.EnsureExternalDirectory();
                        string result = _clock != null && !_clock.IsDisposed
                            ? _clock.ReloadCompanionArt() : "目录已就绪；开启桌面伙伴后会自动加载";
                        MessageBox.Show(this, result, Brand.DisplayName);
                    }
                    catch { MessageBox.Show(this, "资源加载失败，已保留当前形象。请按 README.txt 检查文件格式。", Brand.DisplayName); }
                };
                FinishSheet();
            }
            finally { _building = false; }
        }

        protected override void Apply()
        {
            if (_building) return;
            if (_cboCompanionActivity.SelectedIndex >= 0)
                Settings.CompanionActivity = _cboCompanionActivity.SelectedIndex;
            Settings.Save();
            if (_clock != null && !_clock.IsDisposed) _clock.RefreshSettings();
        }
    }
}
