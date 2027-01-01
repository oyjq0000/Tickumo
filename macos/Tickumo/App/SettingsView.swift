import ServiceManagement
import SwiftUI

struct SettingsView: View {
    @ObservedObject var model: ClockModel
    @ObservedObject var hub: CalendarHub
    static let size = NSSize(width: 520, height: 620)
    @Environment(\.colorScheme) private var scheme
    @State private var dialog: PreferencesDialog?
    private var palette: Palette { Palette(dark: scheme == .dark, accent: model.options.accent) }

    var body: some View {
        VStack(spacing: 0) {
            header
            Divider()
            ScrollView {
                VStack(alignment: .leading, spacing: 14) {
                    if let id = hub.editing, let link = hub.links.first(where: { $0.id == id }) {
                        ConnectionEditor(hub: hub, link: link, palette: palette).id(id)
                    } else {
                        content
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(.horizontal, 22).padding(.vertical, 16)
            }.id(model.settingsPage).id(hub.editing)
            if model.settingsParent == nil {
                Divider()
                HStack {
                    Button { model.menuBar?.openFromSettings(.calendar) } label: {
                        Label("月历", systemImage: "calendar")
                    }.quietButton()
                    Spacer()
                    VersionButton(updates: model.updates) { model.showUpdates?() }
                    Spacer()
                    Button("退出刻豆") { NSApp.terminate(nil) }.keyboardShortcut("q")
                }.frame(height: 44).padding(.horizontal, 20)
            }
        }
        .frame(width: Self.size.width, height: Self.size.height)
        .background(palette.paper).foregroundStyle(palette.ink).tint(palette.violet)
        .environment(\.locale, Locale(identifier: "zh_CN"))
        .sheet(item: $dialog) { PreferencesSheet(model: model, dialog: $0, palette: palette) }
        .toggleStyle(SettingsToggleStyle(.check))
        .environment(\.tickumoAccent, model.options.accent)
        .onAppear { model.syncLogin() }
    }

    private var headerTitle: String {
        if let id = hub.editing, let link = hub.links.first(where: { $0.id == id }) {
            return "编辑 " + link.kind.rawValue
        }
        return model.settingsPage.rawValue
    }

    private var header: some View {
        ZStack {
            if let parent = model.settingsParent {
                HStack {
                    Button { model.backFromSettings() } label: {
                        Label(parent.rawValue, systemImage: "chevron.left")
                    }.quietButton()
                    Spacer()
                }
                Text(headerTitle).font(.headline).lineLimit(1)
            } else {
                HStack(spacing: 4) {
                    ForEach(ClockModel.SettingsPage.tabs, id: \.self) { page in
                        let selected = model.settingsPage == page
                        let icon = [ClockModel.SettingsPage.menu: "menubar.rectangle", .desktop: "macwindow",
                                    .agenda: "calendar", .general: "gearshape"][page] ?? "gearshape"
                        Button { if !selected { model.showSettings(page) } } label: {
                            HStack(spacing: 6) {
                                Image(systemName: icon)
                                Text(page.rawValue).fontWeight(selected ? .semibold : .medium)
                            }
                            .frame(maxWidth: .infinity, minHeight: 32)
                            .foregroundStyle(selected ? palette.paper : palette.ink)
                            .background(selected ? palette.violet : Color.clear, in: RoundedRectangle(cornerRadius: 8))
                            .contentShape(Rectangle())
                        }.quietButton().accessibilityAddTraits(selected ? .isSelected : [])
                    }
                }
                .padding(4).background(palette.wash, in: RoundedRectangle(cornerRadius: 11))
            }
        }.frame(height: 64).padding(.horizontal, 22)
    }

    private enum AgendaSection { case reminders, sources }

    @ViewBuilder private var content: some View {
        switch model.settingsPage {
        case .menu: display
        case .desktop:
            DesktopSettings(model: model, companion: model.companion, store: model.companion.quota, palette: palette)
        case .cards:
            CardSettings(model: model, palette: palette)
        case .companion:
            CompanionSettings(companion: model.companion, palette: palette)
        case .quota:
            QuotaSettings(store: model.companion.quota, palette: palette)
        case .agenda:
            // Stable identities preserve pending confirmations if a background sync changes priority.
            let order: [AgendaSection] = hub.needsAttention ? [.sources, .reminders] : [.reminders, .sources]
            ForEach(order, id: \.self) { section in
                switch section {
                case .reminders: reminders
                case .sources: sources
                }
            }
            SettingsLink(title: "本地日程 MCP", icon: "terminal", palette: palette) { model.showSettings(.mcp) }
        case .ics, .dav, .feishu, .mcp:
            ConnectionSettings(model: model, hub: hub, palette: palette)
        case .general: general
        }
    }

    private var sources: some View {
        VStack(alignment: .leading, spacing: 8) {
            group("日历来源") {
                HStack {
                    Text("Apple 日历")
                    HelpButton(model: model, title: "Apple 日历会同步到云端吗？",
                               text: "这里只读系统日历，刻豆不会上传其中的日程或重复发送提醒。原日历的提醒设置仍然生效。")
                    Spacer()
                    Toggle("显示系统日历事件", isOn: Binding(get: { model.showingApple },
                        set: { model.toggleApple($0) }))
                        .labelsHidden().toggleStyle(SettingsToggleStyle(.switchOnly)).disabled(model.appleBusy)
                }
                if !model.appleNote.isEmpty { Text(model.appleNote).font(.caption).foregroundStyle(palette.orange) }
                if !hub.locked {
                    Divider()
                    HStack {
                        Menu {
                            Button("订阅链接（ICS）") { model.showSettings(.ics) }
                            Button("CalDAV 与 iCloud") { model.showSettings(.dav) }
                            Button("飞书双向同步") { model.showSettings(.feishu) }
                        } label: {
                            Label("添加日历", systemImage: "plus")
                        }.fixedSize().disabled(hub.busy)
                        Spacer()
                        if hub.links.isEmpty {
                            hint("飞书、iCloud、ICS 等")
                        } else if let action = hub.bulkAction {
                            Button(action) { hub.syncAll() }.buttonStyle(.link).disabled(hub.busy)
                                .help("跳过已暂停和等待确认的日历。双向同步会写入本地与云端。")
                        }
                    }
                }
            }
            ConnectionSettings(model: model, hub: hub, palette: palette)
        }
    }

    private var reminderSummary: String {
        let alerts = model.alerts
        let timed = alerts.lead == 0 ? "准时" : "提前 \(alerts.lead) 分钟"
        let span = alerts.repeatSpans == true ? "跨天每天" : "跨天仅首日"
        return "\(timed) · 全天 \(Day.clock(alerts.morning)) · \(span)"
    }

    private var reminders: some View {
        group("本地日程") {
            row("日程通知") {
                Toggle("日程通知", isOn: $model.alerts.enabled)
                    .labelsHidden().toggleStyle(SettingsToggleStyle(.switchOnly))
            }
            if model.alerts.enabled {
                if !model.notificationsAllowed {
                    Label(model.noticeStatus.isEmpty ? "尚未允许系统通知，日程暂时无法提醒。" : model.noticeStatus,
                          systemImage:"bell.slash").font(.callout).foregroundStyle(palette.orange)
                    if model.permissionDenied {
                        Button("打开系统通知设置…") {
                            if let url = URL(string: "x-apple.systempreferences:com.apple.Notifications-Settings.extension") {
                                NSWorkspace.shared.open(url)
                            }
                        }.buttonStyle(.borderedProminent)
                    } else {
                        Button("允许通知…") { model.reminders?.requestPermission() }.buttonStyle(.borderedProminent)
                    }
                }
                SettingsLink(title: "提醒时间", icon: "bell", palette: palette, summary: reminderSummary) {
                    dialog = .reminders
                }
            }
            if model.alerts.enabled && model.notificationsAllowed {
                HStack {
                    hint(model.noticeStatus)
                    Spacer()
                    Button(model.testingNotice ? "正在测试…" : "发送测试通知") {
                        model.reminders?.testDelivery()
                    }.buttonStyle(.link).disabled(model.testingNotice)
                }
                if !model.testNoticeStatus.isEmpty { hint(model.testNoticeStatus) }
            }
            Divider()
            HStack {
                Button("管理日程") { model.menuBar?.openFromSettings(.agenda) }
                Button("导入日程…") { model.menuBar?.openFromSettings(.importing) }
                Spacer()
                Button("在访达中显示") {
                    NSWorkspace.shared.activateFileViewerSelecting([model.agenda.url])
                }.disabled(!FileManager.default.fileExists(atPath: model.agenda.url.path))
            }
        }
    }

    @ViewBuilder private var general: some View {
        group("应用") {
            row("外观") {
                Picker("外观", selection: $model.options.theme) {
                    ForEach(ClockOptions.Theme.allCases, id: \.self) { theme in
                        Text(theme.rawValue).tag(theme)
                    }
                }.pickerStyle(.segmented).labelsHidden().frame(width: 218)
            }
            row("强调色") {
                HStack(spacing: 10) {
                    ForEach(ClockOptions.Accent.allCases, id: \.self) { accent in
                        let color = Palette(dark: palette.dark, accent: accent)
                        let selected = model.options.accent == accent
                        Button { model.options.accent = accent } label: {
                            Circle().fill(color.violet).frame(width: 21, height: 21).overlay {
                                if selected {
                                    Image(systemName: "checkmark").font(.system(size: 11, weight: .bold))
                                        .foregroundStyle(color.paper)
                                }
                            }
                        }.quietButton().accessibilityLabel(accent.rawValue).help(accent.rawValue)
                            .accessibilityAddTraits(selected ? .isSelected : [])
                    }
                }
            }
            row("登录时启动刻豆") {
                Toggle("登录时启动刻豆", isOn: Binding(
                    get: { model.loginStatus == .enabled || model.loginStatus == .requiresApproval },
                    set: { model.setLogin($0) }
                )).labelsHidden().toggleStyle(SettingsToggleStyle(.switchOnly))
            }
            if model.loginStatus == .requiresApproval {
                Button("需在系统设置中允许，打开登录项…") {
                    SMAppService.openSystemSettingsLoginItems()
                }.buttonStyle(.link)
            }
            if !model.loginError.isEmpty {
                Text(model.loginError).foregroundStyle(palette.orange).font(.caption)
                    .fixedSize(horizontal: false, vertical: true).textSelection(.enabled)
            }
            row("每天检查软件更新") { AutomaticUpdateSwitch(updates: model.updates) }
        }
        group("月历浏览") {
            HStack {
                Text("日期字号")
                Button { model.menuBar?.settings.toggleAppearance() } label: {
                    Label(model.previewingAppearance ? "收起预览" : "预览月历",
                          systemImage: model.previewingAppearance ? "eye.slash" : "eye")
                        .font(.callout).foregroundStyle(palette.violet)
                }.quietButton()
                Spacer()
                Picker("日期字号", selection: $model.options.calendarType) {
                    ForEach(ClockOptions.CalendarType.allCases, id: \.self) { style in
                        Text(style.rawValue).tag(style)
                    }
                }.pickerStyle(.segmented).labelsHidden().frame(width: 182)
            }
            row("每周第一天") {
                Picker("每周第一天", selection: $model.options.mondayFirst) {
                    Text("星期一").tag(true)
                    Text("星期日").tag(false)
                }.pickerStyle(.segmented).labelsHidden().frame(width: 145)
            }
            HStack {
                Text("显示 ISO 周数")
                HelpButton(model: model, title: "周数如何计算？",
                           text: "月历和桌面月视图同时显示周数。以每行星期一为准，跨年时按该周的星期四确定年份。")
                Spacer()
                Toggle("显示 ISO 周数", isOn: $model.options.weekNumbers)
                    .labelsHidden().toggleStyle(SettingsToggleStyle(.switchOnly))
            }
            row("滚轮与触控板") {
                Picker("滚动模式", selection: $model.options.wheelByMonth) {
                    Text("逐月翻页").tag(true)
                    Text("连续滚动").tag(false)
                }.pickerStyle(.segmented).labelsHidden().frame(width: 182)
            }
            Divider()
            SettingsLink(title: "中国节假日", icon: "calendar", palette: palette,
                         summary: model.refreshing ? "更新中…" : (model.automaticHolidays ? "每日自动更新" : "手动更新")) {
                dialog = .holidays
            }
            if !model.updateNote.isEmpty {
                Text(model.updateNote).font(.caption).foregroundStyle(palette.violet)
            }
        }
        group("快捷键与数据") {
            SettingsLink(title: "全局快捷键", icon: "keyboard", palette: palette,
                         summary: model.widgets.calendarKey.isEmpty ? "设置快捷键" : "呼出月历  ⌃⌥" + model.widgets.calendarKey) {
                dialog = .shortcuts
            }
            if !model.desktopKeyError.isEmpty {
                Text(model.desktopKeyError).font(.caption).foregroundStyle(palette.orange)
            }
            Divider()
            SettingsLink(title: "备份、还原与重置", icon: "externaldrive.badge.timemachine", palette: palette) {
                model.menuBar?.openFromSettings(.backup)
            }
            Divider()
            HStack(spacing: 18) {
                Button("重新查看使用引导") { model.showWelcome?() }
                Button("数据来源") {
                    if let file = Bundle.main.url(forResource: "Attribution", withExtension: "txt") {
                        NSWorkspace.shared.open(file)
                    }
                }
            }.buttonStyle(.link)
        }
    }

    private var display: some View {
        let mode = model.options.menu.mode
        let content = model.menuContent
        let hasOther = !model.options.secondary.isEmpty && model.options.secondary != model.options.primary
        let pair = hasOther && mode.supportsSecond && model.options.menu.second
        return VStack(alignment: .leading, spacing: 13) {
            VStack(spacing: 6) {
                HStack {
                    Text("菜单栏实时预览").font(.system(size: 12, weight: .semibold)).foregroundStyle(palette.subtle)
                    HelpButton(model: model, title: "如何缩小系统时钟？",
                               text: "在系统设置中搜索「时钟选项」，将日期设为「永不」，关闭星期，选择模拟时钟。点按它仍可打开通知中心。")
                    Spacer()
                    Button("恢复默认样式") { model.options.menu = MenuOptions() }
                        .buttonStyle(.link).font(.system(size: 12))
                        .help("只恢复菜单栏样式，保留时区、日程和通知设置")
                }
                MenuPreview(content: content)
                    .padding(.horizontal, 6)
                    .frame(maxWidth: .infinity, minHeight: 44)
                    .background(palette.wash, in: RoundedRectangle(cornerRadius: 12))
                    .overlay(RoundedRectangle(cornerRadius: 12).stroke(palette.violet.opacity(0.22)))
                    .help(content.details)
                if MenuDisplay.width(content) > 215 {
                    HStack {
                        Text("菜单栏空间不足？").foregroundStyle(palette.subtle)
                        Spacer()
                        Button("改用动态日期图标") { model.options.menu.mode = .dayIcon }
                            .buttonStyle(.link).help("仅切换显示样式，保留时区和自定义选项")
                    }.font(.caption)
                }
            }
            group("显示样式") {
                row("样式") {
                    Picker("样式", selection: $model.options.menu.mode) {
                        ForEach(MenuOptions.Mode.allCases, id: \.self) { mode in
                            Text(mode.label).tag(mode)
                        }
                    }.labelsHidden().frame(width: 162)
                }
                if !mode.iconOnly {
                    row("图标") {
                        Picker("图标", selection: $model.options.menu.icon) {
                            Text("刻豆").tag(MenuOptions.Icon.bean)
                            Text("动态日期").tag(MenuOptions.Icon.calendar)
                            Text("隐藏").tag(MenuOptions.Icon.hidden)
                        }.pickerStyle(.segmented).labelsHidden().frame(width: 209)
                    }
                }
                if mode == .format {
                    SettingsLink(title: "编辑两行格式", icon: "textformat", palette: palette,
                                 summary: "插入时间、农历等字段") { dialog = .format }
                }
                if mode == .custom {
                    Divider()
                    Grid(alignment: .leading, horizontalSpacing: 20, verticalSpacing: 8) {
                        GridRow {
                            Toggle("日期", isOn: $model.options.menu.date)
                            Toggle("星期", isOn: $model.options.menu.weekday)
                            Toggle("农历", isOn: $model.options.menu.lunar)
                        }
                        GridRow {
                            Toggle("时间", isOn: $model.options.menu.time)
                            Toggle("城市", isOn: Binding(
                                get: { (pair && model.options.menu.time) || model.options.menu.city },
                                set: { model.options.menu.city = $0 }))
                                .disabled(pair && model.options.menu.time)
                            Toggle("节日、节气和休班", isOn: $model.options.menu.special)
                        }
                    }
                    if pair && model.options.menu.time {
                        hint("同时显示两个时区的时间时，城市名称会自动保留。")
                    }
                    Divider()
                }
                HStack(spacing: 22) {
                    if content.icon != .hidden {
                        Toggle("单色图标", isOn: $model.options.menu.monochrome)
                    }
                    if mode.canShowSeconds && (mode != .custom || model.options.menu.time || pair) {
                        Toggle("显示秒数", isOn: Binding(get: { model.options.menu.seconds == true },
                                                      set: { model.options.menu.seconds = $0 }))
                    }
                    if mode == .full || mode == .custom || pair {
                        Toggle("双行显示", isOn: $model.options.menu.stacked)
                    }
                }
                if mode == .smart && pair {
                    hint("双时区会标明城市，日期不同时会显示各自的日期。")
                } else if mode == .smart {
                    hint("时间与本地相同时只显示图标，跨日自动补日期。")
                } else if mode == .dayIcon {
                    hint("图标显示主时区今天的日期，每天零点自动更新。")
                } else if mode == .custom && content.title.isEmpty {
                    hint("当前没有文字可显示，保留图标作为月历入口。")
                }
            }
            group("时区") {
                HStack {
                    Text("主时区")
                    HelpButton(model: model, title: "主时区影响哪些内容？",
                               text: "今天、农历和提醒跟随主时区。切换后，已绑定其他时区的双向日历会暂停写入。")
                    Spacer()
                    cityPicker($model.options.primary, optional: false)
                }
                row("第二时区") { cityPicker($model.options.secondary, optional: true) }
                if model.options.secondary == model.options.primary {
                    hint("两个时区相同，请选择其他城市。")
                } else if hasOther && mode.supportsSecond {
                    Toggle("在菜单栏也显示第二时区", isOn: $model.options.menu.second)
                } else if hasOther {
                    hint("当前样式仅在月历面板中显示第二时区。")
                }
            }
            SettingsGroup(palette: palette) {
                row("悬停预览日程") {
                    Picker("今天的下一项", selection: $model.options.agendaTip) {
                        ForEach(ClockOptions.AgendaTip.allCases, id: \.self) { mode in
                            Text(mode.name).tag(mode)
                        }
                    }.pickerStyle(.segmented).labelsHidden().frame(width: 221)
                }
                if model.options.agendaTip == .title { hint("共享屏幕时，建议只显示时间。") }
                if let next = model.nextAgendaHint() { hint(next) }
            }
            .help("悬停在菜单栏图标上时，预览今天的下一项日程。")
        }
    }

    private func hint(_ message: String) -> some View {
        Text(message).font(.system(size: 12)).foregroundStyle(palette.subtle)
            .fixedSize(horizontal: false, vertical: true)
    }

    private func cityPicker(_ id: Binding<String>, optional: Bool) -> some View {
        Picker(optional ? "第二时区" : "主时区", selection: id) {
            if optional { Text("不显示").tag("") }
            ForEach(ClockOptions.cities, id: \.0) { city in
                Text(city.1).tag(city.0)
            }
        }.labelsHidden().frame(width: 162)
    }

    private func row<Content: View>(_ title: String, @ViewBuilder control: () -> Content) -> some View {
        HStack {
            Text(title)
            Spacer()
            control()
        }.frame(height: 24)
    }

    private func group<Content: View>(_ title: String, @ViewBuilder content: @escaping () -> Content) -> some View {
        SettingsGroup(name: title, palette: palette, content: content)
    }
}

struct SettingsLink: View {
    let title: String
    let icon: String
    let palette: Palette
    var summary = ""
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            HStack {
                Image(systemName: icon).frame(width: 18)
                Text(title)
                Spacer()
                if !summary.isEmpty {
                    Text(summary).font(.callout).foregroundStyle(palette.subtle).lineLimit(1).minimumScaleFactor(0.85)
                }
                Image(systemName: "chevron.right").font(.caption)
            }.frame(minHeight: 25).contentShape(Rectangle())
        }.quietButton().foregroundStyle(palette.violet)
    }
}

struct SettingsGroup<Content: View>: View {
    var name: String? = nil
    let palette: Palette
    var spacing: CGFloat = 8
    @ViewBuilder var content: () -> Content

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            if let name {
                Text(name).font(.system(size: 12, weight: .semibold)).foregroundStyle(palette.subtle)
            }
            VStack(alignment: .leading, spacing: spacing) { content() }
                .padding(.horizontal, 13).padding(.vertical, 10)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(palette.wash, in: RoundedRectangle(cornerRadius: 12))
        }
    }
}

/// Native inactive switches use the same gray track for both values. Keep
/// state legible in an inactive window without making disabled controls look active.
struct SettingsToggleStyle: ToggleStyle {
    enum Kind { case check, switchOnly, labeledSwitch }
    private let kind: Kind
    @Environment(\.colorScheme) private var scheme
    @Environment(\.tickumoAccent) private var accent
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.accessibilityDifferentiateWithoutColor) private var differentiate
    private var palette: Palette { Palette(dark: scheme == .dark, accent: accent) }

    init(_ kind: Kind) { self.kind = kind }

    func makeBody(configuration: Configuration) -> some View {
        let on = configuration.isOn
        return Button { configuration.isOn.toggle() } label: {
            HStack(spacing: 6) {
                if kind == .check {
                    let box = RoundedRectangle(cornerRadius: 4)
                    box.fill(on ? palette.violet : palette.paper)
                        .overlay { box.strokeBorder(on ? Color.clear : palette.subtle.opacity(0.7)) }
                        .overlay {
                            if on {
                                Image(systemName: "checkmark").font(.system(size: 10, weight: .bold))
                                    .foregroundStyle(palette.paper)
                            }
                        }.frame(width: 15, height: 15)
                    configuration.label
                } else {
                    if kind == .labeledSwitch { configuration.label }
                    Capsule().fill(on ? palette.violet : palette.ink.opacity(0.24))
                        .frame(width: 38, height: 20)
                        .overlay(alignment: on ? .trailing : .leading) {
                            Circle().fill(.white).shadow(color: .black.opacity(0.22), radius: 1, y: 0.5)
                                .frame(width: 16, height: 16).padding(2)
                        }
                        .overlay(alignment: on ? .leading : .trailing) {
                            if differentiate {
                                Image(systemName: on ? "checkmark" : "minus")
                                    .font(.system(size: 9, weight: .bold)).frame(width: 18)
                                    .foregroundStyle(on ? palette.paper : palette.ink)
                            }
                        }
                        .animation(reduceMotion ? nil : .easeOut(duration: 0.12), value: on)
                        .frame(height: 24)
                }
            }.contentShape(Rectangle())
        }
        .quietButton()
        .accessibilityRepresentation {
            if kind == .check {
                Toggle(isOn: configuration.$isOn) { configuration.label }.toggleStyle(.checkbox)
            } else {
                Toggle(isOn: configuration.$isOn) { configuration.label }.toggleStyle(.switch)
            }
        }
    }
}
