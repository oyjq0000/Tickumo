using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed partial class DesktopWidgetForm
    {
        private readonly Timer _hoverDelay = new Timer { Interval = 350 };
        private readonly ToolTip _preview = new ToolTip { ShowAlways = true, UseAnimation = false, UseFading = false };
        private bool _styling;

        private void ClearPreview()
        {
            _hoverDelay.Stop();
            if (_hoverDay == DateTime.MinValue) return;
            _hoverDay = DateTime.MinValue;
            if (IsHandleCreated) _preview.Hide(this);
            Invalidate();
        }

        private void TrackDate(Point point)
        {
            if (_kind != WidgetKind.Month || _menu.Visible || _folded) return;
            var day = HitDay(point);
            if (day == _hoverDay) return;
            ClearPreview();
            if (day == DateTime.MinValue) return;
            _hoverDay = day;
            _hoverDelay.Start();
            Invalidate();
        }

        internal static string PreviewText(DateTime day, bool titles)
        {
            var rows = AgendaView.Day(day);
            var info = CalendarData.Get(day);
            if (rows.Count == 0 && info.Festival == null && info.TermName == null) return "";
            string text = day.ToString("M月d日") + " · " + info.LunarDateText;
            if (info.Festival != null) text += " · " + info.Festival;
            if (info.OtherFestival != null) text += " · " + info.OtherFestival;
            if (info.TermName != null) text += " · " + info.TermName;
            if (rows.Count > 0) text += " · " + rows.Count + " 项";
            foreach (var row in rows.Take(3))
            {
                string name = row.Text;
                if (name.Length > 24) name = name.Substring(0, 23) + "…";
                text += Environment.NewLine + Slot(row) + (titles ? "   " + name : "");
            }
            return text + (rows.Count > 3 ? Environment.NewLine + "另有 " + (rows.Count - 3) + " 项" : "");
        }

        private void PreviewDate()
        {
            _hoverDelay.Stop();
            if (_hoverDay == DateTime.MinValue || !Visible || _folded || _dragging || _menu.Visible) return;
            Point point = PointToClient(Cursor.Position);
            if (HitDay(point) != _hoverDay) return;
            string text = PreviewText(_hoverDay, Settings.Widgets.MonthTitles);
            if (text.Length != 0) _preview.Show(text, this, point.X + S(12), point.Y + S(22), 9000);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!_dragging) HoverEdge(AnchorStyles.None);
            ClearPreview();
        }

        private void CommitOptions()
        {
            Settings.Save();
            _clock.WidgetChanged();
        }

        private void ResetCardSize()
        {
            Settings.Widgets.Styles[Index].ManualSize = Size.Empty;
            CommitOptions();
        }

        private void ToggleImportant()
        {
            Settings.Widgets.ImportantList = !Settings.Widgets.ImportantList;
            CommitOptions();
        }

        private void SetView(int view)
        {
            _wheelDays = 0;
            Settings.Widgets.View = view;
            CommitOptions();
        }

        private void EditStyle()
        {
            _styling = true;
            try
            {
                using (var form = new WidgetStyleDialog(_kind))
                {
                    form.Location = Location;
                    form.AgendaChanged = delegate { _clock.UpdateWidgetData(); };
                    if (form.ShowDialog(this) == DialogResult.OK) _clock.WidgetChanged();
                }
            }
            finally { _styling = false; }
        }

        private void PopulateMenu()
        {
            ClearPreview();
            var w = Settings.Widgets;
            // 菜单随 DPI 和卡片字号变化，放大卡片时只轻微放大菜单，避免挡住整张卡。
            float factor = Math.Max(1f, Math.Min(1.10f, _scale / _dpi)) * Math.Max(1f, _style.Font / 100f);
            _menu.ResetItems(P, _dpi * factor);
            DateTime day = _contextDay ?? HitDay(PointToClient(Cursor.Position));
            _contextDay = null;
            if (day != DateTime.MinValue)
                _menu.ActionItem("新建日程", "\uE710", () => _clock.QuickEntryOn(day),
                    day.ToString("M月d日") + " 周" + Week[MondayIndex(day)], newEntry: true);
            else _menu.ActionItem("快速记日程", "\uE710", _clock.ShowQuickEntry, newEntry: true);

            if (_kind == WidgetKind.Month)
            {
                _menu.ActionItem("月视图", "", () => SetView(0), active: _view == 0, view: true);
                _menu.ActionItem("三日视图", "", () => SetView(3), active: _view == 3, hint: "滚轮或触控板横滑可逐日浏览", view: true);
                _menu.ActionItem("周视图", "", () => SetView(7), active: _view == 7, hint: "滚轮或触控板横滑可逐日浏览", view: true);
            }
            if (_kind == WidgetKind.Today)
                _menu.ActionItem(_expanded ? "收起安排" : "展开近期安排", _expanded ? "\uE70E" : "\uE70D",
                    () => ExpandToday(!_expanded));
            if (_kind == WidgetKind.Countdown)
            {
                _menu.ActionItem("最近三个重要日", "\uE787", ToggleImportant, active: w.ImportantList);
                if (w.Previous != "" && w.Previous != w.Target)
                    _menu.ActionItem("恢复上一个倒数目标", "\uE7A7", delegate
                    {
                        string target = w.Target;
                        w.Target = w.Previous; w.Previous = target; w.ImportantList = false;
                        CommitOptions();
                    });
                if (w.Target.Length == 64)
                    _menu.ActionItem("取消固定", "\uE77A", delegate
                    {
                        w.Previous = w.Target; w.Target = "festival"; w.ImportantList = false;
                        CommitOptions();
                    }, "显示下个节日");
            }
            _menu.Divider();
            _menu.ActionItem("外观与交互", "\uE790", EditStyle);
            if (!_style.ManualSize.IsEmpty)
                _menu.ActionItem("恢复预设大小", "\uE72C", ResetCardSize, _style.Size + "%");
            _menu.ActionItem("排成一列", "\uE8FD", () => _clock.MakeColumn(this),
                hint: "排列后，按住 Shift 拖动任意卡片可移动整组");
            _menu.ActionItem("桌面组件设置", "\uE713", _clock.WidgetPreferences);
            _menu.Divider();
            _menu.ActionItem("关闭" + Names[Index], "\uE711", () => _clock.DisableWidget(_kind), close: true);
        }
    }
}
