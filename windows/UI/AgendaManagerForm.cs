using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace ChinaClock
{
    // 日程管理：全量条目列表（徽章=类型/日期/提前提醒），选中后 编辑/删除。
    // 保存走 AgendaStore.SaveManagerEdits 行级合并（审查 T01/T14）：只替换/删除/
    // 追加被明确改动的行，打开窗口期间外部（MCP/飞书/手编）新增的条目与注释、
    // 无法解析的历史行都原样保留，不再用旧快照重建整文件
    internal sealed class AgendaManagerForm : ThemedDialog
    {
        internal static event EventHandler UserAgendaSaved;

        internal static void NotifySaved(List<AgendaStore.ManagerEdit> edits)
        {
            CalendarSync.PushSoon();
            foreach (var edit in edits)
                if (edit.Item != null)
                {
                    try { if (UserAgendaSaved != null) UserAgendaSaved(null, EventArgs.Empty); }
                    catch { }
                    break;
                }
        }
        private Panel _list;
        private readonly ThemedMenu _rowMenu;
        private readonly TextBox _search;
        private readonly RoundButton _clear;
        private RoundButton _edit, _delete;
        private Row _contextRow;
        private int _beforeSearch;
        private string _rowWarning;

        // 只保存从磁盘读取的行。单次编辑作为独立草稿提交。
        private sealed class Row
        {
            public string OrigLine;
            public AgendaItem Cur;
        }

        private List<Row> _rows = new List<Row>();
        private Row _selRow;

        public AgendaManagerForm()
            : base("日程管理", 480, 560)
        {
            ReloadRows();
            // 冲突确认回调（审查 T01）：原始行被外部改动时提示用户决定，不静默覆盖
            AgendaStore._confirmManagerConflict = delegate(List<string> conflicts)
            {
                string names = "";
                foreach (string c in conflicts) { if (names.Length > 0) names += "\n"; names += "· " + c; }
                string msg = "这些日程在本窗口打开期间已被外部修改或删除：\n" + names +
                    "\n\n仍保存时，你的修改将作为新条目追加（不覆盖外部版本）。继续吗？";
                return MessageBox.Show(this, msg, "日程管理", MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Warning) == DialogResult.OK;
            };
            _rowMenu = new ThemedMenu(this);
            _rowMenu.Closed += delegate { _contextRow = null; if (!_list.IsDisposed) _list.Invalidate(true); };
            _search = new TextBox { AccessibleName = "搜索日程标题", MaxLength = 200 };
            var searchBox = NewTextWrap(_search, Scale(304), Scale(32));
            searchBox.Location = new Point(Scale(84), Scale(50));
            Controls.Add(searchBox);
            Controls.Add(new Label { Text = "搜索标题", Font = _fSub, ForeColor = P.Sub,
                TextAlign = ContentAlignment.MiddleLeft, Bounds = new Rectangle(Scale(17), searchBox.Top, Scale(64), searchBox.Height) });
            _clear = NewBtn("清空", 70, false);
            _clear.Enabled = false;
            _clear.Location = new Point(Scale(398), Scale(51));
            _clear.Click += delegate { _search.Clear(); _search.Focus(); };
            Controls.Add(_clear);
            _search.TextChanged += delegate
            {
                bool searching = _search.Text.Trim().Length > 0;
                if (!_clear.Enabled && searching) _beforeSearch = -_list.AutoScrollPosition.Y;
                _clear.Enabled = searching;
                RebuildList();
                if (!searching) _list.AutoScrollPosition = new Point(0, _beforeSearch);
            };
            BuildBottom();
            RebuildList();
        }

        // 从存储层当前状态重建工作行（打开时与每次保存成功后调用——连续保存不丢历史行）
        private void ReloadRows()
        {
            _rows = new List<Row>();
            foreach (AgendaItem it in AgendaStore.AllItems())
                _rows.Add(new Row { OrigLine = it.SourceLine, Cur = it });
            _rowWarning = AgendaStore.RowWarning;
            // 按未筛选的总数确定高度，输入搜索词时窗口和按钮保持原位。
            int listHeight = Math.Max(72, 20 + _rows.Count * 50);
            if (AgendaStore.LoadError != null || _rowWarning != null) listHeight += 48;
            ResizeTo(480, 92 + Math.Min(listHeight, 410) + 58);
        }

        // 关闭时解绑冲突确认回调（避免闭包把已关闭的窗体钉在内存里）
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            AgendaStore._confirmManagerConflict = null;
            base.OnFormClosed(e);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.N)) { DoAdd(); return true; }
            if (keyData == (Keys.Control | Keys.F)) { _search.Focus(); _search.SelectAll(); return true; }
            if (keyData == Keys.Escape && _search.Text.Length != 0) { _search.Clear(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _rowMenu != null) _rowMenu.Dispose();
            base.Dispose(disposing);
        }

        private void SelectRow(Row row)
        {
            _selRow = row;
            _edit.Enabled = _delete.Enabled = row != null;
            if (_list != null) _list.Invalidate(true);
        }

        private void RebuildList()
        {
            SelectRow(null);
            if (_list != null) { Controls.Remove(_list); _list.Dispose(); }
            _list = new DbPanel();
            _list.Location = new Point(Scale(12), Scale(92));
            _list.Size = new Size(ClientSize.Width - Scale(24), ClientSize.Height - Scale(92) - Scale(58));
            _list.AutoScroll = true;
            _list.BackColor = P.Dark ? Color.FromArgb(40, 40, 40) : Color.FromArgb(250, 250, 250);
            Controls.Add(_list);
            _list.BringToFront();
            Color rowBg = _list.BackColor;
            Color rowLine = P.Dark ? Color.FromArgb(60, 60, 60) : Color.FromArgb(224, 224, 224);

            // 读取失败横幅（审查 T02）：为防基于空集覆盖写，禁用增删改并显示原因
            if (AgendaStore.LoadError != null && _rows.Count == 0)
            {
                Label errL = new Label();
                errL.Text = "日程文件读取失败：" + AgendaStore.LoadError + "\n为防数据丢失已禁用修改，请排除占用后重开本窗口。";
                errL.Font = _fSub;
                errL.ForeColor = P.Red;
                errL.BackColor = rowBg;
                errL.AutoSize = false;
                errL.Size = new Size(_list.ClientSize.Width - Scale(24), Scale(72));
                errL.Location = new Point(Scale(16), Scale(16));
                _list.Controls.Add(errL);
            }

            string query = _search.Text.Trim();
            _list.SuspendLayout();
            int shown = 0, top = Scale(8);
            if (_rowWarning != null)
            {
                _list.Controls.Add(new Label {
                    Text = _rowWarning, Font = _fSub, ForeColor = P.Red, BackColor = rowBg,
                    Location = new Point(Scale(16), top), Size = new Size(rowWidth() - Scale(12), Scale(44))
                });
                top += Scale(48);
            }
            for (int i = 0; i < _rows.Count; i++)
            {
                Row r = _rows[i];
                if (r.Cur.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                AgendaItem it = r.Cur;
                Panel row = new DbPanel();
                row.Size = new Size(rowWidth(), Scale(46));
                row.Location = new Point(Scale(10), top + shown * Scale(50));
                row.BackColor = rowBg;
                row.Cursor = Cursors.Hand;
                row.Paint += delegate(object s2, PaintEventArgs e2)
                {
                    Graphics g = e2.Graphics;
                    if (r == (_contextRow ?? _selRow))
                        using (SolidBrush b = new SolidBrush(P.SelBg))
                        using (var path = UiDraw.RoundedPath(new Rectangle(0, 0, row.Width - 1, row.Height - 1), Scale(6)))
                            g.FillPath(b, path);
                    using (Pen pen = new Pen(rowLine))
                        g.DrawLine(pen, Scale(8), row.Height - 1, row.Width - Scale(8), row.Height - 1);
                    PaintRow(g, it);
                };
                row.MouseClick += delegate(object s3, MouseEventArgs me)
                {
                    if (me.Button == MouseButtons.Left) { SelectRow(r); return; }
                    if (me.Button != MouseButtons.Right) return;
                    _contextRow = r;
                    _list.Invalidate(true);
                    _rowMenu.ResetItems(P, _s);
                    AgendaActions.Populate(_rowMenu, it,
                        delegate { DoEdit(r); }, delegate { DoDelete(r); });
                    _rowMenu.Show(this, PointToClient(Cursor.Position));
                };
                row.MouseDoubleClick += delegate(object s3, MouseEventArgs me)
                {
                    if (me.Button == MouseButtons.Left) DoEdit(r);
                };
                _list.Controls.Add(row);
                shown++;
            }
            if (shown == 0 && AgendaStore.LoadError == null)
            {
                Label empty = new Label();
                empty.Text = query.Length == 0 ? "暂无日程，点击「添加」或按 Ctrl+N 新建" : "没有匹配的日程，请换个关键词。";
                empty.Font = _fSub;
                empty.ForeColor = P.Sub;
                empty.BackColor = rowBg;
                empty.TextAlign = ContentAlignment.MiddleCenter;
                empty.SetBounds(0, top, _list.ClientSize.Width, _list.ClientSize.Height - top - Scale(8));
                _list.Controls.Add(empty);
            }
            Label tail = new Label();
            tail.Size = new Size(1, Scale(12));
            tail.Location = new Point(0, top + shown * Scale(50));
            _list.Controls.Add(tail);
            _list.ResumeLayout(true);
        }

        // 行内容：徽章（类型）+ 日期区间（+提前 N 天）｜内容（可带 HH:mm）
        private void PaintRow(Graphics g, AgendaItem it)
        {
            string chip = ChipText(it);
            Color baseC = ChipColor(it);
            Color chipBg = PanelPalette.Blend(_list.BackColor, baseC, P.Dark ? 0.35f : 0.18f);
            int cw = TextRenderer.MeasureText(chip, _fSub).Width + Scale(16);
            DrawChip(g, new Rectangle(Scale(8), Scale(6), cw, Scale(18)), chip, chipBg, baseC);
            string meta = DateText(it) + (it.LeadMinutes < 0 ? "" : it.LeadMinutes == 0 ? "　准时" : "　提前 " + it.LeadMinutes + " 分钟") + (it.AdvanceDays > 0 ? "　提前 " + it.AdvanceDays + " 天" : "");
            string scope = AgendaActions.Scope(it);
            int sw = TextRenderer.MeasureText(scope, _fSub).Width + Scale(10);
            TextRenderer.DrawText(g, scope, _fSub, new Rectangle(rowWidth() - sw, 0, sw - Scale(5), Scale(30)), P.Sub,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            Rectangle rMeta = new Rectangle(Scale(8) + cw + Scale(8), 0, rowWidth() - cw - Scale(16) - sw, Scale(30));
            TextRenderer.DrawText(g, meta, _fText, rMeta, P.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            string body = (it.Time != null ? it.Time + "　" : "") + it.Text;
            Rectangle rBody = new Rectangle(Scale(8), Scale(27), rowWidth() - Scale(16), Scale(16));
            TextRenderer.DrawText(g, body, _fText, rBody, P.Sub,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private int rowWidth() { return _list.Width - Scale(22) - SystemInformation.VerticalScrollBarWidth; }

        private static string ChipText(AgendaItem it)
        {
            if (it.Repeat != "") return it.Repeat;
            if (it.Countdown) return "倒数";
            if (it.LunarMonth > 0) return "农历";
            if (it.SolarMonth > 0) return "每年";
            return it.EndDate > it.Date ? "跨天" : "日程";
        }

        private Color ChipColor(AgendaItem it)
        {
            if (it.Countdown) return P.Accent;
            if (it.LunarMonth > 0) return P.Red;
            if (it.SolarMonth > 0) return P.Good;
            return P.Blue;
        }

        private static string DateText(AgendaItem it)
        {
            if (it.Countdown) return AgendaStore.ItDate(it.Date);
            if (it.LunarMonth > 0) return "农历 " + it.LunarMonth.ToString("00", CultureInfo.InvariantCulture) + "-" + it.LunarDay.ToString("00", CultureInfo.InvariantCulture);
            if (it.SolarMonth > 0) return "每年 " + it.SolarMonth.ToString("00", CultureInfo.InvariantCulture) + "-" + it.SolarDay.ToString("00", CultureInfo.InvariantCulture);
            if (it.EndDate > it.Date) return AgendaStore.ItDate(it.Date) + " ~ " + AgendaStore.ItDate(it.EndDate);
            return AgendaStore.ItDate(it.Date);
        }

        private void BuildBottom()
        {
            int by = ClientSize.Height - Scale(44);
            RoundButton add = NewBtn("添加", 84, false);
            add.TabStop = true;
            add.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
            add.Location = new Point(Scale(12), by);
            add.Click += delegate { DoAdd(); };
            Controls.Add(add);

            _edit = NewBtn("编辑", 84, false);
            _edit.TabStop = true;
            _edit.Anchor = add.Anchor;
            _edit.Location = new Point(Scale(104), by);
            _edit.Click += delegate { DoEdit(); };
            Controls.Add(_edit);

            _delete = NewBtn("删除", 72, false);
            _delete.TabStop = true;
            _delete.Anchor = add.Anchor;
            _delete.Location = new Point(Scale(196), by);
            _delete.Click += delegate { DoDelete(); };
            Controls.Add(_delete);

            RoundButton txt = NewBtn("文本编辑", 96, false);
            txt.Anchor = add.Anchor;
            txt.TabStop = true;
            txt.Location = new Point(_clear.Right - txt.Width, by);
            txt.Click += delegate
            {
                AgendaStore.EnsureFile();
                try
                {
                    Process.Start("notepad.exe", "\"" + AgendaStore.FilePath + "\"");
                    Close(); // 文本改动不在本窗跟踪，关闭后重新打开即见最新
                }
                catch (Exception ex) { MessageBox.Show("打开文本失败：" + ex.Message, "日程管理"); }
            };
            Controls.Add(txt);
            // 关闭走右上角 × 或 Esc，不再放冗余按钮
        }

        // 读取失败时禁用写操作（审查 T02）：防把读失败当成空列表去覆盖文件
        private bool GuardLoadError()
        {
            if (AgendaStore.LoadError == null || _rows.Count > 0) return false;
            MessageBox.Show("日程文件读取失败（" + AgendaStore.LoadError + "），为防数据丢失已暂停修改。", "日程管理");
            return true;
        }

        private void DoAdd()
        {
            if (GuardLoadError()) return;
            using (var f = new AgendaEditForm(null))
            {
                if (f.ShowDialog(this) == DialogResult.OK && f.Result != null)
                    Persist(new AgendaStore.ManagerEdit { Item = f.Result });
            }
        }

        private void DoEdit(Row row = null)
        {
            if (GuardLoadError()) return;
            row = row ?? _selRow;
            if (row == null) { MessageBox.Show(this, "先在列表中选中一条日程（双击可直接编辑）。", "日程管理"); return; }
            var edit = AgendaActions.Prompt(this, row.Cur, row.OrigLine);
            if (edit == null) return;
            Persist(edit);
        }

        private void DoDelete(Row row = null)
        {
            if (GuardLoadError()) return;
            row = row ?? _selRow;
            if (row == null) { MessageBox.Show(this, "先在列表中选中一条日程。", "日程管理"); return; }
            if (MessageBox.Show(this, "删除选中的日程「" + row.Cur.Text + "」？", "日程管理",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            Persist(new AgendaStore.ManagerEdit { OrigLine = row.OrigLine });
        }

        // 失败或取消时保留原列表，不会在下一次操作时重新提交本次草稿。
        private void Persist(AgendaStore.ManagerEdit edit)
        {
            var edits = new List<AgendaStore.ManagerEdit> { edit };
            string err = AgendaStore.SaveManagerEdits(edits);
            if (err != null) { MessageBox.Show(this, err, "日程管理"); return; }
            NotifySaved(edits);
            int top = -_list.AutoScrollPosition.Y;
            ReloadRows();
            // 新条目追加在文件末尾。只在筛选会隐藏它时清空搜索，清空本身就会重建列表。
            bool added = edit.OrigLine == null && edit.Item != null;
            if (added && edit.Item.Text.IndexOf(_search.Text.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
                _search.Clear();
            else
                RebuildList();
            _list.AutoScrollPosition = new Point(0, added ? _list.DisplayRectangle.Height : top);
        }
    }
}
