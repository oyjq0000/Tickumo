import ServiceManagement
import SwiftUI

struct SettingsView: View {
    @ObservedObject var model: ClockModel
    @ObservedObject var hub: CalendarHub
    let palette: Palette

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
                .padding(.horizontal, 19).padding(.vertical, 14)
            }.id(model.settingsPage).id(hub.editing)
            if model.settingsParent == nil {
                Divider()
                HStack {
                    VersionButton(updates: model.updates) { model.showUpdates?() }
                    Spacer()
                    Button("退出刻豆") { NSApp.terminate(nil) }.keyboardShortcut("q")
                }.frame(height: 44).padding(.horizontal, 20)
            }
        }
        .frame(width: Panel.width, height: Panel.height)
        .onAppear { model.syncLogin() }
    }

    private var headerTitle: String {
        if let id = hub.editing, let link = hub.links.first(where: { $0.id == id }) {
            return "编辑 " + link.kind.rawValue
        }
        return model.settingsPage.rawValue
    }

    private var header: some View {
        let parent = model.settingsParent
        return HStack(spacing: 16) {
            Button { model.backFromSettings() } label: {
                Label(parent?.rawValue ?? "月历", systemImage: "chevron.left")
            }.buttonStyle(.borderless).fixedSize()
            if parent == nil {
                Picker("刻豆设置", selection: Binding(get: { model.settingsPage }, set: model.showSettings)) {
                    ForEach(ClockModel.SettingsPage.tabs, id: \.self) { Text($0.rawValue).tag($0) }
                }.pickerStyle(.segmented).labelsHidden().frame(width: 300)
            } else {
                Spacer()
            }
        }
        .frame(height: 56).padding(.horizontal, 19)
        .overlay {
            if parent != nil {
                Text(headerTitle).font(.headline)
            }
        }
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
                row("Apple 日历") {
                    Toggle("显示系统日历事件", isOn: Binding(get: { model.showingApple },
                        set: { model.toggleApple($0) }))
                        .labelsHidden().toggleStyle(.switch).controlSize(.small).disabled(model.appleBusy)
                }
                hint("授权后只读系统事件，不上传。提醒由原日历负责。")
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
                        } else {
                            Button("全部刷新") { hub.syncAll() }.buttonStyle(.link).disabled(hub.busy)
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
                    .labelsHidden().toggleStyle(.switch).controlSize(.small)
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
                DisclosureGroup {
                    VStack(alignment: .leading, spacing: 8) {
                        row("定时日程") { LeadInput(lead: $model.alerts.lead, inherit: false) }
                        row("全天与按天提前提醒") { TimeInput(minute: $model.alerts.morning) }
                        row("跨天日程") {
                            Picker("跨天日程", selection: Binding(get:{ model.alerts.repeatSpans == true },
                                                               set:{ model.alerts.repeatSpans = $0 })) {
                                Text("仅首日").tag(false)
                                Text("每天").tag(true)
                            }.pickerStyle(.segmented).labelsHidden().frame(width:150)
                        }
                    }.padding(.top, 8)
                } label: {
                    HStack {
                        Text("提醒时间")
                        Spacer()
                        hint(reminderSummary)
                    }.frame(minHeight: 24)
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
                Button("管理日程") { model.showAgenda(.all) }
                Button("导入日程") {
                    model.draft = AgendaDraft(day: model.today)
                    model.screen = .importing
                }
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
            row("登录时启动刻豆") {
                Toggle("登录时启动刻豆", isOn: Binding(
                    get: { model.loginStatus == .enabled || model.loginStatus == .requiresApproval },
                    set: { model.setLogin($0) }
                )).labelsHidden().toggleStyle(.switch).controlSize(.small)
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
            row("每周第一天") {
                Picker("每周第一天", selection: $model.options.mondayFirst) {
                    Text("星期一").tag(true)
                    Text("星期日").tag(false)
                }.pickerStyle(.segmented).labelsHidden().frame(width: 145)
            }
            row("显示 ISO 周数") {
                Toggle("显示 ISO 周数", isOn: $model.options.weekNumbers)
                    .labelsHidden().toggleStyle(.switch).controlSize(.small)
            }
            row("滚轮与触控板") {
                Picker("滚动模式", selection: $model.options.wheelByMonth) {
                    Text("逐月翻页").tag(true)
                    Text("连续滚动").tag(false)
                }.pickerStyle(.segmented).labelsHidden().frame(width: 182)
            }
            DisclosureGroup("中国节假日") {
                VStack(alignment: .leading, spacing: 8) {
                    row("每日自动更新") {
                        Toggle("每日自动更新", isOn: $model.automaticHolidays).labelsHidden()
                            .toggleStyle(.switch).controlSize(.small)
                            .onChange(of:model.automaticHolidays) { if $0 { model.checkHolidayUpdates() } }
                    }
                    row("年度调休") {
                        Button(model.refreshing ? "更新中…" : "更新今明两年") {
                            model.refreshHolidays()
                        }.disabled(model.refreshing)
                    }
                    Text("已载入 " + model.schedule.years.map(String.init).joined(separator: "、") + " 年。右键点日期可修改休班。")
                        .font(.caption).foregroundStyle(palette.subtle)
                        .fixedSize(horizontal: false, vertical: true)
                    if let last = model.holidaySuccess {
                        hint("上次更新 " + last.formatted(date:.abbreviated,time:.shortened))
                    }
                }.padding(.top, 8)
            }
            if !model.updateNote.isEmpty {
                Text(model.updateNote).font(.caption).foregroundStyle(palette.violet)
            }
        }
        group("快捷键与数据") {
            DisclosureGroup("全局快捷键") {
                VStack(alignment: .leading, spacing: 8) { shortcuts }.padding(.top, 8)
            }
            if !model.desktopKeyError.isEmpty {
                Text(model.desktopKeyError).font(.caption).foregroundStyle(palette.orange)
            }
            Divider()
            SettingsLink(title: "备份、还原与重置", icon: "externaldrive.badge.timemachine", palette: palette) {
                model.openBackup?()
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

    @State private var clockHelp = false

    private var display: some View {
        let mode = model.options.menu.mode
        let content = model.menuContent
        let hasOther = !model.options.secondary.isEmpty && model.options.secondary != model.options.primary
        let pair = hasOther && mode.supportsSecond && model.options.menu.second
        return VStack(alignment: .leading, spacing: 13) {
            VStack(spacing: 6) {
                HStack {
                    Text("实时预览").font(.system(size: 12, weight: .semibold)).foregroundStyle(palette.subtle)
                    Button { clockHelp.toggle() } label: {
                        Image(systemName: "questionmark.circle")
                    }.buttonStyle(.borderless).accessibilityLabel("如何缩小系统时钟？").help("如何缩小系统时钟？")
                    Spacer()
                    Button("恢复默认") { model.options.menu = MenuOptions() }
                        .buttonStyle(.link).font(.system(size: 12))
                        .help("只恢复菜单栏样式，保留时区、日程和通知设置")
                }
                if clockHelp {
                    hint("在系统设置中搜索「时钟选项」，将日期设为「永不」，关闭星期，选择模拟时钟。点按它仍可打开通知中心。")
                }
                MenuPreview(content: content)
                    .padding(.horizontal, 6)
                    .frame(maxWidth: .infinity, minHeight: 44)
                    .background(palette.wash, in: RoundedRectangle(cornerRadius: 12))
                    .overlay(RoundedRectangle(cornerRadius: 12).stroke(palette.violet.opacity(0.22)))
                    .help(content.details)
                if MenuDisplay.text(content.title).size().width > 215 {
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
                    Divider()
                }
                HStack(spacing: 22) {
                    if content.icon != .hidden {
                        Toggle("单色图标", isOn: $model.options.menu.monochrome)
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
                row("主时区") { cityPicker($model.options.primary, optional: false) }
                row("第二时区") { cityPicker($model.options.secondary, optional: true) }
                if model.options.secondary == model.options.primary {
                    hint("两个时区相同，请选择其他城市。")
                } else if hasOther && mode.supportsSecond {
                    Toggle("在菜单栏也显示第二时区", isOn: $model.options.menu.second)
                } else if hasOther {
                    hint("当前样式仅在月历面板中显示第二时区。")
                }
                hint("主时区决定今天的日期、农历和日程时间。")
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

    @ViewBuilder private var shortcuts: some View {
        shortcut("呼出月历", key: \DesktopOptions.calendarKey)
        shortcut("快捷新建日程", key: \DesktopOptions.quickKey)
        shortcut("临时查看桌面卡片", key: \DesktopOptions.peekKey)
        hint("新建日程无需开启卡片，按 ⌘Return 保存。按 Esc 结束临时查看。")
        hint("在月历中用方向键选日，Page Up / Down 翻月，回车查看黄历。")
    }

    private func shortcut(_ name: String, key: WritableKeyPath<DesktopOptions, String>) -> some View {
        let keys = [\DesktopOptions.calendarKey, \.quickKey, \.peekKey]
        let taken = keys.filter { $0 != key }.map { model.widgets[keyPath: $0] }
        return row(name) {
            Picker(name, selection: $model.widgets[dynamicMember: key]) {
                Text("关闭").tag("")
                ForEach(DesktopKeys.codes.keys.sorted(), id: \.self) { letter in
                    Text("⌃⌥" + letter).tag(letter).disabled(taken.contains(letter))
                }
            }.labelsHidden().frame(width: 128)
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
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            HStack {
                Image(systemName: icon).frame(width: 18)
                Text(title)
                Spacer()
                Image(systemName: "chevron.right").font(.caption)
            }.frame(minHeight: 23).contentShape(Rectangle())
        }.buttonStyle(.plain).foregroundStyle(palette.violet)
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
