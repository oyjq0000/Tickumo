using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace ChinaClock
{
    // 「关于与更新」页：版本与检查更新、开机自启、官网入口，以及各处的位置重置和恢复默认。
    internal sealed partial class SettingsForm
    {
        internal const int AboutPage = 5; // --settings:5 直开本页；导航最后一项
        private readonly AppUpdates _updates;
        private Label _aboutVersion;
        private RoundButton _aboutCheck;
        private CheckBox _cbAutoUpdate, _cbAutoStart;
        private UpdateDialog _updateDialog;

        // 导航底部只有版本号。换肤时重建，颜色和字体跟着主题走。
        private void AddNavFooter()
        {
            while (_nav.Controls.Count > 0)
            {
                Control old = _nav.Controls[0];
                _nav.Controls.RemoveAt(0);
                old.Dispose();
            }
            _nav.Controls.Add(new Label {
                Bounds = new Rectangle(0, _nav.Height - Scale(12) - Scale(24), _nav.Width, Scale(24)),
                Text = UpdateVersionText(), Font = _fDesc, ForeColor = P.Sub,
                TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Default
            });
        }

        private void UpdatesChanged()
        {
            if (IsDisposed || Disposing) return;
            _nav.Invalidate();
            RefreshAbout();
        }

        internal static string UpdateVersionText()
        {
            return "v" + BuildVersion.Number + (BuildVersion.Label.EndsWith("-preview", StringComparison.Ordinal) ? "  预览版" : "");
        }

        // 预览版把同版本号的正式版也算作可更新（见 AppRelease.NewerThan）。这时说「正式版已发布」，
        // 免得当前版本和「发现的新版本」是同一个版本号。
        internal static string ReleaseNotice(string tag)
        {
            bool preview = BuildVersion.Label.EndsWith("-preview", StringComparison.Ordinal);
            return preview && tag == "v" + BuildVersion.Number ? "正式版 " + tag + " 已发布" : "发现新版本 " + tag;
        }

        internal static void OpenLink(string url)
        {
            try { Process.Start(url); }
            catch (Exception) { MessageBox.Show("无法打开链接，请在浏览器中访问\n" + url, Brand.DisplayName); }
        }

        // ---------- 页 5 关于与更新 ----------

        private void BuildAbout()
        {
            AddPageTitle("关于与更新");
            _aboutCheck = NewButton("检查更新", Scale(104), false);
            _aboutCheck.Click += delegate { ShowUpdateDialog(); };
            _aboutVersion = _sheet.AddRow("当前版本", _aboutCheck, status: "");

            _cbAutoUpdate = NewCheck(_updates.State.Automatic);
            _sheet.AddRow("自动检查更新", _cbAutoUpdate, "每天在后台检查一次。发现新版本时，「关于与更新」旁会出现圆点，下载前仍需确认。");
            _cbAutoUpdate.CheckedChanged += delegate { SetAutoUpdate(_cbAutoUpdate.Checked); };

            _cbAutoStart = NewCheck(ClockForm.IsAutoStart());
            _cbAutoStart.AccessibleName = "开机自启";
            _sheet.AddRow("开机自启", _cbAutoStart);
            _cbAutoStart.CheckedChanged += delegate { SetAutoStart(_cbAutoStart.Checked); };

            RoundButton site = NewButton("打开", Scale(96), false);
            site.AccessibleName = "打开官网";
            _sheet.AddRow("官网", site);
            site.Click += delegate { OpenLink(AppRelease.Site); };

            RoundButton reset = NewButton("重置", Scale(96), false);
            reset.AccessibleName = "重置";
            _sheet.AddRow("重置", reset, "可单独重置窗口位置，也可以恢复全部设置。选择并确认后才会生效。");
            reset.Click += delegate
            {
                CommitCalendarFont();
                using (var dialog = new ResetDialog(_clock, Retheme)) dialog.ShowDialog(this);
            };
            RefreshAbout();
        }

        // 开机自启的开关只写注册表里的启动项；自动检查更新同理，只写 updates.json。
        private void SetAutoStart(bool value)
        {
            if (_building || ClockForm.IsAutoStart() == value) return;
            ClockForm.SetAutoStart(value);
        }

        private void ShowUpdateDialog()
        {
            if (_updateDialog != null || _updates.Installing || _updates.Checking) return;
            // 本次运行已获取新版时直接看详情。重启后缓存只有版本号，需主动检查才取回日志和校验信息。
            if (_updates.Latest == null || !_updates.Latest.NewerThan(BuildVersion.Label)) _updates.Check(true);
            using (var dialog = new UpdateDialog(_updates))
            {
                _updateDialog = dialog;
                try
                {
                    // 只在安装包校验通过且更新进程已接手后退出。先结束模态循环，再关闭主窗。
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    Close();
                    if (_clock != null && !_clock.IsDisposed) _clock.Close();
                }
                finally { _updateDialog = null; }
            }
        }

        private void SetAutoUpdate(bool value)
        {
            if (_building || _updates.State.Automatic == value) return;
            _updates.State.SetAutomatic(value);
            if (!_updates.Save()) _updates.State.SetAutomatic(!value);
            _cbAutoUpdate.Checked = _updates.State.Automatic;
            _updates.Refresh();
        }

        private void RefreshAbout()
        {
            if (_page != AboutPage || _aboutVersion == null || _aboutVersion.IsDisposed) return;
            var u = _updates;
            string tag = u.Latest != null && u.Latest.NewerThan(BuildVersion.Label) ? u.Latest.Tag :
                u.Latest == null && u.State.Available ? u.State.Known : null;
            string detail;
            bool highlight = false;
            if (tag != null)
            {
                if (tag == u.State.Skipped) detail = "已跳过 " + tag;
                else if (tag == u.State.Later && u.State.RemindAt > DateTime.UtcNow.Ticks) detail = "明天提醒 " + tag;
                else { detail = ReleaseNotice(tag); highlight = true; }
            }
            else if (u.Status != null) detail = "更新检查失败";
            else if (u.Latest != null) detail = "暂无新版本";
            else detail = u.CheckTime == "尚未检查" ? "尚未检查更新" : "上次检查 " + u.CheckTime;
            _aboutVersion.Text = UpdateVersionText() + " · " + detail;
            _aboutVersion.ForeColor = highlight ? P.Link : P.Sub;
            _aboutCheck.Enabled = !u.Installing && !u.Checking;
            _aboutCheck.Text = u.Installing ? "正在更新…" : u.Checking ? "正在检查…" :
                tag != null ? "查看更新" : u.Latest == null && u.Status == null ? "检查更新" : "重新检查";
            _aboutCheck.AccessibleName = _aboutCheck.Text;
            _aboutCheck.Invalidate();
        }
    }
}
