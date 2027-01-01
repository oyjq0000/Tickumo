import SwiftUI

private struct TickumoAccentKey: EnvironmentKey {
    static let defaultValue = ClockOptions.Accent.violet
}

extension EnvironmentValues {
    var tickumoAccent: ClockOptions.Accent {
        get { self[TickumoAccentKey.self] }
        set { self[TickumoAccentKey.self] = newValue }
    }
}

struct SettingsSheet<Content: View>: View {
    let title: String
    let icon: String
    var done = "完成"
    var disabled = false
    var commit: (() -> Void)? = nil
    @ViewBuilder var content: () -> Content
    @Environment(\.dismiss) private var dismiss
    @Environment(\.tickumoAccent) private var accent
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        let palette = Palette(dark: scheme == .dark, accent: accent)
        VStack(alignment: .leading, spacing: 0) {
            VStack(alignment: .leading, spacing: 16) {
                HStack(spacing: 10) {
                    Image(systemName: icon).font(.system(size: 16, weight: .medium)).foregroundStyle(palette.violet)
                        .frame(width: 32, height: 32).background(palette.wash, in: RoundedRectangle(cornerRadius: 9))
                    Text(title).font(.system(size: 16, weight: .semibold))
                }
                content()
            }.padding(22)
            Divider()
            HStack(spacing: 10) {
                Spacer()
                if let commit {
                    Button("取消") { dismiss() }.keyboardShortcut(.cancelAction)
                    Button(done) { commit(); dismiss() }
                        .keyboardShortcut(.defaultAction).buttonStyle(.borderedProminent).disabled(disabled)
                } else {
                    Button("完成") { dismiss() }.keyboardShortcut(.cancelAction)
                }
            }.padding(.horizontal, 22).frame(height: 54)
        }
        .frame(width: 430)
        .background(palette.paper).foregroundStyle(palette.ink).tint(palette.violet)
        .environment(\.locale, Locale(identifier: "zh_CN"))
    }
}

struct HelpButton: View {
    @ObservedObject var model: ClockModel
    let title: String
    let text: String
    // The window receives Escape even when this non-key popover is visible.
    private var showing: Binding<Bool> {
        Binding(get: { model.settingsHelp == title }, set: { value in
            if value { model.settingsHelp = title }
            else if model.settingsHelp == title { model.settingsHelp = nil }
        })
    }

    var body: some View {
        Button { showing.wrappedValue.toggle() } label: {
            Image(systemName: "questionmark.circle").font(.system(size: 14))
        }
        .quietButton().accessibilityLabel(Text(title)).help(title)
        .popover(isPresented: showing) {
            VStack(alignment: .leading, spacing: 8) {
                Text(title).font(.headline)
                Text(text).lineSpacing(3).fixedSize(horizontal: false, vertical: true)
            }.frame(width: 255, alignment: .leading).padding(16)
        }
    }
}

enum PreferencesDialog: String, Identifiable {
    case reminders = "提醒时间", holidays = "中国节假日", shortcuts = "全局快捷键"
    case format = "自定义菜单栏"
    var id: String { rawValue }
}

struct PreferencesSheet: View {
    @ObservedObject var model: ClockModel
    let dialog: PreferencesDialog
    let palette: Palette
    @State private var reminders: ReminderOptions
    @State private var automatic: Bool
    @State private var keys: DesktopOptions

    init(model: ClockModel, dialog: PreferencesDialog, palette: Palette) {
        self.model = model
        self.dialog = dialog
        self.palette = palette
        _reminders = State(initialValue: model.alerts)
        _automatic = State(initialValue: model.automaticHolidays)
        _keys = State(initialValue: model.widgets)
    }

    @ViewBuilder var body: some View {
        switch dialog {
        case .format: MenuFormatSheet(model: model, palette: palette)
        case .reminders:
            SettingsSheet(title: dialog.rawValue, icon: "bell", commit: {
                var next = model.alerts
                next.lead = reminders.lead
                next.morning = reminders.morning
                next.repeatSpans = reminders.repeatSpans
                if next != model.alerts { model.alerts = next }
            }) {
                SettingsGroup(palette: palette, spacing: 14) {
                    row("定时日程") { LeadInput(lead: $reminders.lead, inherit: false) }
                    row("全天与按天提前提醒") { TimeInput(minute: $reminders.morning) }
                    row("跨天日程") {
                        Picker("跨天日程", selection: Binding(get: { reminders.repeatSpans == true },
                                                               set: { reminders.repeatSpans = $0 })) {
                            Text("仅首日").tag(false)
                            Text("每天").tag(true)
                        }.pickerStyle(.segmented).labelsHidden().frame(width: 166)
                    }
                }
                Text("按主时区提醒。单条日程设置了提前时间时，优先使用该日程的设置。")
                    .font(.callout).foregroundStyle(palette.subtle).fixedSize(horizontal: false, vertical: true)
            }
        case .holidays:
            SettingsSheet(title: dialog.rawValue, icon: "calendar", commit: {
                if automatic != model.automaticHolidays {
                    model.automaticHolidays = automatic
                    if automatic { model.checkHolidayUpdates() }
                }
            }) {
                SettingsGroup(palette: palette, spacing: 12) {
                    row("每日自动更新") {
                        Toggle("每日自动更新", isOn: $automatic).labelsHidden().toggleStyle(SettingsToggleStyle(.switchOnly))
                    }
                    row("年度调休") {
                        Button(model.refreshing ? "更新中…" : "立即更新今明两年") { model.refreshHolidays() }
                            .disabled(model.refreshing)
                    }
                    if let last = model.holidaySuccess {
                        Text("上次更新 " + last.formatted(date: .abbreviated, time: .shortened))
                            .font(.callout).foregroundStyle(palette.subtle)
                    }
                }
                Text("已载入 " + model.schedule.years.map(String.init).joined(separator: "、") + " 年。右键点日期可修改休班。")
                    .fixedSize(horizontal: false, vertical: true)
                if !model.updateNote.isEmpty {
                    Text(model.updateNote).font(.callout).foregroundStyle(palette.violet)
                        .fixedSize(horizontal: false, vertical: true)
                }
                Text("手动更新会立即下载调休数据，取消只放弃自动更新的设置。")
                    .font(.caption).foregroundStyle(palette.subtle)
            }
        case .shortcuts:
            SettingsSheet(title: dialog.rawValue, icon: "keyboard", commit: {
                var next = model.widgets
                next.calendarKey = keys.calendarKey
                next.quickKey = keys.quickKey
                next.peekKey = keys.peekKey
                model.widgets = next
            }) {
                SettingsGroup(palette: palette, spacing: 14) {
                    shortcut("呼出月历", key: \.calendarKey)
                    shortcut("快捷新建日程", key: \.quickKey)
                    shortcut("临时查看桌面卡片", key: \.peekKey)
                }
                Text("新建日程无需开启卡片，按 ⌘Return 保存。按 Esc 结束临时查看。\n在月历中用方向键选日，Page Up / Down 翻月，回车查看黄历。")
                    .font(.callout).lineSpacing(4).foregroundStyle(palette.subtle).fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private func row<Content: View>(_ label: String, @ViewBuilder content: () -> Content) -> some View {
        HStack { Text(label); Spacer(); content() }.frame(minHeight: 24)
    }

    private func shortcut(_ name: String, key: WritableKeyPath<DesktopOptions, String>) -> some View {
        let choices = [\DesktopOptions.calendarKey, \.quickKey, \.peekKey]
        let taken = choices.filter { $0 != key }.map { keys[keyPath: $0] }
        return row(name) {
            Picker(name, selection: $keys[dynamicMember: key]) {
                Text("关闭").tag("")
                ForEach(DesktopKeys.codes.keys.sorted(), id: \.self) { letter in
                    Text("⌃⌥" + letter).tag(letter).disabled(taken.contains(letter))
                }
            }.labelsHidden().frame(width: 128)
        }
    }
}
