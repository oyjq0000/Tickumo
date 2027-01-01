import AppKit
import ServiceManagement
import SwiftUI

@MainActor
final class ClockModel: ObservableObject {
    enum Screen { case calendar, almanac, months, agenda, editor, importing, backup }
    weak var menuBar: MenuBar?
    let updates: AppUpdates
    var showUpdates: (() -> Void)?
    var showWelcome: (() -> Void)?
    var updateBlocked: Bool {
        composing || screen == .backup || connections.busy || editingSettings ||
        refreshing || appleBusy || menuBar?.settings.main?.attachedSheet != nil || NSApp?.modalWindow != nil
    }
    var composing: Bool { screen == .editor || screen == .importing }
    enum Scope: String, CaseIterable { case day = "当日", upcoming = "近期 14 天", all = "本地管理" }
    @Published var scope = Scope.day
    @Published var draft: AgendaDraft
    @Published var agenda: AgendaFile { didSet { onChange?() } }
    @Published var externalRows = [Day:[AgendaRow]]() { didSet { onChange?() } }
    let connections: CalendarHub
    @Published var noticeStatus = ""
    @Published var testNoticeStatus = ""
    @Published var testingNotice = false
    @Published var permissionDenied = false
    @Published var notificationsAllowed = false
    @Published var alerts: ReminderOptions {
        didSet {
            if !alerts.enabled { testNoticeStatus = "" }
            defaults.set(try? JSONEncoder().encode(alerts), forKey: "reminders")
            if !applyingBackup && alerts.enabled && !oldValue.enabled { reminders?.requestPermission() }
            reminders?.refresh()
        }
    }
    var reminders: ReminderService?
    let companion: CompanionController
    @Published var showingApple: Bool {
        didSet { defaults.set(showingApple, forKey: "showAppleEvents") }
    }
    @Published var appleNote = ""
    @Published var appleBusy = false
    @Published private(set) var appleRows = [Day: [AgendaRow]]() { didSet { onChange?() } }
    private let apple = SystemCalendar()
    private var appleTask: Task<Void,Never>?
    var cardPositions: [CardKind: CardPlacement] {
        didSet { defaults.set(try? JSONEncoder().encode(cardPositions), forKey: "desktopPositions") }
    }
    @Published var cardSelection = CardKind.today
    weak var desktop: DesktopController?
    @Published var desktopKeyError = ""
    @Published var desktopPeeking = false
    @Published var agendaFocus: String?
    @Published var agendaPresentation = 0
    @Published var agendaQuery = ""
    private var editorOrigin: Screen = .calendar
    @Published var desktopAnchor: Day? {
        didSet { if oldValue != desktopAnchor { loadApple() } }
    }
    @Published var widgets: DesktopOptions {
        didSet {
            guard oldValue != widgets else { return }
            defaults.set(try? JSONEncoder().encode(widgets), forKey: "desktop")
            if widgets.period != oldValue.period || widgets.month.enabled != oldValue.month.enabled {
                if desktopAnchor != nil { desktopAnchor = nil } else { loadApple() }
            }
            desktop?.update(from: oldValue)
        }
    }
    enum SettingsPage: String, CaseIterable {
        case menu = "菜单栏", desktop = "桌面", agenda = "日程", general = "通用"
        case cards = "卡片设置", companion = "桌面伙伴", quota = "订阅额度"
        case ics = "订阅外部日历", dav = "CalDAV 与 iCloud", feishu = "飞书双向同步", mcp = "本地日程 MCP"

        var parent: Self? {
            switch self {
            case .menu, .desktop, .agenda, .general: return nil
            case .cards, .companion, .quota: return .desktop
            case .ics, .dav, .feishu, .mcp: return .agenda
            }
        }
        static let tabs = allCases.filter { $0.parent == nil }
    }
    @Published private(set) var settingsPage: SettingsPage = .menu
    @Published var settingsHelp: String?
    @Published var previewingAppearance = false
    @Published var monthPicker = MonthSelection(year: Day.bounds.lowerBound.year)
    @Published var screen: Screen = .calendar {
        didSet {
            if screen == .months && oldValue != .months { monthPicker = MonthSelection(year: selected.year) }
        }
    }
    @Published private(set) var reading: ClockReading
    @Published private(set) var selected: Day
    @Published private(set) var grid: [DayInfo] = []
    @Published private(set) var schedule: HolidaySchedule
    @Published var automaticHolidays: Bool {
        didSet { defaults.set(automaticHolidays,forKey:"autoHolidays") }
    }
    @Published private(set) var holidaySuccess: Date?
    private let holidayLoader: HolidaySchedule.Loader
    @Published private(set) var refreshing = false
    @Published private(set) var updateNote = ""
    @Published private(set) var holidayFailures = [Int:String]()
    @Published private(set) var loginStatus: SMAppService.Status = .notRegistered
    @Published private(set) var loginError = ""
    @Published private(set) var overrides: [String: HolidaySchedule.Kind] {
        didSet { defaults.set(try? JSONEncoder().encode(overrides), forKey: "overrides") }
    }
    @Published var options: ClockOptions {
        didSet {
            guard oldValue != options else { return }
            defaults.set(try? JSONEncoder().encode(options), forKey: "clock")
            if oldValue.mondayFirst != options.mondayFirst || oldValue.wheelByMonth != options.wheelByMonth {
                desktopAnchor = nil
                reloadGrid()
            }
            let zoneChanged = oldValue.primary != options.primary
            if zoneChanged || oldValue.secondary != options.secondary {
                let before = reading
                tick(reset: zoneChanged)
                if before == reading { onChange?() }
                if zoneChanged { desktopAnchor = nil; refreshSources() }
            } else {
                onChange?()
            }
        }
    }

    var onChange: (() -> Void)?
    private var applyingBackup = false
    func install(_ prefs: PortablePreferences, overrides restored: [String:HolidaySchedule.Kind]?) {
        applyingBackup = true
        defer { applyingBackup = false }
        if let restored { overrides = restored }
        automaticHolidays = prefs.automaticHolidays
        alerts = prefs.alerts
        options = prefs.clock
        widgets = prefs.widgets
        desktopAnchor = nil
        cardPositions = prefs.positions
        desktop?.restorePositions(prefs.positions)
        companion.options = prefs.pet
        companion.restorePlacement(prefs.petPosition)
        var quota = prefs.quota
        quota.enabled = companion.quota.options.enabled
        quota.selection = companion.quota.options.selection
        companion.quota.options = quota
        reloadAgenda(imported:true)
        companion.agendaChanged()
        reminders?.refresh()
        connections.refreshCachedRows()
        onChange?()
    }

    let almanac: Almanac
    private(set) var instant: Date
    let viewport = MonthViewport()
    var monthOffset: CGFloat {
        get { viewport.offset }
        set { if viewport.offset != newValue { viewport.offset = newValue } }
    }
    private(set) var precedingGrid = [DayInfo]()
    private(set) var followingGrid = [DayInfo]()
    var wheel = MonthWheel()
    private let defaults: UserDefaults
    var alternateRecovery: Bool {
        get { defaults.bool(forKey:"alternateRecovery") }
        set { defaults.set(newValue,forKey:"alternateRecovery") }
    }
    private let cache: URL
    var today: Day { reading.main.day }
    var detail: DayInfo { grid.first { $0.date == selected } ?? almanac.info(selected) }
    var menuContent: MenuContent {
        menuContent(options.menu, hints: menuHints())
    }

    func menuContent(_ style: MenuOptions, hints: [String] = []) -> MenuContent {
        let info = almanac.info(today)
        let mark = mark(for: info)
        var settings = options
        settings.menu = style
        return MenuContent(clock: reading, options: settings, info: info, mark: mark, hints: hints,
                           badge: mark.map { badgeText(for: today, mark: $0) })
    }

    init(resources: URL, defaults: UserDefaults = .standard, cache: URL, now: Date = Date(),
         agendaURL: URL? = nil, quotaClient: QuotaClient? = nil,
         holidayLoader: @escaping HolidaySchedule.Loader = HolidaySchedule.download, hub: CalendarHub? = nil) throws {
        updates = AppUpdates(defaults: defaults)
        self.holidayLoader = holidayLoader
        automaticHolidays = defaults.object(forKey:"autoHolidays") as? Bool ?? true
        holidaySuccess = defaults.object(forKey:"holidaySuccess") as? Date
        connections = hub ?? CalendarHub(vault:CalendarVault(file:(agendaURL?.deletingLastPathComponent() ?? cache)
            .appendingPathComponent("calendar-links.v1")))
        self.defaults = defaults
        self.cache = cache
        companion = CompanionController(defaults: defaults, resources: resources,
            directory: (agendaURL?.deletingLastPathComponent() ?? cache).appendingPathComponent("companion"), client: quotaClient)
        almanac = try Almanac(resources: resources)
        schedule = try HolidaySchedule(resources: resources, cache: cache)
        let decoder = JSONDecoder()
        cardPositions = defaults.data(forKey: "desktopPositions").flatMap {
            try? decoder.decode([CardKind: CardPlacement].self, from: $0)
        } ?? [:]
        widgets = defaults.data(forKey: "desktop").flatMap {
            try? decoder.decode(DesktopOptions.self, from: $0)
        } ?? DesktopOptions()
        alerts = defaults.data(forKey: "reminders").flatMap {
            try? decoder.decode(ReminderOptions.self, from: $0)
        } ?? ReminderOptions()
        agenda = AgendaFile(url: agendaURL ?? cache.appendingPathComponent("agenda.txt"))
        showingApple = defaults.bool(forKey: "showAppleEvents")
        overrides = defaults.data(forKey: "overrides").flatMap {
            try? decoder.decode([String: HolidaySchedule.Kind].self, from: $0)
        } ?? [:]
        let saved = defaults.data(forKey: "clock").flatMap {
            try? decoder.decode(ClockOptions.self, from: $0)
        } ?? ClockOptions()
        options = saved
        let initial = saved.reading(at: now)
        instant = now
        reading = initial
        selected = min(max(initial.main.day, Day.bounds.lowerBound), Day.bounds.upperBound)
        draft = AgendaDraft(day: initial.main.day)
        reloadGrid()
    }

    func beginWelcome(directory: URL, login: Bool, afterUpdate: Bool) -> Bool {
        guard WelcomePolicy.begin(defaults: defaults, directory: directory, login: login,
                                  afterUpdate: afterUpdate) else { return false }
        // Persist before installing timers. Skipping or closing the window keeps both checks off.
        updates.automatic(false)
        automaticHolidays = false
        return true
    }

    func tick(_ now: Date = Date(), reset: Bool = false) {
        let newMinute = floor(instant.timeIntervalSince1970 / 60) != floor(now.timeIntervalSince1970 / 60)
        instant = now
        let latest = options.reading(at: now)
        let newDay = today != latest.main.day
        let follow = reset || (newDay && selected == today && !composing)
        // On wake in the repeated hour, wall minutes can match while the countdown changed.
        if latest != reading || newMinute {
            reading = latest
            onChange?()
        }
        if follow { select(today) }
        if newDay {
            if desktopAnchor == widgets.period.initial(today, mondayFirst: options.mondayFirst) { desktopAnchor = nil }
            refreshSources()
        }
        reminders?.tick(now)
    }

    func select(_ date: Day) {
        guard Day.bounds.contains(date) else { return }
        monthOffset = 0
        let changingMonth = selected.first != date.first
        selected = date
        if changingMonth { reloadGrid() }
    }

    // Calendar navigation must not discard an open settings form.
    var editingSettings: Bool {
        connections.editing != nil || [.ics, .dav, .feishu].contains(settingsPage)
    }

    func showSettings(_ page: SettingsPage = .menu) {
        if page != .general && previewingAppearance { menuBar?.settings.hideAppearance() }
        settingsHelp = nil
        if connections.editing != nil { connections.editing = nil }
        if settingsPage == .dav && page != .dav { connections.resetDiscovery() }
        settingsPage = page
    }

    func endSettings() {
        showSettings(settingsParent ?? settingsPage)
    }

    var settingsParent: SettingsPage? {
        connections.editing == nil ? settingsPage.parent : .agenda
    }

    func backFromSettings() {
        if settingsHelp != nil { settingsHelp = nil; return }
        if let parent = settingsParent { showSettings(parent) }
        else { menuBar?.settings.close() }
    }

    func showToday() {
        select(today)
        screen = .calendar
    }

    private func reloadGrid() {
        monthOffset = 0
        if options.wheelByMonth {
            precedingGrid = []
            followingGrid = []
        } else {
            precedingGrid = monthGrid(selected.first.adding(months:-1))
            followingGrid = monthGrid(selected.first.adding(months:1))
        }
        grid = monthGrid(selected)
        loadApple()
    }

    func mark(for info: DayInfo) -> HolidaySchedule.Mark? {
        schedule.mark(info, override: overrides[info.date.iso])
    }

    // Keep stored 休 / 班 values compatible with old backups and workday rules.
    func badgeText(for day: Day, mark: HolidaySchedule.Mark) -> String {
        if mark.kind == .work { return "班" }
        return overrides[day.iso] == .rest ? "休" : "假"
    }

    func setOverride(_ kind: HolidaySchedule.Kind?, for date: Day) {
        overrides[date.iso] = kind
        if date == today { onChange?() }
        reminders?.refresh()
    }

    func checkHolidayUpdates() {
        guard automaticHolidays, defaults.string(forKey:"holidayAttempt") != today.iso else { return }
        refreshHolidays()
    }

    func refreshHolidays(year: Int? = nil) {
        guard !refreshing else { return }
        let years = year.map { [$0] } ?? [today.year, today.year + 1]
        if year == nil { defaults.set(today.iso,forKey:"holidayAttempt") }
        refreshing = true
        updateNote = ""
        Task {
            var copy = schedule
            var updated: [String] = []
            var failures: [String] = []
            for year in years {
                do {
                    try await copy.refresh(year:year,cache:cache,loader:holidayLoader)
                    updated.append(String(year))
                    holidayFailures[year] = nil
                } catch {
                    let reason = HolidaySchedule.failure(error)
                    holidayFailures[year] = reason
                    failures.append("\(year) 年\(reason)")
                }
            }
            if !updated.isEmpty {
                schedule = copy
                holidaySuccess = Date()
                defaults.set(holidaySuccess,forKey:"holidaySuccess")
                onChange?()
                reminders?.refresh()
            }
            refreshing = false
            var messages = updated.isEmpty ? [] : ["已更新 " + updated.joined(separator:"、") + " 年"]
            if !failures.isEmpty { messages.append(failures.joined(separator:"，") + "，保留原数据") }
            updateNote = messages.joined(separator:"。")
        }
    }

    func syncLogin() {
        loginStatus = SMAppService.mainApp.status
        if loginStatus == .enabled { loginError = "" }
    }

    func setLogin(_ enabled: Bool) {
        loginError = ""
        do {
            if enabled { try SMAppService.mainApp.register() }
            else { try SMAppService.mainApp.unregister() }
        } catch {
            loginError = "无法更改登录项。请将刻豆移到“应用程序”后重试。\n" + error.localizedDescription
        }
        syncLogin()
    }
}

extension ClockModel {
    var reminderPlan: ReminderPlan {
        let calendar = agendaCalendar
        return ReminderPlan(calendar:calendar, options:alerts, starts:connections.startsForZone(calendar.zone.identifier))
    }

    var agendaCalendar: AgendaCalendar {
        AgendaCalendar(almanac: almanac, holidays: schedule, overrides: overrides, zone: ClockOptions.zone(options.primary))
    }

    func hasEvents(_ info: DayInfo) -> Bool {
        if externalRows[info.date]?.isEmpty == false || appleRows[info.date]?.isEmpty == false { return true }
        let working = mark(for: info).map { $0.kind == .work } ?? !info.date.weekend
        return agenda.entries.contains { $0.occurs(on: info.date, lunar: info.lunar, working: working) }
    }

    func rows(on day: Day) -> [AgendaRow] {
        let info = almanac.info(day)
        let working = mark(for: info).map { $0.kind == .work } ?? !day.weekend
        let zone = ClockOptions.zone(options.primary)
        let local = agenda.entries.filter { $0.occurs(on: day, lunar: info.lunar, working: working) }
            .map { AgendaRow($0, on: day, zone: zone) }
        return (local + (appleRows[day] ?? []) + (externalRows[day] ?? [])).sorted {
            (($0.minute ?? -1), $0.title) < (($1.minute ?? -1), $1.title)
        }
    }

    func reloadAgenda(imported: Bool = false) {
        var copy = agenda
        let changed = copy.reload()
        if changed || copy.readError != agenda.readError {
            if changed && !imported { connections.agendaChanged() }
            agenda = copy
            companion.agendaChanged()
            reminders?.refresh()
        }
    }

    func showAgenda(_ scope: Scope = .day) {
        reloadAgenda()
        agendaFocus = nil
        agendaQuery = ""
        agendaPresentation += 1
        self.scope = scope
        screen = .agenda
    }

    func edit(_ entry: AgendaEntry? = nil, on date: Day? = nil) {
        let base = date ?? selected
        editorOrigin = screen == .agenda ? .agenda : .calendar
        draft = AgendaDraft(day: base, editing: entry)
        screen = .editor
    }

    func cancelEdit() {
        guard screen == .editor else { return }
        draft = AgendaDraft(day:selected)
        screen = editorOrigin
    }

    func save(_ changes: [AgendaEntry], replacing original: AgendaEntry?) throws {
        var copy = agenda
        try copy.commit(replacing: original, with: changes)
        let before = agenda.fingerprint
        agenda = copy
        connections.recordEdit(original,changes:changes,before:before,after:copy.fingerprint)
        companion.agendaChanged()
        if screen == .editor && !changes.isEmpty { companion.cue(.writing) }
        if let original { widgets.followEdit(original, changes: changes) }
        agendaFocus = nil
        agendaQuery = ""
        if let entry = changes.first {
            if entry.rule.annual {
                let day = agendaCalendar.anniversaries(entry, from: today).first
                if let day { select(day) }
                scope = day == nil ? .all : .day
            } else {
                if original == nil || !agendaCalendar.occurs(entry, on: selected) {
                    select(agendaCalendar.firstDate(entry, today: today) ?? entry.start)
                }
                scope = .day
            }
            if alerts.enabled && !notificationsAllowed && !permissionDenied { reminders?.requestPermission() }
        }
        reminders?.refresh(added: changes.filter { $0.line != original?.line })
        draft = AgendaDraft(day: selected)
        screen = .agenda
    }

    func refreshSources() {
        reloadAgenda()
        reminders?.refresh()
        loadApple()
    }

    func toggleApple(_ enabled: Bool) {
        guard enabled else {
            showingApple = false
            appleNote = ""
            loadApple()
            return
        }
        appleBusy = true
        Task {
            defer { appleBusy = false }
            do {
                showingApple = try await apple.request()
                appleNote = showingApple ? "" : "请在系统设置的日历权限中允许刻豆访问。"
                loadApple()
            } catch { appleNote = error.localizedDescription }
        }
    }

    func loadApple() {
        appleTask?.cancel()
        guard showingApple else {
            if !appleRows.isEmpty { appleRows = [:] }
            return
        }
        guard SystemCalendar.authorized else {
            appleRows = [:]
            appleNote = "日历权限不可用，请在系统设置中开启。"
            return
        }
        guard let first = grid.first, let last = grid.last else { return }
        let visible = options.wheelByMonth ? first.date...last.date :
            first.date.adding(days: -42)...last.date.adding(days: 42)
        var ranges = [visible, today...today.adding(days: 13)]
        if widgets.month.enabled {
            let days = desktopDays
            if let start = days.first, let end = days.last, start < first.date || end > last.date {
                ranges.append(start...end)
            }
        }
        let zone = agendaCalendar.zone
        appleTask = Task {
            let rows = await apple.read(ranges: ranges, zone: zone)
            guard !Task.isCancelled, showingApple else { return }
            appleRows = rows
            appleNote = ""
        }
    }
}
