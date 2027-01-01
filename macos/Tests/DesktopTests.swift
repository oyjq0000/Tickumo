import AppKit

extension CalendarTests {
    static func desktopTests(resources: URL, temp: URL, now: Date) throws {
        resizeTests()
        try desktopPrivacyTests()
        desktopMonthTests()
        let suite = "TickumoDesktopTests." + UUID().uuidString
        let prefs = UserDefaults(suiteName: suite)!
        defer { prefs.removePersistentDomain(forName: suite) }
        let path = temp.appendingPathComponent("widgets.txt")
        let model = try ClockModel(resources: resources, defaults: prefs, cache: temp, now: now, agendaURL: path)
        let cal = model.agendaCalendar
        let today = Day(2027, 2, 6)
        check(model.widgets.enabled.isEmpty && !model.widgets.todayTitles && !model.widgets.monthTitles, "desktop opt in, titles private")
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
        check(!model.desktopPreview(today).contains("早餐") && !model.desktopLabel(model.coming[0], on: .today).contains("出门"), "desktop privacy")
        model.widgets.todayTitles = true
        check(model.desktopLabel(model.coming[0], on: .today) == "出门" &&
              model.desktopLabel(model.coming[0], on: .month) == "定时日程" &&
              !model.desktopPreview(today).contains("早餐"), "today shows titles without changing month or hover")
        model.widgets.monthTitles = true
        model.widgets.todayTitles = false
        check(model.desktopLabel(model.coming[0], on: .today) == "定时日程" &&
              model.desktopLabel(model.coming[0], on: .month) == "出门", "calendar privacy is independent")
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

    private static func desktopPrivacyTests() throws {
        var old = try JSONSerialization.jsonObject(with: JSONEncoder().encode(DesktopOptions())) as! [String: Any]
        old["titles"] = true
        let legacy = try JSONDecoder().decode(DesktopOptions.self, from: JSONSerialization.data(withJSONObject: old))
        check(legacy.todayTitles && legacy.monthTitles, "old Mac shared title preference")
        var prefs = PortablePreferences()
        prefs.widgets = legacy
        prefs.widgets.monthTitles = false
        let content = BackupContent(preferences: prefs, overrides: [:], agenda: Data())
        let roundtrip = try BackupArchive(BackupArchive.encode(content), base: PortablePreferences())
        check(roundtrip.content == content, "Mac backup preserves independent title visibility")
        let saved = try JSONSerialization.jsonObject(with: JSONEncoder().encode(prefs.widgets)) as! [String: Any]
        check(saved["titles"] as? Bool == false, "older Mac builds cannot accidentally reveal hidden titles")

        func windows(_ settings: String) throws -> DesktopOptions {
            let text = "# ChinaClock 配置备份 v1\n[settings]\n" + settings
            return try WindowsBackup(Data(text.utf8), base: prefs).content.preferences.widgets
        }
        let both = try windows("WidgetTitles=True")
        let mixed = try windows("WidgetTodayTitles=False\nWidgetMonthTitles=True")
        let override = try windows("WidgetTodayTitles=False\nWidgetTitles=True")
        let partial = try windows("WidgetMonthTitles=True")
        check(both.todayTitles && both.monthTitles, "legacy Windows fallback")
        check(!mixed.todayTitles && mixed.monthTitles, "Windows independent title preferences")
        check(!override.todayTitles && override.monthTitles, "per-card preference beats shared flag")
        check(partial.todayTitles && partial.monthTitles, "absent key retains current setting")
    }

    private static func desktopMonthTests() {
        check(DesktopMonthLayout.week(starting: Day(2021, 1, 3)) == 1 &&
              DesktopMonthLayout.week(starting: Day(2020, 12, 28)) == 53,
              "Sunday-start and Monday-start rows both report the Monday ISO week")
        for typeSize in [80, 100, 120, 150] {
            var prefs = DesktopOptions()
            prefs.month.typeSize = typeSize
            let width = prefs.minimum(.month).width - 32
            let scale = CGFloat(typeSize) / 100
            for weeks in [false, true] {
                let grid = DesktopMonthLayout(width: width, height: 190, rows: 6, scale: scale, weeks: weeks)
                check((grid.weekWidth > 0) == weeks &&
                      abs(grid.weekWidth + grid.cell.width * 7 - width) < 0.001 &&
                      grid.cell.width >= 35 * scale, "all seven dates fit at the minimum width with ISO labels")
            }
        }
        let large = DesktopMonthLayout(width: 370, height: 240, rows: 6, scale: 1, weeks: true)
        check(large.lunar && large.cell.height == 40, "roomy calendar keeps lunar dates with week numbers")
    }

    private static func resizeTests() {
        let frame = CGRect(x: -550, y: 300, width: 350, height: 250)
        let work = CGRect(x: -1024, y: 30, width: 1024, height: 740)
        let minimum = CGSize(width: 300, height: 200)
        let sample: [(CardEdge, CGFloat, CGFloat, CGFloat, CGFloat)] = [
            (.left, 4, 100, -12, 0), (.right, 346, 100, 12, 0),
            (.top, 120, 246, 0, 15), (.bottom, 120, 4, 0, -15),
            (.topLeft, 12, 238, -12, 15), (.topRight, 338, 238, 12, 15),
            (.bottomLeft, 12, 12, -12, -15), (.bottomRight, 338, 12, 12, -15)
        ]
        for (edge, x, y, dw, dh) in sample {
            check(CardEdge.at(CGPoint(x: x, y: y), in: frame.size) == edge, "visible edge hits \(edge)")
            let resized = edge.resize(frame, delta: CGPoint(x: 12, y: 15), minimum: minimum, area: work)
            check(resized == CGRect(x: frame.minX - min(dw, 0), y: frame.minY - min(dh, 0),
                                    width: frame.width + dw, height: frame.height + dh), "anchor \(edge)")
            for sign in [-1.0, 1.0] {
                let clamped = edge.resize(frame, delta: CGPoint(x: 3000 * sign, y: 3000 * sign), minimum: minimum, area: work)
                check(work.contains(clamped) && clamped.width >= minimum.width && clamped.height >= minimum.height,
                      "clamp \(edge) on secondary display")
            }
        }
        for point in [CGPoint(x: 10, y: 90), CGPoint(x: 90, y: 239), CGPoint(x: -1, y: 1), CGPoint(x: 200, y: 135)] {
            check(CardEdge.at(point, in: frame.size) == nil, "leave content and outside alone")
        }
        let input = NavigationInput()
        input.receive(.keyDown, key: 0)
        check(!input.keyboard, "typing should not activate button outlines")
        input.receive(.keyDown, key: 48)
        check(input.keyboard, "Tab reveals button focus")
        input.receive(.leftMouseDown)
        check(!input.keyboard, "click dismisses keyboard outline without removing focus")
        input.receive(.keyDown, key: 124)
        check(input.keyboard, "arrow navigation restores keyboard outline")
        input.receive(.rightMouseDown)
        check(!input.keyboard, "right click returns to pointer navigation")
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
        model.widgets.todayTitles = true
        model.widgets.monthTitles = true
        try grab(.today, "card-today")
        model.widgets.today.typeSize = 120
        model.widgets.today.manual = model.widgets.minimum(.today)
        try grab(.today, "card-today-compact")
        model.widgets.today.manual = nil
        model.widgets.today.typeSize = 100
        try grab(.month, "card-month")
        let month = panel(.month)
        let edge = CGPoint(x: month.frame.width - 4, y: month.frame.height / 2)
        guard let resize = month.contentView?.hitTest(edge) as? CardResizeGrip else { fatalError("right resize edge") }
        func rightEdge(_ type: NSEvent.EventType) -> NSEvent {
            NSEvent.mouseEvent(with: type, location: edge, modifierFlags: [], timestamp: 1,
                               windowNumber: month.windowNumber, context: nil, eventNumber: 1,
                               clickCount: 1, pressure: 1)!
        }
        resize.mouseDown(with: rightEdge(.leftMouseDown))
        try grab(.month, "card-resize")
        resize.mouseUp(with: rightEdge(.leftMouseUp))
        resize.clearHighlight()
        check(model.widgets.month.manual == nil, "pressing the edge alone does not persist a size")
        let saved = model.widgets
        model.widgets.month.manual = model.widgets.minimum(.month)
        model.desktopAnchor = Day(2026,12,1)
        try grab(.month, "card-month-compact")
        let oldWeeks = model.options.weekNumbers
        model.options.weekNumbers = true
        model.options.mondayFirst = false
        model.desktopAnchor = Day(2027, 1, 1)
        try grab(.month, "card-month-weeks")
        model.options.mondayFirst = true
        model.desktopAnchor = Day(2026,10,1)
        try grab(.month, "card-month-holidays")
        model.desktopAnchor = Day(2026,12,1)
        model.widgets.month.typeSize = 120
        try grab(.month, "card-month-large-type")
        model.options.weekNumbers = oldWeeks
        model.desktopAnchor = nil
        model.widgets = saved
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
        for kind in CardKind.allCases {
            let card = panel(kind)
            let content = card.contentView!
            for edge in CardEdge.allCases {
                let rect = edge.zone(in: content.bounds.size)
                let hit = content.hitTest(CGPoint(x: rect.midX, y: rect.midY))
                check(hit is CardResizeGrip, "resize overlay on \(kind) \(edge)")
            }
            check(!(content.hitTest(CGPoint(x: 55, y: 55)) is CardResizeGrip), "forward interior \(kind)")
        }
        model.widgets.common.opacity = 0.55
        model.widgets.common.passThrough = true
        check(panel(.today).ignoresMouseEvents && panel(.month).alphaValue < 0.6, "mouse through")
        check(!(panel(.today).contentView!.hitTest(CGPoint(x: 5, y: 50)) is CardResizeGrip), "pass-through edge")
        controller.togglePeek()
        check(panel(.today).contentView!.hitTest(CGPoint(x: 5, y: 50)) is CardResizeGrip, "peeking enables edges")
        check(model.desktopPeeking && controller.contextMenu().item(withTitle: "结束临时查看") != nil, "peek exit command")
        check(controller.peeking && !panel(.today).ignoresMouseEvents && panel(.month).level == .floating, "peek overrides")
        controller.finishPeek()
        check(!controller.peeking && panel(.today).ignoresMouseEvents && panel(.month).level.rawValue < 0, "restore desktop")
        model.widgets.month.enabled = false
        check(controller.visibleCount == 2, "independent close")
        model.widgets.common = CardInteraction()
        let today = panel(.today)
        let countdown = panel(.countdown)
        func findGrip(_ card: NSWindow) -> CardResizeGrip? {
            card.contentView?.subviews.compactMap { $0 as? CardResizeGrip }.first
        }
        func drag(_ card: NSWindow, _ edge: CardEdge, by delta: CGPoint) {
            let start = card.frame
            let zone = edge.zone(in: start.size)
            let hit = CGPoint(x: zone.midX, y: zone.midY)
            guard let grip = card.contentView?.hitTest(hit) as? CardResizeGrip else { fatalError("missing resize zone") }
            func mouse(_ type: NSEvent.EventType, _ change: CGPoint) -> NSEvent {
                let screenPoint = CGPoint(x: start.minX + hit.x + change.x, y: start.minY + hit.y + change.y)
                return NSEvent.mouseEvent(with: type, location: card.convertPoint(fromScreen: screenPoint),
                    modifierFlags: [], timestamp: 1, windowNumber: card.windowNumber, context: nil,
                    eventNumber: 1, clickCount: 1, pressure: 1)!
            }
            grip.mouseDown(with: mouse(.leftMouseDown, .zero))
            grip.mouseDragged(with: mouse(.leftMouseDragged, delta))
            grip.mouseUp(with: mouse(.leftMouseUp, delta))
            check(!grip.resizing, "release ends resizing")
        }
        let start = today.frame
        drag(today, .bottomRight, by: CGPoint(x: -16, y: -40))
        check(model.widgets.today.manual == CGSize(width: start.width - 16, height: start.height + 40), "drag to resize")
        check(today.frame.maxY == start.maxY && !today.frame.intersects(countdown.frame), "column makes room")
        let lower = countdown.frame
        drag(countdown, .topRight, by: CGPoint(x: -13, y: -9))
        check(countdown.frame.minX == lower.minX && countdown.frame.minY == lower.minY &&
              countdown.frame.maxX == lower.maxX - 13 && countdown.frame.maxY == lower.maxY - 9,
              "column tracks resized lower card without release jump \(lower) to \(countdown.frame)")
        check(today.frame.maxX == countdown.frame.maxX && today.frame.minY == countdown.frame.maxY + 10,
              "keep top-right alignment and inter-card gap")
        let fixed = today.frame
        drag(today, .left, by: .zero)
        check(today.frame == fixed, "an edge click does not change size")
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
        check(!today.styleMask.contains(.resizable) && findGrip(today) == nil, "folded tab has no resize interaction")
        controller.togglePeek()
        controller.finishPeek()
        controller.checkEdges(pointer: outside, now: now.addingTimeInterval(2))
        check(today.frame == full, "end peek grants a fresh hide delay")
        controller.checkEdges(pointer: outside, now: now.addingTimeInterval(3))
        check(today.frame.width == 8, "fold again after fresh delay")
        controller.checkEdges(pointer: CGPoint(x: today.frame.midX, y: today.frame.midY), now: now.addingTimeInterval(4))
        check(today.frame == full && findGrip(today) != nil, "hover unfolds original content")
        model.widgets.common.autoHide = false
        let centered = CGRect(x: visible.midX.rounded() - 180, y: visible.midY.rounded() - 125,
                              width: 360, height: 250)
        model.widgets.today.manual = centered.size
        for edge in CardEdge.allCases {
            var placement = model.cardPositions
            placement[.today] = CardPlacement(frame: centered, screen: today.screen!.displayKey, area: visible)
            controller.restorePositions(placement)
            let original = today.frame
            let delta = CGPoint(x: 7, y: -6)
            let expected = edge.resize(original, delta: delta, minimum: today.minSize, area: visible)
            drag(today, edge, by: delta)
            check(today.frame == expected && model.widgets.today.manual == expected.size,
                  "end-to-end manual resize \(edge)")
            check(model.cardPositions[.today]?.rect(size: expected.size, in: visible) == expected,
                  "saved origin after resizing \(edge)")
            model.widgets.today.manual = centered.size
        }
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
        menu.settings.close()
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
