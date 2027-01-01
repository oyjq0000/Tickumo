import AppKit

extension CalendarTests {
    static func almanacParity(_ almanac: Almanac) throws {
        let start = Day(1901,2,19)
        check(almanac.details(start.adding(days:-1)) == nil && almanac.details(start) != nil, "lower lunar boundary")
        check(almanac.details(Day(1949,10,1))?.day == "甲子", "GanZhi day anchor")
        check(almanac.details(Day(1986,5,29))?.star == "斗木獬", "Xiu anchor")
        check(almanac.details(Day(2025,7,20))?.season == "初伏 第1天", "first fu")
        check(almanac.details(Day(2026,2,4))?.month == "庚寅" &&
              almanac.lunar(Day(2026,2,4))?.yearTitle == "乙巳蛇年", "Li Chun differs from CNY")
        check(almanac.details(Day(2027,2,6))?.moon == "新月（朔）", "CNY moon")
        check(almanac.monthYear(Day(2027,2,5)) == "2月6日起为丁未羊年", "month transition")
        check(almanac.monthYear(Day(2022,2,1)) == "壬寅虎年", "CNY on first")
        check(almanac.monthYear(Day(1901,1,1)).isEmpty, "no unsupported zodiac")
        check(Day(2021,1,1).isoWeek == 53 && Day(2024,12,30).isoWeek == 1, "ISO week years")
        check(Day(2024,12,31).dayOfYear == 366 && Day(2024,12,31).yearPercent == 100, "leap year")
        let day = almanac.details(Day(1949,10,1))!
        check(day.hourPillar(23) == "甲子" && day.hourPillar(0) == "甲子" &&
              day.hourPillar(1) == "乙丑" && day.hourPillar(24) == nil, "Zi hour")
        guard let path = ProcessInfo.processInfo.environment["ALMANAC_REFERENCE"] else { return }
        let rows = try String(contentsOfFile: path, encoding: .utf8).split(whereSeparator: \.isNewline)
        var date = start
        for row in rows {
            let a = almanac.details(date)!
            let values: [String] = [almanac.lunar(date)!.yearTitle, a.month, a.day, a.hourPillar(date.dayOfYear % 24)!,
                a.officer, a.yi, a.ji, a.clash, a.nayin, a.spirit, a.yellow ? "黄道" : "黑道", a.joy, a.wealth,
                a.taboo, a.star, a.region, a.season ?? "", a.hou, a.moon, "「\(a.verse)」—— \(a.author)",
                String(date.isoWeek), almanac.monthYear(date)]
            let computed = values.joined(separator:"|")
            if computed != row { fatalError("Windows \(date.iso) \(row) vs Mac \(computed)") }
            checks += 1
            date = date.adding(days:1)
        }
        check(date == Day(2101,1,1), "complete Windows almanac coverage")
        print("Windows Almanac and CalendarData passed for \(rows.count) days × 22 fields")
    }
}

extension CalendarTests {
    static func calendarNavigation(_ resources: URL, _ temp: URL) throws {
        let suite = "TickumoCalendar." + UUID().uuidString
        let defaults = UserDefaults(suiteName: suite)!
        defer { defaults.removePersistentDomain(forName: suite) }
        let date = Day(2027,2,6)
        let now = date.instant(540,in:ClockOptions.zone(ClockOptions.beijing))!
        let file = temp.appendingPathComponent("seven-agenda.txt")
        let agenda = """
        2027-02-06|全天记录
        2027-02-05 2027-02-07|09:00 跨天行程
        2027-02-06|08:59 过去了
        2027-02-06|09:15 私人会议
        2027-02-07|09:15 明天会议
        """
        try Data(agenda.utf8).write(to:file)
        let model = try ClockModel(resources:resources,defaults:defaults,cache:temp,now:now,agendaURL:file)
        let timeline = model.agendaTimeline(in: model.rows(on: date))
        check(timeline.next?.compactRemaining == "15分钟后" && timeline.upcoming.map(\.title) == ["私人会议"],
              "all-day and continuing events never start countdowns")
        check(timeline.pastIDs.count == 1 && timeline.next?.row.title == "私人会议",
              "today uses the same timeline for past rows and the next event")
        check(model.nextAgenda(in: model.rows(on: date.adding(days: 1))) == nil, "no tomorrow countdown")
        var merged = model.reminderPlan
        let mergedRow = timeline.upcoming[0]
        merged.starts[mergedRow.local!.line] = [now.addingTimeInterval(903), now.addingTimeInterval(921)]
        let sameMinute = AgendaTimeline(rows: [mergedRow], today: date, instant: now, plan: merged)
        check(sameMinute.next?.count == 2 && sameMinute.upcoming.count == 1,
              "two synced starts in the same minute keep their count and share one row")
        check(model.options.agendaTip == .time && model.nextAgendaHint() == "下一项  09:15 · 15 分钟后","private tooltip")
        check(model.menuContent.details.contains("雨水") && !model.menuContent.details.contains("私人"), "next term and privacy")
        model.options.agendaTip = .title
        check(model.nextAgendaHint()?.contains("私人会议") == true,"title opt in")
        model.externalRows = [date:[AgendaRow(id:"e",title:"订阅",day:date,minute:555,source:"示例")]]
        model.tick(now.addingTimeInterval(15*60))
        check(model.nextAgendaHint()?.contains("共 2 项） · 现在开始") == true,"equal time count")
        model.options.agendaTip = .off
        check(!model.menuContent.details.contains("下一项"),"tip disabled")
        let current = model.nextAgenda(in: model.rows(on: date))
        check(current?.count == 2 && current?.compactRemaining == "现在开始" &&
              current?.row.id == model.desktopTimeline.next?.row.id,
              "same-minute grouping is independent of tooltip privacy")
        model.options.agendaTip = .time
        model.tick(now.addingTimeInterval(16*60))
        check(model.nextAgendaHint() == nil,"no past or tomorrow tip")
        check(model.desktopTimeline.next == nil && model.coming.first?.day == date.adding(days: 1),
              "tomorrow remains visible on the card with no countdown")
        check(model.holidayHint(date) == "春节假期 2/9 天 · 新春快乐","spring progress")
        check(model.holidayHint(date.adding(days:-1))?.contains("距羊年 1 天") == true,"spring countdown")
        check(model.grid.count == 28,"four week February")
        check(model.calendarKey(124) && model.selected == date.adding(days:1),"right day")
        check(model.calendarKey(125) && model.selected == date.adding(days:8),"down week")
        check(model.calendarKey(126) && model.calendarKey(123) && model.selected == date,"up and left")
        check(model.calendarKey(36) && model.screen == .almanac,"open almanac")
        check(model.calendarKey(121) && model.selected == Day(2027,3,6) && model.grid.count == 35,"page down")
        check(model.calendarKey(116) && model.calendarKey(53) && model.screen == .calendar,"page up and escape")
        model.select(Day(2028,1,31))
        model.screen = .months
        check(model.monthPicker.year == 2028 && !model.monthPicker.choosingYear, "picker starts with selected year")
        check(model.calendarKey(121) && model.monthPicker.year == 2029 && model.selected == Day(2028,1,31), "preview next year")
        model.monthPicker.showYears()
        check(model.calendarKey(116) && model.monthPicker.range == 2010...2019, "page up one decade")
        check(model.calendarKey(53) && model.screen == .months && model.monthPicker.year == 2029, "escape preserves candidate year")
        check(model.calendarKey(53) && model.screen == .calendar && model.selected == Day(2028,1,31), "cancel year without committing")
        model.screen = .months
        model.chooseMonth(2)
        check(model.selected == Day(2028,2,29) && model.screen == .calendar, "picker clamps leap February")
        model.screen = .months
        model.monthPicker.showYears()
        model.monthPicker.choose(2100)
        model.chooseMonth(2)
        check(model.selected == Day(2100,2,28), "picker clamps nonleap century")
        var picker = MonthSelection(year: 1901)
        check(!picker.canStep(-1), "cannot go below 1901")
        picker.showYears()
        check(!picker.canStep(-1) && picker.cells.first == 1901, "first decade")
        var seen = Set<Int>()
        for _ in 0..<20 {
            check(picker.cells.count == 12 && picker.cells.allSatisfy(MonthSelection.years.contains), "only selectable years in grid")
            seen.formUnion(picker.range)
            picker.step(1)
        }
        check(seen == Set(1901...2100) && !picker.canStep(1) && picker.cells.last == 2100, "all two hundred years in twenty pages")
        picker.choose(2101)
        check(picker.choosingYear && picker.year == 1901, "invalid year leaves picker open")
        check(MonthSelection.typedYear("2100") == 2100 && MonthSelection.typedYear("1901") == 1901 &&
              ["1900","2101","20","2O26","-1"].allSatisfy { MonthSelection.typedYear($0) == nil }, "typed year validation")
        model.showToday()
        model.edit()
        check(!model.calendarKey(36) && !model.calendarKey(124) && model.screen == .editor, "no editor interference")
        let selectedDay = model.selected
        model.draft.text = "临时草稿"
        model.cancelEdit()
        check(model.screen == .calendar && model.selected == selectedDay && model.draft.text.isEmpty,"cancel to calendar")
        model.showAgenda(.upcoming)
        model.agendaQuery = "搜索词"
        model.edit()
        model.cancelEdit()
        check(model.screen == .agenda && model.scope == .upcoming && model.agendaQuery == "搜索词","cancel preserves search")
        model.showAgenda(.all)
        check(model.agendaQuery.isEmpty,"opening a new agenda clears search")
        check(DesktopCard.periodRowLimit(height:44,scale:1) == 2 && DesktopCard.periodRowLimit(height:44,scale:1.5) == 1,"week card fits fonts")
        model.showToday()
        model.options.mondayFirst = false
        check(model.grid.count == 35 && model.grid[1].date.isoWeek == 5,"Sunday-first row Monday ISO week")
        var wheel = MonthWheel()
        func move(_ y:CGFloat,_ t:TimeInterval,_ precise: Bool = true,_ inertia: Bool = false) -> CGFloat {
            wheel.movement(delta:y,precise:precise,timestamp:t,began:false,momentum:inertia,byMonth:true)
        }
        check(move(-18,0) == 0 && move(-24,0.05) == 300 && move(-42,0.1) == 0,"single gesture")
        check(move(-50,0.5,true,true) == 0 && move(1,1,false) == -300,"inertia and mouse wheel")
        model.scrollMonth(300)
        check(model.selected == Day(2027,3,6) && model.monthOffset == 0,"month wheel")
        model.options.wheelByMonth = false
        model.scrollMonth(103)
        check(model.monthOffset == 103 && model.selected == Day(2027,3,6),"partial scroll")
        model.scrollMonth(115)
        check(model.monthOffset == -82 && model.selected == Day(2027,4,6),"normalize scroll")
        model.scrollMonth(-218)
        check(model.monthOffset == 0 && model.selected == Day(2027,3,6),"reverse scroll")
        model.select(Day.bounds.lowerBound)
        model.scrollMonth(-40)
        check(model.calendarKey(123) && model.monthOffset == 0 && model.selected == Day.bounds.lowerBound,"lower clamp")
        model.select(Day.bounds.upperBound)
        model.scrollMonth(100)
        check(model.calendarKey(124) && model.monthOffset == 0 && model.selected == Day.bounds.upperBound,"upper clamp")

        var old = DesktopOptions()
        check(old.calendarKey == "C", "default calendar hotkey")
        old.quickKey = "C"
        check(old.calendarKey == "", "existing shortcut keeps priority")
        model.options.weekNumbers = true
        model.widgets.calendarKey = "G"
        model.options.agendaTip = .off
        let reload = try ClockModel(resources:resources,defaults:defaults,cache:temp,now:now,agendaURL:file)
        check(reload.options.weekNumbers && !reload.options.wheelByMonth && reload.options.agendaTip == .off &&
              reload.widgets.calendarKey == "G", "calendar settings persisted")
        var prefs = PortablePreferences(reload)
        prefs.widgets.quickKey = "G"
        let invalid: Void? = try? prefs.validate()
        check(invalid == nil,"reject shortcut collisions on restore")
        let legacy = try JSONDecoder().decode(ClockOptions.self,from:Data("{}".utf8))
        check(!legacy.weekNumbers && legacy.wheelByMonth && legacy.agendaTip == .time,"old clock settings migrate")
        let win = "# ChinaClock 配置备份 v1\n[settings]\nNextAgendaTip=2\nShowWeekNumbers=True\nCalendarWheelByMonth=False\nHotkeyEnabled=False"
        let imported = try WindowsBackup(Data(win.utf8),base:PortablePreferences()).content.preferences
        check(imported.clock.weekNumbers && !imported.clock.wheelByMonth && imported.clock.agendaTip == .title &&
              imported.widgets.calendarKey == "", "Windows calendar preferences")
        model.options.primary = "America/Los_Angeles"
        let dst = Day(2026,3,8)
        model.tick(ISO8601DateFormatter().date(from:"2026-03-08T09:59:00Z")!)
        model.options.agendaTip = .time
        model.externalRows = [dst:[AgendaRow(id:"c",title:"跳过",day:dst,minute:121,source:"演示"),
                                   AgendaRow(id:"d",title:"提醒",day:dst,minute:180,source:"演示")]]
        check(model.nextAgendaHint() == "下一项  03:00 · 1 分钟后","DST skips nonexistent hour")
        check(model.coming.map(\.id) == ["d"] && model.desktopTimeline.next?.compactRemaining == "1分钟后",
              "card skips nonexistent hour")
        model.tick(ISO8601DateFormatter().date(from:"2026-03-08T08:55:00Z")!)
        check(model.desktopTimeline.next?.compactRemaining == "1小时5分后", "compact mixed duration")
        model.tick(ISO8601DateFormatter().date(from:"2026-03-08T09:00:00Z")!)
        check(model.desktopTimeline.next?.compactRemaining == "1小时后", "compact exact hour")
        model.externalRows = [:]
        let daily = AgendaEntry.parse("每天 2026-03-07|02:30 测试")!
        try model.save([daily], replacing: nil)
        let adjusted = model.coming.first
        var plan = model.reminderPlan
        plan.options.enabled = true
        plan.options.lead = 0
        let notice = plan.notices([daily], after: model.instant).first
        check(notice?.detail.contains("03:00") == true, "gap notification label uses actual local time")
        check(adjusted?.minute == 180 && adjusted?.startInstant == notice?.due &&
              model.nextAgendaHint() == "下一项  03:00 · 1 小时后", "local gap follows reminder time")
        check(adjusted?.local?.minute == 150 && AgendaRow(daily, on: dst).minute == 150 &&
              model.rows(on: dst.adding(days: 1)).first?.minute == 150, "original recurring time stays editable")
        model.tick(ISO8601DateFormatter().date(from:"2026-03-08T10:01:00Z")!)
        check(model.desktopTimeline.pastIDs == [adjusted!.id] && model.desktopTimeline.next == nil,
              "shifted occurrence becomes past after 03:00")
    }
}

extension CalendarTests {
    static func navigationEvents(_ menu: MenuBar) throws {
        let model = menu.model
        let window = menu.popover.contentViewController!.view.window!
        let start = model.selected
        func key(_ code: UInt16, _ chars: String, in target: NSWindow? = nil) {
            let e = NSEvent.keyEvent(with: .keyDown, location:.zero, modifierFlags:[],
                 timestamp:ProcessInfo.processInfo.systemUptime, windowNumber:(target ?? window).windowNumber,
                 context:nil, characters:chars, charactersIgnoringModifiers:chars, isARepeat:false, keyCode:code)!
            NSApp.sendEvent(e)
            RunLoop.main.run(until:Date().addingTimeInterval(0.07))
        }
        key(124,"\u{f703}")
        check(model.selected == start.adding(days:1), "panel arrow routing")
        key(36,"\r")
        check(model.screen == .almanac,"panel opens details")
        key(53,"\u{1b}")
        check(menu.popover.isShown && model.screen == .calendar, "escape returns to calendar")
        model.screen = .months
        model.monthPicker.showYears()
        key(53,"\u{1b}")
        check(menu.popover.isShown && model.screen == .months && !model.monthPicker.choosingYear, "escape returns to month grid")
        key(53,"\u{1b}")
        check(menu.popover.isShown && model.screen == .calendar, "escape cancels month picker")
        model.select(start)
        func scroll(at y:CGFloat) {
            let point = window.convertPoint(toScreen: NSPoint(x:200,y:y))
            let wheel = CGEvent(scrollWheelEvent2Source:nil,units:.line,wheelCount:1,wheel1:-1,wheel2:0,wheel3:0)!
            wheel.location = CGPoint(x:point.x,y:NSScreen.screens[0].frame.maxY-point.y)
            // Deliver only inside this test app. Do not post a system-wide event.
            NSApp.sendEvent(NSEvent(cgEvent:wheel)!)
            RunLoop.main.run(until:Date().addingTimeInterval(0.1))
        }
        scroll(at: 88)
        check(model.selected == start, "date card ignores wheel")
        scroll(at: 270)
        check(model.selected == start.adding(months:1), "scroll event inside calendar")
        model.select(start)
        model.screen = .months
        RunLoop.main.run(until:Date().addingTimeInterval(0.1))
        scroll(at: 270)
        check(model.monthPicker.year == start.year + 1 && model.selected == start, "month picker wheel only previews year")
        model.monthPicker.showYears()
        RunLoop.main.run(until:Date().addingTimeInterval(0.1))
        if window.isKeyWindow {
            check(window.firstResponder is NSTextView, "year entry receives keyboard focus")
        }
        let previousDecade = model.monthPicker.decade!
        scroll(at: 270)
        check(model.monthPicker.decade == previousDecade + 10 && model.selected == start, "year picker wheel pages by decade")
        model.screen = .almanac
        RunLoop.main.run(until:Date().addingTimeInterval(0.08))
        scroll(at: 270)
        check(model.selected == start && model.screen == .almanac, "almanac scroll stays in details")
        menu.openSettings(.general)
        RunLoop.main.run(until:Date().addingTimeInterval(0.1))
        guard let prefs = menu.settings.main else { fatalError("no settings window") }
        check(!menu.popover.isShown && model.selected == start && model.screen == .almanac, "settings separate from calendar")
        model.showSettings(.cards)
        model.settingsHelp = "如何移动和缩放卡片？"
        RunLoop.main.run(until:Date().addingTimeInterval(0.14))
        key(53,"\u{1b}", in: prefs)
        check(model.settingsHelp == nil && model.settingsPage == .cards && prefs.isVisible, "escape dismisses just the help bubble")
        model.showSettings(.dav)
        key(36,"\r", in: prefs)
        check(model.settingsPage == .dav && prefs.isVisible, "return in connection form keeps settings open")
        key(53,"\u{1b}", in: prefs)
        check(model.settingsPage == .agenda && prefs.isVisible, "escape backs out of a connection form")
        key(53,"\u{1b}", in: prefs)
        check(menu.settings.main == nil && !menu.popover.isShown, "escape closes only root settings")
        menu.presentCalendar()
        menu.toggleCalendar()
        RunLoop.main.run(until:Date().addingTimeInterval(0.1))
        check(!menu.popover.isShown, "calendar shortcut closes panel")
        menu.toggleCalendar()
        RunLoop.main.run(until:Date().addingTimeInterval(0.15))
        check(menu.popover.isShown && model.screen == .calendar, "calendar shortcut opens panel")
    }
}
