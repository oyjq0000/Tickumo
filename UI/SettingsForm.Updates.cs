using System;
using System.Drawing;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed partial class SettingsForm
    {
        internal const int UpdateShortcut = 8;
        private readonly AppUpdates _updates;
        private RoundButton _checkUpdates;

        private void AddUpdateButton(int startPage)
        {
            _checkUpdates = NewButton("检查更新", _nav.Width - Scale(44), false);
            _checkUpdates.Location = new Point(Scale(22), _nav.Height - Scale(66));
            _checkUpdates.TabStop = true;
            _checkUpdates.AccessibleRole = AccessibleRole.PushButton;
            _checkUpdates.Click += delegate { ShowUpdates(); };
            _nav.Controls.Add(_checkUpdates);
            _nav.Controls.Add(new Label {
                Bounds = new Rectangle(0, _checkUpdates.Bottom + Scale(3), _nav.Width, Scale(24)),
                Text = UpdateDialog.VersionText(), Font = _fDesc, ForeColor = P.Sub,
                TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Default
            });
            _updates.Changed += RefreshUpdateButton;
            RefreshUpdateButton();
            if (startPage == UpdateShortcut) Shown += delegate { BeginInvoke((MethodInvoker)ShowUpdates); };
        }

        private void RefreshUpdateButton()
        {
            if (IsDisposed || Disposing) return;
            _checkUpdates.Text = _updates.State.Notify(DateTime.UtcNow.Ticks) ? "发现新版本" : "检查更新";
            _checkUpdates.AccessibleName = _checkUpdates.Text;
            _checkUpdates.Invalidate();
        }

        private void ShowUpdates()
        {
            if (IsDisposed || Disposing || !Visible || !Enabled) return;
            FlushText();
            CommitCalendarFont();
            CloseCalendarPreview();
            using (var dialog = new UpdateDialog(_updates))
            {
                // End the modal message loop before shutting down the owner and clock.
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
            }
            Close();
            _clock.Close();
        }
    }
}
