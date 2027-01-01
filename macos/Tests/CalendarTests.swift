import AppKit
import CryptoKit
import SwiftUI

@main @MainActor
struct CalendarTests {
    static var checks = 0

    static func check(_ condition: @autoclosure () -> Bool, _ label: String,
                      line: Int = #line) {
        guard condition() else { fatalError("Line \(line): \(label)") }
        checks += 1
    }

    static func main() throws {
        let paths = CommandLine.arguments
        let resources = URL(fileURLWithPath: paths[1])
        let temp = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: temp, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: temp) }
        let almanac = try Almanac(resources: resources)
        let holidays = try HolidaySchedule(resources: resources, cache: nil)
        check(holidays.years.contains(2027), "bundled schedules")
        check(almanac.terms.count == 4800, "24 terms per year")
        for (date, name) in [(Day(1901,1,6),"小寒"), (Day(2100,12,22),"冬至"), (Day(2026,2,4),"立春"),
                             (Day(2026,2,18),"雨水"), (Day(2026,4,5),"清明"), (Day(2028,2,19),"雨水")] {
            check(almanac.terms[date] == name, "\(date.iso) \(name)")
        }
        check(almanac.lunar(Day(1901,2,18)) == nil, "before supported range")
        check(almanac.lunar(Day(1901,2,19))?.shortTitle == "正月", "first supported day")
        check(almanac.lunar(Day(2025,6,25))?.shortTitle == "六月", "regular June")
        check(almanac.lunar(Day(2025,7,25))?.shortTitle == "闰六月", "leap June")
        check(almanac.lunar(Day(2025,7,26))?.shortTitle == "初二", "leap day title")
        check(almanac.lunar(Day(2026,11,2))?.title == "丙午马年 九月廿四", "Windows reference date")
        check(almanac.lunar(Day(2026,2,16))?.title.hasPrefix("乙巳蛇年") == true, "before CNY")
        check(almanac.lunar(Day(2026,2,17))?.title == "丙午马年 正月初一", "CNY")
        check(almanac.info(Day(2027,2,6)).caption == "春节", "2027 CNY")
        check(holidays.mark(almanac.info(Day(2027,2,6)), override: nil, includePeriod: true)?.period
              == "2月5日 – 2月13日 · 共9天", "consecutive holiday dates")
        check(almanac.info(Day(2027,2,5)).caption == "除夕", "short lunar year end")
        check(almanac.info(Day(2010,2,14)).festivals == ["春节","情人节"], "festival priority")
        check(almanac.info(Day(2026,6,19)).caption == "端午", "Dragon Boat Festival")
        check(almanac.info(Day(2026,9,25)).caption == "中秋", "Mid-Autumn Festival")
        check(almanac.info(Day(2026,5,10)).caption == "母亲节", "floating holiday")
        check(almanac.info(Day(2026,10,3)).statutory, "National Day")
        check(almanac.info(Day(2025,5,2)).statutory, "May 2 from 2025")
        check(!almanac.info(Day(2024,5,2)).statutory, "older rules")
        check(HolidaySchedule().mark(almanac.info(Day(2027,2,5)), override: nil)?.kind == .rest, "offline")
        let work = almanac.info(Day(2027,2,14))
        check(work.date.weekend && holidays.mark(work, override: nil)?.kind == .work, "weekend make-up")
        check(holidays.mark(work, override: .rest)?.kind == .rest, "manual override")
        check(holidays.mark(almanac.info(Day(2026,10,6)), override: nil)?.kind == .rest, "extended holiday")
        check(holidays.mark(almanac.info(Day(2026,10,10)), override: nil)?.kind == .work, "adjusted workday")
        check(holidays.mark(almanac.info(Day(2026,11,3)), override: nil) == nil, "normal weekday")
        let source = try Data(contentsOf: resources.appendingPathComponent("holidays/2027.json"))
        check((try? HolidaySchedule.parse(source, year: 2026)) == nil, "reject mismatched year")
        let broken = Data("{\"year\":2027,\"days\":[]}".utf8)
        check((try? HolidaySchedule.parse(broken, year: 2027)) == nil, "reject empty schedule")
        try broken.write(to: temp.appendingPathComponent("2027.json"))
        let cached = try HolidaySchedule(resources: resources, cache: temp)
        check(cached.mark(work, override: nil)?.kind == .work, "invalid cache cannot erase bundled data")
        check(Day(iso: "2026-02-29") == nil && Day(iso: "2024-02-29") != nil, "strict validation")
        check(Day(2024,1,31).adding(months: 1) == Day(2024,2,29), "clamp leap month")
        check(Day(2026,12,31).adding(months: 1) == Day(2027,1,31), "year rollover")
        let monday = Day(2026,12,24).grid(mondayFirst: true)
        check(monday.count == 42 && monday[0] == Day(2026,11,30) && monday[41] == Day(2027,1,10), "grid")
        check(Day(2026,12,24).grid(mondayFirst: false).first?.weekday == 0, "Sunday first")

        let parse = ISO8601DateFormatter()
        let eve = parse.date(from: "2027-02-05T15:59:00Z")!
        let cny = eve.addingTimeInterval(60)
        try menuTests(almanac: almanac)
        var clock = ClockOptions()
        check(clock.reading(at: cny).main.time == "00:00", "Beijing midnight")
        clock.secondary = "America/Los_Angeles"
        let pair = clock.reading(at: cny)
        check(pair.second?.day == Day(2027,2,5) && pair.second?.time == "08:00", "different dates")
        let dst = parse.date(from: "2026-03-08T09:59:00Z")!
        check(clock.reading(at: dst).second?.time == "01:59" &&
              clock.reading(at: dst.addingTimeInterval(60)).second?.time == "03:00", "spring DST")
        let suite = "TickumoTests." + UUID().uuidString
        let defaults = UserDefaults(suiteName: suite)!
        defer { defaults.removePersistentDomain(forName: suite) }
        let model = try ClockModel(resources: resources, defaults: defaults, cache: temp, now: eve)
        model.tick(cny)
        check(model.selected == Day(2027,2,6), "follow midnight")
        let festival = model.almanac.info(model.today)
        check(model.badgeText(for: model.today, mark: model.mark(for: festival)!) == "假", "public holiday badge")
        model.setOverride(.rest, for: model.today)
        check(model.badgeText(for: model.today, mark: model.mark(for: festival)!) == "休", "manual rest badge")
        model.setOverride(.work, for: model.today)
        check(model.badgeText(for: model.today, mark: model.mark(for: festival)!) == "班", "work badge")
        model.setOverride(nil, for: model.today)
        model.options.menu.mode = .dayIcon
        model.select(Day(2027,1,1))
        model.tick(cny.addingTimeInterval(86400))
        check(model.selected == Day(2027,1,1), "preserve selection at midnight")
        check(model.menuContent.day == 7 && model.menuContent.icon == .calendar, "icon follows today, not selection")
        model.showToday()
        check(model.selected == Day(2027,2,7), "today")
        model.select(Day(2100,12,31))
        model.select(Day(2101,1,1))
        check(model.selected == Day(2100,12,31), "upper bound")
        model.select(Day(1901,1,1))
        check(model.grid.count == 35, "lower bound")
        model.setOverride(.rest, for: work.date)
        model.options.mondayFirst = false
        model.options.secondary = "America/Los_Angeles"
        let vault = CalendarVault(file: temp.appendingPathComponent("sample-links"), testingKey: SymmetricKey(size: .bits256))
        let hub = CalendarHub(vault: vault, http: CalendarHTTP { _ in
            fatalError("Rendering settings must not contact a provider")
        })
        let restored = try ClockModel(resources: resources, defaults: defaults, cache: temp, now: cny,
                                      quotaClient: SampleQuota.client, hub: hub)
        settingsNavigation(restored)
        check(restored.mark(for: work)?.kind == .rest && restored.grid.first?.date.weekday == 0 &&
              restored.reading.second?.title == "洛杉矶", "persistence")
        check(restored.options.menu.mode == .dayIcon, "restore menu style")
        restored.options.menu = MenuOptions()
        check(restored.options.secondary == clock.secondary && !restored.options.mondayFirst, "reset only menu")
        restored.setOverride(nil, for: work.date)
        check(restored.mark(for: work)?.kind == .work, "clear override")

        try agendaTests(model: restored, folder: temp, now: cny)
        try desktopTests(resources: resources, temp: temp, now: cny)
        try quotaTests(temp: temp, now: cny)
        try calendarNavigation(resources,temp)
        try almanacParity(almanac)
        try updateTests(temp,resources:resources)
        try phaseNineTests(temp,resources,almanac)
        if ProcessInfo.processInfo.environment["TICKUMO_SOAK"] == "1" {
            try soak(resources:resources,temp:temp)
        }
        try phaseSixTests(resources,temp,almanac)
        try connectionTests(temp: temp, resources: resources, almanac: almanac)
        try companionTests(resources: resources, temp: temp, now: cny)
        if let reference = ProcessInfo.processInfo.environment["LUNAR_REFERENCE"] {
            let rows = try String(contentsOfFile: reference, encoding: .utf8).split(whereSeparator: \.isNewline)
            var day = Day(1901,2,19)
            for row in rows {
                let lunar = almanac.lunar(day)!
                check(row == "\(lunar.year),\(lunar.month),\(lunar.leap ? 1 : 0),\(lunar.day)", day.iso)
                day = day.adding(days: 1)
            }
            check(day == Day(2101,1,1), "complete .NET coverage")
        }
        if paths.count > 2 {
            try images(model: restored, directory: URL(fileURLWithPath: paths[2]), now: cny)
        }
        print("PASS — \(checks) checks")
    }

    static func settingsNavigation(_ model: ClockModel) {
        typealias Page = ClockModel.SettingsPage
        check(Page.tabs == [.menu, .desktop, .agenda, .general], "four primary settings sections")
        model.showToday()
        model.showSettings()
        check(model.settingsPage == .menu && model.settingsParent == nil, "default preview")
        for (parent, details) in [(Page.desktop, [Page.cards, .companion, .quota]), (.agenda, [.ics, .dav, .feishu, .mcp])] {
            for detail in details {
                model.showSettings(detail)
                check(model.settingsParent == parent, "direct settings destination \(detail)")
                model.backFromSettings()
                check(model.screen == .calendar && model.settingsPage == parent, "back to \(parent)")
                model.backFromSettings()
                check(model.screen == .calendar, "back to calendar from \(parent)")
            }
        }
        model.showSettings(.agenda)
        model.connections.editing = "sample"
        model.backFromSettings()
        check(model.connections.editing == nil && model.settingsPage == .agenda && model.screen == .calendar,
              "cancel editing without leaving agenda settings")
        model.connections.editing = "sample"
        model.showToday()
        check(model.connections.editing == "sample" && model.updateBlocked, "calendar navigation keeps connection editor")
        model.endSettings()
        check(model.connections.editing == nil && !model.updateBlocked, "leaving settings releases sync and updates")
        let past = FeedEvent(title: "以前", start: model.today.adding(days: -2), end: model.today.adding(days: -1), minute: nil)
        let span = FeedEvent(title: "项目会议", start: past.start, end: model.today, minute: nil)
        let today = FeedEvent(title: "会议小结", start: model.today, end: model.today, minute: 720)
        let items = [today, past, span]
        check(CalendarPreview.rows(items, today: model.today, future: true, query: "会议") == [span, today],
              "preview retains current spans and sorts dates")
        check(CalendarPreview.rows(items, today: model.today, future: false, query: "  以前 ") == [past],
              "preview supports history and trimmed query")
        check(!model.companion.quota.hasScanned && !model.companion.options.enabled, "navigation does not opt into desktop features")
    }

    static func images(model: ClockModel, directory: URL, now: Date) throws {
        _ = NSApplication.shared
        NSApp.setActivationPolicy(.accessory)
        NSApp.finishLaunching()
        let menu = MenuBar(model: model)
        let pasteboard = NSPasteboard.withUniqueName()
        defer { pasteboard.releaseGlobally() }
        for readOnly in [true, false] {
            let prompt = AgendaBridge.setupPrompt(readOnly: readOnly)!
            check(ConnectionSettings.copyPrompt(prompt, to: pasteboard) &&
                  pasteboard.string(forType: .string) == prompt && prompt.contains("--read-only") == readOnly,
                  "copy current MCP prompt to private pasteboard")
        }
        RunLoop.main.run(until: Date().addingTimeInterval(0.15))
        menu.item.button?.performClick(nil)
        RunLoop.main.run(until: Date().addingTimeInterval(0.15))
        check(menu.popover.isShown && model.screen == .calendar, "status button opens calendar")
        try navigationEvents(menu)
        menu.item.button?.performClick(nil)
        RunLoop.main.run(until: Date().addingTimeInterval(0.15))
        check(!menu.popover.isShown, "second click closes calendar")
        menu.presentSettings()
        RunLoop.main.run(until: Date().addingTimeInterval(0.15))
        guard let preferences = menu.settings.main else { fatalError("missing settings window") }
        check(!menu.popover.isShown && preferences.isVisible && preferences.contentView?.bounds.size == SettingsView.size,
              "settings has an independent 520 x 620 window")
        try focusImages(model, directory: directory)
        model.showSettings(.agenda)
        model.connections.editing = "sample"
        menu.presentCalendar()
        menu.popover.performClose(nil)
        check(model.connections.editing == "sample" && preferences.isVisible, "closing calendar leaves settings form alive")
        menu.presentSettings()
        check(menu.settings.main === preferences && model.connections.editing == "sample", "reuse settings without discarding edits")
        menu.settings.close()
        check(menu.settings.main == nil && model.connections.editing == nil, "closing settings releases connection editor")
        try settingsImages(menu, directory: directory)
        inactiveSwitches()
        try releaseImages(menu:menu,directory:directory)
        try menuImages(menu, directory: directory, now: now)
        try model.save(["2027-02-06|09:30 给家里拜年", "2027-02-06|18:00 家庭聚餐", "农历 01-02|回娘家",
                        "提前 1 倒数 2027-02-12|返程", "每周 2027-02-08|10:00 读书会"].compactMap(AgendaEntry.parse),
                       replacing: nil)
        model.noticeStatus = "尚未允许系统通知，日程暂时无法提醒。"
        try desktopImages(menu: menu, directory: directory, now: now)
        try companionImages(menu: menu, directory: directory, now: now)
        let controller = menu.popover.contentViewController!
        let rect = NSRect(x: 0, y: 0, width: Panel.width, height: Panel.height)
        let window = NSWindow(contentRect: rect, styleMask: [.borderless], backing: .buffered, defer: false)
        window.contentViewController = controller
        window.setContentSize(rect.size)
        let settingsRect = NSRect(origin: .zero, size: SettingsView.size)
        let settingsWindow = NSWindow(contentRect: settingsRect, styleMask: [.borderless], backing: .buffered, defer: false)
        let preferencesView = NSHostingView(rootView: SettingsView(model: model, hub: model.connections))
        settingsWindow.contentView = preferencesView
        preferencesView.frame = settingsRect
        // A nil destination renders the independent settings window.
        let captures: [(String, ClockOptions.Theme, ClockModel.Screen?)] = [
            ("light", ClockOptions.Theme.light, ClockModel.Screen.calendar),
            ("dark", .dark, .calendar), ("settings", .light, nil),
            ("day-icon", .dark, nil), ("custom", .light, nil),
            ("long-menu", .light, nil), ("missing-year", .dark, .calendar),
            ("test-notice", .dark, nil),
            ("settings-desktop", .light, nil), ("settings-agenda", .light, nil), ("settings-general", .dark, nil),
            ("settings-cards", .light, nil), ("settings-companion", .light, nil), ("settings-quota", .dark, nil),
            ("backup", .light, .backup), ("settings-connect", .light, nil), ("settings-mcp", .dark, nil),
            ("settings-dav", .light, nil), ("settings-feishu", .light, nil),
            ("settings-desktop-active", .dark, nil), ("settings-general-light", .light, nil),
            ("settings-sync", .light, nil), ("settings-repair", .dark, nil), ("settings-edit", .light, nil),
            ("almanac", .light, .almanac), ("almanac-dark", .dark, .almanac),
            ("almanac-boundary", .light, .almanac), ("weeks", .light, .calendar),
            ("large-calendar", .dark, .calendar), ("continuous", .dark, .calendar), ("months", .dark, .months), ("years", .light, .months),
            ("years-last", .dark, .months), ("agenda", .light, .agenda),
            ("editor", .light, .editor), ("manage", .dark, .agenda), ("edit", .dark, .editor),
            ("import", .light, .importing), ("today", .light, .calendar)
        ]
        for (name, theme, screen) in captures {
            model.options.menu = MenuOptions()
            model.notificationsAllowed = name == "test-notice"
            model.noticeStatus = model.notificationsAllowed ? "已允许通知 · 已安排 5 项提醒" : "尚未允许系统通知，日程暂时无法提醒。"
            if name == "long-menu" {
                model.options.menu.mode = .custom
                model.options.menu.lunar = true
                model.options.menu.second = true
                model.options.menu.special = true
            } else if name == "day-icon" {
                model.options.menu.mode = .dayIcon
            } else if name == "custom" {
                model.options.menu.mode = .custom
                model.options.menu.icon = .calendar
                model.options.menu.monochrome = true
                model.options.menu.date = false
                model.options.menu.weekday = false
                model.options.menu.lunar = true
                model.options.menu.stacked = true
                model.options.menu.second = true
            }
            model.options.theme = theme
            if name == "today" {
                model.options = ClockOptions()
                model.tick()
            } else {
                model.options.mondayFirst = true
                model.tick(now)
            }
            model.showToday()
            model.options.weekNumbers = ["weeks", "continuous", "large-calendar"].contains(name)
            model.options.accent = name == "large-calendar" ? .blue : .violet
            model.options.calendarType = name == "large-calendar" ? .large : .regular
            model.options.wheelByMonth = name != "continuous"
            if name == "large-calendar" { model.select(Day(2026,10,1)) }
            if name == "weeks" { model.select(Day(2026,3,3)) }
            if name == "missing-year" { model.select(Day(2028,12,25)) }
            if name == "continuous" { model.scrollMonth(91) }
            if name == "almanac-dark" { model.select(Day(2026,9,25)) }
            if name == "almanac-boundary" { model.select(Day(1901,1,1)) }
            if name == "years-last" { model.select(Day.bounds.upperBound) }
            if name == "agenda" { model.showAgenda(.upcoming) }
            if name == "manage" { model.showAgenda(.all) }
            if name == "editor" {
                model.edit()
                model.draft.text = "明天下午三点约朋友喝茶\n下周一9点出发"
                model.draft.reference = now
            }
            if name == "edit" { model.edit(model.agenda.entries[1]) }
            if name == "import" {
                model.draft.text = "2027-02-06|09:30 给家里拜年\n分钟 15 工作日 2027-02-14|09:30 站会\n农历 08-15|中秋团聚"
            }
            if name == "settings-desktop-active" {
                model.widgets.today.enabled = true
                model.companion.options.enabled = true
            } else if name == "settings-general-light" {
                model.widgets.today.enabled = false
                model.companion.options.enabled = false
            }
            if name == "settings-sync" {
                var calendar = CalendarLink(.ics, name: "课程表", endpoint: "https://example.invalid/feed")
                calendar.lastSuccess = Date()
                calendar.sourceZone = model.agendaCalendar.zone.identifier
                calendar.paused = true
                model.connections.configure(calendar)
                var link = CalendarLink(.feishu, name: "刻豆 · 日程", endpoint: "sample", color: 1)
                link.writable = true
                link.zone = calendar.sourceZone
                link.sourceZone = calendar.sourceZone
                link.lastSuccess = Date()
                model.connections.configure(link)
                check(!model.connections.needsAttention && model.connections.displayedLinks.first?.kind == .ics,
                      "healthy calendars stay in stored order")
            } else if name == "settings-repair" {
                var link = model.connections.links.last!
                link.needsShare = true
                model.connections.configure(link)
                check(model.connections.needsAttention && model.connections.displayedLinks.first?.kind == .feishu &&
                      model.connections.links.first?.kind == .ics, "Feishu issue on top without reordering storage")
            }
            if screen == nil {
                let tabs: [String: ClockModel.SettingsPage] = ["settings-desktop": .desktop, "settings-agenda": .agenda,
                    "settings-general": .general, "settings-companion": .companion, "settings-quota": .quota,
                    "settings-cards": .cards, "settings-connect": .ics, "settings-mcp": .mcp, "settings-dav": .dav,
                    "settings-feishu": .feishu, "settings-general-light": .general, "settings-desktop-active": .desktop,
                    "settings-sync": .agenda, "settings-repair": .agenda, "settings-edit": .agenda]
                model.showSettings(name == "test-notice" ? .agenda : (tabs[name] ?? .menu))
                if name == "settings-edit" { model.connections.editing = model.connections.links.last?.id }
            } else {
                model.screen = screen!
                if name == "years" || name == "years-last" { model.monthPicker.showYears() }
            }
            check(menu.item.button?.title == model.menuContent.title, "live status item")
            window.appearance = menu.popover.appearance
            settingsWindow.appearance = menu.popover.appearance
            let view: NSView = screen == nil ? preferencesView : controller.view
            let rect = view.bounds
            RunLoop.main.run(until: Date().addingTimeInterval(0.22))
            view.layoutSubtreeIfNeeded()
            let rep = view.bitmapImageRepForCachingDisplay(in: rect)!
            view.cacheDisplay(in: rect, to: rep)
            let data = rep.representation(using: .png, properties: [:])!
            check(data.count > 5000, "render \(name)")
            try data.write(to: directory.appendingPathComponent("\(name).png"))
        }

        // Exercise the actual selector from a background thread. Run last
        // because this switches the fixture from its fixed date to real time.
        model.tick(Date().addingTimeInterval(-86400))
        model.showToday()
        let previousDay = model.today
        var published = false
        let observation = model.$reading.dropFirst().sink { _ in
            precondition(Thread.isMainThread, "background calendar notification published off-main")
            published = true
        }
        DispatchQueue.global().async {
            NotificationCenter.default.post(name: .NSCalendarDayChanged, object: nil)
        }
        let deadline = Date().addingTimeInterval(3)
        while !published && Date() < deadline {
            RunLoop.main.run(until: Date().addingTimeInterval(0.01))
        }
        observation.cancel()
        check(published && model.today != previousDay && model.selected == model.today,
              "background day change refreshes the clock and selection on the main thread")
    }

    private static func inactiveSwitches() {
        let rect = NSRect(x: 0, y: 0, width: 76, height: 24)
        let window = NSWindow(contentRect: rect, styleMask: [.borderless], backing: .buffered, defer: false)
        for dark in [false, true] {
            let view = NSHostingView(rootView: HStack(spacing: 0) {
                Toggle("On", isOn: .constant(true))
                Toggle("Off", isOn: .constant(false))
            }
            .toggleStyle(SettingsToggleStyle(.switchOnly))
            .background(Palette(dark: dark).paper)
            .environment(\.colorScheme, dark ? .dark : .light)
            .environment(\.controlActiveState, .inactive))
            window.contentView = view
            view.frame = rect
            view.layoutSubtreeIfNeeded()
            let rep = view.bitmapImageRepForCachingDisplay(in: rect)!
            view.cacheDisplay(in: rect, to: rep)
            // Sample each track on the side opposite its white thumb, at either backing scale.
            func violet(at x: Int) -> Bool {
                guard let c = rep.colorAt(x: x * rep.pixelsWide / 76, y: rep.pixelsHigh / 2)?.usingColorSpace(.sRGB)
                else { return false }
                return c.blueComponent - c.greenComponent > 0.15
            }
            check(!window.isKeyWindow && violet(at: 10) && !violet(at: 66), "inactive switch colors, dark=\(dark)")
        }
    }
}
