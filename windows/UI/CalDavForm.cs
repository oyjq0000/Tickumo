using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace ChinaClock
{
    // CalDAV 设置弹窗。按状态分两段：没配置、也没测试过时只有地址、账号、密码和两个查找按钮；
    // 测试成功或已有配置时才出现「只读订阅 / 双向同步」两个下拉和保存，已保存配置后才有立即同步、断开连接。
    internal sealed class CalDavForm : ThemedDialog
    {
        private const int DialogWidth = 536;
        private readonly TextBox _endpoint, _account, _password;
        private readonly ComboBox _subscription, _writer;
        private readonly Label _subLabel, _writerLabel, _note, _feedback;
        private readonly RoundButton _test, _create, _save, _sync, _disconnect;
        private CalDavProfile _tested;
        private string _approval;

        public CalDavForm() : base("CalDAV · iCloud 日历", DialogWidth, 436)
        {
            CalDavProfile profile = Settings.CalDav;
            LabelAt("iCloud 请用 Apple 账户和应用专用密码。其他服务请填 HTTPS CalDAV 地址。", 16, 46, 504, 36);
            _endpoint = TextAt("服务器地址", profile.IsConfigured ? profile.Endpoint : CalDavProfile.ICloudEndpoint, 88, false);
            _account = TextAt("账号", profile.Account, 124, false);
            _password = TextAt("密码", "", 160, true);
            _test = ButtonAt("测试并查找日历", 128, 128, 196, false, Discover);
            _create = ButtonAt("创建「刻豆」日历", 268, 140, 196, false, CreateCalendar);
            _subscription = ChoiceAt("只读订阅", 240);
            _subLabel = FieldLabel(_subscription);
            _writer = ChoiceAt("双向同步", 278);
            _writerLabel = FieldLabel(_writer);
            _note = LabelAt("双向同步只选专用「刻豆」日历。订阅只显示在月历和近期日程中。", 16, 316, 504, 20);
            _feedback = LabelAt(profile.IsConfigured ? CalDavSync.Status : "输入账号和密码，测试连接后选择日历。", 16, 341, 504, 48);
            _save = ButtonAt("保存配置", 16, 92, 391, true, SaveProfile);
            _sync = ButtonAt("立即同步", 119, 92, 391, false, SyncNow);
            _disconnect = ButtonAt("断开连接", 222, 92, 391, false, Disconnect);
            _endpoint.TextChanged += CredentialsChanged;
            _account.TextChanged += CredentialsChanged;
            _password.TextChanged += CredentialsChanged;
            ShowSaved(profile);
        }

        private Label LabelAt(string text, int x, int y, int width, int height)
        {
            var label = new Label { Text = text, Font = _fSub, ForeColor = P.Sub, AutoEllipsis = true };
            label.SetBounds(Scale(x), Scale(y), Scale(width), Scale(height));
            Controls.Add(label);
            return label;
        }

        private Label FieldLabel(Control field)
        {
            var label = LabelAt(field.AccessibleName, 16, 0, 105, 24);
            label.Font = _fText;
            label.ForeColor = P.Text;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.Top = field.Top + field.Height / 2 - label.Height / 2;
            return label;
        }

        private TextBox TextAt(string title, string value, int y, bool password)
        {
            var text = new TextBox { Text = value, UseSystemPasswordChar = password, AccessibleName = title };
            if (password && Settings.CalDav.IsConfigured) text.AccessibleDescription = "保持空白可使用已保存的密码";
            Panel box = NewTextWrap(text, Scale(392), Scale(28));
            box.AccessibleName = title;
            box.Location = new Point(Scale(128), Scale(y));
            FieldLabel(box);
            Controls.Add(box);
            return text;
        }

        private ComboBox ChoiceAt(string title, int y)
        {
            var box = new RoundComboBox(P, Scale(30)) { AccessibleName = title, Font = _fText };
            box.SetBounds(Scale(128), Scale(y), Scale(392), Scale(30));
            Controls.Add(box);
            return box;
        }

        // 测试成功或输入仍与已保存配置一致时才显示日历下拉和保存；已保存配置后才有立即同步、断开连接。
        private void UpdateLayout()
        {
            CalDavProfile saved = Settings.CalDav;
            bool configured = saved.IsConfigured;
            bool choices = _tested != null || (configured && InputsMatch(saved));
            foreach (Control c in new Control[] { _subLabel, _subscription, _writerLabel, _writer, _note, _save }) c.Visible = choices;
            _sync.Visible = _disconnect.Visible = configured;
            _test.Primary = !choices;
            _test.Invalidate();
            _disconnect.TextC = P.Red;
            int feedbackY = choices ? 341 : 236, x = 16;
            _feedback.SetBounds(Scale(16), Scale(feedbackY), Scale(504), Scale(48));
            if (!choices && !configured) { ResizeTo(DialogWidth, feedbackY + 48 + 16); return; }
            int buttonsY = feedbackY + 50;
            if (choices) { _save.Location = new Point(Scale(x), Scale(buttonsY)); x += 92 + 11; }
            _sync.Location = new Point(Scale(x), Scale(buttonsY));
            x += 92 + 11;
            _disconnect.Location = new Point(Scale(x), Scale(buttonsY));
            ResizeTo(DialogWidth, buttonsY + 45);
        }

        private RoundButton ButtonAt(string text, int x, int width, int y, bool primary, Action click)
        {
            RoundButton button = NewBtn(text, width, primary);
            button.Location = new Point(Scale(x), Scale(y));
            button.Click += delegate { click(); };
            Controls.Add(button);
            return button;
        }

        private void ShowSaved(CalDavProfile profile)
        {
            SetChoices(_subscription, profile.SubscriptionUrl, "已保存的订阅日历");
            SetChoices(_writer, profile.WriteUrl, "已保存的专用日历");
            UpdateLayout();
        }

        private static void SetChoices(ComboBox box, string savedUrl, string savedLabel)
        {
            box.Items.Clear();
            box.Items.Add(new CalDavCalendar { Url = "", Name = "关闭" });
            if (savedUrl.Length > 0) box.Items.Add(new CalDavCalendar { Url = savedUrl, Name = savedLabel });
            box.SelectedIndex = box.Items.Count - 1;
        }

        private void CredentialsChanged(object sender, EventArgs e)
        {
            _tested = null;
            _approval = null;
            var saved = Settings.CalDav;
            if (InputsMatch(saved)) ShowSaved(saved);
            else ShowSaved(CalDavProfile.Empty);
        }

        private bool InputsMatch(CalDavProfile profile)
        {
            return _endpoint.Text.Trim() == profile.Endpoint && _account.Text.Trim() == profile.Account
                && _password.Text.Length == 0;
        }

        private CalDavProfile Credentials()
        {
            string endpoint = _endpoint.Text.Trim(), account = _account.Text.Trim();
            if (endpoint.Length == 0 || account.Length == 0) throw new InvalidOperationException("请填写服务器地址和账号。");
            if (InputsMatch(Settings.CalDav)) return Settings.CalDav;
            if (_password.Text.Length == 0) throw new InvalidOperationException("请填写密码或应用专用密码。");
            string enc = DpCred.Protect(_password.Text);
            if (enc.Length == 0) throw new InvalidOperationException("Windows 无法加密凭据。");
            return new CalDavProfile(endpoint, account, enc, "", "", "");
        }

        private void Discover()
        {
            CalDavProfile entered;
            try { entered = Credentials(); }
            catch (InvalidOperationException ex) { Warn(ex.Message); return; }
            Run("正在查找日历…", delegate { return CalDavSync.Client(entered).Discover(); }, delegate(List<CalDavCalendar> found)
            {
                UpdateChoices(found, entered, "");
                _feedback.Text = "连接成功，找到 " + found.Count + " 个日历。选择后保存配置。";
            });
        }

        private void CreateCalendar()
        {
            if (Settings.FeishuEnabled) { Warn(CalendarSync.FeishuActive); return; }
            CalDavProfile entered;
            try { entered = _tested ?? Credentials(); }
            catch (InvalidOperationException ex) { Warn(ex.Message); return; }
            string selectedRead = ((CalDavCalendar)_subscription.SelectedItem).Url;
            string created = "";
            Run("正在查找或创建专用日历…", delegate
            {
                CalDavClient client = CalDavSync.Client(entered);
                List<CalDavCalendar> found = client.Discover();
                CalDavCalendar calendar = found.Find(IsDedicated);
                if (calendar == null)
                {
                    try { calendar = client.CreateCalendar(Brand.DisplayName); }
                    catch (CalDavException ex)
                    {
                        if (ex.StatusCode == 403 || ex.StatusCode == 405 || ex.StatusCode == 501)
                            throw new InvalidOperationException("该服务未开放创建日历。请在服务端新建「刻豆」日历，再测试并查找。");
                        throw;
                    }
                    found.Add(calendar);
                }
                created = calendar.Url;
                return found;
            }, delegate(List<CalDavCalendar> found)
            {
                UpdateChoices(found, entered, created);
                foreach (CalDavCalendar calendar in _subscription.Items)
                    if (calendar.Url == selectedRead) { _subscription.SelectedItem = calendar; break; }
                _feedback.Text = "已选专用日历，保存配置即可启用双向同步。";
            });
        }

        private void UpdateChoices(List<CalDavCalendar> found, CalDavProfile tested, string selectWrite)
        {
            CalDavProfile previous = Settings.CalDav;
            bool sameAccount = tested.Endpoint == previous.Endpoint && tested.Account == previous.Account;
            if (selectWrite.Length == 0 && sameAccount) selectWrite = previous.WriteUrl;
            string selectRead = sameAccount ? previous.SubscriptionUrl : "";
            SetChoices(_subscription, "", "");
            SetChoices(_writer, "", "");
            foreach (CalDavCalendar calendar in found)
            {
                int readIndex = _subscription.Items.Add(calendar);
                if (calendar.Url == selectRead) _subscription.SelectedIndex = readIndex;
                if (IsDedicated(calendar) || (calendar.CanWrite && calendar.Url == selectWrite))
                {
                    int writeIndex = _writer.Items.Add(calendar);
                    if (calendar.Url == selectWrite) _writer.SelectedIndex = writeIndex;
                }
            }
            _tested = tested;
            UpdateLayout();
        }

        private static bool IsDedicated(CalDavCalendar calendar)
        {
            return calendar.CanWrite && (calendar.Name == Brand.DisplayName
                || calendar.Name.Equals(Brand.EnglishName, StringComparison.OrdinalIgnoreCase));
        }

        private void SaveProfile()
        {
            CalDavProfile old = Settings.CalDav;
            CalDavProfile tested = _tested;
            if (tested == null && !InputsMatch(old))
            {
                Warn("请先测试连接并选择日历。");
                return;
            }
            CalDavProfile credentials = tested ?? old;
            string read = ((CalDavCalendar)_subscription.SelectedItem).Url;
            string write = ((CalDavCalendar)_writer.SelectedItem).Url;
            if (read.Length > 0 && read == write) { Warn("请选择不同的订阅和同步日历。"); return; }
            if (write.Length > 0 && Settings.FeishuEnabled) { Warn(CalendarSync.FeishuActive); return; }
            var profile = new CalDavProfile(credentials.Endpoint, credentials.Account, credentials.PasswordEnc, read, write, "");
            Run("正在保存配置…", delegate
            {
                if (tested != null)
                {
                    CalDavClient client = CalDavSync.Client(profile);
                    if (write.Length > 0) client.ReadAll(write);
                    if (read.Length > 0)
                    {
                        DateTime now = DateTime.UtcNow;
                        client.ReadExpanded(read, now.AddDays(-1), now.AddDays(1));
                    }
                }
                return CalDavSync.SaveProfile(profile);
            }, delegate(CalDavProfile saved)
            {
                _password.Clear();
                _tested = null;
                ShowSaved(saved);
                _approval = null;
                if (CalDavSync.ApplyUi != null) CalDavSync.ApplyUi();
                _feedback.Text = CalDavSync.WriteBlock(saved)
                    ?? (saved.Writes ? "已保存，双向同步时区：" + saved.WriteZoneId : "已保存 CalDAV 配置。");
            });
        }

        private void SyncNow()
        {
            CalDavProfile profile = Settings.CalDav;
            if (!InputsMatch(profile) || ((CalDavCalendar)_subscription.SelectedItem).Url != profile.SubscriptionUrl
                || ((CalDavCalendar)_writer.SelectedItem).Url != profile.WriteUrl)
            {
                Warn("请先保存当前配置。");
                return;
            }
            string approval = _approval;
            if (approval != null && MessageBox.Show(this, "确认应用上一轮提示的删除？请先核对两端日程。",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            bool resume = CalendarSync.UseCalDavWriter && CalendarSync.WritesPaused;
            if (resume && MessageBox.Show(this, CalendarSync.ResumePrompt, "恢复双向同步",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            Run("正在同步…", delegate
            {
                return CalDavSync.SyncNow(approval, profile, resume);
            }, delegate(CalDavRunResult result)
            {
                _approval = result.GuardApproval;
                _feedback.Text = result.Message;
                if (result.Changed && CalDavSync.ApplyUi != null) CalDavSync.ApplyUi();
            });
        }

        private void Disconnect()
        {
            Run("正在断开…", delegate
            {
                CalDavSync.SaveProfile(CalDavProfile.Empty);
                return true;
            }, delegate(bool disconnected)
            {
                _endpoint.Text = CalDavProfile.ICloudEndpoint;
                _account.Clear();
                _password.Clear();
                _tested = null;
                _approval = null;
                ShowSaved(CalDavProfile.Empty);
                _feedback.Text = "已清除连接凭据。";
                if (CalDavSync.ApplyUi != null) CalDavSync.ApplyUi();
            });
        }

        private void Warn(string message)
        {
            _feedback.ForeColor = P.Warning;
            _feedback.Text = message;
        }

        private void Run<T>(string pending, Func<T> operation, Action<T> finished)
        {
            SetBusy(true);
            _feedback.ForeColor = P.Sub;
            _feedback.Text = pending;
            ThreadPool.QueueUserWorkItem(delegate
            {
                T value = default(T);
                string error = null;
                try { value = operation(); }
                catch (Exception ex) { error = CalDavSync.Failure("操作", ex); }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (IsDisposed) return;
                        SetBusy(false);
                        if (error == null) finished(value);
                        else Warn(error);
                    });
                }
                catch (InvalidOperationException) { }
            });
        }

        private void SetBusy(bool busy)
        {
            foreach (Control c in new Control[] { _endpoint, _account, _password, _subscription, _writer,
                _test, _create, _save, _sync, _disconnect }) c.Enabled = !busy;
        }
    }
}
