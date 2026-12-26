import AppKit

extension CalendarTests {
    static func desktopTests(resources: URL, temp: URL, now: Date) throws {
        let suite = "TickumoDesktopTests." + UUID().uuidString
        let prefs = UserDefaults(suiteName: suite)!
        defer { prefs.removePersistentDomain(forName: suite) }
        let path = temp.appendingPathComponent("widgets.txt")
        let model = try ClockModel(resources: resources, defaults: prefs, cache: temp, now: now, agendaURL: path)
        let cal = model.agendaCalendar
        let today = Day(2027, 2, 6)
        check(model.widgets.enabled.isEmpty && !model.widgets.titles, "desktop opt in, titles private")
        check(model.desktopCountdown?.title == "春节 · 羊年" && model.desktopCountdown?.day == today, "festival today")
        model.widgets.countdown.enabled = true
        check(model.desktopMilestone?.title == "雨水" && model.desktopMilestone?.day == Day(2027,2,19), "avoid duplicate festival")
        model.widgets.countdown.enabled = false
        check(cal.nextFestival(from: today.adding(days: 1))?.title == "元宵", "next traditional festival")
        check(cal.nextFestival(from: Day(2026,12,25))?.day == Day(2027,1,1), "new year crossover")
        let items = ["2027-02-06|08:00 早餐", "2027-02-06|16:00 出门", "2027-02-07|10:15 聚会",
                     "2027-02-07|18:30 团圆饭", "农历 01-02|拜年", "每年 02-29|生日",
                     "倒数 2027-02-09|旅行", "倒数 2027-01-01|去年", "每周 2027-02-02|去图书馆",
                     "工作日 2027-02-01|办公室", "2027-02-06|全天"].compactMap(AgendaEntry.parse)
        try model.save(items, replacing: nil)
        check(model.coming.map(\.title) == ["早餐","出门","聚会"], "collapsed only tomorrow morning")
        model.tick(now.addingTimeInterval(8 * 3600 + 60))
        check(model.coming.first?.title == "出门", "past events omitted")
        check(!model.desktopPreview(today).contains("早餐") && !model.desktopLabel(model.coming[0]).contains("出门"), "desktop privacy")
        model.widgets.titles = true
        model.widgets.expanded = true
        check(model.desktopPreview(today).contains("早餐") && model.coming.last?.title == "团圆饭", "desktop expanded")
        model.widgets.choose("next")
        check(model.desktopCountdown?.title == "旅行", "nearest future countdown")
        let important = cal.important(model.desktopCountdown, entries: items, today: today)
        check(important.map(\.title) == ["拜年","旅行","生日"], "ordered and deduplicated")
        check(important.last?.day == Day(2028,2,29), "leap year")
        check(cal.target(for: items[7], from: today)?.distance(from: today) == "已过 36 天", "past pinned date")
        check(cal.target(for: items[8], from: today)?.day == Day(2027,2,9), "weekly pin")
        check(cal.target(for: items[9], from: today)?.day == Day(2027,2,14), "workday pin uses adjustments")
        var duringBreak = items[9]
        duringBreak.start = today
        check(cal.firstDate(duringBreak, today: today) == Day(2027,2,14), "quick entry previews the first adjusted workday")
        model.toggleCountdown(items[4])
        check(model.desktopCountdown?.day == Day(2027,2,7) && model.widgets.previous == "next", "lunar pin")
        var rename = items[4]
        rename.title = "走亲戚"
        try model.save([rename], replacing: items[4])
        check(model.widgets.target == rename.id && model.desktopCountdown?.title == rename.title, "pin follows edit")
        try model.save([], replacing: rename)
        check(model.widgets.target == "next" && model.desktopCountdown?.title == "旅行", "pin deletion fallback")
        model.widgets.period = .week
        check(model.desktopDays.count == 7 && model.desktopDays.first == Day(2027,2,1), "Monday week")
        model.options.mondayFirst = false
        check(model.desktopDays.first == Day(2027,1,31), "Sunday week")
        let previous = model.selected
        model.turnDesktop(1, singleDay: true)
        check(model.desktopDays.first == Day(2027,2,1) && model.selected == previous, "independent day paging")
        model.widgets.period = .three
        check(model.desktopDays == [today,Day(2027,2,7),Day(2027,2,8)], "three-day")
        model.turnDesktop(1)
        check(model.desktopDays.first == Day(2027,2,9), "page three")
        model.widgets.period = .month
        model.turnDesktop(-1)
        check(model.desktopStart == Day(2027,1,1), "previous month")
        model.desktopAnchor = nil
        check(model.desktopStart == today.first, "desktop today")
        check(CardPeriod.month.advance(Day(2100,12,1), by: 1, singleDay: false) == nil, "end of calendar")
        check(CardPeriod.month.days(from: today, mondayFirst: true).count == 28, "four week month")
        check(CardPeriod.month.days(from: Day(2026,3,1), mondayFirst: true).count == 42, "six week month")
        let area = CGRect(x: -1900, y: 30, width: 1900, height: 1050)
        let saved = CGRect(x: -400, y: 650, width: 340, height: 180)
        let pos = CardPlacement(frame: saved, screen: "display2", area: area)
        check(pos.rect(size: saved.size, in: area) == saved, "screen-relative restore")
        let main = CGRect(x: 0, y: 30, width: 1024, height: 650)
        check(main.contains(pos.rect(size: saved.size, in: main)), "removed monitor")
        check(CardPlacement.fit(CGRect(x: -99, y: -220, width: 1300, height: 880), in: main) == main, "oversize fit")
        model.cardPositions = [.today: pos]
        model.widgets.today.manual = CGSize(width: 400, height: 178)
        check(model.widgets.size(.today).height >= 206, "expanded minimum")
        model.widgets.expanded = false
        check(model.widgets.size(.today) == model.widgets.today.manual, "collapse restores size")
        model.widgets.common.passThrough = true
        model.widgets.today.independent = true
        check(!model.widgets.interaction(.today).passThrough && model.widgets.interaction(.month).passThrough, "independent override")
        let restored = try ClockModel(resources: resources, defaults: prefs, cache: temp, now: now, agendaURL: path)
        check(restored.widgets == model.widgets && restored.cardPositions == model.cardPositions, "desktop persistence")
    }

    static func desktopImages(menu: MenuBar, directory: URL, now: Date) throws {
        let model = menu.model
        let old = model.widgets
        model.widgets.peekKey = ""
        menu.startDesktop()
        let controller = model.desktop!
        defer { model.widgets = old }
        model.options.theme = .light
        model.options.mondayFirst = true
        model.tick(now)
        model.widgets.today.enabled = true
        model.widgets.countdown.enabled = true
        model.widgets.month.enabled = true
        controller.arrange(reset: true)
        check(controller.visibleCount == 3, "three independent panels")
        let panels = NSApp.windows.filter { $0.title.hasPrefix("刻豆 · ") && $0 is NSPanel }
        func panel(_ kind: CardKind) -> NSWindow { panels.first { $0.title == "刻豆 · " + kind.title }! }
        func grab(_ kind: CardKind, _ filename: String) throws {
            RunLoop.main.run(until: Date().addingTimeInterval(0.13))
            let view = panel(kind).contentView!
            view.layoutSubtreeIfNeeded()
            let rect = view.bounds
            let rep = view.bitmapImageRepForCachingDisplay(in: rect)!
            view.cacheDisplay(in: rect, to: rep)
            let data = rep.representation(using: .png, properties: [:])!
            check(data.count > 4000, "render " + filename)
            try data.write(to: directory.appendingPathComponent(filename + ".png"))
        }
        try grab(.today, "card-private")
        model.widgets.expanded = true
        model.widgets.titles = true
        try grab(.today, "card-today")
        try grab(.month, "card-month")
        model.widgets.choose("next")
        try grab(.countdown, "card-countdown")
        model.widgets.choose("festival")
        model.widgets.important = true
        model.options.theme = .dark
        try grab(.countdown, "card-important")
        model.widgets.period = .three
        try grab(.month, "card-three")
        model.widgets.period = .week
        try grab(.month, "card-week")
        model.widgets.common.opacity = 0.55
        model.widgets.common.passThrough = true
        check(panel(.today).ignoresMouseEvents && panel(.month).alphaValue < 0.6, "mouse through")
        controller.togglePeek()
        check(model.desktopPeeking && controller.contextMenu().item(withTitle: "结束临时查看") != nil, "peek exit command")
        check(controller.peeking && !panel(.today).ignoresMouseEvents && panel(.month).level == .floating, "peek overrides")
        controller.finishPeek()
        check(!controller.peeking && panel(.today).ignoresMouseEvents && panel(.month).level.rawValue < 0, "restore desktop")
        model.widgets.month.enabled = false
        check(controller.visibleCount == 2, "independent close")
        model.widgets.common = CardInteraction()
        let today = panel(.today)
        let countdown = panel(.countdown)
        func findGrip(_ view: NSView) -> CardResizeGrip.Grip? {
            if let grip = view as? CardResizeGrip.Grip { return grip }
            for child in view.subviews {
                if let grip = findGrip(child) { return grip }
            }
            return nil
        }
        guard let grip = findGrip(today.contentView!) else { fatalError("missing resize handle") }
        let start = today.frame
        func mouse(_ type: NSEvent.EventType, _ dx: CGFloat, _ dy: CGFloat) -> NSEvent {
            let point = today.convertPoint(fromScreen: CGPoint(x: start.maxX - 10 + dx, y: start.minY + 10 + dy))
            return NSEvent.mouseEvent(with: type, location: point, modifierFlags: [], timestamp: 1,
                                      windowNumber: today.windowNumber, context: nil, eventNumber: 1,
                                      clickCount: 1, pressure: 1)!
        }
        grip.mouseDown(with: mouse(.leftMouseDown, 0, 0))
        grip.mouseDragged(with: mouse(.leftMouseDragged, -16, -40))
        grip.mouseUp(with: mouse(.leftMouseUp, -16, -40))
        check(model.widgets.today.manual == CGSize(width: start.width - 16, height: start.height + 40), "drag to resize")
        check(today.frame.maxY == start.maxY && !today.frame.intersects(countdown.frame), "column makes room")
        let visible = today.screen!.visibleFrame
        controller.windowWillMove(Notification(name: NSWindow.willMoveNotification, object: today))
        today.setFrameOrigin(CGPoint(x: visible.minX, y: today.frame.minY))
        RunLoop.main.run(until: Date().addingTimeInterval(0.15))
        check(!model.widgets.column.contains(.today) && model.cardPositions[.today]?.offset.x == 0, "drag out of column")
        model.widgets.common.autoHide = true
        let full = today.frame
        let outside = CGPoint(x: visible.maxX - 1, y: visible.minY)
        controller.checkEdges(pointer: outside, now: now)
        controller.checkEdges(pointer: outside, now: now.addingTimeInterval(1))
        check(today.frame.width == 8 && controller.frame(.today) == full, "fold to edge without losing frame")
        controller.checkEdges(pointer: CGPoint(x: today.frame.midX, y: today.frame.midY), now: now.addingTimeInterval(2))
        check(today.frame == full && findGrip(today.contentView!) != nil, "hover unfolds original content")
        model.widgets.common.autoHide = false
        // Restore a position recorded on a much larger, now disconnected display.
        // AppKit must show the panel locally without persisting the fallback position.
        let distant = CardPlacement(frame:CGRect(x:4850,y:220,width:300,height:250),screen:"missing-display",
                                   area:CGRect(x:0,y:0,width:5400,height:2880))
        var positions = model.cardPositions
        positions[.today] = distant
        controller.restorePositions(positions)
        NotificationCenter.default.post(name:NSApplication.didChangeScreenParametersNotification,object:NSApp)
        check(NSScreen.screens.first!.visibleFrame.contains(today.frame) && model.cardPositions[.today] == distant,
              "missing display falls back to visible frame and retains the original offset")
        controller.arrange(reset: true)
        check(model.widgets.column == CardKind.allCases && today.frame.minX > visible.minX, "reset placement")
        controller.configure(.countdown)
        check(model.settingsPage == .cards && model.cardSelection == .countdown, "card menu selects its own appearance")
        model.companion.settings()
        check(model.settingsPage == .companion, "companion menu bypasses desktop overview")
        model.companion.quotaSettings()
        check(model.settingsPage == .quota && !model.companion.quota.hasScanned, "quota menu does not auto-scan")
        menu.desktopAction(.settings)
        check(model.settingsPage == .desktop, "desktop context menu opens the overview")
        menu.desktopAction(.create(Day(2027,2,7)))
        check(model.screen == .editor && model.draft.base == Day(2027,2,7), "desktop quick entry")
        model.draft.text = "草稿"
        let selected = model.selected
        let original = model.agenda.originalData!
        try Data([0xff,0xfe,0x00]).write(to:model.agenda.url,options:.atomic)
        NSWorkspace.shared.notificationCenter.post(name:NSWorkspace.didWakeNotification,object:NSWorkspace.shared)
        check(model.agenda.readError != nil && model.agenda.originalData == original,"wake retains last good agenda")
        try original.write(to:model.agenda.url,options:.atomic)
        NSWorkspace.shared.notificationCenter.post(name:NSWorkspace.didWakeNotification,object:NSWorkspace.shared)
        check(model.agenda.readError == nil && model.agenda.originalData == original &&
              model.selected == selected && model.draft.text == "草稿" && model.screen == .editor,
              "wake recovers file, date and draft without touching the system clock")
        model.tick(now)
        print("PASS — simulated wake notifications, invalid agenda recovery and missing monitor placement")
        menu.desktopAction(.agenda(Day(2027,2,6), nil))
        check(model.screen == .editor && model.draft.text == "草稿", "keep draft")
        model.showToday()
        menu.desktopAction(.agenda(Day(2027,2,6), "focus"))
        check(model.screen == .agenda && model.selected == Day(2027,2,6) && model.agendaFocus == "focus", "open selected day")
        menu.presentCalendar()
        menu.popover.performClose(nil)
    }
}
